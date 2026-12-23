import { useEffect, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { getTagReport, type TagReportRow } from '../api/tags';
import { saveFile } from '../utils/download';
import styles from '../pages/Reports.module.css';

const money = (n: number) => new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD' }).format(n);
const fmtDate = (d: string) => new Date(d + 'T00:00:00').toLocaleDateString('en-US', { month: '2-digit', day: '2-digit', year: 'numeric' });
const csvCell = (v: string | number | null) => `"${String(v ?? '').replace(/"/g, '""')}"`;

/** Totals per tag for a date range; click a tag for its categories and transactions. */
export default function TagsReport() {
  const navigate = useNavigate();
  const year = new Date().getFullYear();
  const [from, setFrom] = useState(`${year}-01-01`);
  const [to, setTo] = useState(new Date().toLocaleDateString('en-CA'));
  const [rows, setRows] = useState<TagReportRow[] | null>(null);
  const [selected, setSelected] = useState<number | null>(null);
  const [detail, setDetail] = useState<TagReportRow | null>(null);
  const [error, setError] = useState('');

  useEffect(() => {
    let cancelled = false;
    getTagReport({ from, to })
      .then(r => { if (!cancelled) { setRows(r.tags); setError(''); } })
      .catch(() => { if (!cancelled) setError('Failed to load the tags report.'); });
    return () => { cancelled = true; };
  }, [from, to]);

  useEffect(() => {
    if (selected === null) return;
    let cancelled = false;
    getTagReport({ from, to, tagId: selected })
      .then(r => { if (!cancelled) setDetail(r.tags[0] ?? null); })
      .catch(() => { if (!cancelled) setError('Failed to load the tag\'s transactions.'); });
    return () => { cancelled = true; };
  }, [selected, from, to]);

  const shown = selected !== null && detail?.id === selected ? detail : null;

  const exportCsv = () => {
    if (!shown?.transactions) return;
    const lines = [['Date', 'Account', 'Payee', 'Category', 'Memo', 'Amount'].map(csvCell).join(',')]
      .concat(shown.transactions.map(t => [t.date, t.accountName, t.payee, t.category, t.memo, t.amount].map(csvCell).join(',')));
    void saveFile(new Blob([lines.join('\n')], { type: 'text/csv' }), `tag-${shown.name}-${from}-to-${to}.csv`);
  };

  return (
    <>
      <div className={styles.controls}>
        <div className={styles.controlRow}>
          <span className={styles.controlLabel}>From</span>
          <input type="date" value={from} onChange={e => setFrom(e.target.value)} aria-label="From date" />
          <span className={styles.controlLabel}>To</span>
          <input type="date" value={to} onChange={e => setTo(e.target.value)} aria-label="To date" />
        </div>
        <p style={{ margin: '6px 0 0', fontSize: 13, opacity: 0.8 }}>
          Add tags to transactions in their edit form; manage them on the Categories page. A transaction with several tags
          {' '}counts under each. Voided transactions are left out.
        </p>
      </div>

      {error && <p className={styles.errorMsg}>{error}</p>}
      {rows && rows.length === 0 && <p style={{ fontSize: 14 }}>No tags yet. Add one to a transaction from its edit form.</p>}

      {rows && rows.length > 0 && (
        <div className={styles.tableWrapper}>
          <table className={styles.reportTable}>
            <thead>
              <tr>
                <th>Tag</th>
                <th className={styles.right}>Transactions</th>
                <th className={styles.right}>Money in</th>
                <th className={styles.right}>Money out</th>
                <th className={styles.right}>Net</th>
              </tr>
            </thead>
            <tbody>
              {rows.map(r => (
                <tr key={r.id} onClick={() => setSelected(r.id)} style={{ cursor: 'pointer', fontWeight: selected === r.id ? 600 : undefined }}>
                  <td>{r.name}{r.isTaxRelated ? ' 🧾' : ''}</td>
                  <td className={styles.right}>{r.count}</td>
                  <td className={styles.right}>{money(r.moneyIn)}</td>
                  <td className={`${styles.right} ${styles.negative}`}>{money(r.moneyOut)}</td>
                  <td className={`${styles.right} ${r.net < 0 ? styles.negative : ''}`}>{money(r.net)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}

      {shown && (
        <div style={{ marginTop: 18 }}>
          <div style={{ display: 'flex', alignItems: 'center', gap: 10, flexWrap: 'wrap' }}>
            <h3 style={{ margin: 0 }}>{shown.name}</h3>
            <button className={styles.btnSecondary} onClick={exportCsv} disabled={!shown.transactions?.length}>Export CSV</button>
          </div>
          {shown.byCategory.length > 0 && (
            <div className={styles.tableWrapper} style={{ marginTop: 8 }}>
              <table className={styles.reportTable}>
                <thead><tr><th>Category</th><th className={styles.right}>Total</th></tr></thead>
                <tbody>
                  {shown.byCategory.map(c => (
                    <tr key={c.category}><td>{c.category}</td><td className={`${styles.right} ${c.amount < 0 ? styles.negative : ''}`}>{money(c.amount)}</td></tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
          <div className={styles.tableWrapper} style={{ marginTop: 8 }}>
            <table className={styles.reportTable}>
              <thead><tr><th>Date</th><th>Account</th><th>Payee</th><th>Category</th><th>Memo</th><th className={styles.right}>Amount</th></tr></thead>
              <tbody>
                {(shown.transactions ?? []).map(t => (
                  <tr key={t.id} onClick={() => navigate(`/accounts/${t.accountId}?tx=${t.id}`)} style={{ cursor: 'pointer' }} title="Open in the register">
                    <td>{fmtDate(t.date)}</td><td>{t.accountName}</td><td>{t.payee ?? '—'}</td><td>{t.category}</td><td>{t.memo ?? ''}</td>
                    <td className={`${styles.right} ${t.amount < 0 ? styles.negative : ''}`}>{money(t.amount)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </div>
      )}
    </>
  );
}
