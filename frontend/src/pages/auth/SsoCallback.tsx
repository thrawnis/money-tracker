import { useEffect, useRef, useState } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { useAuth } from '../../contexts/auth-context';
import { ssoComplete, dismissSsoPending, SSO_LINK_FLAG, type SsoNotLinked } from '../../api/auth';
import { continueSignIn } from '../../utils/finishSignIn';
import { usePageTitle } from '../../hooks/usePageTitle';
import styles from './Login.module.css';

/**
 * Where single sign-on lands (/auth/sso#ticket=…). The one-time ticket is in
 * the address fragment, so it never reaches the server's logs; it's removed
 * from the address straight away and exchanged for the sign-in result.
 */
export default function SsoCallback() {
  usePageTitle('Money Tracker');
  const navigate = useNavigate();
  const { signIn } = useAuth();
  const [ticket] = useState(() => new URLSearchParams(window.location.hash.slice(1)).get('ticket') ?? '');
  const [error, setError] = useState(ticket ? '' : 'The sign-in link is incomplete. Please try again.');
  const [notLinked, setNotLinked] = useState<SsoNotLinked | null>(null);
  const started = useRef(false);

  useEffect(() => {
    window.history.replaceState(null, '', '/auth/sso');
    if (started.current || !ticket) return; // StrictMode runs effects twice; the ticket works once
    started.current = true;
    ssoComplete(ticket)
      .then(res => {
        if (res.ssoNotLinked) { setNotLinked(res as SsoNotLinked); return; }
        if (!continueSignIn(res, signIn, navigate)) setError('Sign-in did not complete. Please try again.');
      })
      .catch(err => setError((err as { response?: { data?: { message?: string } } })?.response?.data?.message
        ?? 'Single sign-on failed. Please try again.'));
  }, [navigate, signIn, ticket]);

  return (
    <div className={styles.page}>
      <div className={styles.card}>
        <h1 className={styles.title}>Money Tracker — Sign In</h1>
        {notLinked ? (
          <>
            <p style={{ fontSize: 14.5, lineHeight: 1.5, margin: '0 0 14px' }}>
              Your {notLinked.provider} account{notLinked.username ? <> <strong>{notLinked.username}</strong></> : ''} isn't
              {' '}connected to a Money Tracker account yet.
            </p>
            <div className={styles.methods}>
              <button type="button" className={styles.btn} onClick={() => {
                try { sessionStorage.setItem(SSO_LINK_FLAG, '1'); } catch { /* the prompt just won't show */ }
                navigate('/auth/login?link=sso');
              }}>I have an account: sign in to connect it</button>
              <button type="button" className={styles.btn} onClick={() => {
                try { sessionStorage.setItem(SSO_LINK_FLAG, '1'); } catch { /* the prompt just won't show */ }
                navigate('/auth/register?link=sso', { state: { email: notLinked.email ?? '' } });
              }}>Create a new account</button>
            </div>
            <p className={styles.hint} style={{ marginTop: 12 }}>
              Either way you'll be asked to confirm before the two are connected. Nothing is created until you sign up.
            </p>
            <div className={styles.link}>
              <button type="button" className={styles.linkBtn} onClick={() => { void dismissSsoPending().catch(() => {}); navigate('/auth/login'); }}>
                Cancel
              </button>
            </div>
          </>
        ) : error ? (
          <>
            <div className={styles.globalError}>{error}</div>
            <div className={styles.link}><Link to="/auth/login">Back to sign in</Link></div>
          </>
        ) : <p>Signing you in…</p>}
      </div>
    </div>
  );
}
