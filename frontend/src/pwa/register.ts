/**
 * Service worker registration and safe updates.
 *
 * A new version is downloaded in the background and then waits. It takes
 * over the next time the app is launched fresh, or straight away if the user
 * taps "Reload" on the update prompt. It never reloads the page by itself.
 */
type UpdateListener = (available: boolean) => void;
const listeners = new Set<UpdateListener>();
let waiting: ServiceWorker | null = null;

export function onUpdateAvailable(fn: UpdateListener): () => void {
  listeners.add(fn);
  if (waiting) fn(true);
  return () => { listeners.delete(fn); };
}

function setWaiting(sw: ServiceWorker | null) {
  waiting = sw;
  for (const fn of listeners) fn(sw !== null);
}

/** Only real production builds register it — never `npm run dev` or tests. */
export function shouldRegister(env: { PROD: boolean; MODE: string }, nav: Navigator | undefined): boolean {
  return env.PROD && env.MODE !== 'test' && !!nav && 'serviceWorker' in nav;
}

export function watchRegistration(reg: ServiceWorkerRegistration, hasController: () => boolean) {
  // Only an *update* (a page already controlled by an older worker) counts;
  // the very first install has nothing to replace.
  if (reg.waiting && hasController()) setWaiting(reg.waiting);
  reg.addEventListener('updatefound', () => {
    const sw = reg.installing;
    if (!sw) return;
    sw.addEventListener('statechange', () => {
      if (sw.state === 'installed' && hasController()) setWaiting(sw);
    });
  });
}

export function registerServiceWorker() {
  if (!shouldRegister(import.meta.env, typeof navigator === 'undefined' ? undefined : navigator)) return;
  window.addEventListener('load', () => {
    navigator.serviceWorker.register('/sw.js', { scope: '/' }).then(reg => {
      watchRegistration(reg, () => !!navigator.serviceWorker.controller);
      // Home-screen apps can stay open for days: look for updates when reopened.
      document.addEventListener('visibilitychange', () => {
        if (document.visibilityState === 'visible') reg.update().catch(() => { /* offline */ });
      });
    }).catch(() => { /* not fatal: the app works without it */ });
  });
}

/** Called only from the user's "Reload" tap: activate the new version, then reload once. */
export function applyUpdate() {
  const sw = waiting;
  if (!sw) { window.location.reload(); return; }
  let reloaded = false;
  navigator.serviceWorker.addEventListener('controllerchange', () => {
    if (reloaded) return;
    reloaded = true;
    window.location.reload();
  });
  sw.postMessage({ type: 'SKIP_WAITING' });
}
