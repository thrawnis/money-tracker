import { describe, expect, it, vi } from 'vitest';
import { buildPrecacheList, isPrivatePath, strategyFor, cacheName, isOurCache, useShellInstead } from '../pwa/swRules';
import { shouldShowInstallHint, isAppleMobile } from '../pwa/installHint';
import { shouldRegister, watchRegistration, onUpdateAvailable } from '../pwa/register';
import { isUnreachableError } from '../pwa/connectivity';

const ORIGIN = 'https://money.example.com';
const precache = new Set(buildPrecacheList(['index.html', 'assets/index-abc.js', 'assets/index-abc.css', 'icon-192.png', 'manifest.webmanifest']));
const req = (path: string, method = 'GET', mode = 'cors') => ({ url: path.startsWith('http') ? path : ORIGIN + path, method, mode });

describe('service worker cache rules', () => {
  it('never handles API requests, whatever the method or mode', () => {
    for (const p of ['/api/accounts', '/api/auth/refresh', '/api/export/csv', '/api/receipts/1/photo', '/API/Accounts', '/api']) {
      expect(strategyFor(req(p), ORIGIN, precache)).toBe('network');
      expect(strategyFor(req(p, 'GET', 'navigate'), ORIGIN, precache)).toBe('network');
      expect(strategyFor(req(p, 'POST'), ORIGIN, precache)).toBe('network');
    }
  });

  it('never handles other sites or non-GET requests', () => {
    expect(strategyFor(req('https://api.tiingo.com/x.js'), ORIGIN, precache)).toBe('network');
    expect(strategyFor(req('/assets/index-abc.js', 'POST'), ORIGIN, precache)).toBe('network');
  });

  it('serves only exact build files from the cache', () => {
    expect(strategyFor(req('/assets/index-abc.js'), ORIGIN, precache)).toBe('precache');
    expect(strategyFor(req('/assets/index-abc.js?x=1'), ORIGIN, precache)).toBe('network');
    expect(strategyFor(req('/uploads/photo.png'), ORIGIN, precache)).toBe('network');
  });

  it('treats page loads as network-first navigations', () => {
    expect(strategyFor(req('/accounts/5', 'GET', 'navigate'), ORIGIN, precache)).toBe('navigation');
  });

  it('precache list contains only static build files', () => {
    const list = buildPrecacheList([
      'index.html', 'assets/a.js', 'assets/a.js.map', 'sw.js', 'api/accounts.json', 'assets/api/x.js',
      'icon-512.png', 'favicon.svg', 'manifest.webmanifest', 'notes.txt', 'data.json',
    ]);
    expect(list).toEqual(['/', '/assets/a.js', '/favicon.svg', '/icon-512.png', '/index.html', '/manifest.webmanifest']);
    expect(list.some(isPrivatePath)).toBe(false);
  });

  it('names caches per build so old ones can be removed', () => {
    expect(cacheName('abc')).toBe('mt-shell-abc');
    expect(isOurCache('mt-shell-old')).toBe(true);
    expect(isOurCache('something-else')).toBe(false);
  });
});

describe('page loads during a restart', () => {
  it('opens the cached shell instead of a proxy error page', () => {
    expect([502, 503, 504, 500].map(useShellInstead)).toEqual([true, true, true, true]);
    expect([200, 304, 404, 401].map(useShellInstead)).toEqual([false, false, false, false]);
  });
});

describe('install hint', () => {
  const iphone = 'Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Mobile/15E148 Safari/604.1';
  const ipad = 'Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Safari/605.1.15';
  const chromeIos = 'Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) CriOS/130.0 Mobile/15E148 Safari/604.1';
  const base = { standalone: false, dismissed: false, maxTouchPoints: 5 };

  it('shows in Safari on iPhone and iPad', () => {
    expect(shouldShowInstallHint({ ...base, userAgent: iphone })).toBe(true);
    expect(shouldShowInstallHint({ ...base, userAgent: ipad })).toBe(true);
  });
  it('does not show on a real Mac, other browsers, once installed or once dismissed', () => {
    expect(isAppleMobile(ipad, 0)).toBe(false);
    expect(shouldShowInstallHint({ ...base, userAgent: chromeIos })).toBe(false);
    expect(shouldShowInstallHint({ ...base, userAgent: iphone, standalone: true })).toBe(false);
    expect(shouldShowInstallHint({ ...base, userAgent: iphone, dismissed: true })).toBe(false);
  });
});

describe('service worker registration and updates', () => {
  const nav = { serviceWorker: {} } as unknown as Navigator;
  it('registers only in production builds', () => {
    expect(shouldRegister({ PROD: true, MODE: 'production' }, nav)).toBe(true);
    expect(shouldRegister({ PROD: false, MODE: 'development' }, nav)).toBe(false);
    expect(shouldRegister({ PROD: true, MODE: 'test' }, nav)).toBe(false);
    expect(shouldRegister({ PROD: true, MODE: 'production' }, {} as Navigator)).toBe(false);
  });

  function fakeReg() {
    const handlers: Record<string, () => void> = {};
    const reg = { waiting: null, installing: null, addEventListener: (t: string, fn: () => void) => { handlers[t] = fn; } };
    return { reg, handlers };
  }
  function fakeWorker() {
    const h: Record<string, () => void> = {};
    return { state: 'installing', addEventListener: (t: string, fn: () => void) => { h[t] = fn; }, fire: () => h.statechange() };
  }

  it('offers an update only when replacing an existing version, and never reloads by itself', () => {
    const reload = vi.fn();
    vi.stubGlobal('window', { location: { reload } });
    const seen: boolean[] = [];
    const off = onUpdateAvailable(v => seen.push(v));

    // First install: nothing to replace → no prompt.
    const first = fakeReg();
    watchRegistration(first.reg as unknown as ServiceWorkerRegistration, () => false);
    const w1 = fakeWorker();
    (first.reg as { installing: unknown }).installing = w1;
    first.handlers.updatefound();
    w1.state = 'installed'; w1.fire();
    expect(seen).toEqual([]);

    // Update while an old version controls the page → prompt.
    const second = fakeReg();
    watchRegistration(second.reg as unknown as ServiceWorkerRegistration, () => true);
    const w2 = fakeWorker();
    (second.reg as { installing: unknown }).installing = w2;
    second.handlers.updatefound();
    w2.state = 'installed'; w2.fire();
    expect(seen).toEqual([true]);
    expect(reload).not.toHaveBeenCalled();
    off();
    vi.unstubAllGlobals();
  });
});

describe('offline detection', () => {
  it('counts no answer and proxy "down" replies as unreachable', () => {
    expect(isUnreachableError({ code: 'ERR_NETWORK', request: {} })).toBe(true);
    expect(isUnreachableError({ response: { status: 502 } })).toBe(true);
    expect(isUnreachableError({ response: { status: 401 } })).toBe(false);
    expect(isUnreachableError({ response: { status: 500 } })).toBe(false);
    expect(isUnreachableError({ code: 'ERR_CANCELED', name: 'CanceledError' })).toBe(false);
  });
});
