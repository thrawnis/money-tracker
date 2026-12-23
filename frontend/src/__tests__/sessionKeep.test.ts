import { afterEach, describe, expect, it, vi } from 'vitest';
import axios, { AxiosError, type InternalAxiosRequestConfig } from 'axios';
import api, { getAccessToken, setAccessToken } from '../api/client';
import { isServerUnreachable, setServerUnreachable } from '../pwa/connectivity';

const assign = vi.fn();
vi.stubGlobal('window', { location: { pathname: '/accounts', assign, reload: vi.fn() } });

const unauthorized = (config: InternalAxiosRequestConfig) =>
  Promise.reject(new AxiosError('401', 'ERR_BAD_REQUEST', config, {}, { status: 401, data: {}, statusText: '', headers: {}, config }));

afterEach(() => { vi.restoreAllMocks(); assign.mockReset(); setServerUnreachable(false); setAccessToken(null); });

describe('an expired token while the server is unreachable', () => {
  it('keeps the session (no trip to sign-in) and shows the server as unreachable', async () => {
    setAccessToken('old');
    vi.spyOn(axios, 'post').mockRejectedValue(new AxiosError('Network Error', 'ERR_NETWORK', undefined, {}));
    await expect(api.get('/accounts', { adapter: unauthorized })).rejects.toBeTruthy();
    expect(assign).not.toHaveBeenCalled();
    expect(getAccessToken()).toBe('old');
    expect(isServerUnreachable()).toBe(true);
  });

  it('still signs out when the server says the session is over', async () => {
    setAccessToken('old');
    vi.spyOn(axios, 'post').mockImplementation((url: string) => {
      const config = { url, headers: {} } as InternalAxiosRequestConfig;
      return Promise.reject(new AxiosError('401', 'ERR_BAD_REQUEST', config, {}, { status: 401, data: {}, statusText: '', headers: {}, config }));
    });
    await expect(api.get('/accounts', { adapter: unauthorized })).rejects.toBeTruthy();
    expect(assign).toHaveBeenCalledWith('/auth/login');
    expect(getAccessToken()).toBeNull();
  });
});
