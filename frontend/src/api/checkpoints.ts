import api from './client';

/** A reconciliation checkpoint: the statement's balance on a date, re-checked against the records now. */
export interface Checkpoint {
  id: number;
  date: string;
  statementBalance: number;
  /** Money Tracker's balance on that date, as the records are now. */
  appBalance: number;
  /** appBalance − statementBalance (0 when they match). */
  difference: number;
  matches: boolean;
  markedReconciled: boolean;
  notes?: string | null;
  createdAt: string;
}

export interface CheckpointList {
  checkpoints: Checkpoint[];
  /** Transactions added after a checkpoint but dated on or before it, not yet reviewed. */
  flaggedCount: number;
}

export const getCheckpoints = (accountId: number): Promise<CheckpointList> =>
  api.get(`/accounts/${accountId}/checkpoints`).then(r => r.data);

export const previewCheckpoint = (accountId: number, date: string): Promise<{ date: string; appBalance: number; unreconciled: number }> =>
  api.get(`/accounts/${accountId}/checkpoints/preview`, { params: { date } }).then(r => r.data);

export const createCheckpoint = (accountId: number, data: { date: string; statementBalance: number; markReconciled: boolean; notes?: string | null }) =>
  api.post<{ id: number; matches: boolean; difference: number; marked: number }>(`/accounts/${accountId}/checkpoints`, data).then(r => r.data);

export const deleteCheckpoint = (accountId: number, id: number): Promise<void> =>
  api.delete(`/accounts/${accountId}/checkpoints/${id}`).then(() => undefined);

/** Clears the review flag on these transactions (none = every flagged one in the account). */
export const markReviewed = (accountId: number, transactionIds?: number[]): Promise<{ reviewed: number }> =>
  api.post(`/accounts/${accountId}/checkpoints/reviewed`, { transactionIds: transactionIds ?? null }).then(r => r.data);
