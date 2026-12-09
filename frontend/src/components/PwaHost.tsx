import { useEffect, useState } from 'react';
import styles from './PwaHost.module.css';
import { applyUpdate, onUpdateAvailable } from '../pwa/register';
import { onConnectivityChange, isServerUnreachable, probeServer, setServerUnreachable } from '../pwa/connectivity';
import { isStandalone, readDismissed, shouldShowInstallHint, writeDismissed } from '../pwa/installHint';
import { hasUnsavedChanges } from '../hooks/useUnsavedChanges';
import { alertDialog } from '../utils/dialogs';
import { baseURL } from '../api/client';
import { useAuth } from '../contexts/auth-context';

/**
 * Home-screen app helpers, shown over every page:
 *  - "Update available — Reload" (never reloads by itself)
 *  - "Can't reach the server" banner with Try again
 *  - a plain cover while the app is in the background
 *  - the iPhone/iPad "Add to Home Screen" hint in Safari
 */
export default function PwaHost() {
  const [update, setUpdate] = useState(false);
  const { user } = useAuth();
  const [serverDown, setDown] = useState(isServerUnreachable());
  // Signed out, the full "Can't reach the server" screen covers this instead.
  const down = serverDown && !!user;
  const [checking, setChecking] = useState(false);
  const [covered, setCovered] = useState(false);
  const [hint, setHint] = useState(() =>
    typeof window !== 'undefined'
    && !window.location.pathname.startsWith('/pay/')
    && shouldShowInstallHint({
      userAgent: navigator.userAgent,
      maxTouchPoints: navigator.maxTouchPoints ?? 0,
      standalone: isStandalone(),
      dismissed: readDismissed(),
    }));

  useEffect(() => onUpdateAvailable(setUpdate), []);
  useEffect(() => onConnectivityChange(setDown), []);

  // Hide the screen while the app is in the background, so the app switcher
  // is less likely to show balances. (iOS may still take its snapshot first.)
  useEffect(() => {
    const hide = () => setCovered(true);
    const onVisibility = () => setCovered(document.visibilityState === 'hidden');
    const show = () => setCovered(false);
    document.addEventListener('visibilitychange', onVisibility);
    window.addEventListener('pagehide', hide);
    window.addEventListener('pageshow', show);
    return () => {
      document.removeEventListener('visibilitychange', onVisibility);
      window.removeEventListener('pagehide', hide);
      window.removeEventListener('pageshow', show);
    };
  }, []);

  // Links to other sites open in Safari (a new tab), not inside the home-screen app.
  useEffect(() => {
    const onClick = (e: MouseEvent) => {
      const a = (e.target as Element | null)?.closest?.('a[href]') as HTMLAnchorElement | null;
      if (!a || a.target || a.hasAttribute('download')) return;
      if (!/^https?:$/.test(a.protocol) || a.origin === window.location.origin) return;
      a.target = '_blank';
      a.rel = 'noopener noreferrer';
    };
    document.addEventListener('click', onClick, true);
    return () => document.removeEventListener('click', onClick, true);
  }, []);

  const reload = async () => {
    if (hasUnsavedChanges()) {
      await alertDialog('Save or discard your changes first, then tap Reload to get the update.', { title: 'Unsaved changes' });
      return;
    }
    applyUpdate();
  };

  const tryAgain = async () => {
    setChecking(true);
    try { if (await probeServer(baseURL)) setServerUnreachable(false); }
    finally { setChecking(false); }
  };

  const dismissHint = () => { writeDismissed(); setHint(false); };

  return (
    <>
      {(update || down) && (
        <div className={styles.toasts} aria-live="polite">
          {down && (
            <div className={`${styles.toast} ${styles.toastWarn}`} role="status">
              <span>Can't reach the server.</span>
              <button type="button" className={styles.toastBtn} onClick={tryAgain} disabled={checking}>
                {checking ? 'Checking…' : 'Try again'}
              </button>
            </div>
          )}
          {update && (
            <div className={styles.toast} role="status">
              <span>Update available.</span>
              <button type="button" className={styles.toastBtn} onClick={reload}>Reload</button>
              <button type="button" className={styles.toastClose} aria-label="Later" onClick={() => setUpdate(false)}>×</button>
            </div>
          )}
        </div>
      )}
      {hint && (
        <div className={styles.hint} role="dialog" aria-label="Add to Home Screen">
          <div className={styles.hintText}>
            <strong>Add Money Tracker to your Home Screen.</strong>{' '}
            Tap <span className={styles.shareIcon} aria-label="Share">⬆︎</span> Share, then <em>Add to Home Screen</em>.
          </div>
          <button type="button" className={styles.toastClose} aria-label="Dismiss" onClick={dismissHint}>×</button>
        </div>
      )}
      {covered && <div className={styles.cover} aria-hidden="true"><span>💰</span></div>}
    </>
  );
}
