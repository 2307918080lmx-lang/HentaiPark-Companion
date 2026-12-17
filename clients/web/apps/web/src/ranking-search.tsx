import { useState } from 'react';
import { allPages, api, type Source } from './api.js';
import { navigateClick } from './app/app-context.js';
import { pluginText, t } from './i18n.js';
import { useAsync, useServerVersion } from './page-ui.js';
import { usePreferences } from './preferences.js';

export const preferenceKey = (category: string) => 'rankingSearchSource.' + category;
export function rankingSearchChoices(sources: Source[], category: string, order: unknown) {
  const positions = new Map<string,number>();
  if (Array.isArray(order)) order.forEach((entry,index) => { if (typeof entry === 'string') positions.set(entry,index); });
  return sources.filter(item => {
    const m = item.manifest;
    return item.enabled && item.installed !== false && m?.category === category && !m.metadataOnly && !m.rankingOnly &&
      !m.reverseSearchOnly && (m.capabilities as Record<string,unknown> | undefined)?.search === true;
  }).sort((a,b) => (positions.get(a.source) ?? Infinity) - (positions.get(b.source) ?? Infinity) ||
    (a.defaultOrder ?? Infinity) - (b.defaultOrder ?? Infinity) || a.source.localeCompare(b.source));
}
export function rankingTarget(choice: unknown, sites: Source[]) {
  return choice === '$first' ? sites[0]?.source : sites.find(site => site.source === choice)?.source;
}
export function searchDestination(keyword: string, source?: string, grouped = false) {
  const params = new URLSearchParams({q:keyword,scope:'all'});
  if (grouped) params.set('view','grouped');
  if (source) params.set('source',source);
  return '/search?' + params;
}
export function RankingSearchPicker({category,sites}:{category:string;sites:Source[]}) {
  const prefs=usePreferences(), key=preferenceKey(category), choice=prefs.settings[key];
  return <label>{t('当前分区的搜索站点')}
    <select value={choice === '$first' || sites.some(s => s.source === choice) ? String(choice) : ''}
      disabled={!prefs.ready || prefs.busy} onChange={event=>void prefs.save({[key]:event.target.value})}>
      <option value="">{t('全部')}</option><option value="$first">{t('分区首选站点')}</option>
      {sites.map(site=><option value={site.source} key={site.source}>{pluginText(site.manifest??{},String(site.manifest?.name??site.source))}</option>)}
    </select>{prefs.error && <span role="alert">{prefs.error}</span>}
  </label>;
}
export function MetadataCodeSearch({category,keyword,navigate}:{category:string;keyword:string;navigate:(path:string)=>void}) {
  const prefs=usePreferences(), choice=prefs.settings[preferenceKey(category)], revision=useServerVersion();
  const [attempt,setAttempt]=useState(0);
  const needsSites=typeof choice==='string' && choice!=='';
  const state=useAsync(async()=>needsSites ? allPages(api.sources) : [],[category,needsSites,revision,attempt]);
  if (!prefs.ready || (needsSites && state.loading)) return <span>{t('正在加载')}</span>;
  if (needsSites && state.error) return <button type="button" className="chip" onClick={()=>setAttempt(v=>v+1)}>{t('重试站点')}</button>;
  const sites=rankingSearchChoices(state.data??[],category,prefs.settings.homeSourceOrder);
  const href=searchDestination(keyword,rankingTarget(choice,sites));
  return <a className="primary-link" href={href} onClick={e=>navigateClick(e,navigate,href)}>{t('用编号搜索')}</a>;
}
