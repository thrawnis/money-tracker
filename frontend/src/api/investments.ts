import api from './client';

export type TradeType = 'Buy' | 'Sell' | 'Dividend' | 'Reinvest' | 'Split' | 'TransferIn' | 'TransferOut';
export type Period = '1D' | '5D' | '1W' | '1M' | '3M' | '6M' | 'YTD' | '1Y' | '5Y' | 'MAX';

export interface Holding {
  accountId: number;
  accountName: string;
  symbol: string;
  name?: string | null;
  shares: number;
  cost?: number | null;
  price?: number | null;
  priceDate?: string | null;
  /** An intraday price: when it traded (UTC ISO). Null for a daily close. */
  priceTime?: string | null;
  /** market: latest close from the price service; bank: as reported by the brokerage; trade: your last trade price. */
  priceSource: 'market' | 'bank' | 'trade' | 'none';
  value?: number | null;
  gain?: number | null;
  gainPct?: number | null;
  dayChange?: number | null;
  avgCost?: number | null;
  /** trades: from your recorded trades; bank: from bank sync only; both: trades, with the bank's numbers alongside. */
  source: 'trades' | 'bank' | 'both';
  weight?: number | null;
  bankShares?: number | null;
  bankValue?: number | null;
  mismatch: boolean;
  realized?: number | null;
  dividends?: number | null;
  warnings: string[];
  priceError?: string | null;
  closed: boolean;
}

export interface InvestmentAccount {
  id: number;
  name: string;
  synced: boolean;
  value: number;
  cost?: number | null;
  cash: number;
  holdings: number;
  bankValue?: number | null;
  bankValueDate?: string | null;
}

export interface InvestmentOverview {
  pricesConfigured: boolean;
  asOf?: string | null;
  /** Latest intraday price time among the holdings (UTC ISO), if any. */
  asOfTime?: string | null;
  /** Minutes between intraday updates (PRICE_REFRESH_MINUTES); 0 = daily closes only. */
  refreshMinutes?: number;
  totals: {
    value: number; cost: number; gain: number; gainPct?: number | null; costMissing: number;
    dayChange?: number | null; cash: number;
    realizedYtd: number; realizedAll: number; dividendsYtd: number; dividends12m: number;
  };
  accounts: InvestmentAccount[];
  holdings: Holding[];
  cash: { accountId: number; accountName: string; value: number }[];
}

export interface ValueHistory {
  dates: string[];
  value: (number | null)[];
  cost: (number | null)[];
  /** Accounts whose records start after the chart does (bank sync began later). */
  lateStarts?: { account: string; since: string }[];
  change?: number | null;
  changePct?: number | null;
}

export interface Lot {
  lotTradeId: number;
  acquired: string;
  shares: number;
  cost: number;
  costPerShare: number;
  value?: number | null;
  gain?: number | null;
  longTerm?: boolean;
  daysHeld?: number;
}

export interface RealizedSale {
  sellTradeId: number;
  soldOn: string;
  lotTradeId?: number;
  acquired: string;
  shares: number;
  proceeds: number;
  cost: number;
  gain: number;
  longTerm: boolean;
}

export interface Trade {
  id: number;
  accountId: number;
  accountName?: string;
  date: string;
  type: TradeType;
  symbol: string;
  name?: string | null;
  shares: number;
  price?: number | null;
  fees: number;
  amount?: number | null;
  splitRatio?: number | null;
  acquiredDate?: string | null;
  notes?: string | null;
  total?: number | null;
  lotPicks: { lotTradeId: number; shares: number }[];
  imported: boolean;
}

export interface SecurityDetail {
  symbol: string;
  name?: string | null;
  exchange?: string | null;
  priceError?: string | null;
  pricesFrom?: string | null;
  prices: { dates: string[]; close: number[]; changePct?: number | null; priceChangePct?: number | null; high52?: number | null; low52?: number | null };
  /** 1D/5D: kept intraday prices (stocks/ETFs). Absent for mutual funds or before any are kept. */
  intraday?: { times: string[]; price: number[]; changePct?: number | null; keptDays: number } | null;
  positions: (Omit<Holding, 'symbol' | 'name' | 'weight' | 'mismatch' | 'realized' | 'dividends' | 'priceError' | 'closed'> & {
    bankCost?: number | null;
    lots: Lot[];
    realized: RealizedSale[];
    dividends: { date: string; amount: number; reinvested: boolean }[];
  })[];
  trades: Trade[];
}

export interface RealizedReport {
  years: number[];
  totals: { shortTerm: number; longTerm: number; proceeds: number; cost: number; dividends: number };
  sales: (RealizedSale & { accountId: number; accountName: string; symbol: string; name?: string | null })[];
  dividends: { accountName: string; symbol: string; date: string; amount: number; reinvested: boolean }[];
}

export interface TradeInput {
  accountId: number;
  date: string;
  type: TradeType;
  symbol: string;
  name?: string | null;
  shares?: number | null;
  price?: number | null;
  fees?: number | null;
  amount?: number | null;
  splitRatio?: number | null;
  acquiredDate?: string | null;
  notes?: string | null;
  lotPicks?: { lotTradeId: number; shares: number }[] | null;
}

export interface ImportPreviewRow {
  row: number;
  date?: string | null;
  type?: TradeType | null;
  symbol?: string | null;
  name?: string | null;
  shares: number;
  price?: number | null;
  fees: number;
  amount?: number | null;
  action: string;
  skip?: string | null;
  alreadyImported: boolean;
}

const q = (o: Record<string, string | number | null | undefined>) =>
  Object.fromEntries(Object.entries(o).filter(([, v]) => v != null && v !== ''));

export const getInvestments = (accountId?: number | ''): Promise<InvestmentOverview> =>
  api.get('/investments', { params: q({ accountId }) }).then(r => r.data);
export const getInvestmentHistory = (period: Period, accountId?: number | '', symbol?: string): Promise<ValueHistory> =>
  api.get('/investments/history', { params: q({ period, accountId, symbol }) }).then(r => r.data);
export const getSecurity = (symbol: string, period: Period, accountId?: number | ''): Promise<SecurityDetail> =>
  api.get(`/investments/securities/${encodeURIComponent(symbol)}`, { params: q({ period, accountId }) }).then(r => r.data);
export const getRealized = (year?: number | '', accountId?: number | ''): Promise<RealizedReport> =>
  api.get('/investments/realized', { params: q({ year, accountId }) }).then(r => r.data);
export const getTrades = (accountId?: number | '', symbol?: string): Promise<Trade[]> =>
  api.get('/investments/trades', { params: q({ accountId, symbol }) }).then(r => r.data);
export const getLots = (accountId: number, symbol: string, date: string, excludeTradeId?: number): Promise<Lot[]> =>
  api.get('/investments/lots', { params: q({ accountId, symbol, date, excludeTradeId }) }).then(r => r.data);
export const createTrade = (t: TradeInput): Promise<{ id: number }> => api.post('/investments/trades', t).then(r => r.data);
export const updateTrade = (id: number, t: TradeInput): Promise<void> => api.put(`/investments/trades/${id}`, t).then(() => undefined);
export const deleteTrade = (id: number): Promise<void> => api.delete(`/investments/trades/${id}`).then(() => undefined);
export const refreshPrices = (): Promise<{ message: string }> => api.post('/investments/prices/refresh').then(r => r.data);

export const previewTradeImport = (file: File, accountId: number): Promise<ImportPreviewRow[]> => {
  const fd = new FormData();
  fd.append('file', file);
  fd.append('accountId', String(accountId));
  return api.post('/investments/import/preview', fd).then(r => r.data);
};
export const importTrades = (file: File, accountId: number, excludeRows: number[]): Promise<{ imported: number }> => {
  const fd = new FormData();
  fd.append('file', file);
  fd.append('accountId', String(accountId));
  fd.append('excludeRows', JSON.stringify(excludeRows));
  return api.post('/investments/import', fd).then(r => r.data);
};

export const TRADE_TYPES: { value: TradeType; label: string }[] = [
  { value: 'Buy', label: 'Buy' },
  { value: 'Sell', label: 'Sell' },
  { value: 'Dividend', label: 'Dividend (cash)' },
  { value: 'Reinvest', label: 'Dividend reinvested' },
  { value: 'Split', label: 'Stock split' },
  { value: 'TransferIn', label: 'Transfer in' },
  { value: 'TransferOut', label: 'Transfer out' },
];
export const tradeLabel = (t: TradeType) => TRADE_TYPES.find(x => x.value === t)?.label ?? t;
