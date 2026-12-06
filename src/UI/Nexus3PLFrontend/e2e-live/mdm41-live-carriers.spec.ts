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

test.describe('MDM-4.1 Live Backend Carrier, Service, Zone & Rate Masters E2E', () => {
  test('configures CarrierMaster -> Service -> ShippingZone -> Rule -> RateAgreement -> Dynamic Quote & verifies RBAC', async ({ page, browser }) => {
    const suffix = Date.now().toString().slice(-6);
    const carrierCode = `CAR${suffix}`;
    const zoneCode = `ZN${suffix}`;
    const agreeCode = `AGR${suffix}`;

    await loginLiveUser(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await page.setViewportSize({ width: 1440, height: 900 });

    await page.goto('/app/admin/carriers');
    await expect(page.getByTestId('carrier-master-admin')).toBeVisible({ timeout: 15000 });

    // 1. Create & Activate CarrierMaster
    await page.getByRole('button', { name: 'New Carrier' }).click();
    await page.locator('#cm-code').fill(carrierCode);
    await page.locator('#cm-name').fill(`Live E2E Carrier ${suffix}`);
    await page.locator('#cm-curr').fill('USD');
    const createCarPromise = page.waitForResponse((r) => r.url().endsWith('/api/v1/carriers') && r.request().method() === 'POST');
    await page.getByRole('button', { name: 'Create Carrier' }).click();
    const createCarResp = await createCarPromise;
    expect(createCarResp.status(), `CreateCarrier HTTP ${createCarResp.status()}: ${await createCarResp.text()}`).toBe(201);
    await expect(page.getByText(`Carrier ${carrierCode} created in Draft.`)).toBeVisible({ timeout: 15000 });

    await page.getByRole('button', { name: 'Activate' }).first().click();
    await expect(page.getByText(`Carrier ${carrierCode} activated.`)).toBeVisible({ timeout: 15000 });

    // 2. Add Service
    await page.getByRole('button', { name: 'Add Service' }).click();
    await page.locator('#svc-code').fill(`EXP${suffix}`);
    await page.locator('#svc-name').fill('Express Air');
    await page.locator('#svc-level').selectOption('2');
    await page.getByRole('button', { name: 'Add Service' }).last().click();
    await expect(page.getByText('Carrier service added.')).toBeVisible({ timeout: 15000 });

    // 3. Create Shipping Zone & Rule
    await page.getByRole('tab', { name: /Shipping Zones & Rules/i }).click();
    await page.getByRole('button', { name: 'New Zone' }).click();
    await page.locator('#zn-code').fill(zoneCode);
    await page.locator('#zn-name').fill(`Metro Zone ${suffix}`);
    await page.locator('#zn-country').fill('US');
    await page.getByRole('button', { name: 'Create Zone' }).click();
    await expect(page.getByText(`Shipping zone ${zoneCode} created.`)).toBeVisible({ timeout: 15000 });

    await page.getByRole('button', { name: 'Add Rule' }).click();
    await page.locator('#zr-country').fill('US');
    await page.locator('#zr-postal').fill('606');
    await page.getByRole('button', { name: 'Add Rule' }).last().click();
    await expect(page.getByText('Shipping zone rule added.')).toBeVisible({ timeout: 15000 });

    // 4. Create Carrier Rate Agreement
    await page.getByRole('tab', { name: /Carrier Rate Agreements/i }).click();
    await page.getByRole('button', { name: 'New Rate Agreement' }).click();
    await page.locator('#ag-code').fill(agreeCode);
    await page.locator('#ag-name').fill(`Rate Agreement ${suffix}`);
    await page.locator('#ag-rate').fill('25');
    await page.locator('#ag-curr').fill('USD');
    await page.getByRole('button', { name: 'Create Agreement' }).click();
    await expect(page.getByText(`Carrier rate agreement ${agreeCode} created.`)).toBeVisible({ timeout: 15000 });

    // 5. Dynamic Quote & Zone Resolution
    await page.getByRole('tab', { name: /Dynamic Quote & Zone Resolution/i }).click();
    await page.locator('#q-carrier').selectOption(carrierCode);
    await page.locator('#q-country').fill('US');
    await page.locator('#q-postal').fill('60601');
    await page.locator('#q-weight').fill('4');
    const quotePromise = page.waitForResponse((r) => r.url().endsWith('/api/v1/carriers/resolve-quote') && r.request().method() === 'POST');
    await page.getByRole('button', { name: 'Resolve Quotes' }).click();
    const quoteResp = await quotePromise;
    const quoteText = await quoteResp.text();
    expect(quoteResp.status(), `ResolveQuote HTTP ${quoteResp.status()}: ${quoteText}`).toBe(200);
    const quoteJson = JSON.parse(quoteText);
    expect(quoteJson.resolvedZone?.zoneCode).toBe(zoneCode);
    expect(quoteJson.quotes.length).toBeGreaterThanOrEqual(1);
    expect(quoteJson.quotes[0].agreementCode).toBe(agreeCode);
    expect(Number(quoteJson.quotes[0].totalAmount)).toBe(100);

    // 6. Client Portal RBAC boundary check
    const clientCtx = await browser.newContext();
    const clientPage = await clientCtx.newPage();
    await loginLiveUser(clientPage, CLIENT_EMAIL, CLIENT_PASSWORD);
    await clientPage.goto('/app/admin/carriers');
    await expect(clientPage.getByText('403 Forbidden')).toBeVisible({ timeout: 15000 });
    await clientCtx.close();
  });
});
