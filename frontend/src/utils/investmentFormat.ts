import type { Period } from '../api/investments';

export const PERIODS: Period[] = ['1W', '1M', '3M', '6M', 'YTD', '1Y', '5Y', 'MAX'];
/** A holding's price chart also offers intraday periods (from the kept hourly prices). */
export const PRICE_PERIODS: Period[] = ['1D', '5D', '1M', '3M', '6M', 'YTD', '1Y', '5Y', 'MAX'];
export const periodLabel = (p: Period) => (p === 'MAX' ? 'Max' : p);

export const money = (n?: number | null, digits = 2) =>
  n == null ? '—' : n.toLocaleString('en-US', { style: 'currency', currency: 'USD', minimumFractionDigits: digits, maximumFractionDigits: digits });
export const signed = (n?: number | null) => (n == null ? '—' : `${n > 0 ? '+' : n < 0 ? '−' : ''}${money(Math.abs(n))}`);
export const pct = (n?: number | null) => (n == null ? '' : `${n > 0 ? '+' : n < 0 ? '−' : ''}${Math.abs(n).toFixed(2)}%`);
export const shares = (n: number) => n.toLocaleString('en-US', { maximumFractionDigits: 6 });

/** Held more than a year on the given day (long-term). */
export const isLongTerm = (acquired: string, onDay: string) => {
  const a = new Date(acquired + 'T00:00:00');
  a.setFullYear(a.getFullYear() + 1);
  return new Date(onDay + 'T00:00:00') > a;
};

/** "Dec 4, 2:00 PM" for an intraday price time (shown in the viewer's own time). */
export const priceTimeLabel = (iso: string) =>
  new Date(iso).toLocaleString('en-US', { month: 'short', day: 'numeric', hour: 'numeric', minute: '2-digit' });
