import api from './client';

export interface Tag { id: number; name: string; isTaxRelated: boolean; transactionCount: number }

export const getTags = () => api.get<Tag[]>('/tags').then(r => r.data);
export const createTag = (name: string, isTaxRelated = false) => api.post<Tag>('/tags', { name, isTaxRelated }).then(r => r.data);
export const updateTag = (id: number, name: string, isTaxRelated: boolean) => api.put(`/tags/${id}`, { name, isTaxRelated });
export const deleteTag = (id: number) => api.delete(`/tags/${id}`);
/** Adds (or with remove, takes off) a tag on many transactions at once. */
export const applyTag = (id: number, transactionIds: number[], remove = false) =>
  api.post<{ updated: number }>(`/tags/${id}/apply`, { transactionIds, remove }).then(r => r.data);

export interface TagReportRow {
  id: number; name: string; isTaxRelated: boolean;
  moneyIn: number; moneyOut: number; net: number; count: number;
  byCategory: { category: string; amount: number }[];
  transactions: { id: number; date: string; accountId: number; accountName: string; payee: string | null; category: string; memo: string | null; amount: number }[] | null;
}
export const getTagReport = (params: { from?: string; to?: string; tagId?: number }) =>
  api.get<{ from: string; to: string; tags: TagReportRow[] }>('/reports/tags', { params }).then(r => r.data);

export interface TaxItem { id: number; date: string; accountId: number; accountName: string; payee: string | null; memo: string | null; amount: number }
export interface TaxGroup { id: number; name: string; total: number; count: number; items: TaxItem[] }
export interface TaxReportData {
  year: number; markedCategories: number; markedTags: number;
  categories: TaxGroup[]; tags: TaxGroup[];
  investments: {
    shortTerm: number; longTerm: number; proceeds: number; cost: number; dividends: number;
    sales: { accountName: string; symbol: string; acquired: string; soldOn: string; shares: number; proceeds: number; cost: number; gain: number; longTerm: boolean }[];
    dividendList: { accountName: string; symbol: string; date: string; amount: number; reinvested: boolean }[];
  };
}
export const getTaxReport = (year: number) => api.get<TaxReportData>('/reports/tax', { params: { year } }).then(r => r.data);
