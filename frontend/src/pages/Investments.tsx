import { useCallback, useEffect, useMemo, useState } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { usePageTitle } from '../hooks/usePageTitle';
import {
  getInvestments, getInvestmentHistory, getTrades, getRealized, refreshPrices, tradeLabel,
  type Holding, type InvestmentOverview, type Period, type RealizedReport, type Trade, type TradeInput, type ValueHistory,
} from '../api/investments';
import LineChart from '../components/LineChart';
import Change from '../components/GainChange';
import { PERIODS, periodLabel, money, signed, shares, priceTimeLabel } from '../utils/investmentFormat';
import TradeDialog from '../components/TradeDialog';
import TradeImportDialog from '../components/TradeImportDialog';
import { wildcardMatcher } from '../utils/wildcard';
import styles from './Investments.module.css';

type ApiError = { response?: { data?: { message?: string } } };
type Tab = 'portfolio' | 'trades' | 'gains';
type SortKey = 'symbol' | 'value' | 'gain' | 'gainPct' | 'dayChange' | 'weight';

export default function Investments() {
  usePageTitle('Money Tracker');
  const [params, setParams] = useSearchParams();
  const tab = (['portfolio', 'trades', 'gains'] as Tab[]).includes(params.get('tab') as Tab) ? params.get('tab') as Tab : 'portfolio';
  const accountId = params.get('account') ? Number(params.get('account')) : '';
  const setParam = (k: string, v: string) => { const n = new URLSearchParams(params); if (v) n.set(k, v); else n.delete(k); setParams(n, { replace: true }); };

  const [data, setData] = useState<InvestmentOverview | null>(null);
  const [allAccounts, setAllAccounts] = useState<{ id: number; name: string }[]>([]);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');
  const [dialog, setDialog] = useState<{ trade?: Trade; initial?: Partial<TradeInput> } | null>(null);
  const [importing, setImporting] = useState(false);
  const [version, setVersion] = useState(0);
  const reload = useCallback(() => setVersion(v => v + 1), []);

  useEffect(() => {
    getInvestments(accountId).then(d => { setData(d); setError(''); if (accountId === '') setAllAccounts(d.accounts.map(a => ({ id: a.id, name: a.name }))); })
      .catch(() => setError('Failed to load your investments.'));
  }, [accountId, version]);
  useEffect(() => { if (accountId !== '' && allAccounts.length === 0) getInvestments().then(d => setAllAccounts(d.accounts.map(a => ({ id: a.id, name: a.name })))).catch(() => {}); }, [accountId, allAccounts.length]);

  const symbols = useMemo(() => [...new Set((data?.holdings ?? []).map(h => h.symbol))].sort(), [data]);
  const doRefresh = async () => {
    setNotice(''); setError('');
    try { setNotice((await refreshPrices()).message); setTimeout(reload, 60_000); }
    catch (err) { setError((err as ApiError)?.response?.data?.message ?? 'Couldn\'t refresh prices.'); }
  };

  return (
    <div className={styles.page}>
      <div className={styles.header}>
        <h2 className={styles.title}>Investments</h2>
        <div className={styles.headerActions}>
          <button className={styles.btnPrimary} onClick={() => setDialog({})} disabled={allAccounts.length === 0}>+ Add trade</button>
          <button className={styles.btnSecondary} onClick={() => setImporting(true)} disabled={allAccounts.length === 0}>Import CSV</button>
          {data?.pricesConfigured && <button className={styles.btnSecondary} onClick={() => void doRefresh()}>Refresh prices</button>}
        </div>
      </div>

      <div className={styles.toolbar}>
        <div className={styles.tabs} role="tablist">
          {([['portfolio', 'Portfolio'], ['trades', 'Trades'], ['gains', 'Gains & income']] as [Tab, string][]).map(([t, l]) => (
            <button key={t} role="tab" aria-selected={tab === t} className={`${styles.tab} ${tab === t ? styles.tabActive : ''}`} onClick={() => setParam('tab', t === 'portfolio' ? '' : t)}>{l}</button>
          ))}
        </div>
        {allAccounts.length > 1 && (
          <label className={styles.filter}>
            Account{' '}
            <select value={accountId} onChange={e => setParam('account', e.target.value)}>
              <option value="">All investment accounts</option>
              {allAccounts.map(a => <option key={a.id} value={a.id}>{a.name}</option>)}
            </select>
          </label>
        )}
      </div>

      {error && <p className={styles.error}>{error}</p>}
      {notice && <p className={styles.notice} role="status">{notice}</p>}
      {!data && !error && <p className={styles.muted}>Loading…</p>}

      {data && data.accounts.length === 0 && (
        <div className={styles.empty}>
          <p><strong>No investment accounts yet.</strong> Create an account of type <em>Investment</em> on the <Link to="/accounts">Accounts</Link> page
            (or link a brokerage through Bank Sync), then add your trades here or import them from your brokerage.</p>
        </div>
      )}

      {data && data.accounts.length > 0 && tab === 'portfolio' && <Portfolio data={data} accountId={accountId} version={version} onSell={h => setDialog({ initial: { type: 'Sell', accountId: h.accountId, symbol: h.symbol } })} />}
      {data && data.accounts.length > 0 && tab === 'trades' && <Trades accountId={accountId} version={version} onEdit={t => setDialog({ trade: t })} />}
      {data && data.accounts.length > 0 && tab === 'gains' && <Gains accountId={accountId} version={version} />}

      {dialog && (
        <TradeDialog accounts={allAccounts} symbols={symbols} trade={dialog.trade} initial={{ accountId: accountId || undefined, ...dialog.initial }}
          onClose={() => setDialog(null)}
          onSaved={() => { setDialog(null); setNotice(dialog.trade ? 'Trade saved.' : 'Trade added.'); reload(); }} />
      )}
      {importing && (
        <TradeImportDialog accounts={allAccounts} onClose={() => setImporting(false)}
          onDone={n => { setImporting(false); setNotice(`Imported ${n} trade${n === 1 ? '' : 's'}.`); reload(); }} />
      )}
    </div>
  );
}

// ── Portfolio tab ───────────────────────────────────────────────────────────

function Portfolio({ data, accountId, version, onSell }: { data: InvestmentOverview; accountId: number | ''; version: number; onSell: (h: Holding) => void }) {
  const [period, setPeriod] = useState<Period>('1Y');
  const [hist, setHist] = useState<ValueHistory | null>(null);
  const [showTable, setShowTable] = useState(false);
  const [showClosed, setShowClosed] = useState(false);
  const [filter, setFilter] = useState('');
  const [sort, setSort] = useState<{ key: SortKey; desc: boolean }>({ key: 'value', desc: true });

  useEffect(() => {
    let stale = false;
    getInvestmentHistory(period, accountId).then(h => { if (!stale) setHist(h); }).catch(() => { if (!stale) setHist(null); });
    return () => { stale = true; };
  }, [period, accountId, version]);

  const t = data.totals;
  const match = wildcardMatcher(filter);
  const rows = data.holdings
    .filter(h => (showClosed || !h.closed) && (match(h.symbol) || match(h.name)))
    .sort((a, b) => {
      const k = sort.key;
      const av = k === 'symbol' ? a.symbol : (a[k] ?? -Infinity);
      const bv = k === 'symbol' ? b.symbol : (b[k] ?? -Infinity);
      const c = typeof av === 'string' ? av.localeCompare(bv as string) : (av as number) - (bv as number);
      return sort.desc ? -c : c;
    });
  const closedCount = data.holdings.filter(h => h.closed).length;
  const th = (key: SortKey, label: string, num = true) => (
    <th className={num ? styles.num : undefined} aria-sort={sort.key === key ? (sort.desc ? 'descending' : 'ascending') : undefined}>
      <button className={styles.sortBtn} onClick={() => setSort(s => ({ key, desc: s.key === key ? !s.desc : key !== 'symbol' }))}>
        {label}{sort.key === key ? (sort.desc ? ' ▾' : ' ▴') : ''}
      </button>
    </th>
  );

  // Allocation: by holding (top 8, the rest as "Other") and by account.
  const open = data.holdings.filter(h => !h.closed && (h.value ?? 0) > 0);
  const total = open.reduce((s, h) => s + (h.value ?? 0), 0) + data.cash.reduce((s, c) => s + Math.max(0, c.value), 0);
  const bySymbol = new Map<string, number>();
  for (const h of open) bySymbol.set(h.symbol, (bySymbol.get(h.symbol) ?? 0) + (h.value ?? 0));
  const cashTotal = data.cash.reduce((s, c) => s + Math.max(0, c.value), 0);
  let alloc = [...bySymbol.entries()].sort((a, b) => b[1] - a[1]);
  if (alloc.length > 8) alloc = [...alloc.slice(0, 7), ['Other', alloc.slice(7).reduce((s, [, v]) => s + v, 0)]];
  if (cashTotal > 0) alloc.push(['Cash & other', cashTotal]);

  const series = hist ? [
    { key: 'value', label: 'Value', slot: 1 as const, values: hist.value },
    { key: 'cost', label: 'Cost basis', slot: 2 as const, values: hist.cost },
  ] : [];

  return (
    <>
      <section className={styles.tiles} aria-label="Summary">
        <div className={styles.tile}><span className={styles.tileLabel}>Value</span><strong className={styles.tileValue}>{money(t.value)}</strong>
          {(data.asOfTime || data.asOf) && <span className={styles.tileSub}>prices as of {data.asOfTime ? priceTimeLabel(data.asOfTime) : data.asOf}{data.refreshMinutes ? ` · updated every ${data.refreshMinutes === 60 ? 'hour' : `${data.refreshMinutes} min`}` : ''}</span>}</div>
        <div className={styles.tile}><span className={styles.tileLabel}>Today</span><strong className={styles.tileValue}><Change value={t.dayChange} /></strong>
          {t.dayChange == null && <span className={styles.tileSub}>{data.pricesConfigured ? 'no market prices yet' : 'needs a price service'}</span>}</div>
        <div className={styles.tile}><span className={styles.tileLabel}>Gain (unrealized)</span><strong className={styles.tileValue}><Change value={t.gain} percent={t.gainPct} /></strong>
          <span className={styles.tileSub}>on {money(t.cost)} cost basis{t.costMissing > 0 && ` · ${t.costMissing} without cost`}</span></div>
        <div className={styles.tile}><span className={styles.tileLabel}>Realized this year</span><strong className={styles.tileValue}><Change value={t.realizedYtd} /></strong>
          <span className={styles.tileSub}>{signed(t.realizedAll)} all time</span></div>
        <div className={styles.tile}><span className={styles.tileLabel}>Dividends this year</span><strong className={styles.tileValue}>{money(t.dividendsYtd)}</strong>
          <span className={styles.tileSub}>{money(t.dividends12m)} in the last 12 months</span></div>
      </section>

      {!data.pricesConfigured && (
        <p className={styles.hint}>
          Prices come from bank sync and your own trades. For daily market prices and full price history, the server's owner can add a free
          Tiingo API key (PRICE_API_KEY) to the .env file.
        </p>
      )}

      <section className={styles.card} aria-label="Value over time">
        <div className={styles.cardHead}>
          <div>
            <h3 className={styles.cardTitle}>Value over time</h3>
            {hist?.change != null && (
              <span className={styles.muted}><Change value={hist.change} percent={hist.changePct} /> over {period === 'MAX' ? 'all time' : periodLabel(period)}</span>
            )}
          </div>
          <div className={styles.periods} role="group" aria-label="Period">
            {PERIODS.map(p => <button key={p} className={`${styles.period} ${p === period ? styles.periodActive : ''}`} aria-pressed={p === period} onClick={() => setPeriod(p)}>{periodLabel(p)}</button>)}
            <label className={styles.tableToggle}><input type="checkbox" checked={showTable} onChange={e => setShowTable(e.target.checked)} /> Table</label>
          </div>
        </div>
        {hist && hist.dates.length > 1 ? (
          <LineChart dates={hist.dates} series={series} height={280} label="Portfolio value and cost basis over time" />
        ) : <p className={styles.muted}>{hist ? 'Not enough history for this period yet.' : 'Loading…'}</p>}
        {hist && (hist.lateStarts?.length ?? 0) > 0 && (
          <p className={styles.small}>
            {hist.lateStarts!.map(l => `${l.account} joins on ${l.since}`).join('; ')} — its history starts when bank sync began recording it,
            so the line jumps there. Add its trades to see it further back.
          </p>
        )}
        <p className={styles.small}>Cost basis is what you paid for what you hold; the gap between the lines is your unrealized gain. It moves with buys and sales.</p>
        {showTable && hist && (
          <div className={styles.tableScroll} style={{ maxHeight: 320 }}>
            <table className={styles.table}>
              <thead><tr><th>Date</th><th className={styles.num}>Value</th><th className={styles.num}>Cost basis</th><th className={styles.num}>Gain</th></tr></thead>
              <tbody>{hist.dates.map((d, i) => ({ d, i })).reverse().map(({ d, i }) => (
                <tr key={d}><td>{d}</td><td className={styles.num}>{money(hist.value[i])}</td><td className={styles.num}>{money(hist.cost[i])}</td>
                  <td className={styles.num}>{hist.value[i] != null && hist.cost[i] != null ? signed((hist.value[i] as number) - (hist.cost[i] as number)) : '—'}</td></tr>
              ))}</tbody>
            </table>
          </div>
        )}
      </section>

      <section className={styles.card} aria-label="Holdings">
        <div className={styles.cardHead}>
          <h3 className={styles.cardTitle}>Holdings</h3>
          <div className={styles.inlineControls}>
            <input className={styles.search} placeholder="Filter (e.g. V*)" value={filter} onChange={e => setFilter(e.target.value)} aria-label="Filter holdings" />
            {closedCount > 0 && <label className={styles.tableToggle}><input type="checkbox" checked={showClosed} onChange={e => setShowClosed(e.target.checked)} /> Show sold ({closedCount})</label>}
          </div>
        </div>
        {rows.length === 0 ? <p className={styles.muted}>No holdings{filter ? ' match' : ' yet — add a trade or import your history'}.</p> : (
          <div className={styles.tableScroll}>
            <table className={styles.table}>
              <thead>
                <tr>
                  {th('symbol', 'Holding', false)}
                  <th className={styles.num}>Shares</th>
                  <th className={styles.num}>Price</th>
                  {th('value', 'Value')}
                  {th('dayChange', 'Today')}
                  <th className={styles.num}>Cost basis</th>
                  {th('gain', 'Gain')}
                  {th('weight', '% of total')}
                  <th></th>
                </tr>
              </thead>
              <tbody>
                {rows.map(h => (
                  <tr key={`${h.accountId}-${h.symbol}`} className={h.closed ? styles.rowMuted : undefined}>
                    <td>
                      <Link className={styles.symbol} to={`/investments/${encodeURIComponent(h.symbol)}${accountId !== '' ? `?account=${accountId}` : ''}`}>{h.symbol}</Link>
                      <div className={styles.small}>{h.name ?? ''}{data.accounts.length > 1 && <> · {h.accountName}</>}</div>
                      {(h.mismatch || h.warnings.length > 0 || h.priceError) && (
                        <div className={styles.warn}>
                          {h.mismatch && <>⚠ Your trades add up to {shares(h.shares)} shares; the brokerage reports {shares(h.bankShares ?? 0)}. </>}
                          {h.warnings.map(w => <span key={w}>⚠ {w} </span>)}
                          {h.priceError && <>ⓘ {h.priceError}</>}
                        </div>
                      )}
                    </td>
                    <td className={styles.num}>{shares(h.shares)}</td>
                    <td className={styles.num}>
                      {money(h.price)}
                      {h.priceSource !== 'market' && h.price != null && <div className={styles.small} title={h.priceSource === 'bank' ? 'As reported by your brokerage' : 'Your last trade price'}>{h.priceSource === 'bank' ? 'from bank' : 'last trade'}</div>}
                    </td>
                    <td className={styles.num}><strong>{money(h.value)}</strong></td>
                    <td className={styles.num}><Change value={h.dayChange} /></td>
                    <td className={styles.num}>{money(h.cost)}{h.avgCost != null && <div className={styles.small}>{money(h.avgCost)}/sh</div>}</td>
                    <td className={styles.num}><Change value={h.gain} percent={h.gainPct} /></td>
                    <td className={styles.num}>{h.weight != null ? `${h.weight.toFixed(1)}%` : '—'}</td>
                    <td>{!h.closed && h.source !== 'bank' && <button className={styles.btnLink} onClick={() => onSell(h)}>Sell</button>}</td>
                  </tr>
                ))}
                {data.cash.map(c => (
                  <tr key={`cash-${c.accountId}`}>
                    <td>Cash &amp; other<div className={styles.small}>{c.accountName} · as reported by the bank</div></td>
                    <td></td><td></td><td className={styles.num}><strong>{money(c.value)}</strong></td><td></td><td></td><td></td>
                    <td className={styles.num}>{t.value ? `${(c.value / t.value * 100).toFixed(1)}%` : '—'}</td><td></td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>

      {alloc.length > 1 && (
        <div className={styles.twoCol}>
          <section className={styles.card} aria-label="Allocation by holding">
            <h3 className={styles.cardTitle}>Allocation by holding</h3>
            <Bars items={alloc.map(([k, v]) => ({ label: k, value: v }))} total={total} />
          </section>
          {data.accounts.length > 1 && (
            <section className={styles.card} aria-label="Allocation by account">
              <h3 className={styles.cardTitle}>By account</h3>
              <Bars items={data.accounts.filter(a => a.value > 0).sort((a, b) => b.value - a.value).map(a => ({ label: a.name, value: a.value }))}
                total={data.accounts.reduce((s, a) => s + Math.max(0, a.value), 0)} />
            </section>
          )}
        </div>
      )}
    </>
  );
}

/** Share of the total as labelled horizontal bars (one hue: the label, not the colour, says what each is). */
function Bars({ items, total }: { items: { label: string; value: number }[]; total: number }) {
  return (
    <ul className={styles.bars}>
      {items.map(i => {
        const share = total > 0 ? i.value / total * 100 : 0;
        return (
          <li key={i.label} className={styles.barRow} title={`${i.label}: ${money(i.value)} (${share.toFixed(1)}%)`}>
            <span className={styles.barLabel}>{i.label}</span>
            <span className={styles.barTrack}><span className={styles.barFill} style={{ width: `${Math.max(0.5, share)}%` }} /></span>
            <span className={styles.barValue}>{share.toFixed(1)}%<span className={styles.small}> {money(i.value, 0)}</span></span>
          </li>
        );
      })}
    </ul>
  );
}

// ── Trades tab ──────────────────────────────────────────────────────────────

function Trades({ accountId, version, onEdit }: { accountId: number | ''; version: number; onEdit: (t: Trade) => void }) {
  const [trades, setTrades] = useState<Trade[] | null>(null);
  const [filter, setFilter] = useState('');
  useEffect(() => { getTrades(accountId).then(setTrades).catch(() => setTrades([])); }, [accountId, version]);
  if (!trades) return <p className={styles.muted}>Loading…</p>;
  const match = wildcardMatcher(filter);
  const rows = trades.filter(t => match(t.symbol) || match(t.name) || match(tradeLabel(t.type)));
  return (
    <section className={styles.card} aria-label="Trades">
      <div className={styles.cardHead}>
        <h3 className={styles.cardTitle}>Trades ({trades.length})</h3>
        <input className={styles.search} placeholder="Filter (symbol, type…)" value={filter} onChange={e => setFilter(e.target.value)} aria-label="Filter trades" />
      </div>
      {rows.length === 0 ? <p className={styles.muted}>{trades.length === 0 ? 'No trades recorded yet — add one or import your brokerage history.' : 'No trades match.'}</p> : (
        <div className={styles.tableScroll}>
          <table className={styles.table}>
            <thead><tr><th>Date</th><th>Type</th><th>Symbol</th><th className={styles.num}>Shares</th><th className={styles.num}>Price</th><th className={styles.num}>Total</th><th>Account</th><th></th></tr></thead>
            <tbody>
              {rows.map(t => (
                <tr key={t.id}>
                  <td style={{ whiteSpace: 'nowrap' }}>{t.date}</td>
                  <td>{tradeLabel(t.type)}{t.type === 'Split' && t.splitRatio != null && <> ({t.splitRatio}:1)</>}{t.lotPicks.length > 0 && <span className={styles.badge}>chosen lots</span>}</td>
                  <td><Link className={styles.symbol} to={`/investments/${encodeURIComponent(t.symbol)}`}>{t.symbol}</Link>{t.notes && <div className={styles.small}>{t.notes}</div>}</td>
                  <td className={styles.num}>{t.shares ? shares(t.shares) : ''}</td>
                  <td className={styles.num}>{t.price != null ? money(t.price) : ''}</td>
                  <td className={styles.num}>{t.total != null ? money(t.total) : ''}</td>
                  <td>{t.accountName}</td>
                  <td><button className={styles.btnLink} onClick={() => onEdit(t)}>Edit</button></td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </section>
  );
}

// ── Gains & income tab ──────────────────────────────────────────────────────

function Gains({ accountId, version }: { accountId: number | ''; version: number }) {
  const [year, setYear] = useState<number | ''>(new Date().getFullYear());
  const [r, setR] = useState<RealizedReport | null>(null);
  useEffect(() => { getRealized(year, accountId).then(setR).catch(() => setR(null)); }, [year, accountId, version]);
  if (!r) return <p className={styles.muted}>Loading…</p>;
  const years = [...new Set([new Date().getFullYear(), ...r.years])].sort((a, b) => b - a);
  return (
    <>
      <div className={styles.toolbar}>
        <label className={styles.filter}>Year{' '}
          <select value={year} onChange={e => setYear(e.target.value === '' ? '' : Number(e.target.value))}>
            {years.map(y => <option key={y} value={y}>{y}</option>)}
            <option value="">All years</option>
          </select>
        </label>
      </div>
      <section className={styles.tiles} aria-label="Gains summary">
        <div className={styles.tile}><span className={styles.tileLabel}>Short-term gains</span><strong className={styles.tileValue}><Change value={r.totals.shortTerm} /></strong><span className={styles.tileSub}>held a year or less</span></div>
        <div className={styles.tile}><span className={styles.tileLabel}>Long-term gains</span><strong className={styles.tileValue}><Change value={r.totals.longTerm} /></strong><span className={styles.tileSub}>held over a year</span></div>
        <div className={styles.tile}><span className={styles.tileLabel}>Proceeds</span><strong className={styles.tileValue}>{money(r.totals.proceeds)}</strong><span className={styles.tileSub}>cost {money(r.totals.cost)}</span></div>
        <div className={styles.tile}><span className={styles.tileLabel}>Dividends</span><strong className={styles.tileValue}>{money(r.totals.dividends)}</strong></div>
      </section>
      <p className={styles.hint}>Worked out from your recorded trades (chosen lots, else oldest first). For your tax return, use your brokerage's 1099-B — it's the official record.</p>
      <section className={styles.card} aria-label="Sales">
        <h3 className={styles.cardTitle}>Sales</h3>
        {r.sales.length === 0 ? <p className={styles.muted}>No sales {year ? `in ${year}` : 'recorded'}.</p> : (
          <div className={styles.tableScroll}>
            <table className={styles.table}>
              <thead><tr><th>Sold</th><th>Symbol</th><th>Bought</th><th className={styles.num}>Shares</th><th className={styles.num}>Proceeds</th><th className={styles.num}>Cost</th><th className={styles.num}>Gain</th><th>Term</th></tr></thead>
              <tbody>{r.sales.map((s, i) => (
                <tr key={i}><td>{s.soldOn}</td><td><Link className={styles.symbol} to={`/investments/${encodeURIComponent(s.symbol)}`}>{s.symbol}</Link><div className={styles.small}>{s.accountName}</div></td>
                  <td>{s.acquired}</td><td className={styles.num}>{shares(s.shares)}</td><td className={styles.num}>{money(s.proceeds)}</td><td className={styles.num}>{money(s.cost)}</td>
                  <td className={styles.num}><Change value={s.gain} /></td><td>{s.longTerm ? 'Long' : 'Short'}</td></tr>
              ))}</tbody>
            </table>
          </div>
        )}
      </section>
      <section className={styles.card} aria-label="Dividends">
        <h3 className={styles.cardTitle}>Dividends</h3>
        {r.dividends.length === 0 ? <p className={styles.muted}>No dividends {year ? `in ${year}` : 'recorded'}.</p> : (
          <div className={styles.tableScroll}>
            <table className={styles.table}>
              <thead><tr><th>Date</th><th>Symbol</th><th>Account</th><th className={styles.num}>Amount</th><th></th></tr></thead>
              <tbody>{r.dividends.map((d, i) => (
                <tr key={i}><td>{d.date}</td><td>{d.symbol}</td><td>{d.accountName}</td><td className={styles.num}>{money(d.amount)}</td><td className={styles.small}>{d.reinvested ? 'reinvested' : 'cash'}</td></tr>
              ))}</tbody>
            </table>
          </div>
        )}
      </section>
    </>
  );
}
