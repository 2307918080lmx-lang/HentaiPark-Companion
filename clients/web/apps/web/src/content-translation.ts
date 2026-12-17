import { request } from './api.js';

const completed = new Map<string, string>();

export async function translateContent(text: string, locale: string, signal: AbortSignal, progress?: (text: string) => void) {
  const key = JSON.stringify([locale, text]);
  const cached = completed.get(key);
  if (cached !== undefined) return cached;
  const chunks: string[] = [];
  let segment = '';
  for (const point of text) {
    if (segment.length + point.length > 1000) {
      chunks.push(segment);
      segment = '';
    }
    segment += point;
  }
  if (segment) chunks.push(segment);
  let output = '';
  for (const chunk of chunks) {
    const result = await request<{text: string}>('/api/v1/translate', {
      method: 'POST', body: JSON.stringify({text: chunk, locale, confirmed: true}), signal,
    });
    signal.throwIfAborted();
    output += result.text;
    progress?.(output);
  }
  if (completed.size >= 64) completed.delete(completed.keys().next().value!);
  completed.set(key, output);
  return output;
}
