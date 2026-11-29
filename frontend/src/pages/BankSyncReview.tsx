import { useCallback, useEffect, useRef, useState } from 'react';
import { Link, useLocation } from 'react-router-dom';
import { usePageTitle } from '../hooks/usePageTitle';
import {
  getImportDrafts, resumeImportDraft, updateImportDraft, deleteImportDraft, importWithDuplicates,
  IMPORT_DRAFTS_CHANGED, type ImportDraftSummary, type ImportResult, type PreviewResult,
} from '../api/import';
import type { PayeeChoice } from '../components/PayeeResolveInput';
import ImportReviewTables from '../components/ImportReviewTables';
import { choicesFromDraft, payeeChoicePayload, useReviewLookups } from '../utils/importReview';
import { confirmDialog } from '../utils/dialogs';
import type { Payee } from '../types';
import styles from './BankSyncReview.module.css';

type ApiError = { response?: { data?: { message?: string } } };
type Status = 'loading' | 'ready' | 'importing' | 'done' | 'discarded' | 'error';

const fmtDay = (d: string) =>
  new Date(d + 'T00:00:00').toLocaleDateString('en-US', { month: 'short', day: 'numeric', year: 'numeric' });
const plural = (n: number, one: string, many = `${one}s`) => `${n} ${n === 1 ? one : many}`;

/**
 * Bank sync review: every account with synced transactions waiting, on one
 * screen, grouped by account. Each account is reviewed and imported on its
 * own (its Import button greys the section out once done); choices save as
 * you go, so leaving and coming back loses nothing.
 */
export default function BankSyncReview() {
  usePageTitle('Money Tracker');
  const location = useLocation();
  const focusDraftId = (location.state as { focusDraftId?: number } | null)?.focusDraftId;
  const { payees, categoryLabels } = useReviewLookups();
  const [drafts, setDrafts] = useState<ImportDraftSummary[] | null>(null);
  const [error, setError] = useState('');
  // Per draft: where it got to, for the summary and the jump list.
  const [statuses, setStatuses] = useState<Record<number, Status>>({});
  // Bumped after each import so the other accounts re-check against what's now in the registers
  // (a transfer just imported into one account is matched in the other; new mapping rules apply).
  const [refreshKey, setRefreshKey] = useState(0);

  useEffect(() => {
    getImportDrafts()
      .then(all => setDrafts(all.filter(d => d.fromBankSync).sort((a, b) => a.accountName.localeCompare(b.accountName))))
      .catch(() => setError('Failed to load the bank sync reviews.'));
  }, []);

  // Arriving from a Review button for one account: scroll to it.
  useEffect(() => {
    if (!drafts || focusDraftId == null) return;
    const t = setTimeout(() => document.getElementById(`sync-review-${focusDraftId}`)?.scrollIntoView({ behavior: 'smooth', block: 'start' }), 300);
    return () => clearTimeout(t);
  }, [drafts, focusDraftId]);

  const setStatus = useCallback((id: number, s: Status) => setStatuses(prev => (prev[id] === s ? prev : { ...prev, [id]: s })), []);
  const finished = useCallback((id: number, s: 'done' | 'discarded') => {
    setStatus(id, s);
    if (s === 'done') setRefreshKey(k => k + 1);
    window.dispatchEvent(new Event(IMPORT_DRAFTS_CHANGED));
  }, [setStatus]);

  if (error) return <div className={styles.page}><h2 className={styles.title}>Bank sync review</h2><p className={styles.error}>{error}</p></div>;
  if (!drafts) return <div className={styles.page}><h2 className={styles.title}>Bank sync review</h2><p className={styles.muted}>Loading…</p></div>;

  const open = drafts.filter(d => !['done', 'discarded'].includes(statuses[d.id] ?? ''));
  const total = drafts.reduce((n, d) => n + d.rowCount, 0);

  return (
    <div className={styles.page}>
      <div className={styles.header}>
        <div>
          <h2 className={styles.title}>Bank sync review</h2>
          <p className={styles.muted}>
            {drafts.length === 0 ? 'Nothing is waiting — every synced transaction has been reviewed.'
              : open.length === 0 ? 'All done — every account below has been imported or discarded.'
                : <>{plural(total, 'synced transaction')} across {plural(drafts.length, 'account')}. Review each account and press its
                  Import button; untick anything you don't want. Your choices are saved as you go.</>}
          </p>
        </div>
        <Link className={styles.btnSecondary} to="/accounts#bank-sync">Bank Sync settings</Link>
      </div>

      {drafts.length > 1 && (
        <nav className={styles.jump} aria-label="Accounts to review">
          {drafts.map(d => {
            const s = statuses[d.id];
            return (
              <a key={d.id} href={`#sync-review-${d.id}`} className={`${styles.chip} ${s === 'done' || s === 'discarded' ? styles.chipDone : ''}`}
                onClick={e => { e.preventDefault(); document.getElementById(`sync-review-${d.id}`)?.scrollIntoView({ behavior: 'smooth', block: 'start' }); }}>
                {s === 'done' ? '✓ ' : s === 'discarded' ? '✕ ' : ''}{d.accountName}
                <span className={styles.chipCount}>{d.rowCount}</span>
              </a>
            );
          })}
        </nav>
      )}

      {drafts.map(d => (
        <AccountReview key={d.id} summary={d} payees={payees} categoryLabels={categoryLabels}
          refreshKey={refreshKey} onStatus={s => setStatus(d.id, s)} onFinished={s => finished(d.id, s)} />
      ))}

      {drafts.length > 0 && open.length === 0 && (
        <div className={styles.allDone}>
          ✓ All bank sync reviews are done. <Link to="/accounts">Back to Accounts</Link>
        </div>
      )}
    </div>
  );
}

interface SectionProps {
  summary: ImportDraftSummary;
  payees: Payee[];
  categoryLabels: Map<number, string>;
  refreshKey: number;
  onStatus: (s: Status) => void;
  onFinished: (s: 'done' | 'discarded') => void;
}

/** One account's synced transactions: the full review, and its own Import button. */
function AccountReview({ summary, payees, categoryLabels, refreshKey, onStatus, onFinished }: SectionProps) {
  const [status, setStatusState] = useState<Status>('loading');
  const [preview, setPreview] = useState<PreviewResult | null>(null);
  const [checkedDups, setCheckedDups] = useState<Set<number>>(new Set());
  const [excludedRows, setExcludedRows] = useState<Set<number>>(new Set());
  const [payeeChoices, setPayeeChoices] = useState<Record<string, PayeeChoice>>({});
  const [result, setResult] = useState<ImportResult | null>(null);
  const [error, setError] = useState('');
  // The parent's callbacks are new on every render; keep the latest in refs so
  // they never re-trigger loading (which would re-open an imported review).
  const callbacks = useRef({ onStatus, onFinished });
  useEffect(() => { callbacks.current = { onStatus, onFinished }; }, [onStatus, onFinished]);
  const setStatus = useCallback((s: Status) => { setStatusState(s); callbacks.current.onStatus(s); }, []);

  // The latest choices, and whether they still need saving — so a pending
  // save is flushed before a refresh or when leaving the page.
  const latest = useRef({ checkedDups, excludedRows, payeeChoices });
  useEffect(() => { latest.current = { checkedDups, excludedRows, payeeChoices }; }, [checkedDups, excludedRows, payeeChoices]);
  const unsaved = useRef(false);
  const save = useCallback(() => {
    if (!unsaved.current) return Promise.resolve();
    unsaved.current = false;
    const { payeeOverrides, payeeNewNames } = payeeChoicePayload(latest.current.payeeChoices);
    return updateImportDraft(summary.id, {
      includeDuplicateIds: Array.from(latest.current.checkedDups),
      payeeOverrides, payeeNewNames,
      excludedRows: Array.from(latest.current.excludedRows),
    }).catch(() => {});
  }, [summary.id]);

  const load = useCallback(() => resumeImportDraft(summary.id).then(res => {
    setPreview(res.preview);
    setCheckedDups(new Set(res.includeDuplicateIds));
    setExcludedRows(new Set(res.excludedRows ?? []));
    setPayeeChoices(choicesFromDraft(res.payeeOverrides, res.payeeNewNames));
    setError('');
    setStatus('ready');
  }, () => {
    setError('This review couldn\'t be loaded — it may have been imported or discarded elsewhere. Reload the page to check.');
    setStatus('error');
  }), [summary.id, setStatus]);

  useEffect(() => { void load(); }, [load]);

  // After another account is imported, re-check this one (keeping its choices).
  const firstRefresh = useRef(true);
  const statusRef = useRef(status);
  useEffect(() => { statusRef.current = status; }, [status]);
  useEffect(() => {
    if (firstRefresh.current) { firstRefresh.current = false; return; }
    if (statusRef.current !== 'ready') return;
    void save().then(load);
  }, [refreshKey, save, load]);

  // Save choices shortly after each change, and on leaving the page.
  useEffect(() => {
    if (status !== 'ready' || !unsaved.current) return;
    const t = setTimeout(() => { void save(); }, 600);
    return () => clearTimeout(t);
  }, [status, checkedDups, excludedRows, payeeChoices, save]);
  useEffect(() => () => { void save(); }, [save]);

  const touched = <T,>(set: (v: T) => void) => (v: T) => { unsaved.current = true; set(v); };
  const onPayeeChoice = (raw: string, c: PayeeChoice) => { unsaved.current = true; setPayeeChoices(prev => ({ ...prev, [raw]: c })); };
  const onToggleDup = (id: number) => {
    unsaved.current = true;
    setCheckedDups(prev => { const next = new Set(prev); if (next.has(id)) next.delete(id); else next.add(id); return next; });
  };

  const newRows = preview?.newRows ?? [];
  const dups = preview?.duplicates ?? [];
  const selectedNew = newRows.filter(r => !excludedRows.has(r.row)).length;
  const toImport = selectedNew + checkedDups.size;

  const doImport = async () => {
    if (!preview) return;
    setStatus('importing'); setError('');
    try {
      unsaved.current = false;
      const { payeeOverrides, payeeNewNames, rememberPayeeMappings } = payeeChoicePayload(payeeChoices);
      const res = await importWithDuplicates({
        draftId: summary.id,
        accountId: summary.accountId,
        includeDuplicateIds: Array.from(checkedDups),
        payeeOverrides, payeeNewNames, rememberPayeeMappings,
        excludeRows: Array.from(excludedRows),
      });
      setResult(res);
      setStatus('done');
      callbacks.current.onFinished('done');
    } catch (err) {
      setError((err as ApiError)?.response?.data?.message ?? 'The import failed — nothing was imported for this account. Try again.');
      setStatus('ready');
    }
  };

  const discard = async () => {
    if (!(await confirmDialog(`Discard the synced transactions for ${summary.accountName}? Nothing is lost: the next bank sync fetches them again.`,
      { title: 'Discard', confirmLabel: 'Discard', danger: true }))) return;
    try {
      unsaved.current = false;
      await deleteImportDraft(summary.id);
      setStatus('discarded');
      callbacks.current.onFinished('discarded');
    } catch { setError('Failed to discard. Try again.'); }
  };

  const finished = status === 'done' || status === 'discarded';
  const busy = status === 'importing';

  return (
    <section id={`sync-review-${summary.id}`} className={`${styles.account} ${finished ? styles.accountDone : ''}`}
      aria-label={`Synced transactions for ${summary.accountName}`}>
      <header className={styles.accountHead}>
        <div>
          <h3 className={styles.accountName}>
            <Link to={`/accounts/${summary.accountId}`}>{summary.accountName}</Link>
          </h3>
          <div className={styles.muted}>
            {preview ? <>{plural(newRows.length, 'new transaction')}{dups.length > 0 && <> · {plural(dups.length, 'possible duplicate')}</>}
              {preview.transferMatches > 0 && <> · {plural(preview.transferMatches, 'transfer')} to link</>}</>
              : plural(summary.rowCount, 'synced transaction')}
            {summary.syncPendingSince && <> · waiting since {fmtDay(summary.syncPendingSince)}</>}
          </div>
        </div>
        <span className={`${styles.badge} ${status === 'done' ? styles.badgeDone : status === 'discarded' ? styles.badgeDiscarded : ''}`}>
          {status === 'done' ? '✓ Imported' : status === 'discarded' ? 'Discarded' : status === 'importing' ? 'Importing…' : 'To review'}
        </span>
      </header>

      {status === 'loading' && <p className={styles.muted}>Loading…</p>}

      {preview && status !== 'discarded' && (
        <div className={finished ? styles.greyed : undefined} aria-disabled={finished || undefined}>
          {newRows.length === 0 && dups.length === 0 ? (
            <p className={styles.muted}>Nothing new in this sync — importing just marks it reviewed.</p>
          ) : (
            <ImportReviewTables
              preview={preview}
              payees={payees}
              categoryLabels={categoryLabels}
              payeeChoices={payeeChoices}
              onPayeeChoice={onPayeeChoice}
              checkedDups={checkedDups}
              onToggleDup={onToggleDup}
              excludedRows={excludedRows}
              onExcludedRows={touched(setExcludedRows)}
              fromBankSync
              disabled={finished || busy}
              maxHeight={0}
            />
          )}
        </div>
      )}

      {result && (
        <div className={styles.resultOk} role="status">
          ✓ Imported {plural(result.imported, 'transaction')} into {summary.accountName}
          {result.transfersLinked > 0 && <> · {plural(result.transfersLinked, 'transfer')} linked</>}.
          {result.errors && result.errors.length > 0 && (
            <ul className={styles.warnings}>{result.errors.map((e, i) => <li key={i}>{e}</li>)}</ul>
          )}
        </div>
      )}
      {status === 'discarded' && (
        <p className={styles.muted}>Discarded — the next bank sync will offer these transactions again.</p>
      )}
      {error && <p className={styles.error}>{error}</p>}

      {preview && status !== 'discarded' && (
        <div className={styles.accountActions}>
          <button className={styles.btnPrimary} onClick={() => void doImport()} disabled={finished || busy || status !== 'ready'}>
            {status === 'done' ? '✓ Imported'
              : busy ? 'Importing…'
                : `Import ${plural(toImport, 'transaction')} into ${summary.accountName}`}
          </button>
          {!finished && (
            <button className={styles.btnLinkDanger} onClick={() => void discard()} disabled={busy}>Discard</button>
          )}
        </div>
      )}
    </section>
  );
}
