import { useEffect, useState } from 'react';
import { createCheckpoint, previewCheckpoint } from '../api/checkpoints';
import { useUnsavedChanges } from '../hooks/useUnsavedChanges';
import { confirmDialog } from '../utils/dialogs';
import styles from './AccountEditModal.module.css';
import { todayIn } from '../utils/timezone';
import { useAuth } from '../contexts/auth-context';

type ApiError = { response?: { data?: { message?: string } } };
const money = (n: number) => n.toLocaleString('en-US', { style: 'currency', currency: 'USD' });

/**
 * Reconcile an account against a statement, like balancing a checkbook: the
 * statement's date and closing balance, compared live with Money Tracker's
 * balance for that date. When they match, the user chooses whether to mark the
 * transactions up to that date Reconciled.
 */
export default function ReconcileDialog({ accountId, accountName, onSaved, onClose }: {
  accountId: number;
  accountName: string;
  onSaved: (message: string) => void;
  onClose: () => void;
}) {
  // "Today" is the account holder's today (their time zone), as the server checks it.
  const { user } = useAuth();
  const today = () => todayIn(user?.timeZoneId);
  const [date, setDate] = useState(today);
  const [balance, setBalance] = useState('');
  const [notes, setNotes] = useState('');
  const [mark, setMark] = useState<'yes' | 'no' | null>(null);
  const [preview, setPreview] = useState<{ date: string; appBalance: number; unreconciled: number } | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const dirty = balance !== '' || notes !== '' || date !== today();
  useUnsavedChanges(dirty && !busy);

  useEffect(() => {
    if (!date) return;
    let stale = false;
    previewCheckpoint(accountId, date).then(p => { if (!stale) setPreview(p); }).catch(() => {});
    return () => { stale = true; };
  }, [accountId, date]);

  const statement = balance.trim() === '' ? null : Number(balance.replace(/[$,\s]/g, ''));
  const valid = statement != null && Number.isFinite(statement);
  const current = preview && preview.date === date ? preview : null;
  const diff = valid && current ? Math.round((current.appBalance - statement!) * 100) / 100 : null;
  const matches = diff === 0;

  const close = async () => {
    if (dirty && !(await confirmDialog('Discard this reconciliation?', { confirmLabel: 'Discard' }))) return;
    onClose();
  };

  const save = async () => {
    setError('');
    if (!valid) { setError('Enter the closing balance from your statement.'); return; }
    if (matches && current && current.unreconciled > 0 && mark === null) { setError('Choose whether to mark the transactions as Reconciled.'); return; }
    setBusy(true);
    try {
      const r = await createCheckpoint(accountId, { date, statementBalance: statement!, markReconciled: matches && mark === 'yes', notes: notes.trim() || null });
      onSaved(r.matches
        ? `Reconciled ${accountName} through ${new Date(date + 'T00:00:00').toLocaleDateString('en-US', { month: 'short', day: 'numeric', year: 'numeric' })}: the balance matches${r.marked ? ` and ${r.marked} transaction${r.marked === 1 ? ' was' : 's were'} marked Reconciled` : ''}.`
        : `Checkpoint saved. Money Tracker is off from the statement by ${money(Math.abs(r.difference))} — look for a missing, duplicate or mistyped transaction.`);
    } catch (err) {
      setError((err as ApiError)?.response?.data?.message ?? 'Failed to save the reconciliation.');
      setBusy(false);
    }
  };

  return (
    <div className={styles.overlay} onClick={e => { if (e.target === e.currentTarget) void close(); }}>
      <div className={styles.modal} style={{ width: 500 }} role="dialog" aria-label="Reconcile account">
        <div className={styles.modalHeader}>
          <span className={styles.modalTitle}>Reconcile {accountName}</span>
          <button type="button" className={styles.closeBtn} onClick={() => void close()} aria-label="Close">✕</button>
        </div>
        <form className={styles.modalBody} onSubmit={e => { e.preventDefault(); void save(); }}>
          <p style={{ margin: '0 0 12px', fontSize: 13.5, color: 'var(--c-555566)' }}>
            Enter your statement's date and closing balance. If Money Tracker agrees, the account is balanced up to that date;
            transactions added later but dated on or before it will be flagged for you to check.
          </p>
          <div style={{ display: 'flex', flexWrap: 'wrap', columnGap: 12 }}>
            <div className={styles.field} style={{ flex: '1 1 160px' }}>
              <label className={styles.label} htmlFor="rc-date">Statement date</label>
              <input id="rc-date" type="date" className={styles.input} value={date} max={today()} onChange={e => { setDate(e.target.value); setMark(null); }} required />
            </div>
            <div className={styles.field} style={{ flex: '1 1 160px' }}>
              <label className={styles.label} htmlFor="rc-balance">Statement balance</label>
              <input id="rc-balance" className={styles.input} inputMode="decimal" placeholder="e.g. 1250.00 or -300.00" autoFocus
                value={balance} onChange={e => { setBalance(e.target.value); setMark(null); }} />
            </div>
          </div>

          {current && (
            <div role="status" style={{ padding: '10px 12px', borderRadius: 6, margin: '0 0 12px', fontSize: 14,
              background: diff == null ? 'var(--c-f5f7fa)' : matches ? 'color-mix(in srgb, var(--c-27ae60) 14%, transparent)' : 'color-mix(in srgb, var(--c-c0392b) 10%, transparent)' }}>
              Money Tracker's balance on that date: <strong>{money(current.appBalance)}</strong>
              {diff != null && (matches
                ? <div style={{ color: 'var(--c-1a7a40)', marginTop: 4 }}>✓ Matches your statement.</div>
                : <div style={{ color: 'var(--c-c0392b)', marginTop: 4 }}>✗ Off by {money(Math.abs(diff))} — Money Tracker shows {diff > 0 ? 'more' : 'less'} than the statement.
                    You can still save it; the difference stays visible on the checkpoint until it's fixed.</div>)}
            </div>
          )}

          {matches && current && current.unreconciled > 0 && (
            <fieldset style={{ border: '1px solid var(--c-d8dee3)', borderRadius: 6, padding: '8px 12px', margin: '0 0 12px' }}>
              <legend className={styles.label}>{current.unreconciled} transaction{current.unreconciled === 1 ? '' : 's'} up to this date {current.unreconciled === 1 ? "isn't" : "aren't"} marked Reconciled yet</legend>
              <label className={styles.checkLabel}><input type="radio" name="rc-mark" checked={mark === 'yes'} onChange={() => { setMark('yes'); setError(''); }} /> Mark {current.unreconciled === 1 ? 'it' : 'them'} Reconciled</label>
              <label className={styles.checkLabel}><input type="radio" name="rc-mark" checked={mark === 'no'} onChange={() => { setMark('no'); setError(''); }} /> Leave statuses as they are</label>
            </fieldset>
          )}

          <div className={styles.field}>
            <label className={styles.label} htmlFor="rc-notes">Notes (optional)</label>
            <input id="rc-notes" className={styles.input} value={notes} placeholder="e.g. November statement" onChange={e => setNotes(e.target.value)} />
          </div>
          {error && <div className={styles.error}>{error}</div>}
          <div className={styles.actions}>
            <button type="submit" className={styles.btnPrimary} disabled={busy || !valid}>{busy ? 'Saving…' : matches ? 'Save reconciliation' : 'Save checkpoint'}</button>
            <button type="button" className={styles.btnSecondary} onClick={() => void close()} disabled={busy}>Cancel</button>
          </div>
        </form>
      </div>
    </div>
  );
}
