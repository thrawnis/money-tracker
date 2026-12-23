import { Fragment, useEffect, useState } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { getTaxReport, type TaxGroup, type TaxReportData } from '../api/tags';
import { saveFile } from '../utils/download';
import styles from '../pages/Reports.module.css';

const money = (n: number) => new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD' }).format(n);
const fmtDate = (d: string) => new Date(d + 'T00:00:00').toLocaleDateString('en-US', { month: '2-digit', day: '2-digit', year: 'numeric' });
const csvCell = (v: string | number | boolean | null | undefined) => `"${String(v ?? '').replace(/"/g, '""')}"`;

function GroupTable({ title, groups, empty }: { title: string; groups: TaxGroup[]; empty: string }) {
  const navigate = useNavigate();
  const [open, setOpen] = useState<number | null>(null);
  return (
    <section style={{ marginTop: 18 }}>
      <h3 style={{ margin: '0 0 6px' }}>{title}</h3>
      {groups.length === 0 ? <p style={{ fontSize: 14, opacity: 0.8 }}>{empty}</p> : (
        <div className={styles.tableWrapper}>
          <table className={styles.reportTable}>
            <thead><tr><th>Name</th><th className={styles.right}>Transactions</th><th className={styles.right}>Total</th></tr></thead>
            <tbody>
              {groups.map(g => (
                <Fragment key={g.id}>
                  <tr onClick={() => setOpen(open === g.id ? null : g.id)} style={{ cursor: 'pointer', fontWeight: open === g.id ? 600 : undefined }}
                    title="Show the transactions">
                    <td>{open === g.id ? '▾' : '▸'} {g.name}</td>
                    <td className={styles.right}>{g.count}</td>
                    <td className={`${styles.right} ${g.total < 0 ? styles.negative : ''}`}>{money(g.total)}</td>
                  </tr>
                  {open === g.id && g.items.map((t, i) => (
                    <tr key={`${g.id}-${t.id}-${i}`} onClick={() => navigate(`/accounts/${t.accountId}?tx=${t.id}`)} style={{ cursor: 'pointer', fontSize: 13 }} title="Open in the register">
                      <td style={{ paddingLeft: 24 }}>{fmtDate(t.date)} · {t.payee ?? '—'}{t.memo ? ` · ${t.memo}` : ''}</td>
                      <td className={styles.right}>{t.accountName}</td>
                      <td className={`${styles.right} ${t.amount < 0 ? styles.negative : ''}`}>{money(t.amount)}</td>
                    </tr>
                  ))}
                </Fragment>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </section>
  );
}

/**
 * One calendar year's tax-related totals: categories and tags marked "Tax",
 * and investment gains and dividends. Exports everything as one CSV for an
 * accountant. A summary to help, not tax advice.
 */
export default function TaxReport() {
  const thisYear = new Date().getFullYear();
  const [year, setYear] = useState(thisYear - (new Date().getMonth() < 3 ? 1 : 0));
  const [data, setData] = useState<TaxReportData | null>(null);
  const [error, setError] = useState('');

  useEffect(() => {
    let cancelled = false;
    getTaxReport(year)
      .then(d => { if (!cancelled) { setData(d); setError(''); } })
      .catch(() => { if (!cancelled) setError('Failed to load the tax summary.'); });
    return () => { cancelled = true; };
  }, [year]);

  const exportCsv = () => {
    if (!data) return;
    const rows: (string | number | boolean | null)[][] = [['Section', 'Name', 'Date', 'Account', 'Payee / Symbol', 'Memo / Detail', 'Amount']];
    for (const g of data.categories) for (const t of g.items) rows.push(['Category', g.name, t.date, t.accountName, t.payee, t.memo, t.amount]);
    for (const g of data.tags) for (const t of g.items) rows.push(['Tag', g.name, t.date, t.accountName, t.payee, t.memo, t.amount]);
    for (const s of data.investments.sales)
      rows.push(['Investment sale', s.longTerm ? 'Long-term' : 'Short-term', s.soldOn, s.accountName, s.symbol,
        `${s.shares} shares acquired ${s.acquired}; proceeds ${s.proceeds}; cost ${s.cost}`, s.gain]);
    for (const d of data.investments.dividendList)
      rows.push(['Dividend', d.reinvested ? 'Reinvested' : 'Cash', d.date, d.accountName, d.symbol, '', d.amount]);
    void saveFile(new Blob([rows.map(r => r.map(csvCell).join(',')).join('\n')], { type: 'text/csv' }), `tax-summary-${data.year}.csv`);
  };

  const inv = data?.investments;
  return (
    <>
      <div className={styles.controls}>
        <div className={styles.controlRow}>
          <span className={styles.controlLabel}>Tax year</span>
          <select value={year} onChange={e => setYear(Number(e.target.value))} aria-label="Tax year">
            {Array.from({ length: 6 }, (_, i) => thisYear - i).map(y => <option key={y} value={y}>{y}</option>)}
          </select>
          <button className={styles.btnSecondary} onClick={exportCsv} disabled={!data}>Export CSV</button>
        </div>
        <p style={{ margin: '6px 0 0', fontSize: 13, opacity: 0.8 }}>
          Totals for categories and tags you've marked <strong>Tax</strong> on the <Link to="/categories">Categories page</Link>,
          {' '}plus investment gains and dividends. A transaction can appear under both a category and a tag. This is a summary to
          {' '}hand to whoever does your taxes, not tax advice.
        </p>
      </div>

      {error && <p className={styles.errorMsg}>{error}</p>}
      {data && data.markedCategories === 0 && data.markedTags === 0 && (
        <p style={{ fontSize: 14 }}>
          Nothing is marked for tax yet. On the <Link to="/categories">Categories page</Link>, tick <strong>Tax</strong> next to
          {' '}categories or tags such as charitable gifts, medical or business expenses.
        </p>
      )}

      {data && (
        <>
          <GroupTable title="Categories" groups={data.categories} empty="No transactions in categories marked Tax this year." />
          <GroupTable title="Tags" groups={data.tags} empty="No transactions with tags marked Tax this year." />
          <section style={{ marginTop: 18 }}>
            <h3 style={{ margin: '0 0 6px' }}>Investments</h3>
            {inv && inv.sales.length === 0 && inv.dividendList.length === 0 ? (
              <p style={{ fontSize: 14, opacity: 0.8 }}>No investment sales or dividends recorded this year.</p>
            ) : inv && (
              <div className={styles.tableWrapper}>
                <table className={styles.reportTable}>
                  <tbody>
                    <tr><td>Short-term gains (held 1 year or less)</td><td className={`${styles.right} ${inv.shortTerm < 0 ? styles.negative : ''}`}>{money(inv.shortTerm)}</td></tr>
                    <tr><td>Long-term gains (held over 1 year)</td><td className={`${styles.right} ${inv.longTerm < 0 ? styles.negative : ''}`}>{money(inv.longTerm)}</td></tr>
                    <tr><td>Total sale proceeds</td><td className={styles.right}>{money(inv.proceeds)}</td></tr>
                    <tr><td>Total cost basis sold</td><td className={styles.right}>{money(inv.cost)}</td></tr>
                    <tr><td>Dividends (cash and reinvested)</td><td className={styles.right}>{money(inv.dividends)}</td></tr>
                  </tbody>
                </table>
              </div>
            )}
            <p style={{ fontSize: 12.5, opacity: 0.75 }}>
              From the trades recorded on the Investments page. Your brokerage's 1099 is the official record.
            </p>
          </section>
        </>
      )}
    </>
  );
}
