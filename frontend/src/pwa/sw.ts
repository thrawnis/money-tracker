/**
 * Service worker source. Built into /sw.js by the `serviceWorker` plugin in
 * vite.config.ts (production builds only), which fills in the build version
 * and the precache list. It caches the app shell only — see swRules.ts.
 */
import { cacheName, isOurCache, strategyFor, useShellInstead } from './swRules';

declare const __SW_VERSION__: string;
declare const __SW_PRECACHE__: string[];

// Minimal service-worker types (the DOM lib used by the app doesn't include them).
interface ExtEvent extends Event { waitUntil(p: Promise<unknown>): void }
interface FetchEvt extends ExtEvent { request: Request; respondWith(r: Promise<Response> | Response): void }
interface MsgEvt extends Event { data: unknown }
interface SwScope {
  location: Location;
  skipWaiting(): Promise<void>;
  clients: { claim(): Promise<void> };
  addEventListener(type: 'install' | 'activate', fn: (e: ExtEvent) => void): void;
  addEventListener(type: 'fetch', fn: (e: FetchEvt) => void): void;
  addEventListener(type: 'message', fn: (e: MsgEvt) => void): void;
}
const sw = self as unknown as SwScope;

const CACHE = cacheName(__SW_VERSION__);
const PRECACHE = new Set(__SW_PRECACHE__);
const NAV_TIMEOUT_MS = 6000;

sw.addEventListener('install', e => {
  // Deliberately no skipWaiting() here: a new version waits until the user
  // chooses "Reload" (or all tabs close), so nothing reloads under unsaved work.
  e.waitUntil(caches.open(CACHE).then(c => c.addAll([...PRECACHE].map(u => new Request(u, { cache: 'reload' })))));
});

sw.addEventListener('activate', e => {
  e.waitUntil((async () => {
    for (const name of await caches.keys()) {
      if (isOurCache(name) && name !== CACHE) await caches.delete(name);
    }
    await sw.clients.claim();
  })());
});

sw.addEventListener('message', e => {
  if ((e.data as { type?: string } | null)?.type === 'SKIP_WAITING') void sw.skipWaiting();
});

sw.addEventListener('fetch', e => {
  const strategy = strategyFor(e.request, sw.location.origin, PRECACHE);
  if (strategy === 'network') return; // untouched: API, user data, other sites

  if (strategy === 'precache') {
    e.respondWith(caches.match(e.request, { cacheName: CACHE }).then(hit => hit ?? fetch(e.request)));
    return;
  }

  // Navigation: always try the server first so the newest page is used;
  // if it can't be reached (or a proxy in front of it answers 5xx during a
  // restart), open the cached shell (which shows the "Can't reach the server"
  // screen). The page itself is never stored here.
  e.respondWith((async () => {
    let res: Response | null = null;
    try {
      const controller = new AbortController();
      const timer = setTimeout(() => controller.abort(), NAV_TIMEOUT_MS);
      try { res = await fetch(e.request, { signal: controller.signal }); }
      finally { clearTimeout(timer); }
      if (!useShellInstead(res.status)) return res;
    } catch { /* no answer: the shell below */ }
    const shell = await caches.match('/index.html', { cacheName: CACHE });
    return shell ?? res ?? Response.error();
  })());
});
