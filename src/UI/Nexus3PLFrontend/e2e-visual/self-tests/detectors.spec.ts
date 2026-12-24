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
import { computeGlobalCoverage } from '../helpers/coverage';
import { RouteCaptureResult } from '../helpers/types';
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

  test('readiness: distinguishes shell-only, blocking error, component-level Restricted, wrong-role, redirect, fallback', async ({ page }) => {
    // 1. Heading with shell-only content (no table/tabs/form inside main)
    await page.setContent(`<html><body><main><h1>Users & Security Identities</h1></main></body></html>`);
    const shellOnly = await waitForDeterministicReady(page, '/app/admin/users', 'Users & Security Identities', 450, { profile: 'admin-mdm' });
    expect(shellOnly.matched).toBe(false);
    expect(shellOnly.functionalReadinessPassed).toBe(false);

    // 2. Heading with blocking API error
    await page.setContent(`<html><body><main><h1>Users & Security Identities</h1><p>Something went wrong loading data.</p></main></body></html>`);
    const blocked = await waitForDeterministicReady(page, '/app/admin/users', 'Users & Security Identities', 450, { profile: 'admin-mdm', approvedAliases: ['blank'] });
    expect(blocked.matched).toBe(false);
    expect(blocked.classification).toBe('api-failure');

    // 3. Legitimate component-level "Restricted" KPI card must NOT classify page as permission-denied
    await page.setContent(`<html><body><main><h1>Operations Dashboard & Control Tower</h1><div class="card">Labor Velocity: Restricted</div><div class="card">Orders: 12</div><div>a</div><div>b</div><div>c</div><div>d</div><div>Long descriptive dashboard content here to exceed the threshold cleanly.</div></main></body></html>`);
    const redactedOk = await waitForDeterministicReady(page, '/app/dashboard', 'Operations Dashboard & Control Tower', 500, { profile: 'dashboard', approvedAliases: ['blank'] });
    expect(redactedOk.matched).toBe(true);
    expect(redactedOk.classification).toBe('valid-populated');

    // 4. Dashboard fallback
    await page.setContent(`<html><body><main><h1>Operations Dashboard & Control Tower</h1><p>Content here.</p></main></body></html>`);
    const fb = await waitForDeterministicReady(page, '/app/admin/users', 'Users & Security Identities', 450);
    expect(fb.matched).toBe(false);
    expect(fb.classification).toBe('dashboard-fallback');

    // 5. Explicit page-level denial (expected vs unexpected)
    await page.setContent(`<html><body><main><h1>403 Forbidden</h1><p>You do not have permission to view this page.</p></main></body></html>`);
    const expDenied = await waitForDeterministicReady(page, '/app/analytics/workforce', 'Workforce', 450, { expectPermissionDenied: true });
    expect(expDenied.matched).toBe(true);
    expect(expDenied.classification).toBe('expected-permission-denied');

    const unexpDenied = await waitForDeterministicReady(page, '/app/analytics/workforce', 'Workforce', 450, { expectPermissionDenied: false });
    expect(unexpDenied.matched).toBe(false);
    expect(unexpDenied.classification).toBe('unexpected-permission-denied');

    // 6. Wrong role: restricted persona reached authorized business page
    await page.setContent(`<html><body><main><h1>Workforce & Labor Productivity Intelligence</h1><div role="tablist"><button>Overview</button></div></main></body></html>`);
    const wrongRole = await waitForDeterministicReady(page, '/app/analytics/workforce', 'Workforce & Labor Productivity Intelligence', 450, { expectPermissionDenied: true, approvedAliases: ['blank'] });
    expect(wrongRole.matched).toBe(false);
    expect(wrongRole.classification).toBe('wrong-role');

    // 7. Loading timeout
    await page.setContent(`<html><body><main><div aria-busy="true">Loading...</div></main></body></html>`);
    const timeout = await waitForDeterministicReady(page, '/app/admin/users', 'Users & Security Identities', 350);
    expect(timeout.matched).toBe(false);
    expect(timeout.classification).toBe('loading-timeout');
  });

  test('readiness (P775-R01): enforces settled Control Tower and Inventory Balances states', async ({ page }) => {
    // 1. Dashboard skeleton rejected
    await page.setContent(`<html><body><main><h1>Operations Dashboard & Control Tower</h1><div class="skeleton-line"></div><div class="skeleton-kpi"></div><div>x</div><div>y</div><div>z</div><div>w</div><div>Long dashboard shell content placeholder text to surpass threshold cleanly.</div></main></body></html>`);
    const dashSkel = await waitForDeterministicReady(page, '/app/dashboard', 'Operations Dashboard & Control Tower', 400, { profile: 'dashboard', approvedAliases: ['blank'] });
    expect(dashSkel.matched).toBe(false);
    expect(dashSkel.classification).toBe('loading-timeout');
    expect(dashSkel.reasonDetail).toContain('skeleton');

    // 2. Transient "Loading facilities" / "Default Hub" rejected
    await page.setContent(`<html><body><header>Loading facilities...</header><main><h1>Operations Dashboard & Control Tower</h1><div>Default Hub</div><div>a</div><div>b</div><div>c</div><div>d</div><div>e</div><div>Long dashboard content placeholder text to surpass threshold cleanly.</div></main></body></html>`);
    const dashFac = await waitForDeterministicReady(page, '/app/dashboard', 'Operations Dashboard & Control Tower', 400, { profile: 'dashboard', approvedAliases: ['blank'] });
    expect(dashFac.matched).toBe(false);
    expect(dashFac.classification).toBe('loading-timeout');
    expect(dashFac.reasonDetail).toContain('facility');

    // 3. Inventory loading text rejected
    await page.setContent(`<html><body><main><h1>Stock on Hand & Inventory Ledger</h1><p>Loading real-time stock balances...</p></main></body></html>`);
    const invLoad = await waitForDeterministicReady(page, '/app/inventory/stock', 'Stock on Hand & Inventory Ledger', 400, { profile: 'operations', approvedAliases: ['blank'] });
    expect(invLoad.matched).toBe(false);
    expect(invLoad.classification).toBe('loading-timeout');
    expect(invLoad.reasonDetail).toContain('inventory loading');

    // 4. Populated dashboard accepted
    await page.setContent(`<html><body><header>FAC-KTM1 — Kathmandu Fulfillment</header><main><h1>Operations Dashboard & Control Tower</h1><div>Inbound: 12 pallets</div><div>Putaway: 8 tasks</div><div>Picking: 45 units</div><div>Orders: 10</div><div>Utilization: 68%</div><div>Live telemetry synchronized cleanly.</div></main></body></html>`);
    const dashLive = await waitForDeterministicReady(page, '/app/dashboard', 'Operations Dashboard & Control Tower', 500, { profile: 'dashboard', approvedAliases: ['blank'] });
    expect(dashLive.matched).toBe(true);
    expect(dashLive.classification).toBe('valid-populated');

    // 5. Resolved unavailable projections accepted
    await page.setContent(`<html><body><header>FAC-KTM1 — Kathmandu Fulfillment</header><main><h1>Operations Dashboard & Control Tower</h1><div>PROJECTIONS UNAVAILABLE</div><div>Snapshot Not Synchronized</div><div>a</div><div>b</div><div>c</div><div>d</div><div>Resolved dashboard telemetry state with unavailable projections.</div></main></body></html>`);
    const dashUnavail = await waitForDeterministicReady(page, '/app/dashboard', 'Operations Dashboard & Control Tower', 500, { profile: 'dashboard', approvedAliases: ['blank'] });
    expect(dashUnavail.matched).toBe(true);
    expect(dashUnavail.classification).toBe('valid-empty');

    // 6. Verified zero accepted
    await page.setContent(`<html><body><header>FAC-KTM1 — Kathmandu Fulfillment</header><main><h1>Operations Dashboard & Control Tower</h1><div>Verified Zero</div><div>0 pallets</div><div>0 tasks</div><div>a</div><div>b</div><div>c</div><div>Resolved zero-activity operational day with confirmed telemetry.</div></main></body></html>`);
    const dashZero = await waitForDeterministicReady(page, '/app/dashboard', 'Operations Dashboard & Control Tower', 500, { profile: 'dashboard', approvedAliases: ['blank'] });
    expect(dashZero.matched).toBe(true);
    expect(dashZero.classification).toBe('valid-empty');

    // 7. Populated inventory accepted
    await page.setContent(`<html><body><header>FAC-KTM1 — Kathmandu Fulfillment</header><main><h1>Stock on Hand & Inventory Ledger</h1><table><tbody><tr><td>SKU-1</td><td>60</td></tr></tbody></table></main></body></html>`);
    const invPop = await waitForDeterministicReady(page, '/app/inventory/stock', 'Stock on Hand & Inventory Ledger', 500, { profile: 'operations', approvedAliases: ['blank'] });
    expect(invPop.matched).toBe(true);
    expect(invPop.classification).toBe('valid-populated');

    // 8. Legitimate empty inventory accepted
    await page.setContent(`<html><body><header>FAC-KTM1 — Kathmandu Fulfillment</header><main><h1>Stock on Hand & Inventory Ledger</h1><p>No inventory records match the current filter.</p></main></body></html>`);
    const invEmpty = await waitForDeterministicReady(page, '/app/inventory/stock', 'Stock on Hand & Inventory Ledger', 500, { profile: 'operations', approvedAliases: ['blank'] });
    expect(invEmpty.matched).toBe(true);
    expect(invEmpty.classification).toBe('valid-empty');
  });

  test('runtime: enforces filterHash, facility, ordering, replacement status, and epoch isolation on real aborts', async ({ page }) => {
    const collector = attachRuntimeCollector(page);

    // Case A: Same scope + same filter + LATER 200 replacement + destinationReady -> suppressed
    let callCount = 0;
    await page.route('http://mock.local/api/v1/items*', async (route) => {
      callCount += 1;
      if (callCount === 1) return route.abort('aborted');
      return route.fulfill({ status: 200, contentType: 'application/json', body: '[]' });
    });
    collector.reset('ST-C1', '/st-c1', 'public', 'desktop-standard', 'default');
    await page.setContent(`<html><body><script>
      (async () => {
        try { await fetch('http://mock.local/api/v1/items?facilityId=f1&clientId=c1&status=Active'); } catch {}
        await fetch('http://mock.local/api/v1/items?facilityId=f1&clientId=c1&status=Active');
      })();
    </script></body></html>`);
    await page.waitForTimeout(120);
    collector.markNavigationComplete(true);
    expect(collector.collectFindings().filter((f) => f.id.startsWith('ABORT-')).length).toBe(0);

    // Case B: Different filter value -> MUST STILL BE FLAGGED
    callCount = 0;
    await page.unroute('http://mock.local/api/v1/items*');
    await page.route('http://mock.local/api/v1/items*', async (route) => {
      callCount += 1;
      if (callCount === 1) return route.abort('aborted');
      return route.fulfill({ status: 200, contentType: 'application/json', body: '[]' });
    });
    collector.reset('ST-C2', '/st-c2', 'public', 'desktop-standard', 'default');
    await page.setContent(`<html><body><script>
      (async () => {
        try { await fetch('http://mock.local/api/v1/items?facilityId=f1&clientId=c1&status=Active'); } catch {}
        await fetch('http://mock.local/api/v1/items?facilityId=f1&clientId=c1&status=Inactive');
      })();
    </script></body></html>`);
    await page.waitForTimeout(120);
    collector.markNavigationComplete(true);
    expect(collector.collectFindings().filter((f) => f.id.startsWith('ABORT-')).length).toBe(1);

    // Case C: Prior 200 success followed by abort -> MUST STILL BE FLAGGED
    callCount = 0;
    await page.unroute('http://mock.local/api/v1/items*');
    await page.route('http://mock.local/api/v1/items*', async (route) => {
      callCount += 1;
      if (callCount === 1) return route.fulfill({ status: 200, contentType: 'application/json', body: '[]' });
      return route.abort('aborted');
    });
    collector.reset('ST-C3', '/st-c3', 'public', 'desktop-standard', 'default');
    await page.setContent(`<html><body><script>
      (async () => {
        await fetch('http://mock.local/api/v1/items?facilityId=f1&clientId=c1&status=Active');
        try { await fetch('http://mock.local/api/v1/items?facilityId=f1&clientId=c1&status=Active'); } catch {}
      })();
    </script></body></html>`);
    await page.waitForTimeout(120);
    collector.markNavigationComplete(true);
    expect(collector.collectFindings().filter((f) => f.id.startsWith('ABORT-')).length).toBe(1);

    // Case D: Different facility -> MUST STILL BE FLAGGED
    callCount = 0;
    await page.unroute('http://mock.local/api/v1/items*');
    await page.route('http://mock.local/api/v1/items*', async (route) => {
      callCount += 1;
      if (callCount === 1) return route.abort('aborted');
      return route.fulfill({ status: 200, contentType: 'application/json', body: '[]' });
    });
    collector.reset('ST-C4', '/st-c4', 'public', 'desktop-standard', 'default');
    await page.setContent(`<html><body><script>
      (async () => {
        try { await fetch('http://mock.local/api/v1/items?facilityId=f1&clientId=c1&status=Active'); } catch {}
        await fetch('http://mock.local/api/v1/items?facilityId=f2&clientId=c1&status=Active');
      })();
    </script></body></html>`);
    await page.waitForTimeout(120);
    collector.markNavigationComplete(true);
    expect(collector.collectFindings().filter((f) => f.id.startsWith('ABORT-')).length).toBe(1);

    // Case E: Replacement succeeded BUT destination NOT ready -> MUST STILL BE FLAGGED
    callCount = 0;
    await page.unroute('http://mock.local/api/v1/items*');
    await page.route('http://mock.local/api/v1/items*', async (route) => {
      callCount += 1;
      if (callCount === 1) return route.abort('aborted');
      return route.fulfill({ status: 200, contentType: 'application/json', body: '[]' });
    });
    collector.reset('ST-C5', '/st-c5', 'public', 'desktop-standard', 'default');
    await page.setContent(`<html><body><script>
      (async () => {
        try { await fetch('http://mock.local/api/v1/items?facilityId=f1&clientId=c1&status=Active'); } catch {}
        await fetch('http://mock.local/api/v1/items?facilityId=f1&clientId=c1&status=Active');
      })();
    </script></body></html>`);
    await page.waitForTimeout(120);
    collector.markNavigationComplete(false);
    expect(collector.collectFindings().filter((f) => f.id.startsWith('ABORT-')).length).toBe(1);

    await page.unroute('http://mock.local/api/v1/items*');
    collector.dispose();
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

  test('runStore: retry replaces obsolete findings, deduplicates keys, and invalidates missing evidence', async () => {
    const tmpDir = fs.mkdtempSync(path.join(os.tmpdir(), 'nexus-vqa-retry-'));
    try {
      const meta = { appSha: 'abc', harnessVersion: HARNESS_VERSION, browserVersion: '159', os: 'win32', viewportsHash: 'v1', baselineVersion: 'none', testDataIdentity: 'dev' };
      const shotRel = 'screenshots/ct01.png';
      const shotAbs = path.join(tmpDir, shotRel);
      fs.mkdirSync(path.dirname(shotAbs), { recursive: true });
      fs.writeFileSync(shotAbs, Buffer.from([137, 80, 78, 71, 13, 10, 26, 10]));

      // 1. Initial failed capture with an obsolete finding + a second passed capture whose evidence will be deleted
      const s1 = new VisualRunStore(tmpDir, meta, false);
      s1.recordCapture({
        captureKey: 'superadmin|CT-01|desktop-standard|default',
        routeId: 'CT-01', route: '/app/dashboard', name: 'CT', module: 'Control Tower',
        persona: 'superadmin', viewport: 'desktop-standard', state: 'default',
        classification: 'api-failure', outcome: 'failed',
        captureCompleted: true, pageIdentityVerified: false, functionalReadinessPassed: false,
        accessibilityScanned: false, accessibilityIncompleteCount: 0, visualFindingsPresent: true,
        securityExpectationPassed: true, visualAcceptanceStatus: 'not-approved-discovery',
        screenshotPath: shotRel,
        durationMs: 10, findingsCount: 1, axeViolationsCount: 0, runtimeErrorsCount: 1,
      }, [{
        id: 'OBSOLETE-1', severity: 'P1', status: 'confirmed-defect', category: 'runtime',
        routeId: 'CT-01', route: '/app/dashboard', persona: 'superadmin', viewport: 'desktop-standard', state: 'default',
        description: 'Transient failure before retry',
      }]);

      const missingRel = 'screenshots/missing.png';
      s1.recordCapture({
        captureKey: 'superadmin|CT-02|desktop-standard|default',
        routeId: 'CT-02', route: '/app/admin/users', name: 'Users', module: 'Admin',
        persona: 'superadmin', viewport: 'desktop-standard', state: 'default',
        classification: 'valid-populated', outcome: 'passed',
        captureCompleted: true, pageIdentityVerified: true, functionalReadinessPassed: true,
        accessibilityScanned: true, accessibilityIncompleteCount: 0, visualFindingsPresent: false,
        securityExpectationPassed: true, visualAcceptanceStatus: 'not-approved-discovery',
        screenshotPath: missingRel,
        durationMs: 10, findingsCount: 0, axeViolationsCount: 0, runtimeErrorsCount: 0,
      }, []);

      // 2. Resume with retryFailed: true
      const s2 = new VisualRunStore(tmpDir, meta, { resume: true, retryFailed: true });
      expect(s2.hasCompleted('superadmin|CT-01|desktop-standard|default')).toBe(false);
      expect(s2.hasCompleted('superadmin|CT-02|desktop-standard|default')).toBe(false);
      expect(s2.findings.some((f) => f.id === 'OBSOLETE-1')).toBe(false);

      // 3. Re-record CT-01 as passed with no findings; verify deduplication and clean reload
      s2.recordCapture({
        captureKey: 'superadmin|CT-01|desktop-standard|default',
        routeId: 'CT-01', route: '/app/dashboard', name: 'CT', module: 'Control Tower',
        persona: 'superadmin', viewport: 'desktop-standard', state: 'default',
        classification: 'valid-populated', outcome: 'passed',
        captureCompleted: true, pageIdentityVerified: true, functionalReadinessPassed: true,
        accessibilityScanned: true, accessibilityIncompleteCount: 0, visualFindingsPresent: false,
        securityExpectationPassed: true, visualAcceptanceStatus: 'not-approved-discovery',
        screenshotPath: shotRel,
        durationMs: 12, findingsCount: 0, axeViolationsCount: 0, runtimeErrorsCount: 0,
      }, []);

      const ct01Rows = s2.captures.filter((c) => c.captureKey === 'superadmin|CT-01|desktop-standard|default');
      expect(ct01Rows.length).toBe(1);
      expect(ct01Rows[0].outcome).toBe('passed');
      expect(s2.findings.length).toBe(0);

      const s3 = new VisualRunStore(tmpDir, meta, { resume: true, retryFailed: false });
      expect(s3.hasCompleted('superadmin|CT-01|desktop-standard|default')).toBe(true);
      expect(s3.hasCompleted('superadmin|CT-02|desktop-standard|default')).toBe(false);
      expect(s3.captures.filter((c) => c.captureKey === 'superadmin|CT-01|desktop-standard|default').length).toBe(1);
      expect(s3.findings.some((f) => f.id === 'OBSOLETE-1')).toBe(false);
    } finally {
      fs.rmSync(tmpDir, { recursive: true, force: true });
    }
  });

  test('coverage: enforces exact global denominators across 1/8, 2/8, 4/8, 8/8 batches, duplicates, missing, and INT-* rows', async () => {
    const selectedRouteIds = Array.from({ length: 64 }, (_, i) => `R-${String(i + 1).padStart(2, '0')}`);
    const vps = ['v1', 'v2', 'v3', 'v4', 'v5', 'v6', 'v7', 'v8'];
    const plannedGlobalKeys: string[] = [];
    for (const vp of vps) {
      for (const r of selectedRouteIds) {
        plannedGlobalKeys.push(`superadmin|${r}|${vp}|default`);
      }
    }
    expect(plannedGlobalKeys.length).toBe(512);

    const makeCapture = (key: string, overrides: Partial<RouteCaptureResult> = {}): RouteCaptureResult => {
      const [persona, routeId, viewport, state] = key.split('|');
      return {
        captureKey: key,
        routeId,
        route: `/app/${routeId.toLowerCase()}`,
        name: routeId,
        module: 'Test',
        persona,
        viewport,
        state,
        classification: 'valid-populated',
        outcome: 'passed',
        captureCompleted: true,
        pageIdentityVerified: true,
        functionalReadinessPassed: true,
        accessibilityScanned: false,
        accessibilityIncompleteCount: 0,
        visualFindingsPresent: false,
        securityExpectationPassed: true,
        visualAcceptanceStatus: 'not-approved-discovery',
        durationMs: 1,
        findingsCount: 0,
        axeViolationsCount: 0,
        runtimeErrorsCount: 0,
        ...overrides,
      };
    };

    const batchFor = (batchIdx: number) => plannedGlobalKeys.filter((_, idx) => idx % 8 === batchIdx);
    const runFor = (batches: number[], extra: RouteCaptureResult[] = []) => {
      const captures = batches.flatMap((b) => batchFor(b).map((k) => makeCapture(k)));
      return computeGlobalCoverage({
        totalManifestRoutes: 64,
        selectedRouteIds,
        currentBatchRouteIds: Array.from(new Set(batchFor(batches[batches.length - 1] ?? 0).map((k) => k.split('|')[1]))),
        plannedGlobalKeys,
        plannedBatchKeys: batchFor(batches[batches.length - 1] ?? 0),
        captures: [...captures, ...extra],
      });
    };

    // 1/8 = 12.5%, 2/8 = 25%, 4/8 = 50%, 8/8 = 100%
    const c1 = runFor([0]);
    expect(c1.completedPrimaryCombinations).toBe(64);
    expect(c1.selectedCombinationCoveragePercent).toBe(12.5);
    expect(c1.missingCombinations).toBe(448);
    expect(c1.isComplete).toBe(false);

    const c2 = runFor([0, 1]);
    expect(c2.completedPrimaryCombinations).toBe(128);
    expect(c2.selectedCombinationCoveragePercent).toBe(25);
    expect(c2.missingCombinations).toBe(384);
    expect(c2.isComplete).toBe(false);

    const c4 = runFor([0, 1, 2, 3]);
    expect(c4.completedPrimaryCombinations).toBe(256);
    expect(c4.selectedCombinationCoveragePercent).toBe(50);
    expect(c4.missingCombinations).toBe(256);
    expect(c4.isComplete).toBe(false);

    const c8 = runFor([0, 1, 2, 3, 4, 5, 6, 7], [
      makeCapture('superadmin|INT-TABLE|desktop-standard|filter-nepal', { module: 'Interactions' }),
      makeCapture('superadmin|INT-WF|desktop-standard|recorded', { module: 'Interactions' }),
      makeCapture('clientadmin|R-01|v1|restricted', { outcome: 'restricted' }),
    ]);
    expect(c8.completedPrimaryCombinations).toBe(512);
    expect(c8.selectedCombinationCoveragePercent).toBe(100);
    expect(c8.selectedRouteCoveragePercent).toBe(100);
    expect(c8.uniquePrimaryRoutesTested).toBe(64);
    expect(c8.missingCombinations).toBe(0);
    expect(c8.duplicateCombinations).toBe(0);
    expect(c8.additionalInteractionCaptures).toBe(1);
    expect(c8.recordingRows).toBe(1);
    expect(c8.additionalPersonaCaptures).toBe(1);
    expect(c8.isComplete).toBe(true);

    // Duplicate capture must be counted and prevent isComplete
    const cDup = runFor([0, 1, 2, 3, 4, 5, 6, 7], [makeCapture(plannedGlobalKeys[0])]);
    expect(cDup.duplicateCombinations).toBe(1);
    expect(cDup.isComplete).toBe(false);

    // Missing capture (511/512) must NOT report 100% or isComplete
    const allButOne = plannedGlobalKeys.slice(0, 511).map((k) => makeCapture(k));
    const cMissing = computeGlobalCoverage({
      totalManifestRoutes: 64,
      selectedRouteIds,
      currentBatchRouteIds: selectedRouteIds,
      plannedGlobalKeys,
      plannedBatchKeys: plannedGlobalKeys,
      captures: allButOne,
    });
    expect(cMissing.completedPrimaryCombinations).toBe(511);
    expect(cMissing.missingCombinations).toBe(1);
    expect(cMissing.selectedCombinationCoveragePercent).toBe(99.8);
    expect(cMissing.isComplete).toBe(false);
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

  test('layout: ignores buttons clipped outside overflow-y scroll containers while still catching real P1 overlaps', async ({ page }) => {
    await page.setViewportSize({ width: 1280, height: 720 });
    await page.setContent(`
      <aside style="position:fixed;top:0;left:0;width:240px;height:300px;display:flex;flex-direction:column;">
        <div style="flex:1;min-height:0;overflow-y:auto;">
          <div style="height:260px;">Top filler</div>
          <button id="scrolled-out" style="width:200px;height:40px;margin-top:80px;">Hidden Below Scroll</button>
        </div>
        <div style="flex-shrink:0;height:44px;background:#101828;">
          <button id="footer-btn" style="width:40px;height:36px;">Toggle</button>
        </div>
      </aside>
      <main style="margin-left:260px;position:relative;height:200px;">
        <button id="real-a" style="position:absolute;left:20px;top:20px;width:100px;height:36px;">Real A</button>
        <button id="real-b" style="position:absolute;left:60px;top:28px;width:100px;height:36px;">Real B</button>
      </main>
    `);
    const issues = await runLayoutInspection(page, { routeId: 'ST-SCROLL', route: '/st-scroll', persona: 'public', viewport: desktop, state: 'default' });
    expect(issues.some((i) => (i.selector ?? '').includes('scrolled-out'))).toBe(false);
    expect(issues.some((i) => (i.selector ?? '').includes('real-a') && (i.selector ?? '').includes('real-b') && i.severity === 'P1')).toBe(true);
  });
});
