import { isStandalone } from '../pwa/installHint';

/**
 * Saves a file the app produced (export, backup, CSV…).
 *
 * In an iPhone/iPad home-screen app a plain download link can't open the
 * Files app, so there the system share sheet is offered instead ("Save to
 * Files", AirDrop, Mail…). Everywhere else it's an ordinary download.
 * The file is only ever handed to the device — nothing is kept by the app.
 */
export async function saveFile(blob: Blob, fileName: string): Promise<void> {
  if (isStandalone()) {
    const file = new File([blob], fileName, { type: blob.type || 'application/octet-stream' });
    const nav = navigator as Navigator & { canShare?: (d: ShareData) => boolean };
    if (nav.canShare?.({ files: [file] })) {
      try {
        await navigator.share({ files: [file] });
        return;
      } catch (err) {
        if ((err as { name?: string })?.name === 'AbortError') return; // user closed the sheet
        // Otherwise (e.g. the tap was too long ago) fall back to a normal download.
      }
    }
  }
  const url = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = url;
  a.download = fileName;
  a.rel = 'noopener';
  document.body.appendChild(a);
  a.click();
  a.remove();
  // Revoking straight away can cancel the download in Safari; give it time.
  setTimeout(() => URL.revokeObjectURL(url), 60_000);
}
