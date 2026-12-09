import { useState } from 'react';
import styles from './PwaHost.module.css';

/** Full screen shown when the app opens but the server can't be reached. */
export default function ServerUnreachable({ onRetry }: { onRetry: () => Promise<void> | void }) {
  const [trying, setTrying] = useState(false);
  const retry = async () => {
    setTrying(true);
    try { await onRetry(); } finally { setTrying(false); }
  };
  return (
    <div className={styles.unreachable} role="alert">
      <div className={styles.unreachableCard}>
        <div className={styles.unreachableIcon} aria-hidden="true">📡</div>
        <h1 className={styles.unreachableTitle}>Can't reach the server</h1>
        <p className={styles.unreachableText}>
          Check your internet connection. If you're connected, the server may be restarting — try again in a moment.
        </p>
        <button type="button" className={styles.primaryBtn} onClick={retry} disabled={trying}>
          {trying ? 'Trying…' : 'Try again'}
        </button>
      </div>
    </div>
  );
}
