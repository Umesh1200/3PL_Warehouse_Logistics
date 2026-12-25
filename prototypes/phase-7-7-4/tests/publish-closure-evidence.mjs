/**
 * Focused Supplemental Closure Evidence Publisher (P774A-R01 & P774A-R02).
 * Captures handheld receiving before/after edits/after scan/over-receipt,
 * filtered inventory overlap check, dashboard loading state, and Chicago analytics.
 * Losslessly optimizes PNGs BEFORE calculating exact bytes & full 64-char SHA-256 digests.
 */
import http from 'node:http';
import fs from 'node:fs';
import path from 'node:path';
import crypto from 'node:crypto';
import { execSync } from 'node:child_process';
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);
const PROTO_ROOT = path.resolve(__dirname, '..');
const REPO_ROOT = path.resolve(PROTO_ROOT, '../..');
const OUT_DIR = path.resolve(REPO_ROOT, 'docs/visual-evidence/phase-7-7-4A-closure');
const IMG_DIR = path.join(OUT_DIR, 'screenshots');
const SUMMARY_SRC = path.join(PROTO_ROOT, 'test-results/concept-d-closure/verification-summary.json');
const FRONTEND_NM = path.join(REPO_ROOT, 'src/UI/Nexus3PLFrontend/node_modules');

const require = createRequire(import.meta.url);
const { chromium } = require(path.join(FRONTEND_NM, '@playwright/test'));
const MIME = { '.html': 'text/html; charset=utf-8', '.css': 'text/css; charset=utf-8', '.js': 'text/javascript; charset=utf-8', '.svg': 'image/svg+xml', '.woff2': 'font/woff2', '.png': 'image/png' };
const esc = (s) => String(s ?? '').replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;');
const getSha = () => execSync('git rev-parse HEAD', { cwd: REPO_ROOT, stdio: ['ignore', 'pipe', 'ignore'] }).toString().trim();
const fullSha256 = (p) => crypto.createHash('sha256').update(fs.readFileSync(p)).digest('hex');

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

function optimizePngs(dir) {
  const py = `
from pathlib import Path
from PIL import Image
for p in sorted(Path(r"${dir.replace(/\\/g, '\\\\')}").glob("*.png")):
    with Image.open(p) as im:
        im.save(p, format="PNG", optimize=True)
`;
  execSync('python -', { input: py, stdio: ['pipe', 'inherit', 'inherit'] });
}

async function main() {
  fs.rmSync(IMG_DIR, { recursive: true, force: true });
  fs.mkdirSync(IMG_DIR, { recursive: true });
  const implSha = getSha();
  const { server, port } = await startServer();
  const baseUrl = `http://127.0.0.1:${port}/concept-d/`;
  const browser = await chromium.launch({ headless: true, channel: 'chrome' });
  const entries = [];

  async function shot(page, file, screen, viewport, stateLabel, caption) {
    await page.waitForTimeout(80);
    await page.screenshot({ path: path.join(IMG_DIR, file), fullPage: false });
    entries.push({ file: `screenshots/${file}`, screen, viewport, interactionState: stateLabel, caption, implementationSha: implSha });
  }

  try {
    const ctx = await browser.newContext({ viewport: { width: 360, height: 640 } });
    const page = await ctx.newPage();

    // 1. Handheld receiving before manual edits
    await page.goto(`${baseUrl}?screen=receiving&facility=FAC-KTM1&reset=1`, { waitUntil: 'networkidle' });
    await shot(page, 'r01-handheld-receiving-initial.png', 'receiving', '360x640', 'initial', 'R01: Initial handheld Receiving (96 EA · 200 CS received, 2 EA damaged, 102 EA remaining)');

    // 2. Manual edits 96→100, 2→3
    const rec = page.locator('input[data-rl="RK-1"][data-f="received"]:visible');
    const dmg = page.locator('input[data-rl="RK-1"][data-f="damaged"]:visible');
    await rec.fill('100'); await rec.dispatchEvent('change');
    await dmg.fill('3'); await dmg.dispatchEvent('change');
    await shot(page, 'r01-handheld-receiving-after-edit.png', 'receiving', '360x640', 'after-manual-edit', 'R01: After manual edit 96→100 & 2→3 (100 EA · 200 CS received, 3 EA damaged, 97 EA remaining)');

    // 3. Barcode scan +1 EA
    await page.fill('#d-rcv-inp', '8901234560067');
    await page.press('#d-rcv-inp', 'Enter');
    await shot(page, 'r01-handheld-receiving-after-scan.png', 'receiving', '360x640', 'after-barcode-scan', 'R01: After barcode scan +1 EA (101 EA · 200 CS received, 3 EA damaged, 96 EA remaining)');

    // 4. Invalid over-receipt rejection
    await rec.fill('200'); await rec.dispatchEvent('change');
    await page.click('#d-rcv-confirm');
    await shot(page, 'r01-handheld-receiving-over-receipt-error.png', 'receiving', '360x640', 'over-receipt-rejected', 'R01: Over-receipt blocked from confirmation (remains In Progress)');

    // 5. Filtered inventory overlap verification (1366x768)
    await page.setViewportSize({ width: 1366, height: 768 });
    await page.goto(`${baseUrl}?screen=inventory&facility=FAC-KTM1&reset=1`, { waitUntil: 'networkidle' });
    await page.fill('#d-inv-search', 'gelato');
    await page.click('#dcb-d-inv-status');
    await page.locator('#dcb-list-d-inv-status .d-cb-opt', { hasText: 'Expiring' }).click();
    await shot(page, 'r02-filtered-inventory-1366x768.png', 'inventory', '1366x768', 'filtered-no-overlap', 'R02: Filtered Inventory at 1366×768 — Expiring clear of pinned Actions');

    // 6. Dashboard loading state
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto(`${baseUrl}?screen=dashboard&state=loading&facility=FAC-KTM1&reset=1`, { waitUntil: 'networkidle' });
    await shot(page, 'r02-dashboard-loading-1440x900.png', 'dashboard', '1440x900', 'loading', 'R02: Dashboard loading skeleton state (zero leaked live numbers)');

    // 7. Chicago analytics 30-day verification
    await page.goto(`${baseUrl}?screen=analytics&facility=FAC-ORD1&reset=1`, { waitUntil: 'networkidle' });
    await shot(page, 'r02-analytics-chicago-30d-1440x900.png', 'analytics', '1440x900', 'chicago-30d', 'R02: Chicago 30-day Analytics (73,650 units, USD partition)');

    await ctx.close();
  } finally {
    await browser.close();
    server.close();
  }

  optimizePngs(IMG_DIR);
  const manifest = entries.map((e) => {
    const abs = path.join(OUT_DIR, e.file);
    return { ...e, bytes: fs.statSync(abs).size, sha256: fullSha256(abs) };
  });

  fs.writeFileSync(path.join(OUT_DIR, 'manifest.json'), JSON.stringify({
    phase: '7.7.4A-closure',
    concept: 'concept-d',
    implementationSha: implSha,
    generatedAt: new Date().toISOString(),
    syntheticDataOnly: true,
    digestAlgorithm: 'sha256-full-64hex',
    totalScreenshots: manifest.length,
    screenshots: manifest,
  }, null, 2));

  const sumObj = fs.existsSync(SUMMARY_SRC) ? JSON.parse(fs.readFileSync(SUMMARY_SRC, 'utf-8')) : {};
  fs.writeFileSync(path.join(OUT_DIR, 'verification-summary.json'), JSON.stringify({ ...sumObj, publishedEvidenceCount: manifest.length }, null, 2));

  const rows = manifest.map((m) => `| \`${m.screen}\` | \`${m.viewport}\` | \`${m.interactionState}\` | [<img src="${m.file}" width="320" alt="${esc(m.caption)}"/>](${m.file})<br/>${m.caption} |`).join('\n');
  fs.writeFileSync(path.join(OUT_DIR, 'README.md'), `# Phase 7.7.4A Formal Closure — Supplemental Evidence (P774A-R01 & R02)\n\n- **Implementation SHA:** \`${implSha}\`\n- **Curated Screenshots:** **${manifest.length}** optimized PNGs (exact post-optimization byte counts & full 64-char SHA-256 digests)\n- **Verification Summary:** [verification-summary.json](verification-summary.json)\n- **Manifest:** [manifest.json](manifest.json)\n\n| Screen | Viewport | State | Preview |\n| --- | --- | --- | --- |\n${rows}\n`);

  console.log(`Published ${manifest.length} closure PNGs to ${OUT_DIR}`);
}

main().catch((e) => { console.error(e); process.exit(1); });
