import { useCallback, useEffect, useState } from 'react';
import { Navigate } from 'react-router-dom';
import { useAuth } from '../contexts/auth-context';
import { usePageTitle } from '../hooks/usePageTitle';
import { confirmDialog } from '../utils/dialogs';
import { matchesWildcard } from '../utils/wildcard';
import {
  getAdminUsers, getAdminJobs, adminLock, adminUnlock, adminSignOut, adminResetMfa,
  type AdminUser, type AdminJobs,
} from '../api/admin';
import styles from './Reports.module.css';
import adminStyles from './Admin.module.css';

const when = (d: string | null) => d ? new Date(d).toLocaleString('en-US', { month: 'short', day: 'numeric', year: 'numeric', hour: 'numeric', minute: '2-digit' }) : '—';
const day = (d: string | null) => d ? new Date(d.length === 10 ? d + 'T00:00:00' : d).toLocaleDateString('en-US', { month: 'short', day: 'numeric', year: 'numeric' }) : '—';
type ApiError = { response?: { data?: { message?: string } } };

/**
 * Admins only: every account's sign-in and backup state, background jobs,
 * and lock / unlock / sign out / reset second factor. Shows counts and
 * status, never anyone's financial details.
 */
export default function Admin() {
  usePageTitle('Money Tracker');
  const { user } = useAuth();
  const [users, setUsers] = useState<AdminUser[] | null>(null);
  const [jobs, setJobs] = useState<AdminJobs | null>(null);
  const [filter, setFilter] = useState('');
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');
  const [busy, setBusy] = useState<string | null>(null);

  const load = useCallback(() => Promise.all([getAdminUsers(), getAdminJobs()])
    .then(([u, j]) => { setUsers(u); setJobs(j); })
    .catch(() => setError('Failed to load the admin page.')), []);
  useEffect(() => { if (user?.role === 'Admin') load(); }, [load, user?.role]);

  if (user && user.role !== 'Admin') return <Navigate to="/" replace />;

  const act = async (u: AdminUser, what: 'lock' | 'unlock' | 'signout' | 'mfa') => {
    const prompts = {
      lock: [`Lock ${u.email}? They're signed out everywhere and can't sign in until you unlock the account.`, 'Lock'],
      unlock: [`Unlock ${u.email}? They can sign in again.`, 'Unlock'],
      signout: [`Sign ${u.email} out on every device?`, 'Sign out'],
      mfa: [`Reset ${u.email}'s second factor? Their passkeys and authenticator app are removed and they're signed out. At their next sign-in (email and password) they set up a new one.`, 'Reset'],
    } as const;
    const [msg, label] = prompts[what];
    if (!(await confirmDialog(msg, { confirmLabel: label, danger: what !== 'unlock' }))) return;
    setBusy(u.id); setError(''); setNotice('');
    try {
      if (what === 'lock') await adminLock(u.id);
      else if (what === 'unlock') await adminUnlock(u.id);
      else if (what === 'signout') { const r = await adminSignOut(u.id); setNotice(`${u.email}: ${r.sessionsEnded} session(s) ended.`); }
      else await adminResetMfa(u.id);
      if (what !== 'signout') setNotice(`${u.email}: done.`);
      await load();
    } catch (err) {
      setError((err as ApiError)?.response?.data?.message ?? 'That didn\'t work. Please try again.');
    } finally { setBusy(null); }
  };

  const shown = (users ?? []).filter(u => !filter || matchesWildcard(u.email, filter));

  return (
    <div className={styles.page} style={{ display: 'block', padding: 20 }}>
      <h2 className={styles.pageTitle}>Admin</h2>
      {error && <p className={styles.errorMsg}>{error}</p>}
      {notice && <p style={{ color: 'var(--c-006600)', fontSize: 14 }} role="status">{notice}</p>}

      {jobs && (
        <section style={{ margin: '12px 0 20px' }}>
          <h3 style={{ margin: '0 0 6px' }}>Background jobs</h3>
          <div className={styles.tableWrapper}>
            <table className={styles.reportTable}>
              <tbody>
                <tr><td>Daily backups ({jobs.backups.dailyAt})</td><td>
                  {!jobs.backups.available ? <span className={styles.negative}>7-Zip isn't installed: backups are off</span>
                    : <>{jobs.backups.backedUpToday} of {jobs.backups.users} accounts backed up today{jobs.backups.withErrors > 0 && <span className={styles.negative}> · {jobs.backups.withErrors} with errors</span>}</>}
                </td></tr>
                <tr><td>Backup check (every {jobs.restoreDrill.every})</td><td>
                  {jobs.restoreDrill.checkedUsers === 0 ? 'Not run yet' : <>Last run {when(jobs.restoreDrill.lastRun)} · {jobs.restoreDrill.checkedUsers} checked
                    {jobs.restoreDrill.failing > 0 && <span className={styles.negative}> · {jobs.restoreDrill.failing} failing</span>}</>}
                </td></tr>
                <tr><td>Bank sync</td><td>
                  {jobs.bankSync.connections === 0 ? 'No connections' : <>{jobs.bankSync.connections} connection(s) · last sync {when(jobs.bankSync.lastSync)}
                    {jobs.bankSync.withProblems > 0 && <span className={styles.negative}> · {jobs.bankSync.withProblems} reporting problems</span>}</>}
                </td></tr>
                <tr><td>Investment prices</td><td>
                  {!jobs.prices.configured ? 'Not set up (PRICE_API_KEY)' : <>{jobs.prices.securities} securities · daily close {day(jobs.prices.lastDailyClose)} · latest quote {when(jobs.prices.lastIntradayQuote)}</>}
                </td></tr>
              </tbody>
            </table>
          </div>
        </section>
      )}

      <section>
        <div style={{ display: 'flex', alignItems: 'center', gap: 10, flexWrap: 'wrap', marginBottom: 6 }}>
          <h3 style={{ margin: 0 }}>Accounts{users ? ` (${users.length})` : ''}</h3>
          <input type="search" placeholder="Filter by email (* and ? work)" value={filter} onChange={e => setFilter(e.target.value)}
            aria-label="Filter accounts" style={{ minWidth: 220 }} />
        </div>
        {users === null ? <p>Loading…</p> : (
          <div className={styles.tableWrapper}>
            <table className={`${styles.reportTable} ${adminStyles.cards}`}>
              <thead>
                <tr>
                  <th>Email</th><th>Status</th><th>Second factor</th><th>Last seen</th><th className={styles.right}>Accounts / transactions</th>
                  <th>Backup</th><th>Backup check</th><th>Bank sync</th><th></th>
                </tr>
              </thead>
              <tbody>
                {shown.map(u => (
                  <tr key={u.id}>
                    <td>
                      {u.email}
                      <div style={{ fontSize: 12, opacity: 0.75 }}>
                        {[u.isAdmin && 'admin', u.isMe && 'you', u.isDemo && 'demo', !u.emailConfirmed && 'email not verified', `since ${day(u.createdAt)}`].filter(Boolean).join(' · ')}
                      </div>
                    </td>
                    <td data-label="Status">
                      {u.locked ? <span className={styles.negative}>Locked</span>
                        : u.lockedOutUntil ? <span className={styles.negative}>Too many tries until {when(u.lockedOutUntil)}</span>
                        : 'Active'}
                      <div style={{ fontSize: 12, opacity: 0.75 }}>{u.activeSessions} signed-in device(s)</div>
                    </td>
                    <td data-label="Second factor">
                      {!u.mfaEnrolled ? <span className={styles.negative}>None</span>
                        : [u.passkeys > 0 && `${u.passkeys} passkey${u.passkeys === 1 ? '' : 's'}`, u.totp && 'authenticator app', u.sso && 'SSO linked'].filter(Boolean).join(', ') || 'On'}
                    </td>
                    <td data-label="Last seen">{when(u.lastSeen)}</td>
                    <td data-label="Accounts / transactions" className={styles.right}>{u.accounts} / {u.transactions}</td>
                    <td data-label="Backup">{u.backupError ? <span className={styles.negative} title={u.backupError}>Failing</span> : day(u.lastBackupOn)}</td>
                    <td data-label="Backup check">{u.drillAt === null ? '—' : u.drillError ? <span className={styles.negative} title={u.drillError}>Failed {day(u.drillAt)}</span> : `OK ${day(u.drillAt)}`}</td>
                    <td data-label="Bank sync">{u.lastBankSync === null ? '—' : <>{day(u.lastBankSync)}{u.bankSyncProblems && <span className={styles.negative}> · problems</span>}</>}</td>
                    <td data-label="">
                      {!u.isMe && (
                        <div style={{ display: 'flex', flexDirection: 'column', gap: 4, alignItems: 'stretch' }}>
                          {u.locked
                            ? <button className={styles.btnSecondary} disabled={busy === u.id} onClick={() => act(u, 'unlock')}>Unlock</button>
                            : <button className={styles.btnSecondary} disabled={busy === u.id} onClick={() => act(u, 'lock')}>Lock</button>}
                          <button className={styles.btnSecondary} disabled={busy === u.id || u.activeSessions === 0} onClick={() => act(u, 'signout')}>Sign out</button>
                          <button className={styles.btnSecondary} disabled={busy === u.id || !u.mfaEnrolled} onClick={() => act(u, 'mfa')}>Reset second factor</button>
                        </div>
                      )}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
        <p style={{ fontSize: 12.5, opacity: 0.75 }}>
          Admins are the emails in ADMIN_EMAILS on the server. This page never shows anyone's transactions or balances.
        </p>
      </section>
    </div>
  );
}
