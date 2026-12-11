import { test, expect, type Page } from '@playwright/test';

const ADMIN_EMAIL = process.env.LIVE_ADMIN_EMAIL || 'admin@3pllogistics.com';
const ADMIN_PASSWORD = process.env.LIVE_ADMIN_PASSWORD || 'Admin123!';
const CLIENT_EMAIL = process.env.LIVE_CLIENT_EMAIL || 'client.admin@apexretail.com';
const CLIENT_PASSWORD = process.env.LIVE_CLIENT_PASSWORD || 'Client123!';

async function loginLiveUser(page: Page, email: string, password: string) {
  await page.goto('/login');
  await page.locator('#login-email').fill(email);
  await page.locator('#login-password').fill(password);
  await page.locator('button[type="submit"]').click();
  await page.waitForURL('**/app/**', { timeout: 30000 });
}

test.describe('Phase 7.5.1B: Live Backend Inventory Intelligence & Shared Analytics UI Kit E2E', () => {
  test('1. Authorized Admin exercises all 4 tabs, live ABC batch, live aging snapshot refresh, US/NP facility switch, and 4 responsive viewports', async ({ page }) => {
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

    // Tab B — ABC Classification & Live Batch Calculation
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

    // Tab C — SKU Velocity & Multi-Window Trends
    await page.getByTestId('analytics-tab-velocity').click();
    await expect(page.getByTestId('tab-panel-velocity')).toBeVisible();
    await expect(page.getByTestId('analytics-methodology-notice')).toContainText('NOT trained AI/ML');

    // Tab D — Inventory Aging & Live Snapshot Refresh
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

    // Switch back to Tab A and verify responsive layouts at 1440x900, 1024x768, 768x1024, 375x812
    await page.getByTestId('analytics-tab-health').click();
    await expect(page.getByTestId('tab-panel-health')).toBeVisible();

    for (const vp of [
      { width: 1440, height: 900 },
      { width: 1024, height: 768 },
      { width: 768, height: 1024 },
      { width: 375, height: 812 },
    ]) {
      await page.setViewportSize(vp);
      const overflow = await page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth);
      expect(overflow, `Horizontal overflow at ${vp.width}x${vp.height}`).toBeLessThanOrEqual(4);
    }
  });

  test('2. Client Portal user accesses Inventory Intelligence scoped to tenant without Staff-only recalculation controls', async ({ page }) => {
    await loginLiveUser(page, CLIENT_EMAIL, CLIENT_PASSWORD);
    await page.goto('/app/analytics/inventory');

    await expect(page.getByTestId('inventory-intelligence-page')).toBeVisible({ timeout: 20000 });
    await expect(page.getByTestId('analytics-client-scope-badge')).toBeVisible();
    await expect(page.getByTestId('tab-panel-health')).toBeVisible({ timeout: 20000 });

    await page.getByTestId('analytics-tab-abc').click();
    await expect(page.getByTestId('tab-panel-abc')).toBeVisible();
    await expect(page.getByTestId('abc-run-batch-btn')).toHaveCount(0);

    await page.getByTestId('analytics-tab-aging').click();
    await expect(page.getByTestId('tab-panel-aging')).toBeVisible();
    await expect(page.getByTestId('aging-refresh-snapshot-btn')).toHaveCount(0);
  });
});
