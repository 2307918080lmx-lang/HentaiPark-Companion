import type { FastifyInstance, FastifyRequest } from 'fastify';
import { createHash } from 'node:crypto';
import type { DatabaseSync } from 'node:sqlite';
import type { SourceCatalog } from './catalog.js';
type Row=Record<string,unknown>;
type Item={id:string;title:string;authors?:string[];tags?:string[]};
type List={source:string;url:string;author:string;items:Item[];current:string};
const prefix='__webAuthorPlaylist/';
const reject=(message:string,code=400):never=>{throw Object.assign(new Error(message),{statusCode:code});};
const string=(a:unknown,n:number):string=>typeof a==='string'&&a.trim()&&a.length<=n?a:reject('Invalid author playlist field');
const labels=(v:unknown)=>Array.isArray(v)?v.flatMap(x=>typeof x==='string'?[x]:x&&typeof x==='object'&&typeof (x.name??x.label)==='string'?[x.name??x.label]:[]).slice(0,100).map(x=>x.slice(0,512)):[];
const key=(q:Pick<List,'source'|'url'>)=>prefix+createHash('sha256').update(JSON.stringify([q.source,q.url])).digest('hex');
export function registerAuthorPlaylists(router:FastifyInstance,db:DatabaseSync,catalog:SourceCatalog,signal:(r:FastifyRequest)=>AbortSignal|undefined,read:(k:string)=>unknown,matcher:()=>(r:Row)=>boolean){
 // The epoch covers settings imports as well as UI edits, including an off/on/off cycle.
 for(const [name,clause,predicate] of [
   ['insert','INSERT',"NEW.key='incognito' AND json_extract(NEW.value_json,'$')=1"],
   ['update','UPDATE OF value_json',"NEW.key='incognito' AND OLD.value_json<>NEW.value_json"],
   ['delete','DELETE',"OLD.key='incognito'"],
 ]) db.exec(`CREATE TRIGGER IF NOT EXISTS web_author_privacy_${name} AFTER ${clause} ON app_settings WHEN ${predicate} BEGIN
   INSERT INTO app_settings(key,value_json,updated_at) VALUES('__authorPrivacyGeneration','1',CURRENT_TIMESTAMP)
   ON CONFLICT(key) DO UPDATE SET value_json=CAST(CAST(value_json AS INTEGER)+1 AS TEXT),updated_at=CURRENT_TIMESTAMP; END`);
 const privacy=()=>read('incognito')===true?null:String(read('__authorPrivacyGeneration')??0);
 const stamp=(list:List)=>{const id=list.current;
   const position=db.prepare('SELECT position FROM history WHERE source=? AND work_id=? AND position IS NOT NULL ORDER BY updated_at DESC LIMIT 1').get(list.source,id);
   return {...list,seconds:Number(position?.position??0)};
 };
 const visible=(list:List,blocked=matcher())=>{const items=list.items.filter(item=>!blocked({source:list.source,workId:item.id,title:item.title,tags:item.tags,authors:[list.author,...item.authors??[]]}));return !items.length?null:{...list,items,current:items.some(x=>x.id===list.current)?list.current:items[0]!.id};};
 const decode=(value:unknown,id:string):List|undefined=>{try{
   if(typeof value!=='string'||value.length>2_000_000)return;const q=JSON.parse(value) as List;
   if(!q||typeof q.source!=='string'||typeof q.url!=='string'||typeof q.author!=='string'||typeof q.current!=='string'||key(q)!==id||!Array.isArray(q.items)||!q.items.length||q.items.length>5000)return;
   if(q.items.some(i=>!i||typeof i.id!=='string'||!i.id||typeof i.title!=='string'||!i.title||[i.authors,i.tags].some(xs=>xs!==undefined&&(!Array.isArray(xs)||xs.some(x=>typeof x!=='string'))))||!q.items.some(i=>i.id===q.current))return;
   return q;
 }catch{return;}};
 const stored=(id:string)=>decode(db.prepare('SELECT value_json FROM app_settings WHERE key=?').get(id)?.value_json,id);
 const write=(list:List)=>{const id=key(list);if(!stored(id)&&Number(db.prepare("SELECT COUNT(*) n FROM app_settings WHERE key GLOB '__webAuthorPlaylist/*'").get()!.n)>=200)reject('Playlist limit',429);
   const data=JSON.stringify(list);if(Buffer.byteLength(data)>2_000_000)reject('Playlist too large',413);
   const total=Number(db.prepare("SELECT COALESCE(SUM(length(CAST(value_json AS BLOB))),0) AS size FROM app_settings WHERE key GLOB '__webAuthorPlaylist/*' AND key<>?").get(id)!.size);if(total+Buffer.byteLength(data)>16*1024*1024)reject('Playlist capacity',413);
   db.prepare('INSERT INTO app_settings(key,value_json,updated_at) VALUES(?,?,?) ON CONFLICT(key) DO UPDATE SET value_json=excluded.value_json,updated_at=excluded.updated_at').run(id,data,new Date().toISOString());};
 router.get('/author-playlists',async()=>{const blocked=matcher();return {epoch:privacy(),items:db.prepare("SELECT key,value_json FROM app_settings WHERE key GLOB '__webAuthorPlaylist/*' ORDER BY updated_at DESC LIMIT 200").all().flatMap(r=>{const saved=decode(r.value_json,String(r.key)),q=saved?visible(saved,blocked):null;return q?[stamp(q)]:[];})};});
 router.post('/author-playlists/collect',async r=>{
    const body=(r.body??{}) as Row,source=string(body.source,96),raw=string(body.url,4096),author=string(body.author,512),epoch=privacy(),active=AbortSignal.any([signal(r),AbortSignal.timeout(60_000)].filter((s):s is AbortSignal=>!!s));
    const m=catalog.manifest(source);if(!m.capabilities?.searchLink||!m.capabilities?.videos||!m.capabilities?.resolveContentLink)reject('No author queue',422);
    const validate=(value:string)=>{const u=new URL(value);if(u.protocol!=='https:'||u.username||u.password||u.port||!m.domains.some(d=>u.hostname===d||u.hostname.endsWith('.'+d)))reject('Invalid author URL');return u.href;};
    const resolved=await catalog.invoke(source,'resolveContentLink',{url:validate(raw)},active) as Row;
    if(resolved?.type!=='search'||resolved.authorPlaylist!==true)reject('Not an author',422);const url=validate(string(resolved.url,4096)),items=new Map<string,Item>(),seen=new Set<string>();
    let cursor:string|undefined,done=false;
    for(let page=1;!done&&page<=200;page++){
      active.throwIfAborted();const resp=await catalog.invoke(source,'searchLink',{url,page,cursor},active) as Row;active.throwIfAborted();
      if(!Array.isArray(resp.items)||resp.items.length>2000||typeof resp.hasNext!=='boolean')reject('Invalid author page',422);
      const old=items.size;for(const row of resp.items as Row[]){const id=string(row.id,512);if(!items.has(id))items.set(id,{id,title:string(row.title,2048),tags:labels(row.tags),authors:labels(row.authors)});}
      if(items.size>5000)reject('Author queue too large',413);done=!resp.hasNext;if(!done){const next=typeof resp.cursor==='string'&&resp.cursor.trim()?string(resp.cursor,16384):undefined;if(next?seen.has(next):old===items.size)reject('Author cursor stalled',422);if(next)seen.add(next);cursor=next;}
    }
    if(!done)reject('Author queue too large',413);const first=items.keys().next().value;if(!first)reject('No videos',404);
    const previous=stored(key({source,url}));const list=visible({source,url,author,items:[...items.values()],current:previous?.current&&items.has(previous.current)?previous.current:first!});if(!list)return reject('No visible videos',404);
    const safe=epoch!==null&&epoch===privacy();active.throwIfAborted();if(safe)write(list);return {list:stamp(list),epoch:safe?epoch:null,saved:safe};
 });
 router.post('/author-playlists/select',async r=>{const b=(r.body??{}) as Row,source=string(b.source,96),url=string(b.url,4096),id=string(b.id,512),epoch=privacy();
   const list=stored(key({source,url}));if(!list||!visible(list)?.items.some(x=>x.id===id))return reject('Unknown item',404);
   const canSave=epoch!==null&&b.epoch===epoch;if(canSave)write({...list,current:id});return {saved:canSave};});
}
