import { test, expect, type Page, type APIRequestContext } from '@playwright/test';
import { expandNavGroup, selectFacilityByQuery } from './helpers/shellNav';
import { execFileSync } from 'node:child_process';
import { randomUUID } from 'node:crypto';

const ADMIN_EMAIL = process.env.LIVE_ADMIN_EMAIL || 'admin@3pllogistics.com';
const ADMIN_PASSWORD = process.env.LIVE_ADMIN_PASSWORD || 'Admin123!';
const CLIENT_EMAIL = process.env.LIVE_CLIENT_EMAIL || 'client.admin@apexretail.com';
const CLIENT_PASSWORD = process.env.LIVE_CLIENT_PASSWORD || 'Client123!';
const API_BASE = process.env.LIVE_API_URL || 'http://127.0.0.1:5000';

async function loginLiveUser(page: Page, email: string, password: string) {
  await page.goto('/login');
  await page.locator('#login-email').fill(email);
  await page.locator('#login-password').fill(password);
  await page.locator('button[type="submit"]').click();
  await page.waitForURL('**/app/**', { timeout: 30000 });
}

async function apiLogin(request: APIRequestContext, email: string, password: string): Promise<string> {
  const resp = await request.post(`${API_BASE}/api/v1/auth/login`, {
    data: { email, password },
  });
  expect(resp.ok(), `API login failed for ${email}: HTTP ${resp.status()}`).toBe(true);
  const body = await resp.json();
  return body.accessToken || body.token;
}

async function apiPostJson(
  request: APIRequestContext,
  path: string,
  headers: Record<string, string>,
  data?: unknown,
  expectedStatus?: number,
) {
  const resp = await request.post(`${API_BASE}${path}`, { headers, data });
  const text = await resp.text();
  if (expectedStatus !== undefined) {
    expect(resp.status(), `POST ${path} expected HTTP ${expectedStatus}, got ${resp.status()}: ${text}`).toBe(expectedStatus);
  } else {
    expect(resp.ok(), `POST ${path} failed HTTP ${resp.status()}: ${text}`).toBe(true);
  }
  return text ? JSON.parse(text) : null;
}

function execSql(sql: string) {
  const connStr =
    process.env.ConnectionStrings__DefaultConnection ||
    'Host=127.0.0.1;Port=5432;Database=postgres;Username=postgres;Password=postgrespassword';
  const extract = (key: string, fallback: string) => {
    const m = connStr.match(new RegExp(`${key}=([^;]+)`, 'i'));
    return m ? m[1] : fallback;
  };
  const host = extract('Host', '127.0.0.1');
  const port = extract('Port', '5432');
  const database = extract('Database', 'postgres');
  const user = extract('Username', 'postgres');
  const password = extract('Password', 'postgrespassword');
  execFileSync('psql', ['-h', host, '-p', port, '-U', user, '-d', database, '-v', 'ON_ERROR_STOP=1', '-c', sql], {
    env: { ...process.env, PGPASSWORD: password },
    stdio: 'pipe',
  });
}

function seedLotAndStock(opts: {
  clientId: string;
  facilityId: string;
  itemId: string;
  locationId: string;
  lotNumber: string;
  qtyAvailable: number;
  receivedDaysAgo: number;
  expiryDaysAhead: number;
}) {
  const lotId = randomUUID();
  const stockId = randomUUID();
  const normLot = opts.lotNumber.trim().toUpperCase();
  const sql = `
    INSERT INTO inventory_lots (
      lot_id, client_id, item_id, lot_number, normalized_lot_number,
      mfg_date, expiry_date, qa_status, config_revision, created_at
    ) VALUES (
      '${lotId}', '${opts.clientId}', '${opts.itemId}', '${opts.lotNumber}', '${normLot}',
      (NOW() AT TIME ZONE 'utc') - INTERVAL '${opts.receivedDaysAgo} days',
      (NOW() AT TIME ZONE 'utc') + INTERVAL '${opts.expiryDaysAhead} days',
      'Released', 1, NOW() AT TIME ZONE 'utc'
    );
    INSERT INTO stock_on_hand (
      stock_id, client_id, facility_id, item_id, location_id, lot_id,
      qty_available, qty_allocated, qty_reserved, qty_quarantined, qty_damaged, qty_on_hold, qty_qa_held, qty_qa_quarantined,
      received_at_utc, version, created_at
    ) VALUES (
      '${stockId}', '${opts.clientId}', '${opts.facilityId}', '${opts.itemId}', '${opts.locationId}', '${lotId}',
      ${opts.qtyAvailable}, 0, 0, 0, 0, 0, 0, 0,
      (NOW() AT TIME ZONE 'utc') - INTERVAL '${opts.receivedDaysAgo} days', 1, NOW() AT TIME ZONE 'utc'
    );
  `;
  execSql(sql);
}

test.describe('Phase 7.5.1B: Deterministic Multi-Country Inventory Intelligence Live E2E (P751B-F06-R01)', () => {
  test('1. Authorized Admin verifies Nepal (NPR) & US (USD) switching, two-client isolation, delayed-response guard, SKU & lot drill-downs, ABC/Velocity/Aging recalculation, Error/Retry, Driver denial, and 4x4 responsive matrix', async ({ page, request, browser }) => {
    test.setTimeout(240000);
    const suffix = Date.now().toString().slice(-6);

    const adminToken = await apiLogin(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const baseHeaders = { Authorization: `Bearer ${adminToken}`, 'Content-Type': 'application/json' };

    // 1. Provision deterministic Nepal facility (NP / NPR / Asia/Kathmandu) and resolve seeded US facility (FAC-ORD1)
    const npFacCode = `FAC-KTM751B-${suffix}`;
    const facNp = await apiPostJson(request, '/api/v1/facilities', baseHeaders, {
      facilityCode: npFacCode,
      name: `Kathmandu Intel Hub ${suffix}`,
      countryCode: 'NP',
      timezone: 'Asia/Kathmandu',
      defaultCurrencyCode: 'NPR',
      addressLine1: 'Ring Road 751B',
      city: 'Kathmandu',
      stateOrProvince: 'Bagmati',
      postalCode: '44600',
    });
    expect(facNp?.id).toBeTruthy();
    const facNpId: string = facNp.id;

    const facResp = await request.get(`${API_BASE}/api/v1/facilities?pageSize=100`, { headers: baseHeaders });
    expect(facResp.ok(), `GET /api/v1/facilities failed: HTTP ${facResp.status()}`).toBe(true);
    const facPayload = await facResp.json();
    const facilities: Array<{ id: string; facilityCode: string; countryCode?: string }> =
      Array.isArray(facPayload) ? facPayload : facPayload.items ?? facPayload.data ?? [];
    const facUs = facilities.find((f) => f.facilityCode === 'FAC-ORD1');
    expect(facUs, 'Seeded US facility FAC-ORD1 must exist').toBeTruthy();
    const facUsId: string = facUs!.id;

    // 2. Provision zones and storable bin locations in both Nepal and US facilities
    const npHeaders = { ...baseHeaders, 'X-Facility-Id': facNpId };
    const usHeaders = { ...baseHeaders, 'X-Facility-Id': facUsId };

    const npZone = await apiPostJson(request, '/api/v1/warehouse-zones', npHeaders, {
      facilityId: facNpId,
      zoneCode: `ZN-NP751-${suffix}`,
      name: `Nepal Analytics Zone ${suffix}`,
      zoneType: 2,
    });
    const npLoc = await apiPostJson(request, '/api/v1/locations', npHeaders, {
      facilityId: facNpId,
      zoneId: npZone.id,
      locationCode: `BIN-NP-${suffix}`,
      locationName: `BIN-NP-${suffix}`,
      barcode: `BC-BIN-NP-${suffix}`,
      locationType: 6,
      isStorable: true,
      isPickable: true,
      isReceiving: false,
      maxWeightKg: 5000,
      lengthCm: 200,
      widthCm: 200,
      heightCm: 200,
    });

    const usZone = await apiPostJson(request, '/api/v1/warehouse-zones', usHeaders, {
      facilityId: facUsId,
      zoneCode: `ZN-US751-${suffix}`,
      name: `US Analytics Zone ${suffix}`,
      zoneType: 2,
    });
    const usLoc = await apiPostJson(request, '/api/v1/locations', usHeaders, {
      facilityId: facUsId,
      zoneId: usZone.id,
      locationCode: `BIN-US-${suffix}`,
      locationName: `BIN-US-${suffix}`,
      barcode: `BC-BIN-US-${suffix}`,
      locationType: 6,
      isStorable: true,
      isPickable: true,
      isReceiving: false,
      maxWeightKg: 5000,
      lengthCm: 200,
      widthCm: 200,
      heightCm: 200,
    });

    // 3. Provision 2 distinguishable clients at Nepal (NPR + USD) and 1 client at US (USD)
    const npAlphaClient = await apiPostJson(request, '/api/v1/clients', npHeaders, {
      accountCode: `NPAL${suffix}`,
      companyName: `Nepal Alpha Traders ${suffix}`,
      currency: 'NPR',
    });
    await apiPostJson(request, `/api/v1/clients/${npAlphaClient.id}/facilities`, npHeaders, {
      clientId: npAlphaClient.id,
      facilityId: facNpId,
    });

    const npBetaClient = await apiPostJson(request, '/api/v1/clients', npHeaders, {
      accountCode: `NPBT${suffix}`,
      companyName: `Nepal Beta Exports ${suffix}`,
      currency: 'USD',
    });
    await apiPostJson(request, `/api/v1/clients/${npBetaClient.id}/facilities`, npHeaders, {
      clientId: npBetaClient.id,
      facilityId: facNpId,
    });

    const usGammaClient = await apiPostJson(request, '/api/v1/clients', usHeaders, {
      accountCode: `USGM${suffix}`,
      companyName: `US Gamma Supply ${suffix}`,
      currency: 'USD',
    });
    await apiPostJson(request, `/api/v1/clients/${usGammaClient.id}/facilities`, usHeaders, {
      clientId: usGammaClient.id,
      facilityId: facUsId,
    });

    // 4. Provision identifiable items, lots, StockOnHand, and canonical movement events (POST /movement-events -> 202)
    const npAlphaSku = `SKU-NP-ALPHA-${suffix}`;
    const npAlphaLot = `LOT-NP-ALPHA-${suffix}`;
    const npAlphaItem = await apiPostJson(request, '/api/v1/items', npHeaders, {
      clientId: npAlphaClient.id,
      sku: npAlphaSku,
      description: `Himalayan Coffee ${suffix}`,
      baseUomCode: 'EA',
      unitPrice: 1200,
      unitPriceCurrencyCode: 'NPR',
      weightKg: 1.5,
      lengthCm: 20,
      widthCm: 15,
      heightCm: 10,
      storageTempClass: 1,
      hazardClassification: 0,
      isLotTracked: true,
      requiresExpiryDate: true,
    });
    seedLotAndStock({
      clientId: npAlphaClient.id,
      facilityId: facNpId,
      itemId: npAlphaItem.id,
      locationId: npLoc.id,
      lotNumber: npAlphaLot,
      qtyAvailable: 25,
      receivedDaysAgo: 20,
      expiryDaysAhead: 45,
    });
    await apiPostJson(
      request,
      '/api/v1/analytics/sku-velocity/movement-events',
      { ...npHeaders, 'X-Tenant-Id': npAlphaClient.id },
      {
        eventId: randomUUID(),
        sequenceNumber: 1,
        facilityId: facNpId,
        clientId: npAlphaClient.id,
        itemId: npAlphaItem.id,
        sku: npAlphaSku,
        eventType: 6, // OutboundPick
        quantity: 18,
        unitCost: 1200,
        unitCostCurrencyCode: 'NPR',
        timestampUtc: new Date(Date.now() - 2 * 86400000).toISOString(),
        referenceNumber: `REF-NP-A-${suffix}`,
        isCanonicalDemand: true,
      },
      202,
    );

    const npBetaSku = `SKU-NP-BETA-${suffix}`;
    const npBetaLot = `LOT-NP-BETA-${suffix}`;
    const npBetaItem = await apiPostJson(request, '/api/v1/items', npHeaders, {
      clientId: npBetaClient.id,
      sku: npBetaSku,
      description: `Export Sensor ${suffix}`,
      baseUomCode: 'EA',
      unitPrice: 80,
      unitPriceCurrencyCode: 'USD',
      weightKg: 1.0,
      lengthCm: 15,
      widthCm: 15,
      heightCm: 10,
      storageTempClass: 1,
      hazardClassification: 0,
      isLotTracked: true,
      requiresExpiryDate: true,
    });
    seedLotAndStock({
      clientId: npBetaClient.id,
      facilityId: facNpId,
      itemId: npBetaItem.id,
      locationId: npLoc.id,
      lotNumber: npBetaLot,
      qtyAvailable: 15,
      receivedDaysAgo: 25,
      expiryDaysAhead: 90,
    });
    await apiPostJson(
      request,
      '/api/v1/analytics/sku-velocity/movement-events',
      { ...npHeaders, 'X-Tenant-Id': npBetaClient.id },
      {
        eventId: randomUUID(),
        sequenceNumber: 2,
        facilityId: facNpId,
        clientId: npBetaClient.id,
        itemId: npBetaItem.id,
        sku: npBetaSku,
        eventType: 6, // OutboundPick
        quantity: 10,
        unitCost: 80,
        unitCostCurrencyCode: 'USD',
        timestampUtc: new Date(Date.now() - 2 * 86400000).toISOString(),
        referenceNumber: `REF-NP-B-${suffix}`,
        isCanonicalDemand: true,
      },
      202,
    );

    const usGammaSku = `SKU-US-GAMMA-${suffix}`;
    const usGammaLot = `LOT-US-GAMMA-${suffix}`;
    const usGammaItem = await apiPostJson(request, '/api/v1/items', usHeaders, {
      clientId: usGammaClient.id,
      sku: usGammaSku,
      description: `Chicago Servo ${suffix}`,
      baseUomCode: 'EA',
      unitPrice: 65,
      unitPriceCurrencyCode: 'USD',
      weightKg: 2.0,
      lengthCm: 25,
      widthCm: 20,
      heightCm: 15,
      storageTempClass: 1,
      hazardClassification: 0,
      isLotTracked: true,
      requiresExpiryDate: true,
    });
    seedLotAndStock({
      clientId: usGammaClient.id,
      facilityId: facUsId,
      itemId: usGammaItem.id,
      locationId: usLoc.id,
      lotNumber: usGammaLot,
      qtyAvailable: 30,
      receivedDaysAgo: 15,
      expiryDaysAhead: 120,
    });
    await apiPostJson(
      request,
      '/api/v1/analytics/sku-velocity/movement-events',
      { ...usHeaders, 'X-Tenant-Id': usGammaClient.id },
      {
        eventId: randomUUID(),
        sequenceNumber: 3,
        facilityId: facUsId,
        clientId: usGammaClient.id,
        itemId: usGammaItem.id,
        sku: usGammaSku,
        eventType: 6, // OutboundPick
        quantity: 22,
        unitCost: 65,
        unitCostCurrencyCode: 'USD',
        timestampUtc: new Date(Date.now() - 2 * 86400000).toISOString(),
        referenceNumber: `REF-US-G-${suffix}`,
        isCanonicalDemand: true,
      },
      202,
    );

    // 5. Provision a live Driver user (assignedFacilityId: null) for live browser Driver denial test
    const drvEmail = `drv.p751b.${suffix}@3pllogistics.com`;
    const drvPass = 'Driver123!';
    await apiPostJson(request, '/api/v1/users', baseHeaders, {
      email: drvEmail,
      password: drvPass,
      firstName: 'Intel',
      lastName: `Driver${suffix}`,
      userType: 3, // UserType.Driver
      assignedFacilityId: null,
      roles: ['Driver'],
    });

    // 6. Browser verification as Admin
    await loginLiveUser(page, ADMIN_EMAIL, ADMIN_PASSWORD);

    await expandNavGroup(page, 'Intelligence & analytics');
    const navLink = page.locator('aside a[href="/app/analytics/inventory"]');
    await expect(navLink).toBeVisible({ timeout: 15000 });
    await navLink.click();
    await page.waitForURL('**/app/analytics/inventory', { timeout: 15000 });
    await expect(page.getByTestId('inventory-intelligence-page')).toBeVisible({ timeout: 20000 });

    // Select deterministic Nepal facility via Concept D searchable FacilitySelector
    await selectFacilityByQuery(page, npFacCode);
    await expect(page.getByTestId('analytics-active-facility')).toContainText(npFacCode, { timeout: 15000 });
    await expect(page.getByTestId('analytics-active-facility')).toContainText('Asia/Kathmandu');

    // Tab D (Aging) at Nepal: refresh canonical UTC snapshot, verify populated records & mandatory lot drill-down
    await page.getByTestId('analytics-tab-aging').click();
    await expect(page.getByTestId('tab-panel-aging')).toBeVisible({ timeout: 15000 });
    const npSnapPromise = page.waitForResponse(
      (r) => r.url().includes(`/api/v1/analytics/inventory-aging/facility/${facNpId}/refresh-snapshot`) && r.request().method() === 'POST',
      { timeout: 30000 },
    );
    await page.getByTestId('aging-refresh-snapshot-btn').click();
    expect((await npSnapPromise).status()).toBe(200);
    await expect(page.getByTestId('aging-action-banner')).toContainText('Aging snapshot refreshed');

    const npAgingRow = page.locator('[data-testid="aging-records-table-panel"] tbody tr', { hasText: npAlphaSku });
    await expect(npAgingRow).toBeVisible({ timeout: 15000 });
    await npAgingRow.click();
    await expect(page.getByTestId('lot-aging-drilldown')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('lot-aging-drilldown')).toContainText(npAlphaLot);

    // Tab A (Health) at Nepal: verify mixed NPR + USD partitions & Health Error/Retry recovery
    await page.getByTestId('analytics-tab-health').click();
    await expect(page.getByTestId('tab-panel-health')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('currency-partition-NPR')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('currency-partition-USD')).toBeVisible({ timeout: 15000 });

    let interceptedOnce = false;
    await page.route(`**/api/v1/analytics/inventory-health/facility/${facNpId}/unified-dashboard*`, async (route) => {
      if (!interceptedOnce) {
        interceptedOnce = true;
        await route.fulfill({
          status: 500,
          contentType: 'application/json',
          body: JSON.stringify({ message: 'Simulated transient backend failure' }),
        });
      } else {
        await route.continue();
      }
    });
    await page.getByTestId('analytics-refresh-btn').click();
    await expect(page.getByTestId('analytics-error-state')).toBeVisible({ timeout: 15000 });
    await page.getByRole('button', { name: /retry/i }).click();
    await expect(page.getByTestId('tab-panel-health')).toBeVisible({ timeout: 20000 });
    await page.unroute(`**/api/v1/analytics/inventory-health/facility/${facNpId}/unified-dashboard*`);

    // Two-client switching & delayed obsolete-response isolation at Nepal facility
    const clientSelect = page.getByTestId('analytics-client-filter');
    await expect(clientSelect).toBeVisible({ timeout: 15000 });
    const delayCtrl: { release?: () => void; markStarted?: () => void } = {};
    const delayedAlphaStarted = new Promise<void>((resolve) => {
      delayCtrl.markStarted = resolve;
    });
    await page.route(`**/api/v1/analytics/inventory-health/facility/${facNpId}/unified-dashboard*`, async (route) => {
      if (route.request().url().includes(`clientId=${npAlphaClient.id}`)) {
        delayCtrl.markStarted?.();
        await new Promise<void>((r) => {
          delayCtrl.release = r;
        });
      }
      await route.continue();
    });

    await clientSelect.selectOption(npAlphaClient.id);
    await delayedAlphaStarted;
    // Immediately switch to Beta (USD) before Alpha (NPR) resolves
    await clientSelect.selectOption(npBetaClient.id);
    await expect(page.getByTestId('currency-partition-USD')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('currency-partition-NPR')).toHaveCount(0);

    // Release delayed Alpha response and verify obsolete Alpha (NPR) does NOT overwrite Beta (USD)
    delayCtrl.release?.();
    await page.waitForTimeout(400);
    await expect(page.getByTestId('currency-partition-USD')).toBeVisible();
    await expect(page.getByTestId('currency-partition-NPR')).toHaveCount(0);
    await page.unroute(`**/api/v1/analytics/inventory-health/facility/${facNpId}/unified-dashboard*`);

    // Now select Alpha cleanly and verify NPR-only client view
    await clientSelect.selectOption(npAlphaClient.id);
    await expect(page.getByTestId('currency-partition-NPR')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('currency-partition-USD')).toHaveCount(0);
    await clientSelect.selectOption('');

    // Tab B (ABC) at Nepal: live batch, meaningful ranked NPR + USD rows, currency partition selector & window propagation
    await page.getByTestId('analytics-tab-abc').click();
    await expect(page.getByTestId('tab-panel-abc')).toBeVisible({ timeout: 15000 });
    const npAbcPromise = page.waitForResponse(
      (r) => r.url().includes(`/api/v1/analytics/abc-classification/facility/${facNpId}/calculate-batch`) && r.request().method() === 'POST',
      { timeout: 30000 },
    );
    await page.getByTestId('abc-run-batch-btn').click();
    expect((await npAbcPromise).status()).toBe(200);
    await expect(page.getByTestId('abc-action-banner')).toContainText('completed');
    await expect(page.getByTestId('abc-ranked-table-panel')).toContainText(npAlphaSku, { timeout: 15000 });
    await expect(page.getByTestId('abc-ranked-table-panel')).toContainText(npBetaSku, { timeout: 15000 });
    await expect(page.getByTestId('currency-partition-NPR')).toBeVisible();
    await expect(page.getByTestId('currency-partition-USD')).toBeVisible();

    const currSelect = page.getByTestId('abc-currency-select');
    await expect(currSelect).toBeVisible();
    await currSelect.selectOption('NPR');
    await expect(page.getByTestId('abc-ranked-table-panel')).toContainText(npAlphaSku);
    await currSelect.selectOption('');

    const windowSelect = page.getByTestId('analytics-window-filter');
    await expect(windowSelect).toBeVisible();
    const winReq = page.waitForRequest(
      (req) => req.url().includes(`/api/v1/analytics/abc-classification/facility/${facNpId}/summary`) && req.url().includes('window=Days30'),
      { timeout: 15000 },
    );
    await windowSelect.selectOption('Days30');
    await winReq;
    await windowSelect.selectOption('Days90');

    // Tab C (SKU Velocity) at Nepal: recalculate & mandatory SKU multi-window drill-down
    await page.getByTestId('analytics-tab-velocity').click();
    await expect(page.getByTestId('tab-panel-velocity')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('analytics-methodology-notice')).toContainText('NOT trained AI/ML');
    const npVelPromise = page.waitForResponse(
      (r) => r.url().includes(`/api/v1/analytics/sku-velocity/facility/${facNpId}/calculate`) && r.request().method() === 'POST',
      { timeout: 30000 },
    );
    await page.getByTestId('velocity-recalculate-btn').click();
    expect((await npVelPromise).status()).toBe(200);
    await expect(page.getByTestId('velocity-action-banner')).toContainText('recalculated');

    const npVelRow = page.locator('[data-testid="velocity-table-panel"] tbody tr', { hasText: npAlphaSku });
    await expect(npVelRow).toBeVisible({ timeout: 15000 });
    await npVelRow.click();
    await expect(page.getByTestId('sku-multiwindow-drilldown')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('sku-multiwindow-drilldown')).toContainText(npAlphaSku);

    // Switch to deterministic US facility (FAC-ORD1) via Concept D searchable FacilitySelector
    await selectFacilityByQuery(page, 'FAC-ORD1');
    await expect(page.getByTestId('analytics-active-facility')).toContainText('FAC-ORD1', { timeout: 15000 });

    await page.getByTestId('analytics-tab-aging').click();
    const usSnapPromise = page.waitForResponse(
      (r) => r.url().includes(`/api/v1/analytics/inventory-aging/facility/${facUsId}/refresh-snapshot`) && r.request().method() === 'POST',
      { timeout: 30000 },
    );
    await page.getByTestId('aging-refresh-snapshot-btn').click();
    expect((await usSnapPromise).status()).toBe(200);
    await expect(page.getByTestId('aging-records-table-panel')).toContainText(usGammaSku, { timeout: 15000 });
    await expect(page.getByTestId('aging-records-table-panel')).not.toContainText(npAlphaSku);
    await expect(page.getByTestId('currency-partition-USD')).toBeVisible();

    await page.getByTestId('analytics-tab-abc').click();
    const usAbcPromise = page.waitForResponse(
      (r) => r.url().includes(`/api/v1/analytics/abc-classification/facility/${facUsId}/calculate-batch`) && r.request().method() === 'POST',
      { timeout: 30000 },
    );
    await page.getByTestId('abc-run-batch-btn').click();
    expect((await usAbcPromise).status()).toBe(200);
    await expect(page.getByTestId('abc-ranked-table-panel')).toContainText(usGammaSku, { timeout: 15000 });
    await expect(page.getByTestId('abc-ranked-table-panel')).not.toContainText(npAlphaSku);

    // All 4 tabs across all 4 required viewports (1440x900, 1024x768, 768x1024, 375x812)
    const tabs = [
      { btn: 'analytics-tab-health', panel: 'tab-panel-health' },
      { btn: 'analytics-tab-abc', panel: 'tab-panel-abc' },
      { btn: 'analytics-tab-velocity', panel: 'tab-panel-velocity' },
      { btn: 'analytics-tab-aging', panel: 'tab-panel-aging' },
    ];
    const viewports = [
      { width: 1440, height: 900 },
      { width: 1024, height: 768 },
      { width: 768, height: 1024 },
      { width: 375, height: 812 },
    ];
    for (const vp of viewports) {
      await page.setViewportSize(vp);
      for (const t of tabs) {
        await page.getByTestId(t.btn).click();
        await expect(page.getByTestId(t.panel)).toBeVisible({ timeout: 15000 });
        const overflow = await page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth);
        expect(overflow, `Horizontal overflow on ${t.panel} at ${vp.width}x${vp.height}`).toBeLessThanOrEqual(4);
      }
    }

    // Live Driver denial scenario (UI + direct API 403)
    const drvToken = await apiLogin(request, drvEmail, drvPass);
    const drvApiResp = await request.get(`${API_BASE}/api/v1/analytics/inventory-health/facility/${facUsId}/unified-dashboard`, {
      headers: { Authorization: `Bearer ${drvToken}` },
    });
    expect(drvApiResp.status(), 'Driver direct analytics API read must return 403').toBe(403);

    const drvCtx = await browser.newContext();
    try {
      const drvPage = await drvCtx.newPage();
      await loginLiveUser(drvPage, drvEmail, drvPass);
      await drvPage.goto('/app/analytics/inventory');
      await expect(drvPage.getByTestId('inventory-intelligence-driver-denied')).toBeVisible({ timeout: 20000 });
    } finally {
      await drvCtx.close();
    }
  });

  test('2. Client Portal user accesses Inventory Intelligence scoped to tenant and receives HTTP 403 on unauthorized mutation attempts', async ({ page, request }) => {
    await loginLiveUser(page, CLIENT_EMAIL, CLIENT_PASSWORD);
    await page.goto('/app/analytics/inventory');

    await expect(page.getByTestId('inventory-intelligence-page')).toBeVisible({ timeout: 20000 });
    await expect(page.getByTestId('analytics-client-scope-badge')).toBeVisible();
    await expect(page.getByTestId('tab-panel-health')).toBeVisible({ timeout: 20000 });

    await page.getByTestId('analytics-tab-abc').click();
    await expect(page.getByTestId('tab-panel-abc')).toBeVisible();
    await expect(page.getByTestId('abc-run-batch-btn')).toHaveCount(0);

    await page.getByTestId('analytics-tab-velocity').click();
    await expect(page.getByTestId('tab-panel-velocity')).toBeVisible();
    await expect(page.getByTestId('velocity-recalculate-btn')).toHaveCount(0);

    await page.getByTestId('analytics-tab-aging').click();
    await expect(page.getByTestId('tab-panel-aging')).toBeVisible();
    await expect(page.getByTestId('aging-refresh-snapshot-btn')).toHaveCount(0);

    // Direct API mutation attempts as Client must return HTTP 403 Forbidden
    const clientToken = await apiLogin(request, CLIENT_EMAIL, CLIENT_PASSWORD);
    const adminToken = await apiLogin(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const facResp = await request.get(`${API_BASE}/api/v1/facilities?pageSize=100`, {
      headers: { Authorization: `Bearer ${adminToken}` },
    });
    expect(facResp.ok()).toBe(true);
    const facPayload = await facResp.json();
    const facilities: Array<{ id: string; facilityCode: string }> =
      Array.isArray(facPayload) ? facPayload : facPayload.items ?? facPayload.data ?? [];
    const usFac = facilities.find((f) => f.facilityCode === 'FAC-ORD1');
    expect(usFac).toBeTruthy();

    const agingMut = await request.post(`${API_BASE}/api/v1/analytics/inventory-aging/facility/${usFac!.id}/refresh-snapshot`, {
      headers: { Authorization: `Bearer ${clientToken}` },
      data: {},
    });
    expect(agingMut.status()).toBe(403);

    const velMut = await request.post(`${API_BASE}/api/v1/analytics/sku-velocity/facility/${usFac!.id}/calculate`, {
      headers: { Authorization: `Bearer ${clientToken}` },
      data: { window: 'Days90' },
    });
    expect(velMut.status()).toBe(403);
  });
});
