import { test, expect, Page, APIRequestContext } from '@playwright/test';
import { execFileSync } from 'child_process';
import { randomUUID } from 'crypto';

const ADMIN_EMAIL = process.env.LIVE_ADMIN_EMAIL || 'admin@3pllogistics.com';
const ADMIN_PASSWORD = process.env.LIVE_ADMIN_PASSWORD || 'Admin123!';
const CLIENT_EMAIL = process.env.LIVE_CLIENT_EMAIL || 'client.admin@apexretail.com';
const CLIENT_PASSWORD = process.env.LIVE_CLIENT_PASSWORD || 'Client123!';

async function loginLiveUser(page: Page, email: string, password: string) {
  await page.goto('/login');
  await page.locator('#login-email').fill(email);
  await page.locator('#login-password').fill(password);
  await page.locator('button[type="submit"]').click();
  await page.waitForURL('**/app/**', { timeout: 15000 });
}

async function apiPostJson(
  request: APIRequestContext,
  url: string,
  headers: Record<string, string>,
  data?: unknown,
) {
  const resp = await request.post(url, { headers, data });
  const text = await resp.text();
  expect(resp.ok(), `POST ${url} failed (${resp.status()}): ${text}`).toBe(true);
  const result = text ? JSON.parse(text) : null;
  if (typeof result?.isSuccess === 'boolean') {
    expect(result.isSuccess, `POST ${url} returned an unsuccessful operation: ${text}`).toBe(true);
  }
  return result;
}

function seedPickToteHandlingUnit(clientId: string, facilityId: string, toteLpn: string) {
  const connStr = process.env.ConnectionStrings__DefaultConnection || '';
  const extract = (key: string, fallback: string) => {
    const m = connStr.match(new RegExp(`${key}=([^;]+)`, 'i'));
    return m ? m[1] : fallback;
  };
  const host = extract('Host', '127.0.0.1');
  const port = extract('Port', '5432');
  const database = extract('Database', 'postgres');
  const user = extract('Username', 'postgres');
  const password = extract('Password', 'postgrespassword');
  const huId = randomUUID();
  const sql = `INSERT INTO handling_units (handling_unit_id, client_id, facility_id, lpn_code, unit_type, status, version, is_deleted, created_at) VALUES ('${huId}', '${clientId}', '${facilityId}', '${toteLpn}', 'Tote', 'Available', 1, false, NOW() AT TIME ZONE 'utc');`;
  execFileSync('psql', ['-h', host, '-p', port, '-U', user, '-d', database, '-v', 'ON_ERROR_STOP=1', '-c', sql], {
    env: { ...process.env, PGPASSWORD: password },
    stdio: 'pipe',
  });
}

test.describe.serial('MDM-4.2 Live Backend Fleet, Driver, Dispatch Policy, Conditional VCTS & Public Tracking E2E', () => {
  const suffix = Date.now().toString().slice(-6);
  const driverCode = `DRV${suffix}`;
  const smallVehCode = `VSM${suffix}`;
  const smallRegNo = `SM-${suffix}`;
  const largeVehCode = `VEH${suffix}`;
  const largeRegNo = `REG-${suffix}`;
  const policyCode = `POL${suffix}`;

  let facNpId = '';
  let facNpCode = `FAC-NP-${suffix}`;
  let apexClientId = '';

  test('1. Admin UI: creates, edits, activates DriverProfile, VehicleFleet (small & large w/ Default Driver) and DispatchPolicy on Nepal facility', async ({ page, request }) => {
    test.setTimeout(120000);
    await loginLiveUser(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await page.setViewportSize({ width: 1440, height: 900 });

    const loginResp = await request.post('/api/v1/auth/login', {
      data: { email: ADMIN_EMAIL, password: ADMIN_PASSWORD },
    });
    expect(loginResp.ok()).toBe(true);
    const token: string = (await loginResp.json()).accessToken;
    const authHeaders = { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' };

    const cliJson = await (await request.get('/api/v1/clients?pageSize=50', { headers: authHeaders })).json();
    const cliList: any[] = cliJson.items ?? cliJson;
    const apex = cliList.find((c: any) => c.accountCode === 'APEX-001') || cliList[0];
    expect(apex).toBeTruthy();
    apexClientId = apex.id;

    // Create deterministic Nepal facility WITHOUT DefaultLegalEntityId so VCTS initially detects MissingRequiredData
    const facNp = await apiPostJson(request, '/api/v1/facilities', authHeaders, {
      facilityCode: facNpCode,
      name: `Kathmandu Fleet Hub ${suffix}`,
      countryCode: 'NP',
      timezone: 'Asia/Kathmandu',
      defaultCurrencyCode: 'NPR',
      addressLine1: 'Ring Road 10',
      city: 'Kathmandu',
      stateOrProvince: 'Bagmati',
      postalCode: '44600',
      defaultLegalEntityId: null,
    });
    facNpId = facNp.id;

    await apiPostJson(request, `/api/v1/clients/${apexClientId}/facilities`, authHeaders, {
      clientId: apexClientId,
      facilityId: facNpId,
    });

    await page.evaluate((id) => localStorage.setItem('nexus_active_facility_id', id), facNpId);
    await page.goto('/app/admin/fleet');
    await expect(page.getByTestId('fleet-policy-admin')).toBeVisible({ timeout: 15000 });
    expect(await page.evaluate(() => document.documentElement.scrollWidth > window.innerWidth + 1)).toBe(false);

    // 1a. Create, Activate & Edit DriverProfile
    await page.getByRole('button', { name: 'New Driver' }).click();
    await page.locator('#drv-code').fill(driverCode);
    await page.locator('#drv-name').fill(`Live Driver ${suffix}`);
    await page.locator('#drv-lic').fill(`DL-${suffix}`);
    await page.locator('#drv-country').fill('NP');
    await page.locator('#drv-phone').fill('555-0142');
    const createDrvPromise = page.waitForResponse((r) => r.url().endsWith('/api/v1/fleet/drivers') && r.request().method() === 'POST');
    await page.getByRole('button', { name: 'Create Driver' }).click();
    expect((await createDrvPromise).status()).toBe(201);
    await expect(page.getByText(`Driver ${driverCode} created in Draft.`)).toBeVisible({ timeout: 15000 });

    const drvRow = page.locator('tr', { hasText: driverCode });
    await drvRow.getByRole('button', { name: 'Activate' }).click();
    await expect(page.getByText(`Driver ${driverCode} activated.`)).toBeVisible({ timeout: 15000 });

    await drvRow.getByRole('button', { name: 'Edit' }).click();
    await page.locator('#drv-name').fill(`Live Driver ${suffix} Edited`);
    const updateDrvPromise = page.waitForResponse((r) => r.url().includes('/api/v1/fleet/drivers/') && r.request().method() === 'PUT');
    await page.getByRole('button', { name: 'Save Driver' }).click();
    expect((await updateDrvPromise).status()).toBe(200);
    await expect(page.getByText(`Driver ${driverCode} updated.`)).toBeVisible({ timeout: 15000 });

    // 1b. Create & Activate Small Vehicle (1kg max for capacity rejection test) + Large Vehicle (5000kg w/ Default Driver)
    await page.getByRole('tab', { name: /Vehicle Fleet/i }).click();
    await page.getByRole('button', { name: 'New Vehicle' }).click();
    await page.locator('#veh-code').fill(smallVehCode);
    await page.locator('#veh-reg').fill(smallRegNo);
    await page.locator('#veh-weight').fill('1');
    await page.locator('#veh-pkgs').fill('1');
    const createSmVehPromise = page.waitForResponse((r) => r.url().endsWith('/api/v1/fleet/vehicles') && r.request().method() === 'POST');
    await page.getByRole('button', { name: 'Create Vehicle' }).click();
    expect((await createSmVehPromise).status()).toBe(201);
    await expect(page.getByText(`Vehicle ${smallVehCode} created in Draft.`)).toBeVisible({ timeout: 15000 });
    await page.locator('tr', { hasText: smallVehCode }).getByRole('button', { name: 'Activate' }).click();
    await expect(page.getByText(`Vehicle ${smallVehCode} activated.`)).toBeVisible({ timeout: 15000 });

    await page.getByRole('button', { name: 'New Vehicle' }).click();
    await page.locator('#veh-code').fill(largeVehCode);
    await page.locator('#veh-reg').fill(largeRegNo);
    await page.locator('#veh-weight').fill('5000');
    await page.locator('#veh-pkgs').fill('200');
    const drvOptVal = await page.locator('#veh-def-drv option', { hasText: driverCode }).getAttribute('value');
    expect(drvOptVal).toBeTruthy();
    await page.locator('#veh-def-drv').selectOption(drvOptVal!);
    const createLgVehPromise = page.waitForResponse((r) => r.url().endsWith('/api/v1/fleet/vehicles') && r.request().method() === 'POST');
    await page.getByRole('button', { name: 'Create Vehicle' }).click();
    expect((await createLgVehPromise).status()).toBe(201);
    await expect(page.getByText(`Vehicle ${largeVehCode} created in Draft.`)).toBeVisible({ timeout: 15000 });
    const lgVehRow = page.locator('tr', { hasText: largeVehCode });
    await lgVehRow.getByRole('button', { name: 'Activate' }).click();
    await expect(page.getByText(`Vehicle ${largeVehCode} activated.`)).toBeVisible({ timeout: 15000 });

    await lgVehRow.getByRole('button', { name: 'Edit' }).click();
    await page.locator('#veh-make').fill('Hino 500');
    const updateVehPromise = page.waitForResponse((r) => r.url().includes('/api/v1/fleet/vehicles/') && r.request().method() === 'PUT');
    await page.getByRole('button', { name: 'Save Vehicle' }).click();
    expect((await updateVehPromise).status()).toBe(200);
    await expect(page.getByText(`Vehicle ${largeVehCode} updated.`)).toBeVisible({ timeout: 15000 });

    // 1c. Create, Activate & Edit DispatchPolicy requiring Driver, Vehicle, Capacity, Conditional VCTS (blocking)
    await page.getByRole('tab', { name: /Dispatch Policies & VCTS/i }).click();
    await page.getByRole('button', { name: 'New Dispatch Policy' }).click();
    await page.locator('#pol-code').fill(policyCode);
    await page.locator('#pol-name').fill(`Live Policy ${suffix}`);
    await page.locator('#pol-country').fill('NP');
    await page.getByLabel(/Require Driver Profile/i).check();
    await page.getByLabel(/Require Vehicle Assignment/i).check();
    await page.getByLabel(/Enforce Vehicle Capacity/i).check();
    await page.getByLabel(/Enable Conditional Nepal VCTS Readiness/i).check();
    await page.getByLabel(/Block Dispatch on Missing VCTS Data/i).check();
    const createPolPromise = page.waitForResponse((r) => r.url().endsWith('/api/v1/dispatch-policies') && r.request().method() === 'POST');
    await page.getByRole('button', { name: 'Create Policy' }).click();
    expect((await createPolPromise).status()).toBe(201);
    await expect(page.getByText(`Dispatch policy ${policyCode} created in Draft.`)).toBeVisible({ timeout: 15000 });

    const polRow = page.locator('tr', { hasText: policyCode });
    await polRow.getByRole('button', { name: 'Activate' }).click();
    await expect(page.getByText(`Dispatch policy ${policyCode} activated.`)).toBeVisible({ timeout: 15000 });

    await polRow.getByRole('button', { name: 'Edit' }).click();
    await page.locator('#pol-name').fill(`Live Policy ${suffix} Edited`);
    const updatePolPromise = page.waitForResponse((r) => r.url().includes('/api/v1/dispatch-policies/') && r.request().method() === 'PUT');
    await page.getByRole('button', { name: 'Save Policy' }).click();
    expect((await updatePolPromise).status()).toBe(200);
    await expect(page.getByText(`Dispatch policy ${policyCode} updated.`)).toBeVisible({ timeout: 15000 });
  });

  test('2. Operational Acceptance: capacity rejection, fleet + default driver assignment, VCTS missing-data dispatch block, PAN fix, dispatch, public tracking & revoke', async ({ page, browser, request }) => {
    test.setTimeout(180000);
    expect(facNpId).toBeTruthy();
    expect(apexClientId).toBeTruthy();

    await loginLiveUser(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await page.setViewportSize({ width: 1440, height: 900 });

    const loginResp = await request.post('/api/v1/auth/login', {
      data: { email: ADMIN_EMAIL, password: ADMIN_PASSWORD },
    });
    expect(loginResp.ok()).toBe(true);
    const token: string = (await loginResp.json()).accessToken;
    const baseHeaders = { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' };
    const npHeaders = { ...baseHeaders, 'X-Facility-Id': facNpId };
    const tenantNpHeaders = { ...npHeaders, 'X-Tenant-Id': apexClientId };

    // Deterministic prerequisite fixture: ReadyForDispatch 5kg Shipment with Loaded Package, TrackingNumber, and Issued BOL
    const zone = await apiPostJson(request, '/api/v1/warehouse-zones', npHeaders, {
      facilityId: facNpId, zoneCode: `ZN-F42-${suffix}`, name: `F42 Zone ${suffix}`, zoneType: 2,
    });
    const makeLoc = async (code: string, locType: number, isStorable: boolean, isPickable: boolean, isReceiving: boolean) =>
      (await apiPostJson(request, '/api/v1/locations', npHeaders, {
        facilityId: facNpId, zoneId: zone.id, locationCode: code, locationName: code, barcode: `BC-${code}`,
        locationType: locType, isStorable, isPickable, isReceiving, maxWeightKg: 5000, lengthCm: 200, widthCm: 200, heightCm: 200,
      })).id as string;

    const resLocId = await makeLoc(`RES-F42-${suffix}`, 6, true, false, false);
    const pckLocId = await makeLoc(`PCK-F42-${suffix}`, 6, true, true, false);
    const pakLocId = await makeLoc(`PAK-F42-${suffix}`, 12, false, false, false);
    const stgLocId = await makeLoc(`STG-F42-${suffix}`, 8, false, false, false);

    const sup = await apiPostJson(request, '/api/v1/suppliers', npHeaders, {
      clientId: apexClientId, supplierCode: `SUP-F42-${suffix}`, supplierName: `F42 Supplier ${suffix}`,
      country: 'NP', city: 'Kathmandu', postalCode: '44600', addressLine1: '10 Supply Rd',
    });
    const sku = `SKU-F42-${suffix}`;
    const item = await apiPostJson(request, '/api/v1/items', npHeaders, {
      clientId: apexClientId, sku, description: `F42 Heavy Item ${suffix}`, baseUomCode: 'EA',
      unitPrice: 100, unitPriceCurrencyCode: 'NPR', weightKg: 5.0, lengthCm: 20, widthCm: 20, heightCm: 15,
      storageTempClass: 1, hazardClassification: 0, isLotTracked: false, requiresExpiryDate: false,
    });
    const po = await apiPostJson(request, '/api/v1/PurchaseOrders', npHeaders, {
      clientId: apexClientId, facilityId: facNpId, supplierId: sup.id, poNumber: `PO-F42-${suffix}`,
      expectedDeliveryDate: new Date(Date.now() + 86400000).toISOString(),
      lines: [{ lineNumber: 1, itemId: item.id, expectedQty: 5 }],
    });
    await apiPostJson(request, `/api/v1/PurchaseOrders/${po.id}/submit`, npHeaders);

    const asn = await apiPostJson(request, '/api/v1/Asns', npHeaders, {
      clientId: apexClientId, facilityId: facNpId, purchaseOrderId: po.id, asnNumber: `ASN-F42-${suffix}`,
      estimatedArrival: new Date(Date.now() + 86400000).toISOString(),
      lines: [{ purchaseOrderLineId: po.lines[0].id, itemId: item.id, expectedQty: 5 }],
    });
    await apiPostJson(request, `/api/v1/Asns/${asn.id}/in-transit`, npHeaders);
    await apiPostJson(request, `/api/v1/Asns/${asn.id}/arrived`, npHeaders, { arrivedAt: new Date().toISOString() });

    const door = await apiPostJson(request, '/api/v1/dock-doors', npHeaders, {
      facilityId: facNpId, doorNumber: `DD-F42-${suffix}`, doorType: 3,
    });
    const yv = await apiPostJson(request, '/api/v1/yard/check-in', npHeaders, {
      facilityId: facNpId, asnId: asn.id, carrierName: 'NexusExpress', trailerNumber: `TRL-${suffix}`,
    });
    const dockAssign = await apiPostJson(request, '/api/v1/yard/assign-dock', npHeaders, {
      yardVisitId: yv.id, dockDoorId: door.id,
    });
    await apiPostJson(request, `/api/v1/yard/assignments/${dockAssign.id}/confirm-dock`, npHeaders);

    const rcv = await apiPostJson(request, '/api/v1/receiving/sessions/start', npHeaders, {
      facilityId: facNpId, dockDoorId: door.id, yardVisitId: yv.id, asnId: asn.id,
    });
    const lpnCode = `LPN-F42-${suffix}`;
    await apiPostJson(request, `/api/v1/receiving/sessions/${rcv.id}/lines`, npHeaders, {
      receivingSessionId: rcv.id, itemId: item.id, quantityReceived: 5, lpn: lpnCode, asnLineItemId: asn.lines?.[0]?.id,
    });
    const completeRcv = await request.patch(`/api/v1/receiving/sessions/${rcv.id}/complete`, { headers: npHeaders });
    expect(completeRcv.ok()).toBe(true);

    const putTasks: any[] = await apiPostJson(request, '/api/v1/putaway/tasks/generate', npHeaders, { facilityId: facNpId });
    const putTask = putTasks.find((t: any) => t.sourceLpn === lpnCode || t.lpn === lpnCode) || putTasks[0];
    expect(putTask).toBeTruthy();
    await apiPostJson(request, `/api/v1/putaway/tasks/${putTask.id}/confirm`, npHeaders, {
      taskId: putTask.id, scannedLpn: lpnCode, scannedLocationBarcode: `BC-RES-F42-${suffix}`, allowOverride: true,
    });
    await apiPostJson(request, '/api/v1/Inventory/transfer', npHeaders, {
      clientId: apexClientId, facilityId: facNpId, itemId: item.id,
      fromLocationId: resLocId, toLocationId: pckLocId, quantity: 5, reason: 'F42 fixture replenishment',
    });

    const order = await apiPostJson(request, '/api/v1/outbound/orders', tenantNpHeaders, {
      facilityId: facNpId, orderNumber: `ORD-F42-${suffix}`, orderType: 1, priority: 1, serviceLevel: 1, carrierCode: 'SIM-UPS',
      shippingAddress: {
        recipientName: 'Sita Lama', addressLine1: '10 Durbar Marg', city: 'Kathmandu',
        stateOrProvince: 'Bagmati', postalCode: '44600', countryCode: 'NP',
      },
      lines: [{ itemId: item.id, quantityOrdered: 1 }],
    });
    await apiPostJson(request, `/api/v1/outbound/orders/${order.id}/allocate`, tenantNpHeaders, {});

    const wave = await apiPostJson(request, '/api/v1/outbound/pick-waves', npHeaders, {
      request: {
        clientId: apexClientId,
        facilityId: facNpId,
        orderIds: [order.id],
        waveType: 1,
      },
    });
    await apiPostJson(request, `/api/v1/outbound/pick-waves/${wave.id}/release`, npHeaders, {});

    const pickListJson = await (await request.get(`/api/v1/outbound/pick-tasks?facilityId=${facNpId}&pageSize=50`, { headers: npHeaders })).json();
    const pickTask = (pickListJson.items ?? pickListJson).find((t: any) => t.outboundOrderId === order.id);
    expect(pickTask).toBeTruthy();
    await apiPostJson(request, `/api/v1/outbound/pick-tasks/${pickTask.id}/claim`, npHeaders, {});
    const toteLpn = `TOTE-F42-${suffix}`;
    seedPickToteHandlingUnit(apexClientId, facNpId, toteLpn);
    await apiPostJson(request, `/api/v1/outbound/pick-tasks/${pickTask.id}/confirm`, npHeaders, {
      scannedLocationBarcode: `BC-PCK-F42-${suffix}`, scannedItemBarcode: sku, scannedToteLpn: toteLpn, quantity: 1,
    });

    const packSession = await apiPostJson(request, '/api/v1/outbound/packing/sessions/start', npHeaders, {
      facilityId: facNpId, packingStationLocationId: pakLocId, outboundOrderId: order.id,
    });
    const pkg = await apiPostJson(request, '/api/v1/outbound/packing/packages/create', npHeaders, {
      packingSessionId: packSession.sessionId,
    });
    await apiPostJson(request, '/api/v1/outbound/packing/items/pack', npHeaders, {
      packingSessionId: packSession.sessionId, packageId: pkg.packageId,
      scannedToteLpn: toteLpn, scannedItemBarcode: sku, quantity: 1,
    });
    await apiPostJson(request, `/api/v1/outbound/packing/packages/${pkg.packageId}/close`, npHeaders, {
      scaleGrossWeightKg: 5.0,
    });
    await apiPostJson(request, `/api/v1/outbound/packing/sessions/${packSession.sessionId}/complete`, npHeaders, {});
    await apiPostJson(request, '/api/v1/outbound/shipping/labels/generate', npHeaders, {
      packageId: pkg.packageId, carrierCode: 'SIM-UPS', serviceLevel: 1, labelFormat: 'ZPL',
    });

    const shp = await apiPostJson(request, '/api/v1/outbound/shipments', npHeaders, {
      clientId: apexClientId, facilityId: facNpId, carrierCode: 'SIM-UPS', serviceLevel: 1,
    });
    const targetShipmentId: string = shp.shipmentId || shp.id;
    const targetShipmentNumber: string = shp.shipmentNumber;
    const targetPackageId: string = pkg.packageId;

    await apiPostJson(request, `/api/v1/outbound/shipments/${targetShipmentId}/packages`, npHeaders, {
      packageId: targetPackageId,
    });
    await apiPostJson(request, `/api/v1/outbound/shipments/packages/${targetPackageId}/stage`, npHeaders, {
      stagingLocationId: stgLocId,
    });
    await apiPostJson(request, `/api/v1/outbound/shipments/packages/${targetPackageId}/load`, npHeaders, {
      trailerNumber: `TRL-${suffix}`,
    });
    await apiPostJson(request, `/api/v1/outbound/shipments/${targetShipmentId}/bol`, npHeaders, {
      trailerNumber: `TRL-${suffix}`, sealNumber: `SEAL-${suffix}`,
    });

    // 2a. Browser: Capacity Rejection (1kg smallVeh vs 5kg shipment)
    await page.evaluate((id) => localStorage.setItem('nexus_active_facility_id', id), facNpId);
    await page.goto('/app/transportation');
    await expect(page.getByTestId('tab-dispatch-board')).toBeVisible({ timeout: 15000 });
    await page.getByTestId(`assign-fleet-btn-${targetShipmentId}`).click();
    await expect(page.locator('#fleet-vehicle-select')).toBeVisible({ timeout: 10000 });

    const smallVehOpt = await page.locator('#fleet-vehicle-select option', { hasText: smallVehCode }).getAttribute('value');
    expect(smallVehOpt).toBeTruthy();
    await page.locator('#fleet-vehicle-select').selectOption(smallVehOpt!);
    const capRejectPromise = page.waitForResponse((r) => r.url().includes('/assign-fleet') && r.request().method() === 'POST');
    await page.getByRole('button', { name: 'Save Fleet Assignment' }).click();
    expect((await capRejectPromise).status()).toBeGreaterThanOrEqual(400);
    await expect(page.locator('[role="alert"]').filter({ hasText: /capacity|weight|exceed/i }).first()).toBeVisible({ timeout: 10000 });

    // 2b. Browser: Fleet Assignment + Default Driver Auto-Selection (largeVeh -> auto-selects driverCode)
    await page.locator('#fleet-driver-select').selectOption('');
    const largeVehOpt = await page.locator('#fleet-vehicle-select option', { hasText: largeVehCode }).getAttribute('value');
    expect(largeVehOpt).toBeTruthy();
    await page.locator('#fleet-vehicle-select').selectOption(largeVehOpt!);
    await expect(page.locator('#fleet-driver-select')).not.toHaveValue('');
    const assignOkPromise = page.waitForResponse((r) => r.url().includes('/assign-fleet') && r.request().method() === 'POST');
    await page.getByRole('button', { name: 'Save Fleet Assignment' }).click();
    expect((await assignOkPromise).status()).toBe(200);
    await expect(page.getByText(/Fleet and driver assignment persisted/i)).toBeVisible({ timeout: 15000 });

    // 2c. Browser: Nepal VCTS MissingRequiredData evaluation
    const vctsMissingPromise = page.waitForResponse((r) => r.url().includes('/evaluate-vcts') && r.request().method() === 'POST');
    await page.getByTestId(`evaluate-vcts-btn-${targetShipmentId}`).click();
    const vctsMissingResp = await vctsMissingPromise;
    expect(vctsMissingResp.status()).toBe(200);
    const vctsMissingJson = await vctsMissingResp.json();
    expect(vctsMissingJson.status).toBe('MissingRequiredData');
    expect(vctsMissingJson.blocksDispatch).toBe(true);
    await expect(page.getByTestId('dispatch-feedback')).toContainText(/PAN|Missing|VCTS/i, { timeout: 15000 });

    // 2d. Browser: Dispatch Rejection on Missing VCTS Data (/app/outbound/shipping)
    await page.goto('/app/outbound/shipping');
    await expect(page.getByTestId(`shipment-item-${targetShipmentNumber}`)).toBeVisible({ timeout: 15000 });
    await page.getByTestId(`shipment-item-${targetShipmentNumber}`).click();
    await page.getByTestId('open-handover-modal-btn').click();
    await page.getByTestId('handover-driver-name').fill(`Live Driver ${suffix}`);
    await page.getByTestId('handover-driver-signature').fill('SIG-NP-1');
    const dispRejectPromise = page.waitForResponse((r) => r.url().includes('/dispatch') && r.request().method() === 'POST');
    await page.getByTestId('confirm-dispatch-submit-btn').click();
    expect((await dispRejectPromise).status()).toBeGreaterThanOrEqual(400);
    await expect(page.getByTestId('driver-handover-form').locator('[role="alert"]')).toBeVisible({ timeout: 10000 });
    await page.getByTestId('driver-handover-form').getByRole('button', { name: 'Cancel' }).click();

    // 2e. Fixture Correction: Provision Nepal LegalEntity (PAN) & link Facility.DefaultLegalEntityId
    const npLe = await apiPostJson(request, '/api/v1/legal-entities', npHeaders, {
      legalCode: `NPLE${suffix}`,
      legalName: `Nepal Fleet Legal ${suffix}`,
      countryCode: 'NP',
      taxIdentifierType: 1,
      taxRegistrationNumber: '601234567',
      registeredAddressLine1: 'Thapathali 1',
      registeredCity: 'Kathmandu',
      registeredPostalCode: '44600',
      isCbmsMandated: true,
      iroSoftwarePermitRef: 'IRD-E2E-2083',
      defaultCurrencyCode: 'NPR',
    });
    const updateFacResp = await request.put(`/api/v1/facilities/${facNpId}`, {
      headers: baseHeaders,
      data: {
        facilityCode: facNpCode,
        name: `Kathmandu Fleet Hub ${suffix}`,
        addressLine1: 'Ring Road 10',
        city: 'Kathmandu',
        stateOrProvince: 'Bagmati',
        postalCode: '44600',
        countryCode: 'NP',
        timezone: 'Asia/Kathmandu',
        defaultLegalEntityId: npLe.id,
        defaultCurrencyCode: 'NPR',
        isActive: true,
      },
    });
    expect(updateFacResp.ok(), `Update NP Facility HTTP ${updateFacResp.status()}`).toBe(true);

    // 2f. Browser: Re-evaluate VCTS -> ReadyPendingConnector, then Confirm Dispatch -> Dispatched!
    await page.goto('/app/transportation');
    await expect(page.getByTestId(`evaluate-vcts-btn-${targetShipmentId}`)).toBeVisible({ timeout: 15000 });
    const vctsReadyPromise = page.waitForResponse((r) => r.url().includes('/evaluate-vcts') && r.request().method() === 'POST');
    await page.getByTestId(`evaluate-vcts-btn-${targetShipmentId}`).click();
    const vctsReadyResp = await vctsReadyPromise;
    expect(vctsReadyResp.status()).toBe(200);
    const vctsReadyJson = await vctsReadyResp.json();
    expect(vctsReadyJson.status).toBe('ReadyPendingConnector');
    expect(vctsReadyJson.blocksDispatch).toBe(false);
    expect(vctsReadyJson.externalSubmissionPerformed).toBe(false);

    await page.goto('/app/outbound/shipping');
    await page.getByTestId(`shipment-item-${targetShipmentNumber}`).click();
    await page.getByTestId('open-handover-modal-btn').click();
    await page.getByTestId('handover-driver-name').fill(`Live Driver ${suffix}`);
    await page.getByTestId('handover-driver-signature').fill('SIG-NP-OK');
    const dispOkPromise = page.waitForResponse((r) => r.url().includes('/dispatch') && r.request().method() === 'POST');
    await page.getByTestId('confirm-dispatch-submit-btn').click();
    expect((await dispOkPromise).status()).toBe(200);
    await expect(page.getByTestId('shipment-dispatched-banner')).toBeVisible({ timeout: 15000 });

    // 2g. Browser: Unconditional PublicTrackingShare Creation, Anonymous Access, Revocation & Denied Access
    await page.goto('/app/transportation');
    const shareBtn = page.getByTestId(`public-share-btn-${targetPackageId}`);
    await expect(shareBtn).toBeVisible({ timeout: 15000 });
    await shareBtn.click();

    const createSharePromise = page.waitForResponse((r) => r.url().includes('/tracking-shares') && r.request().method() === 'POST');
    await page.getByRole('button', { name: 'Generate 72h Share Link' }).click();
    const shareResp = await createSharePromise;
    expect(shareResp.status()).toBe(201);
    const shareJson = await shareResp.json();
    const publicToken: string = shareJson.publicToken;
    expect(publicToken).toBeTruthy();
    const trackUrl = new URL(`/track/${publicToken}`, page.url()).toString();

    const anonCtx = await browser.newContext();
    const anonPage = await anonCtx.newPage();
    const anonGetPromise = anonPage.waitForResponse((r) => r.url().includes(`/api/v1/public-tracking/${publicToken}`));
    await anonPage.goto(trackUrl);
    expect((await anonGetPromise).status()).toBe(200);
    await expect(anonPage.getByTestId('public-tracking-page')).toBeVisible({ timeout: 15000 });
    await expect(anonPage.getByText(shareJson.trackingNumber)).toBeVisible({ timeout: 15000 });
    await expect(anonPage.getByText(shareJson.maskedRecipientName)).toBeVisible();

    const revokePromise = page.waitForResponse((r) => r.url().includes('/revoke') && r.request().method() === 'POST');
    await page.getByRole('button', { name: 'Revoke' }).first().click();
    expect((await revokePromise).status()).toBe(200);

    const revokedGetPromise = anonPage.waitForResponse((r) => r.url().includes(`/api/v1/public-tracking/${publicToken}`));
    await anonPage.goto(trackUrl);
    expect((await revokedGetPromise).status()).toBe(404);
    await expect(anonPage.getByRole('alert')).toBeVisible({ timeout: 15000 });
    await expect(anonPage.getByText(shareJson.trackingNumber)).toHaveCount(0);
    await anonCtx.close();
  });

  test('3. Responsive layout and Staff, Client, and Driver RBAC boundaries', async ({ page, browser, request }) => {
    test.setTimeout(90000);
    await loginLiveUser(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await page.goto('/app/admin/fleet');
    await expect(page.getByTestId('fleet-policy-admin')).toBeVisible({ timeout: 15000 });
    await page.setViewportSize({ width: 375, height: 812 });
    expect(await page.evaluate(() => document.documentElement.scrollWidth > window.innerWidth + 1)).toBe(false);

    // Client boundary: 403 on Fleet Admin & denied on Outbound Shipping
    const clientCtx = await browser.newContext();
    const clientPage = await clientCtx.newPage();
    await loginLiveUser(clientPage, CLIENT_EMAIL, CLIENT_PASSWORD);
    await clientPage.goto('/app/admin/fleet');
    await expect(clientPage.getByText('403 Forbidden')).toBeVisible({ timeout: 15000 });
    await clientPage.goto('/app/outbound/shipping');
    await expect(clientPage.getByTestId('shipping-access-denied')).toBeVisible({ timeout: 15000 });
    await clientCtx.close();

    // Driver boundary: provision Driver user via API, verify 403 on Admin/Shipping & Courier-only Dispatch workspace
    const loginResp = await request.post('/api/v1/auth/login', {
      data: { email: ADMIN_EMAIL, password: ADMIN_PASSWORD },
    });
    expect(loginResp.ok()).toBe(true);
    const token: string = (await loginResp.json()).accessToken;
    const authHeaders = { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' };
    const drvEmail = `driver.f42.${suffix}@3pllogistics.com`;
    const drvPass = 'Driver123!';
    await apiPostJson(request, '/api/v1/users', authHeaders, {
      email: drvEmail,
      password: drvPass,
      firstName: 'Live',
      lastName: `Driver${suffix}`,
      userType: 3, // UserType.Driver
      assignedFacilityId: null,
      roles: ['Driver'],
    });

    const drvCtx = await browser.newContext();
    const drvPage = await drvCtx.newPage();
    await loginLiveUser(drvPage, drvEmail, drvPass);
    await drvPage.goto('/app/admin/fleet');
    await expect(drvPage.getByText('403 Forbidden')).toBeVisible({ timeout: 15000 });
    await drvPage.goto('/app/outbound/shipping');
    await expect(drvPage.getByTestId('shipping-access-denied')).toBeVisible({ timeout: 15000 });
    await drvPage.goto('/app/transportation');
    await expect(drvPage.getByTestId('tab-courier-handheld')).toBeVisible({ timeout: 15000 });
    await expect(drvPage.getByTestId('tab-dispatch-board')).toHaveCount(0);
    await drvCtx.close();
  });
});
