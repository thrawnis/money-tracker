import { useCallback, useEffect, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { getSubscriptions, hideSubscription, unhideSubscription, type Subscription, type SubscriptionsData } from '../api/subscriptions';
import { confirmDialog } from '../utils/dialogs';
import styles from '../pages/Reports.module.css';

const money = (n: number) => new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD' }).format(n);
const fmtDate = (d: string) => new Date(d + 'T00:00:00').toLocaleDateString('en-US', { month: 'short', day: 'numeric', year: 'numeric' });
const every = { Weekly: 'week', Monthly: 'month', Quarterly: 'quarter', Yearly: 'year' } as const;

/**
 * Repeating charges found in the last 15 months: what each costs a year, when
 * it's next due, and which went up in price. "Not a subscription" hides a payee.
 */
export default function SubscriptionsReport() {
  const navigate = useNavigate();
  const [showHidden, setShowHidden] = useState(false);
  const [data, setData] = useState<SubscriptionsData | null>(null);
  const [error, setError] = useState('');

  const load = useCallback(() => getSubscriptions(showHidden)
    .then(d => { setData(d); setError(''); })
    .catch(() => setError('Failed to look for subscriptions.')), [showHidden]);
  useEffect(() => { load(); }, [load]);

  const hide = async (s: Subscription) => {
    if (!(await confirmDialog(`Hide ${s.payee}? It won't be listed as a subscription (you can show hidden ones again).`, { confirmLabel: 'Hide' }))) return;
    try { await hideSubscription(s.payeeId); await load(); } catch { setError('Failed to hide it.'); }
  };
  const unhide = async (s: Subscription) => {
    try { await unhideSubscription(s.payeeId); await load(); } catch { setError('Failed to show it again.'); }
  };

  const active = data?.subscriptions.filter(s => s.active) ?? [];
  const stopped = data?.subscriptions.filter(s => !s.active) ?? [];
  const ups = active.filter(s => s.priceUp && !s.hidden);

  const table = (list: Subscription[]) => (
    <div className={styles.tableWrapper}>
      <table className={styles.reportTable}>
        <thead>
          <tr>
            <th>Payee</th><th className={styles.right}>Charge</th><th>Every</th><th className={styles.right}>Per year</th>
            <th>Last charged</th><th>Next expected</th><th>Account</th><th></th>
          </tr>
        </thead>
        <tbody>
          {list.map(s => (
            <tr key={s.payeeId} style={{ opacity: s.hidden ? 0.55 : undefined }}>
              <td>
                <button type="button" className={styles.btnLinkish} title="Show these charges"
                  onClick={() => navigate(`/transactions?payeeId=${s.payeeId}&label=${encodeURIComponent(s.payee)}`)}>{s.payee}</button>
                {s.hasBill && <span title="You have a bill set up for this payee" style={{ marginLeft: 6, fontSize: 12, opacity: 0.75 }}>📅 bill</span>}
              </td>
              <td className={styles.right}>
                {money(s.amount)}
                {s.previousAmount !== null && (
                  <div className={s.priceUp ? styles.negative : undefined} style={{ fontSize: 12 }}>
                    {s.priceUp ? '▲' : '▼'} was {money(s.previousAmount)}
                  </div>
                )}
              </td>
              <td>{every[s.cadence]}</td>
              <td className={styles.right}>{money(s.yearlyCost)}</td>
              <td>{fmtDate(s.lastCharged)}</td>
              <td>{s.active ? fmtDate(s.nextExpected) : '—'}</td>
              <td>{s.account}</td>
              <td style={{ textAlign: 'right', whiteSpace: 'nowrap' }}>
                {s.hidden
                  ? <button className={styles.btnSecondary} onClick={() => unhide(s)}>Show</button>
                  : <button className={styles.btnSecondary} onClick={() => hide(s)}>Not a subscription</button>}
              </td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );

  return (
    <>
      <div className={styles.controls}>
        <div className={styles.controlRow}>
          <label style={{ display: 'inline-flex', gap: 6, alignItems: 'center', fontSize: 14 }}>
            <input type="checkbox" checked={showHidden} onChange={e => setShowHidden(e.target.checked)} />
            Show hidden{data && data.hiddenCount > 0 ? ` (${data.hiddenCount})` : ''}
          </label>
        </div>
        <p style={{ margin: '6px 0 0', fontSize: 13, opacity: 0.8 }}>
          Payments to the same payee at a steady rhythm (weekly, monthly, quarterly or yearly) for a similar amount, from the
          {' '}last 15 months. A subscription counts as stopped once its next charge is well overdue.
        </p>
      </div>

      {error && <p className={styles.errorMsg}>{error}</p>}
      {data && (
        <>
          <p style={{ fontSize: 15, margin: '12px 0' }}>
            <strong>{active.filter(s => !s.hidden).length}</strong> active, about <strong>{money(data.monthlyTotal)}</strong> a month
            {' '}(<strong>{money(data.yearlyTotal)}</strong> a year).
          </p>
          {ups.length > 0 && (
            <p className={styles.negative} style={{ fontSize: 14 }}>
              ▲ Price went up: {ups.map(s => `${s.payee} (${money(s.previousAmount!)} → ${money(s.amount)})`).join(', ')}
            </p>
          )}
          {active.length === 0 && stopped.length === 0
            ? <p style={{ fontSize: 14 }}>No repeating charges found yet.</p>
            : <>
                {active.length > 0 && table(active)}
                {stopped.length > 0 && (
                  <>
                    <h3 style={{ margin: '18px 0 6px' }}>Stopped or paused</h3>
                    {table(stopped)}
                  </>
                )}
              </>}
        </>
      )}
    </>
  );
}
