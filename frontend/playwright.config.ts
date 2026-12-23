import { defineConfig, devices } from '@playwright/test';

/**
 * End-to-end tests (npm run e2e). They drive a running Money Tracker in a real
 * browser, signed in as the demo account, and reset the demo data first — so
 * point them ONLY at a server started with DEMO_MODE=true (never production):
 *
 *   E2E_BASE_URL=http://localhost:3012 npm run e2e
 *
 * Admin tests run when the demo email is in that server's ADMIN_EMAILS.
 */
export default defineConfig({
  testDir: './e2e',
  fullyParallel: false,
  workers: 1,
  retries: 0,
  timeout: 60_000,
  reporter: [['list']],
  use: {
    baseURL: process.env.E2E_BASE_URL ?? 'http://localhost:3012',
    trace: 'off',
    serviceWorkers: 'block',
    ...devices['Desktop Chrome'],
    launchOptions: process.env.E2E_CHROMIUM ? { executablePath: process.env.E2E_CHROMIUM } : {},
  },
});
