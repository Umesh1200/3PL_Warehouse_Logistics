import { test, expect, Page } from '@playwright/test';
import path from 'node:path';
import fs from 'node:fs';
import { fileURLToPath } from 'node:url';

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);
const LIVE_SCREENSHOT_DIR = path.resolve(__dirname, '../../../docs/audits/mdm36-live');

const ADMIN_EMAIL = process.env.LIVE_ADMIN_EMAIL || 'admin@3pllogistics.com';
const ADMIN_PASSWORD = process.env.LIVE_ADMIN_PASSWORD || 'Admin123!';
const CLIENT_EMAIL = process.env.LIVE_CLIENT_EMAIL || 'client.admin@apexretail.com';
const CLIENT_PASSWORD = process.env.LIVE_CLIENT_PASSWORD || 'Client123!';

async function assertNoHorizontalOverflow(page: Page, label: string) {
  const overflow = await page.evaluate(() => {
    const doc = document.documentElement;
    return doc.scrollWidth > window.innerWidth;
  });
  expect(overflow, `Horizontal overflow detected on ${label}`).toBe(false);
}

async function loginLiveUser(page: Page, email: string, password: string) {
  await page.goto('/login');
  await page.locator('#login-email').fill(email);
  await page.locator('#login-password').fill(password);
  await page.locator('button[type="submit"]').click();
  await page.waitForURL('**/app/**', { timeout: 15000 });
}

test.describe('MDM-3.6 Live Backend Billing & Tax Frontend E2E', () => {
  test.beforeAll(() => {
    fs.mkdirSync(LIVE_SCREENSHOT_DIR, { recursive: true });
  });

  test('verifies /app/billing commercial workbench, rate cards, billing periods, tax masters, CBMS queue & multi-viewport layout', async ({ page, request, browser }) => {
    const suffix = Date.now().toString().slice(-6);

    // 1. Login as SuperAdmin
    await loginLiveUser(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await page.setViewportSize({ width: 1440, height: 900 });

    const loginResp = await request.post('/api/v1/auth/login', {
      data: { email: ADMIN_EMAIL, password: ADMIN_PASSWORD },
    });
    expect(loginResp.ok()).toBe(true);
    const { accessToken } = await loginResp.json();
    await expect.poll(() => page.evaluate(() => localStorage.getItem('nexus_active_facility_id')), { timeout: 15000 }).toBeTruthy();
    const activeFacilityId = await page.evaluate(() => localStorage.getItem('nexus_active_facility_id'));
    const headers: Record<string, string> = {
      Authorization: `Bearer ${accessToken}`,
      ...(activeFacilityId ? { 'X-Facility-Id': activeFacilityId } : {}),
    };

    // Fetch a real seeded client
    const clientsResp = await request.get('/api/v1/clients?pageSize=10', { headers });
    expect(clientsResp.ok()).toBe(true);
    const clientsJson = await clientsResp.json();
    const client = clientsJson.items[0];
    expect(client?.id).toBeTruthy();

    // 2. Navigate to /app/billing via sidebar
    const billingLink = page.locator('aside a[href="/app/billing"]').first();
    await billingLink.waitFor({ state: 'visible', timeout: 15000 });
    await billingLink.click();
    await page.waitForURL('**/app/billing', { timeout: 15000 });

    const clientSelect = page.getByTestId('billing-client-select');
    await expect(clientSelect).toBeVisible();
    await clientSelect.selectOption(client.id);

    await page.screenshot({ path: path.join(LIVE_SCREENSHOT_DIR, 'billing-desktop-invoices.png'), fullPage: true });
    await assertNoHorizontalOverflow(page, 'billing-desktop-invoices');

    // 3. Rate Cards & Schedules tab -> create real Rate Card via UI
    await page.getByRole('tab', { name: /Rate Cards & Schedules/i }).click();
    await page.getByRole('button', { name: 'New Rate Card' }).click();
    const rcCode = `RC-E2E-${suffix}`;
    await page.locator('#new-rc-code').fill(rcCode);
    await page.locator('#new-rc-name').fill(`Live E2E Rate Card ${suffix}`);
    await page.getByRole('button', { name: 'Create', exact: true }).click();
    await expect(page.getByText(rcCode).first()).toBeVisible({ timeout: 15000 });
    await page.screenshot({ path: path.join(LIVE_SCREENSHOT_DIR, 'billing-desktop-ratecards.png'), fullPage: true });

    // 4. Billing Periods & Runs tab -> create real Billing Period via UI
    await page.getByRole('tab', { name: /Billing Periods & Runs/i }).click();
    await page.getByRole('button', { name: 'New Billing Period' }).click();
    const bpCode = `BP-E2E-${suffix}`;
    await page.locator('#bp-code').fill(bpCode);
    await page.locator('#bp-name').fill(`Live Period ${suffix}`);
    await page.getByRole('button', { name: 'Create Period' }).click();
    await expect(page.getByText(bpCode).first()).toBeVisible({ timeout: 15000 });

    // 5. CBMS Readiness & Queue + Tax & Financial Masters tabs
    await page.getByRole('tab', { name: /CBMS Readiness & Queue/i }).click();
    await expect(page.getByText(/MDM-3\.5 \/ MDM-3\.6 Pre-Connector Boundary/i)).toBeVisible();
    await page.screenshot({ path: path.join(LIVE_SCREENSHOT_DIR, 'billing-desktop-cbms.png'), fullPage: true });

    await page.getByRole('tab', { name: /Tax & Financial Masters/i }).click();
    await expect(page.getByRole('heading', { name: /Tax Jurisdictions/i })).toBeVisible();

    // 6. Tablet & Mobile responsive checks
    await page.setViewportSize({ width: 768, height: 1024 });
    await assertNoHorizontalOverflow(page, 'billing-tablet-768');
    await page.screenshot({ path: path.join(LIVE_SCREENSHOT_DIR, 'billing-tablet.png'), fullPage: true });

    await page.setViewportSize({ width: 375, height: 812 });
    await assertNoHorizontalOverflow(page, 'billing-mobile-375');
    await page.screenshot({ path: path.join(LIVE_SCREENSHOT_DIR, 'billing-mobile.png'), fullPage: true });

    // 7. Client Portal RBAC boundary check (in isolated context)
    const clientCtx = await browser.newContext();
    const clientPage = await clientCtx.newPage();
    await loginLiveUser(clientPage, CLIENT_EMAIL, CLIENT_PASSWORD);
    await clientPage.goto('/app/admin/tax-jurisdictions');
    await expect(clientPage.getByText('403 Forbidden')).toBeVisible({ timeout: 15000 });
    await clientCtx.close();
  });
});
