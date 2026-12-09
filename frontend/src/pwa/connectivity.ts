/**
 * "Can't reach the server" detection. Only looks at whether a request got a
 * real answer — nothing about the response is stored.
 */

/** True when a request failed because the server couldn't be reached (no
 *  answer at all, or the proxy in front of the API said it's down). */
export function isUnreachableError(err: unknown): boolean {
  const e = err as { response?: { status?: number }; code?: string; name?: string } | null;
  if (!e) return false;
  if (e.code === 'ERR_CANCELED' || e.name === 'CanceledError' || e.name === 'AbortError') return false;
  const status = e.response?.status;
  if (status === undefined) return e.code === 'ERR_NETWORK' || e.code === 'ECONNABORTED' || e.name === 'TypeError' || 'request' in (e as object);
  return status === 502 || status === 503 || status === 504;
}

type Listener = (down: boolean) => void;
const listeners = new Set<Listener>();
let down = false;

export function onConnectivityChange(fn: Listener): () => void {
  listeners.add(fn);
  return () => { listeners.delete(fn); };
}

export function setServerUnreachable(value: boolean) {
  if (down === value) return;
  down = value;
  for (const fn of listeners) fn(value);
}

export const isServerUnreachable = () => down;

/**
 * Checks whether the API answers at all. Any HTTP reply other than a proxy
 * "down" status counts as reachable. Sends no credentials and reads no data.
 */
export async function probeServer(apiBase: string): Promise<boolean> {
  try {
    const res = await fetch(apiBase.replace(/\/+$/, '') + '/', { method: 'HEAD', cache: 'no-store', credentials: 'omit' });
    return !(res.status === 502 || res.status === 503 || res.status === 504);
  } catch {
    return false;
  }
}
