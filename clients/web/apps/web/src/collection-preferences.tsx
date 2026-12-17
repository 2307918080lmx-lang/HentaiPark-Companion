import {confirmAction} from '@hentai-park/design-system';
import {useEffect,useState} from 'react';
import {api,allPages,type Source} from './api.js';
import {domainOrder,categoryLabels} from './browse-ui.js';
import {t} from './i18n.js';
import {languages} from '@hentai-park/domain-model';
export function CollectionPreferences({settings,onChange,kind,disabled=false}:{settings:Record<string,unknown>;onChange:(patch:Record<string,string[]>)=>void;kind:'home'|'sources'|'languages';disabled?:boolean}){
 const [sources,setSources]=useState<Source[]>([]),[error,setError]=useState('');
 useEffect(()=>{if(kind==='sources')void allPages(api.sources).then(setSources).catch(error=>setError(String(error.message)));},[kind]);
 const key=kind==='home'?'homeCategories':kind==='sources'?'aggregateExcluded':'translateTargets';
 const selected=Array.isArray(settings[key])?settings[key] as string[]:[];
 const order=Array.isArray(settings.domainOrder)?settings.domainOrder as string[]:[];
 const domains=[...order.filter(value=>domainOrder.includes(value)),...domainOrder.filter(value=>!order.includes(value))];
 const choices=kind==='home'?domains.map(id=>[id,t(categoryLabels[id]??id)]):kind==='sources'?sources.map(source=>[source.source,String(source.manifest?.name??source.source)]):Object.entries(languages).map(([id,info])=>[info.translationId,t(info.name)]);
 const move=(index:number,direction:number)=>{const next=[...domains];[next[index],next[index+direction]]=[next[index+direction]!,next[index]!];onChange({domainOrder:next});};
 const chosen=kind==='home'&&!selected.length?domains:selected;
 const toggle=(id:string,checked:boolean)=>{
   const next=checked?[...chosen,id]:chosen.filter(value=>value!==id);
   if(kind==='home'){
     if(!next.length)return;
     const categories=domains.filter(value=>next.includes(value));
     onChange({homeCategories:categories.length===domains.length?[]:categories});
   }else{
     onChange({[key]:next});
   }
 };
 const resetOrder=async()=>{
   const confirmed=await confirmAction({title:t('恢复默认顺序'),description:t('将替换当前手动排列的分类顺序，是否继续？'),confirmLabel:t('恢复')});
   if(confirmed)onChange({domainOrder:[...domainOrder]});
 };
 return <fieldset disabled={disabled}>
   <legend>{t(kind==='home'?'首页内容与顺序':kind==='sources'?'排除聚合搜索站点':'搜索翻译目标语言')}</legend>
   {error?<p role="status">{error}</p>:null}
   {kind==='home'&&<button type="button" className="chip" disabled={domains.every((d,i)=>d===domainOrder[i])} onClick={()=>void resetOrder()}>{t('恢复默认顺序')}</button>}
   {choices.map(([id,label],index)=><div className="action-row" key={id}>
     <label><input type="checkbox" checked={chosen.includes(String(id))} disabled={kind==='home'&&chosen.length===1&&chosen[0]===id} onChange={event=>toggle(String(id),event.target.checked)}/>{label}</label>
     {kind==='home'&&<>
       <button type="button" className="chip" disabled={index===0} aria-label={label+' '+t('上移')} onClick={()=>move(index,-1)}>{t('上移')}</button>
       <button type="button" className="chip" disabled={index===domains.length-1} aria-label={label+' '+t('下移')} onClick={()=>move(index,1)}>{t('下移')}</button>
     </>}
   </div>)}
 </fieldset>;
}
