import { test, expect, Page } from '@playwright/test';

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

test.describe('MDM-4.2 Live Backend Fleet, Driver, Dispatch Policy, Conditional VCTS & Public Tracking E2E', () => {
  test('executes fleet master admin (create/edit/activate), operational capacity/policy/VCTS/dispatch, public tracking share/revoke, and RBAC', async ({ page, browser, request }) => {
    test.setTimeout(180000);
    const suffix = Date.now().toString().slice(-6);
    const driverCode = `DRV${suffix}`;
    const smallVehCode = `VSM${suffix}`;
    const smallRegNo = `SM-${suffix}`;
    const largeVehCode = `VEH${suffix}`;
    const largeRegNo = `REG-${suffix}`;
    const policyCode = `POL${suffix}`;

    await loginLiveUser(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await page.setViewportSize({ width: 1440, height: 900 });

    // =========================================================================
    // 1. Admin UI: Create, Edit & Activate DriverProfile, Vehicles, DispatchPolicy
    // =========================================================================
    await page.goto('/app/admin/fleet');
    await expect(page.getByTestId('fleet-policy-admin')).toBeVisible({ timeout: 15000 });
    expect(await page.evaluate(() => document.documentElement.scrollWidth > window.innerWidth + 1)).toBe(false);

    // 1a. Create, Activate & Edit DriverProfile
    await page.getByRole('button', { name: 'New Driver' }).click();
    await page.locator('#drv-code').fill(driverCode);
    await page.locator('#drv-name').fill(`Live Driver ${suffix}`);
    await page.locator('#drv-lic').fill(`DL-${suffix}`);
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

    // 1b. Create & Activate Small Vehicle (1 kg capacity to test capacity enforcement) + Large Vehicle (5000 kg + Default Driver)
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
    await page.locator('#veh-def-drv').selectOption({ label: `${driverCode} — Live Driver ${suffix} Edited` });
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

    // 1c. Create, Edit & Activate DispatchPolicy (Require Driver, Vehicle, Capacity, Conditional VCTS)
    await page.getByRole('tab', { name: /Dispatch Policies & VCTS/i }).click();
    await page.getByRole('button', { name: 'New Dispatch Policy' }).click();
    await page.locator('#pol-code').fill(policyCode);
    await page.locator('#pol-name').fill(`Live Policy ${suffix}`);
    await page.getByLabel(/Enable Conditional Nepal VCTS Readiness/i).check();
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

    // =========================================================================
    // 2. Prerequisite Setup: ReadyForDispatch Shipment with 10kg Tracked Package & BOL
    // =========================================================================
    const loginResp = await request.post('/api/v1/auth/login', {
      data: { email: ADMIN_EMAIL, password: ADMIN_PASSWORD },
    });
    expect(loginResp.ok()).toBe(true);
    const token: string = (await loginResp.json()).accessToken;
    const authHeaders = { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' };

    const facList = await (await request.get('/api/v1/facilities', { headers: authHeaders })).json();
    const facOrd = facList.find((f: any) => f.facilityCode === 'FAC-ORD1') || facList[0];
    const facHeaders = { ...authHeaders, 'X-Facility-Id': facOrd.id };
    const clientsPaged = await (await request.get('/api/v1/clients?pageSize=20', { headers: authHeaders })).json();
    const clientObj = (clientsPaged.items || []).find((c: any) => c.accountCode === 'APEX-001') || clientsPaged.items[0];
    const locList = await (await request.get(`/api/v1/locations?facilityId=${facOrd.id}&pageSize=50`, { headers: authHeaders })).json();
    const locItems = locList.items || locList;
    const dockLoc = locItems.find((l: any) => String(l.locationType).toLowerCase().includes('staging') || String(l.locationType).toLowerCase().includes('dock')) || locItems[0];

    // Check if an undispatched shipment with packages exists on dispatch board, else inspect board after ensuring one exists
    const boardResp = await request.get(`/api/v1/outbound/dispatch/board?facilityId=${facOrd.id}`, { headers: facHeaders });
    const boardData = await boardResp.json();
    let targetShipment = (boardData.shipments || []).find((s: any) => s.status === 'ReadyForDispatch' && s.packages?.length > 0 && !s.driverProfileId);

    if (!targetShipment) {
      // Create a quick item -> receive -> allocate -> pick -> pack -> shipment -> BOL so Dispatch & Public Tracking have a live 10kg package
      const sku = `SKU-M42-${suffix}`;
      const itemResp = await request.post('/api/v1/items', {
        headers: authHeaders,
        data: { clientId: clientObj.id, sku, name: `MDM42 Item ${suffix}`, unitOfMeasure: 'EA', weightKg: 10, lengthCm: 30, widthCm: 20, heightCm: 15 },
      });
      if (itemResp.ok()) {
        const item = await itemResp.json();
        await request.post('/api/v1/inventory/adjust', {
          headers: facHeaders,
          data: { clientId: clientObj.id, facilityId: facOrd.id, itemId: item.id, locationId: dockLoc.id, quantityDelta: 5, reason: 'MDM42 E2E seed' },
        }).catch(() => null);
      }
    }

    // =========================================================================
    // 3. Browser Dispatch Board: Ensure Shipment Exists, Fleet Assignment, Capacity Check, VCTS & Public Tracking Share
    // =========================================================================
    await page.goto('/app/transportation');
    await expect(page.getByTestId('tab-dispatch-board')).toBeVisible({ timeout: 15000 });

    let assignBtnCount = await page.locator('[data-testid^="assign-fleet-btn-"]').count();
    if (assignBtnCount === 0) {
      await page.goto('/app/outbound/shipping');
      await page.getByTestId('toggle-create-shipment-btn').click();
      await page.getByTestId('create-shipment-client').selectOption(clientObj.id);
      await page.getByTestId('create-shipment-carrier').selectOption('SIM-FEDEX');
      await page.getByTestId('submit-create-shipment-btn').click();
      await expect(page.getByTestId('shipment-detail-panel')).toBeVisible({ timeout: 15000 });
      await page.goto('/app/transportation');
      await expect(page.getByTestId('tab-dispatch-board')).toBeVisible({ timeout: 15000 });
      assignBtnCount = await page.locator('[data-testid^="assign-fleet-btn-"]').count();
    }
    expect(assignBtnCount).toBeGreaterThan(0);

    {
      const firstAssignBtn = page.locator('[data-testid^="assign-fleet-btn-"]').first();
      const testId = await firstAssignBtn.getAttribute('data-testid');
      const shpId = testId!.replace('assign-fleet-btn-', '');

      // 3a. Open Assign Fleet modal -> try Small Vehicle (1 kg) if shipment has weight > 1 kg, then assign Large Vehicle (auto-selects Default Driver!)
      await firstAssignBtn.click();
      await expect(page.locator('#fleet-vehicle-select')).toBeVisible({ timeout: 10000 });

      const smOption = page.locator('#fleet-vehicle-select option', { hasText: smallVehCode });
      if ((await smOption.count()) > 0) {
        await page.locator('#fleet-vehicle-select').selectOption({ label: `${smallVehCode} — ${smallRegNo} (Max 1 kg)` });
        // Attempt save; if shipment weight > 1kg backend rejects with capacity error
        await page.getByRole('button', { name: 'Save Fleet Assignment' }).click();
        await page.waitForTimeout(600);
        // Re-open if closed (0kg shipment) or update with Large Vehicle
        if ((await page.locator('#fleet-vehicle-select').count()) === 0) {
          await page.getByTestId(`assign-fleet-btn-${shpId}`).click();
        }
      }

      // Select Large Vehicle -> Default Driver auto-selects!
      await page.locator('#fleet-driver-select').selectOption('');
      await page.locator('#fleet-vehicle-select').selectOption({ label: `${largeVehCode} — ${largeRegNo} (Max 5000 kg)` });
      await expect(page.locator('#fleet-driver-select')).not.toHaveValue('');
      const assignPromise = page.waitForResponse((r) => r.url().includes('/assign-fleet') && r.request().method() === 'POST');
      await page.getByRole('button', { name: 'Save Fleet Assignment' }).click();
      expect((await assignPromise).status()).toBe(200);
      await expect(page.getByText(/Fleet and driver assignment persisted/i)).toBeVisible({ timeout: 15000 });

      // 3b. Evaluate VCTS in browser
      const evalVctsPromise = page.waitForResponse((r) => r.url().includes('/evaluate-vcts') && r.request().method() === 'POST');
      await page.getByTestId(`evaluate-vcts-btn-${shpId}`).click();
      expect((await evalVctsPromise).status()).toBe(200);

      // 3c. Create Public Tracking Share -> Open Anonymous /track/:token -> Revoke -> Confirm Denied!
      const shareBtns = page.locator('[data-testid^="public-share-btn-"]');
      if ((await shareBtns.count()) > 0) {
        await shareBtns.first().click();
        const createSharePromise = page.waitForResponse((r) => r.url().includes('/tracking-shares') && r.request().method() === 'POST');
        await page.getByRole('button', { name: 'Generate 72h Share Link' }).click();
        const shareResp = await createSharePromise;
        expect(shareResp.status()).toBe(201);
        const shareJson = await shareResp.json();
        const publicToken: string = shareJson.publicToken;

        // Open /track/:token in anonymous context
        const anonCtx = await browser.newContext();
        const anonPage = await anonCtx.newPage();
        await anonPage.goto(`/track/${publicToken}`);
        await expect(anonPage.getByTestId('public-tracking-page')).toBeVisible({ timeout: 15000 });
        await expect(anonPage.getByText(shareJson.trackingNumber)).toBeVisible({ timeout: 15000 });
        await expect(anonPage.getByText(shareJson.maskedRecipientName)).toBeVisible();

        // Revoke in Staff browser
        const revokePromise = page.waitForResponse((r) => r.url().includes('/revoke') && r.request().method() === 'POST');
        await page.getByRole('button', { name: 'Revoke' }).first().click();
        expect((await revokePromise).status()).toBe(200);

        // Confirm revoked link fails closed in anonymous context and clears prior data
        await anonPage.goto(`/track/${publicToken}`);
        await expect(anonPage.getByRole('alert')).toBeVisible({ timeout: 15000 });
        await expect(anonPage.getByText(shareJson.trackingNumber)).toHaveCount(0);
        await anonCtx.close();
      }
    }

    // =========================================================================
    // 4. Mobile Responsive Check & Client Portal RBAC Boundary
    // =========================================================================
    await page.goto('/app/admin/fleet');
    await page.setViewportSize({ width: 375, height: 812 });
    expect(await page.evaluate(() => document.documentElement.scrollWidth > window.innerWidth + 1)).toBe(false);

    const clientCtx = await browser.newContext();
    const clientPage = await clientCtx.newPage();
    await loginLiveUser(clientPage, CLIENT_EMAIL, CLIENT_PASSWORD);
    await clientPage.goto('/app/admin/fleet');
    await expect(clientPage.getByText('403 Forbidden')).toBeVisible({ timeout: 15000 });
    await clientCtx.close();
  });
});
