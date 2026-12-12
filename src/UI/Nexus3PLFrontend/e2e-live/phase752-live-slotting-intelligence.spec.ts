import { test, expect, type Page, type APIRequestContext } from '@playwright/test';
import { execFileSync } from 'node:child_process';
import { randomUUID } from 'node:crypto';

const API_BASE = process.env.LIVE_API_URL || 'http://127.0.0.1:5000';
const ADMIN_EMAIL = process.env.LIVE_ADMIN_EMAIL || 'admin@3pllogistics.com';
const ADMIN_PASSWORD = process.env.LIVE_ADMIN_PASSWORD || 'Admin123!';
const CLIENT_EMAIL = process.env.LIVE_CLIENT_EMAIL || 'client.admin@apexretail.com';
const CLIENT_PASSWORD = process.env.LIVE_CLIENT_PASSWORD || 'Client123!';

async function apiLogin(request: APIRequestContext, email: string, password: string): Promise<string> {
  const res = await request.post(`${API_BASE}/api/v1/auth/login`, {
    data: { email, password },
  });
  expect(res.ok(), `API login failed for ${email}: HTTP ${res.status()}`).toBe(true);
  const body = await res.json();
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

async function loginUi(page: Page, email: string, password: string) {
  await page.goto('/login');
  await page.locator('#login-email').fill(email);
  await page.locator('#login-password').fill(password);
  await page.locator('button[type="submit"]').click();
  await page.waitForURL('**/app/**', { timeout: 30000 });
}

function execSql(sql: string) {
  const connStr =
    process.env.ConnectionStrings__DefaultConnection ||
    'Host=127.0.0.1;Port=5432;Database=postgres;Username=postgres;Password=postgrespassword';
  const extract = (key: string, fallback: string) => {
    const m = connStr.match(new RegExp(`${key}=([^;]+)`, 'i'));
    return m ? m[1] : fallback;
  };
  execFileSync(
    'psql',
    [
      '-h', extract('Host', '127.0.0.1'),
      '-p', extract('Port', '5432'),
      '-U', extract('Username', 'postgres'),
      '-d', extract('Database', 'postgres'),
      '-v', 'ON_ERROR_STOP=1',
      '-c', sql,
    ],
    {
      env: { ...process.env, PGPASSWORD: extract('Password', 'postgrespassword') },
      stdio: 'pipe',
    },
  );
}

function seedStockAndAffinityOrders(opts: {
  facilityId: string;
  clientId: string;
  itemA1Id: string;
  itemA2Id: string;
  itemA3Id: string;
  bulkLocationId: string;
  suffix: string;
}) {
  const stockId = randomUUID();
  const orderSqlParts: string[] = [
    `INSERT INTO stock_on_hand (
      stock_id, client_id, facility_id, item_id, location_id,
      qty_available, qty_allocated, qty_reserved, qty_quarantined, qty_damaged, qty_on_hold, qty_qa_held, qty_qa_quarantined,
      received_at_utc, version, created_at
    ) VALUES (
      '${stockId}', '${opts.clientId}', '${opts.facilityId}', '${opts.itemA1Id}', '${opts.bulkLocationId}',
      12, 0, 0, 0, 0, 0, 0, 0,
      (NOW() AT TIME ZONE 'utc') - INTERVAL '15 days', 1, NOW() AT TIME ZONE 'utc'
    );`,
  ];

  // Seed 40 completed outbound orders:
  // 0..15 (16): A1+A2 | 16..19 (4): A1+A3 | 20..23 (4): A2+A3 | 24..39 (16): A3 only
  // => N=40, c(A1)=20, c(A2)=20, c(A1,A2)=16 => Supp=0.40, Conf=0.80, Lift=1.60x (>= 1.25 cluster lift), Chi2=14.4 (p=0.00015, BY-FDR significant!)
  for (let i = 0; i < 40; i++) {
    const ordId = randomUUID();
    orderSqlParts.push(
      `INSERT INTO outbound_orders (
        order_id, client_id, facility_id, order_number, order_type, status, delivery_status, priority, service_level, customer_name, order_date_utc, version, is_deleted, created_at
      ) VALUES (
        '${ordId}', '${opts.clientId}', '${opts.facilityId}', 'ORD-752-${opts.suffix}-${i}', 'B2BSalesOrder', 'Completed', 'Delivered', 1, 'StandardGround', 'Kathmandu Retail Buyer',
        (NOW() AT TIME ZONE 'utc') - INTERVAL '5 days', 1, FALSE, NOW() AT TIME ZONE 'utc'
      );`,
    );
    if (i < 16) {
      orderSqlParts.push(
        `INSERT INTO outbound_order_lines (
          line_id, order_id, item_id, line_number, quantity_ordered, quantity_allocated, quantity_shipped, status, version, is_deleted
        ) VALUES
          ('${randomUUID()}', '${ordId}', '${opts.itemA1Id}', 1, 2, 2, 2, 'Completed', 1, FALSE),
          ('${randomUUID()}', '${ordId}', '${opts.itemA2Id}', 2, 2, 2, 2, 'Completed', 1, FALSE);`,
      );
    } else if (i < 20) {
      orderSqlParts.push(
        `INSERT INTO outbound_order_lines (
          line_id, order_id, item_id, line_number, quantity_ordered, quantity_allocated, quantity_shipped, status, version, is_deleted
        ) VALUES
          ('${randomUUID()}', '${ordId}', '${opts.itemA1Id}', 1, 1, 1, 1, 'Completed', 1, FALSE),
          ('${randomUUID()}', '${ordId}', '${opts.itemA3Id}', 2, 1, 1, 1, 'Completed', 1, FALSE);`,
      );
    } else if (i < 24) {
      orderSqlParts.push(
        `INSERT INTO outbound_order_lines (
          line_id, order_id, item_id, line_number, quantity_ordered, quantity_allocated, quantity_shipped, status, version, is_deleted
        ) VALUES
          ('${randomUUID()}', '${ordId}', '${opts.itemA2Id}', 1, 1, 1, 1, 'Completed', 1, FALSE),
          ('${randomUUID()}', '${ordId}', '${opts.itemA3Id}', 2, 1, 1, 1, 'Completed', 1, FALSE);`,
      );
    } else {
      orderSqlParts.push(
        `INSERT INTO outbound_order_lines (
          line_id, order_id, item_id, line_number, quantity_ordered, quantity_allocated, quantity_shipped, status, version, is_deleted
        ) VALUES
          ('${randomUUID()}', '${ordId}', '${opts.itemA3Id}', 1, 1, 1, 1, 'Completed', 1, FALSE);`,
      );
    }
  }

  execSql(orderSqlParts.join('\n'));
}

test.describe('Phase 7.5.2 — Live Space Utilization, Slotting Optimization & Product Affinity E2E', () => {
  test.setTimeout(240000);

  test('executes full multi-country Nepal/US Space, 2D Packing, Advisory Simulation, Product Affinity, RBAC & responsive checks', async ({
    page,
    request,
  }) => {
    const suffix = Date.now().toString().slice(-6);
    const adminToken = await apiLogin(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const baseHeaders = { Authorization: `Bearer ${adminToken}`, 'Content-Type': 'application/json' };

    // 1. Provision deterministic Nepal (NP / NPR / Asia/Kathmandu) facility and locate seeded US facility (FAC-ORD1)
    const npFacility = await apiPostJson(request, '/api/v1/facilities', baseHeaders, {
      facilityCode: `FAC-KTM752-${suffix}`,
      name: `Kathmandu Slotting Hub ${suffix}`,
      countryCode: 'NP',
      defaultCurrencyCode: 'NPR',
      timezone: 'Asia/Kathmandu',
      addressLine1: 'Ring Road Logistics Park',
      city: 'Kathmandu',
      stateOrProvince: 'Bagmati',
      postalCode: '44600',
    });
    const npFacilityId: string = npFacility.id;
    expect(npFacilityId).toBeTruthy();

    const facResp = await request.get(`${API_BASE}/api/v1/facilities?pageSize=100`, { headers: baseHeaders });
    expect(facResp.ok()).toBe(true);
    const facPayload = await facResp.json();
    const facilities: Array<{ id: string; facilityCode: string }> =
      Array.isArray(facPayload) ? facPayload : facPayload.items ?? facPayload.data ?? [];
    const usFacility = facilities.find((f) => f.facilityCode === 'FAC-ORD1');
    expect(usFacility, 'Seeded US facility FAC-ORD1 must exist').toBeTruthy();
    const usFacilityId = usFacility!.id;

    const npHeaders = { ...baseHeaders, 'X-Facility-Id': npFacilityId };

    // 2. Provision zones & dimensioned locations (PickFace golden zone + Bulk reserve)
    const zPick = await apiPostJson(request, '/api/v1/warehouse-zones', npHeaders, {
      facilityId: npFacilityId,
      zoneCode: `ZP-${suffix}`,
      name: 'Pick Face Zone',
      zoneType: 1,
    });
    const zBulk = await apiPostJson(request, '/api/v1/warehouse-zones', npHeaders, {
      facilityId: npFacilityId,
      zoneCode: `ZB-${suffix}`,
      name: 'Bulk Reserve Zone',
      zoneType: 2,
    });

    await apiPostJson(request, '/api/v1/locations', npHeaders, {
      facilityId: npFacilityId,
      zoneId: zPick.id,
      locationCode: `PK-752-${suffix}`,
      locationName: `PK-752-${suffix}`,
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
      isStorable: true,
      isPickable: true,
      isReceiving: false,
    });

    const locBulk = await apiPostJson(request, '/api/v1/locations', npHeaders, {
      facilityId: npFacilityId,
      zoneId: zBulk.id,
      locationCode: `BK-752-${suffix}`,
      locationName: `BK-752-${suffix}`,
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
      isStorable: true,
      isPickable: true,
      isReceiving: false,
    });

    // 3. Provision two active Nepal clients with facility access
    const clientA = await apiPostJson(request, '/api/v1/clients', npHeaders, {
      accountCode: `NPA752${suffix}`,
      companyName: `Nepal Alpha Slotting ${suffix}`,
      currency: 'NPR',
    });
    const clientAId: string = clientA.id;
    await apiPostJson(request, `/api/v1/clients/${clientAId}/facilities`, npHeaders, {
      clientId: clientAId,
      facilityId: npFacilityId,
    });

    const clientB = await apiPostJson(request, '/api/v1/clients', npHeaders, {
      accountCode: `NPB752${suffix}`,
      companyName: `Nepal Beta Slotting ${suffix}`,
      currency: 'NPR',
    });
    const clientBId: string = clientB.id;
    await apiPostJson(request, `/api/v1/clients/${clientBId}/facilities`, npHeaders, {
      clientId: clientBId,
      facilityId: npFacilityId,
    });

    // 4. Create dimensioned Class A SKUs for Client A + seed StockOnHand & 32 co-occurring orders
    const itemA1 = await apiPostJson(request, '/api/v1/items', npHeaders, {
      clientId: clientAId,
      sku: `SKU-NP-TEA-${suffix}`,
      description: 'Himalayan Orthodox Tea',
      baseUomCode: 'EA',
      unitPrice: 1200,
      unitPriceCurrencyCode: 'NPR',
      lengthCm: 30,
      widthCm: 20,
      heightCm: 20,
      weightKg: 2,
      storageTempClass: 1,
      hazardClassification: 0,
      abcVelocity: 1,
    });

    const itemA2 = await apiPostJson(request, '/api/v1/items', npHeaders, {
      clientId: clientAId,
      sku: `SKU-NP-SUG-${suffix}`,
      description: 'Organic Cane Sugar',
      baseUomCode: 'EA',
      unitPrice: 800,
      unitPriceCurrencyCode: 'NPR',
      lengthCm: 25,
      widthCm: 20,
      heightCm: 20,
      weightKg: 1.5,
      storageTempClass: 1,
      hazardClassification: 0,
      abcVelocity: 1,
    });

    const itemA3 = await apiPostJson(request, '/api/v1/items', npHeaders, {
      clientId: clientAId,
      sku: `SKU-NP-BOX-${suffix}`,
      description: 'Standard Shipping Carton',
      baseUomCode: 'EA',
      unitPrice: 150,
      unitPriceCurrencyCode: 'NPR',
      lengthCm: 35,
      widthCm: 25,
      heightCm: 20,
      weightKg: 0.8,
      storageTempClass: 1,
      hazardClassification: 0,
      abcVelocity: 2,
    });

    seedStockAndAffinityOrders({
      facilityId: npFacilityId,
      clientId: clientAId,
      itemA1Id: itemA1.id,
      itemA2Id: itemA2.id,
      itemA3Id: itemA3.id,
      bulkLocationId: locBulk.id,
      suffix,
    });

    // 5. Create NPR Slotting Policy for Nepal facility
    await apiPostJson(request, '/api/v1/analytics/slotting/policies', npHeaders, {
      name: `Nepal NPR Slotting Policy ${suffix}`,
      facilityId: npFacilityId,
      clientId: clientAId,
      currencyCode: 'NPR',
      laborHourlyRateUsd: 450,
      minLaborSavingsUsd: 50,
      targetClassAPickFace: true,
    });

    // 6. Login as Admin in live browser & navigate to Space, Slotting & Affinity
    await loginUi(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await page.goto('/app/analytics/slotting');
    await expect(page.getByTestId('slotting-intelligence-page')).toBeVisible({ timeout: 20000 });

    // Switch active facility selector in header to Kathmandu Slotting Hub
    const facilitySelect = page.locator('header select').first();
    await expect(facilitySelect).toBeVisible({ timeout: 10000 });
    await facilitySelect.selectOption({ value: npFacilityId });

    // ── TAB 1: Space Utilization & Capacity (Error/Retry + Live Refresh + Zone & Location Drill-Down) ──
    await expect(page.getByTestId('space-utilization-tab')).toBeVisible({ timeout: 15000 });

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

    // Verify advisory-only stock integrity directly via SQL (StockOnHand untouched)
    const qtyCheck = execFileSync(
      'psql',
      [
        '-h', '127.0.0.1', '-p', '5432', '-U', 'postgres', '-d', 'postgres', '-t', '-A',
        '-c', `SELECT qty_available FROM stock_on_hand WHERE facility_id='${npFacilityId}' AND item_id='${itemA1.id}' AND location_id='${locBulk.id}';`,
      ],
      { env: { ...process.env, PGPASSWORD: 'postgrespassword' } },
    ).toString().trim();
    expect(Number(qtyCheck)).toBe(12);

    // ── TAB 4: Product Affinity & Clustering (Methodology + Live Mining + Populated Pairs & Clusters) ──
    await page.getByTestId('tab-btn-affinity').click();
    await expect(page.getByTestId('product-affinity-tab')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('analytics-methodology-notice')).toBeVisible();
    await expect(page.getByTestId('affinity-insufficient-evidence')).toBeVisible();
    await page.getByTestId('run-affinity-mining-btn').click();
    await expect(page.getByTestId('affinity-mining-banner')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('affinity-pairs-table')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('affinity-cluster-svg-container')).toBeVisible({ timeout: 10000 });
    await expect(page.getByTestId('affinity-clusters-table')).toBeVisible({ timeout: 10000 });

    // ── Client Switch + Delayed Obsolete-Response Protection ──
    const clientSelect = page.locator('[data-testid="analytics-filter-bar"] select').first();
    await expect(clientSelect).toBeVisible();
    let releaseAlpha: (() => void) | null = null;
    await page.route(`**/api/v1/analytics/affinity/facility/${npFacilityId}/pairs*clientId=${clientAId}*`, async (route) => {
      await new Promise<void>((resolve) => {
        releaseAlpha = resolve;
        setTimeout(resolve, 1000);
      });
      await route.continue();
    });
    await clientSelect.selectOption(clientAId);
    await clientSelect.selectOption(clientBId);
    if (releaseAlpha) (releaseAlpha as () => void)();
    await expect(page.getByTestId('affinity-insufficient-evidence')).toBeVisible({ timeout: 10000 });
    await page.unroute(`**/api/v1/analytics/affinity/facility/${npFacilityId}/pairs*clientId=${clientAId}*`);

    // ── Facility Switch: Nepal (NPR) -> US (USD) ──
    await facilitySelect.selectOption({ value: usFacilityId });
    await expect(page.getByTestId('product-affinity-tab')).toBeVisible({ timeout: 15000 });
    await facilitySelect.selectOption({ value: npFacilityId });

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

    // ── Client Unauthorized Mutation Rejection (Direct HTTP 403) ──
    const clientToken = await apiLogin(request, CLIENT_EMAIL, CLIENT_PASSWORD);
    const cliMutRes = await request.post(`${API_BASE}/api/v1/analytics/affinity/facility/${npFacilityId}/mine`, {
      headers: { Authorization: `Bearer ${clientToken}` },
      data: {},
    });
    expect(cliMutRes.status()).toBe(403);

    // ── Driver Denial (UI + Direct HTTP 403) ──
    const driverEmail = `drv.p752.${suffix}@3pllogistics.com`;
    await apiPostJson(request, '/api/v1/users', baseHeaders, {
      email: driverEmail,
      password: 'Driver@123456!',
      firstName: 'Phase752',
      lastName: 'Driver',
      userType: 3,
      assignedFacilityId: null,
    });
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
