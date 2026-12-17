import { useLayoutEffect, useMemo, useRef, useState } from 'react';
import { sharedStateStore, useSharedState } from './native.js';

const keyFor = (asset: string, conversation?: string) =>
  'hp-tavern-input-v2:' + JSON.stringify([asset, conversation ?? null]);

/** An unbound composer has its own slot. Old per-asset drafts have ambiguous ownership. */
export function useConversationInput(asset: string, conversation?: string) {
  const { incognito } = useSharedState();
  const key = keyFor(asset, conversation);
  const ticket = useMemo(() => ({key, incognito}), [key, incognito]);
  const current = useRef<typeof ticket | null>(null);
  useLayoutEffect(() => {
    current.current = ticket;
    return () => { current.current = null; };
  }, [ticket]);
  const [edit, setEdit] = useState<{ticket: typeof ticket; text: string; failed: boolean}>();
  const stored = () => {
    if (incognito !== false) return '';
    try { return localStorage.getItem(key) ?? ''; } catch { return ''; }
  };
  const value = edit?.ticket === ticket ? edit.text : stored();
  const live = () => current.current === ticket && sharedStateStore.getSnapshot().incognito === incognito;
  const change = (text: string) => {
    if (!live()) return;
    let failed = false;
    if (incognito === false) {
      try {
        if (text) localStorage.setItem(key, text);
        else localStorage.removeItem(key);
      } catch { failed = true; }
    }
    setEdit({ticket, text, failed});
  };
  const afterSave = (savedId: string | undefined, submitted?: string) => {
    if (!live()) return;
    if (submitted !== undefined) {
      // Another tab may have replaced this draft while the model request was pending.
      if (incognito !== false || stored() === submitted) change('');
    } else if (!conversation && savedId && incognito === false && value) {
      // Only the first successful save identifies the owner of a new composer.
      try {
        const next = keyFor(asset, savedId);
        if (localStorage.getItem(next) !== null) return;
        localStorage.setItem(next, value);
        if (localStorage.getItem(key) === value) localStorage.removeItem(key);
      } catch { /* If promotion fails, retain the existing unbound draft. */ }
    }
  };
  return { value, change, afterSave, ready:incognito !== undefined, failed:edit?.ticket === ticket && edit.failed };
}
