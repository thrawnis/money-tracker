import { useEffect, useMemo, useState } from 'react';
import {
  createTrade, updateTrade, deleteTrade, getLots, TRADE_TYPES,
  type Lot, type Trade, type TradeInput, type TradeType,
} from '../api/investments';
import { useUnsavedChanges } from '../hooks/useUnsavedChanges';
import { isLongTerm } from '../utils/investmentFormat';
import { confirmDialog } from '../utils/dialogs';
import styles from './AccountEditModal.module.css';
import inv from '../pages/Investments.module.css';

type ApiError = { response?: { data?: { message?: string } } };

interface Props {
  accounts: { id: number; name: string }[];
  /** Symbols already held, offered as suggestions. */
  symbols: string[];
  trade?: Trade;
  /** Starting values for a new trade (e.g. "Sell" from a holding). */
  initial?: Partial<TradeInput>;
  onSaved: () => void;
  onClose: () => void;
}

const today = () => new Date().toLocaleDateString('en-CA');
const money = (n: number) => n.toLocaleString('en-US', { style: 'currency', currency: 'USD' });
const num = (s: string) => { const v = Number(s.replace(/[$,\s]/g, '')); return s.trim() === '' || !Number.isFinite(v) ? null : v; };
const str = (n?: number | null) => (n == null ? '' : String(n));

/** Record or edit one trade: buy, sell (with lot choice), dividend, reinvestment, split, transfer. */
export default function TradeDialog({ accounts, symbols, trade, initial, onSaved, onClose }: Props) {
  const editing = !!trade;
  const [accountId, setAccountId] = useState<number | ''>(trade?.accountId ?? initial?.accountId ?? (accounts.length === 1 ? accounts[0].id : ''));
  const [type, setType] = useState<TradeType>(trade?.type ?? initial?.type ?? 'Buy');
  const [date, setDate] = useState(trade?.date ?? initial?.date ?? today());
  const [symbol, setSymbol] = useState(trade?.symbol ?? initial?.symbol ?? '');
  const [name, setName] = useState(trade?.name ?? '');
  const [shares, setShares] = useState(str(trade?.shares || null) || str(initial?.shares));
  const [price, setPrice] = useState(str(trade?.price) || str(initial?.price));
  const [fees, setFees] = useState(trade?.fees ? String(trade.fees) : '');
  const [amount, setAmount] = useState(str(trade?.amount));
  const [ratio, setRatio] = useState(str(trade?.splitRatio));
  const [acquired, setAcquired] = useState(trade?.acquiredDate ?? '');
  const [notes, setNotes] = useState(trade?.notes ?? '');
  const [chooseLots, setChooseLots] = useState((trade?.lotPicks.length ?? 0) > 0);
  const [picks, setPicks] = useState<Record<number, string>>(
    Object.fromEntries((trade?.lotPicks ?? []).map(p => [p.lotTradeId, String(p.shares)])));
  // Lots loaded for one account/symbol/date (ignored once any of those change).
  const [loaded, setLoaded] = useState<{ key: string; lots: Lot[] } | null>(null);
  const [dirty, setDirty] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  useUnsavedChanges(dirty && !busy);
  const touch = <T,>(set: (v: T) => void) => (v: T) => { set(v); setDirty(true); };

  const isSale = type === 'Sell' || type === 'TransferOut';
  const hasShares = type !== 'Dividend' && type !== 'Split';
  const hasPrice = type === 'Buy' || type === 'Sell' || type === 'Reinvest' || type === 'TransferIn';
  const hasFees = type === 'Buy' || type === 'Sell' || type === 'Reinvest';

  // A sale's choosable lots: what was held just before it.
  const lotsKey = isSale && chooseLots && accountId !== '' && symbol.trim() && date ? `${accountId}|${symbol.trim()}|${date}` : null;
  useEffect(() => {
    if (!lotsKey || accountId === '') return;
    let stale = false;
    const t = setTimeout(() => {
      getLots(accountId, symbol.trim(), date, trade?.id)
        .then(l => { if (!stale) setLoaded({ key: lotsKey, lots: l }); })
        .catch(() => { if (!stale) setLoaded({ key: lotsKey, lots: [] }); });
    }, 300);
    return () => { stale = true; clearTimeout(t); };
  }, [lotsKey, accountId, symbol, date, trade?.id]);
  const lots = loaded && loaded.key === lotsKey ? loaded.lots : null;

  const sh = num(shares) ?? 0;
  const px = num(price) ?? 0;
  const fe = num(fees) ?? 0;
  const picked = Object.values(picks).reduce((s, v) => s + (num(v) ?? 0), 0);
  const total = useMemo(() => {
    if (type === 'Buy') return sh * px + fe;
    if (type === 'Sell') return sh * px - fe;
    if (type === 'Reinvest') return num(amount) ?? sh * px;
    if (type === 'Dividend') return num(amount) ?? 0;
    if (type === 'TransferIn') return sh * px;
    return null;
  }, [type, sh, px, fe, amount]);

  const close = async () => {
    if (dirty && !(await confirmDialog('Discard this trade?', { confirmLabel: 'Discard' }))) return;
    onClose();
  };

  const save = async () => {
    setError('');
    if (accountId === '') { setError('Choose the account.'); return; }
    const input: TradeInput = {
      accountId, date, type, symbol: symbol.trim().toUpperCase(), name: name.trim() || null,
      shares: hasShares ? num(shares) : null,
      price: hasPrice ? num(price) : null,
      fees: hasFees ? num(fees) : null,
      amount: type === 'Dividend' || type === 'Reinvest' ? num(amount) : null,
      splitRatio: type === 'Split' ? num(ratio) : null,
      acquiredDate: type === 'TransferIn' && acquired ? acquired : null,
      notes: notes.trim() || null,
      lotPicks: isSale && chooseLots
        ? Object.entries(picks).map(([id, v]) => ({ lotTradeId: Number(id), shares: num(v) ?? 0 })).filter(p => p.shares > 0)
        : null,
    };
    setBusy(true);
    try {
      if (trade) await updateTrade(trade.id, input); else await createTrade(input);
      setDirty(false);
      onSaved();
    } catch (err) {
      setError((err as ApiError)?.response?.data?.message ?? 'Failed to save the trade.');
    } finally { setBusy(false); }
  };

  const remove = async () => {
    if (!trade) return;
    if (!(await confirmDialog(`Delete this ${trade.type.toLowerCase()} of ${trade.symbol} on ${trade.date}? Holdings, cost basis and gains are recalculated without it.`,
      { title: 'Delete trade', confirmLabel: 'Delete', danger: true }))) return;
    setBusy(true);
    try { await deleteTrade(trade.id); setDirty(false); onSaved(); }
    catch (err) { setError((err as ApiError)?.response?.data?.message ?? 'Failed to delete.'); setBusy(false); }
  };

  return (
    <div className={styles.overlay} onClick={e => { if (e.target === e.currentTarget) void close(); }}>
      <div className={styles.modal} style={{ width: 560 }} role="dialog" aria-label={editing ? 'Edit trade' : 'Add trade'}>
        <div className={styles.modalHeader}>
          <span className={styles.modalTitle}>{editing ? 'Edit trade' : 'Add trade'}</span>
          <button type="button" className={styles.closeBtn} onClick={() => void close()} aria-label="Close">✕</button>
        </div>
        <form className={styles.modalBody} onSubmit={e => { e.preventDefault(); void save(); }}>
          <div className={inv.formGrid}>
            <div className={styles.field}>
              <label className={styles.label} htmlFor="tr-type">Type</label>
              <select id="tr-type" className={styles.select} value={type} onChange={e => touch(setType)(e.target.value as TradeType)}>
                {TRADE_TYPES.map(t => <option key={t.value} value={t.value}>{t.label}</option>)}
              </select>
            </div>
            <div className={styles.field}>
              <label className={styles.label} htmlFor="tr-date">Date</label>
              <input id="tr-date" type="date" className={styles.input} value={date} max={today()} onChange={e => touch(setDate)(e.target.value)} required />
            </div>
            <div className={styles.field}>
              <label className={styles.label} htmlFor="tr-account">Account</label>
              <select id="tr-account" className={styles.select} value={accountId} onChange={e => touch(setAccountId)(e.target.value === '' ? '' : Number(e.target.value))}>
                <option value="">Choose…</option>
                {accounts.map(a => <option key={a.id} value={a.id}>{a.name}</option>)}
              </select>
            </div>
            <div className={styles.field}>
              <label className={styles.label} htmlFor="tr-symbol">Symbol</label>
              <input id="tr-symbol" className={styles.input} value={symbol} list="tr-symbols" autoCapitalize="characters" autoComplete="off"
                placeholder="e.g. VTI" onChange={e => touch(setSymbol)(e.target.value.toUpperCase())} required />
              <datalist id="tr-symbols">{symbols.map(s => <option key={s} value={s} />)}</datalist>
            </div>
          </div>

          {hasShares && (
            <div className={inv.formGrid}>
              <div className={styles.field}>
                <label className={styles.label} htmlFor="tr-shares">Shares</label>
                <input id="tr-shares" className={styles.input} inputMode="decimal" value={shares} onChange={e => touch(setShares)(e.target.value)} />
              </div>
              {hasPrice && (
                <div className={styles.field}>
                  <label className={styles.label} htmlFor="tr-price">{type === 'TransferIn' ? 'Original cost per share' : 'Price per share'}</label>
                  <input id="tr-price" className={styles.input} inputMode="decimal" value={price} onChange={e => touch(setPrice)(e.target.value)} />
                </div>
              )}
              {hasFees && (
                <div className={styles.field}>
                  <label className={styles.label} htmlFor="tr-fees">Fees</label>
                  <input id="tr-fees" className={styles.input} inputMode="decimal" value={fees} placeholder="0.00" onChange={e => touch(setFees)(e.target.value)} />
                </div>
              )}
            </div>
          )}

          {(type === 'Dividend' || type === 'Reinvest') && (
            <div className={styles.field}>
              <label className={styles.label} htmlFor="tr-amount">Dividend amount</label>
              <input id="tr-amount" className={styles.input} inputMode="decimal" value={amount}
                placeholder={type === 'Reinvest' && sh && px ? (sh * px).toFixed(2) : '0.00'} onChange={e => touch(setAmount)(e.target.value)} />
            </div>
          )}
          {type === 'Split' && (
            <div className={styles.field}>
              <label className={styles.label} htmlFor="tr-ratio">New shares for each old share</label>
              <input id="tr-ratio" className={styles.input} inputMode="decimal" value={ratio} placeholder="2" onChange={e => touch(setRatio)(e.target.value)} />
              <span className={styles.label} style={{ fontWeight: 400 }}>2 for a 2-for-1 split, 0.1 for a 1-for-10 reverse split. Cost basis stays the same.</span>
            </div>
          )}
          {type === 'TransferIn' && (
            <div className={styles.field}>
              <label className={styles.label} htmlFor="tr-acq">Originally bought on (for short/long-term)</label>
              <input id="tr-acq" type="date" className={styles.input} value={acquired} max={date} onChange={e => touch(setAcquired)(e.target.value)} />
            </div>
          )}

          {isSale && (
            <fieldset className={inv.lotChoice}>
              <legend className={styles.label}>Which shares</legend>
              <label className={styles.checkLabel}>
                <input type="radio" name="tr-lots" checked={!chooseLots} onChange={() => { setChooseLots(false); setDirty(true); }} /> Oldest first (FIFO)
              </label>
              <label className={styles.checkLabel}>
                <input type="radio" name="tr-lots" checked={chooseLots} onChange={() => { setChooseLots(true); setDirty(true); }} /> Choose lots
              </label>
              {chooseLots && (
                lots === null ? <p className={inv.muted}>{accountId === '' || !symbol ? 'Choose the account and symbol first.' : 'Loading lots…'}</p>
                  : lots.length === 0 ? <p className={inv.muted}>No shares of {symbol} were held in this account on {date}.</p>
                    : (
                      <div className={inv.tableScroll}>
                        <table className={inv.table}>
                          <thead><tr><th>Bought</th><th className={inv.num}>Shares</th><th className={inv.num}>Cost/share</th><th className={inv.num}>Sell</th></tr></thead>
                          <tbody>
                            {lots.map(l => (
                              <tr key={l.lotTradeId}>
                                <td>{l.acquired} · {isLongTerm(l.acquired, date) ? 'long-term' : 'short-term'}</td>
                                <td className={inv.num}>{l.shares}</td>
                                <td className={inv.num}>{money(l.costPerShare)}</td>
                                <td className={inv.num}>
                                  <input className={styles.input} style={{ width: 90 }} inputMode="decimal" aria-label={`Shares from the ${l.acquired} lot`}
                                    value={picks[l.lotTradeId] ?? ''} placeholder="0"
                                    onChange={e => { setPicks(p => ({ ...p, [l.lotTradeId]: e.target.value })); setDirty(true); }} />
                                </td>
                              </tr>
                            ))}
                          </tbody>
                        </table>
                        <p className={inv.muted}>
                          {picked.toLocaleString('en-US', { maximumFractionDigits: 6 })} of {sh} shares chosen
                          {sh - picked > 0.0000001 && picked > 0 && <> — the other {(sh - picked).toLocaleString('en-US', { maximumFractionDigits: 6 })} come from the oldest lots</>}
                          {picked - sh > 0.0000001 && <strong> — more than this sale</strong>}.
                        </p>
                      </div>
                    )
              )}
            </fieldset>
          )}

          <div className={styles.field}>
            <label className={styles.label} htmlFor="tr-name">Security name (optional)</label>
            <input id="tr-name" className={styles.input} value={name} placeholder="Filled in from the price service when known" onChange={e => touch(setName)(e.target.value)} />
          </div>
          <div className={styles.field}>
            <label className={styles.label} htmlFor="tr-notes">Notes</label>
            <textarea id="tr-notes" className={styles.textarea} rows={2} value={notes} onChange={e => touch(setNotes)(e.target.value)} />
          </div>

          {total != null && total !== 0 && (
            <p className={inv.totalLine}>
              {type === 'Buy' ? 'Total cost' : type === 'Sell' ? 'Proceeds' : type === 'TransferIn' ? 'Cost basis' : 'Dividend'}: <strong>{money(total)}</strong>
            </p>
          )}
          {error && <div className={styles.error}>{error}</div>}
          <div className={styles.actions}>
            <button type="submit" className={styles.btnPrimary} disabled={busy}>{busy ? 'Saving…' : 'Save'}</button>
            <button type="button" className={styles.btnSecondary} onClick={() => void close()} disabled={busy}>Cancel</button>
            {editing && <><span style={{ flex: 1 }} /><button type="button" className={styles.btnDanger} onClick={() => void remove()} disabled={busy}>Delete</button></>}
          </div>
        </form>
      </div>
    </div>
  );
}
