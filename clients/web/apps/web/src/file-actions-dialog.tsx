import { useEffect, useRef, useState } from 'react';
import { t } from './i18n.js';

export function FileActionsDialog({ label, loadFile, shareLabel, close }: {
  label: string;
  loadFile: (signal: AbortSignal) => Promise<File>;
  shareLabel: string;
  close: () => void;
}) {
  const dialog = useRef<HTMLDialogElement>(null);
  const [file, setFile] = useState<File>();
  const [error, setError] = useState(false);
  const [attempt, setAttempt] = useState(0);
  useEffect(() => { dialog.current?.showModal(); }, []);
  useEffect(() => {
    const controller = new AbortController();
    setFile(undefined);
    setError(false);
    void loadFile(controller.signal).then(value => {
      if (!controller.signal.aborted) setFile(value);
    }).catch(() => { if (!controller.signal.aborted) setError(true); });
    return () => controller.abort();
  }, [loadFile, attempt]);

  function save() {
    if (!file) return;
    const url = URL.createObjectURL(file);
    const link = document.createElement('a');
    link.href = url;
    link.download = file.name;
    link.click();
    window.setTimeout(() => URL.revokeObjectURL(url), 30000);
    dialog.current?.close();
  }
  async function share() {
    if (!file) return;
    try {
      await navigator.share({ files: [file] });
      dialog.current?.close();
    } catch (reason) {
      if (reason instanceof DOMException && reason.name === 'AbortError') dialog.current?.close();
      else setError(true);
    }
  }
  const canShare = file && navigator.canShare?.({ files: [file] });
  return <dialog ref={dialog} aria-label={label} onClose={close}>
    <h2>{label}</h2>
    {error ? <p role="alert">{t('操作失败，请重试')}
      {!file && <button type="button" onClick={() => setAttempt(value => value + 1)}>{t('重试')}</button>}
    </p> : null}
    {file && (!canShare || error) && <p>{t('保存文件后，可从系统下载列表分享。')}</p>}
    <div className="action-row">
      <button type="button" className="chip" disabled={!file} onClick={save}>{t('保存')}</button>
      {canShare && <button type="button" className="chip" onClick={() => void share()}>{shareLabel}</button>}
      <button type="button" className="chip" autoFocus onClick={() => dialog.current?.close()}>{t('取消')}</button>
    </div>
  </dialog>;
}
