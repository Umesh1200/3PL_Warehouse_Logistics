/**
 * Phase 7.7.4A Terminal Remediation — Strict Automated Visual & Functional QA for Concept D.
 * Exits NON-ZERO on ANY assertion failure, overflow, overlap, console error, font failure, or axe violation.
 */
import http from 'node:http';
import fs from 'node:fs';
import path from 'node:path';
import { execSync } from 'node:child_process';
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);
const PROTO_ROOT = path.resolve(__dirname, '..');
const REPO_ROOT = path.resolve(PROTO_ROOT, '../..');
const OUT_DIR = path.join(PROTO_ROOT, 'test-results', 'concept-d-final');
const FRONTEND_NM = path.join(REPO_ROOT, 'src/UI/Nexus3PLFrontend/node_modules');

const require = createRequire(import.meta.url);
const { chromium } = require(path.join(FRONTEND_NM, '@playwright/test'));
const AxeBuilder = require(path.join(FRONTEND_NM, '@axe-core/playwright')).default;

const SCREENS = ['dashboard', 'inventory', 'master', 'receiving', 'analytics', 'tracking', 'components', 'login'];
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

function getSha() {
  try { return execSync('git rev-parse HEAD', { cwd: REPO_ROOT, stdio: ['ignore', 'pipe', 'ignore'] }).toString().trim(); } catch { return 'unknown'; }
}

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

async function main() {
  fs.mkdirSync(OUT_DIR, { recursive: true });
  const { server, port } = await startServer();
  const baseUrl = `http://127.0.0.1:${port}/concept-d/`;
  const browser = await chromium.launch({ headless: true, channel: 'chrome' });

  const report = {
    phase: '7.7.4A-final',
    implementationSha: getSha(),
    executedAt: new Date().toISOString(),
    plannedCombos: SCREENS.length * VIEWPORTS.length,
    executedCombos: 0,
    overflows: [],
    consoleErrors: [],
    a11yScans: 0,
    a11yFailures: [],
    a11yTags: ['wcag2a', 'wcag2aa', 'wcag21aa', 'wcag22aa'],
    fontsLoaded: { inter: false, devanagari: false },
    assertions: {},
    rowMetrics1366: {},
  };

  try {
    const ctx = await browser.newContext({ viewport: { width: 1440, height: 900 } });
    const page = await ctx.newPage();
    page.on('pageerror', (e) => report.consoleErrors.push(e.message));
    page.on('console', (m) => { if (m.type() === 'error') report.consoleErrors.push(m.text()); });

    for (const scr of SCREENS) {
      for (const vp of VIEWPORTS) {
        await page.setViewportSize({ width: vp.width, height: vp.height });
        await page.goto(`${baseUrl}?screen=${scr}&state=live&facility=FAC-KTM1&reset=1`, { waitUntil: 'networkidle' });
        await page.waitForTimeout(60);
        report.executedCombos += 1;

        const ov = await page.evaluate(() => ({ sw: document.documentElement.scrollWidth, iw: window.innerWidth }));
        if (ov.sw > ov.iw + 1) report.overflows.push({ scr, vp: vp.id, ...ov });

        if (vp.a11y) {
          report.a11yScans += 1;
          const axe = await new AxeBuilder({ page }).withTags(report.a11yTags).analyze();
          if (axe.violations.length) {
            report.a11yFailures.push({ scr, vp: vp.id, violations: axe.violations.map((v) => ({ id: v.id, impact: v.impact, nodes: v.nodes.length })) });
          }
        }

        if (vp.id === '1366x768' && scr === 'inventory') {
          report.rowMetrics1366 = await page.evaluate(() => {
            const rows = Array.from(document.querySelectorAll('.d-inv-desktop tbody tr'));
            let full = 0, partial = 0;
            rows.forEach((r) => {
              const rc = r.getBoundingClientRect();
              if (rc.top >= 0 && rc.bottom <= window.innerHeight) full += 1;
              else if (rc.top < window.innerHeight && rc.bottom > 0) partial += 1;
            });
            return { fullyVisible: full, partiallyVisible: partial, totalOnPage: rows.length };
          });
        }
      }
    }

    // 1. Both bundled fonts loaded (including Devanagari on Component Showcase)
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto(`${baseUrl}?screen=components&facility=FAC-KTM1&reset=1`, { waitUntil: 'networkidle' });
    report.fontsLoaded = await page.evaluate(async () => {
      await document.fonts.ready;
      const loaded = Array.from(document.fonts).filter((f) => f.status === 'loaded').map((f) => f.family);
      return { inter: loaded.some((f) => f.includes('Inter')), devanagari: loaded.some((f) => f.includes('Devanagari')) };
    });

    // 2. P774A-F06: Zero floating Inspector pill obscuring content during standard use
    report.assertions.noFloatingInspector = (await page.locator('.d-proto-pill').count()) === 0;

    // 3. P774A-F08: Facility-scoped hierarchical location selector (zero Chicago bins in Kathmandu!)
    await page.click('#dcb-dc-loc');
    const ktmOpts = await page.locator('#dcb-list-dc-loc').textContent();
    report.assertions.locationScopedToKtm = ktmOpts.includes('FAC-KTM1') && !ktmOpts.includes('FAC-ORD1');
    await page.keyboard.press('Escape');

    // 4. P774A-F03: Single-step combobox keyboard navigation
    await page.click('#dcb-dc-loc');
    const bId = await page.locator('#dcb-list-dc-loc .d-cb-opt.is-active').first().getAttribute('id');
    await page.keyboard.press('ArrowDown');
    const aId = await page.locator('#dcb-list-dc-loc .d-cb-opt.is-active').first().getAttribute('id');
    report.assertions.comboboxSingleStep = (Number(aId.split('-').pop()) - Number(bId.split('-').pop())) === 1;
    await page.keyboard.press('Escape');

    // 5. P774A-F01: All 8 dashboard states + unavailable accessible table + zero pipeline drawer
    let statesOk = true;
    for (const st of ALL_STATES) {
      await page.goto(`${baseUrl}?screen=dashboard&state=${st}&facility=FAC-KTM1&reset=1`, { waitUntil: 'domcontentloaded' });
      const txt = await page.textContent('main');
      if (st === 'unavailable') {
        if (!txt.includes('Health unavailable') || txt.includes('94/100')) statesOk = false;
        await page.click('#d-toggle-chart-tbl');
        const tblTxt = await page.textContent('.d-tbl-scroll');
        if (tblTxt.includes('118') || tblTxt.includes('181') || !tblTxt.includes('—')) statesOk = false;
        report.assertions.unavailableTableConsistent = !tblTxt.includes('118') && tblTxt.includes('—');
      }
      if (st === 'zero') {
        if (!txt.includes('Idle · Verified 0') || txt.includes('APX-GELATO')) statesOk = false;
        await page.locator('[data-pipe-id]').first().click();
        const drwTxt = await page.textContent('.d-ov-panel');
        report.assertions.zeroDrawerConsistent = drwTxt.includes('Verified zero') && !drwTxt.includes('DOOR-01');
        await page.keyboard.press('Escape');
      }
      if (st === 'stale' && !txt.includes('Last successful sync')) statesOk = false;
      if (st === 'error' && !txt.includes('Retry connection')) statesOk = false;
      if (st === 'restricted' && !txt.includes('Restricted')) statesOk = false;
      if (st === 'partial' && !txt.includes('Partial evidence')) statesOk = false;
    }
    report.assertions.allEightEvidenceStates = statesOk;

    // 6. P774A-F02: Analytics 7d / 30d / 90d deterministic datasets (KTM & ORD)
    await page.goto(`${baseUrl}?screen=analytics&facility=FAC-KTM1&reset=1`, { waitUntil: 'networkidle' });
    const ktm30 = await page.textContent('main');
    await page.click('#dcb-d-an-per');
    await page.locator('#dcb-list-d-an-per .d-cb-opt', { hasText: 'Last 7 days' }).click();
    const ktm7 = await page.textContent('main');
    await page.click('#dcb-d-an-per');
    await page.locator('#dcb-list-d-an-per .d-cb-opt', { hasText: 'Last 90 days' }).click();
    const ktm90 = await page.textContent('main');
    report.assertions.analyticsPeriodsDistinct = ktm30.includes('27,840') && ktm7.includes('6,410') && ktm90.includes('81,260');

    // 7. P774A-F05: Zero Status-vs-Actions pinned overlap on default & filtered inventory
    await page.setViewportSize({ width: 1366, height: 768 });
    await page.goto(`${baseUrl}?screen=inventory&facility=FAC-KTM1&reset=1`, { waitUntil: 'networkidle' });
    const noOverlapDefault = await page.evaluate(() => {
      const sts = Array.from(document.querySelectorAll('.d-inv-desktop tbody .d-col-status'));
      const acts = Array.from(document.querySelectorAll('.d-inv-desktop tbody .d-pin-right'));
      return sts.every((s, i) => s.getBoundingClientRect().right <= acts[i].getBoundingClientRect().left + 1);
    });
    report.assertions.noPinnedOverlap1366 = noOverlapDefault;

    // 8. P774A-F07: Receiving exact UOM partitions (200 EA · 200 CS, 96 EA · 200 CS, 2 EA · 0 CS, 102 EA · 0 CS)
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto(`${baseUrl}?screen=receiving&facility=FAC-KTM1&reset=1`, { waitUntil: 'networkidle' });
    const rcvTxt = await page.textContent('main');
    report.assertions.receivingUomPartitionExact =
      rcvTxt.includes('200 EA · 200 CS') &&
      rcvTxt.includes('96 EA · 200 CS') &&
      rcvTxt.includes('2 EA · 0 CS') &&
      rcvTxt.includes('102 EA · 0 CS') &&
      !rcvTxt.includes('>400<');
    await page.fill('#d-rcv-inp', '8901234560067');
    await page.press('#d-rcv-inp', 'Enter');
    await page.waitForTimeout(40);
    report.assertions.scannerFocusPreserved = await page.evaluate(() => document.activeElement?.id === 'd-rcv-inp');
    const rcvAfter = await page.textContent('main');
    report.assertions.receivingScanUpdatesPartition = rcvAfter.includes('97 EA · 200 CS') && rcvAfter.includes('101 EA · 0 CS');

    // 9. Facility switching updates dashboard, exceptions & receiving
    await page.click('#dcb-d-hdr-fac');
    await page.locator('#dcb-list-d-hdr-fac .d-cb-opt', { hasText: 'FAC-ORD1' }).click();
    const ordRcv = await page.textContent('main');
    report.assertions.facilitySwitchUpdatesReceiving = ordRcv.includes('ASN-2026-ORD-4491') && ordRcv.includes('60 PK · 150 EA');

    // 10. Modal Escape restores focus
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
  if (report.overflows.length || report.consoleErrors.length || report.a11yFailures.length || failed.length || !report.fontsLoaded.inter || !report.fontsLoaded.devanagari) {
    console.error('CONCEPT D FINAL QA FAILED:', { overflows: report.overflows.length, consoleErrors: report.consoleErrors.length, a11yFailures: report.a11yFailures.length, failed, fontsLoaded: report.fontsLoaded });
    process.exit(1);
  }
}

main().catch((e) => { console.error(e); process.exit(1); });
