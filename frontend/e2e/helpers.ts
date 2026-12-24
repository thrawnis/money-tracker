import { expect, type APIRequestContext, type Page } from '@playwright/test';

export const DEMO_EMAIL = 'demo@example.com';
export const DEMO_PASSWORD = 'Demo123456!!';

/** Resets the demo account's data through the API (demo mode only). */
export async function resetDemo(request: APIRequestContext) {
  const login = await request.post('/api/auth/login', { data: { email: DEMO_EMAIL, password: DEMO_PASSWORD } });
  expect(login.ok(), 'demo sign-in works — is the server running with DEMO_MODE=true?').toBeTruthy();
  const { accessToken } = await login.json();
  const reset = await request.post('/api/demo/reset', { headers: { Authorization: `Bearer ${accessToken}` } });
  expect(reset.ok(), 'demo reset').toBeTruthy();
  return accessToken as string;
}

export async function signIn(page: Page) {
  await page.goto('/auth/login');
  // The email + password form opens from its button (it's shown straight away when it's the only way in).
  const passwordButton = page.getByRole('button', { name: 'Password', exact: true });
  await expect(passwordButton.or(page.getByLabel('Email'))).toBeVisible();
  if (await passwordButton.isVisible()) await passwordButton.click();
  await page.getByLabel('Email').fill(DEMO_EMAIL);
  await page.getByLabel('Password', { exact: true }).fill(DEMO_PASSWORD);
  await page.getByRole('button', { name: 'Sign In', exact: true }).click();
  await expect(page).not.toHaveURL(/\/auth\//, { timeout: 20_000 });
}

/** Opens the demo's checking account register. */
export async function openChecking(page: Page) {
  await page.goto('/accounts');
  await page.getByRole('row').filter({ hasText: 'Chase Checking' }).first().click();
  await expect(page.getByRole('button', { name: '+ New Transaction' })).toBeVisible();
}
