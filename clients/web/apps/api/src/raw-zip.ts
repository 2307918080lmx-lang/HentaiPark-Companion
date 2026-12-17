import { Readable } from 'node:stream';
import { crc32 } from 'node:zlib';

type Entry = { name: string; size: number; chunks: () => AsyncIterable<Buffer> };
const tooLarge = () => Object.assign(new Error('EXPORT_TOO_LARGE'), { code:'EXPORT_TOO_LARGE', statusCode:413, publicError:true });
const changed = () => Object.assign(new Error('OFFLINE_FILE_CHANGED'), { code:'OFFLINE_FILE_CHANGED', statusCode:409, publicError:true });

// STORE + ZIP32: exclude sentinel values reserved for ZIP64; count directory bytes before reading files.
export function checkRawZipBudget(sizes: readonly number[]) {
  if (sizes.length >= 0xffff || sizes.some(n => !Number.isSafeInteger(n) || n < 0) ||
      sizes.reduce((sum, n) => sum + n + 30 + 16 + 46, 22) >= 0xffffffff) throw tooLarge();
}

export function streamRawZip(entries: readonly Entry[]) {
  checkRawZipBudget(entries.map(e => e.size));
  let localBytes = 0, directoryBytes = 0;
  const plan = entries.map(entry => {
    const name = Buffer.from(entry.name, 'utf8');
    if (!name.length || name.length > 0xffff) throw tooLarge();
    const offset = localBytes;
    localBytes += 30 + name.length + entry.size + 16;
    directoryBytes += 46 + name.length;
    if (localBytes + directoryBytes + 22 >= 0xffffffff || directoryBytes > 16 * 1024 * 1024) throw tooLarge();
    return { ...entry, name, offset, crc:0 };
  });
  async function* encode() {
    for (const e of plan) {
      const header = Buffer.alloc(30);
      header.writeUInt32LE(0x04034b50, 0); header.writeUInt16LE(20, 4);
      header.writeUInt16LE(0x0808, 6); header.writeUInt16LE(e.name.length, 26);
      yield header; yield e.name;
      let count = 0, crc = 0;
      for await (const chunk of e.chunks()) {
        count += chunk.length;
        if (count > e.size) throw changed();
        crc = crc32(chunk, crc);
        yield chunk;
      }
      if (count !== e.size) throw changed();
      e.crc = crc;
      const descriptor = Buffer.alloc(16);
      descriptor.writeUInt32LE(0x08074b50, 0); descriptor.writeUInt32LE(crc, 4);
      descriptor.writeUInt32LE(count, 8); descriptor.writeUInt32LE(count, 12);
      yield descriptor;
    }
    for (const e of plan) {
      const central = Buffer.alloc(46);
      central.writeUInt32LE(0x02014b50, 0); central.writeUInt16LE(20, 4); central.writeUInt16LE(20, 6);
      central.writeUInt16LE(0x0808, 8); central.writeUInt32LE(e.crc, 16);
      central.writeUInt32LE(e.size, 20); central.writeUInt32LE(e.size, 24);
      central.writeUInt16LE(e.name.length, 28); central.writeUInt32LE(e.offset, 42);
      yield central; yield e.name;
    }
    const end = Buffer.alloc(22);
    end.writeUInt32LE(0x06054b50, 0); end.writeUInt16LE(plan.length, 8); end.writeUInt16LE(plan.length, 10);
    end.writeUInt32LE(directoryBytes, 12); end.writeUInt32LE(localBytes, 16);
    yield end;
  }
  return { length: localBytes + directoryBytes + 22, stream: Readable.from(encode(), { objectMode:false }) };
}
