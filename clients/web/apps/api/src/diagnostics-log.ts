import { appendFile, mkdir, readFile, rename, stat, writeFile } from 'node:fs/promises';
import { dirname } from 'node:path';
import { diagnosticCode, isSourceKey } from '@hentai-park/source-contract';

/**
 * Whitelist-only rolling diagnostic logger aligned with lib/core/diagnostics.dart.
 * Never logs credentials, cookies, tokens, request bodies, raw exception messages,
 * work titles/content, local paths, or signed URLs.
 */
export interface DiagnosticEntryInput {
  level: 'info' | 'warn' | 'error';
  event: string;
  source?: string;
  code?: string;
  status?: number;
  durationMs?: number;
  requestId?: string;
  count?: number;
}

export interface DiagnosticLogEntry extends DiagnosticEntryInput {
  at: string;
}

const EVENTS = new Set(['api.error', 'runtime.ready', 'sourceHost.reapFailed', 'runtime.bootstrapSources', 'worker.error']);
const REQUEST_ID = /^[a-f0-9]{8}-(?:[a-f0-9]{4}-){3}[a-f0-9]{12}$/i;
const TIMESTAMP = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$/;

const MAX_BYTES = 512 * 1024;
const MAX_MEMORY = 300;

function sanitize(input:DiagnosticEntryInput, at:string):DiagnosticLogEntry|undefined {
  if (!input || !EVENTS.has(input.event) || !['info','warn','error'].includes(input.level)) return;
  return {
    at,
    level: input.level,
    event: input.event,
    ...(input.source && isSourceKey(input.source) ? { source: input.source } : {}),
    ...(input.code ? { code: diagnosticCode(input.code, 'UNKNOWN') } : {}),
    ...(typeof input.status === 'number' && Number.isInteger(input.status) && input.status >= 100 && input.status <= 599
      ? { status: input.status }
      : {}),
    ...(typeof input.durationMs === 'number' && Number.isFinite(input.durationMs) && input.durationMs >= 0
      ? { durationMs: Math.round(input.durationMs) }
      : {}),
    ...(input.requestId && REQUEST_ID.test(input.requestId) ? { requestId: input.requestId } : {}),
    ...(typeof input.count === 'number' && Number.isSafeInteger(input.count) && input.count >= 0
      ? { count: input.count }
      : {}),
  };
}

export class DiagnosticsLogger {
  private readonly ring: DiagnosticLogEntry[] = [];
  private writeQueue: Promise<void> = Promise.resolve();

  constructor(private readonly filePath?: string) {}

  record(input: DiagnosticEntryInput): void {
    const entry = sanitize(input, new Date().toISOString());
    if (!entry) return;
    this.ring.push(entry);
    if (this.ring.length > MAX_MEMORY) this.ring.shift();

    if (this.filePath) {
      const target = this.filePath;
      const line = JSON.stringify(entry) + '\n';
      this.writeQueue = this.writeQueue
        .then(async () => {
          await mkdir(dirname(target), { recursive: true });
          const info = await stat(target).catch(() => null);
          if (info && info.size + Buffer.byteLength(line) > MAX_BYTES) {
            await rename(target, `${target}.1`).catch(() => {});
          }
          await appendFile(target, line, 'utf8');
        })
        .catch(() => {});
    }
  }

  async list(limit = 200): Promise<DiagnosticLogEntry[]> {
    await this.writeQueue;
    const bounded = Math.min(Math.max(1, limit), 500);
    if (!this.filePath) return this.ring.slice(-bounded).reverse();
    try {
      const current = await readFile(this.filePath, 'utf8').catch(() => '');
      const previous = await readFile(`${this.filePath}.1`, 'utf8').catch(() => '');
      const lines = `${previous}\n${current}`
        .split(/\r?\n/)
        .filter(Boolean)
        .slice(-bounded);
      const parsed: DiagnosticLogEntry[] = [];
      for (const line of lines) {
        try {
          const item = JSON.parse(line) as DiagnosticLogEntry;
          if (item && typeof item.at === 'string' && TIMESTAMP.test(item.at)) {
            const safe=sanitize(item,item.at);
            if(safe) parsed.push(safe);
          }
        } catch {
          // Ignore truncated line
        }
      }
      return parsed.reverse();
    } catch {
      return this.ring.slice(-bounded).reverse();
    }
  }

  async clear(): Promise<void> {
    this.ring.length = 0;
    await this.writeQueue;
    if (!this.filePath) return;
    const target = this.filePath;
    this.writeQueue = this.writeQueue
      .then(async () => {
        await writeFile(target, '', 'utf8').catch(() => {});
        await writeFile(`${target}.1`, '', 'utf8').catch(() => {});
      })
      .catch(() => {});
    await this.writeQueue;
  }
}
