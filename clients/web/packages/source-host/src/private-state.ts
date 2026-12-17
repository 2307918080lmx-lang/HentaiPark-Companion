import { CookieJar } from 'tough-cookie';
import type { PluginManifest } from '@hentai-park/source-contract';
import { hostAllowed } from './transport-policy.js';

export interface PrivateStateOptions { includeAccounts?: boolean; includeCookies?: boolean; }
const invalid = (message: string, code = 'CONFIG') => Object.assign(new Error(message), { code, retryable: false });

export function siteRequestHeaders(settings: Record<string, unknown>): Record<string, string> {
  const raw = settings.siteRequestHeaders ?? '';
  const ua = settings.siteUserAgent ?? '';
  if (typeof raw !== 'string' || raw.length > 16384 || typeof ua !== 'string' ||
      ua.length > 1024 || /[^\x20-\x7e]/.test(ua)) throw invalid('invalid site request settings');
  let parsed: unknown;
  try { parsed = JSON.parse(raw.trim() || '{}'); } catch { throw invalid('invalid site headers'); }
  if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed) || Object.keys(parsed).length > 32) throw invalid('invalid site headers');
  const result: Record<string, string> = Object.create(null);
  for (const [name, value] of Object.entries(parsed)) {
    const key = name.toLowerCase();
    if (!/^[!#$%&'*+.^_\x60|~0-9a-z-]+$/.test(key) || /^(?:proxy-|sec-)/.test(key) || key in result ||
        ['cookie','set-cookie','host','connection','content-length','transfer-encoding','upgrade','te','trailer','user-agent','accept-encoding'].includes(key) ||
        typeof value !== 'string' || /[^\x20-\x7e]/.test(value)) throw invalid('invalid site headers');
    result[key] = value;
  }
  if (ua.trim()) result['user-agent'] = ua.trim();
  return result;
}

export function importCookieHeader(manifest: PluginManifest, jar: CookieJar, text: unknown): CookieJar {
  if (typeof text !== 'string' || text.length > 16384 || /[\x00-\x1f\x7f]/.test(text)) throw invalid('invalid Cookie header');
  const address = [manifest.homepage, manifest.media?.origin]
    .filter((raw): raw is string => typeof raw === 'string' && URL.canParse(raw))
    .map(raw => new URL(raw))
    .find(url => url.protocol === 'https:' && !url.username && !url.password && !url.port && hostAllowed(url.hostname, manifest.domains));
  if (!address) throw invalid('invalid cookie origin');
  const next = CookieJar.deserializeSync(jar.serializeSync()!);
  const names = new Set<string>();
  for (const pair of text.trim().replace(/^cookie:/i,'').split(';')) {
    const match = /^([!#$%&'*+.^_\x60|~0-9a-zA-Z-]+)=([\x21\x23-\x2b\x2d-\x3a\x3c-\x5b\x5d-\x7e]*)$/.exec(pair.trim());
    if (!match || names.has(match[1]!) || names.size >= 128) throw invalid('invalid Cookie header');
    names.add(match[1]!);
    next.setCookieSync(match[1] + '=' + match[2] + '; Secure; Path=/',address.href);
  }
  return next;
}

export function validateSourceSettings(manifest: PluginManifest, value: unknown): asserts value is Record<string, unknown> {
  if (!value || typeof value !== 'object' || Array.isArray(value) || Object.keys(value).length > 128) throw invalid('invalid private settings');
  siteRequestHeaders(value as Record<string, unknown>);
  for (const [key, selected] of Object.entries(value)) {
    const declaration = manifest.settings?.find(item => item.key === key);
    if (!declaration) throw invalid('unknown source setting');
    const choices = declaration.values ?? declaration.options;
    const scalar = (item: unknown) => typeof item === 'string' && item.length <= 4096 && !/[\u0000-\u001f\u007f]/.test(item)
      || typeof item === 'number' && Number.isFinite(item) || typeof item === 'boolean';
    if (declaration.type === 'switch' ? typeof selected !== 'boolean'
      : declaration.type === 'number' ? typeof selected !== 'number' || !Number.isFinite(selected)
      : declaration.type === 'multi' ? !Array.isArray(selected) || selected.length > 256 || selected.some(item => !scalar(item) || choices?.length && !choices.some(choice => choice.value === item))
      : declaration.type === 'select' ? !scalar(selected) || choices?.length && !choices.some(choice => choice.value === selected)
      : typeof selected !== 'string' || selected.length > 16384 || /[\u0000-\u0008\u000b\u000c\u000e-\u001f\u007f]/.test(selected)) throw invalid('invalid source setting value');
  }
}

/** Pure preparation shared by backup preview, commit, and live private-state import. */
export function validatePrivateState(manifest: PluginManifest, payload: unknown, options: PrivateStateOptions = {}): void {
  let encoded: string;
  try { encoded = JSON.stringify(payload); } catch { throw invalid('invalid private backup'); }
  if (!encoded || Buffer.byteLength(encoded) > 1024 * 1024 || !payload || typeof payload !== 'object' || Array.isArray(payload)) throw invalid('invalid private backup');
  const value = payload as Record<string, unknown>;
  if (value.source !== manifest.key || Object.keys(value).some(key => !['source', 'data', 'settings', 'cookies'].includes(key))) throw invalid('private backup source or fields mismatch');
  if (options.includeAccounts) {
    if (value.data !== undefined && (!value.data || typeof value.data !== 'object' || Array.isArray(value.data))) throw invalid('invalid private data');
    if (value.settings !== undefined) validateSourceSettings(manifest, value.settings);
  }
  if (options.includeCookies && value.cookies !== undefined) {
    let jar: CookieJar;
    try { jar = CookieJar.deserializeSync(value.cookies as Parameters<typeof CookieJar.deserializeSync>[0]); } catch { throw invalid('invalid private cookies'); }
    const cookies = jar.serializeSync()!.cookies;
    if (cookies.length > 1000) throw invalid('too many private cookies');
    for (const cookie of cookies) {
      if (typeof cookie.domain !== 'string' || !hostAllowed(cookie.domain.replace(/^\./, ''), manifest.domains)) throw invalid('private backup contains out of source cookies', 'BLOCKED');
    }
  }
}
