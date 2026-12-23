import { type PayeeChoice } from '../components/PayeeResolveInput';
import ImportReviewTables from '../components/ImportReviewTables';
import { payeeChoicePayload } from '../utils/importReview';
import { useCallback, useState, useEffect, type FormEvent } from 'react';
import { useLocation, useNavigate, useSearchParams } from 'react-router-dom';
import { QRCodeSVG } from 'qrcode.react';
import { usePageTitle } from '../hooks/usePageTitle';
import { useAuth } from '../contexts/auth-context';
import api from '../api/client';
import {
  resetTotpSetup, resetTotpEnroll, getMfaStatus, passkeyAddBegin, passkeyAddComplete, renamePasskey, removePasskey, removeTotp,
  type PasskeyInfo,
} from '../api/auth';
import { createPasskey, defaultPasskeyName, passkeyErrorMessage, passkeysSupported } from '../utils/webauthn';
import { getDemoInfo, resetDemo } from '../api/demo';
import { useUnsavedChanges } from '../hooks/useUnsavedChanges';
import {
  getTemplate, previewImport, importWithDuplicates,
  resumeImportDraft, updateImportDraft, deleteImportDraft,
  IMPORT_DRAFTS_CHANGED, type PreviewResult,
} from '../api/import';
import { getCategories } from '../api/categories';
import { getAuditLog, type AuditEntry, type GetAuditParams } from '../api/audit';
import { getAccounts } from '../api/accounts';
import { listAccountBackups, downloadAccountBackup, type AccountBackupSummary } from '../api/accountBackups';
import { getPreferences, updatePreferences } from '../api/preferences';
import TimeZoneSelect from '../components/TimeZoneSelect';
import type { Account, Payee } from '../types';
import { getPayees } from '../api/payees';
import ExportModal from '../components/ExportModal';
import EmailDigestSettings from '../components/EmailDigestSettings';
import AiSettings from '../components/AiSettings';
import DailyBackups from '../components/DailyBackups';
import ReauthModal from '../components/ReauthModal';
import SsoLinkSection from '../components/SsoLinkSection';
import styles from './Settings.module.css';
import { confirmDialog, promptDialog } from '../utils/dialogs';
import { saveFile } from '../utils/download';

type Tab = 'preferences' | 'security' | 'ai' | 'restore' | 'export' | 'import' | 'backups' | 'audit';
const TABS: Tab[] = ['preferences', 'security', 'ai', 'restore', 'export', 'import', 'backups', 'audit'];

// ── Change Password ──

function ChangePasswordSection() {
  const { logout } = useAuth();
  const [currentPassword, setCurrentPassword] = useState('');
  const [newPassword, setNewPassword] = useState('');
  const [confirmPassword, setConfirmPassword] = useState('');
  const [loading, setLoading] = useState(false);
  const [signingOutAll, setSigningOutAll] = useState(false);
  const [resettingDemo, setResettingDemo] = useState(false);
  const [isDemoMode, setIsDemoMode] = useState(false);
  const [error, setError] = useState('');
  const [success, setSuccess] = useState('');

  useEffect(() => {
    getDemoInfo().then(info => setIsDemoMode(info.isDemoMode)).catch(() => {});
  }, []);

  useUnsavedChanges(!loading && (currentPassword !== '' || newPassword !== '' || confirmPassword !== ''));

  const validate = () => {
    if (!currentPassword) return 'Current password is required.';
    if (newPassword.length < 12) return 'New password must be at least 12 characters.';
    if (!/[A-Z]/.test(newPassword)) return 'New password must contain an uppercase letter.';
    if (!/[a-z]/.test(newPassword)) return 'New password must contain a lowercase letter.';
    if (!/[0-9]/.test(newPassword)) return 'New password must contain a digit.';
    if (newPassword !== confirmPassword) return 'Passwords do not match.';
    return null;
  };

  const handleSubmit = async (e: FormEvent) => {
    e.preventDefault();
    const err = validate();
    if (err) { setError(err); return; }
    setLoading(true);
    setError('');
    setSuccess('');
    try {
      const res = await api.post<{ message: string }>('/auth/change-password', { currentPassword, newPassword });
      setSuccess(res.data.message ?? 'Password changed successfully.');
      setCurrentPassword('');
      setNewPassword('');
      setConfirmPassword('');
    } catch (err: unknown) {
      const msg = (err as { response?: { data?: { message?: string } } })?.response?.data?.message;
      setError(msg ?? 'Failed to change password.');
    } finally {
      setLoading(false);
    }
  };

  const handleSignOutAll = async () => {
    if (!(await confirmDialog('Sign out of all sessions? You will be signed out on all devices.'))) return;
    setSigningOutAll(true);
    try {
      await api.post('/auth/logout-all');
      logout();
    } catch {
      setError('Failed to sign out all sessions.');
      setSigningOutAll(false);
    }
  };

  return (
    <>
      <div className={styles.sectionTitle}>Change Password</div>
      {isDemoMode && (
        <div className={styles.hint} style={{ marginBottom: 16 }}>
          Password changes are disabled for the demo account.
        </div>
      )}
      <form className={styles.tabForm} onSubmit={handleSubmit} style={isDemoMode ? { display: 'none' } : undefined}>
        <div className={styles.field}>
          <label className={styles.label}>Current Password</label>
          <input
            type="password"
            className={styles.input}
            value={currentPassword}
            onChange={e => setCurrentPassword(e.target.value)}
            autoComplete="current-password"
          />
        </div>
        <div className={styles.field}>
          <label className={styles.label}>New Password (≥12 chars, upper + lower + digit)</label>
          <input
            type="password"
            className={styles.input}
            value={newPassword}
            onChange={e => setNewPassword(e.target.value)}
            autoComplete="new-password"
          />
        </div>
        <div className={styles.field}>
          <label className={styles.label}>Confirm New Password</label>
          <input
            type="password"
            className={styles.input}
            value={confirmPassword}
            onChange={e => setConfirmPassword(e.target.value)}
            autoComplete="new-password"
          />
        </div>
        {error && <div className={styles.error}>{error}</div>}
        {success && <div className={styles.success}>{success}</div>}
        <button type="submit" className={styles.btnPrimary} disabled={loading}>
          {loading ? 'Saving…' : 'Change Password'}
        </button>
      </form>

      <hr className={styles.divider} />

      <div>
        <div className={styles.sectionTitle}>Sessions</div>
        <p className={styles.hint}>Sign out of all devices and browsers, including this one.</p>
        <button className={styles.btnDanger} onClick={handleSignOutAll} disabled={signingOutAll}>
          {signingOutAll ? 'Signing out…' : 'Sign Out All Sessions'}
        </button>
      </div>

      {isDemoMode && (
        <>
          <hr className={styles.divider} />
          <div>
            <div className={styles.sectionTitle}>Demo Data</div>
            <p className={styles.hint}>Reset all demo data back to its original state. This cannot be undone.</p>
            {error && <div className={styles.error}>{error}</div>}
            {success && <div className={styles.success}>{success}</div>}
            <button
              className={styles.btnDanger}
              disabled={resettingDemo}
              onClick={async () => {
                if (!(await confirmDialog('Reset all demo data to its original state?'))) return;
                setResettingDemo(true);
                setError('');
                setSuccess('');
                try {
                  await resetDemo();
                  setSuccess('Demo data has been reset successfully.');
                } catch {
                  setError('Failed to reset demo data.');
                } finally {
                  setResettingDemo(false);
                }
              }}
            >
              {resettingDemo ? 'Resetting…' : 'Reset Demo Data'}
            </button>
          </div>
        </>
      )}
    </>
  );
}

// ── Preferences ──

const SORT_FIELD_OPTIONS: { value: string; label: string }[] = [
  { value: 'date',     label: 'Date' },
  { value: 'payee',    label: 'Payee' },
  { value: 'category', label: 'Category' },
  { value: 'memo',     label: 'Memo' },
  { value: 'amount',   label: 'Amount' },
  { value: 'status',   label: 'Status' },
];

const DEFAULT_FUTURE_DAYS = 31;

function PreferencesTab() {
  const [sortBy, setSortBy] = useState('date');
  const [sortDir, setSortDir] = useState<'asc' | 'desc'>('desc');
  const [futureDays, setFutureDays] = useState(String(DEFAULT_FUTURE_DAYS));
  const [timeZoneId, setTimeZoneId] = useState('');
  const [loading, setLoading] = useState(true);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState('');
  const [saved, setSaved] = useState(false);

  useEffect(() => {
    getPreferences()
      .then(p => {
        setSortBy(p.defaultRegisterSortBy ?? 'date');
        setSortDir(p.defaultRegisterSortDir ?? 'desc');
        setFutureDays(String(p.defaultFutureDays ?? DEFAULT_FUTURE_DAYS));
        setTimeZoneId(p.timeZoneId ?? '');
      })
      .catch(() => setError('Failed to load preferences.'))
      .finally(() => setLoading(false));
  }, []);


  const handleSave = async () => {
    const days = Math.max(1, Math.min(3650, Number(futureDays) || DEFAULT_FUTURE_DAYS));
    setSaving(true);
    setError('');
    setSaved(false);
    try {
      await updatePreferences({
        defaultRegisterSortBy: sortBy,
        defaultRegisterSortDir: sortDir,
        defaultFutureDays: days,
        timeZoneId: timeZoneId || null,
      });
      setFutureDays(String(days));
      setSaved(true);
    } catch {
      setError('Failed to save preferences.');
    } finally {
      setSaving(false);
    }
  };

  const handleReset = async () => {
    setSaving(true);
    setError('');
    setSaved(false);
    try {
      await updatePreferences({
        defaultRegisterSortBy: null,
        defaultRegisterSortDir: null,
        defaultFutureDays: null,
        // Deliberately preserved: a timezone is required, so resetting it to
        // null would drop the user back onto the mandatory picker.
        timeZoneId: timeZoneId || null,
      });
      setSortBy('date');
      setSortDir('desc');
      setFutureDays(String(DEFAULT_FUTURE_DAYS));
      setSaved(true);
    } catch {
      setError('Failed to reset preferences.');
    } finally {
      setSaving(false);
    }
  };

  if (loading) return <div className={styles.tabSection}><p className={styles.hint}>Loading…</p></div>;

  return (
    <div className={styles.tabSection}>
      <p className={styles.hint}>
        Choose the sort field and direction the account register uses when you first open it. Manually changing
        the sort while viewing a register only applies for that visit — it doesn't change this default.
      </p>

      {error && <div className={styles.error}>{error}</div>}

      <div className={styles.prefGroup}>
        <p className={styles.prefGroupTitle}>Register default sort</p>
        <p className={styles.hint}>
          Choose the sort field and direction the account register uses when you first open it. Manually changing
          the sort while viewing a register only applies for that visit — it doesn't change this default.
        </p>
        <div style={{ display: 'flex', gap: 20, alignItems: 'flex-end', flexWrap: 'wrap' }}>
          <div>
            <label style={{ display: 'block', fontSize: 13, fontWeight: 700, marginBottom: 4 }}>Sort field</label>
            <select value={sortBy} onChange={e => { setSortBy(e.target.value); setSaved(false); }}>
              {SORT_FIELD_OPTIONS.map(o => <option key={o.value} value={o.value}>{o.label}</option>)}
            </select>
          </div>
          <div>
            <label style={{ display: 'block', fontSize: 13, fontWeight: 700, marginBottom: 4 }}>Sort direction</label>
            <select value={sortDir} onChange={e => { setSortDir(e.target.value as 'asc' | 'desc'); setSaved(false); }}>
              <option value="desc">Descending (newest / highest first)</option>
              <option value="asc">Ascending (oldest / lowest first)</option>
            </select>
          </div>
        </div>
      </div>

      <div className={styles.prefGroup}>
        <p className={styles.prefGroupTitle}>Time zone</p>
        <p className={styles.hint}>
          Decides what counts as "today" — the as-of-today balance on the Accounts page, Dashboard and register
          header, the report period shortcuts, and the moment a scheduled bill posts. Leave on UTC and those
          roll over at UTC midnight rather than yours.
        </p>
        <div>
          <label style={{ display: 'block', fontSize: 13, fontWeight: 700, marginBottom: 4 }}>Time zone</label>
          <TimeZoneSelect
            value={timeZoneId}
            onChange={id => { setTimeZoneId(id); setSaved(false); }}
          />
        </div>
      </div>

      <div className={styles.prefGroup}>
        <p className={styles.prefGroupTitle}>Upcoming transactions preview</p>
        <p className={styles.hint}>
          How many days ahead the register's "upcoming scheduled transactions" preview section looks. These are
          just a projected preview, not real transactions, until they're actually due.
        </p>
        <div>
          <label style={{ display: 'block', fontSize: 13, fontWeight: 700, marginBottom: 4 }}>Days ahead (preview)</label>
          <input
            type="number"
            min={1}
            max={3650}
            value={futureDays}
            onChange={e => { setFutureDays(e.target.value); setSaved(false); }}
            style={{ width: 90 }}
          />
        </div>
      </div>

      <div style={{ display: 'flex', gap: 10, alignItems: 'center' }}>
        <button className={styles.btnPrimary} onClick={handleSave} disabled={saving}>
          {saving ? 'Saving…' : 'Save'}
        </button>
        <button className={styles.btnSecondary} onClick={handleReset} disabled={saving}>
          Reset to Default
        </button>
        {saved && <span style={{ color: '#1a7a40', fontSize: 13 }}>Saved.</span>}
      </div>

      <div style={{ marginTop: 24 }}>
        <EmailDigestSettings />
      </div>
    </div>
  );
}

// ── Security ──

function SecurityTab() {
  const [status, setStatus] = useState<{ mfaEnrolled: boolean; totpEnrolled: boolean; passkeys: PasskeyInfo[] } | null>(null);
  // The action waiting on the identity check, if any.
  const [pending, setPending] = useState<
    { kind: 'totpReset' } | { kind: 'totpRemove' } | { kind: 'passkeyAdd' } | { kind: 'passkeyRemove'; passkey: PasskeyInfo } | null
  >(null);
  const [busy, setBusy] = useState(false);
  const [sharedKey, setSharedKey] = useState('');
  const [authenticatorUri, setAuthenticatorUri] = useState('');
  const [code, setCode] = useState('');
  const [confirming, setConfirming] = useState(false);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');

  // Live server-side state, not the auth context's login-time snapshot: an
  // abandoned reset leaves the app turned off server-side.
  const refresh = useCallback(() => getMfaStatus()
    .then(setStatus)
    .catch(() => setError('Failed to load two-factor status.')), []);
  useEffect(() => { refresh(); }, [refresh]);

  const inProgress = !!authenticatorUri;
  // A reset in progress means the old code no longer works — warn before
  // leaving with the new one unconfirmed.
  useUnsavedChanges(inProgress);

  const passkeyCount = status?.passkeys.length ?? 0;
  const onlyFactor = (isPasskey: boolean) =>
    isPasskey ? passkeyCount === 1 && !status?.totpEnrolled : passkeyCount === 0;

  const handleVerified = async (exportToken: string) => {
    const action = pending;
    setPending(null);
    if (!action) return;
    setBusy(true);
    setError('');
    setNotice('');
    try {
      if (action.kind === 'totpReset') {
        const res = await resetTotpSetup(exportToken);
        setSharedKey(res.sharedKey);
        setAuthenticatorUri(res.authenticatorUri);
      } else if (action.kind === 'totpRemove') {
        await removeTotp(exportToken);
        setNotice('Authenticator app removed. Sign in with your passkey from now on.');
      } else if (action.kind === 'passkeyAdd') {
        const options = await passkeyAddBegin(exportToken);
        const attestation = await createPasskey(options);
        await passkeyAddComplete(attestation, defaultPasskeyName());
        setNotice('Passkey added. You can use it the next time you sign in.');
      } else {
        await removePasskey(action.passkey.id, exportToken);
        setNotice(`Removed the passkey "${action.passkey.name || 'Passkey'}".`);
      }
      await refresh();
    } catch (err) {
      setError(passkeyErrorMessage(err));
      await refresh();
    } finally {
      setBusy(false);
    }
  };

  const handleConfirm = async () => {
    if (!code || code.length !== 6) {
      setError('Please enter a 6-digit code.');
      return;
    }
    setConfirming(true);
    setError('');
    try {
      await resetTotpEnroll(code);
      setAuthenticatorUri('');
      setSharedKey('');
      setCode('');
      setNotice('Authenticator app set up. Its codes now work for signing in.');
      await refresh();
    } catch (err) {
      const msg = (err as { response?: { data?: string } })?.response?.data;
      setError(typeof msg === 'string' ? msg : 'Invalid code. Please try again.');
    } finally {
      setConfirming(false);
    }
  };

  const rename = async (p: PasskeyInfo) => {
    const name = (await promptDialog('Name this passkey (e.g. "iPhone", "YubiKey"):', { title: 'Rename passkey', defaultValue: p.name ?? '', confirmLabel: 'Save' }))?.trim();
    if (name == null || name === (p.name ?? '')) return;
    try { await renamePasskey(p.id, name); await refresh(); }
    catch { setError('Failed to rename the passkey.'); }
  };

  const fmt = (d: string) => new Date(d).toLocaleDateString('en-US', { month: 'short', day: 'numeric', year: 'numeric' });
  const reauthHint = !pending ? '' : {
    totpReset: 'Confirm your identity to set up or reset your authenticator app.',
    totpRemove: 'Confirm your identity to remove your authenticator app.',
    passkeyAdd: 'Confirm your identity to add a passkey.',
    passkeyRemove: 'Confirm your identity to remove this passkey.',
  }[pending.kind];

  return (
    <div className={styles.tabSection}>
      <div className={styles.sectionTitle}>Two-Factor Authentication</div>
      <p className={styles.hint}>
        After your password, sign-in asks for a second step: a <strong>passkey</strong> (the default) or a code
        from your <strong>authenticator app</strong>. You can set up both; either one signs you in.
      </p>
      {status && !status.mfaEnrolled && !inProgress && (
        <div className={styles.error}>
          No second factor is set up — your account is protected by password only. Add a passkey or set up the
          authenticator app below.
        </div>
      )}
      {error && <div className={styles.error}>{error}</div>}
      {notice && <p style={{ color: 'var(--c-006600)', fontSize: 13 }} role="status">{notice}</p>}

      {/* ── Passkeys ── */}
      <div className={styles.prefGroup}>
        <p className={styles.prefGroupTitle}>Passkeys (recommended)</p>
        <p className={styles.hint} style={{ marginBottom: 8 }}>
          Sign in with your fingerprint, face, device PIN or a security key. Add one on each device you use.
        </p>
        {status == null ? <p className={styles.hint}>Checking…</p> : status.passkeys.length === 0 ? (
          <p className={styles.hint}>No passkeys yet.</p>
        ) : (
          <table className={styles.dupTable} style={{ marginBottom: 10 }}>
            <thead><tr><th>Name</th><th>Added</th><th>Last used</th><th></th></tr></thead>
            <tbody>
              {status.passkeys.map(p => (
                <tr key={p.id}>
                  <td>{p.name || 'Passkey'}</td>
                  <td>{fmt(p.createdAt)}</td>
                  <td>{fmt(p.lastUsedAt)}</td>
                  <td style={{ whiteSpace: 'nowrap', textAlign: 'right' }}>
                    <button className={styles.btnLink} onClick={() => rename(p)}>Rename</button>{' '}
                    <button
                      className={styles.btnLink}
                      style={{ color: 'var(--c-cc0000)', marginLeft: 10 }}
                      disabled={busy || onlyFactor(true)}
                      title={onlyFactor(true) ? 'Your only second factor — add another passkey or the authenticator app first' : undefined}
                      onClick={async () => {
                        if ((await confirmDialog(`Remove the passkey "${p.name || 'Passkey'}"? It will no longer sign you in.`))) setPending({ kind: 'passkeyRemove', passkey: p });
                      }}
                    >Remove</button>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
        {passkeysSupported() ? (
          <button className={styles.btnPrimary} onClick={() => setPending({ kind: 'passkeyAdd' })} disabled={busy || status == null}>
            {busy && pending == null ? 'Working…' : '+ Add a passkey'}
          </button>
        ) : (
          <p className={styles.hint}>This browser can't create passkeys. Use a current browser, over HTTPS.</p>
        )}
      </div>

      {/* ── Authenticator app ── */}
      <div className={styles.prefGroup}>
        <p className={styles.prefGroupTitle}>Authenticator app (backup)</p>
        <p className={styles.hint} style={{ marginBottom: 8 }}>
          Status: <strong>{status == null ? 'Checking…' : status.totpEnrolled ? 'On' : 'Off'}</strong>.
          {' '}A 6-digit code from an app like Google Authenticator or 1Password — handy when you don't have a
          device with your passkey.
        </p>
        {!inProgress && (
          <div style={{ display: 'flex', gap: 10, flexWrap: 'wrap' }}>
            <button className={styles.btnSecondary} onClick={() => setPending({ kind: 'totpReset' })} disabled={busy || status == null}>
              {status?.totpEnrolled ? 'Reset Authenticator App' : 'Set Up Authenticator App'}
            </button>
            {status?.totpEnrolled && (
              <button
                className={styles.btnSecondary}
                disabled={busy || onlyFactor(false)}
                title={onlyFactor(false) ? 'Your only second factor — add a passkey first' : undefined}
                onClick={async () => {
                  if ((await confirmDialog('Remove the authenticator app? Its codes will stop working; sign in with your passkey instead.'))) setPending({ kind: 'totpRemove' });
                }}
              >Remove Authenticator App</button>
            )}
          </div>
        )}
        {status?.totpEnrolled && !inProgress && (
          <p className={styles.hint} style={{ marginTop: 6 }}>
            Resetting stops your current codes immediately; confirm a code from the new setup to finish.
          </p>
        )}

        {inProgress && (
          <div>
            <p className={styles.hint}>
              <strong>Your previous code no longer works.</strong>
              {' '}Scan this into your authenticator app and enter a fresh code to finish.
            </p>
            <div style={{ margin: '12px 0' }}>
              <QRCodeSVG value={authenticatorUri} size={160} />
            </div>
            <p className={styles.hint}>Or enter this key manually: <code>{sharedKey}</code></p>
            <div style={{ display: 'flex', gap: 8, alignItems: 'center', marginTop: 10 }}>
              <input
                type="text"
                inputMode="numeric"
                pattern="[0-9]{6}"
                maxLength={6}
                placeholder="000000"
                value={code}
                onChange={e => setCode(e.target.value.replace(/\D/g, ''))}
                autoFocus
                aria-label="Code from your authenticator app"
              />
              <button className={styles.btnPrimary} onClick={handleConfirm} disabled={confirming}>
                {confirming ? 'Confirming…' : 'Confirm'}
              </button>
            </div>
          </div>
        )}
      </div>

      <SsoLinkSection />

      {pending && (
        <ReauthModal
          title="Confirm Identity"
          hint={reauthHint}
          onVerified={handleVerified}
          onClose={() => setPending(null)}
        />
      )}

      <hr className={styles.divider} />

      <ChangePasswordSection />
    </div>
  );
}

// ── Export Data ──

function ExportTab() {
  const [open, setOpen] = useState(false);
  return (
    <div className={styles.tabSection}>
      <p className={styles.hint}>
        Export all your data in a variety of formats (QIF, OFX, CSV, XLSX, JSON).
        You will be asked to confirm your identity before downloading.
      </p>
      <button className={styles.btnPrimary} onClick={() => setOpen(true)}>
        Export Data…
      </button>
      {open && <ExportModal onClose={() => setOpen(false)} />}
    </div>
  );
}

// ── Import Data ──

function ImportTab() {
  const location = useLocation();
  const navigate = useNavigate();

  const [dragging, setDragging] = useState(false);
  const [file, setFile] = useState<File | null>(null);
  const [step, setStep] = useState<'select' | 'review' | 'done'>('select');
  const [preview, setPreview] = useState<PreviewResult | null>(null);
  const [checkedDups, setCheckedDups] = useState<Set<number>>(new Set());
  // New rows (by file position) the user unticked — they won't be imported.
  const [excludedRows, setExcludedRows] = useState<Set<number>>(new Set());
  // One-line status shown above a review, e.g. what the previous bank sync
  // review imported before this one opened.
  const [notice, setNotice] = useState('');
  // Where the rows under review came from: the uploaded/staged file's name.
  const [sourceName, setSourceName] = useState('');
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState('');
  const [result, setResult] = useState<{ imported: number; transfersLinked: number; errors?: string[] } | null>(null);
  const [draftId, setDraftId] = useState<number | null>(null);
  const [payeeChoices, setPayeeChoices] = useState<Record<string, PayeeChoice>>({});
  // Every payee, for searching in the payee picker.
  const [payees, setPayees] = useState<Payee[]>([]);
  // Category id -> "Parent : Child" label, to show what a picked payee's
  // default category will put on its rows.
  const [categoryLabels, setCategoryLabels] = useState<Map<number, string>>(new Map());

  // QIF files often don't embed an account name (Money Sunset exports one
  // account at a time) — the user picks the destination account up front.
  // Also required for a resumed draft, since there's no local File to re-derive it from.
  const [accounts, setAccounts] = useState<Account[]>([]);
  const [qifAccountId, setQifAccountId] = useState<number | ''>('');
  const isQif = !!file?.name.toLowerCase().endsWith('.qif');
  const effectiveAccountId = draftId != null ? (qifAccountId || undefined) : (isQif && qifAccountId !== '' ? qifAccountId : undefined);

  useEffect(() => {
    getAccounts().then(setAccounts).catch(() => {});
    getPayees().then(setPayees).catch(() => {});
    getCategories().then(cats => {
      const labels = new Map<number, string>();
      for (const c of cats) {
        labels.set(c.id, c.name);
        for (const sub of c.subCategories ?? []) labels.set(sub.id, `${c.name} : ${sub.name}`);
      }
      setCategoryLabels(labels);
    }).catch(() => {});
  }, []);

  // Opens a staged draft for review, restoring the choices already made.
  const loadDraft = (id: number) => {
    setLoading(true);
    setError('');
    setResult(null);
    return resumeImportDraft(id)
      .then(res => {
        // Bank sync reviews have their own page: every account on one screen.
        if (res.fromBankSync) { navigate('/bank-sync/review', { state: { focusDraftId: res.draftId } }); return; }
        setDraftId(res.draftId);
        setSourceName(res.fileName);
        setQifAccountId(res.accountId);
        setFile(null);
        setPreview(res.preview);
        setCheckedDups(new Set(res.includeDuplicateIds));
        setExcludedRows(new Set(res.excludedRows ?? []));
        const choices: Record<string, PayeeChoice> = {};
        for (const [raw, payeeId] of Object.entries(res.payeeOverrides)) choices[raw] = { mode: 'existing', payeeId, remember: true };
        for (const [raw, name] of Object.entries(res.payeeNewNames ?? {})) choices[raw] = { mode: 'new', name, remember: true };
        setPayeeChoices(choices);
        setStep('review');
      })
      .catch(() => setError('Failed to resume that import — it may have been discarded.'))
      .finally(() => setLoading(false));
  };

  // Arriving from the "unfinished import" banner's Resume action.
  useEffect(() => {
    const id = (location.state as { resumeDraftId?: number } | null)?.resumeDraftId;
    if (!id) return;
    // Clear the one-shot state but keep ?tab=import in the address.
    navigate({ search: location.search }, { replace: true, state: null });
    // eslint-disable-next-line react-hooks/set-state-in-effect -- one-shot load / resume from navigation state
    setNotice('');
    loadDraft(id);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [location.state]);

  // Persist review progress (which duplicates are checked, payee resolutions)
  // as the user works, so an interruption loses at most a moment's work.
  useEffect(() => {
    if (draftId == null || step !== 'review') return;
    const t = setTimeout(() => {
      const { payeeOverrides, payeeNewNames } = payeeChoicePayload(payeeChoices);
      updateImportDraft(draftId, {
        includeDuplicateIds: Array.from(checkedDups),
        payeeOverrides,
        payeeNewNames,
        excludedRows: Array.from(excludedRows),
      }).catch(() => {});
    }, 600);
    return () => clearTimeout(t);
  }, [draftId, step, checkedDups, payeeChoices, excludedRows]);

  const handleDrop = (e: React.DragEvent<HTMLDivElement>) => {
    e.preventDefault();
    setDragging(false);
    const f = e.dataTransfer.files[0];
    if (f) { setFile(f); setError(''); setQifAccountId(''); }
  };

  const handleFileChange = (e: React.ChangeEvent<HTMLInputElement>) => {
    const f = e.target.files?.[0] ?? null;
    if (f) { setFile(f); setError(''); setQifAccountId(''); }
  };

  const handlePreview = async () => {
    if (!file) return;
    setLoading(true);
    setError('');
    try {
      const res = await previewImport(file, isQif && qifAccountId !== '' ? qifAccountId : undefined);
      if (res.error) { setError(res.error); setLoading(false); return; }
      setPreview(res);
      setSourceName(file.name);
      // Plain date+amount matches start ticked; likely ones unticked; strong ones are always skipped.
      setCheckedDups(new Set(res.defaultIncludeIds ?? []));
      setExcludedRows(new Set());
      setPayeeChoices({});
      setDraftId(res.draftId ?? null);
      setStep('review');
    } catch (err: unknown) {
      const msg = (err as { response?: { data?: { message?: string } } })?.response?.data?.message;
      setError(msg ?? 'Preview failed.');
    } finally {
      setLoading(false);
    }
  };

  // includeDuplicateIds: which possible duplicates (by the existing
  // transaction each matched) to import anyway.
  const handleImport = async (includeDuplicateIds: number[]) => {
    if ((!file && draftId == null) || !preview) return;
    setLoading(true);
    setError('');
    try {
      const { payeeOverrides, payeeNewNames, rememberPayeeMappings } = payeeChoicePayload(payeeChoices);

      const res = await importWithDuplicates({
        file: file ?? undefined,
        draftId: draftId ?? undefined,
        accountId: effectiveAccountId,
        includeDuplicateIds,
        payeeOverrides,
        payeeNewNames,
        rememberPayeeMappings,
        excludeRows: Array.from(excludedRows),
      });
      setDraftId(null);
      setNotice('');
      setResult(res);
      setStep('done');
      window.dispatchEvent(new Event(IMPORT_DRAFTS_CHANGED));
    } catch (err: unknown) {
      const msg = (err as { response?: { data?: { message?: string } } })?.response?.data?.message;
      setError(msg ?? 'Import failed.');
    } finally {
      setLoading(false);
    }
  };

  const handleDiscardDraft = async () => {
    if (draftId == null) { setStep('select'); setPreview(null); return; }
    const into = accounts.find(a => a.id === effectiveAccountId)?.name;
    if (!(await confirmDialog(`Discard this staged import${into ? ` for ${into}` : ''}? The upload and your review choices will be permanently deleted.`))) return;
    try {
      await deleteImportDraft(draftId);
    } catch { /* best-effort */ }
    window.dispatchEvent(new Event(IMPORT_DRAFTS_CHANGED));
    setDraftId(null);
    setStep('select');
    setPreview(null);
    setFile(null);
  };

  const handleDownloadTemplate = async (format: 'csv' | 'xlsx') => {
    setError('');
    try {
      const blob = await getTemplate(format);
      await saveFile(blob, `template.${format}`);
    } catch {
      setError('Failed to download template.');
    }
  };

  const toggleDup = (id: number) => {
    setCheckedDups(prev => {
      const next = new Set(prev);
      if (next.has(id)) next.delete(id); else next.add(id);
      return next;
    });
  };

  const setPayeeChoice = (rawText: string, choice: PayeeChoice) => {
    setPayeeChoices(prev => ({ ...prev, [rawText]: choice }));
  };

  if (step === 'done' && result) {
    return (
      <div className={styles.tabSection}>
        <div className={styles.resultSuccess}>
          {result.imported} transaction{result.imported !== 1 ? 's' : ''} imported successfully.
          {result.transfersLinked > 0 && (
            <> {result.transfersLinked} linked as transfer{result.transfersLinked !== 1 ? 's' : ''} to existing transactions.</>
          )}
        </div>
        {result.errors && result.errors.length > 0 && (
          <div className={styles.resultErrors}>
            <div className={styles.resultErrorTitle}>Warnings:</div>
            <ul>{result.errors.map((e, i) => <li key={i}>{e}</li>)}</ul>
          </div>
        )}
        <button className={styles.btnSecondary} onClick={() => { setStep('select'); setFile(null); setResult(null); }}>
          Import Another File
        </button>
      </div>
    );
  }

  if (step === 'review' && preview) {
    const newRows = preview.newRows ?? [];
    const dups = preview.duplicates;
    // The destination: the chosen/staged account, or — for a file whose rows
    // name their own accounts — every account the rows go to.
    const target = accounts.find(a => a.id === effectiveAccountId)?.name;
    const fileAccounts = [...new Set(newRows.map(r => r.account).filter((n): n is string => !!n))];
    const destination = target ?? (fileAccounts.length > 0 ? fileAccounts.join(', ') : null);
    return (
      <div className={styles.tabSection}>
        {notice && <div className={styles.resultSuccess}>{notice}</div>}
        <div>
          <h3 className={styles.prefGroupTitle} style={{ fontSize: 16, margin: 0 }}>
            {destination ? <>Importing into {destination}</> : <>Reviewing import</>}
          </h3>
          <p className={styles.hint} style={{ marginTop: 2 }}>
            {sourceName ? <>From {sourceName}</> : null}
            {!target && fileAccounts.length > 1 && ' — accounts as named in the file'}
          </p>
        </div>
        <p className={styles.hint}>
          <strong>{preview.newTransactions}</strong> new transaction{preview.newTransactions !== 1 ? 's' : ''} and{' '}
          <strong>{preview.duplicates.length}</strong> potential duplicate{preview.duplicates.length !== 1 ? 's' : ''} found.
          {preview.transferMatches > 0 && (
            <> <strong>{preview.transferMatches}</strong> of the new transactions look like transfer{preview.transferMatches !== 1 ? 's' : ''} to existing accounts and will be linked automatically.</>
          )}
          {draftId != null && <> This review is being saved automatically — it's safe to come back to later.</>}
        </p>

        <ImportReviewTables
          preview={preview}
          payees={payees}
          categoryLabels={categoryLabels}
          payeeChoices={payeeChoices}
          onPayeeChoice={setPayeeChoice}
          checkedDups={checkedDups}
          onToggleDup={toggleDup}
          excludedRows={excludedRows}
          onExcludedRows={setExcludedRows}
          showAccountColumn={effectiveAccountId == null}
        />

        {error && <div className={styles.error}>{error}</div>}

        <div className={styles.actions}>
          <button
            className={styles.btnPrimary}
            onClick={() => handleImport(Array.from(checkedDups))}
            disabled={loading}
          >
            {loading ? 'Importing…'
              : checkedDups.size === 0 ? 'Import New Only'
                : `Import Selected (incl. ${checkedDups.size} possible duplicate${checkedDups.size === 1 ? '' : 's'})`}
          </button>
          {draftId == null && (
            <button className={styles.btnLink} onClick={handleDiscardDraft}>← Back</button>
          )}
        </div>

        {/* Less common choices, kept out of the way of the usual one. */}
        <details className={styles.advanced}>
          <summary>Advanced</summary>
          <div className={styles.actions}>
            <button
              className={styles.btnSecondary}
              onClick={async () => {
                const importable = dups.filter(d => d.strength !== 'strong');
                if (importable.length > 0 && !(await confirmDialog(`Import everything, including all ${importable.length} possible duplicate${importable.length === 1 ? '' : 's'}? `
                  + 'Each one will be added as a separate transaction even though a matching one is already in the account. '
                  + 'Transactions already imported with the same bank ID are still skipped.'))) return;
                handleImport(importable.map(d => d.matchedTransactionId));
              }}
              disabled={loading}
            >
              Import All
            </button>
            <span className={styles.hint}>
              {dups.length > 0
                ? <>Selected transactions plus all {dups.length} possible duplicate{dups.length === 1 ? '' : 's'}.</>
                : 'Same as the main button: there are no possible duplicates.'}
            </span>
          </div>
          {draftId != null && (
            <div className={styles.actions}>
              <button className={styles.btnDanger} onClick={handleDiscardDraft} disabled={loading}>
                Discard
              </button>
              <span className={styles.hint}>
                Delete this staged import and your review choices.
              </span>
            </div>
          )}
        </details>
      </div>
    );
  }

  // step === 'select'
  return (
    <div className={styles.tabSection}>
      <div
        className={`${styles.dropZone} ${dragging ? styles.dragging : ''}`}
        onDragOver={e => { e.preventDefault(); setDragging(true); }}
        onDragLeave={() => setDragging(false)}
        onDrop={handleDrop}
        onClick={() => document.getElementById('importFileInput')?.click()}
      >
        <input
          id="importFileInput"
          type="file"
          accept=".qif,.ofx,.qfx,.csv,.xlsx,.json"
          style={{ display: 'none' }}
          onChange={handleFileChange}
        />
        {file ? (
          <div>
            <div className={styles.fileName}>{file.name}</div>
            <div className={styles.fileSize}>{(file.size / 1024).toFixed(1)} KB</div>
          </div>
        ) : (
          <div className={styles.dropPrompt}>
            <div className={styles.dropIcon}>+</div>
            <div>Drag &amp; drop a file here, or click to browse</div>
            <div className={styles.hint}>Supported: QIF, OFX, QFX, CSV, XLSX, JSON (this app's own export format)</div>
          </div>
        )}
      </div>

      {isQif && (
        <div className={styles.field} style={{ maxWidth: 320 }}>
          <label className={styles.label}>
            Import into account
            <span className={styles.hint}> (only needed if the QIF file doesn't already specify one)</span>
          </label>
          <select
            className={styles.input}
            value={qifAccountId}
            onChange={e => setQifAccountId(e.target.value ? Number(e.target.value) : '')}
          >
            <option value="">— Use account from file, if present —</option>
            {accounts.map(a => <option key={a.id} value={a.id}>{a.name}</option>)}
          </select>
        </div>
      )}

      {file && (
        <button className={styles.btnPrimary} onClick={handlePreview} disabled={loading}>
          {loading ? 'Analyzing…' : `Preview ${file.name}`}
        </button>
      )}

      {error && <div className={styles.error}>{error}</div>}

      <div className={styles.templateSection}>
        <div className={styles.sectionTitle}>Download Templates</div>
        <div className={styles.templateBtns}>
          <button className={styles.btnSecondary} onClick={() => handleDownloadTemplate('csv')}>
            CSV Template
          </button>
          <button className={styles.btnSecondary} onClick={() => handleDownloadTemplate('xlsx')}>
            XLSX Template
          </button>
        </div>
      </div>
    </div>
  );
}

// ── Account Backups ──

function formatBytes(n: number) {
  if (n < 1024) return `${n} B`;
  if (n < 1024 * 1024) return `${(n / 1024).toFixed(1)} KB`;
  return `${(n / (1024 * 1024)).toFixed(1)} MB`;
}

function BackupsTab() {
  const [backups, setBackups] = useState<AccountBackupSummary[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [downloadingFile, setDownloadingFile] = useState<string | null>(null);
  const [reauthFile, setReauthFile] = useState<string | null>(null);

  useEffect(() => {
    listAccountBackups()
      .then(setBackups)
      .catch(() => setError('Failed to load backups.'))
      .finally(() => setLoading(false));
  }, []);

  const handleVerified = async (fileName: string, exportToken: string) => {
    setReauthFile(null);
    setDownloadingFile(fileName);
    setError('');
    try {
      const blob = await downloadAccountBackup(fileName, exportToken);
      await saveFile(blob, fileName);
    } catch {
      setError('Failed to download backup. Your identity check may have expired — try again.');
    } finally {
      setDownloadingFile(null);
    }
  };

  return (
    <div className={styles.tabSection}>
      <p className={styles.hint}>
        A full backup (account details, transactions, and splits) is automatically saved on the server before an
        account is deleted. Up to 3 backups are kept per account; the oldest is removed once a new one is created
        for that account.
      </p>

      {loading && <p className={styles.hint}>Loading…</p>}
      {error && <div className={styles.error}>{error}</div>}

      {!loading && !error && backups.length === 0 && (
        <p className={styles.hint}>No account backups yet.</p>
      )}

      {backups.length > 0 && (
        <table className={styles.dupTable}>
          <thead>
            <tr>
              <th>Account</th>
              <th>Backed Up</th>
              <th>Note</th>
              <th>Size</th>
              <th></th>
            </tr>
          </thead>
          <tbody>
            {backups.map(b => (
              <tr key={b.fileName}>
                <td>{b.accountName}</td>
                <td>{new Date(b.backedUpAt).toLocaleString()}</td>
                <td>{b.note ?? ''}</td>
                <td>{formatBytes(b.sizeBytes)}</td>
                <td>
                  <button
                    className={styles.btnSecondary}
                    onClick={() => setReauthFile(b.fileName)}
                    disabled={downloadingFile === b.fileName}
                  >
                    {downloadingFile === b.fileName ? 'Downloading…' : 'Download'}
                  </button>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}

      {reauthFile && (
        <ReauthModal
          title="Confirm Identity"
          hint="Confirm your identity to download this backup."
          onVerified={token => handleVerified(reauthFile, token)}
          onClose={() => setReauthFile(null)}
        />
      )}
    </div>
  );
}


// ── Audit Log ──

const ENTITY_TYPES = ['All', 'Transaction', 'Account', 'Category', 'Payee', 'User'];

const ACTION_BADGE_STYLES: Record<string, React.CSSProperties> = {
  CREATE:   { background: '#e8f8e8', color: '#006600', border: '1px solid #006600' },
  UPDATE:   { background: '#e8f0ff', color: '#003399', border: '1px solid #003399' },
  DELETE:   { background: '#ffe8e8', color: '#cc0000', border: '1px solid #cc0000' },
  LOGIN:    { background: '#f0f0f0', color: '#555',    border: '1px solid #999' },
  LOGOUT:   { background: '#f0f0f0', color: '#555',    border: '1px solid #999' },
  REGISTER: { background: '#f0f0f0', color: '#555',    border: '1px solid #999' },
  STARTUP:  { background: '#f0e8ff', color: '#6600cc', border: '1px solid #6600cc' },
};

function actionBadgeStyle(action: string, isSystem: boolean): React.CSSProperties {
  if (isSystem) return { background: '#f0e8ff', color: '#6600cc', border: '1px solid #6600cc' };
  return ACTION_BADGE_STYLES[action] ?? { background: '#f8f8e8', color: '#666', border: '1px solid #ccc' };
}

function parseDetails(raw?: string): string {
  if (!raw) return '';
  try {
    const obj = JSON.parse(raw) as Record<string, unknown>;
    return Object.entries(obj)
      .map(([k, v]) => {
        if (typeof v === 'number' && (k === 'amount')) {
          return `${k}: ${v < 0 ? '-' : ''}$${Math.abs(v).toFixed(2)}`;
        }
        return `${k}: ${String(v ?? '')}`;
      })
      .join(', ');
  } catch {
    return raw;
  }
}

function AuditLogTab() {
  const [entries, setEntries] = useState<AuditEntry[]>([]);
  const [total, setTotal] = useState(0);
  const [page, setPage] = useState(1);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState('');

  const [filterAction, setFilterAction] = useState('');
  const [filterEntityType, setFilterEntityType] = useState('');
  const [filterFrom, setFilterFrom] = useState('');
  const [filterTo, setFilterTo] = useState('');
  const [filterSearch, setFilterSearch] = useState('');

  const pageSize = 50;

  const fetchPage = async (pageNum: number, replace: boolean) => {
    setLoading(true);
    setError('');
    try {
      const params: GetAuditParams = { page: pageNum, pageSize };
      if (filterAction.trim()) params.action = filterAction.trim();
      if (filterEntityType && filterEntityType !== 'All') params.entityType = filterEntityType;
      if (filterFrom) params.from = filterFrom;
      if (filterTo) params.to = filterTo;
      if (filterSearch.trim()) params.search = filterSearch.trim();

      const data = await getAuditLog(params);
      setTotal(data.total);
      setEntries(prev => replace ? data.items : [...prev, ...data.items]);
      setPage(pageNum);
    } catch {
      setError('Failed to load audit log.');
    } finally {
      setLoading(false);
    }
  };

  // eslint-disable-next-line react-hooks/set-state-in-effect -- one-shot load / resume from navigation state
  useEffect(() => { fetchPage(1, true); }, []); // eslint-disable-line react-hooks/exhaustive-deps

  const handleApply = (e: FormEvent) => {
    e.preventDefault();
    fetchPage(1, true);
  };

  return (
    <div className={styles.tabSection}>
      <form onSubmit={handleApply} className={styles.auditFilters}>
        <div className={styles.field}>
          <label className={styles.label}>Action</label>
          <input
            className={styles.input}
            placeholder="e.g. CREATE"
            value={filterAction}
            onChange={e => setFilterAction(e.target.value)}
          />
        </div>
        <div className={styles.field}>
          <label className={styles.label}>Entity Type</label>
          <select
            className={styles.input}
            value={filterEntityType}
            onChange={e => setFilterEntityType(e.target.value)}
          >
            {ENTITY_TYPES.map(t => <option key={t} value={t === 'All' ? '' : t}>{t}</option>)}
          </select>
        </div>
        <div className={styles.field}>
          <label className={styles.label}>From</label>
          <input
            type="date"
            className={styles.input}
            value={filterFrom}
            onChange={e => setFilterFrom(e.target.value)}
          />
        </div>
        <div className={styles.field}>
          <label className={styles.label}>To</label>
          <input
            type="date"
            className={styles.input}
            value={filterTo}
            onChange={e => setFilterTo(e.target.value)}
          />
        </div>
        <div className={styles.field} style={{ flex: '1 1 160px' }}>
          <label className={styles.label}>Search</label>
          <input
            className={styles.input}
            placeholder="Search details or email"
            value={filterSearch}
            onChange={e => setFilterSearch(e.target.value)}
          />
        </div>
        <button type="submit" className={styles.btnPrimary} disabled={loading} style={{ alignSelf: 'flex-end' }}>
          Apply
        </button>
      </form>

      {error && <div className={styles.error}>{error}</div>}

      <div className={styles.auditTableWrap}>
        <table className={styles.auditTable}>
          <thead>
            <tr>
              <th>Timestamp</th>
              <th>Action</th>
              <th>Entity</th>
              <th>Details</th>
              <th>User</th>
              <th>IP</th>
            </tr>
          </thead>
          <tbody>
            {entries.length === 0 && !loading && (
              <tr><td colSpan={6} style={{ textAlign: 'center', color: '#888', padding: '16px' }}>No entries found.</td></tr>
            )}
            {entries.map(e => (
              <tr key={e.id}>
                <td className={styles.auditTs}>{new Date(e.timestamp).toLocaleString()}</td>
                <td>
                  <span className={styles.auditBadge} style={actionBadgeStyle(e.action, e.isSystem)}>
                    {e.action}
                  </span>
                </td>
                <td className={styles.auditEntity}>
                  {e.entityType ?? '—'}
                  {e.entityId != null ? ` #${e.entityId}` : ''}
                </td>
                <td className={styles.auditDetails}>{parseDetails(e.details)}</td>
                <td className={styles.auditUser}>
                  {e.isSystem ? <span className={styles.auditSystem}>System</span> : (e.userEmail ?? e.userId ?? '—')}
                </td>
                <td className={styles.auditIp}>{e.ipAddress ?? '—'}</td>
              </tr>
            ))}
          </tbody>
        </table>
      </div>

      {entries.length < total && (
        <button
          className={styles.btnSecondary}
          onClick={() => fetchPage(page + 1, false)}
          disabled={loading}
          style={{ alignSelf: 'flex-start' }}
        >
          {loading ? 'Loading…' : `Load More (${entries.length} / ${total})`}
        </button>
      )}
    </div>
  );
}

// ── Settings page ──

export default function Settings() {
  usePageTitle('Settings');
  // The open tab lives in the address (?tab=…), so a refresh, the back button
  // or a bookmark comes back to it, and links can open a tab directly
  // (e.g. /settings?tab=import to resume an import).
  const [searchParams, setSearchParams] = useSearchParams();
  const tabParam = searchParams.get('tab') as Tab | null;
  const tab: Tab = tabParam && TABS.includes(tabParam) ? tabParam : 'preferences';
  const setTab = (t: Tab) => setSearchParams({ tab: t }, { replace: true });

  return (
    <div className={styles.page}>
      <div className={styles.pageHeader}>
        <h2 className={styles.pageTitle}>Settings</h2>
      </div>
      <div className={styles.tabs}>
        <button
          className={`${styles.tab} ${tab === 'preferences' ? styles.tabActive : ''}`}
          onClick={() => setTab('preferences')}
        >
          Preferences
        </button>
        <button
          className={`${styles.tab} ${tab === 'security' ? styles.tabActive : ''}`}
          onClick={() => setTab('security')}
        >
          Security
        </button>
        <button
          className={`${styles.tab} ${tab === 'ai' ? styles.tabActive : ''}`}
          onClick={() => setTab('ai')}
        >
          AI Assistant
        </button>
        <button
          className={`${styles.tab} ${tab === 'restore' ? styles.tabActive : ''}`}
          onClick={() => setTab('restore')}
        >
          Backups &amp; Restore
        </button>
        <button
          className={`${styles.tab} ${tab === 'export' ? styles.tabActive : ''}`}
          onClick={() => setTab('export')}
        >
          Export Data
        </button>
        <button
          className={`${styles.tab} ${tab === 'import' ? styles.tabActive : ''}`}
          onClick={() => setTab('import')}
        >
          Import Data
        </button>
        <button
          className={`${styles.tab} ${tab === 'backups' ? styles.tabActive : ''}`}
          onClick={() => setTab('backups')}
        >
          Deleted Account Backups
        </button>
        <button
          className={`${styles.tab} ${tab === 'audit' ? styles.tabActive : ''}`}
          onClick={() => setTab('audit')}
        >
          Audit Log
        </button>
      </div>
      <div className={styles.tabContent}>
        {tab === 'preferences' && <PreferencesTab />}
        {tab === 'security' && <SecurityTab />}
        {tab === 'ai' && <AiSettings />}
        {tab === 'restore' && <DailyBackups />}
        {tab === 'export' && <ExportTab />}
        {tab === 'import' && <ImportTab />}
        {tab === 'backups' && <BackupsTab />}
        {tab === 'audit' && <AuditLogTab />}
      </div>
    </div>
  );
}
