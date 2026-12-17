import {useEffect,useRef,useState} from 'react';
import {api, type Source} from './api.js';
import {clearBrowserBrowseCache} from './browse-session-cache.js';
import {clearBrowserCoverCache} from './cover-image.js';
import {t} from './i18n.js';

export function StorageControls(){
 const [busy,setBusy]=useState(false),[notice,setNotice]=useState(''),[stats,setStats]=useState<{databaseBytes:number;downloadBytes:number;backupBytes:number;backupCount:number}>();
 useEffect(()=>{void api.storage().then(setStats).catch(()=>undefined);},[]);
 const size=(value:number)=>{if(value>=1073741824)return (value/1073741824).toFixed(1)+' GiB';if(value>=1048576)return (value/1048576).toFixed(1)+' MiB';if(value>=1024)return (value/1024).toFixed(1)+' KiB';return value+' B';};
 const confirmation=useRef<HTMLDialogElement>(null);
 const cookieDialog=useRef<HTMLDialogElement>(null);
 const [sites,setSites]=useState<Source[]>([]);
 const [chosen,setChosen]=useState('');
 const siteName=(site:Source)=>typeof site.manifest?.name==='string'?site.manifest.name:site.source;
 const chooseSite=async()=>{
  setBusy(true);setNotice('');
  try {
   const installed:Source[]=[];
   let cursor:string|null=null;
   do {
    const page=await api.sources({limit:100,cursor:cursor??undefined});
    installed.push(...page.items.filter(site=>site.installed!==false));
    cursor=page.page.nextCursor;
   } while(cursor);
   setSites(installed);setChosen('');cookieDialog.current?.showModal();
  } catch {setNotice(t('操作未完成，请重试。'));}
  finally {setBusy(false);}
 };
 const clearCookies=async()=>{
  const site=sites.find(entry=>entry.source===chosen);
  if(!site)return;
  setBusy(true);cookieDialog.current?.close();
  try {await api.clearSiteCookies(site.source);setNotice(t('已清除 {value0} 的 Cookie',{value0:siteName(site)}));}
  catch {setNotice(t('操作未完成，请重试。'));}
  finally {setBusy(false);}
 };
 const clear=async(action:()=>Promise<void>)=>{
  setBusy(true);setNotice('');
  try{await action();setNotice(t('缓存已清除'));}catch{setNotice(t('操作未完成，请重试。'));}finally{setBusy(false);}
 };
 const deleteRead=async()=>{setBusy(true);setNotice('');try{const result=await api.deleteReadDownloads();setNotice(t('已加入删除队列')+' · '+result.count);window.dispatchEvent(new Event('hp:invalidate'));}catch{setNotice(t('操作未完成，请重试。'));}finally{setBusy(false);}};
 return <section><h3>{t('浏览器缓存')}</h3><p>{t('仅清除当前浏览器中的缓存，不删除收藏或下载。')}</p><div className="action-row"><button className="chip" disabled={busy} onClick={()=>void clear(clearBrowserBrowseCache)}>{t('清除主页数据缓存')}</button><button className="chip" disabled={busy} onClick={()=>void clear(clearBrowserCoverCache)}>{t('清除封面缓存')}</button><button className="chip" disabled={busy} onClick={()=>confirmation.current?.showModal()}>{t('删除已读章节的下载')}</button>
 <button className="chip" disabled={busy} onClick={()=>void chooseSite()}>{t('清除某个站点的 Cookie')}</button></div>
 <dialog ref={cookieDialog} className="collection-dialog" aria-label={t('清除哪个站点的 Cookie？')}>
  <h3>{t('清除哪个站点的 Cookie？')}</h3>
  <label>{t('站点')}<select value={chosen} onChange={event=>setChosen(event.currentTarget.value)}>
   <option value="">—</option>
   {sites.map(site=><option key={site.source} value={site.source}>{siteName(site)}</option>)}
  </select></label>
  <div className="action-row">
   <button className="chip" autoFocus onClick={()=>cookieDialog.current?.close()}>{t('取消')}</button>
   <button className="chip" disabled={!chosen} onClick={()=>void clearCookies()}>{t('清除')}</button>
  </div>
 </dialog>
 <dialog className="collection-dialog" ref={confirmation} aria-label={t('删除已读章节的下载')}>
  <h3>{t('删除已读章节的下载')}</h3><p>{t('只删除标记为已读的漫画章节，本地导入不受影响')}</p>
  <div className="action-row">
   <button className="chip" autoFocus onClick={()=>confirmation.current?.close()}>{t('取消')}</button>
   <button className="chip" onClick={()=>{confirmation.current?.close();void deleteRead();}}>{t('删除')}</button>
  </div>
 </dialog>{stats?<dl className="storage-stats"><div><dt>{t('书库数据库')}</dt><dd>{size(stats.databaseBytes)}</dd></div><div><dt>{t('全部下载')}</dt><dd>{size(stats.downloadBytes)}</dd></div><div><dt>{t('备份文件')}</dt><dd>{size(stats.backupBytes)} · {stats.backupCount}</dd></div></dl>:null}{notice?<p role="status">{notice}</p>:null}</section>;
}
