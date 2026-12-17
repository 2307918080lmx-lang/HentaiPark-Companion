import {useEffect,useRef,useState} from 'react';
import {request,api} from './api.js';
import {t} from './i18n.js';
type List={source:string;url:string;author:string;current:string;items:{id:string;title:string}[];seconds:number};
type Saved={list:List;epoch:string|null;saved:boolean};
type Context={list:List;epoch:string|null};
const post=(body:unknown,signal?:AbortSignal)=>({method:'POST',body:JSON.stringify(body),signal});
function Queue({list,epoch}:{list:List;epoch:string|null}){
 const [busy,setBusy]=useState(false),[error,setError]=useState('');const controller=useRef<AbortController|undefined>(undefined);
 useEffect(()=>()=>controller.current?.abort(),[]);
 async function play(id:string){const c=new AbortController();controller.current?.abort();controller.current=c;setBusy(true);setError('');try{
   const work=await api.work(list.source,id,c.signal);if(work.mediaKind!=='video')throw Error(t('没有视频'));
   const [chapters,history]=await Promise.all([api.chapters(list.source,id,{},c.signal),api.history({source:list.source,workId:id,resume:true,limit:1})]);c.signal.throwIfAborted();
   const chapter=history.items[0]?.chapterId??chapters.items[0]?.chapterId;if(!chapter)throw Error(t('没有视频'));
   if(epoch!==null)await request('/api/v1/author-playlists/select',post({source:list.source,url:list.url,id,epoch},c.signal));c.signal.throwIfAborted();
   window.location.assign('/watch/'+[list.source,id,chapter].map(encodeURIComponent).join('/')+'?authorEpoch='+encodeURIComponent(epoch??'private'));
 }catch(e){if(!c.signal.aborted)setError(e instanceof Error?e.message:t('加载失败'));}finally{if(!c.signal.aborted)setBusy(false);}}
 const sec=Math.floor(list.seconds),current=list.items.findIndex(x=>x.id===list.current)+1;
 return <section className="section-block"><h3>{list.author}</h3><p>{current} / {list.items.length} · {Math.floor(sec/3600)}:{String(Math.floor(sec/60)%60).padStart(2,'0')}:{String(sec%60).padStart(2,'0')}</p><ol>{list.items.map(x=><li key={x.id}><button className="chip" disabled={busy} aria-current={x.id===list.current?'true':undefined} onClick={()=>void play(x.id)}>{x.title}</button></li>)}</ol>{error&&<p role="alert">{error}</p>}</section>;
}
export function CollectAuthorQueue({source,url,author}:{source:string;url:string;author:string}){
 const [working,setWorking]=useState(false),[ctx,setCtx]=useState<Context>(),[error,setError]=useState('');const run=useRef<AbortController|undefined>(undefined);
 useEffect(()=>{setCtx(undefined);setWorking(false);setError('');return()=>run.current?.abort()},[source,url,author]);
 async function collect(){run.current?.abort();const c=new AbortController();run.current=c;setWorking(true);setError('');try{
   const x=await request<Saved>('/api/v1/author-playlists/collect',post({source,url,author},c.signal));if(!c.signal.aborted){setCtx(x);window.dispatchEvent(new Event('hp:author-playlists'));}
 }catch(e){if(!c.signal.aborted)setError(e instanceof Error?e.message:t('加载失败'));}finally{if(run.current===c&&!c.signal.aborted)setWorking(false);}}
 return <section className="section-block"><button className="chip" disabled={working} onClick={()=>void collect()}>{t('播放列表')}</button>{working&&<button className="chip" onClick={()=>{run.current?.abort();setWorking(false);}}>{t('取消')}</button>}{error&&<p role="alert">{error}</p>}{ctx&&<Queue {...ctx}/>}</section>;
}
export function AuthorShelf(){const [open,setOpen]=useState(false),[rows,setRows]=useState<List[]>([]),[epoch,setEpoch]=useState<string|null>(null),[err,setErr]=useState(''),[attempt,setAttempt]=useState(0);
 useEffect(()=>{if(!open)return;const c=new AbortController();setErr('');void request<{items:List[];epoch:string|null}>('/api/v1/author-playlists',{signal:c.signal}).then(r=>{if(!c.signal.aborted){setRows(r.items);setEpoch(r.epoch);}}).catch(e=>{if(!c.signal.aborted)setErr(String(e))});return()=>c.abort()},[open,attempt]);
 useEffect(()=>{const f=()=>setAttempt(v=>v+1);window.addEventListener('hp:author-playlists',f);return()=>window.removeEventListener('hp:author-playlists',f)},[]);
 return <details className="browse-tools" onToggle={e=>setOpen(e.currentTarget.open)}><summary>{t('播放列表')}</summary>{err?<p role="alert">{err} <button className="chip" onClick={()=>setAttempt(v=>v+1)}>{t('重试')}</button></p>:rows.map(list=><Queue key={list.source+' '+list.url} list={list} epoch={epoch}/>)}{!err&&rows.length===0&&<p>{t('暂无内容')}</p>}</details>;
}
