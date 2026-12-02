import { test, expect, Page } from '@playwright/test';
import path from 'node:path';
import fs from 'node:fs';
import { fileURLToPath } from 'node:url';

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);
const LIVE_SCREENSHOT_DIR = path.resolve(__dirname, '../../../docs/audits/mdm26-live');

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

  test('executes live multi-domain CRUD, child resources, policy inspection, 409/422, scope switching, RBAC, and 4-viewport checks', async ({ page, request, browser }) => {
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
    await expect.poll(() => page.evaluate(() => localStorage.getItem('nexus_active_facility_id')), { timeout: 15000 }).toBeTruthy();
    const activeFacilityId = await page.evaluate(() => localStorage.getItem('nexus_active_facility_id'));
    const authHeaders: Record<string, string> = {
      Authorization: `Bearer ${token}`,
      ...(activeFacilityId ? { 'X-Facility-Id': activeFacilityId } : {}),
    };

    // 2. Global & Platform: CountryProfile read-only catalog verification
    await navigateSpa(page, '/app/admin/countries');
    await expect(page.getByRole('heading', { name: /Countries & Jurisdictions/i }).first()).toBeVisible();
    await expect(page.getByTestId('action-create')).toHaveCount(0);
    await assertNoHorizontalOverflow(page, 'live-countries-1440');

    // 3. Warehouse Master: Create WarehouseZone -> Create Location -> Verify in PostgreSQL via API
    await navigateSpa(page, '/app/admin/zones');
    await expect(page.getByRole('heading', { name: /Warehouse Zones/i }).first()).toBeVisible();
    const zoneCode = `ZN${runSuffix}`;
    await page.getByTestId('action-create').click();
    await page.locator('#field-zoneCode').fill(zoneCode);
    await page.locator('#field-name').fill(`Live Zone ${runSuffix}`);
    await page.getByTestId('submit-form-btn').click();
    await expect(page.getByText(zoneCode)).toBeVisible({ timeout: 10000 });

    // Create Location referencing the new zone and verify persisted in DB
    await navigateSpa(page, '/app/admin/locations');
    await expect(page.getByRole('heading', { name: /Storage Locations/i }).first()).toBeVisible();
    const locCode = `LOC-${runSuffix}`;
    await page.getByTestId('action-create').click();
    await page.locator('#field-locationCode').fill(locCode);
    await page.locator('#field-barcode').fill(`BC-${runSuffix}`);
    // Select newly created zone & parent hierarchy location (AISLE-A1)
    const zoneOpt = page.locator('#field-zoneId option', { hasText: zoneCode }).first();
    await zoneOpt.waitFor({ state: 'attached', timeout: 10000 });
    const matchedZoneVal = await zoneOpt.getAttribute('value');
    if (matchedZoneVal) {
      await page.locator('#field-zoneId').selectOption(matchedZoneVal);
    }
    const parentOpt = page.locator('#field-parentLocationId option', { hasText: 'AISLE-A1' }).first();
    await parentOpt.waitFor({ state: 'attached', timeout: 10000 });
    const matchedParentVal = await parentOpt.getAttribute('value');
    if (matchedParentVal) {
      await page.locator('#field-parentLocationId').selectOption(matchedParentVal);
    }
    await page.getByTestId('submit-form-btn').click();
    await expect(page.getByText(locCode, { exact: true })).toBeVisible({ timeout: 10000 });
    await page.screenshot({ path: path.join(LIVE_SCREENSHOT_DIR, 'live-desktop-locations.png') });

    // Verify Location + parent hierarchy persisted via live GET API
    const locApiResp = await request.get(`/api/v1/locations?search=${encodeURIComponent(locCode)}&pageSize=100`, { headers: authHeaders });
    expect(locApiResp.ok(), `GET /api/v1/locations returned ${locApiResp.status()}`).toBe(true);
    const locApiJson = await locApiResp.json();
    const locItems = Array.isArray(locApiJson) ? locApiJson : locApiJson.items || [];
    const createdLoc = locItems.find((l: any) => l.locationCode === locCode);
    expect(createdLoc).toBeTruthy();
    if (matchedParentVal) {
      expect(createdLoc.parentLocationId).toBe(matchedParentVal);
    }

    // 4. Client & Partner Master: Create Client -> Test 422 & 409 Conflict -> Immutable accountCode check
    await navigateSpa(page, '/app/admin/clients');
    await expect(page.getByRole('heading', { name: /Client Tenants & Multi-Tenancy/i }).first()).toBeVisible();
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
    await expect(page.getByRole('heading', { name: /Client Contacts/i }).first()).toBeVisible();
    const contactClientScope = page.getByLabel(/Client Scope/i);
    await contactClientScope.locator(`option[value="${createdClient.id}"]`).waitFor({ state: 'attached', timeout: 10000 });
    await contactClientScope.selectOption(createdClient.id);
    await page.getByTestId('action-create').click();
    await page.locator('#field-firstName').fill('Asha');
    await page.locator('#field-lastName').fill('Gurung');
    await page.locator('#field-email').fill(`asha.${runSuffix}@live.local`);
    await page.getByTestId('submit-form-btn').click();
    await expect(page.getByText(`asha.${runSuffix}@live.local`)).toBeVisible({ timeout: 10000 });

    // 5b. Customer Create (with Delivery & Billing) + Real Backend 422 Feedback + Edit Name Preserving Unrelated Fields (F02/F03)
    await navigateSpa(page, '/app/admin/customers');
    await expect(page.getByRole('heading', { name: /Customers & Consignees/i }).first()).toBeVisible();
    const custCode = `CUST-${runSuffix}`;
    await page.getByTestId('action-create').click();
    await page.locator(`#field-clientId option[value="${createdClient.id}"]`).waitFor({ state: 'attached', timeout: 10000 });
    await page.locator('#field-clientId').selectOption(createdClient.id);
    await page.locator('#field-customerCode').fill(custCode);
    await page.locator('#field-customerName').fill(`Live Customer ${runSuffix}`);
    await page.locator('#field-email').fill(`cust.${runSuffix}@live.local`);
    await page.locator('#field-taxRegistrationNumber').fill('T'.repeat(65));
    await page.locator('#field-defaultCountryCode option[value="US"]').waitFor({ state: 'attached', timeout: 10000 });
    await page.locator('#field-defaultCountryCode').selectOption('US');
    await page.locator('#field-defaultAddressLine1').fill('100 Logistics Way');
    await page.locator('#field-defaultAddressLine2').fill('Suite 400');
    await page.locator('#field-defaultCity').fill('Chicago');
    await page.locator('#field-defaultPostalCode').fill('60601');
    await page.locator('#field-billingCountryCode option[value="US"]').waitFor({ state: 'attached', timeout: 10000 });
    await page.locator('#field-billingCountryCode').selectOption('US');
    await page.locator('#field-billingAddressLine1').fill('200 Finance Plaza');
    await page.locator('#field-billingAddressLine2').fill('Floor 9');
    await page.locator('#field-billingCity').fill('Chicago');
    await page.locator('#field-billingPostalCode').fill('60602');
    // Trigger real backend 422 validation feedback on TaxRegistrationNumber (> 64 chars)
    const [val422Resp] = await Promise.all([
      page.waitForResponse((r) => r.url().includes('/api/v1/customers') && r.request().method() === 'POST'),
      page.getByTestId('submit-form-btn').click(),
    ]);
    expect([400, 422]).toContain(val422Resp.status());
    await expect(page.locator('#error-taxRegistrationNumber')).toBeVisible({ timeout: 10000 });
    // Fix taxRegistrationNumber and submit
    await page.locator('#field-taxRegistrationNumber').fill(`TAX-${runSuffix}`);
    await page.getByTestId('submit-form-btn').click();
    await expect(page.getByText(custCode)).toBeVisible({ timeout: 10000 });

    const custListResp = await request.get(`/api/v1/customers?clientId=${createdClient.id}&searchTerm=${encodeURIComponent(custCode)}`, { headers: authHeaders });
    expect(custListResp.ok()).toBe(true);
    const createdCust = ((await custListResp.json()).items || []).find((c: any) => c.customerCode === custCode);
    expect(createdCust).toBeTruthy();

    // Edit ONLY customerName -> verify delivery & billing fields are preserved in DB!
    await page.getByTestId(`row-action-edit-${createdCust.id}`).click();
    await page.locator('#field-customerName').fill(`Live Customer ${runSuffix} Renamed`);
    await page.getByTestId('submit-form-btn').click();
    await expect(page.getByText(`Live Customer ${runSuffix} Renamed`)).toBeVisible({ timeout: 10000 });

    const custGetResp = await request.get(`/api/v1/customers/${createdCust.id}?clientId=${createdClient.id}`, { headers: authHeaders });
    expect(custGetResp.ok()).toBe(true);
    const updatedCust = await custGetResp.json();
    expect(updatedCust.customerName).toBe(`Live Customer ${runSuffix} Renamed`);
    expect(updatedCust.defaultAddressLine1).toBe('100 Logistics Way');
    expect(updatedCust.defaultAddressLine2).toBe('Suite 400');
    expect(updatedCust.defaultCity).toBe('Chicago');
    expect(updatedCust.billingAddressLine1).toBe('200 Finance Plaza');
    expect(updatedCust.billingAddressLine2).toBe('Floor 9');
    expect(updatedCust.billingCity).toBe('Chicago');
    expect(updatedCust.billingPostalCode).toBe('60602');
    expect(updatedCust.billingCountryCode).toBe('US');

    // 5c. Supplier Create & Update + AddressLine2 Preservation (F03)
    await navigateSpa(page, '/app/admin/suppliers');
    await expect(page.getByRole('heading', { name: /Inbound Suppliers/i }).first()).toBeVisible();
    const supCode = `SUP-${runSuffix}`;
    await page.getByTestId('action-create').click();
    await page.locator(`#field-clientId option[value="${createdClient.id}"]`).waitFor({ state: 'attached', timeout: 10000 });
    await page.locator('#field-clientId').selectOption(createdClient.id);
    await page.locator('#field-supplierCode').fill(supCode);
    await page.locator('#field-supplierName').fill(`Live Supplier ${runSuffix}`);
    await page.locator('#field-country option[value="US"]').waitFor({ state: 'attached', timeout: 10000 });
    await page.locator('#field-country').selectOption('US');
    await page.locator('#field-addressLine1').fill('500 Vendor Blvd');
    await page.locator('#field-addressLine2').fill('Dock B');
    await page.getByTestId('submit-form-btn').click();
    await expect(page.getByText(supCode)).toBeVisible({ timeout: 10000 });

    const supListResp = await request.get(`/api/v1/suppliers?clientId=${createdClient.id}&searchTerm=${encodeURIComponent(supCode)}`, { headers: authHeaders });
    expect(supListResp.ok()).toBe(true);
    const createdSup = ((await supListResp.json()).items || []).find((s: any) => s.supplierCode === supCode);
    expect(createdSup).toBeTruthy();
    await page.getByTestId(`row-action-edit-${createdSup.id}`).click();
    await page.locator('#field-supplierName').fill(`Live Supplier ${runSuffix} Updated`);
    await page.getByTestId('submit-form-btn').click();
    await expect(page.getByText(`Live Supplier ${runSuffix} Updated`)).toBeVisible({ timeout: 10000 });
    const supGetResp = await request.get(`/api/v1/suppliers/${createdSup.id}?clientId=${createdClient.id}`, { headers: authHeaders });
    expect(supGetResp.ok()).toBe(true);
    const updatedSup = await supGetResp.json();
    expect(updatedSup.supplierName).toBe(`Live Supplier ${runSuffix} Updated`);
    expect(updatedSup.addressLine2).toBe('Dock B');

    // 6. Item & Catalog Master: Create ItemCategory -> Create Item
    await navigateSpa(page, '/app/admin/item-categories');
    await expect(page.getByRole('heading', { name: /Product Categories/i }).first()).toBeVisible();
    const catCode = `CAT${runSuffix}`;
    await page.getByTestId('action-create').click();
    await page.locator('#field-categoryCode').fill(catCode);
    await page.locator('#field-categoryName').fill(`Live Category ${runSuffix}`);
    await page.getByTestId('submit-form-btn').click();
    await expect(page.getByText(catCode)).toBeVisible({ timeout: 10000 });

    await navigateSpa(page, '/app/admin/items');
    await expect(page.getByRole('heading', { name: /Items & SKU Master/i }).first()).toBeVisible();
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

    // Item Barcode sub-resource mutation via ItemSubResourcesEditor & persisted API check (F03)
    const itemListResp = await request.get(`/api/v1/items?clientId=${createdClient.id}&searchTerm=${encodeURIComponent(skuCode)}`, { headers: authHeaders });
    expect(itemListResp.ok()).toBe(true);
    const createdItem = ((await itemListResp.json()).items || []).find((i: any) => i.sku === skuCode);
    expect(createdItem).toBeTruthy();
    await page.getByTestId(`row-action-edit-${createdItem.id}`).click();
    await expect(page.getByTestId('widget-item-subresources')).toBeVisible({ timeout: 10000 });
    const altBarcode = `ALTBC-${runSuffix}`;
    await page.getByPlaceholder('Register additional barcode...').fill(altBarcode);
    await page.getByRole('button', { name: /\+ Add Barcode/i }).click();
    await expect(page.getByText(/Barcode registered/i)).toBeVisible({ timeout: 10000 });
    await page.keyboard.press('Escape');
    const bcResp = await request.get(`/api/v1/items/${createdItem.id}/barcodes?clientId=${createdClient.id}`, { headers: authHeaders });
    expect(bcResp.ok()).toBe(true);
    expect((await bcResp.json()).some((b: any) => b.barcodeValue === altBarcode)).toBe(true);

    // 7. Operations Policies: MDM-2.4 Allocation + MDM-2.5 Wave, Replenishment, CycleCount + Effective Inspector
    await navigateSpa(page, '/app/admin/policies/allocation');
    await expect(page.getByRole('heading', { name: /Allocation Policies/i }).first()).toBeVisible();
    await page.getByTestId('action-create').click();
    await page.locator('#field-effectiveFromUtc').fill('2026-12-01T09:00');
    const [allocCreateResp] = await Promise.all([
      page.waitForResponse((r) => r.url().includes('/api/v1/outbound/allocation-policies') && r.request().method() === 'POST'),
      page.getByTestId('submit-form-btn').click(),
    ]);
    expect(allocCreateResp.ok(), `POST allocation-policies returned ${allocCreateResp.status()}`).toBe(true);
    const allocResp = await request.get(`/api/v1/outbound/allocation-policies?facilityId=${activeFacilityId}`, { headers: authHeaders });
    expect(allocResp.ok(), `GET allocation-policies returned ${allocResp.status()}`).toBe(true);
    expect((await allocResp.json()).length).toBeGreaterThan(0);

    await navigateSpa(page, '/app/admin/policies/wave');
    await expect(page.getByRole('heading', { name: /Wave Policies/i }).first()).toBeVisible();
    const waveName = `Live Wave Policy ${runSuffix}`;
    await page.getByTestId('action-create').click();
    await page.locator('#field-name').fill(waveName);
    await page.locator('#field-effectiveFromUtc').fill('2026-12-01T09:00');
    await page.getByTestId('submit-form-btn').click();
    await expect(page.getByText(waveName)).toBeVisible({ timeout: 10000 });
    const waveResp = await request.get('/api/v1/outbound/wave-policies', { headers: authHeaders });
    expect(waveResp.ok()).toBe(true);
    expect((await waveResp.json()).some((w: any) => w.name === waveName)).toBe(true);

    await navigateSpa(page, '/app/admin/policies/replenishment');
    await expect(page.getByRole('heading', { name: /Replenishment Policies/i }).first()).toBeVisible();
    const repName = `Live Rep Policy ${runSuffix}`;
    await page.getByTestId('action-create').click();
    await page.locator('#field-name').fill(repName);
    await page.locator('#field-effectiveFromUtc').fill('2026-12-01T09:00');
    await page.getByTestId('submit-form-btn').click();
    await expect(page.getByText(repName)).toBeVisible({ timeout: 10000 });
    const repResp = await request.get('/api/v1/inventory/replenishment-policies', { headers: authHeaders });
    expect(repResp.ok()).toBe(true);
    expect((await repResp.json()).some((r: any) => r.name === repName)).toBe(true);

    await navigateSpa(page, '/app/admin/policies/cycle-count');
    await expect(page.getByRole('heading', { name: /Cycle-Count Policies/i }).first()).toBeVisible();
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

    // 8b. Representative mobile form interaction (375x812)
    await page.setViewportSize({ width: 375, height: 812 });
    await page.getByTestId('action-create').click();
    await expect(page.locator('#field-name')).toBeVisible();
    await page.locator('#field-name').fill(`Mobile Check ${runSuffix}`);
    await expect(page.getByTestId('submit-form-btn')).toBeVisible();
    await assertNoHorizontalOverflow(page, 'live-mobile-form-modal');
    await page.keyboard.press('Escape');
    await page.setViewportSize({ width: 1440, height: 900 });

    // 8c. Actual facility switching using authorized distinct facilities (F03)
    const facCode2 = `FAC-KTM-${runSuffix}`;
    const createFacResp = await request.post('/api/v1/facilities', {
      headers: { ...authHeaders, 'Content-Type': 'application/json' },
      data: {
        facilityCode: facCode2,
        name: `Kathmandu Hub ${runSuffix}`,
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
    await navigateSpa(page, '/app/admin/zones');
    await expect(page.getByText(zoneCode)).toHaveCount(0);

    // 9. Direct Schema & RBAC Negative Check: invalid/path-traversal or unauthenticated rejected
    const anonSchemaResp = await request.get('/api/v1/schemas/Location');
    expect(anonSchemaResp.status()).toBe(401);
    const traversalResp = await request.get('/api/v1/schemas/..%2Fsecret', { headers: authHeaders });
    expect([400, 404]).toContain(traversalResp.status());

    // 9b. Authenticated restricted Client navigation & direct-access rejection (F03)
    const clientContext = await browser.newContext({ viewport: { width: 1440, height: 900 } });
    const clientPage = await clientContext.newPage();
    try {
      await loginLiveUser(clientPage, CLIENT_EMAIL, CLIENT_PASSWORD);
      await expect(clientPage.locator('aside a[href="/app/admin/policies/wave"]')).toHaveCount(0);
      await expect(clientPage.locator('aside a[href="/app/admin/zones"]')).toHaveCount(0);
      await clientPage.goto('/app/admin/policies/wave');
      await expect(clientPage.getByTestId('action-create')).toHaveCount(0);

      const clientLoginResp = await clientContext.request.post('/api/v1/auth/login', {
        data: { email: CLIENT_EMAIL, password: CLIENT_PASSWORD },
      });
      expect(clientLoginResp.ok()).toBe(true);
      const clientToken = (await clientLoginResp.json()).accessToken;
      const clientWaveSchemaResp = await clientContext.request.get('/api/v1/schemas/WavePolicy', {
        headers: { Authorization: `Bearer ${clientToken}` },
      });
      expect(clientWaveSchemaResp.status()).toBe(403);
    } finally {
      await clientContext.close();
    }
  });
});
