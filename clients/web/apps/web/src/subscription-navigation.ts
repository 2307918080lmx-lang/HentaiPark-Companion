import { useEffect, useState } from 'react';
import { api } from './api.js';
import { currentRoute } from './app/app-context.js';

// 更新属于本标签页的这次导航。刷新可以重试，返回或切换作品不会消费原事件。
export function openSubscription(href: string, eventId: string | undefined, navigate: (url: string, replace?: boolean) => void, replace = false) {
  navigate(href, replace);
  if (eventId && currentRoute() === href) {
    history.replaceState({ ...history.state, subscriptionOpen: { href, eventId } }, '');
  }
}

const writes = new Map<string, Promise<unknown>>();

export function useOpenedSubscription(confirmed: boolean) {
  const [error, setError] = useState<unknown>();
  const [attempt, setAttempt] = useState(0);
  const intent = history.state?.subscriptionOpen;
  const eventId = confirmed && intent?.href === currentRoute() ? intent.eventId : undefined;
  useEffect(() => {
    setError(undefined);
    if (typeof eventId !== 'string') return;
    let active = true;
    let write = writes.get(eventId);
    if (!write) {
      write = api.readEvents([eventId]).finally(() => writes.delete(eventId));
      writes.set(eventId, write);
    }
    void write.then(() => {
      if (history.state?.subscriptionOpen?.eventId === eventId) {
        const { subscriptionOpen, ...rest } = history.state;
        history.replaceState(rest, '');
      }
    }).catch(reason => { if (active) setError(reason); });
    return () => { active = false; };
  }, [eventId, attempt]);
  return { error, retry: () => setAttempt(n => n + 1) };
}
