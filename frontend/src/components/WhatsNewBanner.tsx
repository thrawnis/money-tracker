import { useCallback, useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { recentChanges, formatChangeDate, WHATS_NEW_DAYS } from '../whatsNew';
import { getPreferences, dismissWhatsNew } from '../api/preferences';
import styles from './WhatsNewBanner.module.css';

const STORAGE_KEY = 'whatsNew.dismissedThrough';
const readDismissed = () => { try { return localStorage.getItem(STORAGE_KEY) ?? ''; } catch { return ''; } };
const storeDismissed = (d: string) => { try { localStorage.setItem(STORAGE_KEY, d); } catch { /* just hide it for now */ } };

/**
 * Banner at the top of every page listing the last couple of weeks' changes,
 * by date. Dismissing it hides it until something newer is added — on every
 * device: the date is saved on the account (and in this browser, so it stays
 * hidden while that loads), and checked again whenever the tab comes back into
 * view. Everything older lives on the What's New page.
 */
export default function WhatsNewBanner() {
  const [dismissed, setDismissed] = useState(readDismissed);
  const [expanded, setExpanded] = useState(false);
  // On phones the list starts hidden behind a one-line summary, so it doesn't fill the screen.
  const [open, setOpen] = useState(() => { try { return !window.matchMedia('(max-width: 768px)').matches; } catch { return true; } });
  // Take the later of this browser's and the account's dismissal.
  const adopt = useCallback((d: string | null | undefined) => {
    if (!d) return;
    setDismissed(cur => { if (d <= cur) return cur; storeDismissed(d); return d; });
  }, []);
  useEffect(() => {
    const sync = () => getPreferences().then(p => {
      const server = p.whatsNewDismissedThrough ?? '';
      const local = readDismissed();
      // Dismissed here before it was remembered on the account: carry it over once.
      if (local > server) dismissWhatsNew(local).catch(() => {});
      adopt(server);
    }).catch(() => { /* offline: this browser's copy stands */ });
    sync();
    const onVisible = () => { if (document.visibilityState === 'visible') sync(); };
    document.addEventListener('visibilitychange', onVisible);
    return () => document.removeEventListener('visibilitychange', onVisible);
  }, [adopt]);

  const entries = recentChanges();
  if (entries.length === 0 || entries[0].date <= dismissed) return null;
  const newest = entries[0].date;

  const dismiss = () => {
    storeDismissed(newest);
    setDismissed(newest);
    // Saved on the account so every device hides it; if this fails, the next sync retries it from this browser's copy.
    dismissWhatsNew(newest).catch(() => {});
  };

  // Collapsed: just the days added since you last dismissed it (at most the newest one).
  const fresh = entries.filter(e => e.date > dismissed);
  const shown = expanded ? entries : fresh.slice(0, 1);
  const more = entries.length - shown.length;
  const count = shown.reduce((n, e) => n + e.items.length, 0);

  return (
    <section className={styles.banner} aria-label="What's new">
      <div className={styles.head}>
        <span className={styles.title}>✨ What's New</span>
        {!open && (
          <button className={styles.summary} onClick={() => setOpen(true)} aria-expanded={false}>
            {count} change{count === 1 ? '' : 's'} · <span className={styles.linkText}>Show</span>
          </button>
        )}
        <span className={styles.spacer} />
        {open && more > 0 && (
          <button className={styles.linkBtn} onClick={() => setExpanded(true)}>
            Show the last {WHATS_NEW_DAYS} days
          </button>
        )}
        {open && <Link className={styles.linkBtn} to="/whats-new">All changes</Link>}
        <button className={styles.close} onClick={dismiss} aria-label="Dismiss What's New" title="Dismiss">×</button>
      </div>
      {open && <div className={styles.scroll}>
        {shown.map(e => (
          <div key={e.date} className={styles.day}>
            <div className={styles.date}>{formatChangeDate(e.date)}</div>
            <ul className={styles.list}>
              {e.items.map(i => <li key={i}>{i}</li>)}
            </ul>
          </div>
        ))}
      </div>}
    </section>
  );
}
