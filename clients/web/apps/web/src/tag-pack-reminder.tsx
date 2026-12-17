import {useEffect, useState} from 'react';
import {request} from './api.js';
import {usePreferences} from './preferences.js';
import {useLanguage, t} from './i18n.js';
import {publishPack} from './language-tools.js';
import {installOfficialPack, type Entry} from './tag-repository-controls.js';
import {errorMessage} from './page-ui.js';

const deferred = new Set<string>();
const sessionKey = 'hp:deferred-tag-packs';
try {
  const saved: unknown = JSON.parse(sessionStorage.getItem(sessionKey) ?? '[]');
  if (Array.isArray(saved)) for (const source of saved) if (typeof source === 'string') deferred.add(source);
} catch { /* 浏览器禁用会话存储时仍保留本页的选择。 */ }
function resetDeferred() {
  deferred.clear();
  try { sessionStorage.removeItem(sessionKey); } catch { /* 本页状态已清理。 */ }
}
window.addEventListener('hp:session-rotated', resetDeferred);
window.addEventListener('hp:unauthorized', resetDeferred);

export function TagPackReminder({source}: {source: string}) {
  const locale = useLanguage();
  return <Reminder key={JSON.stringify([source,locale])} source={source} locale={locale}/>;
}

function Reminder({source, locale}: {source: string; locale: string}) {
  const prefs = usePreferences();
  const [missing, setMissing] = useState(false);
  const [later, setLater] = useState(deferred.has(source));
  const [installing, setInstalling] = useState(false);
  const [error, setError] = useState('');
  const ignored = (prefs.settings.tagDownloadIgnoredSources ?? []) as string[];
  const enabled = prefs.ready && prefs.settings.tagDownloadReminders === true && !ignored.includes(source) && !later;

  useEffect(() => {
    if (!enabled) return;
    let revision = 0;
    const refresh = async () => {
      const current = ++revision;
      try {
        const {items} = await request<{items: Array<{source: string; locale: string}>}>('/api/v1/tag-packs');
        if (revision === current) setMissing(!items.some(pack => pack.source === source && pack.locale === locale));
      } catch { if (revision === current) setMissing(false); }
    };
    void refresh();
    window.addEventListener('hp:tag-packs', refresh);
    return () => { ++revision; window.removeEventListener('hp:tag-packs', refresh); };
  }, [enabled, source, locale]);

  async function install() {
    setInstalling(true);
    setError('');
    try {
      const {items} = await request<{items: Entry[]}>('/api/v1/tag-packs/available');
      const item = items.find(pack => pack.source === source && pack.locale === locale);
      if (!item) { setError(t('没有符合筛选条件的词包。')); return; }
      await installOfficialPack(item);
      publishPack({source,locale});
      setMissing(false);
    } catch (reason) {
      setError(errorMessage(reason));
    } finally { setInstalling(false); }
  }

  function defer() {
    deferred.add(source);
    try { sessionStorage.setItem(sessionKey, JSON.stringify([...deferred])); } catch { /* 本页状态已保存。 */ }
    setLater(true);
  }

  if (!enabled || !missing) return null;
  return <section aria-label={t('查看标签词包')}>
    <p>{t('此站点尚未安装当前语言的标签词包。')}</p>
    <div className="action-row">
      <button className="chip" disabled={installing} onClick={() => void install()}>{t(error ? '重试' : '立即下载')}</button>
      <a href="/settings?section=search">{t('查看标签词包')}</a>
      <button className="chip" disabled={prefs.busy || installing} onClick={defer}>{t('稍后')}</button>
      <button className="chip" disabled={prefs.busy || installing} onClick={() => void prefs.save({tagDownloadIgnoredSources: [...new Set([...ignored,source])]})}>{t('不再提醒此站点')}</button>
      <button className="chip" disabled={prefs.busy || installing} onClick={() => void prefs.save({tagDownloadReminders:false})}>{t('所有站点不再提醒')}</button>
    </div>
    {(error || prefs.error) && <p role="alert">{error || prefs.error}</p>}
  </section>;
}
