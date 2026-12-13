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

function execSql(sql: string): string {
  const connStr =
    process.env.ConnectionStrings__DefaultConnection ||
    'Host=127.0.0.1;Port=5432;Database=postgres;Username=postgres;Password=postgrespassword';
  const extract = (key: string, fallback: string) => {
    const m = connStr.match(new RegExp(`${key}=([^;]+)`, 'i'));
    return m ? m[1] : fallback;
  };
  return execFileSync(
    'psql',
    [
      '-h', extract('Host', '127.0.0.1'),
      '-p', extract('Port', '5432'),
      '-U', extract('Username', 'postgres'),
      '-d', extract('Database', 'postgres'),
      '-v', 'ON_ERROR_STOP=1',
      '-t', '-A',
      '-c', sql,
    ],
    {
      env: { ...process.env, PGPASSWORD: extract('Password', 'postgrespassword') },
      stdio: 'pipe',
    },
  ).toString().trim();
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
  const orderSqlParts: string[] = [
    `INSERT INTO stock_on_hand (
      stock_id, client_id, facility_id, item_id, location_id,
      qty_available, qty_allocated, qty_reserved, qty_quarantined, qty_damaged, qty_on_hold, qty_qa_held, qty_qa_quarantined,
      received_at_utc, version, created_at
    ) VALUES
      ('${randomUUID()}', '${opts.clientId}', '${opts.facilityId}', '${opts.itemA1Id}', '${opts.bulkLocationId}',
       12, 0, 0, 0, 0, 0, 0, 0, (NOW() AT TIME ZONE 'utc') - INTERVAL '15 days', 1, NOW() AT TIME ZONE 'utc'),
      ('${randomUUID()}', '${opts.clientId}', '${opts.facilityId}', '${opts.itemA2Id}', '${opts.bulkLocationId}',
       10, 0, 0, 0, 0, 0, 0, 0, (NOW() AT TIME ZONE 'utc') - INTERVAL '15 days', 1, NOW() AT TIME ZONE 'utc');`,
  ];

  // Exact 40-order deterministic fixture:
  // 0..15 (16): A1+A2 | 16..19 (4): A1+A3 | 20..23 (4): A2+A3 | 24..39 (16): A3 only
  // => N=40, c(A1)=20, c(A2)=20, c(A1,A2)=16
  // => Support=0.40, Conf(A1->A2)=0.80, Conf(A2->A1)=0.80, Kulczynski=0.80, Lift=1.60x, Chi2=14.4 (BY-FDR significant!)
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

test.describe('Phase 7.5.2 — Live Space Utilization, Slotting Optimization & Product Affinity E2E (P752-F07)', () => {
  test.setTimeout(300000);

  test('executes full multi-country Nepal/US Space, 2D Packing, Advisory Simulation Lifecycle, Product Affinity, RBAC & responsive checks', async ({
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
    const usHeaders = { ...baseHeaders, 'X-Facility-Id': usFacilityId };

    // 2. Provision Nepal zones & dimensioned locations (2 PickFace golden zones + Bulk reserve)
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

    const locPick1 = await apiPostJson(request, '/api/v1/locations', npHeaders, {
      facilityId: npFacilityId,
      zoneId: zPick.id,
      locationCode: `PK1-752-${suffix}`,
      locationName: `PK1-752-${suffix}`,
      barcode: `PK1-752-${suffix}`,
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

    await apiPostJson(request, '/api/v1/locations', npHeaders, {
      facilityId: npFacilityId,
      zoneId: zPick.id,
      locationCode: `PK2-752-${suffix}`,
      locationName: `PK2-752-${suffix}`,
      barcode: `PK2-752-${suffix}`,
      locationType: 6,
      aisleCode: 'A1',
      rackCode: 'R2',
      shelfLevel: 1,
      binNumber: 2,
      xCoord: 4,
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

    // 4. Create dimensioned, oversized, and dimensionless SKUs for Nepal Client A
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

    const itemOversized = await apiPostJson(request, '/api/v1/items', npHeaders, {
      clientId: clientAId,
      sku: `SKU-NP-OVER-${suffix}`,
      description: 'Oversized Industrial Crate',
      baseUomCode: 'EA',
      unitPrice: 4000,
      unitPriceCurrencyCode: 'NPR',
      lengthCm: 200,
      widthCm: 100,
      heightCm: 180,
      weightKg: 40,
      storageTempClass: 1,
      hazardClassification: 0,
      abcVelocity: 2,
    });

    const itemNoDims = await apiPostJson(request, '/api/v1/items', npHeaders, {
      clientId: clientAId,
      sku: `SKU-NP-NODIM-${suffix}`,
      description: 'Unmeasured Sample SKU',
      baseUomCode: 'EA',
      unitPrice: 500,
      unitPriceCurrencyCode: 'NPR',
      lengthCm: 0,
      widthCm: 0,
      heightCm: 0,
      weightKg: 1,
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

    // 5. Create complete explicit NPR Slotting Policy for Nepal facility (P752-F02-R01 requires all economic inputs)
    await apiPostJson(request, '/api/v1/analytics/slotting/policies', npHeaders, {
      name: `Nepal NPR Slotting Policy ${suffix}`,
      facilityId: npFacilityId,
      clientId: clientAId,
      currencyCode: 'NPR',
      laborHourlyRateUsd: 450,
      minLaborSavingsUsd: 50,
      handlingCostPerUnitUsd: 15,
      heavyHandlingSurchargePerTierUsd: 100,
      baseDisruptionCostUsd: 250,
      goldenZoneOpportunityGainUsd: 500,
      targetMonthlySavingsUsd: 5000,
      maxAcceptableRelocationCostUsd: 10000,
      maxAcceptableDisruptionCostUsd: 3000,
      amortizationMonths: 3,
      targetClassAPickFace: true,
    });

    // 6. Provision populated US / USD fixtures on FAC-ORD1 for multi-country switching & USD economic verification
    const usClient = await apiPostJson(request, '/api/v1/clients', usHeaders, {
      accountCode: `US752${suffix}`,
      companyName: `US Midwest Slotting ${suffix}`,
      currency: 'USD',
    });
    const usClientId: string = usClient.id;
    await apiPostJson(request, `/api/v1/clients/${usClientId}/facilities`, usHeaders, {
      clientId: usClientId,
      facilityId: usFacilityId,
    });

    const usZonePick = await apiPostJson(request, '/api/v1/warehouse-zones', usHeaders, {
      facilityId: usFacilityId,
      zoneCode: `USZP-${suffix}`,
      name: 'US Pick Face Zone',
      zoneType: 1,
    });
    const usZoneBulk = await apiPostJson(request, '/api/v1/warehouse-zones', usHeaders, {
      facilityId: usFacilityId,
      zoneCode: `USZB-${suffix}`,
      name: 'US Bulk Reserve Zone',
      zoneType: 2,
    });
    await apiPostJson(request, '/api/v1/locations', usHeaders, {
      facilityId: usFacilityId,
      zoneId: usZonePick.id,
      locationCode: `US-PK-${suffix}`,
      locationName: `US-PK-${suffix}`,
      barcode: `US-PK-${suffix}`,
      locationType: 6,
      aisleCode: 'U1',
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
    const usLocBulk = await apiPostJson(request, '/api/v1/locations', usHeaders, {
      facilityId: usFacilityId,
      zoneId: usZoneBulk.id,
      locationCode: `US-BK-${suffix}`,
      locationName: `US-BK-${suffix}`,
      barcode: `US-BK-${suffix}`,
      locationType: 9,
      aisleCode: 'U5',
      rackCode: 'R5',
      shelfLevel: 4,
      binNumber: 1,
      xCoord: 50,
      yCoord: 30,
      zCoord: 3.5,
      lengthCm: 120,
      widthCm: 80,
      heightCm: 150,
      maxWeightKg: 800,
      isStorable: true,
      isPickable: true,
      isReceiving: false,
    });
    const usItem = await apiPostJson(request, '/api/v1/items', usHeaders, {
      clientId: usClientId,
      sku: `SKU-US-FAST-${suffix}`,
      description: 'US High Velocity Electronic Kit',
      baseUomCode: 'EA',
      unitPrice: 120,
      unitPriceCurrencyCode: 'USD',
      lengthCm: 30,
      widthCm: 20,
      heightCm: 20,
      weightKg: 2,
      storageTempClass: 1,
      hazardClassification: 0,
      abcVelocity: 1,
    });
    execSql(`INSERT INTO stock_on_hand (
      stock_id, client_id, facility_id, item_id, location_id,
      qty_available, qty_allocated, qty_reserved, qty_quarantined, qty_damaged, qty_on_hold, qty_qa_held, qty_qa_quarantined,
      received_at_utc, version, created_at
    ) VALUES (
      '${randomUUID()}', '${usClientId}', '${usFacilityId}', '${usItem.id}', '${usLocBulk.id}',
      15, 0, 0, 0, 0, 0, 0, 0, (NOW() AT TIME ZONE 'utc') - INTERVAL '10 days', 1, NOW() AT TIME ZONE 'utc'
    );`);
    await apiPostJson(request, '/api/v1/analytics/slotting/policies', usHeaders, {
      name: `US USD Slotting Policy ${suffix}`,
      facilityId: usFacilityId,
      clientId: usClientId,
      currencyCode: 'USD',
      laborHourlyRateUsd: 30,
      minLaborSavingsUsd: 5,
      handlingCostPerUnitUsd: 0.10,
      heavyHandlingSurchargePerTierUsd: 5,
      baseDisruptionCostUsd: 15,
      goldenZoneOpportunityGainUsd: 8.5,
      targetMonthlySavingsUsd: 50,
      maxAcceptableRelocationCostUsd: 100,
      maxAcceptableDisruptionCostUsd: 30,
      amortizationMonths: 3,
      targetClassAPickFace: true,
    });

    // 7. Verify 2D geometric packing fit, oversized rejection, and missing-dimension unavailable via live backend API
    const packFitResp = await request.get(
      `${API_BASE}/api/v1/analytics/slotting/geometric-packing?skuId=${itemA1.id}&locationId=${locPick1.id}&quantity=4`,
      { headers: npHeaders },
    );
    expect(packFitResp.ok()).toBe(true);
    const packFitBody = await packFitResp.json();
    expect(packFitBody.isGeometryAvailable).toBe(true);
    expect(packFitBody.canFit).toBe(true);

    const packRejResp = await request.get(
      `${API_BASE}/api/v1/analytics/slotting/geometric-packing?skuId=${itemOversized.id}&locationId=${locPick1.id}&quantity=1`,
      { headers: npHeaders },
    );
    expect(packRejResp.ok()).toBe(true);
    const packRejBody = await packRejResp.json();
    expect(packRejBody.isGeometryAvailable).toBe(true);
    expect(packRejBody.canFit).toBe(false);
    expect(packRejBody.rejectionReason).toBeTruthy();

    const packUnavailResp = await request.get(
      `${API_BASE}/api/v1/analytics/slotting/geometric-packing?skuId=${itemNoDims.id}&locationId=${locPick1.id}&quantity=1`,
      { headers: npHeaders },
    );
    expect(packUnavailResp.ok()).toBe(true);
    const packUnavailBody = await packUnavailResp.json();
    expect(packUnavailBody.isGeometryAvailable).toBe(false);
    expect(packUnavailBody.canFit).toBe(false);
    expect(packUnavailBody.unavailableReason).toContain('Item LengthCm');

    // 8. Login as Admin in live browser & navigate to Space, Slotting & Affinity
    await loginUi(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await page.goto('/app/analytics/slotting');
    await expect(page.getByTestId('slotting-intelligence-page')).toBeVisible({ timeout: 20000 });

    const facilitySelect = page.locator('header select').first();
    await expect(facilitySelect).toBeVisible({ timeout: 10000 });
    await facilitySelect.selectOption({ value: npFacilityId });

    // ── TAB 1: Space Utilization & Capacity (Error/Retry + Live Refresh + Zone & Location Measurements) ──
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
    const [spaceRefreshResp] = await Promise.all([
      page.waitForResponse((r) => r.url().includes(`/api/v1/analytics/space-utilization/facility/${npFacilityId}/refresh`) && r.request().method() === 'POST'),
      page.getByTestId('refresh-space-snapshots-btn').click(),
    ]);
    expect(spaceRefreshResp.status()).toBe(200);
    const spaceRefreshJson = await spaceRefreshResp.json();
    expect(spaceRefreshJson.locationsProcessed).toBe(3);
    expect(spaceRefreshJson.facilityTimezone).toBe('Asia/Kathmandu');

    await expect(page.getByTestId('space-refresh-banner')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('space-zones-table')).toBeVisible({ timeout: 10000 });
    await page.getByTestId(`location-inspect-btn-BK-752-${suffix}`).click();
    await expect(page.getByTestId('space-location-detail-panel')).toBeVisible();
    await expect(page.getByTestId('space-location-detail-panel')).toContainText(`BK-752-${suffix}`);

    // ── TAB 2: Slotting Analysis & 2D Geometric Packing ──
    await page.getByTestId('tab-btn-compatibility').click();
    await expect(page.getByTestId('slotting-compatibility-tab')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('active-slotting-policy-summary')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('slotting-sku-profiles-table')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('geometric-packing-svg-container')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('geometric-packing-result-badge')).toBeVisible();

    // ── TAB 3: Optimization Simulation (Nepal/NPR) + Detail Inspection + Submit + Approve/Reject + Cancel + StockOnHand Integrity ──
    await page.getByTestId('tab-btn-simulations').click();
    await expect(page.getByTestId('slotting-simulations-tab')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('advisory-notice-banner')).toBeVisible();

    // Select Client A so Nepal NPR policy applies directly
    const clientSelectTab3 = page.locator('[data-testid="analytics-filter-bar"] select').first();
    await clientSelectTab3.selectOption(clientAId);
    await expect(page.getByTestId('run-slotting-simulation-btn')).toBeVisible({ timeout: 10000 });

    const [npSimResp] = await Promise.all([
      page.waitForResponse((r) => r.url().includes('/api/v1/analytics/slotting/relocations/prioritize') && r.request().method() === 'POST'),
      page.getByTestId('run-slotting-simulation-btn').click(),
    ]);
    expect(npSimResp.status()).toBe(200);
    const npSimJson = await npSimResp.json();
    expect(npSimJson.currencyCode).toBe('NPR');
    expect(npSimJson.economicEvaluationStatus).toBe('Evaluated');
    expect(npSimJson.ledgerMutationsOccurred).toBe(0);
    expect(npSimJson.physicalInventoryTransfersTriggered).toBe(0);
    expect(npSimJson.prioritizedRecommendations.length).toBeGreaterThanOrEqual(2);

    const npBatchId: string = npSimJson.batchId;
    const rec1Id: string = npSimJson.prioritizedRecommendations[0].recommendationId;
    const rec2Id: string = npSimJson.prioritizedRecommendations[1].recommendationId;

    await expect(page.getByTestId('slotting-action-banner')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('slotting-action-banner')).toContainText('0 ledger mutations');

    // Inspect recommendation detail in UI
    const inspectRecBtn = page.getByRole('button', { name: /inspect/i }).first();
    await expect(inspectRecBtn).toBeVisible({ timeout: 10000 });
    await inspectRecBtn.click();
    await expect(page.getByTestId('recommendation-detail-inspector')).toBeVisible({ timeout: 10000 });
    await expect(page.getByTestId('recommendation-detail-inspector')).toContainText('NPR');

    // Submit batch for review + Approve rec1 & Reject rec2 via live backend API (and verify zero mutations)
    const submitRes = await apiPostJson(request, `/api/v1/analytics/slotting/batches/${npBatchId}/submit-review`, npHeaders, {});
    expect(submitRes).toBeTruthy();

    const approveRejectRes = await apiPostJson(request, `/api/v1/analytics/slotting/batches/${npBatchId}/approve-plan`, npHeaders, {
      batchId: npBatchId,
      approvedRecommendationIds: [rec1Id],
      rejectedRecommendationIds: [rec2Id],
      rejectionReasonsByRecommendationId: { [rec2Id]: 'Deferred to next wave' },
      approvalNotes: 'Phase 7.5.2 E2E lifecycle verification',
    });
    expect(approveRejectRes.approvedCount).toBe(1);
    expect(approveRejectRes.rejectedCount).toBe(1);
    expect(approveRejectRes.ledgerMutationsOccurred).toBe(0);
    expect(approveRejectRes.physicalInventoryTransfersTriggered).toBe(0);

    // Separate eligible batch cancellation + invalid cancelled-batch approval rejection
    const batch2 = await apiPostJson(request, '/api/v1/analytics/slotting/relocations/prioritize', npHeaders, {
      facilityId: npFacilityId,
      clientId: clientAId,
      shiftType: 'Standard',
      maxMoves: 5,
    });
    expect(batch2.batchId).toBeTruthy();
    await apiPostJson(request, `/api/v1/analytics/slotting/batches/${batch2.batchId}/cancel`, npHeaders, {
      reason: 'E2E cancellation verification',
    });
    const invalidApproveResp = await request.post(`${API_BASE}/api/v1/analytics/slotting/batches/${batch2.batchId}/approve-plan`, {
      headers: npHeaders,
      data: {
        batchId: batch2.batchId,
        approvedRecommendationIds: [batch2.prioritizedRecommendations[0].recommendationId],
        rejectedRecommendationIds: [],
      },
    });
    expect(invalidApproveResp.ok(), 'Approving a cancelled batch must be rejected').toBe(false);

    // Verify advisory-only StockOnHand integrity directly in PostgreSQL after simulation + submit + approve/reject + cancel
    const qtyCheck = execSql(
      `SELECT qty_available FROM stock_on_hand WHERE facility_id='${npFacilityId}' AND item_id='${itemA1.id}' AND location_id='${locBulk.id}';`,
    );
    expect(Number(qtyCheck)).toBe(12);

    // ── Multi-Country Facility Switch: Nepal (NPR) -> US (USD) with actual US/USD economic assertions ──
    await facilitySelect.selectOption({ value: usFacilityId });
    await expect(page.getByTestId('slotting-simulations-tab')).toBeVisible({ timeout: 15000 });
    const usClientSelect = page.locator('[data-testid="analytics-filter-bar"] select').first();
    await expect(usClientSelect).toBeVisible({ timeout: 10000 });
    await usClientSelect.selectOption(usClientId);

    const [usSimResp] = await Promise.all([
      page.waitForResponse((r) => r.url().includes('/api/v1/analytics/slotting/relocations/prioritize') && r.request().method() === 'POST'),
      page.getByTestId('run-slotting-simulation-btn').click(),
    ]);
    expect(usSimResp.status()).toBe(200);
    const usSimJson = await usSimResp.json();
    expect(usSimJson.currencyCode).toBe('USD');
    expect(usSimJson.economicEvaluationStatus).toBe('Evaluated');
    expect(usSimJson.prioritizedRecommendations.length).toBeGreaterThanOrEqual(1);
    expect(usSimJson.prioritizedRecommendations[0].itemSku).toBe(`SKU-US-FAST-${suffix}`);
    await expect(page.getByTestId('slotting-simulations-tab')).toContainText('USD');

    // Switch back to Nepal facility
    await facilitySelect.selectOption({ value: npFacilityId });

    // ── TAB 4: Product Affinity & Clustering (Exact Math, Clusters, Insufficient-Evidence Stale, Synchronized Obsolete-Response Protection) ──
    await page.getByTestId('tab-btn-affinity').click();
    await expect(page.getByTestId('product-affinity-tab')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('analytics-methodology-notice')).toBeVisible();
    await expect(page.getByTestId('affinity-insufficient-evidence')).toBeVisible();

    const [mineResp] = await Promise.all([
      page.waitForResponse((r) => r.url().includes(`/api/v1/analytics/affinity/facility/${npFacilityId}/mine`) && r.request().method() === 'POST'),
      page.getByTestId('run-affinity-mining-btn').click(),
    ]);
    expect(mineResp.status()).toBe(200);
    const mineJson = await mineResp.json();
    expect(mineJson.sampleSizeSufficient).toBe(true);
    expect(mineJson.significantPairs.length).toBeGreaterThanOrEqual(1);

    // Exact statistical assertions from 40-order deterministic fixture: Support=0.40, Conf=0.80, Kulc=0.80, Lift=1.60
    const teaSugarPair = mineJson.significantPairs.find(
      (p: { itemASku: string; itemBSku: string }) =>
        (p.itemASku === `SKU-NP-TEA-${suffix}` && p.itemBSku === `SKU-NP-SUG-${suffix}`) ||
        (p.itemASku === `SKU-NP-SUG-${suffix}` && p.itemBSku === `SKU-NP-TEA-${suffix}`),
    );
    expect(teaSugarPair, 'Deterministic Tea-Sugar significant pair must exist').toBeTruthy();
    expect(Number(teaSugarPair.support.toFixed(2))).toBe(0.4);
    expect(Number(teaSugarPair.confidenceAtoB.toFixed(2))).toBe(0.8);
    expect(Number(teaSugarPair.confidenceBtoA.toFixed(2))).toBe(0.8);
    expect(Number(teaSugarPair.kulczynskiMeasure.toFixed(2))).toBe(0.8);
    expect(Number(teaSugarPair.lift.toFixed(2))).toBe(1.6);
    expect(mineJson.clusters.length).toBeGreaterThanOrEqual(1);

    await expect(page.getByTestId('affinity-mining-banner')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('affinity-pairs-table')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('affinity-pairs-table')).toContainText(`SKU-NP-TEA-${suffix}`);
    await expect(page.getByTestId('affinity-cluster-svg-container')).toBeVisible({ timeout: 10000 });
    await expect(page.getByTestId('affinity-clusters-table')).toBeVisible({ timeout: 10000 });

    // Insufficient-evidence recalculation preserves historical pairs/clusters as stale & surfaces affinity-stale-banner
    const insuffRecalc = await apiPostJson(request, `/api/v1/analytics/affinity/facility/${npFacilityId}/mine`, npHeaders, {
      clientId: clientAId,
      minOrderCount: 100,
    });
    expect(insuffRecalc.sampleSizeSufficient).toBe(false);
    await page.getByTestId('slotting-global-refresh-btn').click();
    await expect(page.getByTestId('affinity-stale-banner')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('affinity-pairs-table')).toContainText(`SKU-NP-TEA-${suffix}`);

    // ── Mandatory Synchronized Delayed Obsolete-Response Protection ──
    const clientSelect = page.locator('[data-testid="analytics-filter-bar"] select').first();
    await expect(clientSelect).toBeVisible();
    let markObsoleteIntercepted!: () => void;
    const obsoleteInterceptedPromise = new Promise<void>((resolve) => {
      markObsoleteIntercepted = resolve;
    });
    let releaseObsolete!: () => void;
    const releaseObsoletePromise = new Promise<void>((resolve) => {
      releaseObsolete = resolve;
    });

    await page.route(`**/api/v1/analytics/affinity/facility/${npFacilityId}/pairs*clientId=${clientAId}*`, async (route) => {
      markObsoleteIntercepted();
      await releaseObsoletePromise;
      await route.continue();
    });

    await clientSelect.selectOption(clientAId);
    // Wait until the obsolete request is ACTUALLY intercepted before switching scope
    await obsoleteInterceptedPromise;
    await clientSelect.selectOption(clientBId);
    await expect(page.getByTestId('affinity-insufficient-evidence')).toBeVisible({ timeout: 10000 });

    // Now release the delayed obsolete Client A response and prove it CANNOT repopulate Client B's view
    releaseObsolete();
    await page.waitForTimeout(400);
    await expect(page.getByTestId('affinity-insufficient-evidence')).toBeVisible();
    await expect(page.getByTestId('product-affinity-tab')).not.toContainText(`SKU-NP-TEA-${suffix}`);
    await page.unroute(`**/api/v1/analytics/affinity/facility/${npFacilityId}/pairs*clientId=${clientAId}*`);

    // ── Responsive Verification Across All 4 Tabs & All 4 Viewports (Loaded Content + Usable Controls + Zero Overflow) ──
    const viewports = [
      { width: 1440, height: 900 },
      { width: 1024, height: 768 },
      { width: 768, height: 1024 },
      { width: 375, height: 812 },
    ];
    const tabChecks: Array<{ btn: string; content: string }> = [
      { btn: 'tab-btn-space', content: 'space-utilization-tab' },
      { btn: 'tab-btn-compatibility', content: 'slotting-compatibility-tab' },
      { btn: 'tab-btn-simulations', content: 'slotting-simulations-tab' },
      { btn: 'tab-btn-affinity', content: 'product-affinity-tab' },
    ];

    for (const vp of viewports) {
      await page.setViewportSize(vp);
      for (const tc of tabChecks) {
        const tabBtn = page.getByTestId(tc.btn);
        await expect(tabBtn).toBeVisible();
        await tabBtn.click();
        await expect(page.getByTestId(tc.content)).toBeVisible({ timeout: 15000 });
        const overflow = await page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth);
        expect(overflow, `Horizontal overflow on ${tc.btn} at ${vp.width}x${vp.height}`).toBeLessThanOrEqual(4);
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
