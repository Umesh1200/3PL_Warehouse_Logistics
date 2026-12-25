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

test.describe.serial('MDM-5.1 Live Backend Integration Hub, Credential Vault & Outbox/DLQ E2E', () => {
  const suffix = Date.now().toString().slice(-6);
  const connCode = `INT${suffix}`;
  let connectionId = '';

  test('1. Admin UI: connection lifecycle, credential vault store & overlap rotation (zero plaintext), and external code mapping', async ({ page }) => {
    test.setTimeout(120000);
    await loginLiveUser(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await page.setViewportSize({ width: 1440, height: 900 });

    await page.goto('/app/admin/integrations');
    await expect(page.getByTestId('integration-hub-admin')).toBeVisible({ timeout: 15000 });
    await expect(page.getByTestId('vault-health-banner')).toBeVisible({ timeout: 15000 });
    expect(await page.evaluate(() => document.documentElement.scrollWidth > window.innerWidth + 1)).toBe(false);

    // 1a. Create, Activate & Edit IntegrationConnection
    await page.getByTestId('new-connection-btn').click();
    await page.locator('#conn-code').fill(connCode);
    await page.locator('#conn-name').fill(`Live ERP ${suffix}`);
    await page.locator('#conn-provider').fill('SAP');
    await page.locator('#conn-endpoint').fill('https://sandbox.erp.example.test/api');
    const createConnPromise = page.waitForResponse((r) => r.url().endsWith('/api/v1/integrations/connections') && r.request().method() === 'POST');
    await page.getByRole('button', { name: 'Create Connection' }).click();
    const createConnResp = await createConnPromise;
    expect(createConnResp.status()).toBe(201);
    connectionId = (await createConnResp.json()).id;
    await expect(page.getByText(`Connection ${connCode} created in Draft.`)).toBeVisible({ timeout: 15000 });

    const connRow = page.locator('tr', { hasText: connCode });
    const actPromise = page.waitForResponse((r) => r.url().includes(`/connections/${connectionId}/activate`) && r.request().method() === 'POST');
    await connRow.getByRole('button', { name: 'Activate' }).click();
    expect((await actPromise).status()).toBe(200);
    await expect(page.getByText(`Connection ${connCode} activated.`)).toBeVisible({ timeout: 15000 });

    await connRow.getByRole('button', { name: 'Edit' }).click();
    await page.locator('#conn-name').fill(`Live ERP ${suffix} Edited`);
    const updPromise = page.waitForResponse((r) => r.url().includes(`/connections/${connectionId}`) && r.request().method() === 'PUT');
    await page.getByRole('button', { name: 'Save Connection' }).click();
    expect((await updPromise).status()).toBe(200);
    await expect(page.getByText(`Connection ${connCode} updated.`)).toBeVisible({ timeout: 15000 });

    // 1b. Credential Vault: Store secret -> Masked preview only -> Rotate with overlap -> Audit trail
    await page.getByTestId('tab-credentials').click();
    await page.locator('#vault-conn-select').selectOption(connectionId);

    const secretV1 = `live-vault-v1-${suffix}-7788`;
    await page.getByTestId('store-credential-btn').click();
    await page.locator('#cred-name').fill('API_KEY');
    await page.locator('#cred-secret').fill(secretV1);
    const storePromise = page.waitForResponse((r) => r.url().endsWith(`/connections/${connectionId}/credentials`) && r.request().method() === 'POST');
    await page.getByRole('button', { name: 'Vault Secret' }).click();
    const storeResp = await storePromise;
    expect(storeResp.status()).toBe(201);
    const storeText = await storeResp.text();
    expect(storeText).not.toContain(secretV1);
    await expect(page.getByRole('cell', { name: '****7788', exact: true })).toBeVisible({ timeout: 15000 });

    const secretV2 = `live-vault-v2-${suffix}-9900`;
    await page.getByTestId('rotate-credential-btn').click();
    await page.locator('#rot-name').fill('API_KEY');
    await page.locator('#rot-secret').fill(secretV2);
    await page.locator('#rot-overlap').fill('24');
    await page.locator('#rot-reason').fill('Scheduled zero-downtime key rotation');
    const rotPromise = page.waitForResponse((r) => r.url().includes(`/connections/${connectionId}/credentials/rotate`) && r.request().method() === 'POST');
    await page.getByRole('button', { name: 'Rotate Secret' }).click();
    const rotResp = await rotPromise;
    expect(rotResp.status()).toBe(200);
    expect(await rotResp.text()).not.toContain(secretV2);
    await expect(page.getByRole('cell', { name: '****9900', exact: true })).toBeVisible({ timeout: 15000 });
    await expect(page.getByText('RotatingOverlap').first()).toBeVisible({ timeout: 15000 });

    // 1c. External Code Mapping creation
    await page.getByTestId('tab-mappings').click();
    await page.locator('#map-conn-select').selectOption(connectionId);
    await page.getByTestId('new-mapping-btn').click();
    await page.locator('#map-internal').fill(`SKU-INT-${suffix}`);
    await page.locator('#map-external').fill(`ERP-MAT-${suffix}`);
    const mapPromise = page.waitForResponse((r) => r.url().endsWith(`/connections/${connectionId}/mappings`) && r.request().method() === 'POST');
    await page.getByRole('button', { name: 'Create Mapping' }).click();
    expect((await mapPromise).status()).toBe(201);
    await expect(page.getByText(`ERP-MAT-${suffix}`)).toBeVisible({ timeout: 15000 });

    // 1d. MDM-5.2 External Connectors catalog tab renders D2/D5 gated contracts from live API
    await page.getByTestId('tab-connectors').click();
    const catalogPanel = page.getByTestId('connectors-catalog-panel');
    await expect(catalogPanel).toBeVisible({ timeout: 15000 });
    await expect(catalogPanel.getByText('D2-IRD-CBMS', { exact: true })).toBeVisible({ timeout: 15000 });
    await expect(catalogPanel.getByText('D2-DRI-VCTS', { exact: true })).toBeVisible({ timeout: 15000 });
    await expect(catalogPanel.getByText('D2-NRB-FX', { exact: true })).toBeVisible({ timeout: 15000 });
  });

  test('2. Outbox & DLQ: failed event transitions to DeadLettered, confirmed manual Replay succeeds', async ({ page, request }) => {
    test.setTimeout(120000);
    expect(connectionId).toBeTruthy();
    await loginLiveUser(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await page.setViewportSize({ width: 1440, height: 900 });

    // Prerequisite API fixture: enqueue deterministic fail_until_replay outbox event
    const loginResp = await request.post('/api/v1/auth/login', {
      data: { email: ADMIN_EMAIL, password: ADMIN_PASSWORD },
    });
    expect(loginResp.ok()).toBe(true);
    const token: string = (await loginResp.json()).accessToken;
    const authHeaders = { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' };

    const eventKey = `EVT-M51-${suffix}`;
    const enqResp = await request.post('/api/v1/integrations/outbox/enqueue', {
      headers: authHeaders,
      data: {
        integrationConnectionId: connectionId,
        eventType: 'OrderExported',
        idempotencyKey: `idemp-m51-${suffix}`,
        eventKey,
        payloadJson: JSON.stringify({ simulateOutcome: 'fail_until_replay', orderRef: `ORD-${suffix}` }),
        maxAttempts: 1,
      },
    });
    expect(enqResp.status()).toBe(201);

    await page.goto('/app/admin/integrations');
    await expect(page.getByTestId('tab-outbox')).toBeVisible({ timeout: 15000 });
    await page.getByTestId('tab-outbox').click();
    await expect(page.getByTestId(`outbox-row-${eventKey}`)).toBeVisible({ timeout: 15000 });

    // Sweep 1 -> transitions to DeadLettered
    const sweep1Promise = page.waitForResponse((r) => r.url().includes('/outbox/process-batch') && r.request().method() === 'POST');
    await page.getByTestId('process-outbox-batch-btn').click();
    expect((await sweep1Promise).status()).toBe(200);
    await expect(page.getByTestId(`outbox-row-${eventKey}`)).toContainText('DeadLettered', { timeout: 15000 });

    // Confirmed DLQ Replay via ConfirmActionModal (scoped to modal dialog — excludes sidebar search)
    await page.getByTestId(`replay-outbox-btn-${eventKey}`).click();
    await page.getByRole('dialog').getByRole('textbox').fill('Upstream schema fixed; authorized operator replay');
    const replayPromise = page.waitForResponse((r) => r.url().includes('/replay') && r.request().method() === 'POST');
    await page.getByRole('button', { name: 'Confirm Replay' }).click();
    expect((await replayPromise).status()).toBe(200);
    await expect(page.getByTestId(`outbox-row-${eventKey}`)).toContainText('Pending', { timeout: 15000 });

    // Sweep 2 -> transitions to Succeeded
    const sweep2Promise = page.waitForResponse((r) => r.url().includes('/outbox/process-batch') && r.request().method() === 'POST');
    await page.getByTestId('process-outbox-batch-btn').click();
    expect((await sweep2Promise).status()).toBe(200);
    await expect(page.getByTestId(`outbox-row-${eventKey}`)).toContainText('Succeeded', { timeout: 15000 });
  });

  test('3. Responsive layout and Client / Driver authorization boundaries', async ({ page, browser, request }) => {
    test.setTimeout(90000);
    await loginLiveUser(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await page.goto('/app/admin/integrations');
    await expect(page.getByTestId('integration-hub-admin')).toBeVisible({ timeout: 15000 });
    await page.setViewportSize({ width: 375, height: 812 });
    expect(await page.evaluate(() => document.documentElement.scrollWidth > window.innerWidth + 1)).toBe(false);

    // Client without integration permissions -> 403 Forbidden
    const clientCtx = await browser.newContext();
    const clientPage = await clientCtx.newPage();
    await loginLiveUser(clientPage, CLIENT_EMAIL, CLIENT_PASSWORD);
    await clientPage.goto('/app/admin/integrations');
    await expect(clientPage.getByText('403 Forbidden')).toBeVisible({ timeout: 15000 });
    await clientCtx.close();

    // Driver strictly blocked -> integrations-forbidden (403 Forbidden)
    const loginResp = await request.post('/api/v1/auth/login', {
      data: { email: ADMIN_EMAIL, password: ADMIN_PASSWORD },
    });
    expect(loginResp.ok()).toBe(true);
    const token: string = (await loginResp.json()).accessToken;
    const authHeaders = { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' };
    const drvEmail = `driver.m51.${suffix}@3pllogistics.com`;
    const drvPass = 'Driver123!';
    const createDrv = await request.post('/api/v1/users', {
      headers: authHeaders,
      data: {
        email: drvEmail,
        password: drvPass,
        firstName: 'M51',
        lastName: `Driver${suffix}`,
        userType: 3,
        assignedFacilityId: null,
        roles: ['Driver'],
      },
    });
    expect(createDrv.ok()).toBe(true);

    const drvCtx = await browser.newContext();
    const drvPage = await drvCtx.newPage();
    await loginLiveUser(drvPage, drvEmail, drvPass);
    await drvPage.goto('/app/admin/integrations');
    await expect(drvPage.getByTestId('integrations-forbidden')).toBeVisible({ timeout: 15000 });
    await drvCtx.close();
  });
});
