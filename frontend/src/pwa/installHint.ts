/**
 * The "Add to Home Screen" hint for iPhone/iPad Safari. The only thing kept
 * is a localStorage flag saying the hint was dismissed — no user data.
 */
export const INSTALL_HINT_KEY = 'mt.installHintDismissed';

export interface InstallEnv {
  userAgent: string;
  maxTouchPoints: number;
  /** Already running from the home screen. */
  standalone: boolean;
  dismissed: boolean;
}

/** iPhone, iPod or iPad — including iPadOS, which reports itself as a Mac. */
export function isAppleMobile(userAgent: string, maxTouchPoints: number): boolean {
  if (/iPhone|iPad|iPod/.test(userAgent)) return true;
  return /Macintosh/.test(userAgent) && maxTouchPoints > 1;
}

/** Safari itself (other iOS browsers say CriOS/FxiOS/EdgiOS etc. and add apps differently). */
export function isIosSafari(userAgent: string): boolean {
  return /Safari\//.test(userAgent) && !/CriOS|FxiOS|EdgiOS|OPiOS|GSA\/|DuckDuckGo|YaBrowser/.test(userAgent);
}

export function shouldShowInstallHint(env: InstallEnv): boolean {
  if (env.standalone || env.dismissed) return false;
  return isAppleMobile(env.userAgent, env.maxTouchPoints) && isIosSafari(env.userAgent);
}

export function isStandalone(): boolean {
  const nav = navigator as Navigator & { standalone?: boolean };
  return nav.standalone === true || window.matchMedia?.('(display-mode: standalone)').matches === true;
}

export function readDismissed(): boolean {
  try { return localStorage.getItem(INSTALL_HINT_KEY) === '1'; } catch { return false; }
}

export function writeDismissed() {
  try { localStorage.setItem(INSTALL_HINT_KEY, '1'); } catch { /* private mode: just hide for now */ }
}
