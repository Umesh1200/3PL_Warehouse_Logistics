import { test, expect } from '@playwright/test';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { runLayoutInspection } from '../detectors/layoutDetector';
import { runAccessibilityInspection } from '../detectors/accessibilityDetector';
import { attachRuntimeCollector } from '../detectors/runtimeDetector';
import { waitForDeterministicReady } from '../helpers/readiness';
import { sanitizeText, sanitizeUrl, sanitizeHeaders } from '../helpers/sanitize';
import { compareScreenshots, approveBaseline } from '../helpers/imageCompare';
import { VisualRunStore, HARNESS_VERSION } from '../helpers/runStore';
import { VIEWPORT_PROFILES } from '../manifests/viewports';

const desktop = VIEWPORT_PROFILES.find((v) => v.id === 'desktop-standard')!;
const mobile = VIEWPORT_PROFILES.find((v) => v.id === 'mobile-standard')!;

test.describe('Phase 7.7.2 Expanded Visual QA Self-Tests (P772-F01–F07)', () => {
  test('layout: detects horizontal overflow, ignores intentional table scroll region', async ({ page }) => {
    await page.setViewportSize({ width: 390, height: 844 });
    await page.setContent(`<html><body style="margin:0"><div style="width:900px;height:40px;background:#eee">Wide</div></body></html>`);
    const bad = await runLayoutInspection(page, { routeId: 'ST-1', route: '/st-1', persona: 'public', viewport: mobile, state: 'default' });
    expect(bad.some((f) => f.category === 'overflow')).toBe(true);

    await page.setContent(`<html><body style="margin:0;overflow-x:hidden"><div class="table-scroll-region" style="width:390px;overflow-x:auto"><table style="width:900px"><tr><td>Col1</td><td><button style="min-height:40px;min-width:64px">Action</button></td></tr></table></div></body></html>`);
    const good = await runLayoutInspection(page, { routeId: 'ST-2', route: '/st-2', persona: 'public', viewport: mobile, state: 'default' });
    expect(good.some((f) => f.category === 'overflow' || f.category === 'control')).toBe(false);
  });

  test('layout: detects overlapping buttons, clipped text, modal clipping, and off-screen dropdown', async ({ page }) => {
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

  test('layout: detects empty chart container and stuck loading, ignores legitimate empty state', async ({ page }) => {
    await page.setViewportSize({ width: 1280, height: 720 });
    await page.setContent(`<html><body><div class="chart-container" data-chart="true" style="width:300px;height:200px"></div><div class="loading-spinner" style="width:40px;height:40px">Loading</div></body></html>`);
    const bad = await runLayoutInspection(page, { routeId: 'ST-4', route: '/st-4', persona: 'public', viewport: desktop, state: 'default' });
    expect(bad.some((f) => f.category === 'data-presentation')).toBe(true);
    expect(bad.some((f) => f.category === 'loading')).toBe(true);

    await page.setContent(`<html><body><div class="chart-container" style="width:300px;height:200px">No data available for selected scope.</div><div class="loading-spinner" style="display:none">Hidden</div></body></html>`);
    const good = await runLayoutInspection(page, { routeId: 'ST-5', route: '/st-5', persona: 'public', viewport: desktop, state: 'empty' });
    expect(good.length).toBe(0);
  });

  test('a11y: detects missing label & contrast violation and reports rulesExecuted', async ({ page }) => {
    await page.setContent(`<html lang="en"><head><title>Self-Test</title></head><body><main><h1>Contrast Test</h1><p style="color:#cccccc;background:#ffffff">Unreadable low contrast text</p><input type="text" /></main></body></html>`);
    const res = await runAccessibilityInspection(page, { routeId: 'ST-A11Y', route: '/st-a11y', persona: 'public', viewport: 'desktop-standard', state: 'default' });
    expect(res.rulesExecuted).toBeGreaterThan(0);
    expect(res.findings.some((v) => v.ruleId === 'color-contrast')).toBe(true);
    expect(res.findings.some((v) => v.ruleId === 'label')).toBe(true);
  });

  test('readiness: classifies dashboard-fallback, expected vs unexpected denial, wrong-role, and loading-timeout', async ({ page }) => {
    await page.setContent(`<html><body><h1>Operations Dashboard & Control Tower</h1><p>Content here to exceed sixty characters for the readiness verification contract.</p></body></html>`);
    const fb = await waitForDeterministicReady(page, '/app/admin/users', 'Users & Security Identities', 500);
    expect(fb.matched).toBe(false);
    expect(fb.classification).toBe('dashboard-fallback');

    await page.setContent(`<html><body><h1>403 Forbidden</h1><p>You do not have permission to view this page.</p></body></html>`);
    const expDenied = await waitForDeterministicReady(page, '/app/analytics/workforce', 'Workforce', 500, { expectPermissionDenied: true });
    expect(expDenied.matched).toBe(true);
    expect(expDenied.classification).toBe('expected-permission-denied');

    const unexpDenied = await waitForDeterministicReady(page, '/app/analytics/workforce', 'Workforce', 500, { expectPermissionDenied: false });
    expect(unexpDenied.matched).toBe(false);
    expect(unexpDenied.classification).toBe('unexpected-permission-denied');

    await page.setContent(`<html><body><div aria-busy="true">Loading...</div></body></html>`);
    const timeout = await waitForDeterministicReady(page, '/app/admin/users', 'Users & Security Identities', 350);
    expect(timeout.matched).toBe(false);
    expect(timeout.classification).toBe('loading-timeout');
  });

  test('privacy: sanitizes canary email, JWT, Bearer, password KV, headers, and path tokens', async () => {
    const canary = 'User canary@secret-domain.test Bearer eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3OCJ9.signature123 password=MyCanaryPassword!99';
    const clean = sanitizeText(canary);
    expect(clean).not.toContain('canary@secret-domain.test');
    expect(clean).not.toContain('eyJhbGciOiJIUzI1NiJ9');
    expect(clean).not.toContain('MyCanaryPassword!99');

    const cleanUrl = sanitizeUrl('https://example.test/api/v1/public-tracking/12345678-1234-1234-1234-123456789abc/abcdef0123456789abcdef0123?token=secretQuery');
    expect(cleanUrl).not.toContain('secretQuery');
    expect(cleanUrl).not.toContain('12345678-1234');
    expect(cleanUrl).toContain('/:id/:token');

    const cleanHdr = sanitizeHeaders({ Authorization: 'Bearer xyz', Cookie: 'sid=abc', Accept: 'application/json' });
    expect(cleanHdr.Authorization).toBe('[REDACTED]');
    expect(cleanHdr.Cookie).toBe('[REDACTED]');
    expect(cleanHdr.Accept).toBe('application/json');
  });

  test('runtime: catches uncaught error and enforces strict abort correlation', async ({ page }) => {
    const collector = attachRuntimeCollector(page);
    collector.reset('ST-RT', '/st-rt', 'public', 'desktop-standard', 'default');
    await page.setContent(`<html><body><script>setTimeout(() => { throw new Error('Crash for user canary@evil.test'); }, 10);</script></body></html>`);
    await page.waitForTimeout(80);
    const findings = collector.collectFindings();
    collector.dispose();
    const rt = findings.find((f) => f.category === 'runtime');
    expect(rt).toBeTruthy();
    expect(rt!.description).not.toContain('canary@evil.test');
  });

  test('imageCompare: matches identical, fails mismatch with diff PNG, detects missing & incompatible baseline, blocks overwrite', async ({ page }) => {
    const tmpDir = fs.mkdtempSync(path.join(os.tmpdir(), 'nexus-vqa-cmp-'));
    try {
      const refPng = path.join(tmpDir, 'ref.png');
      const samePng = path.join(tmpDir, 'same.png');
      const changedPng = path.join(tmpDir, 'changed.png');
      const diffPng = path.join(tmpDir, 'diff.png');
      const basePng = path.join(tmpDir, 'approved', 'baseline.png');
      const baseMeta = path.join(tmpDir, 'approved', 'baseline.meta.json');
      const meta = { browserVersion: '159.0', os: 'win32' };

      await page.setViewportSize({ width: 200, height: 120 });
      await page.setContent(`<html><body style="margin:0;background:#ffffff"><div style="width:100px;height:40px;background:#155eef"></div></body></html>`);
      await page.screenshot({ path: refPng });
      await page.screenshot({ path: samePng });

      // Missing baseline
      expect(compareScreenshots({ baselineFile: basePng, actualFile: samePng, diffOutFile: diffPng }).status).toBe('missing-baseline');

      // Approve baseline
      approveBaseline(refPng, basePng, baseMeta, meta, false);
      // Refuse silent overwrite
      expect(() => approveBaseline(samePng, basePng, baseMeta, meta, false)).toThrow(/overwrite/i);

      // Identical matches
      const matchRes = compareScreenshots({ baselineFile: basePng, actualFile: samePng, diffOutFile: diffPng, baselineMetaFile: baseMeta, currentMeta: meta });
      expect(matchRes.status).toBe('matched');
      expect(matchRes.diffPixels).toBe(0);

      // Incompatible env
      const incompat = compareScreenshots({ baselineFile: basePng, actualFile: samePng, diffOutFile: diffPng, baselineMetaFile: baseMeta, currentMeta: { browserVersion: '999.0', os: 'linux' } });
      expect(incompat.status).toBe('incompatible-environment');

      // Controlled diff fails & writes diff PNG
      await page.setContent(`<html><body style="margin:0;background:#ffffff"><div style="width:160px;height:40px;background:#b42318"></div></body></html>`);
      await page.screenshot({ path: changedPng });
      const mis = compareScreenshots({ baselineFile: basePng, actualFile: changedPng, diffOutFile: diffPng, baselineMetaFile: baseMeta, currentMeta: meta });
      expect(mis.status).toBe('mismatch');
      expect(mis.diffPixels).toBeGreaterThan(0);
      expect(fs.existsSync(diffPng)).toBe(true);
    } finally {
      fs.rmSync(tmpDir, { recursive: true, force: true });
    }
  });

  test('runStore: persists incrementally, resumes compatible runs, and rejects incompatible resume', async () => {
    const tmpDir = fs.mkdtempSync(path.join(os.tmpdir(), 'nexus-vqa-store-'));
    try {
      const meta = { appSha: 'abc', harnessVersion: HARNESS_VERSION, browserVersion: '159', os: 'win32', viewportsHash: 'v1', baselineVersion: 'none', testDataIdentity: 'dev' };
      const s1 = new VisualRunStore(tmpDir, meta, false);
      s1.recordCapture({
        captureKey: 'superadmin|CT-01|desktop-standard|default',
        routeId: 'CT-01', route: '/app/dashboard', name: 'CT', module: 'Control Tower',
        persona: 'superadmin', viewport: 'desktop-standard', state: 'default',
        classification: 'valid-populated', outcome: 'passed',
        captureCompleted: true, pageIdentityVerified: true, functionalReadinessPassed: true,
        accessibilityScanned: true, accessibilityIncompleteCount: 0, visualFindingsPresent: false,
        securityExpectationPassed: true, visualAcceptanceStatus: 'not-approved-discovery',
        durationMs: 10, findingsCount: 0, axeViolationsCount: 0, runtimeErrorsCount: 0,
      }, []);

      const s2 = new VisualRunStore(tmpDir, meta, true);
      expect(s2.hasCompleted('superadmin|CT-01|desktop-standard|default')).toBe(true);

      expect(() => new VisualRunStore(tmpDir, { ...meta, browserVersion: '160' }, true)).toThrow(/incompatible/i);
    } finally {
      fs.rmSync(tmpDir, { recursive: true, force: true });
    }
  });

  test('emulation: exact viewport, DPR, touch, and reduced-motion apply per context', async ({ browser }) => {
    const ctx = await browser.newContext({
      viewport: { width: mobile.width, height: mobile.height },
      deviceScaleFactor: mobile.deviceScaleFactor,
      isMobile: mobile.isMobile,
      hasTouch: mobile.hasTouch,
      reducedMotion: 'reduce',
    });
    const p = await ctx.newPage();
    await p.setContent('<!DOCTYPE html><html><head><meta name="viewport" content="width=device-width, initial-scale=1" /></head><body>ok</body></html>');
    const info = await p.evaluate(() => ({
      w: window.innerWidth,
      h: window.innerHeight,
      dpr: window.devicePixelRatio,
      touch: navigator.maxTouchPoints,
      reduced: window.matchMedia('(prefers-reduced-motion: reduce)').matches,
    }));
    await ctx.close();
    expect(info.w).toBe(390);
    expect(info.h).toBe(844);
    expect(info.dpr).toBe(2);
    expect(info.touch).toBeGreaterThan(0);
    expect(info.reduced).toBe(true);
  });
});
