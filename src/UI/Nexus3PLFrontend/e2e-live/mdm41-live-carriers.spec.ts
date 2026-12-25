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
    const serviceCode = `EXP${suffix}`;
    const zoneCode = `ZN${suffix}`;
    const agreeCode = `AGR${suffix}`;

    await loginLiveUser(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await page.setViewportSize({ width: 1440, height: 900 });

    await page.goto('/app/admin/carriers');
    await expect(page.getByTestId('carrier-master-admin')).toBeVisible({ timeout: 15000 });
    const desktopOverflow = await page.evaluate(() => document.documentElement.scrollWidth > window.innerWidth + 1);
    expect(desktopOverflow).toBe(false);

    // 1. Create & Activate CarrierMaster
    await page.getByRole('button', { name: 'New Carrier' }).click();
    await page.locator('#cm-code').fill(carrierCode);
    await page.locator('#cm-name').fill(`Live E2E Carrier ${suffix}`);
    await page.locator('#cm-curr').fill('USD');
    const createCarPromise = page.waitForResponse((r) => r.url().endsWith('/api/v1/carriers') && r.request().method() === 'POST');
    await page.getByRole('button', { name: 'Create Carrier' }).click();
    const createCarResp = await createCarPromise;
    const createCarText = await createCarResp.text();
    expect(createCarResp.status(), `CreateCarrier HTTP ${createCarResp.status()}: ${createCarText}`).toBe(201);
    const createdCarrier = JSON.parse(createCarText);
    await expect(page.getByText(`Carrier ${carrierCode} created in Draft.`)).toBeVisible({ timeout: 15000 });

    await page.getByRole('button', { name: 'Activate' }).first().click();
    await expect(page.getByText(`Carrier ${carrierCode} activated.`)).toBeVisible({ timeout: 15000 });

    // 2. Add Service
    await page.getByRole('button', { name: 'Add Service' }).click();
    await page.locator('#svc-code').fill(serviceCode);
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
    const createZonePromise = page.waitForResponse((r) => r.url().endsWith('/api/v1/shipping-zones') && r.request().method() === 'POST');
    await page.getByRole('button', { name: 'Create Zone' }).click();
    const createZoneResp = await createZonePromise;
    const createZoneText = await createZoneResp.text();
    expect(createZoneResp.status(), `CreateZone HTTP ${createZoneResp.status()}: ${createZoneText}`).toBe(201);
    const createdZone = JSON.parse(createZoneText);
    await expect(page.getByText(`Shipping zone ${zoneCode} created.`)).toBeVisible({ timeout: 15000 });

    await page.getByRole('button', { name: 'Add Rule' }).click();
    await page.locator('#zr-country').fill('US');
    await page.locator('#zr-postal').fill('606');
    await page.getByRole('button', { name: 'Add Rule' }).last().click();
    await expect(page.getByText('Shipping zone rule added.')).toBeVisible({ timeout: 15000 });

    // 4. Create Carrier Rate Agreement
    await page.getByRole('tab', { name: /Carrier Rate Agreements/i }).click();
    await page.getByRole('button', { name: 'New Rate Agreement' }).click();
    await page.locator('#ag-carrier').selectOption(createdCarrier.id);
    await page.locator('#ag-code').fill(agreeCode);
    await page.locator('#ag-name').fill(`Rate Agreement ${suffix}`);
    await page.locator('#ag-rate').fill('25');
    await page.locator('#ag-curr').fill('USD');
    await page.locator('#ag-uom').selectOption('KG');
    await page.locator('#ag-service-level').selectOption('2');
    await page.locator('#ag-zone').selectOption(createdZone.id);

    await expect(page.locator('#ag-carrier')).toHaveValue(createdCarrier.id);
    await expect(page.locator('#ag-code')).toHaveValue(agreeCode);
    await expect(page.locator('#ag-name')).toHaveValue(`Rate Agreement ${suffix}`);
    await expect(page.locator('#ag-rate')).toHaveValue('25');
    await expect(page.locator('#ag-curr')).toHaveValue('USD');
    await expect(page.locator('#ag-uom')).toHaveValue('KG');
    await expect(page.locator('#ag-service-level')).toHaveValue('2');
    await expect(page.locator('#ag-zone')).toHaveValue(createdZone.id);

    const invalidFields = await page.evaluate(() => {
      const form = document.querySelector('#ag-curr')?.closest('form');
      if (!form) return ['Agreement form not found'];
      return Array.from(form.elements)
        .filter((el): el is HTMLInputElement | HTMLSelectElement => el instanceof HTMLInputElement || el instanceof HTMLSelectElement)
        .filter((el) => !el.checkValidity())
        .map((el) => `${el.id || el.name}: ${el.validationMessage} (value="${el.value}")`);
    });
    expect(invalidFields, `Invalid agreement form fields: ${invalidFields.join('; ')}`).toEqual([]);

    const createAgreePromise = page.waitForResponse((r) => r.url().endsWith('/api/v1/carrier-rate-agreements') && r.request().method() === 'POST');
    await page.getByRole('button', { name: 'Create Agreement' }).click();
    const createAgreeResp = await createAgreePromise;
    const createAgreeText = await createAgreeResp.text();
    expect(createAgreeResp.status(), `CreateAgreement HTTP ${createAgreeResp.status()}: ${createAgreeText}`).toBe(201);
    const createdAgreement = JSON.parse(createAgreeText);
    expect(createdAgreement.carrierMasterId).toBe(createdCarrier.id);
    expect(createdAgreement.shippingZoneId).toBe(createdZone.id);
    expect(['NextDayAir', 2]).toContain(createdAgreement.carrierServiceLevel);
    expect(createdAgreement.currency).toBe('USD');
    expect(Number(createdAgreement.baseRate)).toBe(25);
    expect(createdAgreement.unitOfMeasure).toBe('KG');
    expect(createdAgreement.isActive).toBe(true);
    expect(createdAgreement.effectiveFromUtc).toBeTruthy();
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
    const matchedQuote = quoteJson.quotes.find(
      (q: { carrierCode: string; serviceCode: string }) => q.carrierCode === carrierCode && q.serviceCode === serviceCode,
    );
    expect(matchedQuote).toBeDefined();
    expect(matchedQuote.agreementId).toBe(createdAgreement.id);
    expect(matchedQuote.agreementCode).toBe(agreeCode);
    expect(matchedQuote.isSimulatedFallback).toBe(false);
    expect(matchedQuote.currency).toBe('USD');
    expect(Number(matchedQuote.totalAmount)).toBe(100);

    // 5b. Mobile layout overflow check
    await page.setViewportSize({ width: 375, height: 812 });
    const mobileOverflow = await page.evaluate(() => document.documentElement.scrollWidth > window.innerWidth + 1);
    expect(mobileOverflow).toBe(false);

    // 6. Client Portal RBAC boundary check
    const clientCtx = await browser.newContext();
    const clientPage = await clientCtx.newPage();
    await loginLiveUser(clientPage, CLIENT_EMAIL, CLIENT_PASSWORD);
    await clientPage.goto('/app/admin/carriers');
    await expect(clientPage.getByText('403 Forbidden')).toBeVisible({ timeout: 15000 });
    await clientCtx.close();
  });
});
