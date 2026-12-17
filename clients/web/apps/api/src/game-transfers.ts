import { randomUUID } from 'node:crypto';
import { constants, createWriteStream } from 'node:fs';
import { mkdir, open, rename, rm, stat } from 'node:fs/promises';
import { join } from 'node:path';
import { Readable, Transform } from 'node:stream';
import { pipeline } from 'node:stream/promises';
import type { DatabaseSync } from 'node:sqlite';
import type { SourceCatalog } from './catalog.js';
import { contentError } from './content-model.js';

export interface GameFileTicket {
  source: string;
  work: string;
  resourceId: string;
  channelId: string;
  filename: string;
  extractionCode: string;
  archivePassword: string;
  owner: string;
  url: string;
  expires: number;
  busy: boolean;
}

interface TaskRow {
  id: string; source: string; work: string; title: string; resource: string; channel: string;
  filename: string; extraction_code: string; archive_password: string; status: string;
  file_id: string | null; bytes: number;
}

export class GameTransfers {
  private active = new Map<string, {controller: AbortController; done: Promise<void>}>();
  constructor(private db: DatabaseSync, private catalog: SourceCatalog, private directory: string) {}

  async recover() {
    await mkdir(this.directory, {recursive:true});
    const interrupted = this.db.prepare("SELECT id,file_id FROM game_transfers WHERE status='running'").all();
    for (const {id,file_id} of interrupted) {
      const key = this.key(String(id));
      await rm(join(this.directory, key + '.part'), {force:true});
      // 崩溃可能发生在原子改名后、完成事务提交前。
      if (file_id) await rm(join(this.directory, this.key(String(file_id))), {force:true});
      this.db.prepare("UPDATE game_transfers SET status='failed',file_id=NULL WHERE id=? AND status='running'").run(key);
    }
  }

  private key(id: string) {
    if (!/^[a-f0-9-]{36}$/.test(id)) throw contentError('NOT_FOUND',404);
    return id;
  }

  async list() {
    const rows = this.db.prepare('SELECT * FROM game_transfers ORDER BY created_at DESC,id').all() as unknown as TaskRow[];
    return Promise.all(rows.map(async row => {
      const file = row.status === 'completed' && row.file_id && await stat(join(this.directory,this.key(row.file_id))).catch(() => undefined);
      const available = file && file.isFile() && file.size === row.bytes;
      return {id:row.id, source:row.source, work:row.work, title:row.title, resource:row.resource, channel:row.channel,
        filename:row.filename, extractionCode:row.extraction_code, archivePassword:row.archive_password, bytes:row.bytes,
        status:row.status==='completed' && !available ? 'missing' : row.status,
        fileUrl:available ? '/api/v1/game-download-files/'+row.file_id : undefined};
    }));
  }

  start(entry: GameFileTicket, title: string) {
    if (this.active.size >= 2) throw contentError('RATE_LIMITED',429);
    const prior = this.db.prepare('SELECT id,status FROM game_transfers WHERE source=? AND work=? AND resource=? AND channel=?')
      .get(entry.source,entry.work,entry.resourceId,entry.channelId);
    if (prior && (prior.status === 'running' || this.active.has(String(prior.id)))) throw contentError('VERSION_CONFLICT',409);
    const id = prior ? this.key(String(prior.id)) : randomUUID();
    const fileId = randomUUID();
    // 已完成成品有独立标识；重新下载不能覆盖此前复制或导出的文件。
    this.db.prepare(`INSERT INTO game_transfers(id,source,work,title,resource,channel,filename,extraction_code,archive_password,status,bytes,created_at,file_id)
      VALUES(?,?,?,?,?,?,?,?,?,'running',0,?,?) ON CONFLICT(id) DO UPDATE SET title=excluded.title,filename=excluded.filename,
      extraction_code=excluded.extraction_code,archive_password=excluded.archive_password,status='running',file_id=excluded.file_id,bytes=0`)
      .run(id,entry.source,entry.work,title,entry.resourceId,entry.channelId,entry.filename,entry.extractionCode,entry.archivePassword,Date.now(),fileId);
    const controller = new AbortController();
    const done = this.transfer(id,fileId,entry,controller.signal).finally(() => this.active.delete(id));
    this.active.set(id,{controller,done});
    return {id};
  }

  private async transfer(id: string, fileId: string, entry: GameFileTicket, signal: AbortSignal) {
    const staged = join(this.directory,id+'.part');
    const published = join(this.directory,fileId);
    let bytes = 0;
    try {
      const response = await this.catalog.fetchAsset(entry.source,entry.url,signal);
      if (!response.ok || !response.body) {await response.body?.cancel(); throw contentError('HTTP',502);}
      const expected = response.headers.has('content-encoding') ? null : response.headers.get('content-length');
      const count = new Transform({transform(chunk: Buffer,_encoding,done) {
        bytes += chunk.length;
        done(bytes > 8*1024**3 ? contentError('RESOURCE_LIMIT',413) : null,chunk);
      }});
      await pipeline(Readable.fromWeb(response.body as Parameters<typeof Readable.fromWeb>[0]),count,createWriteStream(staged,{flags:'wx',mode:0o600}),{signal});
      if (!bytes || (expected !== null && Number(expected)!==bytes)) throw contentError('HTTP',502);
      signal.throwIfAborted();
      await rename(staged,published);
      signal.throwIfAborted();
      this.db.exec('BEGIN IMMEDIATE');
      try {
        this.db.prepare('INSERT INTO game_download_files(id,filename,bytes) VALUES(?,?,?)').run(fileId,entry.filename,bytes);
        this.db.prepare("UPDATE game_transfers SET status='completed',bytes=? WHERE id=?").run(bytes,id);
        this.db.exec('COMMIT');
      } catch(error) {this.db.exec('ROLLBACK');throw error;}
    } catch {
      await rm(published,{force:true});
      this.db.prepare("UPDATE game_transfers SET status=?,file_id=NULL WHERE id=? AND status='running'").run(signal.aborted?'cancelled':'failed',id);
    } finally { await rm(staged,{force:true}); }
  }

  async cancel(id: string) {
    const running=this.active.get(this.key(id));
    if (!running) throw contentError('VERSION_CONFLICT',409);
    running.controller.abort(); await running.done;
  }

  remove(id: string) {
    if (this.active.has(this.key(id))) throw contentError('VERSION_CONFLICT',409);
    if (!this.db.prepare('DELETE FROM game_transfers WHERE id=?').run(id).changes) throw contentError('NOT_FOUND',404);
  }

  async file(id: string) {
    const row=this.db.prepare('SELECT filename,bytes FROM game_download_files WHERE id=?').get(this.key(id));
    if (!row) throw contentError('NOT_FOUND',404);
    const file=await open(join(this.directory,id),constants.O_RDONLY | constants.O_NOFOLLOW).catch(()=>{throw contentError('NOT_FOUND',404);});
    try {
      const info=await file.stat();
      if (!info.isFile() || info.size!==Number(row.bytes)) throw contentError('NOT_FOUND',404);
      return {file,filename:String(row.filename),bytes:info.size};
    } catch(error) {await file.close();throw error;}
  }

  async close() {
    const running=[...this.active.values()];
    for (const item of running) item.controller.abort();
    await Promise.all(running.map(item=>item.done));
  }
}
