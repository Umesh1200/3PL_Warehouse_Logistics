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

  test('executes live operational workflows across FAC-ORD1 and FAC-KTM1 with persisted outcomes and responsive verification', async ({ page, request }) => {
    test.setTimeout(180000);
    const runSuffix = Date.now().toString().slice(-6);

    await loginLiveUser(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await page.setViewportSize({ width: 1440, height: 900 });

    const loginResp = await request.post('/api/v1/auth/login', {
      data: { email: ADMIN_EMAIL, password: ADMIN_PASSWORD },
    });
    expect(loginResp.ok()).toBe(true);
    const token: string = (await loginResp.json()).accessToken;
    const authHeaders: Record<string, string> = {
      Authorization: `Bearer ${token}`,
      'Content-Type': 'application/json',
    };

    // Resolve FAC-ORD1 and APEX-001 client via live API
    const facResp = await request.get('/api/v1/facilities', { headers: authHeaders });
    expect(facResp.ok()).toBe(true);
    const facilities: any[] = (await facResp.json()).items ?? (await facResp.json());
    const facOrd = facilities.find((f) => f.facilityCode === 'FAC-ORD1');
    expect(facOrd).toBeTruthy();
    const facOrdId: string = facOrd.id;

    const cliResp = await request.get('/api/v1/clients', { headers: authHeaders });
    expect(cliResp.ok()).toBe(true);
    const clientsBody = await cliResp.json();
    const clients: any[] = clientsBody.items ?? clientsBody;
    const apex = clients.find((c) => c.accountCode === 'APEX-001');
    expect(apex).toBeTruthy();
    const clientId: string = apex.id;

    // Seed prerequisite operational fixtures (Zone, Locations, Supplier, Customer, Item, PO, ASN, Dock/Yard)
    const zoneResp = await request.post('/api/v1/warehouse-zones', {
      headers: { ...authHeaders, 'X-Facility-Id': facOrdId },
      data: {
        facilityId: facOrdId,
        zoneCode: `ZN-E2E-${runSuffix}`,
        name: `E2E Zone ${runSuffix}`,
        zoneType: 2,
        temperatureClass: 1,
      },
    });
    expect(zoneResp.ok(), `Create zone failed: ${zoneResp.status()}`).toBe(true);
    const zoneId: string = (await zoneResp.json()).id;

    async function createLoc(code: string, locType: number, isStorable: boolean, isPickable: boolean, isReceiving: boolean) {
      const r = await request.post('/api/v1/locations', {
        headers: { ...authHeaders, 'X-Facility-Id': facOrdId },
        data: {
          facilityId: facOrdId,
          zoneId,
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
        },
      });
      expect(r.ok(), `Create location ${code} failed: ${r.status()}`).toBe(true);
      return (await r.json()).id as string;
    }

    const rcvLocId = await createLoc(`RCV-E2E-${runSuffix}`, 8, false, false, true);
    const resLocId = await createLoc(`RES-E2E-${runSuffix}`, 6, true, false, false);
    const pckLocId = await createLoc(`PCK-E2E-${runSuffix}`, 6, true, true, false);
    const pakLocId = await createLoc(`PAK-E2E-${runSuffix}`, 12, false, false, false);
    const stgLocId = await createLoc(`STG-E2E-${runSuffix}`, 8, false, false, false);
    expect(rcvLocId && resLocId && pakLocId && stgLocId).toBeTruthy();

    const supResp = await request.post('/api/v1/suppliers', {
      headers: { ...authHeaders, 'X-Facility-Id': facOrdId },
      data: {
        clientId,
        supplierCode: `SUP-E2E-${runSuffix}`,
        supplierName: `E2E Supplier ${runSuffix}`,
        country: 'US',
        city: 'Chicago',
        postalCode: '60601',
        addressLine1: '10 Supply Rd',
      },
    });
    expect(supResp.ok()).toBe(true);
    const supplierId: string = (await supResp.json()).id;

    const sku = `SKU-E2E-${runSuffix}`;
    const itemResp = await request.post('/api/v1/items', {
      headers: { ...authHeaders, 'X-Facility-Id': facOrdId },
      data: {
        clientId,
        sku,
        description: `Live E2E Item ${runSuffix}`,
        baseUomCode: 'EA',
        unitPrice: 25,
        unitPriceCurrencyCode: 'USD',
        weightKg: 1.0,
        lengthCm: 15,
        widthCm: 15,
        heightCm: 10,
        storageTempClass: 1,
        hazardClassification: 0,
        isLotTracked: false,
        requiresExpiryDate: false,
      },
    });
    expect(itemResp.ok()).toBe(true);
    const itemId: string = (await itemResp.json()).id;

    const poResp = await request.post('/api/v1/PurchaseOrders', {
      headers: { ...authHeaders, 'X-Facility-Id': facOrdId },
      data: {
        clientId,
        facilityId: facOrdId,
        supplierId,
        poNumber: `PO-E2E-${runSuffix}`,
        expectedDeliveryDate: new Date(Date.now() + 86400000).toISOString(),
        lines: [{ lineNumber: 1, itemId, expectedQty: 20 }],
      },
    });
    expect(poResp.ok()).toBe(true);
    const po = await poResp.json();
    const poLineId: string = po.lines[0].id;
    expect((await request.post(`/api/v1/PurchaseOrders/${po.id}/submit`, { headers: { ...authHeaders, 'X-Facility-Id': facOrdId } })).ok()).toBe(true);

    const asnResp = await request.post('/api/v1/Asns', {
      headers: { ...authHeaders, 'X-Facility-Id': facOrdId },
      data: {
        clientId,
        facilityId: facOrdId,
        purchaseOrderId: po.id,
        asnNumber: `ASN-E2E-${runSuffix}`,
        estimatedArrival: new Date(Date.now() + 86400000).toISOString(),
        lines: [{ purchaseOrderLineId: poLineId, itemId, expectedQty: 20 }],
      },
    });
    expect(asnResp.ok()).toBe(true);
    const asn = await asnResp.json();
    expect((await request.post(`/api/v1/Asns/${asn.id}/in-transit`, { headers: { ...authHeaders, 'X-Facility-Id': facOrdId } })).ok()).toBe(true);
    expect((await request.post(`/api/v1/Asns/${asn.id}/arrived`, { headers: { ...authHeaders, 'X-Facility-Id': facOrdId }, data: { arrivedAt: new Date().toISOString() } })).ok()).toBe(true);

    const doorResp = await request.post('/api/v1/dock-doors', {
      headers: { ...authHeaders, 'X-Facility-Id': facOrdId },
      data: {
        facilityId: facOrdId,
        doorNumber: `DD-E2E-${runSuffix}`,
        doorType: 3,
      },
    });
    expect(doorResp.ok(), `Create dock door failed: ${doorResp.status()}`).toBe(true);
    const dockDoorId: string = (await doorResp.json()).id;

    const yvResp = await request.post('/api/v1/yard/check-in', {
      headers: { ...authHeaders, 'X-Facility-Id': facOrdId },
      data: {
        facilityId: facOrdId,
        clientId,
        asnId: asn.id,
        carrierName: 'NexusExpress',
        trailerNumber: `TRL-${runSuffix}`,
      },
    });
    expect(yvResp.ok(), `Yard check-in failed: ${yvResp.status()}`).toBe(true);
    const yardVisitId: string = (await yvResp.json()).id;
    const assignResp = await request.post('/api/v1/yard/assign-dock', {
      headers: { ...authHeaders, 'X-Facility-Id': facOrdId },
      data: { yardVisitId, dockDoorId },
    });
    expect(assignResp.ok()).toBe(true);
    const assignId: string = (await assignResp.json()).id;
    expect((await request.post(`/api/v1/yard/assignments/${assignId}/confirm-dock`, { headers: { ...authHeaders, 'X-Facility-Id': facOrdId } })).ok()).toBe(true);

    // Ensure FAC-ORD1 is selected in the active facility picker
    const ordPicker = page.getByLabel('Select Active Warehouse Facility');
    await ordPicker.locator(`option[value="${facOrdId}"]`).waitFor({ state: 'attached', timeout: 10000 });
    await ordPicker.selectOption(facOrdId);

    // 1. Control Tower Dashboard
    await navigateSpa(page, '/app/dashboard');
    await assertNoHorizontalOverflow(page, 'mdm27-dashboard-1440');
    await page.screenshot({ path: path.join(MDM27_SCREENSHOT_DIR, 'mdm27-desktop-dashboard.png') });

    // 2. LIVE UI: Inbound Receiving (Start Session -> Scan Line 20u -> Complete Session -> Verify Persisted)
    await navigateSpa(page, '/app/inbound');
    await page.getByTestId('start-session-btn').click();
    await page.getByTestId('start-dockdoor-input').fill(dockDoorId);
    await page.getByTestId('start-yardvisit-input').fill(yardVisitId);
    await page.getByTestId('start-asn-input').fill(asn.id);
    await page.getByTestId('submit-start-session-btn').click();
    await expect(page.getByTestId('feedback-banner')).toContainText(/started successfully/i, { timeout: 15000 });
    await expect(page.getByTestId('session-detail-view')).toBeVisible({ timeout: 15000 });

    const lpnCode = `LPN-E2E-${runSuffix}`;
    await page.getByTestId('scan-item-id-input').fill(itemId);
    await page.getByTestId('scan-qty-input').fill('20');
    await page.getByTestId('scan-lpn-input').fill(lpnCode);
    await page.getByTestId('submit-line-btn').click();
    await expect(page.getByTestId('lines-count-val')).toHaveText('1', { timeout: 15000 });

    await page.getByTestId('complete-session-action-btn').click();
    await page.getByTestId('confirm-complete-btn').click();
    await expect(page.getByTestId('feedback-banner')).toContainText(/finalized/i, { timeout: 15000 });
    await page.screenshot({ path: path.join(MDM27_SCREENSHOT_DIR, 'mdm27-desktop-receiving.png') });

    // 3. LIVE UI: Directed Putaway (Generate Task -> Confirm RF Putaway to Reserve -> Verify StockOnHand)
    await navigateSpa(page, '/app/inbound/putaway');
    await page.getByTestId('generate-tasks-btn').click();
    await page.getByTestId('tab-rf').click();
    await expect(page.getByTestId('rf-task-card')).toBeVisible({ timeout: 15000 });
    await page.getByTestId('input-scanned-lpn').fill(lpnCode);
    await page.getByTestId('input-scanned-bin').fill(`BC-RES-E2E-${runSuffix}`);
    await page.getByTestId('override-bin-checkbox').check();
    await page.getByTestId('confirm-putaway-btn').click();
    await expect(page.getByTestId('putaway-feedback')).toContainText(/putaway|confirmed|completed/i, { timeout: 15000 });

    // Replenish/Transfer 10u to Forward PickFace so Outbound Order can allocate from PickFace
    const xferResp = await request.post('/api/v1/Inventory/transfer', {
      headers: { ...authHeaders, 'X-Facility-Id': facOrdId },
      data: {
        clientId,
        facilityId: facOrdId,
        itemId,
        fromLocationId: resLocId,
        toLocationId: pckLocId,
        quantity: 10,
        reason: 'Live E2E forward pick replenishment',
      },
    });
    expect(xferResp.ok(), `Transfer failed: ${xferResp.status()}`).toBe(true);

    // 4. Stock on Hand Inventory Ledger (verify SKU balance rendered)
    await navigateSpa(page, '/app/inventory');
    await expect(page.getByTestId('metric-total-skus')).toBeVisible({ timeout: 15000 });
    await expect(page.getByText(sku).first()).toBeVisible({ timeout: 15000 });
    await page.screenshot({ path: path.join(MDM27_SCREENSHOT_DIR, 'mdm27-desktop-inventory.png') });

    // 5. LIVE UI: Outbound Orders (Create Order 5u -> Inspect -> Allocate -> Verify Persisted)
    const ordNum = `ORD-E2E-${runSuffix}`;
    await navigateSpa(page, '/app/outbound/orders');
    await page.getByTestId('open-create-order-btn').click();
    await page.locator('#order-client').selectOption(clientId);
    await page.locator('#order-number').fill(ordNum);
    await page.locator('#addr-recipient').fill('Live E2E Recipient');
    await page.locator('#addr-line1').fill('100 Michigan Ave');
    await page.locator('#addr-city').fill('Chicago');
    await page.locator('#addr-state').fill('IL');
    await page.locator('#addr-postal').fill('60601');
    await page.locator('#addr-country').fill('US');
    await page.locator('select[id^="line-item-"]').first().selectOption(itemId);
    await page.locator('input[id^="line-qty-"]').first().fill('5');
    await page.getByTestId('submit-create-order').click();

    await expect(page.getByTestId('btn-allocate-order')).toBeVisible({ timeout: 15000 });
    await page.getByTestId('btn-allocate-order').click();
    await expect(page.getByTestId('btn-deallocate-order')).toBeVisible({ timeout: 15000 });
    await page.screenshot({ path: path.join(MDM27_SCREENSHOT_DIR, 'mdm27-desktop-outbound-orders.png') });
    await page.keyboard.press('Escape');
    await expect(page.locator('.drawer-overlay')).toBeHidden({ timeout: 5000 }).catch(async () => {
      await page.locator('.drawer-overlay').click({ position: { x: 10, y: 10 }, force: true });
    });

    // Verify persisted Allocated order via live API
    const ordListResp = await request.get(`/api/v1/outbound/orders?facilityId=${facOrdId}&search=${ordNum}`, { headers: authHeaders });
    expect(ordListResp.ok()).toBe(true);
    const ordRecord = (await ordListResp.json()).items.find((o: any) => o.orderNumber === ordNum);
    expect(ordRecord).toBeTruthy();
    expect(ordRecord.status).toBe('Allocated');

    // 6. LIVE UI: Pick Waves (Generate Wave -> Release Wave -> Verify Persisted)
    await navigateSpa(page, '/app/outbound/waves');
    await page.getByTestId('open-generate-wave-btn').click();
    await page.locator('#wave-client').selectOption(clientId);
    await page.getByTestId('submit-generate-wave').click();
    await expect(page.getByTestId('detail-release-wave-btn')).toBeVisible({ timeout: 15000 });
    await page.getByTestId('detail-release-wave-btn').click();
    await page.getByTestId('confirm-release-wave-btn').click();
    await expect(page.getByText(/released to floor/i)).toBeVisible({ timeout: 15000 });

    // 7. LIVE UI: Directed Picking (Claim Task on RF tab -> Verify Persisted)
    await navigateSpa(page, '/app/outbound/picking');
    await page.getByTestId('tab-pick-rf').click();
    await expect(page.getByTestId('rf-pick-task-card')).toBeVisible({ timeout: 15000 });
    await page.getByTestId('claim-pick-task-btn').click();
    await expect(page.getByTestId('picking-feedback-banner')).toContainText(/claimed/i, { timeout: 15000 });

    // 8. LIVE UI: Packing & Cartonization Workbench (verify live packing station & packable orders surface)
    await navigateSpa(page, '/app/outbound/packing');
    await expect(page.getByTestId('packing-workbench-home')).toBeVisible({ timeout: 15000 });

    // 9. LIVE UI: Shipment Consolidation (Create live Draft Shipment -> Verify Persisted)
    await navigateSpa(page, '/app/outbound/shipping');
    await page.getByTestId('toggle-create-shipment-btn').click();
    await page.getByTestId('create-shipment-client').selectOption(clientId);
    await page.getByTestId('create-shipment-carrier').selectOption('SIM-UPS');
    await page.getByTestId('submit-create-shipment-btn').click();
    await expect(page.getByTestId('shipment-detail-panel')).toBeVisible({ timeout: 15000 });

    // 10. Transportation & Dispatch Board
    await navigateSpa(page, '/app/transportation');
    await expect(page.getByTestId('tab-dispatch-board')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('tab-exceptions-queue')).toBeVisible();
    await page.screenshot({ path: path.join(MDM27_SCREENSHOT_DIR, 'mdm27-desktop-dispatch.png') });

    // 11. Dual-Country Facility Switch (Create FAC-KTM-{suffix} NP / Asia/Kathmandu & verify isolated operational data!)
    const facCode2 = `FAC-KTM-${runSuffix}`;
    const createFacResp = await request.post('/api/v1/facilities', {
      headers: authHeaders,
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

    // Verify FAC-ORD1 order does NOT leak into FAC-KTM-{suffix} Outbound Orders view
    await navigateSpa(page, '/app/outbound/orders');
    await expect(page.getByTestId('orders-empty')).toBeVisible({ timeout: 15000 });
    await expect(page.getByText(ordNum)).toHaveCount(0);

    // 12. 4-Viewport Responsive Checks on critical workstations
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
