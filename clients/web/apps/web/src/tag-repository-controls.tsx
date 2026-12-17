import {useEffect,useMemo,useRef,useState,type ReactNode} from 'react';
import {ApiError,request} from './api.js';
import {languageNames,t,useLanguage} from './i18n.js';
export type Entry={source:string;locale:string;version:string;sha256:string;installedVersion:string|null;updateAvailable:boolean};
const bundled = Object.entries(import.meta.glob('../../../../../assets/tag_translations/*/*.json', {import:'default'})).map(([path,load]) => {
 const [source,file] = path.split('/').slice(-2);
 return {source:source!,locale:file!.slice(0,-5),load};
});
export function installOfficialPack(item:Entry,signal?:AbortSignal){
 return request('/api/v1/tag-packs/download',{method:'POST',body:JSON.stringify({source:item.source,locale:item.locale,expectedVersion:item.version,expectedSha256:item.sha256,confirmed:true}),signal});
}
export function OfficialTagPacks({onInstalled,installed,sourceNames={},renderInstalled}:{onInstalled:(entry:Pick<Entry,'source'|'locale'>)=>void;installed:{source:string;locale:string;version:string}[];sourceNames?:Record<string,string>;renderInstalled:(entries:Entry[],install:(entry:Entry)=>void,busy:boolean)=>ReactNode}){
 const language=useLanguage(),[locale,setLocale]=useState(language),[source,setSource]=useState(''),[available,setItems]=useState<Entry[]>([]),[busy,setBusy]=useState(false),[notice,setNotice]=useState('');const controller=useRef<AbortController|undefined>(undefined);useEffect(()=>{setLocale(language);setNotice('');},[language]);useEffect(()=>()=>controller.current?.abort(),[]);
 const [catalogOpen,setCatalogOpen]=useState(false);
 const items = useMemo(() => {
   const versions = new Map(installed.map(pack => [JSON.stringify([pack.source,pack.locale]),pack.version]));
   return available.map(entry => {
     const local = versions.get(JSON.stringify([entry.source,entry.locale])) ?? null;
     if (local === entry.installedVersion) return entry;
     // 其他窗口也能安装或删除词包；按最新本地版本更新同一份官方索引。
     const current = local?.split('.').map(BigInt);
     const remote = entry.version.split('.').map(BigInt);
     const different = current ? remote.findIndex((segment,index) => segment !== current[index]) : -1;
     return {...entry,installedVersion:local,updateAvailable:!current || (different >= 0 && remote[different] > current[different])};
   });
 }, [available,installed]);
 const run=async(action:(signal:AbortSignal)=>Promise<void>)=>{controller.current?.abort();const active=new AbortController();controller.current=active;setBusy(true);setNotice('');try{await action(active.signal);}catch(error){if(!active.signal.aborted)setNotice(error instanceof ApiError?error.message:t('词包下载未完成，已有词包保留。'));}finally{if(controller.current===active)setBusy(false);}};
 const install=(item:Entry)=>void run(async signal=>{await installOfficialPack(item,signal);onInstalled(item);if(signal.aborted)return;setNotice(t('标签词包已安装。'));});
 const check=()=>run(async signal=>{const result=await request<{items:Entry[]}>('/api/v1/tag-packs/available',{signal});if(signal.aborted)return;setItems(result.items);setNotice(t('官方词包索引已校验。'));});
 const [batch,setBatch]=useState<Record<string,string>>({});
 const updates=items.filter(pack=>pack.locale===locale && pack.updateAvailable);
 const installLanguage=()=>void run(async signal=>{
   setBatch({});
   for(const pack of updates){
     if(signal.aborted)return;
     try{
       await installOfficialPack(pack,signal);
       onInstalled(pack);
       if(signal.aborted)return;
       setBatch(current=>({...current,[pack.source]:t('完成')}));
     }catch{
       if(signal.aborted)return;
       setBatch(current=>({...current,[pack.source]:t('失败')}));
     }
   }
 });
 const targets = [...new Set([...bundled, ...items].filter(pack => pack.locale === locale).map(pack => pack.source))]
   .filter(key => !installed.some(pack => pack.source === key && pack.locale === locale))
   .filter(key => !source || [key, sourceNames[key] ?? key].some(name => name.toLocaleLowerCase().includes(source.toLocaleLowerCase())))
   .sort();
 const installBundled = (item:typeof bundled[number]) => void run(async signal => {
   const payload = await item.load();
   if (signal.aborted) return;
   await request('/api/v1/tag-packs',{method:'POST',body:JSON.stringify(payload),signal});
   onInstalled(item);
   setNotice(t('标签词包已安装。'));
 });
 return <><div className="tag-pack-toolbar"><button className="chip" disabled={busy} onClick={()=>void check()}>{t('检查更新')}</button></div>{renderInstalled(items,install,busy)}{notice&&!catalogOpen&&<p role="status" className="tag-pack-feedback">{notice}</p>}<details className="tag-pack-catalog" onToggle={event=>setCatalogOpen(event.currentTarget.open)}><summary>{t('新增官方词包')}</summary><section className="tag-pack-official" aria-label={t('官方词包')}><div className="tag-pack-section-heading"><div><h3>{t('官方词包')}</h3><p>{t('查找站点的标签词包，下载或更新已安装版本。')}</p></div><button className="primary-link" disabled={busy} onClick={()=>void check()}>{t(busy?'正在检查或下载':'检查官方词包')}</button></div>
 <details className="tag-pack-verification"><summary>{t('下载与校验说明')}</summary><p>{t('仅从官方索引的固定提交获取词包，验证 SHA-256 与版本后安装；不会执行词包代码。')}</p></details>
 <div className="form-row">
   <label>{t('词包语言')}<select disabled={busy} value={locale} onChange={event=>{setLocale(event.target.value);setBatch({});}}>
     {Object.entries(languageNames).map(([value,label])=><option key={value} value={value}>{label}</option>)}
   </select></label>
   <label>{t('筛选站点')}<input value={source} onChange={event=>setSource(event.target.value)} maxLength={100}/></label>
 </div>
 {updates.length>0 && <button className="chip" disabled={busy} onClick={installLanguage}>{t('下载全部站点的 {language} 词包',{language:languageNames[locale]??locale})}</button>}
 {Object.keys(batch).length>0 && <ul className="tag-pack-list" aria-live="polite">{Object.entries(batch).map(([key,result])=>
   <li key={key}><span>{sourceNames[key]??key}</span><span>{result}</span></li>)}</ul>}
 <ul className="tag-pack-list">{targets.map(key=>{
   const local=bundled.find(pack=>pack.source===key && pack.locale===locale);
   const remote=items.find(pack=>pack.source===key && pack.locale===locale);
   return <li key={key}>
     <div className="tag-pack-info"><strong>{sourceNames[key]??key}</strong>
       <span>{languageNames[locale]??locale}{remote && ' · '+t('可用版本')+' '+remote.version}</span>
       {remote && <details className="tag-pack-verification"><summary>{t('校验详情')}</summary><code>SHA-256 {remote.sha256}</code></details>}
     </div>
     {local && <button className="chip" disabled={busy} onClick={()=>installBundled(local)}>{t('安装内置词包')}</button>}
     {remote && <button className="chip" disabled={busy || !remote.updateAvailable} onClick={()=>install(remote)}>{t('下载并安装')}</button>}
   </li>;
 })}</ul>
 {!targets.length && <p>{t('没有符合筛选条件的词包。')}</p>}
 {busy?<button className="chip" onClick={()=>{controller.current?.abort();setBusy(false);setNotice(t('已取消下载，已安装词包保留。'));}}>{t('取消')}</button>:null}{notice?<p role="status" className="tag-pack-feedback">{notice}</p>:null}</section></details></>;
}
