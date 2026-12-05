import { useCallback, useEffect, useState } from 'react';
import { Link, useParams, useSearchParams } from 'react-router-dom';
import { usePageTitle } from '../hooks/usePageTitle';
import { getInvestments, getInvestmentHistory, getSecurity, tradeLabel, type Period, type SecurityDetail as Detail, type Trade, type TradeInput, type ValueHistory } from '../api/investments';
import LineChart from '../components/LineChart';
import Change from '../components/GainChange';
import TradeDialog from '../components/TradeDialog';
import { PRICE_PERIODS, periodLabel, money, pct, shares, priceTimeLabel } from '../utils/investmentFormat';
import styles from './Investments.module.css';

/** One security: its price trend over any period, your position(s), open lots, sales, dividends and trades. */
export default function SecurityDetail() {
  usePageTitle('Money Tracker');
  const { symbol = '' } = useParams();
  const [params] = useSearchParams();
  const accountId = params.get('account') ? Number(params.get('account')) : '';
  const [period, setPeriod] = useState<Period>('1Y');
  const [d, setD] = useState<Detail | null>(null);
  const [mine, setMine] = useState<ValueHistory | null>(null);
  const [error, setError] = useState('');
  const [accounts, setAccounts] = useState<{ id: number; name: string }[]>([]);
  const [dialog, setDialog] = useState<{ trade?: Trade; initial?: Partial<TradeInput> } | null>(null);
  const [version, setVersion] = useState(0);
  const reload = useCallback(() => setVersion(v => v + 1), []);

  useEffect(() => {
    let stale = false;
    getSecurity(symbol, period, accountId).then(x => { if (!stale) { setD(x); setError(''); } }).catch(() => { if (!stale) setError('Failed to load this holding.'); });
    getInvestmentHistory(period, accountId, symbol).then(x => { if (!stale) setMine(x); }).catch(() => { if (!stale) setMine(null); });
    return () => { stale = true; };
  }, [symbol, period, accountId, version]);
  useEffect(() => { getInvestments().then(o => setAccounts(o.accounts.map(a => ({ id: a.id, name: a.name })))).catch(() => {}); }, []);

  if (error) return <div className={styles.page}><p className={styles.error}>{error}</p><Link to="/investments">← Investments</Link></div>;
  if (!d) return <div className={styles.page}><p className={styles.muted}>Loading…</p></div>;

  const price = d.positions.find(p => p.price != null);
  const totalShares = d.positions.reduce((s, p) => s + p.shares, 0);
  const totalValue = d.positions.reduce((s, p) => s + (p.value ?? 0), 0);
  const totalCost = d.positions.every(p => p.cost != null) ? d.positions.reduce((s, p) => s + (p.cost ?? 0), 0) : null;

  return (
    <div className={styles.page}>
      <Link to={`/investments${accountId !== '' ? `?account=${accountId}` : ''}`} className={styles.back}>← Investments</Link>
      <div className={styles.header}>
        <div>
          <h2 className={styles.title}>{d.symbol}{d.name && <span className={styles.titleName}> · {d.name}</span>}</h2>
          <div className={styles.muted}>
            {price?.price != null && <><strong className={styles.bigPrice}>{money(price.price)}</strong> {price.priceSource === 'market' ? (price.priceTime ? `at ${priceTimeLabel(price.priceTime)}` : `close ${price.priceDate}`) : price.priceSource === 'bank' ? 'as reported by your brokerage' : 'your last trade price'}</>}
            {d.exchange && <> · {d.exchange}</>}
          </div>
          {d.priceError && <div className={styles.warn}>ⓘ {d.priceError}</div>}
        </div>
        <div className={styles.headerActions}>
          <button className={styles.btnPrimary} onClick={() => setDialog({ initial: { type: 'Buy', symbol: d.symbol, accountId: d.positions[0]?.accountId } })}>+ Buy</button>
          {totalShares > 0 && <button className={styles.btnSecondary} onClick={() => setDialog({ initial: { type: 'Sell', symbol: d.symbol, accountId: d.positions.find(p => p.shares > 0)?.accountId } })}>Sell</button>}
          <button className={styles.btnSecondary} onClick={() => setDialog({ initial: { type: 'Dividend', symbol: d.symbol, accountId: d.positions[0]?.accountId } })}>+ Dividend</button>
        </div>
      </div>

      <section className={styles.card} aria-label="Price trend">
        <div className={styles.cardHead}>
          <div>
            <h3 className={styles.cardTitle}>Price</h3>
            <span className={styles.muted}>
              {d.intraday ? (
                d.intraday.changePct != null && <>{period === '1D' ? 'Today' : 'Last 5 trading days'}: <strong>{pct(d.intraday.changePct)}</strong> · hourly prices</>
              ) : d.prices.changePct != null && <>Return over {period === 'MAX' ? 'all time' : period === '1D' || period === '5D' ? 'the last few trading days' : periodLabel(period)}: <strong>{pct(d.prices.changePct)}</strong> with dividends</>}
              {!d.intraday && d.prices.priceChangePct != null && <> · price {pct(d.prices.priceChangePct)}</>}
              {d.prices.low52 != null && <> · 52-week range {money(d.prices.low52)} – {money(d.prices.high52)}</>}
            </span>
          </div>
          <div className={styles.periods} role="group" aria-label="Period">
            {PRICE_PERIODS.map(p => <button key={p} className={`${styles.period} ${p === period ? styles.periodActive : ''}`} aria-pressed={p === period} onClick={() => setPeriod(p)}>{periodLabel(p)}</button>)}
          </div>
        </div>
        {d.intraday && d.intraday.times.length > 1
          ? <LineChart dates={d.intraday.times} timeAxis series={[{ key: 'price', label: `${d.symbol} price`, slot: 1, values: d.intraday.price }]} height={260} label={`${d.symbol} hourly price`} zeroBaseline={false} />
          : d.prices.dates.length > 1
          ? <LineChart dates={d.prices.dates} series={[{ key: 'close', label: `${d.symbol} close`, slot: 1, values: d.prices.close }]} height={260} label={`${d.symbol} closing price`} zeroBaseline={false} />
          : <p className={styles.muted}>{d.priceError ? 'No price history for this symbol.' : 'No market price history yet — prices come from the price service once set up.'}</p>}
        {(period === '1D' || period === '5D') && !(d.intraday && d.intraday.times.length > 1) && d.prices.dates.length > 1 && (
          <p className={styles.small}>Hourly prices aren't available for this holding{d.intraday ? ' yet' : ' (mutual funds price once a day)'} — showing daily closing prices.</p>
        )}
      </section>

      {mine && mine.dates.length > 1 && (
        <section className={styles.card} aria-label="Your position over time">
          <div className={styles.cardHead}>
            <h3 className={styles.cardTitle}>Your position</h3>
            {/* Not "change over the period": buys and sales move the value too. The gain against cost is what matters. */}
            {totalCost != null && <span className={styles.muted}>Now <Change value={totalValue - totalCost} percent={totalCost ? (totalValue - totalCost) / totalCost * 100 : null} /> against what you paid</span>}
          </div>
          <LineChart dates={mine.dates} height={220} label={`Your ${d.symbol} value and cost basis`}
            series={[{ key: 'v', label: 'Value', slot: 1, values: mine.value }, { key: 'c', label: 'Cost basis', slot: 2, values: mine.cost }]} />
        </section>
      )}

      <section className={styles.tiles} aria-label="Your holding">
        <div className={styles.tile}><span className={styles.tileLabel}>Shares</span><strong className={styles.tileValue}>{shares(totalShares)}</strong></div>
        <div className={styles.tile}><span className={styles.tileLabel}>Value</span><strong className={styles.tileValue}>{money(totalValue)}</strong></div>
        <div className={styles.tile}><span className={styles.tileLabel}>Cost basis</span><strong className={styles.tileValue}>{money(totalCost)}</strong>
          {totalCost != null && totalShares > 0 && <span className={styles.tileSub}>{money(totalCost / totalShares)} per share</span>}</div>
        <div className={styles.tile}><span className={styles.tileLabel}>Gain</span><strong className={styles.tileValue}>
          <Change value={totalCost != null ? totalValue - totalCost : null} percent={totalCost ? (totalValue - totalCost) / totalCost * 100 : null} /></strong></div>
      </section>

      {d.positions.map(p => (
        <section key={p.accountId} className={styles.card} aria-label={`${d.symbol} in ${p.accountName}`}>
          <div className={styles.cardHead}>
            <h3 className={styles.cardTitle}>{p.accountName}</h3>
            <span className={styles.muted}>{shares(p.shares)} shares · {money(p.value)} · <Change value={p.gain} percent={p.gainPct} />
              {p.source === 'bank' && ' · from bank sync (add trades for lots and gains)'}
              {p.source === 'both' && p.bankShares != null && Math.abs(p.bankShares - p.shares) > 0.0001 && <> · <span className={styles.warn}>brokerage reports {shares(p.bankShares)} shares</span></>}</span>
          </div>
          {p.warnings.map(w => <p key={w} className={styles.warn}>⚠ {w}</p>)}
          {p.lots.length > 0 && (
            <>
              <h4 className={styles.subTitle}>Open lots</h4>
              <div className={styles.tableScroll}>
                <table className={styles.table}>
                  <thead><tr><th>Bought</th><th className={styles.num}>Shares</th><th className={styles.num}>Cost/share</th><th className={styles.num}>Cost</th><th className={styles.num}>Value</th><th className={styles.num}>Gain</th><th>Term</th></tr></thead>
                  <tbody>{p.lots.map(l => (
                    <tr key={l.lotTradeId}><td>{l.acquired}</td><td className={styles.num}>{shares(l.shares)}</td><td className={styles.num}>{money(l.costPerShare)}</td>
                      <td className={styles.num}>{money(l.cost)}</td><td className={styles.num}>{money(l.value)}</td><td className={styles.num}><Change value={l.gain} /></td>
                      <td>{l.longTerm ? 'Long' : `Short · long-term in ${Math.max(0, 366 - (l.daysHeld ?? 0))} days`}</td></tr>
                  ))}</tbody>
                </table>
              </div>
            </>
          )}
          {p.realized.length > 0 && (
            <>
              <h4 className={styles.subTitle}>Sales</h4>
              <div className={styles.tableScroll}>
                <table className={styles.table}>
                  <thead><tr><th>Sold</th><th>Bought</th><th className={styles.num}>Shares</th><th className={styles.num}>Proceeds</th><th className={styles.num}>Cost</th><th className={styles.num}>Gain</th><th>Term</th></tr></thead>
                  <tbody>{p.realized.map((r, i) => (
                    <tr key={i}><td>{r.soldOn}</td><td>{r.acquired}</td><td className={styles.num}>{shares(r.shares)}</td><td className={styles.num}>{money(r.proceeds)}</td>
                      <td className={styles.num}>{money(r.cost)}</td><td className={styles.num}><Change value={r.gain} /></td><td>{r.longTerm ? 'Long' : 'Short'}</td></tr>
                  ))}</tbody>
                </table>
              </div>
            </>
          )}
          {p.dividends.length > 0 && (
            <p className={styles.small}>Dividends: {money(p.dividends.reduce((s, x) => s + x.amount, 0))} in total ({p.dividends.length} payment{p.dividends.length === 1 ? '' : 's'}).</p>
          )}
        </section>
      ))}

      <section className={styles.card} aria-label="Trades">
        <h3 className={styles.cardTitle}>Trades</h3>
        {d.trades.length === 0 ? <p className={styles.muted}>No trades recorded for {d.symbol}.</p> : (
          <div className={styles.tableScroll}>
            <table className={styles.table}>
              <thead><tr><th>Date</th><th>Type</th><th className={styles.num}>Shares</th><th className={styles.num}>Price</th><th className={styles.num}>Total</th><th>Account</th><th></th></tr></thead>
              <tbody>{d.trades.map(t => (
                <tr key={t.id}><td>{t.date}</td><td>{tradeLabel(t.type)}{t.type === 'Split' && <> ({t.splitRatio}:1)</>}{t.lotPicks.length > 0 && <span className={styles.badge}>chosen lots</span>}</td>
                  <td className={styles.num}>{t.shares ? shares(t.shares) : ''}</td><td className={styles.num}>{t.price != null ? money(t.price) : ''}</td>
                  <td className={styles.num}>{t.total != null ? money(t.total) : ''}</td><td>{t.accountName}</td>
                  <td><button className={styles.btnLink} onClick={() => setDialog({ trade: t })}>Edit</button></td></tr>
              ))}</tbody>
            </table>
          </div>
        )}
      </section>

      {dialog && (
        <TradeDialog accounts={accounts} symbols={[d.symbol]} trade={dialog.trade} initial={dialog.initial}
          onClose={() => setDialog(null)} onSaved={() => { setDialog(null); reload(); }} />
      )}
    </div>
  );
}
