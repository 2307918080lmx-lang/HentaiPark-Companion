import { api, type Source } from './api.js';

let elapsed: ReadonlyMap<string, number> | undefined;

export function siteResponseTimes() {
  return elapsed;
}

export function clearSiteResponseTimes() {
  elapsed = undefined;
}

export async function measureSiteResponseTimes(sources: Source[], signal: AbortSignal, progress: (done: number, total: number) => void) {
  const sites = sources.filter(({ enabled, installed, manifest }) =>
    enabled && installed !== false && !manifest?.metadataOnly && !manifest?.rankingOnly && !manifest?.reverseSearchOnly &&
    (manifest?.capabilities as Record<string, unknown> | undefined)?.feed === true);
  const queue = sites.values();
  const result = new Map<string, number>();
  let done = 0;
  progress(done, sites.length);
  async function worker() {
    for (const site of queue) {
      signal.throwIfAborted();
      const started = performance.now();
      try {
        const response = await api.discovery({source: site.source, refresh: true, limit: 1},
          AbortSignal.any([signal, AbortSignal.timeout(8000)]));
        if (response.sources.some((source) => source.source === site.source && source.status === 'ready')) {
          result.set(site.source, Math.round(performance.now() - started));
        }
      } catch {
        signal.throwIfAborted();
      }
      progress(++done, sites.length);
    }
  }
  await Promise.all(Array.from({length: Math.min(6, sites.length)}, worker));
  signal.throwIfAborted();
  elapsed = result;
}
