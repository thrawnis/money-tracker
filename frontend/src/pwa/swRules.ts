/**
 * The service worker's caching rules, kept pure so they can be unit-tested.
 *
 * Privacy first: the service worker only ever caches the app's own static
 * build files (the "shell"). API calls, user data, uploads, photos and
 * anything behind sign-in are never cached — they always go to the network.
 */

/** File types from the build output that may be precached. */
const STATIC_FILE = /\.(?:js|css|html|svg|png|ico|webmanifest|woff2?)$/i;

/** True for any URL path that must never be cached (the API and anything like it). */
export function isPrivatePath(pathname: string): boolean {
  const p = pathname.toLowerCase();
  return p === '/api' || p.startsWith('/api/') || p.includes('/api/');
}

/**
 * Builds the precache list from the build's output file names (relative,
 * e.g. "assets/index-abc123.js"). Keeps only static file types, drops source
 * maps, the service worker itself and anything that looks private.
 */
export function buildPrecacheList(files: string[]): string[] {
  const out = new Set<string>(['/', '/index.html']);
  for (const raw of files) {
    const f = '/' + raw.replace(/^\/+/, '');
    if (!STATIC_FILE.test(f)) continue;
    if (f.endsWith('.map') || f === '/sw.js') continue;
    if (isPrivatePath(f)) continue;
    out.add(f);
  }
  return [...out].sort();
}

export type SwStrategy = 'network' | 'navigation' | 'precache';

/**
 * What the service worker does with a request:
 *  - 'network'    — not touched at all (browser handles it; nothing is cached)
 *  - 'navigation' — page load: try the network, fall back to the cached shell
 *  - 'precache'   — one of the app's own static build files: serve from cache
 */
export function strategyFor(
  req: { url: string; method: string; mode?: string },
  scopeOrigin: string,
  precache: ReadonlySet<string>,
): SwStrategy {
  if (req.method !== 'GET') return 'network';
  let url: URL;
  try { url = new URL(req.url); } catch { return 'network'; }
  if (url.origin !== scopeOrigin) return 'network';
  if (isPrivatePath(url.pathname)) return 'network';
  if (req.mode === 'navigate') return 'navigation';
  // Only exact build files (no query strings, which could carry anything).
  if (!url.search && precache.has(url.pathname)) return 'precache';
  return 'network';
}

/**
 * A page load got this status: use the server's page, or the cached shell instead? A proxy in front of the app
 * answers 502/503/504 (or another 5xx) while the app restarts during a deploy; the shell then opens and shows
 * "Can't reach the server" with Try again, rather than the proxy's error page.
 */
export const useShellInstead = (status: number) => status >= 500;

/** Cache name for one build. Old builds' caches are deleted on activate. */
export const cacheName = (version: string) => `mt-shell-${version}`;
export const isOurCache = (name: string) => name.startsWith('mt-shell-');
