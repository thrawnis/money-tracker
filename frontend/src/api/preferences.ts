import api from './client';
import type { TokenResponse } from '../types/auth';

export interface Preferences {
  defaultRegisterSortBy?: string | null;
  defaultRegisterSortDir?: 'asc' | 'desc' | null;
  defaultFutureDays?: number | null;
  // IANA timezone id ("America/Chicago"). null/undefined means UTC. Decides
  // what counts as "today" for balances, report period shortcuts, and when
  // scheduled bills post.
  timeZoneId?: string | null;
  /** Newest What's New date dismissed from the banner (on any device). */
  whatsNewDismissedThrough?: string | null;
  /** Register rows loaded at a time (server setting REGISTER_PAGE_SIZE; read-only). */
  registerPageSize?: number;
}

export interface TimeZoneOption {
  id: string;
  displayName: string;
}

export const getTimeZones = (): Promise<TimeZoneOption[]> =>
  api.get('/preferences/timezones').then(r => r.data);

// Sets only the timezone and returns a fresh access token carrying the updated
// "tz" claim — the one write allowed while the mandatory-timezone gate is up.
export const setTimeZone = (timeZoneId: string): Promise<TokenResponse> =>
  api.put('/preferences/timezone', { timeZoneId }).then(r => r.data);

export const getPreferences = (): Promise<Preferences> =>
  api.get('/preferences').then(r => r.data);

export const updatePreferences = (prefs: Preferences): Promise<Preferences> =>
  api.put('/preferences', prefs).then(r => r.data);

/** Remembers on the account that the What's New banner was dismissed up to this date (all devices). */
export const dismissWhatsNew = (dismissedThrough: string): Promise<{ whatsNewDismissedThrough: string | null }> =>
  api.put('/preferences/whats-new', { dismissedThrough }).then(r => r.data);
