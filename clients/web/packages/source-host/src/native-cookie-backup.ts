import {Cookie, CookieJar} from 'tough-cookie';
import {hostAllowed} from './transport-policy.js';

// Native v1 parkbak stores host-only and domain cookies in separate files.
// Parse all entries before use; an orphan host index is benign, a malformed host file is not.
export function nativeCookieJar(files: unknown, domains: string[]) {
  const fail = (): never => { throw new Error('Invalid backup field: native cookie snapshot'); };
  const obj = (x: unknown): Record<string,unknown> => x !== null && typeof x === 'object' && !Array.isArray(x) ? x as Record<string, unknown> : fail();
  const parse = (s: unknown): unknown => { if (typeof s !== 'string') return fail(); try {return JSON.parse(s);} catch { return fail(); } };
  if (Buffer.byteLength(JSON.stringify(files)) > 1024*1024) fail();
  const hostName = (x: unknown): string => typeof x === 'string' && x.length <= 253 &&
    /^(?:[a-z0-9](?:[a-z0-9_-]*[a-z0-9])?\.)+[a-z]{2,63}$/.test(x) && !/\.(local|localhost)$/.test(x) ? x : fail();
  const jar = new CookieJar(); let count = 0;
  const paths = (host:string, tree:unknown, shared:boolean) => {
    for (const [path, values] of Object.entries(obj(tree))) {
      if (!path.startsWith('/') || /[;\x00-\x1f\x7f]/.test(path)) fail();
      for(const [name, value] of Object.entries(obj(values))) {
        const parts = typeof value === 'string' && value.match(/^([^\x00-\x1f\x7f]+);_crt=(\d+)$/);
        if (!parts || ++count > 1000) return fail();
        const cookie=Cookie.parse(parts[1]), created=Number(parts[2]);
        if (!cookie || !Number.isSafeInteger(created) || name !== cookie.key || (cookie.path ?? '/') !== path ||
            (shared ? cookie.domain !== host : cookie.domain != null)) return fail();
        if (!hostAllowed(host,domains)) continue;
        if (typeof cookie.maxAge === 'number') {
          const expires = new Date((created + cookie.maxAge)*1000);
          if (!Number.isFinite(expires.getTime())) fail();
          cookie.maxAge = null; cookie.expires = expires;
        }
        cookie.path = path;
        jar.setCookieSync(cookie, 'https://'+host+path);
      }
    }
  };
  for(const [key, data] of Object.entries(obj(files))) {
    if (!key.startsWith('ie0_ps1/')) fail();
    const h = key.slice(8), content = parse(data);
    if (h === '.index') { if(!Array.isArray(content)) return fail(); content.forEach(hostName); }
    else if (h === '.domains') for (const [host,tree] of Object.entries(obj(content))) paths(hostName(host.replace(/^\./,'')),tree,true);
    else paths(hostName(h),content,false);
  }
  return jar.serializeSync()!;
}
