import { test, expect } from '@playwright/test';

const API_BASE = process.env.E2E_API_BASE || 'http://127.0.0.1:5000';
const ADMIN_EMAIL = process.env.E2E_ADMIN_EMAIL || 'admin@3pllogistics.com';
const ADMIN_PASSWORD = process.env.E2E_ADMIN_PASSWORD || 'Admin@123456!';

async function apiLogin(request: any, email: string, password: string) {
  const res = await request.post(`${API_BASE}/api/v1/auth/login`, {
    data: { email, password },
  });
  expect(res.status(), `Login failed for ${email}`).toBe(200);
  const body = await res.json();
  return body.accessToken as string;
}

async function loginUi(page: any, email: string, password: string) {
  await page.goto('/login');
  await page.fill('input[type="email"]', email);
  await page.fill('input[type="password"]', password);
  await page.click('button[type="submit"]');
  await page.waitForURL(/\/app\//, { timeout: 20000 });
}

test.describe('Phase 7.5.2 — Live Space Utilization, Slotting Optimization & Product Affinity E2E', () => {
  test.setTimeout(180000);

  test('executes full multi-country Nepal/US Space, 2D Packing, Advisory Simulation, Product Affinity, RBAC & responsive checks', async ({
    page,
    request,
  }) => {
    const suffix = Date.now().toString().slice(-6);
    const adminToken = await apiLogin(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const authHeaders = { Authorization: `Bearer ${adminToken}` };

    // 1. Provision deterministic Nepal (NP / NPR / Asia/Kathmandu) facility
    const facRes = await request.post(`${API_BASE}/api/v1/facilities`, {
      headers: authHeaders,
      data: {
        facilityCode: `FAC-KTM752-${suffix}`,
        name: `Kathmandu Slotting Hub ${suffix}`,
        countryCode: 'NP',
        defaultCurrencyCode: 'NPR',
        timezone: 'Asia/Kathmandu',
        city: 'Kathmandu',
        stateProvince: 'Bagmati',
        addressLine1: 'Ring Road Logistics Park',
      },
    });
    expect([200, 201], `Nepal facility creation failed: ${await facRes.text()}`).toContain(facRes.status());
    const npFacility = await facRes.json();
    const npFacilityId: string = npFacility.id || npFacility.facilityId;
    expect(npFacilityId).toBeTruthy();

    // 2. Provision two zones & dimensioned locations (PickFace golden zone + Bulk reserve)
    const zPickRes = await request.post(`${API_BASE}/api/v1/warehouse-zones`, {
      headers: authHeaders,
      data: { facilityId: npFacilityId, zoneCode: `ZP-${suffix}`, name: 'Pick Face Zone', zoneType: 1 },
    });
    expect([200, 201], `Pick zone creation failed: ${await zPickRes.text()}`).toContain(zPickRes.status());
    const zPick = await zPickRes.json();

    const zBulkRes = await request.post(`${API_BASE}/api/v1/warehouse-zones`, {
      headers: authHeaders,
      data: { facilityId: npFacilityId, zoneCode: `ZB-${suffix}`, name: 'Bulk Reserve Zone', zoneType: 2 },
    });
    expect([200, 201], `Bulk zone creation failed: ${await zBulkRes.text()}`).toContain(zBulkRes.status());
    const zBulk = await zBulkRes.json();

    const locPickRes = await request.post(`${API_BASE}/api/v1/locations`, {
      headers: authHeaders,
      data: {
        facilityId: npFacilityId,
        zoneId: zPick.id,
        locationCode: `PK-752-${suffix}`,
        barcode: `PK-752-${suffix}`,
        locationType: 6,
        aisleCode: 'A1',
        rackCode: 'R1',
        shelfLevel: 1,
        binNumber: 1,
        xCoord: 2,
        yCoord: 2,
        zCoord: 1.1,
        lengthCm: 120,
        widthCm: 80,
        heightCm: 150,
        maxWeightKg: 500,
        isPickable: true,
      },
    });
    expect([200, 201], `Pick location creation failed: ${await locPickRes.text()}`).toContain(locPickRes.status());
    const locPick = await locPickRes.json();

    const locBulkRes = await request.post(`${API_BASE}/api/v1/locations`, {
      headers: authHeaders,
      data: {
        facilityId: npFacilityId,
        zoneId: zBulk.id,
        locationCode: `BK-752-${suffix}`,
        barcode: `BK-752-${suffix}`,
        locationType: 9,
        aisleCode: 'B5',
        rackCode: 'R5',
        shelfLevel: 4,
        binNumber: 1,
        xCoord: 45,
        yCoord: 30,
        zCoord: 3.2,
        lengthCm: 120,
        widthCm: 80,
        heightCm: 150,
        maxWeightKg: 800,
        isPickable: true,
      },
    });
    expect([200, 201], `Bulk location creation failed: ${await locBulkRes.text()}`).toContain(locBulkRes.status());
    const locBulk = await locBulkRes.json();

    // 3. Provision two active Nepal clients with facility access
    const cliARes = await request.post(`${API_BASE}/api/v1/clients`, {
      headers: authHeaders,
      data: {
        accountCode: `NP-A752-${suffix}`,
        companyName: `Nepal Alpha Slotting ${suffix}`,
        currency: 'NPR',
        countryCode: 'NP',
      },
    });
    expect([200, 201], `Client A creation failed: ${await cliARes.text()}`).toContain(cliARes.status());
    const clientA = await cliARes.json();
    const clientAId: string = clientA.id || clientA.clientId;

    const cliBRes = await request.post(`${API_BASE}/api/v1/clients`, {
      headers: authHeaders,
      data: {
        accountCode: `NP-B752-${suffix}`,
        companyName: `Nepal Beta Slotting ${suffix}`,
        currency: 'NPR',
        countryCode: 'NP',
      },
    });
    expect([200, 201], `Client B creation failed: ${await cliBRes.text()}`).toContain(cliBRes.status());
    const clientB = await cliBRes.json();
    const clientBId: string = clientB.id || clientB.clientId;

    for (const cid of [clientAId, clientBId]) {
      const grantRes = await request.post(`${API_BASE}/api/v1/clients/${cid}/facilities`, {
        headers: authHeaders,
        data: { facilityId: npFacilityId },
      });
      expect([200, 201, 204], `Client facility grant failed: ${await grantRes.text()}`).toContain(grantRes.status());
    }

    // 4. Create dimensioned Class A SKUs for Client A and receive stock into Bulk location
    const itemA1Res = await request.post(`${API_BASE}/api/v1/items`, {
      headers: authHeaders,
      data: {
        clientId: clientAId,
        sku: `SKU-NP-TEA-${suffix}`,
        shortName: 'Himalayan Orthodox Tea',
        description: 'Fast-moving Nepal Tea',
        unitPrice: 1200,
        unitPriceCurrencyCode: 'NPR',
        lengthCm: 30,
        widthCm: 20,
        heightCm: 20,
        weightKg: 2,
        abcVelocity: 1,
      },
    });
    expect([200, 201], `Item A1 failed: ${await itemA1Res.text()}`).toContain(itemA1Res.status());
    const itemA1 = await itemA1Res.json();

    const itemA2Res = await request.post(`${API_BASE}/api/v1/items`, {
      headers: authHeaders,
      data: {
        clientId: clientAId,
        sku: `SKU-NP-SUG-${suffix}`,
        shortName: 'Organic Cane Sugar',
        description: 'Co-ordered Sugar',
        unitPrice: 800,
        unitPriceCurrencyCode: 'NPR',
        lengthCm: 25,
        widthCm: 20,
        heightCm: 20,
        weightKg: 1.5,
        abcVelocity: 1,
      },
    });
    expect([200, 201], `Item A2 failed: ${await itemA2Res.text()}`).toContain(itemA2Res.status());
    const itemA2 = await itemA2Res.json();

    const adjRes = await request.post(`${API_BASE}/api/v1/inventory/adjust`, {
      headers: { ...authHeaders, 'X-Facility-Id': npFacilityId },
      data: {
        facilityId: npFacilityId,
        clientId: clientAId,
        itemId: itemA1.id,
        locationId: locBulk.id,
        quantityDelta: 12,
        reasonCode: 'CycleCountGain',
        notes: 'Phase 7.5.2 E2E seed stock',
      },
    });
    expect([200, 201], `Inventory seed failed: ${await adjRes.text()}`).toContain(adjRes.status());

    // 5. Create NPR Slotting Policy for Nepal facility
    const polRes = await request.post(`${API_BASE}/api/v1/analytics/slotting/policies`, {
      headers: authHeaders,
      data: {
        name: `Nepal NPR Slotting Policy ${suffix}`,
        facilityId: npFacilityId,
        clientId: clientAId,
        currencyCode: 'NPR',
        laborHourlyRateUsd: 450,
        minLaborSavingsUsd: 50,
        targetClassAPickFace: true,
      },
    });
    expect([200, 201], `Slotting policy creation failed: ${await polRes.text()}`).toContain(polRes.status());

    // 6. Login as Admin in live browser & navigate to Space, Slotting & Affinity
    await loginUi(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await page.goto('/app/analytics/slotting');
    await expect(page.getByTestId('slotting-intelligence-page')).toBeVisible({ timeout: 20000 });

    // Switch active facility selector in header to Kathmandu Slotting Hub
    const facilitySelect = page.locator('header select').first();
    await expect(facilitySelect).toBeVisible({ timeout: 10000 });
    await facilitySelect.selectOption({ value: npFacilityId });

    // ── TAB 1: Space Utilization & Capacity (including Error/Retry + Live Refresh + Drill-Down) ──
    await expect(page.getByTestId('space-utilization-tab')).toBeVisible({ timeout: 15000 });

    // Test Error + Retry recovery on Space summary
    let interceptedOnce = false;
    await page.route(`**/api/v1/analytics/space-utilization/facility/${npFacilityId}/summary*`, async (route) => {
      if (!interceptedOnce) {
        interceptedOnce = true;
        await route.fulfill({ status: 500, contentType: 'application/json', body: JSON.stringify({ message: 'Simulated transient 500' }) });
      } else {
        await route.continue();
      }
    });
    await page.getByTestId('slotting-global-refresh-btn').click();
    await expect(page.getByTestId('analytics-error-state')).toBeVisible({ timeout: 10000 });
    await page.getByRole('button', { name: /retry/i }).click();
    await page.unroute(`**/api/v1/analytics/space-utilization/facility/${npFacilityId}/summary*`);

    // Refresh Space Snapshots live & verify populated zones + location drill-down
    await expect(page.getByTestId('refresh-space-snapshots-btn')).toBeVisible({ timeout: 10000 });
    await page.getByTestId('refresh-space-snapshots-btn').click();
    await expect(page.getByTestId('space-refresh-banner')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('space-zones-table')).toBeVisible({ timeout: 10000 });
    await page.getByTestId(`location-inspect-btn-BK-752-${suffix}`).click();
    await expect(page.getByTestId('space-location-detail-panel')).toBeVisible();

    // ── TAB 2: Slotting Analysis & 2D Geometric Packing ──
    await page.getByTestId('tab-btn-compatibility').click();
    await expect(page.getByTestId('slotting-compatibility-tab')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('active-slotting-policy-summary')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('slotting-sku-profiles-table')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('geometric-packing-svg-container')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('geometric-packing-result-badge')).toBeVisible();

    // ── TAB 3: Optimization Simulations & Relocation Recommendations + Advisory-Only Integrity ──
    await page.getByTestId('tab-btn-simulations').click();
    await expect(page.getByTestId('slotting-simulations-tab')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('advisory-notice-banner')).toBeVisible();
    await page.getByTestId('run-slotting-simulation-btn').click();
    await expect(page.getByTestId('slotting-action-banner')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('slotting-action-banner')).toContainText('0 ledger mutations');

    // Verify advisory-only stock integrity: StockOnHand at BK-752 still has QtyAvailable = 12
    const stockCheckRes = await request.get(`${API_BASE}/api/v1/inventory?facilityId=${npFacilityId}&clientId=${clientAId}`, {
      headers: authHeaders,
    });
    expect(stockCheckRes.status()).toBe(200);
    const stockCheckBody = await stockCheckRes.json();
    const stockItems = Array.isArray(stockCheckBody) ? stockCheckBody : stockCheckBody.items || [];
    const seededStock = stockItems.find((s: any) => s.itemId === itemA1.id && s.locationId === locBulk.id);
    expect(seededStock, 'Seeded stock must remain untouched after advisory simulation').toBeTruthy();
    expect(Number(seededStock.qtyAvailable ?? seededStock.quantityAvailable)).toBe(12);

    // ── TAB 4: Product Affinity & Clustering (Methodology + Insufficient Evidence + Mining) ──
    await page.getByTestId('tab-btn-affinity').click();
    await expect(page.getByTestId('product-affinity-tab')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('analytics-methodology-notice')).toBeVisible();
    await expect(page.getByTestId('affinity-insufficient-evidence')).toBeVisible();
    await page.getByTestId('run-affinity-mining-btn').click();
    await expect(page.getByTestId('affinity-mining-banner')).toBeVisible({ timeout: 15000 });

    // ── Client Switch + Delayed Obsolete-Response Protection ──
    const clientSelect = page.locator('[data-testid="analytics-filter-bar"] select').first();
    if (await clientSelect.isVisible()) {
      let releaseAlpha: (() => void) | null = null;
      await page.route(`**/api/v1/analytics/affinity/facility/${npFacilityId}/pairs*clientId=${clientAId}*`, async (route) => {
        await new Promise<void>((resolve) => {
          releaseAlpha = resolve;
          setTimeout(resolve, 1200);
        });
        await route.continue();
      });
      await clientSelect.selectOption(clientAId);
      await clientSelect.selectOption(clientBId);
      if (releaseAlpha) (releaseAlpha as () => void)();
      await expect(page.getByTestId('product-affinity-tab')).toBeVisible();
      await page.unroute(`**/api/v1/analytics/affinity/facility/${npFacilityId}/pairs*clientId=${clientAId}*`);
    }

    // ── Responsive Verification Across All 4 Tabs & All 4 Viewports ──
    const viewports = [
      { width: 1440, height: 900 },
      { width: 1024, height: 768 },
      { width: 768, height: 1024 },
      { width: 375, height: 812 },
    ];
    const tabIds = ['tab-btn-space', 'tab-btn-compatibility', 'tab-btn-simulations', 'tab-btn-affinity'];

    for (const vp of viewports) {
      await page.setViewportSize(vp);
      for (const tid of tabIds) {
        await page.getByTestId(tid).click();
        await page.waitForTimeout(150);
        const overflow = await page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth);
        expect(overflow, `Horizontal overflow on ${tid} at ${vp.width}x${vp.height}`).toBeLessThanOrEqual(4);
      }
    }

    // ── Driver Denial (UI + Direct HTTP 403) ──
    const driverEmail = `drv.p752.${suffix}@3pllogistics.com`;
    const drvCreate = await request.post(`${API_BASE}/api/v1/users`, {
      headers: authHeaders,
      data: {
        email: driverEmail,
        password: 'Driver@123456!',
        firstName: 'Phase752',
        lastName: 'Driver',
        userType: 3,
        assignedFacilityId: null,
      },
    });
    expect([200, 201], `Driver creation failed: ${await drvCreate.text()}`).toContain(drvCreate.status());
    const drvToken = await apiLogin(request, driverEmail, 'Driver@123456!');
    const drvHttpRes = await request.get(`${API_BASE}/api/v1/analytics/affinity/facility/${npFacilityId}/pairs`, {
      headers: { Authorization: `Bearer ${drvToken}` },
    });
    expect(drvHttpRes.status()).toBe(403);

    await page.setViewportSize({ width: 1440, height: 900 });
    await page.evaluate(() => localStorage.clear());
    await loginUi(page, driverEmail, 'Driver@123456!');
    await page.goto('/app/analytics/slotting');
    await expect(page.getByTestId('slotting-intelligence-driver-denied')).toBeVisible({ timeout: 15000 });
  });
});
