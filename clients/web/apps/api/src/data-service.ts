import type { DatabaseSync } from 'node:sqlite';
import { createHash, randomUUID } from 'node:crypto';
import {
  createReadStream,
  existsSync,
  mkdirSync,
  lstatSync,
  openSync,
  closeSync,
  readdirSync,
  rmdirSync,
  readFileSync,
  rmSync,
  statSync,
  writeFileSync,
} from 'node:fs';
import { open, realpath } from 'node:fs/promises';
import { checkRawZipBudget, streamRawZip } from './raw-zip.js';
import { dirname, isAbsolute, join, relative, resolve, sep } from 'node:path';
import type { FastifyInstance, FastifyReply } from 'fastify';
import { sourceContract } from '@hentai-park/source-contract';
import type { WebDaemon } from './daemon.js';
import {
  buildComicInfoXml,
  createArchive,
  createCbz,
  createComicPdf,
  imageExtension,
  readCbzWithMetadata,
  type ComicInfoMetadata,
  type ImageFile,
} from './comic-transfer.js';

type Row = Record<string, unknown>;

const fail = (code = 'BAD_REQUEST', statusCode = 400) =>
  Object.assign(new Error(code), { code, statusCode, publicError: true, causeCategory: 'validation' });
const text = (value: unknown, max = 512) => {
  if (typeof value !== 'string' || !value || value.length > max || /[\u0000-\u001f]/.test(value)) throw fail();
  return value;
};

function sanitizeFilename(input: string, fallback = 'comic'): string {
  const cleaned = input.replace(/[<>:"/\\|?*\u0000-\u001f]+/g, '_').trim().slice(0, 120);
  return cleaned || fallback;
}

export function markContentRead(db: DatabaseSync, ids: string[]) {
  if (!Array.isArray(ids) || !ids.length || ids.length > 500) throw fail();
  const now = new Date().toISOString();
  db.exec('SAVEPOINT content_read');
  try {
    for (const id of ids) {
      text(id);
      if (!db.prepare('SELECT 1 FROM subscription_events WHERE event_id=?').get(id)) throw fail('NOT_FOUND', 404);
      db.prepare('INSERT OR IGNORE INTO event_read_states VALUES(?,?)').run(id, now);
    }
    db.exec('RELEASE content_read');
  } catch (error) {
    db.exec('ROLLBACK TO content_read;RELEASE content_read');
    throw error;
  }
  return { eventIds: ids, readAt: now };
}

export function subscriptionUnread(db: DatabaseSync) {
  const ids = db
    .prepare(
      'SELECT se.event_id FROM subscription_events se LEFT JOIN event_read_states rs ON rs.event_id=se.event_id WHERE rs.event_id IS NULL ORDER BY observed_at',
    )
    .all()
    .map((row) => String(row.event_id));
  return { unreadCount: ids.length, unreadEventIds: ids.slice(0, 500) };
}

function dataMutation(
  db: DatabaseSync,
  request: { url: string; body: unknown; headers: Record<string, unknown> },
  action: () => unknown,
) {
  const body = request.body && typeof request.body === 'object' && !Buffer.isBuffer(request.body) ? (request.body as Row) : undefined;
  const key = text(body?.requestKey ?? request.headers['idempotency-key'], 128);
  const operation = request.url.split('?')[0]!;
  const fingerprint = Buffer.isBuffer(request.body)
    ? createHash('sha256').update(request.body).digest('hex')
    : createHash('sha256').update(JSON.stringify(body ?? {})).digest('hex');
  db.exec('SAVEPOINT data_mutation');
  try {
    const prior = db.prepare('SELECT * FROM idempotency_records WHERE operation=? AND request_key=?').get(operation, key);
    if (prior) {
      if (prior.request_fingerprint !== fingerprint) throw fail('CONFLICT', 409);
      db.exec('RELEASE data_mutation');
      return JSON.parse(String(prior.response_json));
    }
    const result = action();
    const now = new Date().toISOString();
    const sequence = Number(db.prepare('SELECT COALESCE(MAX(sequence),0)+1 AS n FROM domain_events').get()!.n);
    const eventId = randomUUID();
    const eventVersion = Number(
      db
        .prepare(
          "SELECT COALESCE(MAX(event_version),0)+1 AS n FROM domain_events WHERE aggregate_type='collection' AND aggregate_id='library-management'",
        )
        .get()!.n,
    );
    db.prepare(
      "INSERT INTO domain_events VALUES(?,?,'collection.changed','collection','library-management',?,?,?,?)",
    ).run(eventId, sequence, eventVersion, eventVersion, now, JSON.stringify({ operation }));
    db.prepare('INSERT INTO event_outbox(event_id) VALUES(?)').run(eventId);
    db.prepare('INSERT INTO idempotency_records VALUES(?,?,?,?,?,?)').run(
      operation,
      key,
      fingerprint,
      200,
      JSON.stringify(result),
      now,
    );
    db.exec('RELEASE data_mutation');
    return result;
  } catch (error) {
    db.exec('ROLLBACK TO data_mutation;RELEASE data_mutation');
    throw error;
  }
}

function workComicMetadata(db: DatabaseSync, source: string, workId: string, chapterId?: string): ComicInfoMetadata {
  const work = db.prepare('SELECT * FROM works WHERE source=? AND work_id=?').get(source, workId) as Row | undefined;
  const chapter = chapterId
    ? (db.prepare('SELECT * FROM chapters WHERE source=? AND work_id=? AND chapter_id=?').get(source, workId, chapterId) as Row | undefined)
    : undefined;
  const meta = work?.metadata_json ? (JSON.parse(String(work.metadata_json)) as Row) : {};
  const authors = Array.isArray(meta.authors)
    ? meta.authors.filter((a): a is string => typeof a === 'string').join(', ')
    : typeof meta.author === 'string'
      ? meta.author
      : undefined;
  const tags = Array.isArray(meta.tags)
    ? meta.tags
        .map((t) => (typeof t === 'string' ? t : t && typeof t === 'object' ? String((t as Row).label ?? (t as Row).name ?? '') : ''))
        .filter(Boolean)
        .slice(0, 64)
        .join(', ')
    : undefined;
  return {
    title: chapter?.title ? String(chapter.title) : work?.title ? String(work.title) : workId,
    series: work?.title ? String(work.title) : undefined,
    number: chapter?.sort !== undefined ? String(Number(chapter.sort) + 1) : undefined,
    summary: work?.summary ? String(work.summary) : undefined,
    writer: authors,
    genre: tags,
    web: work?.source_url && !String(work.source_url).includes('local.invalid') ? String(work.source_url) : undefined,
  };
}

function attachmentName(name: string): string {
  const fallback = name.replace(/[^a-zA-Z0-9._-]+/g, '_').replace(/^_+(?=\.)/, 'export');
  const encoded = encodeURIComponent(name).replace(/['()*]/g, (character) =>
    '%' + character.charCodeAt(0).toString(16).toUpperCase());
  return `attachment; filename="${fallback}"; filename*=UTF-8''${encoded}`;
}

function sendComicPdf(reply: FastifyReply, db: DatabaseSync, baseName: string, imageBuffers: Buffer[], pagesPerFile?: number) {
  try {
    const row = db.prepare('SELECT value_json FROM app_settings WHERE key=?').get('pdfPagesPerFile');
    const limit = pagesPerFile ?? (row ? Number(JSON.parse(String(row.value_json))) : 300);
    if (limit > 0 && imageBuffers.length > limit) {
      const volumes: ImageFile[] = [];
      for (let i = 0; i < imageBuffers.length; i += limit) {
        volumes.push({
          name: `${baseName}-${String(volumes.length + 1).padStart(3, '0')}.pdf`,
          bytes: createComicPdf(imageBuffers.slice(i, i + limit)),
        });
      }
      return reply
        .type('application/zip')
        .header('content-disposition', attachmentName(baseName + '-pdf.zip'))
        .send(createArchive(volumes));
    }
    const pdf = createComicPdf(imageBuffers);
    return reply
      .type('application/pdf')
      .header('content-disposition', attachmentName(baseName + '.pdf'))
      .send(pdf);
  } catch {
    throw fail('PDF_REQUIRES_CLIENT_TRANSCODE', 422);
  }
}

export function registerDataRoutes(router: FastifyInstance, options: { db: DatabaseSync; downloadDir: string; daemon: WebDaemon }) {
  const db = options.db;
  const mutate = (action: (request: any) => unknown) => (request: any) =>
    dataMutation(db, request, () => action(request));

  // Accept raw binary archive uploads for zero-Base64 .cbz / .parkbak import
  router.addContentTypeParser(
    ['application/vnd.comicbook+zip', 'application/zip', 'application/octet-stream', 'application/gzip'],
    { parseAs: 'buffer', bodyLimit: 256 * 1024 * 1024 },
    (_req, body, done) => done(null, body),
  );

  // Legacy client-rendered export (preserved for transformed/unscrambled comic pages when needed)
  router.post('/data-transfer/export', { bodyLimit: 180 * 1024 * 1024 }, async (request, reply) => {
    const body = request.body as Row;
    if (!Array.isArray(body?.pages) || !body.pages.length || body.pages.length > 1000) throw fail();
    let total = 0;
    const images = body.pages.map((value) => {
      const encoded = text(value, 28 * 1024 * 1024);
      if (!/^[A-Za-z0-9+/]+={0,2}$/.test(encoded)) throw fail();
      const bytes = Buffer.from(encoded, 'base64');
      if (bytes.length > 20 * 1024 * 1024 || (total += bytes.length) > 128 * 1024 * 1024) throw fail();
      return bytes;
    });
    if (!['cbz', 'pdf'].includes(String(body.format))) throw fail();
    const meta: ComicInfoMetadata | undefined =
      typeof body.title === 'string' ? { title: body.title.slice(0, 512) } : undefined;
    const row = db.prepare('SELECT value_json FROM app_settings WHERE key=?').get('pdfPagesPerFile');
    const limit = row ? Number(JSON.parse(String(row.value_json))) : 300;
    if (body.format === 'pdf' && limit > 0 && images.length > limit) {
      const files = [];
      for (let i = 0; i < images.length; i += limit) {
        files.push({
          name: 'comic-' + String(files.length + 1).padStart(3, '0') + '.pdf',
          bytes: createComicPdf(images.slice(i, i + limit)),
        });
      }
      return reply
        .type('application/zip')
        .header('content-disposition', 'attachment; filename="comic-pdf.zip"')
        .send(createArchive(files));
    }
    const bytes = body.format === 'pdf' ? createComicPdf(images) : createCbz(images, meta);
    return reply
      .type(body.format === 'pdf' ? 'application/pdf' : 'application/vnd.comicbook+zip')
      .header('content-disposition', 'attachment; filename="comic.' + body.format + '"')
      .send(bytes);
  });

  // Server-side zero-reencode lossless export directly from downloaded task files!
  router.get('/downloads/:taskId/export', async (request, reply) => {
    const p = request.params as Row;
    const q = (request.query ?? {}) as Row;
    const taskId = text(p.taskId, 4096);
    const format = String(q.format ?? 'cbz').toLowerCase();
    if (!['cbz', 'pdf', 'raw'].includes(format)) throw fail('BAD_REQUEST', 400);

    const task = db.prepare("SELECT * FROM download_tasks WHERE task_id=? AND status='completed'").get(taskId) as Row | undefined;
    if (!task) throw fail('NOT_FOUND', 404);
    const files = db.prepare("SELECT * FROM download_files WHERE task_id=? AND status='completed' ORDER BY id").all(taskId) as Row[];
    files.sort((a, b) => Number(String(a.resource_key).split(':').at(-1)) - Number(String(b.resource_key).split(':').at(-1)));
    if (!files.length) throw fail('NOT_FOUND', 404);

    const root = await realpath(options.downloadDir);
    const verifiedPaths: Array<{ path: string; meta: Row; bytesCount: number; dev:number; ino:number }> = [];
    for (const file of files) {
      if (!file.path || !existsSync(String(file.path))) throw fail('NOT_FOUND', 404);
      const actual = await realpath(String(file.path));
      const rel = relative(root, actual);
      if (rel.startsWith('..') || isAbsolute(rel)) throw fail('BLOCKED', 403);
      const stat = statSync(actual);
      if (!stat.isFile() || stat.size !== Number(file.bytes)) throw fail('OFFLINE_FILE_CHANGED', 409);
      verifiedPaths.push({ path: actual, meta: JSON.parse(String(file.metadata_json ?? '{}')), bytesCount: stat.size, dev:stat.dev, ino:stat.ino });
    }

    const comicMeta = workComicMetadata(db, String(task.source), String(task.work_id), String(task.chapter_id));
    const baseName = sanitizeFilename(
      comicMeta.series && comicMeta.title && comicMeta.series !== comicMeta.title
        ? `${comicMeta.series} - ${comicMeta.title}`
        : (comicMeta.title ?? String(task.work_id)),
    );

    if (format === 'raw') {
      const single = verifiedPaths.find((f) => ['video', 'audio', 'novel', 'script', 'attachment'].includes(String(f.meta.kind))) ?? verifiedPaths[0]!;
      if (verifiedPaths.length === 1) {
        const ext =
          single.meta.kind === 'video'
            ? 'mp4'
            : single.meta.kind === 'audio'
              ? String(single.meta.format ?? 'mp3')
              : single.meta.kind === 'novel'
                ? 'txt'
                : 'bin';
        if (single.meta.kind === 'novel') {
          const parsed = JSON.parse(readFileSync(single.path, 'utf8')) as { title?: string; paragraphs?: string[] };
          const plain = [parsed.title ?? '', ...(parsed.paragraphs ?? [])].filter(Boolean).join('\n\n');
          return reply
            .type('text/plain; charset=utf-8')
            .header('content-disposition', attachmentName(baseName + '.txt'))
            .send(plain);
        }
        return reply
          .type('application/octet-stream')
          .header('content-length', single.bytesCount)
          .header('content-disposition', attachmentName(baseName + '.' + ext))
          .send(createReadStream(single.path));
      }
      // Multiple raw files (e.g. HLS or image folder) -> archive as .zip
      const manifest = verifiedPaths.find(file => file.meta.kind === 'manifest');
      const names = new Set<string>();
      checkRawZipBudget(verifiedPaths.map(f => f.bytesCount));
      async function openVerified(f: typeof verifiedPaths[number]) {
        const fd = await open(f.path, 'r');
        try {
          const stat = await fd.stat();
          if (!stat.isFile() || stat.dev !== f.dev || stat.ino !== f.ino || stat.size !== f.bytesCount)
            throw fail('OFFLINE_FILE_CHANGED', 409);
          return fd;
        } catch (error) { await fd.close(); throw error; }
      }
      const entries = [];
      for (const [idx, f] of verifiedPaths.entries()) {
        let name: string;
        if (manifest) name = relative(dirname(manifest.path), f.path).split(sep).join('/');
        else {
          let ext = 'bin';
          if (f.meta.kind === 'image') {
            const fd = await openVerified(f);
            try {
              const head = Buffer.alloc(12);
              const { bytesRead } = await fd.read(head, 0, head.length, 0);
              ext = imageExtension(head.subarray(0, bytesRead));
            } finally { await fd.close(); }
          }
          name = String(idx + 1).padStart(6, '0') + '.' + ext;
        }
        if (!name.split('/').every(part => /^[a-z0-9][a-z0-9._-]*$/i.test(part)) || names.has(name.toLowerCase()))
          throw fail('OFFLINE_FILE_CHANGED', 409);
        names.add(name.toLowerCase());
        entries.push({ name, size:f.bytesCount, chunks:async function* () {
          const fd = await openVerified(f);
          try { yield* fd.createReadStream({ autoClose:false }); } finally { await fd.close(); }
        } });
      }
      const archive = streamRawZip(entries);
      return reply.type('application/zip').header('content-length', archive.length)
        .header('content-disposition', attachmentName(baseName + '.zip')).send(archive.stream);
    }

    const imageBuffers = verifiedPaths
      .filter((f) => f.meta.kind === 'image')
      .map((f) => readFileSync(f.path));
    if (!imageBuffers.length) throw fail('UNSUPPORTED', 422);

    if (format === 'cbz') {
      const cbz = createCbz(imageBuffers, comicMeta);
      return reply
        .type('application/vnd.comicbook+zip')
        .header('content-disposition', attachmentName(baseName + '.cbz'))
        .send(cbz);
    }

    return sendComicPdf(reply, db, baseName, imageBuffers);
  });

  // 成品按章节顺序读取；遇到缺页时保留原任务，允许修复后重新导出。
  router.get('/works/:source/:workId/export', {
    errorHandler(error, request, reply) {
      if (request.method !== 'GET' || !request.headers.accept?.includes('text/html')) throw error;
      const { source, workId } = request.params as Record<string, string>;
      const format = (request.query as Row).format ?? 'cbz';
      if (!source || !workId || (format !== 'cbz' && format !== 'pdf')) throw error;
      const recovery = new URLSearchParams({ exportSource: source, exportWork: workId, exportFormat: format });
      const split = (request.query as Row).pagesPerFile;
      if (format === 'pdf' && typeof split === 'string' && /^\d{1,4}$/.test(split) && Number(split) <= 5000)
        recovery.set('pagesPerFile', split);
      for (const key of ['status', 'kind', 'q', 'source']) {
        const value = (request.query as Row)[key];
        if (typeof value === 'string' && value.length <= 512) recovery.set(key, value);
      }
      return reply.header('cache-control', 'private, no-store').redirect('/downloads?' + recovery, 303);
    },
  }, async (request, reply) => {
    const p = request.params as Row;
    const source = text(p.source, 100);
    const workId = text(p.workId, 512);
    const query = request.query as Row;
    const format = String(query.format ?? 'cbz').toLowerCase();
    if (format !== 'pdf' && format !== 'cbz') throw fail('BAD_REQUEST', 400);
    let pagesPerFile: number | undefined;
    if (query.pagesPerFile !== undefined) {
      if (format !== 'pdf' || typeof query.pagesPerFile !== 'string' || !/^\d{1,4}$/.test(query.pagesPerFile) || Number(query.pagesPerFile) > 5000)
        throw fail('BAD_REQUEST', 400);
      pagesPerFile = Number(query.pagesPerFile);
    }
    const tasks = db
      .prepare(
        "SELECT t.*, COALESCE(c.sort, 0) AS chapter_sort, COALESCE(c.title, t.chapter_id) AS chapter_title FROM download_tasks t LEFT JOIN chapters c ON c.source=t.source AND c.work_id=t.work_id AND c.chapter_id=t.chapter_id WHERE t.source=? AND t.work_id=? AND t.status='completed' ORDER BY chapter_sort, t.created_at",
      )
      .all(source, workId) as Row[];
    if (!tasks.length) throw fail('NOT_FOUND', 404);
    const root = await realpath(options.downloadDir);
    const archiveEntries: ImageFile[] = [];
    let totalBytes = 0;
    for (const [cIdx, task] of tasks.entries()) {
      const files = db
        .prepare("SELECT * FROM download_files WHERE task_id=? AND status='completed' ORDER BY id")
        .all(String(task.task_id)) as Row[];
      files.sort((a, b) => Number(String(a.resource_key).split(':').at(-1)) - Number(String(b.resource_key).split(':').at(-1)));
      const prefix = tasks.length > 1 ? `${String(cIdx + 1).padStart(3, '0')}-${sanitizeFilename(String(task.chapter_title), 'ch')}/` : '';
      let pIdx = 0;
      for (const file of files) {
        const meta = JSON.parse(String(file.metadata_json ?? '{}'));
        if (meta.kind !== 'image') continue;
        if (!file.path || !existsSync(String(file.path))) throw fail('NOT_FOUND', 404);
        const actual = await realpath(String(file.path));
        const rel = relative(root, actual);
        if (rel.startsWith('..') || isAbsolute(rel)) throw fail('BLOCKED', 403);
        const size = statSync(actual).size;
        if (size !== Number(file.bytes)) throw fail('OFFLINE_FILE_CHANGED', 409);
        totalBytes += size;
        if (totalBytes > 512 * 1024 * 1024) throw fail('RESOURCE_LIMIT', 413);
        const bytes = readFileSync(actual);
        if (bytes.length !== size || (file.sha256 && createHash('sha256').update(bytes).digest('hex') !== file.sha256)) {
          throw fail('OFFLINE_FILE_CHANGED', 409);
        }
        archiveEntries.push({
          name: `${prefix}${String(++pIdx).padStart(6, '0')}.${imageExtension(bytes)}`,
          bytes,
        });
      }
      if (!pIdx) throw fail('NOT_FOUND', 404);
    }
    const meta = workComicMetadata(db, source, workId);
    const baseName = sanitizeFilename(meta.series ?? meta.title ?? workId);
    if (format === 'pdf') return sendComicPdf(reply, db, baseName, archiveEntries.map((entry) => entry.bytes), pagesPerFile);
    archiveEntries.unshift({
      name: 'ComicInfo.xml',
      bytes: buildComicInfoXml({ ...meta, pageCount: archiveEntries.length }),
    });
    return reply
      .type('application/vnd.comicbook+zip')
      .header('content-disposition', attachmentName(baseName + '.cbz'))
      .send(createArchive(archiveEntries));
  });

  // CBZ import supporting both binary Buffer upload and JSON contentBase64, parsing ComicInfo.xml & cover!
  router.post(
    '/data-transfer/import-cbz',
    { bodyLimit: 256 * 1024 * 1024 },
    mutate((request) => {
      let archive: Buffer;
      let explicitTitle: string | undefined;
      let filenameTitle: string | undefined;
      if (Buffer.isBuffer(request.body)) {
        archive = request.body;
        const headerTitle = (value: unknown) => {
          if (typeof value !== 'string' || !value) return undefined;
          try {
            return decodeURIComponent(value).slice(0, 2048);
          } catch {
            return value.slice(0, 2048);
          }
        };
        explicitTitle = headerTitle(request.headers['x-comic-title']);
        filenameTitle = headerTitle(request.headers['x-comic-filename']);
      } else {
        const body = request.body as Row;
        const encoded = text(body?.contentBase64, 256 * 1024 * 1024);
        if (!/^[A-Za-z0-9+/]+={0,2}$/.test(encoded)) throw fail();
        archive = Buffer.from(encoded, 'base64');
        if (typeof body.title === 'string' && body.title) explicitTitle = text(body.title, 2048);
      }

      const { files, metadata: comicInfo } = readCbzWithMetadata(archive);
      const id = createHash('sha256').update(archive).digest('hex');
      const source = '_local';
      const resourceKey = 'download:' + JSON.stringify([source, id, '_', 'original']);
      const taskId = resourceKey;
      const existing = db.prepare('SELECT source,work_id,status,failure_code,completed_count,total_count FROM download_tasks WHERE task_id=?').get(taskId);
      if (existing && (existing.source !== source || existing.work_id !== id ||
          (existing.status !== 'completed' && existing.failure_code !== 'BACKUP_FILES_NOT_INCLUDED'))) throw fail('CONFLICT', 409);

      const root = resolve(options.downloadDir);
      const folder = resolve(root, createHash('sha256').update(taskId).digest('hex'));
      if (relative(root, folder).startsWith('..') || folder === root) throw fail('BLOCKED', 403);
      mkdirSync(root, { recursive: true });
      const newFolder = !existsSync(folder);
      const createdFiles: string[] = [];
      if (newFolder) {
        mkdirSync(folder);
      } else {
        const expected = new Set(files.map((_, index) => String(index).padStart(6, '0') + '.bin'));
        if (!lstatSync(folder).isDirectory() || readdirSync(folder).some(name => !expected.has(name))) throw fail('CONFLICT', 409);
        if (existing?.status === 'completed' && existing.completed_count === files.length && existing.total_count === files.length) {
          const rows = db.prepare('SELECT resource_key,path,status,bytes FROM download_files WHERE task_id=?').all(taskId);
          const known = new Map(rows.map(row => [row.resource_key,row]));
          if (rows.length === files.length && files.every((file, index) => {
            const row = known.get(resourceKey + ':file:' + index);
            const path = join(folder, String(index).padStart(6, '0') + '.bin');
            return row?.status === 'completed' && row.path === path && row.bytes === file.bytes.length &&
              existsSync(path) && lstatSync(path).isFile() && readFileSync(path).equals(file.bytes);
          })) return { taskId, workId:id, source };
        }
      }

      try {
        const now = new Date().toISOString();
        const title = explicitTitle || comicInfo?.title || comicInfo?.series || filenameTitle || '本地漫画';
        const summary = comicInfo?.summary ?? null;
        const workMeta: Row = {};
        if (comicInfo?.writer) {
          workMeta.authors = comicInfo.writer.split(',').map((s) => s.trim()).filter(Boolean);
        }
        const tags = [comicInfo?.genre, comicInfo?.tags].flatMap(value =>
          value?.split(',').map(label => label.trim()).filter(Boolean) ?? []);
        if (tags.length) workMeta.tags = [...new Set(tags)].map(label => ({ label, source }));
        const hasSha256Col = db
          .prepare('PRAGMA table_info(download_files)')
          .all()
          .some((col) => (col as { name?: string }).name === 'sha256');

        db.prepare(
          'INSERT INTO works(source,work_id,title,summary,media_kind,category,source_url,capability_json,updated_at,metadata_json) VALUES(?,?,?,?,?,?,?,?,?,?) ON CONFLICT(source,work_id) DO NOTHING',
        ).run(
          source,
          id,
          title,
          summary,
          'comic',
          'other',
          'https://local.invalid/' + id,
          JSON.stringify({ chapter: true, detail: true }),
          now,
          JSON.stringify(workMeta),
        );
        db.prepare('INSERT INTO chapters(source,work_id,chapter_id,title,sort) VALUES(?,?,?,?,0) ON CONFLICT(source,work_id,chapter_id) DO NOTHING').run(
          source,
          id,
          '_',
          title,
        );
        db.prepare(
          "INSERT INTO download_tasks(task_id,source,work_id,chapter_id,variant,resource_key,idempotency_key,status,completed_count,total_count,bytes,created_at,updated_at) VALUES(?,?,?,'_','original',?,?,'completed',?,?,?,?,?) ON CONFLICT(task_id) DO UPDATE SET status='completed',completed_count=excluded.completed_count,total_count=excluded.total_count,bytes=excluded.bytes,failure_code=NULL,speed=NULL,updated_at=excluded.updated_at,version=download_tasks.version+1",
        ).run(
          taskId,
          source,
          id,
          resourceKey,
          randomUUID(),
          files.length,
          files.length,
          files.reduce((n, file) => n + file.bytes.length, 0),
          now,
          now,
        );
        // Restore metadata and page rows atomically inside dataMutation's savepoint.
        if (existing) db.prepare('DELETE FROM download_files WHERE task_id=?').run(taskId);
        const hashes: Row = {};
        files.forEach((file, index) => {
          const path = join(folder, String(index).padStart(6, '0') + '.bin');
          const key = resourceKey + ':file:' + index;
          const digest = createHash('sha256').update(file.bytes).digest('hex');
          if (existsSync(path)) {
            const stat = lstatSync(path);
            if (!stat.isFile() || stat.size !== file.bytes.length || !readFileSync(path).equals(file.bytes)) throw fail('CONFLICT', 409);
          } else {
            const fd = openSync(path, 'wx');
            createdFiles.push(path);
            try { writeFileSync(fd, file.bytes); } finally { closeSync(fd); }
          }
          hashes[key] = digest;
          if (hasSha256Col) {
            db.prepare(
              "INSERT INTO download_files(task_id,resource_key,path,status,bytes,created_at,updated_at,metadata_json,sha256) VALUES(?,?,?,'completed',?,?,?,?,?)",
            ).run(taskId, key, path, file.bytes.length, now, now, JSON.stringify({ kind: 'image' }), digest);
          } else {
            db.prepare(
              "INSERT INTO download_files(task_id,resource_key,path,status,bytes,created_at,updated_at,metadata_json) VALUES(?,?,?,'completed',?,?,?,?)",
            ).run(taskId, key, path, file.bytes.length, now, now, JSON.stringify({ kind: 'image' }));
          }
        });
        db.prepare('INSERT INTO restore_checkpoints(task_id,checkpoint_json,updated_at) VALUES(?,?,?) ON CONFLICT(task_id) DO UPDATE SET checkpoint_json=excluded.checkpoint_json,updated_at=excluded.updated_at').run(
          taskId,
          JSON.stringify({ hashes }),
          now,
        );
        return { taskId, workId: id, source, title, pageCount: files.length };
      } catch (error) {
        for (const path of createdFiles) rmSync(path, { force: true });
        if (newFolder && readdirSync(folder).length === 0) rmdirSync(folder);
        throw error;
      }
    }),
  );

  router.get('/categories', async () => ({ items: db.prepare('SELECT * FROM categories ORDER BY sort,id').all() }));
  router.post(
    '/categories',
    mutate((request) => {
      const body = request.body as Row;
      const name = text(body?.name, 128).trim();
      if (!name) throw fail();
      const now = new Date().toISOString();
      const id = randomUUID();
      db.prepare(
        'INSERT INTO categories(id,name,sort,created_at,updated_at) VALUES(?,?,(SELECT COALESCE(MAX(sort),0)+1 FROM categories),?,?)',
      ).run(id, name, now, now);
      return db.prepare('SELECT * FROM categories WHERE id=?').get(id);
    }),
  );
  router.patch(
    '/categories/:id',
    mutate((request) => {
      const id = text((request.params as Row).id);
      const body = request.body as Row;
      const current = db.prepare('SELECT * FROM categories WHERE id=?').get(id);
      if (!current) throw fail('NOT_FOUND', 404);
      if (body.version !== current.version) throw fail('CONFLICT', 409);
      const name = body.name === undefined ? String(current.name) : text(body.name, 128).trim();
      let sort = body.sort === undefined ? Number(current.sort) : Number(body.sort);
      if (!name || !Number.isFinite(sort)) throw fail();
      const now = new Date().toISOString();
      if (body.moveBefore !== undefined) {
        if (body.sort !== undefined) throw fail();
        const previousId = text(body.moveBefore);
        const ordered = db.prepare('SELECT id,sort,version FROM categories ORDER BY sort,id').all();
        const index = ordered.findIndex(row => row.id === id);
        const previous = ordered[index - 1];
        if (!previous || previous.id !== previousId || previous.version !== body.previousVersion) throw fail('CONFLICT', 409);
        [ordered[index - 1], ordered[index]] = [ordered[index], previous];
        const update = db.prepare('UPDATE categories SET sort=?,updated_at=?,version=version+1 WHERE id=?');
        for (const [position, row] of ordered.entries()) {
          const rank = position + 1;
          if (row.id === id) sort = rank;
          else if (row.sort !== rank) update.run(rank, now, row.id);
        }
      }
      db.prepare('UPDATE categories SET name=?,sort=?,updated_at=?,version=version+1 WHERE id=?').run(
        name,
        sort,
        now,
        id,
      );
      return db.prepare('SELECT * FROM categories WHERE id=?').get(id);
    }),
  );
  router.delete(
    '/categories/:id',
    mutate((request) => {
      const id = text((request.params as Row).id);
      const current = db.prepare('SELECT version FROM categories WHERE id=?').get(id);
      if (!current) throw fail('NOT_FOUND', 404);
      if ((request.body as Row)?.version !== current.version) throw fail('CONFLICT', 409);
      db.exec('SAVEPOINT category_delete');
      try {
        for (const row of db.prepare('SELECT source,work_id,category_ids_json FROM work_collections').all()) {
          const ids = JSON.parse(String(row.category_ids_json)) as string[];
          if (ids.includes(id)) {
            db.prepare(
              'UPDATE work_collections SET category_ids_json=?,version=version+1,updated_at=? WHERE source=? AND work_id=?',
            ).run(
              JSON.stringify(ids.filter((value) => value !== id)),
              new Date().toISOString(),
              row.source,
              row.work_id,
            );
          }
        }
        db.prepare('DELETE FROM categories WHERE id=?').run(id);
        db.exec('RELEASE category_delete');
      } catch (error) {
        db.exec('ROLLBACK TO category_delete;RELEASE category_delete');
        throw error;
      }
      return { deleted: true };
    }),
  );
  router.delete(
    '/history',
    mutate((request) => {
      const body = request.body as Row;
      if (body?.scope !== undefined) {
        const scope = body.scope as Row;
        if (!scope || typeof scope !== 'object' || Array.isArray(scope) ||
            body.all !== undefined || body.before !== undefined || body.scopeKeys !== undefined ||
            Object.keys(scope).some(key => key !== 'source' && key !== 'categories') ||
            (scope.source === undefined && scope.categories === undefined)) throw fail();
        const filters: string[] = [];
        const values: string[] = [];
        if (scope.source !== undefined) {
          filters.push('source=?');
          values.push(text(scope.source));
        }
        if (scope.categories !== undefined) {
          const categories = scope.categories;
          if (!Array.isArray(categories) || categories.some(key => !sourceContract.categories.includes(key))) throw fail();
          filters.push('EXISTS (SELECT 1 FROM works w WHERE w.source=history.source AND w.work_id=history.work_id AND w.category IN (SELECT value FROM json_each(?)))');
          values.push(JSON.stringify(categories));
        }
        db.prepare('DELETE FROM history WHERE ' + filters.join(' AND ')).run(...values);
        return { deleted: true };
      }
      if (!body || (!Array.isArray(body.scopeKeys) && body.before === undefined && body.all !== true)) throw fail();
      if (Array.isArray(body.scopeKeys)) {
        if (body.scopeKeys.length > 1000) throw fail();
        for (const id of body.scopeKeys) db.prepare('DELETE FROM history WHERE scope_key=?').run(text(id, 4096));
      } else if (body.before !== undefined) {
        const before = text(body.before);
        if (!Number.isFinite(Date.parse(before))) throw fail();
        db.prepare('DELETE FROM history WHERE updated_at<?').run(before);
      } else db.prepare('DELETE FROM history').run();
      return { deleted: true };
    }),
  );

  router.get('/subscription-events', async request => {
    const query = request.query as Row;
    const limit = Number(query.limit ?? 500);
    if (!Number.isInteger(limit) || limit < 1 || limit > 500) throw fail();
    const eventId = query.eventId === undefined ? null : text(query.eventId, 128);
    let time: string | null = null;
    let lastId = '';
    if (query.cursor !== undefined) {
      try {
        const pair: unknown = JSON.parse(Buffer.from(text(query.cursor, 8192), 'base64url').toString());
        if (!Array.isArray(pair) || pair.length !== 2 || !pair.every(x => typeof x === 'string' && x.length)) throw fail();
        [time, lastId] = pair as [string, string];
      } catch { throw fail(); }
    }
    const rows = db
      .prepare(
        `SELECT se.*,s.source,CASE WHEN rs.event_id IS NULL THEN 1 ELSE 0 END AS unread FROM subscription_events se
         JOIN subscriptions s ON s.subscription_id=se.subscription_id
         LEFT JOIN event_read_states rs ON rs.event_id=se.event_id
         WHERE (?=0 OR rs.event_id IS NULL) AND (? IS NULL OR (se.observed_at,se.event_id)<(?,?))
         ${eventId === null ? '' : 'AND se.event_id=?'}
         ORDER BY se.observed_at DESC,se.event_id DESC LIMIT ?`,
      )
      .all(query.unread === '1' ? 1 : 0, time, time, lastId, ...(eventId === null ? [] : [eventId]), limit + 1) as Row[];
    const hasNext = rows.length > limit;
    if (hasNext) rows.pop();
    const targetsByEvent = new Map<string, string[]>();
    if (rows.length) {
      const ids = rows.map((r) => String(r.event_id));
      const placeholders = ids.map(() => '?').join(',');
      const targetRows = db
        .prepare(`SELECT event_id, subscription_id FROM subscription_event_targets WHERE event_id IN (${placeholders})`)
        .all(...ids) as Row[];
      for (const tr of targetRows) {
        const eid = String(tr.event_id);
        const list = targetsByEvent.get(eid) ?? [];
        list.push(String(tr.subscription_id));
        targetsByEvent.set(eid, list);
      }
    }
    return {
      nextCursor: hasNext ? Buffer.from(JSON.stringify([rows.at(-1)!.observed_at, rows.at(-1)!.event_id])).toString('base64url') : null,
      items: rows.map((row) => ({
        ...row,
        ...JSON.parse(String(row.payload_json ?? '{}')),
        source: row.source,
        event_id: row.event_id,
        unread: row.unread,
        targets: targetsByEvent.get(String(row.event_id)) ?? [],
      })),
    };
  });

  router.post('/subscription-events/read-all', mutate(() => {
    const count = db.prepare(`INSERT OR IGNORE INTO event_read_states(event_id,read_at)
      SELECT event_id,? FROM subscription_events`).run(new Date().toISOString()).changes;
    return { count };
  }));
  router.delete('/subscription-events', mutate(request => {
    const body = request.body as Row;
    const all = body.all === true;
    if (all && body.eventId !== undefined) throw fail();
    const id = all ? null : text(body.eventId);
    db.prepare(`DELETE FROM event_read_states WHERE event_id IN (
      SELECT event_id FROM subscription_events WHERE ? IS NULL OR event_id=?)`).run(id, id);
    const count = db.prepare('DELETE FROM subscription_events WHERE ? IS NULL OR event_id=?').run(id, id).changes;
    return { count };
  }));

  router.get('/novel-notes/:source/:workId/:chapterId', async (request) => {
    const p = request.params as Row;
    return {
      items: db
        .prepare('SELECT *,end_offset AS endOffset FROM novel_notes WHERE source=? AND work_id=? AND chapter_id=? ORDER BY offset')
        .all(text(p.source), text(p.workId), text(p.chapterId)),
    };
  });
  router.post(
    '/novel-notes/:source/:workId/:chapterId',
    mutate((request) => {
      const p = request.params as Row;
      const b = request.body as Row;
      const start = Number(b.offset);
      const end = Number(b.endOffset ?? start);
      if (
        !Number.isSafeInteger(start) ||
        start < 0 ||
        !Number.isSafeInteger(end) ||
        end < start ||
        typeof b.quote !== 'string' ||
        b.quote.length > 20000 ||
        typeof b.note !== 'string' ||
        b.note.length > 20000
      ) {
        throw fail();
      }
      const chapter = db
        .prepare(
          'SELECT c.node_metadata_json,w.media_kind FROM chapters c JOIN works w ON w.source=c.source AND w.work_id=c.work_id WHERE c.source=? AND c.work_id=? AND c.chapter_id=?',
        )
        .get(text(p.source), text(p.workId), text(p.chapterId));
      if (!chapter) throw fail('NOT_FOUND', 404);
      const length = Number(JSON.parse(String(chapter.node_metadata_json ?? '{}')).textLength);
      if (chapter.media_kind !== 'novel' || !Number.isSafeInteger(length) || end > length) throw fail();
      const id = randomUUID();
      const now = new Date().toISOString();
      db.prepare(
        'INSERT INTO novel_notes(id,source,work_id,chapter_id,offset,end_offset,quote,note,bookmark,updated_at) VALUES(?,?,?,?,?,?,?,?,?,?)',
      ).run(id, text(p.source), text(p.workId), text(p.chapterId), start, end, b.quote, b.note, b.bookmark === true ? 1 : 0, now);
      return db.prepare('SELECT *,end_offset AS endOffset FROM novel_notes WHERE id=?').get(id) ?? { id };
    }),
  );
  router.patch('/novel-notes/:source/:workId/:chapterId/:id', mutate((request) => {
    const p = request.params as Row, b = request.body as Row;
    if (typeof b.note !== 'string' || b.note.length > 4000 || typeof b.version !== 'number' ||
        !Number.isSafeInteger(b.version) || b.version < 1) throw fail();
    const identity = [text(p.source), text(p.workId), text(p.chapterId), text(p.id)];
    const existing = db.prepare('SELECT version FROM novel_notes WHERE source=? AND work_id=? AND chapter_id=? AND id=? AND bookmark=0').get(...identity);
    if (!existing) throw fail('NOT_FOUND', 404);
    const changed = db.prepare('UPDATE novel_notes SET note=?,updated_at=?,version=version+1 WHERE source=? AND work_id=? AND chapter_id=? AND id=? AND version=? AND bookmark=0')
      .run(b.note, new Date().toISOString(), ...identity, b.version);
    if (!changed.changes) throw fail('CONFLICT', 409);
    return { note: b.note, version: b.version + 1 };
  }));
  router.delete(
    '/novel-notes/:id',
    mutate((request) => {
      const id = text((request.params as Row).id);
      const existing = db.prepare('SELECT version FROM novel_notes WHERE id=?').get(id);
      if (!existing) throw fail('NOT_FOUND', 404);
      if ((request.body as Row)?.version !== undefined && (request.body as Row)?.version !== existing.version) {
        throw fail('CONFLICT', 409);
      }
      db.prepare('DELETE FROM novel_notes WHERE id=?').run(id);
      return { deleted: true };
    }),
  );

  router.get('/offline/:taskId', async (request, reply) => {
    const id = text((request.params as Row).taskId, 4096);
    const partial = ((request.query ?? {}) as Row).allowIncomplete === 'true';
    return options.daemon.forward(request,reply,'offline/' + encodeURIComponent(id) + (partial ? '?allowIncomplete=true' : ''));
  });

  router.route({
    method: ['GET', 'HEAD'],
    url: '/offline/:taskId/files/:id',
    handler: async (request, reply) => {
      const p = request.params as Row;
      const allowIncomplete = ((request.query ?? {}) as Row).allowIncomplete === 'true';
      const taskId = text(p.taskId, 4096);
      const id = text(p.id, 20);
      if (!/^[0-9]+$/.test(id)) throw fail();
      const path = 'offline/' + encodeURIComponent(taskId) + '/files/' + id;
      return options.daemon.forward(request, reply, path + (allowIncomplete ? '?allowIncomplete=true' : ''));
    },
  });
}
