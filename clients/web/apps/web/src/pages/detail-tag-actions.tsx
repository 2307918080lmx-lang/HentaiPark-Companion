import { useEffect, useState } from 'react';
import { AdaptiveSheet, showToast } from '@hentai-park/design-system';
import type { WorkTag } from '@hentai-park/domain-model';
import { api, request } from '../api.js';
import { canSearchTag, navigateClick, tagHref } from '../app/app-context.js';
import { t, useLanguage } from '../i18n.js';
import { TranslatedTag, useTagTranslation } from '../language-tools.js';
import { errorMessage } from '../page-ui.js';

export function DetailTag({tag, navigate, more}: {tag: WorkTag; navigate: (path: string) => void; more: () => void}) {
  const name = <TranslatedTag {...tag} />;
  return <span className="detail-tag" onContextMenu={event => {event.preventDefault(); more();}}>
    {canSearchTag(tag) ? <>
      <a className="chip" href={tagHref(tag)} onClick={event => navigateClick(event, navigate, tagHref(tag))}>{name}</a>
      <button type="button" className="chip" aria-label={t('更多') + ' · ' + tag.label} onClick={more}>…</button>
    </> : <button type="button" className="chip" onClick={more}>{name}</button>}
  </span>;
}

export function CombinedTagSearch({ tags, maxTerms, maxLength, navigate }: {
  tags: readonly WorkTag[]; maxTerms?: number; maxLength?: number; navigate: (path: string) => void;
}) {
  const [selecting, setSelecting] = useState(false);
  const [order, setOrder] = useState<string[]>([]);
  const terms = new Map<string, WorkTag>();
  for (const tag of tags) if (tag.searchTerm && !terms.has(tag.searchTerm)) terms.set(tag.searchTerm, tag);
  if (terms.size < 2 || (maxTerms ?? 2) < 2) return null;
  const selected = order.filter(term => terms.has(term));
  const max = Math.min(maxLength ?? 512, 512);
  const fits = (next: string[]) => next.length <= (maxTerms ?? terms.size) && next.join(' ').length <= max;
  const close = () => { setSelecting(false); setOrder([]); };
  if (!selecting) return <button type="button" className="chip" onClick={() => {setOrder([]);setSelecting(true);}}>{t('多选标签')}</button>;
  return <fieldset className="tag-row"><legend>{t('多选标签')}</legend>
    {[...terms].map(([term, tag]) => {
      const checked = selected.includes(term);
      const next = checked ? selected.filter(item => item !== term) : [...selected, term];
      return <label key={term}><input type="checkbox" checked={checked} disabled={!checked && !fits(next)}
        onChange={() => setOrder(next)} /><TranslatedTag {...tag} /></label>;
    })}
    <button type="button" className="chip" onClick={close}>{t('取消')}</button>
    <button type="button" className="primary-link" disabled={selected.length < 2 || !fits(selected)} onClick={() => {
      const first = terms.get(selected[0]);
      if (first) { const href = tagHref({...first, keyword:selected.join(' ')}); close(); navigate(href); }
    }}>{t('搜索')}</button>
  </fieldset>;
}

export function DetailTagActions({tag, subscribable, navigate, close}: {
  tag: WorkTag; subscribable: boolean; navigate: (path: string) => void; close: () => void;
}) {
  const locale = useLanguage();
  const local = useTagTranslation(tag);
  const [attempt, setAttempt] = useState(0);
  const [translated, setTranslated] = useState('');
  const [error, setError] = useState('');
  const [busy, setBusy] = useState(false);
  const rule = tag.namespace ? tag.namespace + ':' + tag.label : tag.label;
  useEffect(() => {
    if (!attempt || local !== '') return;
    const controller = new AbortController();
    setError('');
    setTranslated('');
    void request<{text: string}>('/api/v1/translate', {method:'POST', signal:controller.signal,
      body:JSON.stringify({text:tag.label, locale, confirmed:true})})
      .then(value => {if (!controller.signal.aborted) setTranslated(value.text);})
      .catch(reason => {if (!controller.signal.aborted) setError(errorMessage(reason));});
    return () => controller.abort();
  }, [attempt, local, locale, tag.label]);
  const act = async (operation: () => Promise<void>, message: string) => {
    setBusy(true); setError('');
    try {await operation(); showToast(message, 'success'); close();}
    catch (reason) {setError(errorMessage(reason));}
    finally {setBusy(false);}
  };
  const block = (value: string) => act(async () => {
    const {settings, version} = await request<{settings:Record<string, unknown>; version:number}>('/api/v1/settings');
    const current = Array.isArray(settings.blockedWords) ? settings.blockedWords : [];
    if (!current.includes(value)) await api.updateSettings({blockedWords:[...current, value]}, version);
  }, t('已加入屏蔽词：') + value);
  const copy = (text: string) => act(() => navigator.clipboard.writeText(text), t('已复制'));
  const subscribe = () => act(async () => {
    await api.createSubscription({source:tag.source, dimension:'filter',
      target:JSON.stringify({keyword:tag.keyword ?? tag.label, filters:tag.filters ?? {}}),
      label:tag.label, enabled:true, notify:true});
  }, t('已添加更新订阅'));
  return <AdaptiveSheet open title={rule} closeLabel={t('关闭')} onClose={close}>
    <div className="action-row">
      {canSearchTag(tag) && <a className="primary-link" href={tagHref(tag)}
        onClick={event => {close(); navigateClick(event, navigate, tagHref(tag));}}>{t('搜索此标签')}</a>}
      <button type="button" className="chip" disabled={busy} onClick={() => void copy(tag.label)}>{t('复制')}</button>
      <button type="button" className="chip" disabled={busy} onClick={() => {setError(''); setAttempt(value => value + 1);}}>
        {t(attempt && error ? '重试' : '翻译')}</button>
      {subscribable && <button type="button" className="chip" disabled={busy} onClick={() => void subscribe()}>{t('订阅此标签更新')}</button>}
      <button type="button" className="button danger-action" disabled={busy} onClick={() => void block(tag.label)}>
        {t('屏蔽「{label}」',{label:tag.label})}</button>
      {tag.namespace && <button type="button" className="button danger-action" disabled={busy} onClick={() => void block(rule)}>
        {t('仅屏蔽「{label}」',{label:rule})}</button>}
    </div>
    {attempt > 0 && (local || translated ? <div><small>{t(local ? '词库译文' : '机器翻译，原文保留。')}</small>
      <p>{local || translated}</p><button className="chip" disabled={busy} onClick={() => void copy(local || translated)}>{t('复制译文')}</button>
    </div> : !error && <p role="status">{t('正在翻译')}</p>)}
    {error && <p role="alert">{error}</p>}
  </AdaptiveSheet>;
}
