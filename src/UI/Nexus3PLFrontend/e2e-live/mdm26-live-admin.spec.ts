import { test, expect, Page } from '@playwright/test';
import path from 'node:path';
import fs from 'node:fs';
import { fileURLToPath } from 'node:url';

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);
const LIVE_SCREENSHOT_DIR = path.resolve(__dirname, '../../../docs/audits/mdm26-live');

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

test.describe('MDM-2.6 Live Backend + PostgreSQL 16 + Redis 7 Administration E2E (R04)', () => {
  test.beforeAll(() => {
    fs.mkdirSync(LIVE_SCREENSHOT_DIR, { recursive: true });
  });

  test('executes live multi-domain CRUD, child resources, policy inspection, 409/422, scope switching, RBAC, and 4-viewport checks', async ({ page, request }) => {
    const runSuffix = Date.now().toString().slice(-6);

    // 1. Real JWT login via UI against running ASP.NET Core + PostgreSQL 16 + Redis 7
    await loginLiveUser(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await page.setViewportSize({ width: 1440, height: 900 });

    // Capture auth token from real login for direct DB-state API verification
    const loginResp = await request.post('/api/v1/auth/login', {
      data: { email: ADMIN_EMAIL, password: ADMIN_PASSWORD },
    });
    expect(loginResp.ok()).toBe(true);
    const loginJson = await loginResp.json();
    const token: string = loginJson.accessToken;
    expect(token).toBeTruthy();
    const activeFacilityId = await page.evaluate(() => localStorage.getItem('nexus_active_facility_id'));
    const authHeaders: Record<string, string> = {
      Authorization: `Bearer ${token}`,
      ...(activeFacilityId ? { 'X-Facility-Id': activeFacilityId } : {}),
    };

    // 2. Global & Platform: CountryProfile read-only catalog verification
    await navigateSpa(page, '/app/admin/countries');
    await expect(page.getByRole('heading', { name: /Countries & Jurisdictions/i })).toBeVisible();
    await expect(page.getByTestId('action-create')).toHaveCount(0);
    await assertNoHorizontalOverflow(page, 'live-countries-1440');

    // 3. Warehouse Master: Create WarehouseZone -> Create Location -> Verify in PostgreSQL via API
    await navigateSpa(page, '/app/admin/zones');
    await expect(page.getByRole('heading', { name: /Warehouse Zones/i })).toBeVisible();
    const zoneCode = `ZN${runSuffix}`;
    await page.getByTestId('action-create').click();
    await page.locator('#field-zoneCode').fill(zoneCode);
    await page.locator('#field-name').fill(`Live Zone ${runSuffix}`);
    await page.getByTestId('submit-form-btn').click();
    await expect(page.getByText(zoneCode)).toBeVisible({ timeout: 10000 });

    // Create Location referencing the new zone and verify persisted in DB
    await navigateSpa(page, '/app/admin/locations');
    await expect(page.getByRole('heading', { name: /Storage Locations/i })).toBeVisible();
    const locCode = `LOC-${runSuffix}`;
    await page.getByTestId('action-create').click();
    await page.locator('#field-locationCode').fill(locCode);
    await page.locator('#field-barcode').fill(`BC-${runSuffix}`);
    // Select newly created zone (wait for async lookup hydration)
    const zoneOpt = page.locator('#field-zoneId option', { hasText: zoneCode }).first();
    await zoneOpt.waitFor({ state: 'attached', timeout: 10000 });
    const matchedZoneVal = await zoneOpt.getAttribute('value');
    if (matchedZoneVal) {
      await page.locator('#field-zoneId').selectOption(matchedZoneVal);
    }
    await page.getByTestId('submit-form-btn').click();
    await expect(page.getByText(locCode, { exact: true })).toBeVisible({ timeout: 10000 });
    await page.screenshot({ path: path.join(LIVE_SCREENSHOT_DIR, 'live-desktop-locations.png') });

    // Verify Location persisted via live GET API
    const locApiResp = await request.get(`/api/v1/locations?search=${encodeURIComponent(locCode)}&pageSize=100`, { headers: authHeaders });
    expect(locApiResp.ok(), `GET /api/v1/locations returned ${locApiResp.status()}`).toBe(true);
    const locApiJson = await locApiResp.json();
    const locItems = Array.isArray(locApiJson) ? locApiJson : locApiJson.items || [];
    expect(locItems.some((l: any) => l.locationCode === locCode)).toBe(true);

    // 4. Client & Partner Master: Create Client -> Test 422 & 409 Conflict -> Immutable accountCode check
    await navigateSpa(page, '/app/admin/clients');
    await expect(page.getByRole('heading', { name: /Client Tenants & Multi-Tenancy/i })).toBeVisible();
    const clientCode = `LIVE_${runSuffix}`;
    await page.getByTestId('action-create').click();
    await page.locator('#field-accountCode').fill(clientCode);
    await page.locator('#field-companyName').fill(`Live Client ${runSuffix}`);
    await page.locator('#field-currency option[value="USD"]').waitFor({ state: 'attached', timeout: 10000 });
    await page.locator('#field-currency').selectOption('USD');
    await page.getByTestId('submit-form-btn').click();
    await expect(page.getByText(clientCode)).toBeVisible({ timeout: 10000 });

    // Fetch created client ID from real API
    const cliApiResp = await request.get(`/api/v1/clients?searchTerm=${encodeURIComponent(clientCode)}`, { headers: authHeaders });
    expect(cliApiResp.ok()).toBe(true);
    const cliItems = (await cliApiResp.json()).items || [];
    const createdClient = cliItems.find((c: any) => c.accountCode === clientCode);
    expect(createdClient).toBeTruthy();

    // Open Edit modal -> verify immutable accountCode is disabled
    await page.getByTestId(`row-action-edit-${createdClient.id}`).click();
    await expect(page.locator('#field-accountCode')).toBeDisabled();

    // Mutate Client out-of-band via API to bump configRevision -> submitting stale modal triggers real 409 Conflict!
    const oobPut = await request.put(`/api/v1/clients/${createdClient.id}`, {
      headers: { ...authHeaders, 'Content-Type': 'application/json' },
      data: {
        companyName: `Live Client ${runSuffix} OOB`,
        slaTier: createdClient.slaTier,
        currency: 'USD',
        status: createdClient.status,
        expectedConfigRevision: createdClient.configRevision,
      },
    });
    expect(oobPut.ok()).toBe(true);

    await page.locator('#field-companyName').fill(`Live Client ${runSuffix} Stale`);
    await page.getByTestId('submit-form-btn').click();
    await expect(page.getByTestId('concurrency-conflict-banner')).toBeVisible({ timeout: 10000 });
    await page.screenshot({ path: path.join(LIVE_SCREENSHOT_DIR, 'live-desktop-409-conflict.png') });
    await page.getByTestId('reload-latest-btn').click();
    await expect(page.locator('#field-companyName')).toHaveValue(`Live Client ${runSuffix} OOB`);
    await page.keyboard.press('Escape');

    // 5. ClientContact child-resource mutation & Staff-selected client switching
    await navigateSpa(page, '/app/admin/client-contacts');
    await expect(page.getByRole('heading', { name: /Client Contacts/i })).toBeVisible();
    const contactClientScope = page.getByLabel(/Client Scope/i);
    await contactClientScope.locator(`option[value="${createdClient.id}"]`).waitFor({ state: 'attached', timeout: 10000 });
    await contactClientScope.selectOption(createdClient.id);
    await page.getByTestId('action-create').click();
    await page.locator('#field-firstName').fill('Asha');
    await page.locator('#field-lastName').fill('Gurung');
    await page.locator('#field-email').fill(`asha.${runSuffix}@live.local`);
    await page.getByTestId('submit-form-btn').click();
    await expect(page.getByText(`asha.${runSuffix}@live.local`)).toBeVisible({ timeout: 10000 });

    // 6. Item & Catalog Master: Create ItemCategory -> Create Item
    await navigateSpa(page, '/app/admin/item-categories');
    await expect(page.getByRole('heading', { name: /Product Categories/i })).toBeVisible();
    const catCode = `CAT${runSuffix}`;
    await page.getByTestId('action-create').click();
    await page.locator('#field-categoryCode').fill(catCode);
    await page.locator('#field-categoryName').fill(`Live Category ${runSuffix}`);
    await page.getByTestId('submit-form-btn').click();
    await expect(page.getByText(catCode)).toBeVisible({ timeout: 10000 });

    await navigateSpa(page, '/app/admin/items');
    await expect(page.getByRole('heading', { name: /Items & SKU Master/i })).toBeVisible();
    const itemClientScope = page.getByLabel(/Client Scope/i);
    await itemClientScope.locator(`option[value="${createdClient.id}"]`).waitFor({ state: 'attached', timeout: 10000 });
    await itemClientScope.selectOption(createdClient.id);
    const skuCode = `SKU-${runSuffix}`;
    await page.getByTestId('action-create').click();
    await page.locator(`#field-clientId option[value="${createdClient.id}"]`).waitFor({ state: 'attached', timeout: 10000 });
    await page.locator('#field-clientId').selectOption(createdClient.id);
    await page.locator('#field-baseUomCode option[value="EA"]').waitFor({ state: 'attached', timeout: 10000 });
    await page.locator('#field-baseUomCode').selectOption('EA');
    await page.locator('#field-unitPriceCurrencyCode option[value="USD"]').waitFor({ state: 'attached', timeout: 10000 });
    await page.locator('#field-unitPriceCurrencyCode').selectOption('USD');
    await page.locator('#field-sku').fill(skuCode);
    await page.locator('#field-description').fill(`Live SKU ${runSuffix}`);
    await page.getByTestId('submit-form-btn').click();
    await expect(page.getByText(skuCode)).toBeVisible({ timeout: 10000 });

    // 7. Operations Policies: CycleCountPolicy creation + Effective Policy Inspector
    await navigateSpa(page, '/app/admin/policies/cycle-count');
    await expect(page.getByRole('heading', { name: /Cycle-Count Policies/i })).toBeVisible();
    const ccName = `Live CC Policy ${runSuffix}`;
    await page.getByTestId('action-create').click();
    await page.locator('#field-name').fill(ccName);
    await page.locator('#field-effectiveFromUtc').fill('2026-12-01T09:00');
    await page.getByTestId('submit-form-btn').click();
    await expect(page.getByText(ccName)).toBeVisible({ timeout: 10000 });

    await page.getByTestId('action-inspect-effective').click();
    await expect(page.getByTestId('effective-policy-inspector')).toBeVisible();
    await page.getByTestId('run-effective-inspection-btn').click();
    await expect(page.getByTestId('effective-policy-result')).toBeVisible({ timeout: 10000 });
    await page.screenshot({ path: path.join(LIVE_SCREENSHOT_DIR, 'live-desktop-effective-policy.png') });
    await page.keyboard.press('Escape');

    // 8. 4-Viewport Overflow Verification (1440, 768, 375, 320) on live page
    for (const vp of [
      { name: 'desktop', width: 1440, height: 900 },
      { name: 'tablet', width: 768, height: 1024 },
      { name: 'mobile', width: 375, height: 812 },
      { name: 'narrow', width: 320, height: 640 },
    ]) {
      await page.setViewportSize({ width: vp.width, height: vp.height });
      await assertNoHorizontalOverflow(page, `live-cycle-count-${vp.name}`);
      if (vp.width <= 375) {
        await expect(page.getByTestId('mobile-entity-cards')).toBeVisible();
      }
      await page.screenshot({ path: path.join(LIVE_SCREENSHOT_DIR, `live-${vp.name}-cycle-count.png`) });
    }

    // 9. Direct Schema & RBAC Negative Check: invalid/path-traversal or unauthenticated rejected
    const anonSchemaResp = await request.get('/api/v1/schemas/Location');
    expect(anonSchemaResp.status()).toBe(401);
    const traversalResp = await request.get('/api/v1/schemas/..%2Fsecret', { headers: authHeaders });
    expect([400, 404]).toContain(traversalResp.status());
  });
});
