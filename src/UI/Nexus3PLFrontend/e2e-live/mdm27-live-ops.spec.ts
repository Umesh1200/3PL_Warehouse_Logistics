import { test, expect, Page } from '@playwright/test';
import path from 'node:path';
import fs from 'node:fs';
import { fileURLToPath } from 'node:url';

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);
const MDM27_SCREENSHOT_DIR = path.resolve(__dirname, '../../../docs/audits/mdm27');

const ADMIN_EMAIL = process.env.LIVE_ADMIN_EMAIL || 'admin@3pllogistics.com';
const ADMIN_PASSWORD = process.env.LIVE_ADMIN_PASSWORD || 'Admin123!';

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

async function navigateSpa(page: Page, routePath: string) {
  const link = page.locator(`aside a[href="${routePath}"]`).first();
  await link.waitFor({ state: 'visible', timeout: 15000 });
  await link.click();
  await page.waitForURL(`**${routePath}`, { timeout: 15000 });
}

test.describe('MDM-2.7 Consolidated Dual-Facility Operational Browser E2E (A08)', () => {
  test.beforeAll(() => {
    fs.mkdirSync(MDM27_SCREENSHOT_DIR, { recursive: true });
  });

  test('executes live operational workstations across FAC-ORD1 and FAC-KTM1 with responsive verification', async ({ page, request }) => {
    const runSuffix = Date.now().toString().slice(-6);

    await loginLiveUser(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await page.setViewportSize({ width: 1440, height: 900 });

    const loginResp = await request.post('/api/v1/auth/login', {
      data: { email: ADMIN_EMAIL, password: ADMIN_PASSWORD },
    });
    expect(loginResp.ok()).toBe(true);
    const token: string = (await loginResp.json()).accessToken;
    const authHeaders: Record<string, string> = { Authorization: `Bearer ${token}` };

    // 1. Control Tower Dashboard
    await navigateSpa(page, '/app/dashboard');
    await assertNoHorizontalOverflow(page, 'mdm27-dashboard-1440');
    await page.screenshot({ path: path.join(MDM27_SCREENSHOT_DIR, 'mdm27-desktop-dashboard.png') });

    // 2. Inbound & Receiving Workstation
    await navigateSpa(page, '/app/inbound');
    await expect(page.getByTestId('start-session-btn')).toBeVisible({ timeout: 15000 });
    await assertNoHorizontalOverflow(page, 'mdm27-receiving-1440');
    await page.screenshot({ path: path.join(MDM27_SCREENSHOT_DIR, 'mdm27-desktop-receiving.png') });

    // 3. Directed Putaway Workstation (Queue + RF tabs)
    await navigateSpa(page, '/app/inbound/putaway');
    await expect(page.getByTestId('tab-queue')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('tab-rf')).toBeVisible();
    await page.getByTestId('tab-rf').click();
    await assertNoHorizontalOverflow(page, 'mdm27-putaway-rf-1440');

    // 4. Stock on Hand Inventory Ledger
    await navigateSpa(page, '/app/inventory');
    await expect(page.getByTestId('metric-total-skus')).toBeVisible({ timeout: 15000 });
    await assertNoHorizontalOverflow(page, 'mdm27-inventory-1440');
    await page.screenshot({ path: path.join(MDM27_SCREENSHOT_DIR, 'mdm27-desktop-inventory.png') });

    // 5. Outbound Orders Workstation
    await navigateSpa(page, '/app/outbound/orders');
    await expect(page.getByTestId('open-create-order-btn')).toBeVisible({ timeout: 15000 });
    await assertNoHorizontalOverflow(page, 'mdm27-outbound-orders-1440');
    await page.screenshot({ path: path.join(MDM27_SCREENSHOT_DIR, 'mdm27-desktop-outbound-orders.png') });

    // 6. Pick Waves Workstation
    await navigateSpa(page, '/app/outbound/waves');
    await expect(page.getByTestId('open-generate-wave-btn')).toBeVisible({ timeout: 15000 });
    await assertNoHorizontalOverflow(page, 'mdm27-pick-waves-1440');

    // 7. Directed Picking Workstation
    await navigateSpa(page, '/app/outbound/picking');
    await expect(page.getByTestId('tab-pick-queue')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('tab-pick-rf')).toBeVisible();
    await assertNoHorizontalOverflow(page, 'mdm27-picking-1440');

    // 8. Packing & Cartonization Workstation
    await navigateSpa(page, '/app/outbound/packing');
    await expect(page.getByTestId('packing-workbench-home')).toBeVisible({ timeout: 15000 });
    await assertNoHorizontalOverflow(page, 'mdm27-packing-1440');

    // 9. Shipment Consolidation & BOL Workstation
    await navigateSpa(page, '/app/outbound/shipping');
    await expect(page.getByTestId('toggle-create-shipment-btn')).toBeVisible({ timeout: 15000 });
    await assertNoHorizontalOverflow(page, 'mdm27-shipping-1440');

    // 10. Transportation & Dispatch Board
    await navigateSpa(page, '/app/transportation');
    await expect(page.getByTestId('tab-dispatch-board')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('tab-exceptions-queue')).toBeVisible();
    await assertNoHorizontalOverflow(page, 'mdm27-dispatch-1440');
    await page.screenshot({ path: path.join(MDM27_SCREENSHOT_DIR, 'mdm27-desktop-dispatch.png') });

    // 11. Dual-Country Facility Switch (Create FAC-KTM-{suffix} NP / Asia/Kathmandu & verify operational scope switch)
    const facCode2 = `FAC-KTM-${runSuffix}`;
    const createFacResp = await request.post('/api/v1/facilities', {
      headers: { ...authHeaders, 'Content-Type': 'application/json' },
      data: {
        facilityCode: facCode2,
        name: `Kathmandu Ops Hub ${runSuffix}`,
        addressLine1: '100 Durbar Marg',
        city: 'Kathmandu',
        stateOrProvince: 'Bagmati',
        postalCode: '44600',
        countryCode: 'NP',
        timezone: 'Asia/Kathmandu',
      },
    });
    expect(createFacResp.ok(), `POST /api/v1/facilities returned ${createFacResp.status()}`).toBe(true);
    const createdFac2 = await createFacResp.json();
    await page.reload();
    const facPicker = page.getByLabel('Select Active Warehouse Facility');
    await facPicker.locator(`option[value="${createdFac2.id}"]`).waitFor({ state: 'attached', timeout: 10000 });
    await facPicker.selectOption(createdFac2.id);
    await expect(page.getByText('Asia/Kathmandu')).toBeVisible({ timeout: 10000 });

    // Navigate to Outbound Orders under Kathmandu facility & run 4-viewport responsive checks
    await navigateSpa(page, '/app/outbound/orders');
    await expect(page.getByTestId('open-create-order-btn')).toBeVisible({ timeout: 15000 });

    for (const vp of [
      { name: 'desktop', width: 1440, height: 900 },
      { name: 'tablet', width: 768, height: 1024 },
      { name: 'mobile', width: 375, height: 812 },
      { name: 'narrow', width: 320, height: 640 },
    ]) {
      await page.setViewportSize({ width: vp.width, height: vp.height });
      await assertNoHorizontalOverflow(page, `mdm27-ktm-outbound-${vp.name}`);
      await page.screenshot({ path: path.join(MDM27_SCREENSHOT_DIR, `mdm27-${vp.name}-ktm-outbound.png`) });
    }
  });
});
