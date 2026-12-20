import type { NavigateFunction } from 'react-router-dom';

/**
 * Every sign-in path ends here: either the server issued a token (sign in and
 * go to the app), or it wants the address verified first (go enter the emailed
 * code; the token comes from that step).
 */
export function finishSignIn(
  res: { accessToken?: string; requiresEmailVerification?: boolean; email?: string },
  signIn: (accessToken: string) => void,
  navigate: NavigateFunction,
): boolean {
  if (res.requiresEmailVerification) {
    sessionStorage.setItem('verify_email', res.email ?? '');
    navigate('/auth/verify-email');
    return true;
  }
  if (!res.accessToken) return false;
  signIn(res.accessToken);
  navigate(takeReturnTo());
  return true;
}

/**
 * After a first sign-in step (password, or single sign-on): on to the
 * second step, first-time second-factor setup, or straight in. False when the
 * answer held nothing to continue with.
 */
export function continueSignIn(
  res: {
    accessToken?: string; requiresEmailVerification?: boolean; email?: string;
    requiresMfa?: boolean; requiresMfaSetup?: boolean; userId?: string; methods?: { passkey: boolean; totp: boolean };
  },
  signIn: (accessToken: string) => void,
  navigate: NavigateFunction,
): boolean {
  if (res.requiresMfa && res.userId) {
    sessionStorage.setItem('mfa_login_user_id', res.userId);
    sessionStorage.setItem('mfa_login_methods', JSON.stringify(res.methods ?? { passkey: false, totp: true }));
    navigate('/auth/mfa');
    return true;
  }
  if (res.requiresMfaSetup && res.userId) {
    sessionStorage.setItem('mfa_setup_user_id', res.userId);
    navigate('/auth/setup-mfa');
    return true;
  }
  return finishSignIn(res, signIn, navigate);
}

// Where a signed-out visitor was headed (e.g. a link from an email), kept for
// this tab across the whole sign-in — password, second factor, email code.
const RETURN_KEY = 'after_sign_in';
// Set by a deliberate sign-out, so the page you left isn't reopened next time.
const SIGNED_OUT_KEY = 'signed_out';

/** Called when the user signs out on purpose (cleared at the next sign-in). */
export function markSignedOut() {
  try { sessionStorage.setItem(SIGNED_OUT_KEY, '1'); sessionStorage.removeItem(RETURN_KEY); } catch { /* ignore */ }
}

/** Remembers the page to open once signed in. Only paths inside the app. */
export function rememberReturnTo(path: string) {
  try {
    if (sessionStorage.getItem(SIGNED_OUT_KEY)) return;
    if (path.startsWith('/') && !path.startsWith('//') && !path.startsWith('/auth')) sessionStorage.setItem(RETURN_KEY, path);
  } catch { /* storage unavailable: just go to the dashboard */ }
}

/** The remembered page (forgotten once used), else the dashboard. */
export function takeReturnTo(): string {
  try {
    const path = sessionStorage.getItem(RETURN_KEY);
    sessionStorage.removeItem(RETURN_KEY);
    sessionStorage.removeItem(SIGNED_OUT_KEY);
    if (path && path.startsWith('/') && !path.startsWith('//') && !path.startsWith('/auth')) return path;
  } catch { /* fall through */ }
  return '/';
}

/** The server's answer when a signed-in account must verify its email first (see EmailVerificationPolicy). */
export function verificationRequired(err: unknown): { email: string } | null {
  const data = (err as { response?: { data?: { code?: string; email?: string } } })?.response?.data;
  return data?.code === 'email_verification_required' ? { email: data.email ?? '' } : null;
}

/**
 * Opens the verification screen for an already-signed-in session (the code was
 * just emailed), coming back to the current page afterwards. Returns false when
 * that screen is already showing.
 */
export function openEmailVerification(email: string): boolean {
  try { sessionStorage.setItem('verify_email', email); } catch { /* the screen still works without it */ }
  if (window.location.pathname.startsWith('/auth/verify-email')) return false;
  rememberReturnTo(window.location.pathname + window.location.search + window.location.hash);
  window.location.assign('/auth/verify-email');
  return true;
}
