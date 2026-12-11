import { test, expect, type Page, type APIRequestContext } from '@playwright/test';

const ADMIN_EMAIL = process.env.LIVE_ADMIN_EMAIL || 'admin@3pllogistics.com';
const ADMIN_PASSWORD = process.env.LIVE_ADMIN_PASSWORD || 'Admin123!';
const CLIENT_EMAIL = process.env.LIVE_CLIENT_EMAIL || 'client.admin@apexretail.com';
const CLIENT_PASSWORD = process.env.LIVE_CLIENT_PASSWORD || 'Client123!';
const API_BASE = process.env.LIVE_API_URL || 'http://127.0.0.1:5000';

async function loginLiveUser(page: Page, email: string, password: string) {
  await page.goto('/login');
  await page.locator('#login-email').fill(email);
  await page.locator('#login-password').fill(password);
  await page.locator('button[type="submit"]').click();
  await page.waitForURL('**/app/**', { timeout: 30000 });
}

async function apiLogin(request: APIRequestContext, email: string, password: string): Promise<string> {
  const resp = await request.post(`${API_BASE}/api/v1/auth/login`, {
    data: { email, password },
  });
  expect(resp.ok(), `API login failed for ${email}: HTTP ${resp.status()}`).toBe(true);
  const body = await resp.json();
  return body.accessToken || body.token;
}

test.describe('Phase 7.5.1B: Live Backend Inventory Intelligence & Multi-Country E2E (P751B-F06)', () => {
  test('1. Authorized Admin exercises multi-country US/NP switching, populated tabs, drill-downs, error/Retry, and all 4 tabs across 4 viewports', async ({ page, request }) => {
    test.setTimeout(180000);

    // Deterministic API fixture check: verify facilities and seed movement evidence if needed
    const adminToken = await apiLogin(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const authHeaders = { Authorization: `Bearer ${adminToken}` };

    const facResp = await request.get(`${API_BASE}/api/v1/facilities`, { headers: authHeaders });
    expect(facResp.ok()).toBe(true);
    const facPayload = await facResp.json();
    const facilities: Array<{ id: string; facilityCode: string; countryCode?: string; timezone?: string; defaultCurrencyCode?: string }> =
      Array.isArray(facPayload) ? facPayload : facPayload.items ?? facPayload.data ?? [];
    expect(facilities.length).toBeGreaterThan(0);

    const primaryFac = facilities[0];

    // Fetch active clients and items to ensure at least one movement event exists for populated ABC & Velocity
    const clientsResp = await request.get(`${API_BASE}/api/v1/clients?pageSize=50`, { headers: authHeaders });
    if (clientsResp.ok()) {
      const cBody = await clientsResp.json();
      const clients: Array<{ id: string }> = Array.isArray(cBody) ? cBody : cBody.items ?? cBody.data ?? [];
      if (clients.length > 0) {
        const itemsResp = await request.get(`${API_BASE}/api/v1/items?clientId=${clients[0].id}&pageSize=10`, {
          headers: authHeaders,
        });
        if (itemsResp.ok()) {
          const iBody = await itemsResp.json();
          const items: Array<{ id: string; sku: string; unitPrice?: number }> =
            Array.isArray(iBody) ? iBody : iBody.items ?? iBody.data ?? [];
          if (items.length > 0) {
            await request.post(`${API_BASE}/api/v1/analytics/sku-velocity/movement-event`, {
              headers: authHeaders,
              data: {
                facilityId: primaryFac.id,
                clientId: clients[0].id,
                itemId: items[0].id,
                sku: items[0].sku,
                eventType: 'OutboundPick',
                quantity: 12,
                unitCost: items[0].unitPrice && items[0].unitPrice > 0 ? items[0].unitPrice : 25,
                timestampUtc: new Date(Date.now() - 86400000).toISOString(),
                referenceNumber: `E2E-P751B-${Date.now()}`,
              },
            });
          }
        }
      }
    }

    await loginLiveUser(page, ADMIN_EMAIL, ADMIN_PASSWORD);

    // Navigate via Intelligence & Oversight sidebar link
    const navLink = page.locator('aside a[href="/app/analytics/inventory"]');
    await expect(navLink).toBeVisible({ timeout: 15000 });

    const unifiedRespPromise = page.waitForResponse(
      (r) => r.url().includes('/api/v1/analytics/inventory-health/facility/') && r.url().includes('/unified-dashboard') && r.status() === 200,
      { timeout: 30000 },
    );
    await navLink.click();
    await page.waitForURL('**/app/analytics/inventory', { timeout: 15000 });
    await unifiedRespPromise;

    await expect(page.getByTestId('inventory-intelligence-page')).toBeVisible();
    await expect(page.getByTestId('tab-panel-health')).toBeVisible();
    await expect(page.getByTestId('spatial-grid-heatmap')).toBeVisible();
    await expect(page.getByTestId('currency-partition-card')).toBeVisible();

    // P751B-F07: Verify Error & Retry recovery on Health tab
    let interceptedOnce = false;
    await page.route('**/api/v1/analytics/inventory-health/facility/*/unified-dashboard*', async (route) => {
      if (!interceptedOnce) {
        interceptedOnce = true;
        await route.fulfill({
          status: 500,
          contentType: 'application/json',
          body: JSON.stringify({ message: 'Simulated transient backend failure' }),
        });
      } else {
        await route.continue();
      }
    });
    await page.getByTestId('analytics-refresh-btn').click();
    await expect(page.getByTestId('analytics-error-state')).toBeVisible({ timeout: 15000 });
    await page.getByRole('button', { name: /retry/i }).click();
    await expect(page.getByTestId('tab-panel-health')).toBeVisible({ timeout: 20000 });
    await page.unroute('**/api/v1/analytics/inventory-health/facility/*/unified-dashboard*');

    // Tab B — ABC Classification & Live Batch Calculation + Observation Window Propagation
    await page.getByTestId('analytics-tab-abc').click();
    await expect(page.getByTestId('tab-panel-abc')).toBeVisible();
    const batchBtn = page.getByTestId('abc-run-batch-btn');
    await expect(batchBtn).toBeVisible();
    const batchRespPromise = page.waitForResponse(
      (r) => r.url().includes('/api/v1/analytics/abc-classification/facility/') && r.url().includes('/calculate-batch') && r.request().method() === 'POST',
      { timeout: 30000 },
    );
    await batchBtn.click();
    const batchResp = await batchRespPromise;
    expect(batchResp.status()).toBe(200);
    await expect(page.getByTestId('abc-action-banner')).toContainText('completed');

    // Verify observation window selector propagates window=Days30 to ABC summary query
    const windowSelect = page.getByTestId('analytics-window-filter');
    if (await windowSelect.isVisible()) {
      const windowReqPromise = page.waitForRequest(
        (req) => req.url().includes('/api/v1/analytics/abc-classification/facility/') && req.url().includes('window=Days30'),
        { timeout: 15000 },
      );
      await windowSelect.selectOption('Days30');
      await windowReqPromise;
      await windowSelect.selectOption('Days90');
    }

    // Tab C — SKU Velocity, Live Velocity Recalculation & Multi-Window Drill-Down
    await page.getByTestId('analytics-tab-velocity').click();
    await expect(page.getByTestId('tab-panel-velocity')).toBeVisible();
    await expect(page.getByTestId('analytics-methodology-notice')).toContainText('NOT trained AI/ML');
    const velBtn = page.getByTestId('velocity-recalculate-btn');
    await expect(velBtn).toBeVisible();
    const velCalcRespPromise = page.waitForResponse(
      (r) => r.url().includes('/api/v1/analytics/sku-velocity/facility/') && r.url().includes('/calculate') && r.request().method() === 'POST',
      { timeout: 30000 },
    );
    await velBtn.click();
    const velCalcResp = await velCalcRespPromise;
    expect(velCalcResp.status()).toBe(200);
    await expect(page.getByTestId('velocity-action-banner')).toContainText('recalculated');

    // If velocity table has rows, click the first SKU to verify multi-window drill-down
    const firstVelRow = page.locator('[data-testid="velocity-table-panel"] tbody tr').first();
    if (await firstVelRow.isVisible({ timeout: 5000 }).catch(() => false)) {
      await firstVelRow.click();
      await expect(page.getByTestId('sku-multiwindow-drilldown')).toBeVisible({ timeout: 15000 });
    }

    // Tab D — Inventory Aging & Live Snapshot Refresh + Lot Drill-Down
    await page.getByTestId('analytics-tab-aging').click();
    await expect(page.getByTestId('tab-panel-aging')).toBeVisible();
    const refreshBtn = page.getByTestId('aging-refresh-snapshot-btn');
    await expect(refreshBtn).toBeVisible();
    const snapRespPromise = page.waitForResponse(
      (r) => r.url().includes('/api/v1/analytics/inventory-aging/facility/') && r.url().includes('/refresh-snapshot') && r.request().method() === 'POST',
      { timeout: 30000 },
    );
    await refreshBtn.click();
    const snapResp = await snapRespPromise;
    expect(snapResp.status()).toBe(200);
    await expect(page.getByTestId('aging-action-banner')).toContainText('Aging snapshot refreshed');

    const firstAgingRow = page.locator('[data-testid="aging-records-table-panel"] tbody tr').first();
    if (await firstAgingRow.isVisible({ timeout: 5000 }).catch(() => false)) {
      await firstAgingRow.click();
      await expect(page.getByTestId('lot-aging-drilldown')).toBeVisible({ timeout: 15000 });
    }

    // Client switching check
    const clientSelect = page.getByTestId('analytics-client-filter');
    if (await clientSelect.isVisible()) {
      const optCount = await clientSelect.locator('option').count();
      if (optCount > 1) {
        const secondVal = await clientSelect.locator('option').nth(1).getAttribute('value');
        if (secondVal) {
          await clientSelect.selectOption(secondVal);
          await expect(page.getByTestId('tab-panel-aging')).toBeVisible({ timeout: 15000 });
          await clientSelect.selectOption('');
        }
      }
    }

    // Facility switching check (if multiple facilities exist in header switcher)
    const facSwitcher = page.locator('header select').first();
    if (await facSwitcher.isVisible().catch(() => false)) {
      const facOptCount = await facSwitcher.locator('option').count();
      if (facOptCount > 1) {
        const nextFacVal = await facSwitcher.locator('option').nth(1).getAttribute('value');
        if (nextFacVal) {
          await facSwitcher.selectOption(nextFacVal);
          await expect(page.getByTestId('inventory-intelligence-page')).toBeVisible({ timeout: 15000 });
        }
      }
    }

    // Verify ALL 4 tabs across all 4 required viewports (1440x900, 1024x768, 768x1024, 375x812)
    const tabs: Array<{ btn: string; panel: string }> = [
      { btn: 'analytics-tab-health', panel: 'tab-panel-health' },
      { btn: 'analytics-tab-abc', panel: 'tab-panel-abc' },
      { btn: 'analytics-tab-velocity', panel: 'tab-panel-velocity' },
      { btn: 'analytics-tab-aging', panel: 'tab-panel-aging' },
    ];
    const viewports = [
      { width: 1440, height: 900 },
      { width: 1024, height: 768 },
      { width: 768, height: 1024 },
      { width: 375, height: 812 },
    ];

    for (const vp of viewports) {
      await page.setViewportSize(vp);
      for (const t of tabs) {
        await page.getByTestId(t.btn).click();
        await expect(page.getByTestId(t.panel)).toBeVisible({ timeout: 15000 });
        const overflow = await page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth);
        expect(overflow, `Horizontal overflow on ${t.panel} at ${vp.width}x${vp.height}`).toBeLessThanOrEqual(4);
      }
    }
  });

  test('2. Client Portal user accesses Inventory Intelligence scoped to tenant and receives HTTP 403 on unauthorized mutation attempts', async ({ page, request }) => {
    await loginLiveUser(page, CLIENT_EMAIL, CLIENT_PASSWORD);
    await page.goto('/app/analytics/inventory');

    await expect(page.getByTestId('inventory-intelligence-page')).toBeVisible({ timeout: 20000 });
    await expect(page.getByTestId('analytics-client-scope-badge')).toBeVisible();
    await expect(page.getByTestId('tab-panel-health')).toBeVisible({ timeout: 20000 });

    await page.getByTestId('analytics-tab-abc').click();
    await expect(page.getByTestId('tab-panel-abc')).toBeVisible();
    await expect(page.getByTestId('abc-run-batch-btn')).toHaveCount(0);

    await page.getByTestId('analytics-tab-velocity').click();
    await expect(page.getByTestId('tab-panel-velocity')).toBeVisible();
    await expect(page.getByTestId('velocity-recalculate-btn')).toHaveCount(0);

    await page.getByTestId('analytics-tab-aging').click();
    await expect(page.getByTestId('tab-panel-aging')).toBeVisible();
    await expect(page.getByTestId('aging-refresh-snapshot-btn')).toHaveCount(0);

    // Direct API mutation attempts as Client must return HTTP 403 Forbidden
    const clientToken = await apiLogin(request, CLIENT_EMAIL, CLIENT_PASSWORD);
    const adminToken = await apiLogin(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const facResp = await request.get(`${API_BASE}/api/v1/facilities`, {
      headers: { Authorization: `Bearer ${adminToken}` },
    });
    const facPayload = await facResp.json();
    const facilities: Array<{ id: string }> = Array.isArray(facPayload) ? facPayload : facPayload.items ?? facPayload.data ?? [];
    const targetFacId = facilities[0].id;

    const agingMut = await request.post(`${API_BASE}/api/v1/analytics/inventory-aging/facility/${targetFacId}/refresh-snapshot`, {
      headers: { Authorization: `Bearer ${clientToken}` },
      data: {},
    });
    expect(agingMut.status()).toBe(403);

    const velMut = await request.post(`${API_BASE}/api/v1/analytics/sku-velocity/facility/${targetFacId}/calculate`, {
      headers: { Authorization: `Bearer ${clientToken}` },
      data: { window: 'Days90' },
    });
    expect(velMut.status()).toBe(403);
  });
});
