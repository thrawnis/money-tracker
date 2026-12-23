import api from './client';

export interface Subscription {
  payeeId: number; payee: string; cadence: 'Weekly' | 'Monthly' | 'Quarterly' | 'Yearly';
  amount: number; previousAmount: number | null; changedOn: string | null; priceUp: boolean;
  yearlyCost: number; firstSeen: string; lastCharged: string; nextExpected: string;
  count: number; active: boolean; accountId: number; account: string; hidden: boolean; hasBill: boolean;
}
export interface SubscriptionsData { asOf: string; yearlyTotal: number; monthlyTotal: number; hiddenCount: number; subscriptions: Subscription[] }

export const getSubscriptions = (includeHidden = false) =>
  api.get<SubscriptionsData>('/subscriptions', { params: { includeHidden } }).then(r => r.data);
export const hideSubscription = (payeeId: number) => api.post(`/subscriptions/${payeeId}/hide`);
export const unhideSubscription = (payeeId: number) => api.post(`/subscriptions/${payeeId}/unhide`);
