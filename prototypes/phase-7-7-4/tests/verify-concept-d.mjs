/**
 * Phase 7.7.4A Final Closure — Strengthened Concept D Automated QA Verifier (P774A-R01 & P774A-R02).
 * - Explicit screen identity & readiness marker for ALL 64/64 screen × viewport combos.
 * - Explicit assertions for ALL 8 dashboard states (incl. live, loading, unavailable table, zero drawer).
 * - Non-empty, non-zero-dimension sticky-column overlap verification on default & filtered inventory.
 * - Exact Receiving manual edit + barcode scan + over-receipt + recovery + facility-switch regressions
 *   using VISIBLE inputs only across 1440×900, 1366×768, 390×844, and 360×640!
 * - Exact 7d/30d/90d Analytics totals AND chart-series sum equality for BOTH KTM and ORD.
 * - Exits NON-ZERO on ANY failure.
 */
import http from 'node:http';
import fs from 'node:fs';
import path from 'node:path';
import { execSync } from 'node:child_process';
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';
import { FACILITIES } from '../concept-d/data.js';

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);
const PROTO_ROOT = path.resolve(__dirname, '..');
const REPO_ROOT = path.resolve(PROTO_ROOT, '../..');
const OUT_DIR = path.join(PROTO_ROOT, 'test-results', 'concept-d-closure');
const FRONTEND_NM = path.join(REPO_ROOT, 'src/UI/Nexus3PLFrontend/node_modules');

const require = createRequire(import.meta.url);
const { chromium } = require(path.join(FRONTEND_NM, '@playwright/test'));
const AxeBuilder = require(path.join(FRONTEND_NM, '@axe-core/playwright')).default;

const SCREEN_EXPECT = {
  dashboard: { h1: 'Control Tower', ready: '.d-kpi-band' },
  inventory: { h1: 'Inventory balances', ready: '#d-inv-search' },
  master: { h1: 'Country Master', ready: '#d-mdm-new' },
  receiving: { h1: 'Inbound & Receiving', ready: '#d-rcv-inp' },
  analytics: { h1: 'Inventory & SLA Analytics', ready: '.d-tabs' },
  tracking: { h1: 'Public Shipment Tracking', ready: '#d-trk-q' },
  components: { h1: 'Component Showcase', ready: '#dc-modal' },
  login: { h1: 'Precision control across facilities', ready: '#dl-email' },
};
const SCREENS = Object.keys(SCREEN_EXPECT);
const VIEWPORTS = [
  { id: '1920x1080', width: 1920, height: 1080, a11y: false },
  { id: '1440x900', width: 1440, height: 900, a11y: true },
  { id: '1366x768', width: 1366, height: 768, a11y: false },
  { id: '1024x768', width: 1024, height: 768, a11y: false },
  { id: '768x1024', width: 768, height: 1024, a11y: true },
  { id: '390x844', width: 390, height: 844, a11y: true },
  { id: '360x800', width: 360, height: 800, a11y: false },
  { id: '360x640', width: 360, height: 640, a11y: false },
];
const ALL_STATES = ['live', 'partial', 'unavailable', 'stale', 'zero', 'restricted', 'loading', 'error'];
const MIME = { '.html': 'text/html; charset=utf-8', '.css': 'text/css; charset=utf-8', '.js': 'text/javascript; charset=utf-8', '.svg': 'image/svg+xml', '.woff2': 'font/woff2', '.png': 'image/png' };

const getSha = () => execSync('git rev-parse HEAD', { cwd: REPO_ROOT, stdio: ['ignore', 'pipe', 'ignore'] }).toString().trim();

function startServer() {
  return new Promise((resolve) => {
    const server = http.createServer((req, res) => {
      const urlPath = (req.url || '/').split('?')[0];
      let rel = decodeURIComponent(urlPath).replace(/^\/+/, '');
      if (!rel || rel.endsWith('/')) rel = path.join(rel, 'index.html');
      const full = path.resolve(PROTO_ROOT, rel);
      const target = fs.existsSync(full) && fs.statSync(full).isDirectory() ? path.join(full, 'index.html') : full;
      if (!target.startsWith(PROTO_ROOT) || !fs.existsSync(target)) { res.writeHead(404); res.end('Not found'); return; }
      res.writeHead(200, { 'Content-Type': MIME[path.extname(target)] || 'application/octet-stream' });
      fs.createReadStream(target).pipe(res);
    });
    server.listen(0, '127.0.0.1', () => resolve({ server, port: server.address().port }));
  });
}

export function checkNoOverlapMetrics(metrics) {
  if (metrics.rows < 1) return { ok: false, reason: 'zero-visible-rows' };
  if (metrics.statuses < 1) return { ok: false, reason: 'zero-visible-statuses' };
  if (metrics.statuses !== metrics.rows) return { ok: false, reason: 'status-row-count-mismatch' };
  if (metrics.actions !== metrics.rows) return { ok: false, reason: 'action-row-count-mismatch' };
  if (metrics.statuses !== metrics.actions) return { ok: false, reason: 'status-action-count-mismatch' };
  if (Array.isArray(metrics.rowChecks)) {
    if (metrics.rowChecks.length !== metrics.rows) return { ok: false, reason: 'row-checks-length-mismatch' };
    for (const rc of metrics.rowChecks) {
      if (rc.statusCount !== 1) return { ok: false, reason: rc.statusCount === 0 ? 'row-missing-status' : 'row-duplicate-status' };
      if (rc.actionCount !== 1) return { ok: false, reason: rc.actionCount === 0 ? 'row-missing-action' : 'row-duplicate-action' };
      if (!rc.sameRow) return { ok: false, reason: 'cross-row-association' };
      if (!rc.nonZeroRects) return { ok: false, reason: 'zero-size-rect' };
      if (!rc.noOverlap) return { ok: false, reason: 'status-overlaps-actions' };
    }
  }
  if (!metrics.allNonZeroRects) return { ok: false, reason: 'zero-size-rect' };
  if (!metrics.noOverlap) return { ok: false, reason: 'status-overlaps-actions' };
  return { ok: true };
}

export function checkAnalyticsChartConsistency({ expectedTotal, expectedSeriesSum, renderedBarValues, kpiText }) {
  if (!Array.isArray(renderedBarValues) || renderedBarValues.length === 0) {
    return { ok: false, reason: 'no-rendered-chart-bars', renderedSum: 0 };
  }
  const renderedSum = renderedBarValues.reduce((a, v) => a + v, 0);
  if (renderedSum !== expectedSeriesSum) {
    return { ok: false, reason: 'rendered-chart-sum-mismatch', renderedSum };
  }
  if (!kpiText.includes(expectedTotal)) {
    return { ok: false, reason: 'kpi-text-mismatch', renderedSum };
  }
  if (!expectedTotal.startsWith(renderedSum.toLocaleString())) {
    return { ok: false, reason: 'rendered-sum-kpi-format-mismatch', renderedSum };
  }
  return { ok: true, renderedSum };
}

async function runOverlapCheck(page) {
  const m = await page.evaluate(() => {
    const rows = Array.from(document.querySelectorAll('.d-inv-desktop tbody tr')).filter((r) => r.getBoundingClientRect().height > 0);
    const rowChecks = rows.map((row) => {
      const sts = Array.from(row.querySelectorAll('.d-col-status'));
      const acts = Array.from(row.querySelectorAll('.d-pin-right'));
      const s = sts[0];
      const a = acts[0];
      const sameRow = sts.length === 1 && acts.length === 1 && s.closest('tr') === row && a.closest('tr') === row;
      const sr = s?.getBoundingClientRect();
      const ar = a?.getBoundingClientRect();
      const nonZeroRects = Boolean(sr && ar && sr.width > 0 && sr.height > 0 && ar.width > 0 && ar.height > 0);
      const noOverlap = Boolean(nonZeroRects && sr.right <= ar.left + 1);
      return { statusCount: sts.length, actionCount: acts.length, sameRow, nonZeroRects, noOverlap };
    });
    const statuses = rowChecks.reduce((acc, r) => acc + r.statusCount, 0);
    const actions = rowChecks.reduce((acc, r) => acc + r.actionCount, 0);
    const allNonZeroRects = rowChecks.length > 0 && rowChecks.every((r) => r.nonZeroRects);
    const noOverlap = rowChecks.length > 0 && rowChecks.every((r) => r.noOverlap);
    return { rows: rows.length, statuses, actions, allNonZeroRects, noOverlap, rowChecks };
  });
  return { rows: m.rows, statuses: m.statuses, actions: m.actions, allNonZeroRects: m.allNonZeroRects, noOverlap: m.noOverlap, ...checkNoOverlapMetrics(m) };
}

async function main() {
  fs.mkdirSync(OUT_DIR, { recursive: true });
  const { server, port } = await startServer();
  const baseUrl = `http://127.0.0.1:${port}/concept-d/`;
  const browser = await chromium.launch({ headless: true, channel: 'chrome' });

  const report = {
    phase: '7.7.4A-closure',
    implementationSha: getSha(),
    executedAt: new Date().toISOString(),
    plannedCombos: SCREENS.length * VIEWPORTS.length,
    executedCombos: 0,
    identityFailures: [],
    overflows: [],
    consoleErrors: [],
    a11yScans: 0,
    a11yFailures: [],
    a11yTags: ['wcag2a', 'wcag2aa', 'wcag21aa', 'wcag22aa'],
    fontsLoaded: { inter: false, devanagari: false },
    receivingMatrix: {},
    analyticsChecks: {},
    overlapChecks: {},
    assertions: {},
  };

  try {
    const ctx = await browser.newContext({ viewport: { width: 1440, height: 900 } });
    const page = await ctx.newPage();
    page.on('pageerror', (e) => report.consoleErrors.push(e.message));
    page.on('console', (m) => { if (m.type() === 'error') report.consoleErrors.push(m.text()); });

    // 1. 64/64 screen × viewport matrix with EXPLICIT identity & readiness checks
    for (const scr of SCREENS) {
      for (const vp of VIEWPORTS) {
        await page.setViewportSize({ width: vp.width, height: vp.height });
        await page.goto(`${baseUrl}?screen=${scr}&state=live&facility=FAC-KTM1&reset=1`, { waitUntil: 'networkidle' });
        await page.waitForTimeout(50);
        report.executedCombos += 1;

        const h1 = (await page.locator('h1').first().textContent().catch(() => '') || '').trim();
        const readyOk = (await page.locator(SCREEN_EXPECT[scr].ready).first().count()) > 0;
        if (!h1.includes(SCREEN_EXPECT[scr].h1) || !readyOk) {
          report.identityFailures.push({ scr, vp: vp.id, h1, readyOk });
        }

        const ov = await page.evaluate(() => ({ sw: document.documentElement.scrollWidth, iw: window.innerWidth }));
        if (ov.sw > ov.iw + 1) report.overflows.push({ scr, vp: vp.id, ...ov });

        if (vp.a11y) {
          report.a11yScans += 1;
          const axe = await new AxeBuilder({ page }).withTags(report.a11yTags).analyze();
          if (axe.violations.length) {
            report.a11yFailures.push({ scr, vp: vp.id, violations: axe.violations.map((v) => ({ id: v.id, impact: v.impact, nodes: v.nodes.length })) });
          }
        }
      }
    }

    // 2. Both local OFL fonts verified loaded
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto(`${baseUrl}?screen=components&facility=FAC-KTM1&reset=1`, { waitUntil: 'networkidle' });
    report.fontsLoaded = await page.evaluate(async () => {
      await document.fonts.ready;
      const loaded = Array.from(document.fonts).filter((f) => f.status === 'loaded').map((f) => f.family);
      return { inter: loaded.some((f) => f.includes('Inter')), devanagari: loaded.some((f) => f.includes('Devanagari')) };
    });

    // 3. No floating Inspector pill
    report.assertions.noFloatingInspector = (await page.locator('.d-proto-pill').count()) === 0;

    // 4. Facility-scoped location selector (zero Chicago bins in Kathmandu)
    await page.click('#dcb-dc-loc');
    const ktmLocs = await page.locator('#dcb-list-dc-loc').textContent();
    report.assertions.locationScopedToKtm = ktmLocs.includes('FAC-KTM1') && !ktmLocs.includes('FAC-ORD1');
    await page.keyboard.press('Escape');

    // 5. Combobox single-step nav
    await page.click('#dcb-dc-loc');
    const bId = await page.locator('#dcb-list-dc-loc .d-cb-opt.is-active').first().getAttribute('id');
    await page.keyboard.press('ArrowDown');
    const aId = await page.locator('#dcb-list-dc-loc .d-cb-opt.is-active').first().getAttribute('id');
    report.assertions.comboboxSingleStep = (Number(aId.split('-').pop()) - Number(bId.split('-').pop())) === 1;
    await page.keyboard.press('Escape');

    // 6. P774A-R02A: Explicit assertions for ALL 8 dashboard states
    let all8 = true;
    for (const st of ALL_STATES) {
      await page.goto(`${baseUrl}?screen=dashboard&state=${st}&facility=FAC-KTM1&reset=1`, { waitUntil: 'networkidle' });
      const txt = await page.textContent('main');
      if (st === 'live') {
        const hasSvg = (await page.locator('svg.d-svg').count()) === 1;
        if (!txt.includes('Health 94/100') || !txt.includes('486') || !hasSvg || txt.includes('Health unavailable')) all8 = false;
      } else if (st === 'loading') {
        const hasSkel = (await page.locator('.d-skel').count()) >= 6;
        if (!txt.includes('Synchronizing') || !hasSkel || txt.includes('486')) all8 = false;
      } else if (st === 'unavailable') {
        if (!txt.includes('Health unavailable') || txt.includes('94/100')) all8 = false;
        await page.click('#d-toggle-chart-tbl');
        const tblTxt = await page.textContent('.d-tbl-scroll');
        if (tblTxt.includes('118') || !tblTxt.includes('—')) all8 = false;
        report.assertions.unavailableTableConsistent = !tblTxt.includes('118') && tblTxt.includes('—');
      } else if (st === 'zero') {
        if (!txt.includes('Idle · Verified 0') || txt.includes('APX-GELATO')) all8 = false;
        await page.locator('[data-pipe-id]').first().click();
        const drwTxt = await page.textContent('.d-ov-panel');
        report.assertions.zeroDrawerConsistent = drwTxt.includes('Verified zero') && !drwTxt.includes('DOOR-01');
        await page.keyboard.press('Escape');
      } else if (st === 'stale') {
        if (!txt.includes('Last successful sync') || !txt.includes('Stale snapshot')) all8 = false;
      } else if (st === 'partial') {
        if (!txt.includes('Partial evidence') || !txt.includes('Unavailable')) all8 = false;
      } else if (st === 'restricted') {
        if (!txt.includes('Restricted') || txt.includes('NPR 18.40')) all8 = false;
      } else if (st === 'error') {
        if (!txt.includes('Retry connection') || txt.includes('486')) all8 = false;
      }
    }
    report.assertions.allEightEvidenceStates = all8;

    // 7. P774A-R02B: Non-empty, non-zero-rect inventory overlap check (default AND filtered)
    await page.setViewportSize({ width: 1366, height: 768 });
    await page.goto(`${baseUrl}?screen=inventory&facility=FAC-KTM1&reset=1`, { waitUntil: 'networkidle' });
    report.overlapChecks.default1366 = await runOverlapCheck(page);
    await page.fill('#d-inv-search', 'gelato');
    await page.click('#dcb-d-inv-status');
    await page.locator('#dcb-list-d-inv-status .d-cb-opt', { hasText: 'Expiring' }).click();
    report.overlapChecks.filtered1366 = await runOverlapCheck(page);
    report.assertions.inventoryOverlapStrictPass = report.overlapChecks.default1366.ok && report.overlapChecks.filtered1366.ok;

    // 8. P774A-R02C / R02-FINAL: Independently compare RENDERED chart-series DOM values vs displayed KPI vs fixture totals
    await page.setViewportSize({ width: 1440, height: 900 });
    for (const fid of ['FAC-KTM1', 'FAC-ORD1']) {
      report.analyticsChecks[fid] = {};
      await page.goto(`${baseUrl}?screen=analytics&facility=${fid}&reset=1`, { waitUntil: 'networkidle' });
      for (const per of ['7d', '30d', '90d']) {
        const expected = FACILITIES[fid].analyticsByPeriod[per];
        const sum = expected.series.reduce((a, x) => a + x.actual, 0);
        await page.click('#dcb-d-an-per');
        await page.locator('#dcb-list-d-an-per .d-cb-opt', { hasText: expected.label }).click();
        const kpiText = await page.textContent('main');
        const renderedBarValues = await page.evaluate(() =>
          Array.from(document.querySelectorAll('svg.d-svg .d-bar-actual')).map((el) => {
            const tip = el.getAttribute('data-dtip') || '';
            const m = tip.match(/Actual:\s*([\d,]+)/);
            return m ? Number(m[1].replace(/,/g, '')) : NaN;
          }).filter((n) => Number.isFinite(n))
        );
        const check = checkAnalyticsChartConsistency({
          expectedTotal: expected.totalThroughput,
          expectedSeriesSum: sum,
          renderedBarValues,
          kpiText,
        });
        report.analyticsChecks[fid][per] = { ...check, expected: expected.totalThroughput, fixtureSum: sum, renderedBars: renderedBarValues.length };
      }
    }
    report.assertions.analyticsAllPeriodsExact = Object.values(report.analyticsChecks).every((f) => Object.values(f).every((p) => p.ok));

    // 9. P774A-R01: Mandatory VISIBLE Receiving Manual Edit + Scan + Over-Receipt + Recovery + Facility Switch across 4 viewports!
    for (const vp of [
      { id: '1440x900', width: 1440, height: 900 },
      { id: '1366x768', width: 1366, height: 768 },
      { id: '390x844', width: 390, height: 844 },
      { id: '360x640', width: 360, height: 640 },
    ]) {
      await page.setViewportSize({ width: vp.width, height: vp.height });
      await page.goto(`${baseUrl}?screen=receiving&facility=FAC-KTM1&reset=1`, { waitUntil: 'networkidle' });
      const initTxt = await page.textContent('main');
      const initOk = initTxt.includes('200 EA · 200 CS') && initTxt.includes('96 EA · 200 CS') && initTxt.includes('2 EA · 0 CS') && initTxt.includes('102 EA · 0 CS');

      const recInp = page.locator('input[data-rl="RK-1"][data-f="received"]:visible');
      const dmgInp = page.locator('input[data-rl="RK-1"][data-f="damaged"]:visible');
      await recInp.fill('100');
      await recInp.dispatchEvent('change');
      await page.waitForTimeout(20);
      await dmgInp.fill('3');
      await dmgInp.dispatchEvent('change');
      await page.waitForTimeout(20);
      const afterEdit = await page.textContent('main');
      const editOk = afterEdit.includes('100 EA · 200 CS') && afterEdit.includes('3 EA · 0 CS') && afterEdit.includes('97 EA · 0 CS');

      await page.fill('#d-rcv-inp', '8901234560067');
      await page.press('#d-rcv-inp', 'Enter');
      const afterScan = await page.textContent('main');
      const scanOk = afterScan.includes('101 EA · 200 CS') && afterScan.includes('3 EA · 0 CS') && afterScan.includes('96 EA · 0 CS');
      const focusOk = await page.evaluate(() => document.activeElement?.id === 'd-rcv-inp');

      // Over-receipt rejection & recovery (RK-1 back to 100; scanned RK-3 remains 1 -> 101 EA total)
      await recInp.fill('200');
      await recInp.dispatchEvent('change');
      await page.waitForTimeout(20);
      await page.click('#d-rcv-confirm');
      const overTxt = await page.textContent('main');
      const overRejected = overTxt.includes('In Progress') && overTxt.includes('over');
      await recInp.fill('100');
      await recInp.dispatchEvent('change');
      await page.waitForTimeout(20);

      // Switch KTM → ORD → KTM and confirm zero data loss/leak
      await page.click('#dcb-d-hdr-fac');
      await page.locator('#dcb-list-d-hdr-fac .d-cb-opt', { hasText: 'FAC-ORD1' }).click();
      const ordTxt = await page.textContent('main');
      const ordOk = ordTxt.includes('ASN-2026-ORD-4491') && ordTxt.includes('60 PK · 150 EA');
      await page.click('#dcb-d-hdr-fac');
      await page.locator('#dcb-list-d-hdr-fac .d-cb-opt', { hasText: 'FAC-KTM1' }).click();
      const backTxt = await page.textContent('main');
      const backOk = backTxt.includes('101 EA · 200 CS') && backTxt.includes('3 EA · 0 CS') && backTxt.includes('96 EA · 0 CS');

      report.receivingMatrix[vp.id] = { initOk, editOk, scanOk, focusOk, overRejected, ordOk, backOk, ok: initOk && editOk && scanOk && focusOk && overRejected && ordOk && backOk };
    }
    report.assertions.receivingAllFourViewportsPass = Object.values(report.receivingMatrix).every((v) => v.ok);

    // 10. Modal focus restoration
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto(`${baseUrl}?screen=master&reset=1`, { waitUntil: 'domcontentloaded' });
    await page.click('#d-mdm-new');
    await page.waitForTimeout(40);
    const vis = await page.locator('.d-ov-panel').isVisible();
    await page.keyboard.press('Escape');
    await page.waitForTimeout(40);
    report.assertions.modalFocusRestored = vis && await page.evaluate(() => document.activeElement?.id === 'd-mdm-new');

    await ctx.close();
  } finally {
    await browser.close();
    server.close();
  }

  fs.writeFileSync(path.join(OUT_DIR, 'verification-summary.json'), JSON.stringify(report, null, 2));
  console.log(JSON.stringify(report, null, 2));

  const failed = Object.entries(report.assertions).filter(([, v]) => !v);
  if (report.identityFailures.length || report.overflows.length || report.consoleErrors.length || report.a11yFailures.length || failed.length || !report.fontsLoaded.inter || !report.fontsLoaded.devanagari) {
    console.error('CONCEPT D CLOSURE QA FAILED:', { identityFailures: report.identityFailures, overflows: report.overflows.length, consoleErrors: report.consoleErrors.length, a11yFailures: report.a11yFailures.length, failed, fontsLoaded: report.fontsLoaded });
    process.exit(1);
  }
}

if (process.argv[1] && path.resolve(process.argv[1]) === path.resolve(__filename)) {
  main().catch((e) => { console.error(e); process.exit(1); });
}
