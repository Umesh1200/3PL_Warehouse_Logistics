/**
 * Isolated Playwright + @axe-core/playwright verifier for Phase 7.7.4 prototypes.
 * Reuses packages already installed in src/UI/Nexus3PLFrontend/node_modules WITHOUT modifying production files.
 * Tests 3 concepts × 8 screens × 8 viewports = 192 primary combinations + interactive flows.
 */
import http from 'node:http';
import fs from 'node:fs';
import path from 'node:path';
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);
const PROTO_ROOT = path.resolve(__dirname, '..');
const OUT_DIR = path.join(PROTO_ROOT, 'test-results');
const FRONTEND_NM = path.resolve(PROTO_ROOT, '../../src/UI/Nexus3PLFrontend/node_modules');

const require = createRequire(import.meta.url);
const { chromium } = require(path.join(FRONTEND_NM, '@playwright/test'));
const AxeBuilder = require(path.join(FRONTEND_NM, '@axe-core/playwright')).default;

const CONCEPTS = ['concept-a', 'concept-b', 'concept-c'];
const SCREENS = ['dashboard', 'inventory', 'master', 'receiving', 'analytics', 'tracking', 'components', 'login'];
const VIEWPORTS = [
  { id: '1920x1080', width: 1920, height: 1080 },
  { id: '1440x900', width: 1440, height: 900 },
  { id: '1366x768', width: 1366, height: 768 },
  { id: '1024x768', width: 1024, height: 768 },
  { id: '768x1024', width: 768, height: 1024 },
  { id: '390x844', width: 390, height: 844 },
  { id: '360x800', width: 360, height: 800 },
  { id: '360x640', width: 360, height: 640 },
];

const MIME = {
  '.html': 'text/html; charset=utf-8',
  '.css': 'text/css; charset=utf-8',
  '.js': 'text/javascript; charset=utf-8',
  '.svg': 'image/svg+xml',
  '.png': 'image/png',
};

function startServer() {
  return new Promise((resolve) => {
    const server = http.createServer((req, res) => {
      const urlPath = (req.url || '/').split('?')[0];
      let rel = decodeURIComponent(urlPath).replace(/^\/+/, '');
      if (!rel || rel.endsWith('/')) rel = path.join(rel, 'index.html');
      const full = path.resolve(PROTO_ROOT, rel);
      const target = fs.existsSync(full) && fs.statSync(full).isDirectory() ? path.join(full, 'index.html') : full;
      if (!target.startsWith(PROTO_ROOT) || !fs.existsSync(target)) {
        res.writeHead(404); res.end('Not found'); return;
      }
      res.writeHead(200, { 'Content-Type': MIME[path.extname(target)] || 'application/octet-stream' });
      fs.createReadStream(target).pipe(res);
    });
    server.listen(0, '127.0.0.1', () => {
      resolve({ server, port: server.address().port });
    });
  });
}

async function main() {
  fs.mkdirSync(OUT_DIR, { recursive: true });
  const { server, port } = await startServer();
  const baseUrl = `http://127.0.0.1:${port}`;
  const browser = await chromium.launch({ headless: true, channel: 'chrome' });

  const results = {
    plannedCombinations: CONCEPTS.length * SCREENS.length * VIEWPORTS.length,
    executedCombinations: 0,
    passedCombinations: 0,
    overflowFailures: [],
    consoleErrors: [],
    a11yViolations: [],
    interactions: {},
    metrics: {},
    screenshots: [],
  };

  try {
    const ctx = await browser.newContext({ viewport: { width: 1440, height: 900 } });
    const page = await ctx.newPage();
    page.on('pageerror', (err) => results.consoleErrors.push(err.message));
    page.on('console', (msg) => { if (msg.type() === 'error') results.consoleErrors.push(msg.text()); });

    // Capture launcher screenshot
    await page.goto(`${baseUrl}/`, { waitUntil: 'networkidle' });
    const launcherShot = path.join(OUT_DIR, 'launcher-1440x900.png');
    await page.screenshot({ path: launcherShot, fullPage: false });
    results.screenshots.push(launcherShot);

    // 192 primary screen × concept × viewport checks
    for (const concept of CONCEPTS) {
      for (const screen of SCREENS) {
        for (const vp of VIEWPORTS) {
          await page.setViewportSize({ width: vp.width, height: vp.height });
          await page.goto(`${baseUrl}/${concept}/?screen=${screen}&state=live`, { waitUntil: 'domcontentloaded' });
          await page.waitForTimeout(80);
          results.executedCombinations += 1;

          const overflow = await page.evaluate(() => document.documentElement.scrollWidth > window.innerWidth + 1);
          if (overflow) {
            const dims = await page.evaluate(() => ({ sw: document.documentElement.scrollWidth, iw: window.innerWidth }));
            results.overflowFailures.push({ concept, screen, vp: vp.id, ...dims });
          } else {
            results.passedCombinations += 1;
          }

          // Capture representative key screenshots
          if (
            (vp.id === '1440x900' && ['dashboard', 'inventory', 'master', 'receiving', 'analytics', 'tracking', 'components', 'login'].includes(screen)) ||
            (vp.id === '1366x768' && screen === 'inventory') ||
            (vp.id === '360x640' && ['dashboard', 'inventory'].includes(screen))
          ) {
            const shotPath = path.join(OUT_DIR, `${concept}_${screen}_${vp.id}.png`);
            await page.screenshot({ path: shotPath, fullPage: false });
            results.screenshots.push(shotPath);
          }

          // Run axe-core on desktop-standard for every concept × screen (24 full scans)
          if (vp.id === '1440x900') {
            const axe = await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa', 'wcag21aa']).analyze();
            if (axe.violations.length) {
              results.a11yViolations.push({
                concept, screen, vp: vp.id,
                violations: axe.violations.map((v) => ({ id: v.id, impact: v.impact, nodes: v.nodes.length, help: v.help })),
              });
            }
          }

          // Collect measurable metrics at 1366×768
          if (vp.id === '1366x768' && screen === 'inventory') {
            const m = await page.evaluate(() => {
              const sb = document.querySelector('.nx-sidebar');
              const tb = document.querySelector('.nx-topbar');
              const rows = Array.from(document.querySelectorAll('.inv-desktop-table tbody tr'));
              const vis = rows.filter((r) => { const rect = r.getBoundingClientRect(); return rect.top < window.innerHeight && rect.bottom > 0; }).length;
              return { sidebarW: sb ? Math.round(sb.getBoundingClientRect().width) : 0, headerH: tb ? Math.round(tb.getBoundingClientRect().height) : 0, visibleRows1366: vis };
            });
            results.metrics[concept] = m;
          }
        }
      }
    }

    // Interactive workflow assertions on Concept A
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto(`${baseUrl}/concept-a/?screen=dashboard&state=unavailable`, { waitUntil: 'domcontentloaded' });
    const unavailText = await page.textContent('main');
    results.interactions.honestyUnavailable = unavailText.includes('Health: Unavailable') && !unavailText.includes('100/100');

    await page.goto(`${baseUrl}/concept-a/?screen=inventory`, { waitUntil: 'domcontentloaded' });
    await page.fill('#inv-search-input', 'gelato');
    const filteredText = await page.textContent('.pagination-bar');
    results.interactions.inventorySearch = filteredText.includes('Showing 1–3 of 3');

    await page.click('#inv-clear-all');
    await page.click('[data-inv-inspect]');
    results.interactions.inventoryDrawer = await page.locator('.nx-overlay-panel').isVisible();
    await page.keyboard.press('Escape');

    await page.goto(`${baseUrl}/concept-a/?screen=receiving`, { waitUntil: 'domcontentloaded' });
    await page.fill('#rcv-barcode-input', '8901234560067');
    await page.press('#rcv-barcode-input', 'Enter');
    const toastTxt = await page.textContent('#nx-toast-host');
    results.interactions.receivingBarcodeScan = Boolean(toastTxt && toastTxt.includes('+1 scanned'));

    await page.goto(`${baseUrl}/concept-a/?screen=master`, { waitUntil: 'domcontentloaded' });
    await page.click('#mdm-new-btn');
    await page.click('#mdm-save-btn');
    results.interactions.masterValidation = await page.locator('#err-iso2').isVisible();
    await page.keyboard.press('Escape');

    await ctx.close();
  } finally {
    await browser.close();
    server.close();
  }

  fs.writeFileSync(path.join(OUT_DIR, 'verification-summary.json'), JSON.stringify(results, null, 2));
  console.log('=== PHASE 7.7.4 PROTOTYPE VERIFICATION SUMMARY ===');
  console.log(`Planned combos     : ${results.plannedCombinations}`);
  console.log(`Executed combos    : ${results.executedCombinations}`);
  console.log(`No-overflow passed : ${results.passedCombinations}`);
  console.log(`Overflow failures  : ${results.overflowFailures.length}`);
  console.log(`Console/JS errors  : ${results.consoleErrors.length}`);
  console.log(`A11y violation sets: ${results.a11yViolations.length}`);
  console.log(`Screenshots saved  : ${results.screenshots.length}`);
  console.log('Interactions       :', JSON.stringify(results.interactions));
  console.log('Metrics (1366x768) :', JSON.stringify(results.metrics));
  if (results.overflowFailures.length) console.log('Overflows:', JSON.stringify(results.overflowFailures.slice(0, 10)));
  if (results.a11yViolations.length) console.log('A11y:', JSON.stringify(results.a11yViolations));
  if (results.consoleErrors.length) console.log('ConsoleErrs:', JSON.stringify(results.consoleErrors));
}

main().catch((err) => { console.error(err); process.exit(1); });
