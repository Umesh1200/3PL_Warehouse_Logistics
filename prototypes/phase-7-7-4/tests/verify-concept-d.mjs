/**
 * Phase 7.7.4A — Strict Automated Visual QA for Concept D (Nexus3PL Enterprise)
 * Exits NON-ZERO on ANY assertion failure, overflow, console error, or axe-core violation.
 */
import http from 'node:http';
import fs from 'node:fs';
import path from 'node:path';
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);
const PROTO_ROOT = path.resolve(__dirname, '..');
const OUT_DIR = path.join(PROTO_ROOT, 'test-results', 'concept-d');
const FRONTEND_NM = path.resolve(PROTO_ROOT, '../../src/UI/Nexus3PLFrontend/node_modules');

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

  const tag = process.env.PASS_TAG || 'final';
  const report = {
    tag,
    plannedCombos: SCREENS.length * VIEWPORTS.length,
    executedCombos: 0,
    overflows: [],
    consoleErrors: [],
    a11yScans: 0,
    a11yFailures: [],
    assertions: {},
    fontLoaded: false,
    rowMetrics1366: {},
    screenshots: [],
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
        await page.waitForTimeout(90);
        report.executedCombos += 1;

        if (!report.fontLoaded && scr === 'dashboard' && vp.id === '1440x900') {
          report.fontLoaded = await page.evaluate(async () => {
            await document.fonts.ready;
            return Array.from(document.fonts).some((f) => f.family.includes('Inter') && f.status === 'loaded');
          });
        }

        const ov = await page.evaluate(() => ({ sw: document.documentElement.scrollWidth, iw: window.innerWidth }));
        if (ov.sw > ov.iw + 1) report.overflows.push({ scr, vp: vp.id, ...ov });

        if (vp.a11y) {
          report.a11yScans += 1;
          const axe = await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa', 'wcag21aa']).analyze();
          if (axe.violations.length) {
            report.a11yFailures.push({ scr, vp: vp.id, violations: axe.violations.map((v) => ({ id: v.id, impact: v.impact, nodes: v.nodes.length })) });
          }
        }

        if (vp.id === '1440x900' || (vp.id === '1366x768' && ['dashboard', 'inventory'].includes(scr)) || (vp.id === '360x640' && ['dashboard', 'inventory'].includes(scr))) {
          const fname = `${tag}_${scr}_${vp.id}.png`;
          await page.screenshot({ path: path.join(OUT_DIR, fname), fullPage: false });
          report.screenshots.push({ scr, vp: vp.id, file: fname });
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

    // Strict interactive assertions
    await page.setViewportSize({ width: 1440, height: 900 });

    // 1. Facility isolation: Kathmandu must NOT show Chicago exceptions; switching to Chicago updates currency/exceptions
    await page.goto(`${baseUrl}?screen=dashboard&facility=FAC-KTM1&reset=1`, { waitUntil: 'networkidle' });
    const ktmTxt = await page.textContent('main');
    report.assertions.ktmNoChicagoLeak = !ktmTxt.includes('INSULIN') && ktmTxt.includes('NPR 18.40') && ktmTxt.includes('2083-09-05 BS');
    await page.click('#dcb-d-hdr-fac');
    await page.keyboard.press('ArrowDown');
    await page.keyboard.press('Enter');
    await page.waitForTimeout(80);
    const ordTxt = await page.textContent('main');
    report.assertions.facilitySwitchUpdatesAll = ordTxt.includes('FAC-ORD1') && ordTxt.includes('USD 3.85') && ordTxt.includes('INSULIN') && !ordTxt.includes('NPR 18.40');

    // 2. Combobox SINGLE-STEP keyboard nav check (1 ArrowDown moves exactly 1 option!)
    await page.goto(`${baseUrl}?screen=components&reset=1`, { waitUntil: 'networkidle' });
    await page.click('#dcb-dc-loc');
    await page.waitForTimeout(30);
    const beforeId = await page.locator('.d-cb-opt.is-active').first().getAttribute('id');
    await page.keyboard.press('ArrowDown');
    await page.waitForTimeout(30);
    const afterId = await page.locator('.d-cb-opt.is-active').first().getAttribute('id');
    const bIdx = Number(beforeId.split('-').pop());
    const aIdx = Number(afterId.split('-').pop());
    report.assertions.comboboxSingleStep = (aIdx - bIdx) === 1;
    await page.keyboard.press('Escape');

    // 3. All 8 dashboard evidence states render cleanly & unavailable never shows 100/100
    let statesOk = true;
    for (const st of ALL_STATES) {
      await page.goto(`${baseUrl}?screen=dashboard&state=${st}&facility=FAC-KTM1&reset=1`, { waitUntil: 'domcontentloaded' });
      const txt = await page.textContent('main');
      if (st === 'unavailable' && (!txt.includes('Health unavailable') || txt.includes('94/100'))) statesOk = false;
      if (st === 'error' && !txt.includes('Retry connection')) statesOk = false;
      if (st === 'restricted' && !txt.includes('Restricted')) statesOk = false;
    }
    report.assertions.allEightEvidenceStates = statesOk;

    // 4. Receiving barcode scan preserves scanner focus
    await page.goto(`${baseUrl}?screen=receiving&facility=FAC-KTM1&reset=1`, { waitUntil: 'domcontentloaded' });
    await page.fill('#d-rcv-inp', '8901234560067');
    await page.press('#d-rcv-inp', 'Enter');
    await page.waitForTimeout(60);
    report.assertions.scannerFocusPreserved = await page.evaluate(() => document.activeElement?.id === 'd-rcv-inp');

    // 5. Modal open + Escape restores focus
    await page.goto(`${baseUrl}?screen=master&reset=1`, { waitUntil: 'domcontentloaded' });
    await page.click('#d-mdm-new');
    await page.waitForTimeout(40);
    const openVis = await page.locator('.d-ov-panel').isVisible();
    await page.keyboard.press('Escape');
    await page.waitForTimeout(40);
    const restored = await page.evaluate(() => document.activeElement?.id === 'd-mdm-new');
    report.assertions.modalFocusRestored = openVis && restored;

    await ctx.close();
  } finally {
    await browser.close();
    server.close();
  }

  fs.writeFileSync(path.join(OUT_DIR, `summary-${tag}.json`), JSON.stringify(report, null, 2));

  // Build local full-width review gallery
  const cards = report.screenshots.map((s) => `<figure style="background:#fff;border:1px solid #e2e8f0;border-radius:8px;overflow:hidden;margin:0 0 20px"><figcaption style="padding:10px 14px;border-bottom:1px solid #e2e8f0;font-weight:600;font-size:13px">${s.scr} · ${s.vp}</figcaption><img src="${s.file}" alt="${s.scr} ${s.vp}" style="width:100%;display:block" loading="lazy"/></figure>`).join('\n');
  fs.writeFileSync(path.join(OUT_DIR, 'gallery.html'), `<!doctype html><html lang="en"><head><meta charset="utf-8"/><title>Concept D Review Gallery (${tag})</title></head><body style="font-family:Inter,system-ui,sans-serif;background:#f4f6f9;color:#0f172a;margin:0;padding:24px"><div style="max-width:1480px;margin:0 auto"><h1 style="font-size:20px;margin-bottom:6px">Concept D — Nexus3PL Enterprise Screenshot Gallery (${tag})</h1><p style="color:#475569;margin-bottom:20px;font-size:13px">${report.executedCombos}/${report.plannedCombos} combos · ${report.a11yScans} axe scans · ${report.a11yFailures.length} a11y failures · ${report.overflows.length} overflows · fontLoaded=${report.fontLoaded}</p>${cards}</div></body></html>`);

  console.log(JSON.stringify(report, null, 2));
  const failedAssertions = Object.entries(report.assertions).filter(([, v]) => !v);
  if (report.overflows.length || report.consoleErrors.length || report.a11yFailures.length || failedAssertions.length || !report.fontLoaded) {
    console.error('CONCEPT D QA FAILED:', { overflows: report.overflows.length, consoleErrors: report.consoleErrors.length, a11yFailures: report.a11yFailures.length, failedAssertions, fontLoaded: report.fontLoaded });
    process.exit(1);
  }
}

main().catch((e) => { console.error(e); process.exit(1); });
