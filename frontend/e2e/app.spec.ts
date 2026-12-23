import { test, expect } from '@playwright/test';
import { openChecking, resetDemo, signIn } from './helpers';

test.describe.configure({ mode: 'serial' });

test.beforeAll(async ({ request }) => { await resetDemo(request); });

test('signs in and shows the dashboard', async ({ page }) => {
  await signIn(page);
  await expect(page.getByRole('heading', { name: 'Dashboard' })).toBeVisible();
});

test('adds a transaction with a tag and finds it in the Tags report', async ({ page }) => {
  await signIn(page);
  await openChecking(page);
  await page.getByRole('button', { name: '+ New Transaction' }).click();
  await page.getByLabel('Payee', { exact: true }).fill('E2E Coffee Shop');
  await page.getByLabel('Amount', { exact: true }).fill('4.75');
  await page.getByLabel('Add a tag').fill('E2E trip');
  await page.getByLabel('Add a tag').press('Enter');
  await page.getByRole('button', { name: 'Save', exact: true }).click();

  const row = page.getByRole('row').filter({ hasText: 'E2E Coffee Shop' });
  await expect(row).toBeVisible();
  await expect(row.getByText('E2E trip')).toBeVisible();
  await expect(row.getByText('-$4.75')).toBeVisible();

  // The Tags report counts it.
  await page.goto('/reports?report=tags');
  await expect(page.getByRole('row').filter({ hasText: 'E2E trip' })).toContainText('$4.75');
});

test('imports a CSV file', async ({ page }) => {
  await signIn(page);
  await page.goto('/settings?tab=import');
  const csv = 'Date,Account,CheckNumber,Payee,Category,SubCategory,Memo,Amount,Status\n'
    + '2026-01-15,Chase Checking,,E2E Import Bakery,,,,-12.34,\n';
  await page.locator('#importFileInput').setInputFiles({ name: 'e2e.csv', mimeType: 'text/csv', buffer: Buffer.from(csv) });
  await page.getByRole('button', { name: /^Preview/ }).click();
  await expect(page.getByText('E2E Import Bakery').first()).toBeVisible({ timeout: 20_000 });
  await page.getByRole('button', { name: /^Import/ }).last().click();
  await expect(page.getByText(/imported/i).first()).toBeVisible({ timeout: 20_000 });

  await openChecking(page);
  await expect(page.getByRole('row').filter({ hasText: 'E2E Import Bakery' }).first()).toBeAttached();
});

test('reconciles an account against a statement', async ({ page }) => {
  await signIn(page);
  await openChecking(page);
  await page.getByRole('button', { name: '✓ Reconcile' }).click();
  const dialog = page.getByRole('dialog', { name: 'Reconcile account' });
  // Enter the balance Money Tracker shows for the statement date: then it matches.
  const status = dialog.getByRole('status');
  await expect(status).toContainText("Money Tracker's balance on that date");
  const shown = (await status.locator('strong').first().innerText()).replace(/[$,]/g, '').replace(/^\((.*)\)$/, '-$1');
  await dialog.getByLabel('Statement balance').fill(shown);
  await expect(status).toContainText('Matches your statement');
  const leave = dialog.getByLabel('Leave statuses as they are');
  if (await leave.isVisible()) await leave.check();
  await dialog.getByRole('button', { name: 'Save reconciliation' }).click();
  await expect(dialog).toBeHidden();
  await expect(page.getByText('✓ Reconciled').first()).toBeVisible();
});

test('opens the new reports', async ({ page }) => {
  await signIn(page);
  for (const [key, heading] of [['tax', 'Tax Year Summary'], ['subscriptions', 'Subscriptions'], ['forecast', 'Cash-Flow Forecast']] as const) {
    await page.goto(`/reports?report=${key}`);
    await expect(page.getByRole('heading', { name: heading })).toBeVisible();
  }
  await expect(page.getByRole('checkbox', { name: 'Include typical everyday spending' })).toBeVisible();
});

test('admin page (when the demo account is an admin)', async ({ page }) => {
  await signIn(page);
  await expect(page.getByRole('link', { name: 'Settings', exact: true })).toBeVisible();
  const adminLink = page.getByRole('link', { name: 'Admin', exact: true });
  test.skip(!(await adminLink.isVisible()), 'demo account is not in ADMIN_EMAILS on this server');
  await adminLink.click();
  await expect(page.getByRole('heading', { name: 'Background jobs' })).toBeVisible();
  await expect(page.getByRole('cell', { name: /demo@example.com/ })).toBeVisible();
});
