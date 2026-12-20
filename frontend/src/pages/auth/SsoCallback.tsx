import { useEffect, useRef, useState } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import { useAuth } from '../../contexts/auth-context';
import { ssoComplete } from '../../api/auth';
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
  const started = useRef(false);

  useEffect(() => {
    window.history.replaceState(null, '', '/auth/sso');
    if (started.current || !ticket) return; // StrictMode runs effects twice; the ticket works once
    started.current = true;
    ssoComplete(ticket)
      .then(res => { if (!continueSignIn(res, signIn, navigate)) setError('Sign-in did not complete. Please try again.'); })
      .catch(err => setError((err as { response?: { data?: { message?: string } } })?.response?.data?.message
        ?? 'Single sign-on failed. Please try again.'));
  }, [navigate, signIn, ticket]);

  return (
    <div className={styles.page}>
      <div className={styles.card}>
        <h1 className={styles.title}>Money Tracker — Sign In</h1>
        {error ? (
          <>
            <div className={styles.globalError}>{error}</div>
            <div className={styles.link}><Link to="/auth/login">Back to sign in</Link></div>
          </>
        ) : <p>Signing you in…</p>}
      </div>
    </div>
  );
}
