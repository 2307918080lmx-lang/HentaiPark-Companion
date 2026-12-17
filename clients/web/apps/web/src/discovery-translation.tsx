import { createContext, useCallback, useContext, useEffect, useRef, useState } from 'react';
import { confirmAction, showToast } from '@hentai-park/design-system';
import { translateContent } from './content-translation.js';
import { t, useLanguage } from './i18n.js';
import { usePreferences } from './preferences.js';

export function useDiscoveryTranslation() {
  const prefs = usePreferences();
  const [manual, setManual] = useState<boolean>();
  const [attempt, setAttempt] = useState(0);
  const reported = useRef(false);
  const enabled = prefs.settings.contentTranslationEnabled === true && (manual ?? prefs.settings.autoTranslateContent === true);
  const failed = useCallback(() => {
    if (!reported.current) showToast(t('翻译失败，原文仍可使用。'), 'danger');
    reported.current = true;
  }, []);
  const start = async () => {
    if (prefs.settings.contentTranslationEnabled !== true) {
      if (!await confirmAction({
        title: t('启用内容和多语言搜索翻译'),
        description: t('手动翻译或启用自动翻译后，将相应文字发送至Google翻译服务；原文始终保留。'),
        confirmLabel: t('翻译当前页面'),
      })) return;
      await prefs.save({contentTranslationEnabled: true});
    }
    reported.current = false;
    setManual(true);
    setAttempt(n => n + 1);
  };
  return {enabled, attempt, failed, start, original: () => setManual(false), ready: prefs.ready && !prefs.busy};
}

export const DiscoveryTranslation = createContext<ReturnType<typeof useDiscoveryTranslation> | null>(null);

export function DiscoveryTitle({text}: {text: string}) {
  const translation = useContext(DiscoveryTranslation);
  return translation?.enabled
    ? <VisibleTitle key={text} text={text} attempt={translation.attempt} failed={translation.failed} />
    : <>{text}</>;
}

function VisibleTitle({text, attempt, failed}: {text: string; attempt: number; failed: () => void}) {
  const node = useRef<HTMLSpanElement>(null);
  const [visible, setVisible] = useState(false);
  const locale = useLanguage();
  const [result, setResult] = useState<{locale: string; title: string}>();
  const lastFailure = useRef<{locale: string; attempt: number} | undefined>(undefined);
  useEffect(() => {
    if (!node.current) return;
    const observer = new IntersectionObserver(entries => setVisible(entries.some(entry => entry.isIntersecting)));
    observer.observe(node.current);
    return () => observer.disconnect();
  }, []);
  useEffect(() => {
    if (!visible || !text.trim() || result?.locale === locale ||
        (lastFailure.current?.locale === locale && lastFailure.current.attempt === attempt)) return;
    const controller = new AbortController();
    void translateContent(text, locale, controller.signal).then(title => {
      if (!controller.signal.aborted) setResult({locale, title});
    }).catch(() => {
      if (!controller.signal.aborted) {
        lastFailure.current = {locale, attempt};
        failed();
      }
    });
    return () => controller.abort();
  }, [visible, text, locale, attempt, failed, result]);
  return <span ref={node}>{result?.locale === locale ? result.title : text}</span>;
}
