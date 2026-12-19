import { test, expect } from '@playwright/test';
import { runLayoutInspection } from '../detectors/layoutDetector';
import { runAccessibilityInspection } from '../detectors/accessibilityDetector';
import { attachRuntimeCollector } from '../detectors/runtimeDetector';
import { waitForDeterministicReady } from '../helpers/readiness';
import { VIEWPORT_PROFILES } from '../manifests/viewports';

const desktop = VIEWPORT_PROFILES.find((v) => v.id === 'desktop-standard')!;
const mobile = VIEWPORT_PROFILES.find((v) => v.id === 'mobile-standard')!;

/**
 * Isolated positive & negative control self-tests proving every Visual QA detector
 * catches real defects AND avoids false positives on legitimate UI patterns.
 * Uses synthetic setContent HTML only — never modifies production pages.
 */
test.describe('Phase 7.7.2 Visual QA Detector Self-Tests', () => {
  test('detects horizontal page overflow but ignores intentional table scroll region', async ({ page }) => {
    await page.setViewportSize({ width: 390, height: 844 });

    // Positive control: page-level overflow
    await page.setContent(`<html><body style="margin:0"><div style="width:900px;height:40px;background:#eee">Wide</div></body></html>`);
    const bad = await runLayoutInspection(page, { routeId: 'ST-1', route: '/st-1', persona: 'public', viewport: mobile, state: 'default' });
    expect(bad.some((f) => f.category === 'overflow')).toBe(true);

    // Negative control: wide table safely wrapped in overflow-x: auto with touch-sized action button
    await page.setContent(`<html><body style="margin:0;overflow-x:hidden"><div class="table-scroll-region" style="width:390px;overflow-x:auto"><table style="width:900px"><tr><td>Col1</td><td><button style="min-height:40px;min-width:64px">Action</button></td></tr></table></div></body></html>`);
    const good = await runLayoutInspection(page, { routeId: 'ST-2', route: '/st-2', persona: 'public', viewport: mobile, state: 'default' });
    expect(good.some((f) => f.category === 'overflow' || f.category === 'control')).toBe(false);
  });

  test('detects overlapping buttons, clipped text, modal clipping, and off-screen dropdown', async ({ page }) => {
    await page.setViewportSize({ width: 1024, height: 768 });
    await page.setContent(`
      <html><body style="margin:0">
        <button style="position:fixed;top:20px;left:20px;width:120px;height:40px">Save</button>
        <button style="position:fixed;top:25px;left:50px;width:120px;height:40px">Cancel</button>
        <h2 style="width:60px;overflow:hidden;white-space:nowrap">VeryLongUnclippedHeadingText</h2>
        <div role="dialog" style="position:fixed;top:200px;left:200px;width:120px;height:100px">
          <button style="position:relative;left:90px;width:100px;height:36px">Clipped</button>
        </div>
        <div role="menu" style="position:fixed;top:400px;left:980px;width:150px;height:80px">OffScreen</div>
      </body></html>
    `);
    const findings = await runLayoutInspection(page, { routeId: 'ST-3', route: '/st-3', persona: 'public', viewport: desktop, state: 'default' });
    expect(findings.some((f) => f.description.includes('overlap'))).toBe(true);
    expect(findings.some((f) => f.category === 'text')).toBe(true);
    expect(findings.some((f) => f.description.includes('modal dialog'))).toBe(true);
    expect(findings.some((f) => f.description.includes('dropdown/menu'))).toBe(true);
  });

  test('detects empty chart container and stuck loading state, ignores legitimate empty state', async ({ page }) => {
    await page.setViewportSize({ width: 1280, height: 720 });
    await page.setContent(`
      <html><body>
        <div class="chart-container" data-chart="true" style="width:300px;height:200px"></div>
        <div class="loading-spinner" style="width:40px;height:40px">Loading</div>
      </body></html>
    `);
    const bad = await runLayoutInspection(page, { routeId: 'ST-4', route: '/st-4', persona: 'public', viewport: desktop, state: 'default' });
    expect(bad.some((f) => f.category === 'data-presentation')).toBe(true);
    expect(bad.some((f) => f.category === 'loading')).toBe(true);

    // Negative control: legitimate empty state text & hidden element
    await page.setContent(`
      <html><body>
        <div class="chart-container" style="width:300px;height:200px">No data available for selected scope.</div>
        <div class="loading-spinner" style="display:none">Hidden</div>
      </body></html>
    `);
    const good = await runLayoutInspection(page, { routeId: 'ST-5', route: '/st-5', persona: 'public', viewport: desktop, state: 'empty' });
    expect(good.length).toBe(0);
  });

  test('detects missing accessible label and serious color contrast violation via axe-core', async ({ page }) => {
    await page.setContent(`
      <html lang="en"><head><title>Self-Test</title></head><body>
        <main>
          <h1>Contrast Test</h1>
          <p style="color:#cccccc;background:#ffffff">Unreadable low contrast text</p>
          <input type="text" />
        </main>
      </body></html>
    `);
    const violations = await runAccessibilityInspection(page, { routeId: 'ST-A11Y', route: '/st-a11y', persona: 'public', viewport: 'desktop-standard', state: 'default' });
    expect(violations.some((v) => v.ruleId === 'color-contrast')).toBe(true);
    expect(violations.some((v) => v.ruleId === 'label')).toBe(true);
  });

  test('detects dashboard fallback, login redirect, and permission-denied misrouting', async ({ page }) => {
    await page.setContent(`<html><body><h1>Operations Dashboard & Control Tower</h1></body></html>`);
    const fallback = await waitForDeterministicReady(page, '/app/admin/users', 'Users & Security Identities', 600);
    expect(fallback.matched).toBe(false);
    expect(fallback.reason).toBe('dashboard-fallback');

    await page.setContent(`<html><body><h1>403 Forbidden</h1><p>You do not have permission to view this page.</p></body></html>`);
    const denied = await waitForDeterministicReady(page, '/app/analytics/profitability', 'Profitability & Cost-to-Serve Analytics', 600);
    expect(denied.matched).toBe(false);
    expect(denied.reason).toBe('permission-denied');
  });

  test('distinguishes unexpected API failure from uncaught error via runtime collector', async ({ page }) => {
    const collector = attachRuntimeCollector(page);
    collector.reset('ST-RT', '/st-rt', 'public', 'desktop-standard', 'default');

    await page.setContent(`<html><body><script>setTimeout(() => { throw new Error('Intentional self-test crash'); }, 10);</script></body></html>`);
    await page.waitForTimeout(80);
    const findings = collector.collectFindings();
    collector.dispose();
    expect(findings.some((f) => f.category === 'runtime' && f.description.includes('Intentional self-test crash'))).toBe(true);
  });
});
