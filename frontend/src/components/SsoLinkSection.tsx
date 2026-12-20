import { useCallback, useEffect, useState } from 'react';
import { useSearchParams } from 'react-router-dom';
import { getSsoLinks, ssoLinkBegin, ssoUnlink, type SsoLink } from '../api/auth';
import { confirmDialog } from '../utils/dialogs';
import ReauthModal from './ReauthModal';
import styles from '../pages/Settings.module.css';

/**
 * Settings → Security: link an account at the single sign-on provider (e.g.
 * Authelia) so its "Sign in with …" button works for this account. Hidden
 * when the server has no provider set up.
 */
export default function SsoLinkSection() {
  const [data, setData] = useState<{ enabled: boolean; displayName: string; links: SsoLink[] } | null>(null);
  const [pending, setPending] = useState<{ kind: 'link' } | { kind: 'unlink'; link: SsoLink } | null>(null);
  const [searchParams, setSearchParams] = useSearchParams();
  // Result of coming back from the provider after linking (read once).
  const [error, setError] = useState(() => {
    const err = searchParams.get('sso_error');
    if (!err) return '';
    return ({
      already_linked: 'That account is already linked to a different Money Tracker account.',
      cancelled: 'Linking was cancelled.',
      expired: 'Linking took too long or was started in another browser. Please try again.',
    } as Record<string, string>)[err] ?? 'Linking didn\'t work. Please try again.';
  });
  const [notice, setNotice] = useState(() =>
    searchParams.get('sso') === 'linked' ? 'Linked. You can now use single sign-on on the sign-in page.' : '');
  const [busy, setBusy] = useState(false);

  const refresh = useCallback(() => getSsoLinks().then(setData).catch(() => setData(null)), []);
  useEffect(() => { refresh(); }, [refresh]);

  useEffect(() => {
    if (searchParams.get('sso') || searchParams.get('sso_error')) setSearchParams({ tab: 'security' }, { replace: true });
  }, [searchParams, setSearchParams]);

  if (!data?.enabled) return null;
  const name = data.displayName;
  const fmt = (d: string | null) => d ? new Date(d).toLocaleDateString('en-US', { month: 'short', day: 'numeric', year: 'numeric' }) : '—';

  const handleVerified = async (exportToken: string) => {
    const action = pending;
    setPending(null);
    if (!action) return;
    setBusy(true); setError(''); setNotice('');
    try {
      if (action.kind === 'link') {
        const { url } = await ssoLinkBegin(exportToken);
        window.location.assign(url); // back to this page once signed in there
        return;
      }
      await ssoUnlink(action.link.id, exportToken);
      setNotice(`Unlinked. ${name} no longer signs in to this account.`);
      await refresh();
    } catch (err) {
      setError((err as { response?: { data?: { message?: string } } })?.response?.data?.message ?? 'Something went wrong. Please try again.');
    }
    setBusy(false);
  };

  return (
    <div className={styles.prefGroup}>
      <p className={styles.prefGroupTitle}>Single sign-on ({name})</p>
      <p className={styles.hint} style={{ marginBottom: 8 }}>
        Link your {name} account to use "Sign in with {name}" on the sign-in page. If {name} checked two
        factors, you're signed straight in; otherwise Money Tracker still asks for your passkey or code.
        Your email and password keep working too.
      </p>
      {error && <div className={styles.error}>{error}</div>}
      {notice && <p style={{ color: 'var(--c-006600)', fontSize: 13 }} role="status">{notice}</p>}
      {data.links.length === 0 ? <p className={styles.hint}>Not linked.</p> : (
        <table className={styles.dupTable} style={{ marginBottom: 10 }}>
          <thead><tr><th>{name} account</th><th>Linked</th><th>Last used</th><th></th></tr></thead>
          <tbody>
            {data.links.map(l => (
              <tr key={l.id}>
                <td>{l.displayName || 'Linked account'}</td>
                <td>{fmt(l.createdAt)}</td>
                <td>{fmt(l.lastUsedAt)}</td>
                <td style={{ textAlign: 'right' }}>
                  <button
                    className={styles.btnLink}
                    style={{ color: 'var(--c-cc0000)' }}
                    disabled={busy}
                    onClick={async () => {
                      if (await confirmDialog(`Unlink ${l.displayName || 'this account'}? "Sign in with ${name}" will stop working for this account.`,
                        { confirmLabel: 'Unlink', danger: true })) setPending({ kind: 'unlink', link: l });
                    }}
                  >Unlink</button>
                </td>
              </tr>
            ))}
          </tbody>
        </table>
      )}
      {data.links.length === 0 && (
        <button className={styles.btnSecondary} onClick={() => setPending({ kind: 'link' })} disabled={busy}>
          {busy ? 'Opening…' : `Link ${name} account`}
        </button>
      )}
      {pending && (
        <ReauthModal
          title="Confirm Identity"
          hint={pending.kind === 'link' ? `Confirm your identity to link your ${name} account.` : `Confirm your identity to unlink ${name}.`}
          onVerified={handleVerified}
          onClose={() => setPending(null)}
        />
      )}
    </div>
  );
}
