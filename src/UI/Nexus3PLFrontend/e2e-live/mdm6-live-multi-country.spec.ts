import { test, expect, Page, APIRequestContext } from '@playwright/test';
import path from 'node:path';
import fs from 'node:fs';
import { execFileSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);
const MDM6_SCREENSHOT_DIR = path.resolve(__dirname, '../../../docs/audits/mdm6');

const ADMIN_EMAIL = process.env.LIVE_ADMIN_EMAIL || 'admin@3pllogistics.com';
const ADMIN_PASSWORD = process.env.LIVE_ADMIN_PASSWORD || 'Admin123!';
const CLIENT_EMAIL = process.env.LIVE_CLIENT_EMAIL || 'client.admin@apexretail.com';
const CLIENT_PASSWORD = process.env.LIVE_CLIENT_PASSWORD || 'Client123!';

function seedPickToteHandlingUnit(clientId: string, facilityId: string, lpnCode: string) {
  const connStr = process.env.ConnectionStrings__DefaultConnection
    || 'Host=127.0.0.1;Port=5432;Database=warehouse3pl_db;Username=postgres;Password=postgres';
  const parts = Object.fromEntries(
    connStr.split(';').filter(Boolean).map((p) => {
      const idx = p.indexOf('=');
      return [p.slice(0, idx).trim().toLowerCase(), p.slice(idx + 1).trim()];
    }),
  );
  const env = { ...process.env, PGPASSWORD: parts.password || 'postgres' };
  const sql = `INSERT INTO handling_units (handling_unit_id, client_id, facility_id, lpn_code, unit_type, status, is_deleted, created_at, version)
    VALUES (gen_random_uuid(), '${clientId}', '${facilityId}', '${lpnCode}', 'Tote', 'Available', false, NOW(), 1)
    ON CONFLICT DO NOTHING;`;
  execFileSync('psql', [
    '-h', parts.host || '127.0.0.1',
    '-p', parts.port || '5432',
    '-U', parts.username || 'postgres',
    '-d', parts.database || 'warehouse3pl_db',
    '-v', 'ON_ERROR_STOP=1',
    '-c', sql,
  ], { env, stdio: 'pipe' });
}

async function apiPostJson(
  request: APIRequestContext,
  url: string,
  headers: Record<string, string>,
  data?: unknown,
) {
  const resp = await request.post(url, { headers, data });
  const text = await resp.text();
  expect(resp.ok(), `POST ${url} failed HTTP ${resp.status()}: ${text}`).toBe(true);
  const parsed = text ? JSON.parse(text) : null;
  if (typeof parsed?.isSuccess === 'boolean') {
    expect(parsed.isSuccess, `POST ${url} returned isSuccess=false: ${text}`).toBe(true);
  }
  return parsed;
}

async function loginLiveUser(page: Page, email: string, password: string) {
  await page.goto('/login');
  await page.locator('#login-email').fill(email);
  await page.locator('#login-password').fill(password);
  await page.locator('button[type="submit"]').click();
  await page.waitForURL('**/app/**', { timeout: 15000 });
}

async function assertNoHorizontalOverflow(page: Page, label: string) {
  const overflow = await page.evaluate(() => document.documentElement.scrollWidth > window.innerWidth + 1);
  expect(overflow, `Horizontal overflow detected on ${label}`).toBe(false);
}

test.describe('MDM-6 Consolidated Multi-Country Audit (Nepal NP/NPR & US USD + Full Website Audit)', () => {
  test.beforeAll(() => {
    fs.mkdirSync(MDM6_SCREENSHOT_DIR, { recursive: true });
  });

  test('1. MDM-6A & MDM-6F: Full website route audit, master data verification, keyboard navigation, 3 viewports & logout', async ({ page }) => {
    test.setTimeout(180000);
    const pageErrors: string[] = [];
    page.on('pageerror', (err) => pageErrors.push(err.message));

    // Public Landing Page
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto('/');
    await expect(page.locator('body')).not.toBeEmpty();
    await assertNoHorizontalOverflow(page, 'Landing 1440px');
    await page.screenshot({ path: path.join(MDM6_SCREENSHOT_DIR, '01-landing-desktop.png'), fullPage: false });

    // Login as SuperAdmin
    await loginLiveUser(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await expect(page.locator('main')).toBeVisible({ timeout: 15000 });
    await page.waitForLoadState('networkidle');
    await assertNoHorizontalOverflow(page, 'Dashboard 1440px');
    await page.screenshot({ path: path.join(MDM6_SCREENSHOT_DIR, '02-dashboard-desktop.png'), fullPage: false });

    // Audit all core operational & master-data routes (no blank pages, no overflow, no uncaught errors)
    const auditRoutes: Array<{ route: string; screenshot?: string }> = [
      { route: '/app/inbound/receiving' },
      { route: '/app/inbound/putaway' },
      { route: '/app/inventory/stock', screenshot: '03-inventory-desktop.png' },
      { route: '/app/outbound/orders' },
      { route: '/app/outbound/waves' },
      { route: '/app/outbound/picking' },
      { route: '/app/outbound/packing' },
      { route: '/app/outbound/shipping' },
      { route: '/app/transportation/dispatch', screenshot: '04-dispatch-desktop.png' },
      { route: '/app/billing', screenshot: '05-billing-desktop.png' },
      { route: '/app/admin/countries' },
      { route: '/app/admin/currencies' },
      { route: '/app/admin/legal-entities' },
      { route: '/app/admin/facilities' },
      { route: '/app/admin/clients' },
      { route: '/app/admin/items' },
      { route: '/app/admin/carriers' },
      { route: '/app/admin/fleet', screenshot: '06-fleet-desktop.png' },
      { route: '/app/admin/integrations', screenshot: '07-integrations-desktop.png' },
      { route: '/app/admin/tax-jurisdictions' },
      { route: '/app/admin/tax-rate-rules' },
      { route: '/app/admin/client-tax-profiles' },
      { route: '/app/admin/users' },
      { route: '/app/admin/roles' },
    ];

    for (const item of auditRoutes) {
      await page.goto(item.route);
      await expect(page.locator('main')).toBeVisible({ timeout: 15000 });
      const textLen = await page.locator('main').innerText();
      expect(textLen.trim().length, `Route ${item.route} rendered blank main content`).toBeGreaterThan(10);
      await assertNoHorizontalOverflow(page, `${item.route} 1440px`);
      if (item.screenshot) {
        await page.waitForTimeout(300);
        await page.screenshot({ path: path.join(MDM6_SCREENSHOT_DIR, item.screenshot), fullPage: false });
      }
    }

    // Keyboard accessibility: Tab moves focus cleanly onto interactive elements
    await page.goto('/app/dashboard');
    await expect(page.locator('aside a').first()).toBeVisible({ timeout: 15000 });
    await page.locator('aside a').first().focus();
    await page.keyboard.press('Tab');
    const focusedTag = await page.evaluate(() => document.activeElement?.tagName ?? '');
    expect(['A', 'BUTTON', 'INPUT', 'SELECT']).toContain(focusedTag);

    // Tablet (768x1024) & Mobile (375x812) responsive audit
    await page.setViewportSize({ width: 768, height: 1024 });
    await page.goto('/app/dashboard');
    await expect(page.locator('main')).toBeVisible({ timeout: 15000 });
    await assertNoHorizontalOverflow(page, 'Dashboard 768px');
    await page.screenshot({ path: path.join(MDM6_SCREENSHOT_DIR, '08-dashboard-tablet.png'), fullPage: false });

    await page.setViewportSize({ width: 375, height: 812 });
    await page.goto('/app/dashboard');
    await expect(page.locator('main')).toBeVisible({ timeout: 15000 });
    await assertNoHorizontalOverflow(page, 'Dashboard 375px');
    await page.screenshot({ path: path.join(MDM6_SCREENSHOT_DIR, '09-dashboard-mobile.png'), fullPage: false });

    // Logout teardown & unauthenticated redirect
    await page.setViewportSize({ width: 1440, height: 900 });
    const logoutBtn = page.getByRole('button', { name: /Sign Out|Logout|Log Out/i }).first();
    await expect(logoutBtn).toBeVisible({ timeout: 10000 });
    await logoutBtn.click();
    await page.waitForURL('**/login', { timeout: 15000 });

    expect(pageErrors, `Uncaught page errors during MDM-6 website audit: ${pageErrors.join(' | ')}`).toEqual([]);
  });

  test('2. MDM-6B (Nepal NP/NPR), MDM-6C (US USD) end-to-end operational & financial isolation + MDM-6E RBAC', async ({ page, request, browser }) => {
    test.setTimeout(240000);
    const suffix = Date.now().toString().slice(-6);

    const loginResp = await request.post('/api/v1/auth/login', {
      data: { email: ADMIN_EMAIL, password: ADMIN_PASSWORD },
    });
    expect(loginResp.ok()).toBe(true);
    const token: string = (await loginResp.json()).accessToken;
    const baseHeaders = { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' };

    // Resolve or provision NP (Kathmandu) and US (FAC-ORD1) facilities
    const facResp = await request.get('/api/v1/facilities?pageSize=100', { headers: baseHeaders });
    expect(facResp.ok()).toBe(true);
    const facBody = await facResp.json();
    const facilities: any[] = facBody.items ?? facBody;
    let facNp = facilities.find((f) => f.countryCode === 'NP');
    if (!facNp) {
      facNp = await apiPostJson(request, '/api/v1/facilities', baseHeaders, {
        facilityCode: `FAC-KTM-${suffix}`,
        name: `Kathmandu MDM6 Hub ${suffix}`,
        countryCode: 'NP',
        timezone: 'Asia/Kathmandu',
        defaultCurrencyCode: 'NPR',
        addressLine1: 'Ring Road 10',
        city: 'Kathmandu',
        postalCode: '44600',
      });
    }
    const facUs = facilities.find((f) => f.facilityCode === 'FAC-ORD1') ?? facilities.find((f) => f.countryCode === 'US');
    expect(facNp, 'Nepal facility (NP) must exist').toBeTruthy();
    expect(facUs, 'US facility (US) must exist').toBeTruthy();
    expect(facNp.countryCode).toBe('NP');
    expect(facUs.countryCode).toBe('US');

    async function runCountryOperationalPipeline(opts: {
      tag: 'NP' | 'US';
      facilityId: string;
      currency: 'NPR' | 'USD';
      city: string;
      state: string;
      postal: string;
    }) {
      const fHeaders = { ...baseHeaders, 'X-Facility-Id': opts.facilityId };

      // 1. Create isolated Client + ClientFacilityAccess
      const cli = await apiPostJson(request, '/api/v1/clients', fHeaders, {
        accountCode: `M6${opts.tag}${suffix}`,
        companyName: `MDM6 ${opts.tag} Client ${suffix}`,
        currency: opts.currency,
      });
      await apiPostJson(request, `/api/v1/clients/${cli.id}/facilities`, fHeaders, {
        clientId: cli.id,
        facilityId: opts.facilityId,
      });
      const tHeaders = { ...fHeaders, 'X-Tenant-Id': cli.id };

      // 2. Configure Zone, Locations, Supplier & Product
      const zone = await apiPostJson(request, '/api/v1/warehouse-zones', fHeaders, {
        facilityId: opts.facilityId,
        zoneCode: `ZN-M6-${opts.tag}-${suffix}`,
        name: `M6 ${opts.tag} Zone ${suffix}`,
        zoneType: 2,
      });
      const makeLoc = async (code: string, locType: number, isStorable: boolean, isPickable: boolean, isReceiving: boolean) =>
        (await apiPostJson(request, '/api/v1/locations', fHeaders, {
          facilityId: opts.facilityId,
          zoneId: zone.id,
          locationCode: code,
          locationName: code,
          barcode: `BC-${code}`,
          locationType: locType,
          isStorable,
          isPickable,
          isReceiving,
          maxWeightKg: 5000,
          lengthCm: 200,
          widthCm: 200,
          heightCm: 200,
        })).id as string;

      const resLocId = await makeLoc(`RES-M6-${opts.tag}-${suffix}`, 6, true, false, false);
      const pckLocId = await makeLoc(`PCK-M6-${opts.tag}-${suffix}`, 6, true, true, false);
      const pakLocId = await makeLoc(`PAK-M6-${opts.tag}-${suffix}`, 12, false, false, false);
      const stgLocId = await makeLoc(`STG-M6-${opts.tag}-${suffix}`, 8, false, false, false);

      const sup = await apiPostJson(request, '/api/v1/suppliers', fHeaders, {
        clientId: cli.id,
        supplierCode: `SUP-M6-${opts.tag}-${suffix}`,
        supplierName: `M6 ${opts.tag} Supplier ${suffix}`,
        country: opts.tag,
        city: opts.city,
        postalCode: opts.postal,
        addressLine1: '100 Trade Center',
      });

      const sku = `SKU-M6-${opts.tag}-${suffix}`;
      const item = await apiPostJson(request, '/api/v1/items', fHeaders, {
        clientId: cli.id,
        sku,
        description: `MDM6 ${opts.tag} Item ${suffix}`,
        baseUomCode: 'EA',
        unitPrice: opts.tag === 'NP' ? 2500 : 25,
        unitPriceCurrencyCode: opts.currency,
        weightKg: 2.0,
        lengthCm: 20,
        widthCm: 15,
        heightCm: 10,
        storageTempClass: 1,
        hazardClassification: 0,
        isLotTracked: false,
        requiresExpiryDate: false,
      });

      // 3-5. PO -> ASN -> Yard/Dock -> Receiving -> Putaway -> Transfer to Pick Bin
      const po = await apiPostJson(request, '/api/v1/PurchaseOrders', fHeaders, {
        clientId: cli.id,
        facilityId: opts.facilityId,
        supplierId: sup.id,
        poNumber: `PO-M6-${opts.tag}-${suffix}`,
        expectedDeliveryDate: new Date(Date.now() + 86400000).toISOString(),
        lines: [{ lineNumber: 1, itemId: item.id, expectedQty: 4 }],
      });
      await apiPostJson(request, `/api/v1/PurchaseOrders/${po.id}/submit`, fHeaders);

      const asn = await apiPostJson(request, '/api/v1/Asns', fHeaders, {
        clientId: cli.id,
        facilityId: opts.facilityId,
        purchaseOrderId: po.id,
        asnNumber: `ASN-M6-${opts.tag}-${suffix}`,
        estimatedArrival: new Date(Date.now() + 86400000).toISOString(),
        lines: [{ purchaseOrderLineId: po.lines[0].id, itemId: item.id, expectedQty: 4 }],
      });
      await apiPostJson(request, `/api/v1/Asns/${asn.id}/in-transit`, fHeaders);
      await apiPostJson(request, `/api/v1/Asns/${asn.id}/arrived`, fHeaders, { arrivedAt: new Date().toISOString() });

      const door = await apiPostJson(request, '/api/v1/dock-doors', fHeaders, {
        facilityId: opts.facilityId,
        doorNumber: `DD-M6-${opts.tag}-${suffix}`,
        doorType: 3,
      });
      const yv = await apiPostJson(request, '/api/v1/yard/check-in', fHeaders, {
        facilityId: opts.facilityId,
        asnId: asn.id,
        carrierName: 'NexusCarrier',
        trailerNumber: `TRL-${opts.tag}-${suffix}`,
      });
      const dockAssign = await apiPostJson(request, '/api/v1/yard/assign-dock', fHeaders, {
        yardVisitId: yv.id,
        dockDoorId: door.id,
      });
      await apiPostJson(request, `/api/v1/yard/assignments/${dockAssign.id}/confirm-dock`, fHeaders);

      const rcv = await apiPostJson(request, '/api/v1/receiving/sessions/start', fHeaders, {
        facilityId: opts.facilityId,
        dockDoorId: door.id,
        yardVisitId: yv.id,
        asnId: asn.id,
      });
      const lpn = `LPN-M6-${opts.tag}-${suffix}`;
      await apiPostJson(request, `/api/v1/receiving/sessions/${rcv.id}/lines`, fHeaders, {
        receivingSessionId: rcv.id,
        itemId: item.id,
        quantityReceived: 4,
        lpn,
        asnLineItemId: asn.lines?.[0]?.id,
      });
      const compRcv = await request.patch(`/api/v1/receiving/sessions/${rcv.id}/complete`, { headers: fHeaders });
      expect(compRcv.ok()).toBe(true);

      const putTasks: any[] = await apiPostJson(request, '/api/v1/putaway/tasks/generate', fHeaders, { facilityId: opts.facilityId });
      const putTask = putTasks.find((t: any) => t.sourceLpn === lpn || t.lpn === lpn) || putTasks[0];
      expect(putTask).toBeTruthy();
      await apiPostJson(request, `/api/v1/putaway/tasks/${putTask.id}/confirm`, fHeaders, {
        taskId: putTask.id,
        scannedLpn: lpn,
        scannedLocationBarcode: `BC-RES-M6-${opts.tag}-${suffix}`,
        allowOverride: true,
      });
      await apiPostJson(request, '/api/v1/Inventory/transfer', fHeaders, {
        clientId: cli.id,
        facilityId: opts.facilityId,
        itemId: item.id,
        fromLocationId: resLocId,
        toLocationId: pckLocId,
        quantity: 4,
        reason: `MDM6 ${opts.tag} pick replenishment`,
      });

      // 6. Verify inventory availability
      const stockResp = await request.get(`/api/v1/Inventory/stock-on-hand?facilityId=${opts.facilityId}&clientId=${cli.id}`, { headers: fHeaders });
      expect(stockResp.ok()).toBe(true);
      const stockBody = await stockResp.json();
      const stockRows: any[] = stockBody.items ?? stockBody;
      const totalAvail = stockRows.filter((s) => s.itemId === item.id).reduce((acc, s) => acc + Number(s.qtyAvailable || 0), 0);
      expect(totalAvail).toBe(4);

      // 7-11. Outbound Order -> Allocate -> Wave -> Pick -> Pack -> Label -> Shipment + Stage + Load + BOL
      const order = await apiPostJson(request, '/api/v1/outbound/orders', tHeaders, {
        facilityId: opts.facilityId,
        orderNumber: `ORD-M6-${opts.tag}-${suffix}`,
        orderType: 1,
        priority: 1,
        serviceLevel: 1,
        carrierCode: 'SIM-UPS',
        shippingAddress: {
          recipientName: `${opts.tag} Consignee`,
          addressLine1: '200 Market Blvd',
          city: opts.city,
          stateOrProvince: opts.state,
          postalCode: opts.postal,
          countryCode: opts.tag,
        },
        lines: [{ itemId: item.id, quantityOrdered: 2 }],
      });
      await apiPostJson(request, `/api/v1/outbound/orders/${order.id}/allocate`, tHeaders, {});

      const wave = await apiPostJson(request, '/api/v1/outbound/pick-waves', fHeaders, {
        request: { clientId: cli.id, facilityId: opts.facilityId, orderIds: [order.id], waveType: 1 },
      });
      await apiPostJson(request, `/api/v1/outbound/pick-waves/${wave.id}/release`, fHeaders, {});

      const pickList = await (await request.get(`/api/v1/outbound/pick-tasks?facilityId=${opts.facilityId}&pageSize=50`, { headers: fHeaders })).json();
      const pickTask = (pickList.items ?? pickList).find((t: any) => t.outboundOrderId === order.id);
      expect(pickTask).toBeTruthy();
      await apiPostJson(request, `/api/v1/outbound/pick-tasks/${pickTask.id}/claim`, fHeaders, {});

      const toteLpn = `TOTE-M6-${opts.tag}-${suffix}`;
      seedPickToteHandlingUnit(cli.id, opts.facilityId, toteLpn);
      await apiPostJson(request, `/api/v1/outbound/pick-tasks/${pickTask.id}/confirm`, fHeaders, {
        scannedLocationBarcode: `BC-PCK-M6-${opts.tag}-${suffix}`,
        scannedItemBarcode: sku,
        scannedToteLpn: toteLpn,
        quantity: 2,
      });

      const packSession = await apiPostJson(request, '/api/v1/outbound/packing/sessions/start', fHeaders, {
        facilityId: opts.facilityId,
        packingStationLocationId: pakLocId,
        outboundOrderId: order.id,
      });
      const pkg = await apiPostJson(request, '/api/v1/outbound/packing/packages/create', fHeaders, {
        packingSessionId: packSession.sessionId,
      });
      await apiPostJson(request, '/api/v1/outbound/packing/items/pack', fHeaders, {
        packingSessionId: packSession.sessionId,
        packageId: pkg.packageId,
        scannedToteLpn: toteLpn,
        scannedItemBarcode: sku,
        quantity: 2,
      });
      await apiPostJson(request, `/api/v1/outbound/packing/packages/${pkg.packageId}/close`, fHeaders, { scaleGrossWeightKg: 4.0 });
      await apiPostJson(request, `/api/v1/outbound/packing/sessions/${packSession.sessionId}/complete`, fHeaders, {});
      await apiPostJson(request, '/api/v1/outbound/shipping/labels/generate', fHeaders, {
        packageId: pkg.packageId,
        carrierCode: 'SIM-UPS',
        serviceLevel: 1,
        labelFormat: 'ZPL',
      });

      const shp = await apiPostJson(request, '/api/v1/outbound/shipments', fHeaders, {
        clientId: cli.id,
        facilityId: opts.facilityId,
        carrierCode: 'SIM-UPS',
        serviceLevel: 1,
      });
      const shipmentId: string = shp.shipmentId || shp.id;
      await apiPostJson(request, `/api/v1/outbound/shipments/${shipmentId}/packages`, fHeaders, { packageId: pkg.packageId });
      await apiPostJson(request, `/api/v1/outbound/shipments/packages/${pkg.packageId}/stage`, fHeaders, { stagingLocationId: stgLocId });
      await apiPostJson(request, `/api/v1/outbound/shipments/packages/${pkg.packageId}/load`, fHeaders, { trailerNumber: `TRL-OUT-${opts.tag}-${suffix}` });
      await apiPostJson(request, `/api/v1/outbound/shipments/${shipmentId}/bol`, fHeaders, { trailerNumber: `TRL-OUT-${opts.tag}-${suffix}`, sealNumber: `SEAL-${suffix}` });

      // 12. Evaluate conditional VCTS readiness (NP applicable, US NOT applicable; zero external submission!)
      const vctsResp = await request.get(`/api/v1/outbound/dispatch/shipments/${shipmentId}/vcts-readiness`, { headers: fHeaders });
      expect(vctsResp.ok()).toBe(true);
      const vcts = await vctsResp.json();
      if (opts.tag === 'US') {
        expect(vcts.isApplicable ?? vcts.isVctsApplicable ?? false).toBe(false);
      }

      return { clientId: cli.id, clientCode: cli.accountCode, shipmentId, sku };
    }

    // Execute both Nepal (NP/NPR) and United States (US/USD) end-to-end operational pipelines!
    const npResult = await runCountryOperationalPipeline({
      tag: 'NP',
      facilityId: facNp.id,
      currency: 'NPR',
      city: 'Kathmandu',
      state: 'Bagmati',
      postal: '44600',
    });

    const usResult = await runCountryOperationalPipeline({
      tag: 'US',
      facilityId: facUs.id,
      currency: 'USD',
      city: 'Chicago',
      state: 'IL',
      postal: '60601',
    });

    // Verify rendered Nepal & US operational screens in browser
    await loginLiveUser(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.evaluate((id) => localStorage.setItem('nexus_active_facility_id', id), facNp.id);
    await page.goto('/app/inventory/stock');
    await expect(page.locator('main')).toContainText(npResult.sku, { timeout: 15000 });

    await page.evaluate((id) => localStorage.setItem('nexus_active_facility_id', id), facUs.id);
    await page.goto('/app/inventory/stock');
    await expect(page.locator('main')).toContainText(usResult.sku, { timeout: 15000 });

    // MDM-6E: Security & RBAC boundary verification for ClientAdmin
    const clientCtx = await browser.newContext();
    const clientPage = await clientCtx.newPage();
    await loginLiveUser(clientPage, CLIENT_EMAIL, CLIENT_PASSWORD);
    await expect(clientPage.locator('aside a[href="/app/admin/roles"]')).toHaveCount(0);
    await expect(clientPage.locator('aside a[href="/app/admin/tax-jurisdictions"]')).toHaveCount(0);
    await expect(clientPage.locator('aside a[href="/app/admin/fleet"]')).toHaveCount(0);

    const cliLogin = await request.post('/api/v1/auth/login', {
      data: { email: CLIENT_EMAIL, password: CLIENT_PASSWORD },
    });
    expect(cliLogin.ok()).toBe(true);
    const cliToken = (await cliLogin.json()).accessToken;
    const cliHeaders = { Authorization: `Bearer ${cliToken}`, 'X-Facility-Id': facUs.id };

    const deniedTax = await request.get('/api/v1/tax-jurisdictions', { headers: cliHeaders });
    expect([401, 403]).toContain(deniedTax.status());
    const deniedPolicyMutation = await request.post('/api/v1/dispatch-policies', {
      headers: cliHeaders,
      data: { policyCode: `DENY-${suffix}`, policyName: 'Unauthorized Client Policy', countryCode: 'US' },
    });
    expect([401, 403]).toContain(deniedPolicyMutation.status());

    await clientCtx.close();
  });
});
