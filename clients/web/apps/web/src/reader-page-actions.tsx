import { useCallback } from 'react';
import type { ImageTransform } from './api.js';
import { FileActionsDialog } from './file-actions-dialog.js';
import { t } from './i18n.js';
import { restoreImage } from './image-transform.js';

export type SelectedReaderPage = { index: number; figure: HTMLElement; transform?: ImageTransform };

async function originalFile(page: SelectedReaderPage, signal: AbortSignal): Promise<File> {
  const image = page.figure.querySelector('img');
  if (!image?.currentSrc) throw new Error();
  await image.decode();
  signal.throwIfAborted();
  let blob: Blob;
  if (page.transform) {
    const canvas = document.createElement('canvas');
    restoreImage(canvas, image, page.transform);
    blob = await new Promise<Blob>((resolve, reject) =>
      canvas.toBlob(value => value ? resolve(value) : reject(new Error()), 'image/png'));
  } else {
    const response = await fetch(image.currentSrc, { credentials: 'include', signal });
    if (!response.ok) throw new Error();
    blob = await response.blob();
  }
  const extensions: Record<string, string> = { 'image/jpeg': 'jpg', 'image/png': 'png', 'image/webp': 'webp', 'image/gif': 'gif', 'image/avif': 'avif' };
  return new File([blob], String(page.index + 1) + '.' + (extensions[blob.type] ?? 'img'), { type: blob.type });
}

export function ReaderPageActions({ page, close }: { page: SelectedReaderPage; close: () => void }) {
  const loadFile = useCallback((signal: AbortSignal) => originalFile(page, signal), [page]);
  return <FileActionsDialog label={t('第 {value0} 页', { value0: page.index + 1 })}
    loadFile={loadFile} shareLabel={t('分享图片')} close={close} />;
}
