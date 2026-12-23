import { useEffect, useRef, useState, useCallback, type ReactNode } from 'react';
import { setAccessToken } from '../api/client';
import * as authApi from '../api/auth';
import { AuthContext } from './auth-context';
import { markSignedOut } from '../utils/finishSignIn';
import { openEmailVerification, verificationRequired } from '../utils/finishSignIn';
import type { AuthUser } from '../types/auth';
import { isUnreachableError } from '../pwa/connectivity';


// .NET writes the role claim under its long schema name; short "role" is accepted too.
const ROLE_CLAIM = 'http://schemas.microsoft.com/ws/2008/06/identity/claims/role';

function parseJwt(token: string): { sub: string; email: string; role: string; tz?: string } | null {
  try {
    const payload = token.split('.')[1];
    const claims = JSON.parse(atob(payload.replace(/-/g, '+').replace(/_/g, '/')));
    return { ...claims, role: claims.role ?? claims[ROLE_CLAIM] };
  } catch {
    return null;
  }
}

const VISIBILITY_REFRESH_THROTTLE_MS = 60_000;

export function AuthProvider({ children }: { children: ReactNode }) {
  const [user, setUser] = useState<AuthUser | null>(null);
  const [loading, setLoading] = useState(true);
  // The very first session check couldn't reach the server (offline, or the
  // API is restarting): show "Can't reach the server" rather than sign-in.
  const [unreachable, setUnreachable] = useState(false);
  const lastRefreshAtRef = useRef(0);

  // Single place a session is established. id/email/role all come from the
  // token's own claims — callers used to hand-build an AuthUser and fill the
  // fields they didn't have with '' (Login passed an empty id, the MFA pages
  // an empty email), leaving user.id silently blank app-wide.
  const applyToken = useCallback((token: string) => {
    setAccessToken(token);
    const payload = parseJwt(token);
    if (payload) {
      setUser({
        id: payload.sub,
        email: payload.email,
        role: payload.role as 'Admin' | 'Standard',
        timeZoneId: payload.tz,
      });
    }
  }, []);

  const refreshToken = useCallback(async () => {
    try {
      const data = await authApi.refreshTokens();
      applyToken(data.accessToken);
      setUnreachable(false);
    } catch (err: unknown) {
      if (isUnreachableError(err)) { setUnreachable(true); return; }
      setUnreachable(false);
      // Only clear the session on an explicit 401 (invalid/expired token).
      // Network errors or 5xx during a deployment restart should not log the
      // user out — the cookie is still valid and will work once the API recovers.
      const status = (err as { response?: { status?: number } })?.response?.status;
      // Email verification was switched on after this session began: verify, then carry on.
      const verify = verificationRequired(err);
      if (verify) {
        setAccessToken(null);
        if (!openEmailVerification(verify.email)) setUser(null);
        return;
      }
      if (status === 401) {
        setAccessToken(null);
        setUser(null);
      }
    }
  }, [applyToken]);

  // Silent refresh on mount
  useEffect(() => {
    lastRefreshAtRef.current = Date.now();
    // eslint-disable-next-line react-hooks/set-state-in-effect -- loading ends only after the asynchronous refresh settles
    refreshToken().finally(() => setLoading(false));
  }, [refreshToken]);

  // Re-authenticate when the tab becomes visible again after being hidden
  // (access token is in-memory only; this restores it after long idle or tab
  // switch). Throttled: refresh tokens rotate server-side on every use, so
  // firing on every single focus churned a new DB row per tab switch and made
  // two tabs waking together race each other. The access token lives 15
  // minutes, so re-checking at most once a minute is plenty.
  useEffect(() => {
    const handleVisibility = () => {
      if (document.visibilityState !== 'visible') return;
      const now = Date.now();
      if (now - lastRefreshAtRef.current < VISIBILITY_REFRESH_THROTTLE_MS) return;
      lastRefreshAtRef.current = now;
      refreshToken();
    };
    document.addEventListener('visibilitychange', handleVisibility);
    return () => document.removeEventListener('visibilitychange', handleVisibility);
  }, [refreshToken]);

  const retry = useCallback(async () => {
    lastRefreshAtRef.current = Date.now();
    await refreshToken();
  }, [refreshToken]);

  const logout = useCallback(async () => {
    try { await authApi.logout(); } catch { /* ignore */ }
    markSignedOut();
    setAccessToken(null);
    setUser(null);
  }, []);

  return (
    <AuthContext.Provider value={{ user, loading, unreachable, retry, logout, signIn: applyToken }}>
      {children}
    </AuthContext.Provider>
  );
}
