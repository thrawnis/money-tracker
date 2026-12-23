import api from './client';

export interface AdminUser {
  id: string; email: string; isMe: boolean; isAdmin: boolean; isDemo: boolean; createdAt: string; emailConfirmed: boolean;
  lastSeen: string | null; activeSessions: number; passkeys: number; totp: boolean; mfaEnrolled: boolean; sso: boolean;
  locked: boolean; lockedOutUntil: string | null; accounts: number; transactions: number;
  lastBackupOn: string | null; backupError: string | null; drillAt: string | null; drillError: string | null;
  lastBankSync: string | null; bankSyncProblems: boolean;
}
export interface AdminJobs {
  prices: { configured: boolean; securities: number; lastDailyClose: string | null; lastIntradayQuote: string | null };
  backups: { available: boolean; dailyAt: string; users: number; backedUpToday: number; withErrors: number };
  restoreDrill: { every: string; checkedUsers: number; failing: number; lastRun: string | null };
  bankSync: { connections: number; lastSync: string | null; withProblems: number };
}

export const getAdminUsers = () => api.get<AdminUser[]>('/admin/users').then(r => r.data);
export const getAdminJobs = () => api.get<AdminJobs>('/admin/jobs').then(r => r.data);
export const adminLock = (id: string) => api.post(`/admin/users/${id}/lock`);
export const adminUnlock = (id: string) => api.post(`/admin/users/${id}/unlock`);
export const adminSignOut = (id: string) => api.post<{ sessionsEnded: number }>(`/admin/users/${id}/sign-out`).then(r => r.data);
export const adminResetMfa = (id: string) => api.post(`/admin/users/${id}/reset-mfa`);
