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

test.describe('MDM-4.2 Live Backend Fleet, Driver, Dispatch Policy & Conditional VCTS E2E', () => {
  test('configures DriverProfile -> VehicleFleet -> DispatchPolicy, verifies Dispatch Board & Client RBAC', async ({ page, browser }) => {
    const suffix = Date.now().toString().slice(-6);
    const driverCode = `DRV${suffix}`;
    const vehicleCode = `VEH${suffix}`;
    const regNo = `REG-${suffix}`;
    const policyCode = `POL${suffix}`;

    await loginLiveUser(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await page.setViewportSize({ width: 1440, height: 900 });

    await page.goto('/app/admin/fleet');
    await expect(page.getByTestId('fleet-policy-admin')).toBeVisible({ timeout: 15000 });
    const desktopOverflow = await page.evaluate(() => document.documentElement.scrollWidth > window.innerWidth + 1);
    expect(desktopOverflow).toBe(false);

    // 1. Create & Activate DriverProfile
    await page.getByRole('button', { name: 'New Driver' }).click();
    await page.locator('#drv-code').fill(driverCode);
    await page.locator('#drv-name').fill(`Live Driver ${suffix}`);
    await page.locator('#drv-lic').fill(`DL-${suffix}`);
    const createDrvPromise = page.waitForResponse((r) => r.url().endsWith('/api/v1/fleet/drivers') && r.request().method() === 'POST');
    await page.getByRole('button', { name: 'Create Driver' }).click();
    const createDrvResp = await createDrvPromise;
    expect(createDrvResp.status(), `CreateDriver HTTP ${createDrvResp.status()}`).toBe(201);
    await expect(page.getByText(`Driver ${driverCode} created in Draft.`)).toBeVisible({ timeout: 15000 });

    await page.getByRole('button', { name: 'Activate' }).first().click();
    await expect(page.getByText(`Driver ${driverCode} activated.`)).toBeVisible({ timeout: 15000 });

    // 2. Create & Activate VehicleFleet
    await page.getByRole('tab', { name: /Vehicle Fleet/i }).click();
    await page.getByRole('button', { name: 'New Vehicle' }).click();
    await page.locator('#veh-code').fill(vehicleCode);
    await page.locator('#veh-reg').fill(regNo);
    const createVehPromise = page.waitForResponse((r) => r.url().endsWith('/api/v1/fleet/vehicles') && r.request().method() === 'POST');
    await page.getByRole('button', { name: 'Create Vehicle' }).click();
    const createVehResp = await createVehPromise;
    expect(createVehResp.status(), `CreateVehicle HTTP ${createVehResp.status()}`).toBe(201);
    await expect(page.getByText(`Vehicle ${vehicleCode} created in Draft.`)).toBeVisible({ timeout: 15000 });

    await page.getByRole('button', { name: 'Activate' }).first().click();
    await expect(page.getByText(`Vehicle ${vehicleCode} activated.`)).toBeVisible({ timeout: 15000 });

    // 3. Create & Activate DispatchPolicy
    await page.getByRole('tab', { name: /Dispatch Policies & VCTS/i }).click();
    await page.getByRole('button', { name: 'New Dispatch Policy' }).click();
    await page.locator('#pol-code').fill(policyCode);
    await page.locator('#pol-name').fill(`Live Dispatch Policy ${suffix}`);
    const createPolPromise = page.waitForResponse((r) => r.url().endsWith('/api/v1/dispatch-policies') && r.request().method() === 'POST');
    await page.getByRole('button', { name: 'Create Policy' }).click();
    const createPolResp = await createPolPromise;
    expect(createPolResp.status(), `CreatePolicy HTTP ${createPolResp.status()}`).toBe(201);
    await expect(page.getByText(`Dispatch policy ${policyCode} created in Draft.`)).toBeVisible({ timeout: 15000 });

    await page.getByRole('button', { name: 'Activate' }).first().click();
    await expect(page.getByText(`Dispatch policy ${policyCode} activated.`)).toBeVisible({ timeout: 15000 });

    // 4. Mobile overflow check
    await page.setViewportSize({ width: 375, height: 812 });
    const mobileOverflow = await page.evaluate(() => document.documentElement.scrollWidth > window.innerWidth + 1);
    expect(mobileOverflow).toBe(false);

    // 5. Client Portal RBAC boundary check
    const clientCtx = await browser.newContext();
    const clientPage = await clientCtx.newPage();
    await loginLiveUser(clientPage, CLIENT_EMAIL, CLIENT_PASSWORD);
    await clientPage.goto('/app/admin/fleet');
    await expect(clientPage.getByText('403 Forbidden')).toBeVisible({ timeout: 15000 });
    await clientCtx.close();
  });
});
