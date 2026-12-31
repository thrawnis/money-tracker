import { useState, useEffect, type FormEvent } from 'react';
import { useNavigate, Link, useSearchParams } from 'react-router-dom';
import { useAuth } from '../../contexts/auth-context';
import * as authApi from '../../api/auth';
import { getDemoInfo } from '../../api/demo';
import { passkeysSupported, getPasskey, passkeyErrorMessage } from '../../utils/webauthn';
import { continueSignIn, takeReturnTo } from '../../utils/finishSignIn';
import styles from './Login.module.css';

export default function Login() {
  const navigate = useNavigate();
  const { signIn } = useAuth();

  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  // On by default; untick it on a shared or public computer.
  const [rememberMe, setRememberMe] = useState(true);
  const [emailError, setEmailError] = useState('');
  const [passwordError, setPasswordError] = useState('');
  const [globalError, setGlobalError] = useState('');
  const [submitting, setSubmitting] = useState(false);
  const [demoEmail, setDemoEmail] = useState<string | null>(null);
  const [sso, setSso] = useState<authApi.SsoConfig | null>(null);
  const [ssoChecked, setSsoChecked] = useState(false);
  // The email + password form opens from its own button, unless it's the only way in.
  const [showPassword, setShowPassword] = useState(false);
  const canPasskey = passkeysSupported();
  const [searchParams] = useSearchParams();
  const ssoError = searchParams.get('sso_error');
  // Signing in to connect an SSO account that had no Money Tracker account yet.
  const linkMode = searchParams.get('link') === 'sso';

  const [rememberDays, setRememberDays] = useState(60);
  useEffect(() => { authApi.getSignInOptions().then(o => setRememberDays(o.rememberMeDays)).catch(() => {}); }, []);
  useEffect(() => {
    authApi.getSsoConfig().then(c => setSso(c.enabled ? c : null)).catch(() => {}).finally(() => setSsoChecked(true));
  }, []);
  const passwordOnly = ssoChecked && !sso && !canPasskey;
  const formOpen = showPassword || passwordOnly;

  // Coming back from single sign-on without signing in.
  const ssoMessage = !ssoError ? '' : ({
    cancelled: 'Single sign-on was cancelled.',
    expired: 'The single sign-on took too long or was started in another browser. Please try again.',
  } as Record<string, string>)[ssoError] ?? "Single sign-on didn't work. Please try again, or use your email and password.";
  const shownError = globalError || ssoMessage;

  const handleSso = async () => {
    setGlobalError('');
    setSubmitting(true);
    try {
      const { url } = await authApi.ssoSigninBegin(rememberMe);
      window.location.assign(url);
    } catch (err: unknown) {
      const msg = (err as { response?: { data?: { message?: string } } })?.response?.data?.message;
      setGlobalError(msg ?? 'Single sign-on is unavailable right now. Please use your email and password.');
      setSubmitting(false);
    }
  };

  useEffect(() => {
    getDemoInfo().then(info => {
      if (info.isDemoMode && info.email) setDemoEmail(info.email);
    }).catch(() => {});
  }, []);

  const handleTryDemo = async () => {
    if (!demoEmail) return;
    setGlobalError('');
    setSubmitting(true);
    try {
      // Demo login skips MFA, so /auth/login already returns the tokens —
      // no need for the extra refresh round trip that used to immediately
      // rotate the just-issued refresh token.
      const res = await authApi.login(demoEmail, 'Demo123456!!', false);
      signIn(res.accessToken ?? (await authApi.refreshTokens()).accessToken);
      navigate(takeReturnTo());
    } catch {
      setGlobalError('Failed to start demo. Please try again.');
    } finally {
      setSubmitting(false);
    }
  };

  const handlePasskeySignIn = async () => {
    setGlobalError('');
    setEmailError('');
    setPasswordError('');
    setSubmitting(true);
    try {
      const options = await authApi.passkeySigninBegin(rememberMe);
      const assertion = await getPasskey(options);
      const res = await authApi.passkeySigninComplete(assertion);
      continueSignIn(res, signIn, navigate);
    } catch (err: unknown) {
      // Cancelling and "this device has no passkey here" look the same to the page.
      setGlobalError((err as { name?: string })?.name === 'NotAllowedError'
        ? "No passkey was used. If this device doesn't have one for Money Tracker, sign in with your email and password."
        : passkeyErrorMessage(err));
    } finally {
      setSubmitting(false);
    }
  };

  const validate = () => {
    let ok = true;
    setEmailError('');
    setPasswordError('');
    if (!email) { setEmailError('Email is required'); ok = false; }
    if (!password) { setPasswordError('Password is required'); ok = false; }
    return ok;
  };

  const handleSubmit = async (e: FormEvent) => {
    e.preventDefault();
    if (!validate()) return;
    setGlobalError('');
    setSubmitting(true);
    try {
      const res = await authApi.login(email, password, rememberMe);
      if (continueSignIn(res, signIn, navigate)) {
        // second step, setup, signed in, or on to email verification
      } else {
        // No MFA step and no token: nothing to sign in with. Say so instead of
        // navigating to a protected route, which just bounced straight back
        // here with no explanation.
        setGlobalError('Sign-in did not complete. Please try again.');
      }
    } catch (err: unknown) {
      const msg = (err as { response?: { data?: { message?: string } } })?.response?.data?.message;
      setGlobalError(msg ?? 'Login failed. Please check your credentials.');
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <div className={styles.page}>
      <div className={styles.card}>
        <h1 className={styles.title}>Money Tracker — Sign In</h1>
        {shownError && <div className={styles.globalError}>{shownError}</div>}
        {linkMode && (
          <p className={styles.hint} style={{ textAlign: 'center', margin: '0 0 8px' }}>
            Sign in to your Money Tracker account to connect your single sign-on account to it.
          </p>
        )}

        {!formOpen && (
          <div className={styles.methods}>
            {sso && !linkMode && (
              <button type="button" className={styles.btn} onClick={handleSso} disabled={submitting}
                title={`Sign in through ${sso.displayName}`}>
                SSO
              </button>
            )}
            {canPasskey && (
              <button type="button" className={styles.btn} onClick={handlePasskeySignIn} disabled={submitting}>
                Passkey
              </button>
            )}
            <button type="button" className={styles.btn} onClick={() => { setGlobalError(''); setShowPassword(true); }} disabled={submitting}>
              Password
            </button>
          </div>
        )}

        {formOpen && (
          <form onSubmit={handleSubmit} noValidate>
            <div className={styles.field}>
              <label className={styles.label} htmlFor="email">Email</label>
              <input
                id="email"
                type="email"
                className={styles.input}
                value={email}
                onChange={e => setEmail(e.target.value)}
                autoComplete="email"
                autoFocus
              />
              {emailError && <div className={styles.error}>{emailError}</div>}
            </div>
            <div className={styles.field}>
              <label className={styles.label} htmlFor="password">Password</label>
              <input
                id="password"
                type="password"
                className={styles.input}
                value={password}
                onChange={e => setPassword(e.target.value)}
                autoComplete="current-password"
              />
              {passwordError && <div className={styles.error}>{passwordError}</div>}
            </div>
            <button type="submit" className={styles.btn} disabled={submitting}>
              {submitting ? 'Signing in…' : 'Sign In'}
            </button>
            {!passwordOnly && (
              <button type="button" className={styles.linkBtn} style={{ display: 'block', margin: '10px auto 0' }}
                onClick={() => { setShowPassword(false); setEmailError(''); setPasswordError(''); setGlobalError(''); }}>
                ‹ Other ways to sign in
              </button>
            )}
          </form>
        )}

        <div className={styles.rememberRow} style={{ justifyContent: 'center', marginTop: 14 }}>
          <label className={styles.rememberLabel}>
            <input
              type="checkbox"
              checked={rememberMe}
              onChange={e => setRememberMe(e.target.checked)}
              className={styles.rememberCheck}
            />
            Remember me for {rememberDays % 30 === 0 && rememberDays >= 60 ? `${rememberDays / 30} months` : `${rememberDays} days`}
          </label>
        </div>

        <div className={styles.link}>
          Don't have an account? <Link to="/auth/register">Register</Link>
        </div>
        {demoEmail && (
          <>
            <div className={styles.divider}>or</div>
            <button
              type="button"
              className={styles.btnDemo}
              onClick={handleTryDemo}
              disabled={submitting}
            >
              Try Demo
            </button>
          </>
        )}
      </div>
    </div>
  );
}
