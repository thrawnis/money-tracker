import { useState } from 'react';
import { importTrades, previewTradeImport, tradeLabel, type ImportPreviewRow } from '../api/investments';
import { useUnsavedChanges } from '../hooks/useUnsavedChanges';
import { confirmDialog } from '../utils/dialogs';
import styles from './AccountEditModal.module.css';
import inv from '../pages/Investments.module.css';

type ApiError = { response?: { data?: { message?: string } } };
const money = (n?: number | null) => (n == null ? '' : n.toLocaleString('en-US', { style: 'currency', currency: 'USD' }));

/** Import trades from a brokerage CSV: preview every row, untick any, import into one account. */
export default function TradeImportDialog({ accounts, onDone, onClose }: {
  accounts: { id: number; name: string }[];
  onDone: (imported: number) => void;
  onClose: () => void;
}) {
  const [accountId, setAccountId] = useState<number | ''>(accounts.length === 1 ? accounts[0].id : '');
  const [file, setFile] = useState<File | null>(null);
  const [rows, setRows] = useState<ImportPreviewRow[] | null>(null);
  const [excluded, setExcluded] = useState<Set<number>>(new Set());
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  useUnsavedChanges(rows != null && !busy);

  const preview = async () => {
    if (accountId === '' || !file) { setError('Choose the account and the file.'); return; }
    setBusy(true); setError('');
    try {
      const r = await previewTradeImport(file, accountId);
      setRows(r);
      setExcluded(new Set(r.filter(x => x.alreadyImported).map(x => x.row)));
    } catch (err) { setError((err as ApiError)?.response?.data?.message ?? 'That file couldn\'t be read.'); }
    finally { setBusy(false); }
  };

  const importable = (rows ?? []).filter(r => !r.skip && r.type);
  const selected = importable.filter(r => !excluded.has(r.row));

  const doImport = async () => {
    if (accountId === '' || !file) return;
    setBusy(true); setError('');
    try {
      const res = await importTrades(file, accountId, [...excluded]);
      setRows(null);
      onDone(res.imported);
    } catch (err) { setError((err as ApiError)?.response?.data?.message ?? 'The import failed — nothing was imported.'); setBusy(false); }
  };

  const close = async () => {
    if (rows && !(await confirmDialog('Close without importing?', { confirmLabel: 'Close' }))) return;
    onClose();
  };

  const toggle = (row: number) => setExcluded(prev => { const n = new Set(prev); if (n.has(row)) n.delete(row); else n.add(row); return n; });

  return (
    <div className={styles.overlay} onClick={e => { if (e.target === e.currentTarget) void close(); }}>
      <div className={styles.modal} style={{ width: 860 }} role="dialog" aria-label="Import trades">
        <div className={styles.modalHeader}>
          <span className={styles.modalTitle}>Import trades from a CSV</span>
          <button type="button" className={styles.closeBtn} onClick={() => void close()} aria-label="Close">✕</button>
        </div>
        <div className={styles.modalBody}>
          {!rows ? (
            <>
              <p className={inv.muted}>
                Export your transaction history from your brokerage's website as CSV. Buys, sells, dividends, reinvestments and share
                transfers are read; cash movements and interest are skipped. Importing the same file again won't add trades twice.
              </p>
              <div className={inv.formGrid}>
                <div className={styles.field}>
                  <label className={styles.label} htmlFor="imp-acct">Into account</label>
                  <select id="imp-acct" className={styles.select} value={accountId} onChange={e => setAccountId(e.target.value === '' ? '' : Number(e.target.value))}>
                    <option value="">Choose…</option>
                    {accounts.map(a => <option key={a.id} value={a.id}>{a.name}</option>)}
                  </select>
                </div>
                <div className={styles.field}>
                  <label className={styles.label} htmlFor="imp-file">CSV file</label>
                  <input id="imp-file" type="file" accept=".csv,text/csv" className={styles.input} onChange={e => setFile(e.target.files?.[0] ?? null)} />
                </div>
              </div>
              {error && <div className={styles.error}>{error}</div>}
              <div className={styles.actions}>
                <button className={styles.btnPrimary} onClick={() => void preview()} disabled={busy}>{busy ? 'Reading…' : 'Preview'}</button>
                <button className={styles.btnSecondary} onClick={() => void close()}>Cancel</button>
              </div>
            </>
          ) : (
            <>
              <p className={inv.muted}>
                <strong>{selected.length}</strong> of {importable.length} trades selected
                {rows.some(r => r.alreadyImported) && <> · rows already imported are unticked</>}
                {rows.length > importable.length && <> · {rows.length - importable.length} rows aren't trades and are skipped</>}.
              </p>
              <div className={inv.tableScroll} style={{ maxHeight: 420 }}>
                <table className={inv.table}>
                  <thead><tr><th></th><th>Date</th><th>Type</th><th>Symbol</th><th className={inv.num}>Shares</th><th className={inv.num}>Price</th><th className={inv.num}>Amount</th><th>From the file</th></tr></thead>
                  <tbody>
                    {rows.map(r => {
                      const ok = !r.skip && r.type;
                      return (
                        <tr key={r.row} className={!ok || excluded.has(r.row) ? inv.rowMuted : undefined}>
                          <td>{ok && <input type="checkbox" aria-label={`Import row ${r.row}`} checked={!excluded.has(r.row)} onChange={() => toggle(r.row)} />}</td>
                          <td style={{ whiteSpace: 'nowrap' }}>{r.date ?? '—'}</td>
                          <td>{r.type ? tradeLabel(r.type) : '—'}{r.alreadyImported && <span className={inv.badge}>already imported</span>}</td>
                          <td>{r.symbol ?? ''}</td>
                          <td className={inv.num}>{r.shares || ''}</td>
                          <td className={inv.num}>{money(r.price)}</td>
                          <td className={inv.num}>{money(r.amount)}</td>
                          <td className={inv.small}>{r.skip ? <em>{r.skip}</em> : r.action}</td>
                        </tr>
                      );
                    })}
                  </tbody>
                </table>
              </div>
              {error && <div className={styles.error}>{error}</div>}
              <div className={styles.actions}>
                <button className={styles.btnPrimary} onClick={() => void doImport()} disabled={busy || selected.length === 0}>
                  {busy ? 'Importing…' : `Import ${selected.length} trade${selected.length === 1 ? '' : 's'}`}
                </button>
                <button className={styles.btnSecondary} onClick={() => { setRows(null); setError(''); }} disabled={busy}>← Back</button>
              </div>
            </>
          )}
        </div>
      </div>
    </div>
  );
}
