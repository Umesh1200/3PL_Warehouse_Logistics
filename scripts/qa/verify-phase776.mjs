/**
 * Phase 7.7.6 — Shared Enterprise Component Library Playwright QA & Evidence Publisher
 * Tests all 8 viewports, interactive selectors, modal/drawer, axe-core WCAG 2.2 AA,
 * local fonts, zero external requests, and production bundle exclusion.
 */
import fs from 'node:fs';
import path from 'node:path';
import crypto from 'node:crypto';
import { execSync, spawn } from 'node:child_process';
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);
const REPO_ROOT = path.resolve(__dirname, '../..');
const FRONTEND = path.join(REPO_ROOT, 'src/UI/Nexus3PLFrontend');
const DIST = path.join(FRONTEND, 'dist');
const EVIDENCE_DIR = path.join(REPO_ROOT, 'docs/visual-evidence/phase-7-7-6');
const SHOT_DIR = path.join(EVIDENCE_DIR, 'screenshots');

const require = createRequire(import.meta.url);
const { chromium } = require(path.join(FRONTEND, 'node_modules/@playwright/test'));
const AxeBuilder = require(path.join(FRONTEND, 'node_modules/@axe-core/playwright')).default;

const getSha = () => execSync('git rev-parse HEAD', { cwd: REPO_ROOT, stdio: ['ignore', 'pipe', 'ignore'] }).toString().trim();

function optimizeAndReadSize(filePath) {
  const py = `from PIL import Image; im=Image.open(${JSON.stringify(filePath)}); im.save(${JSON.stringify(filePath)}, optimize=True); im2=Image.open(${JSON.stringify(filePath)}); print(f"{im2.width}x{im2.height}")`;
  const [w, h] = execSync(`python -c ${JSON.stringify(py)}`, { stdio: ['ignore', 'pipe', 'ignore'] }).toString().trim().split('x').map(Number);
  return { width: w, height: h };
}

function sha256(filePath) {
  return crypto.createHash('sha256').update(fs.readFileSync(filePath)).digest('hex');
}

function startViteDev(port = 4188) {
  return new Promise((resolve, reject) => {
    const proc = spawn(process.execPath, [path.join(FRONTEND, 'node_modules/vite/bin/vite.js'), '--host', '127.0.0.1', '--port', String(port), '--strictPort'], {
      cwd: FRONTEND,
      stdio: ['ignore', 'pipe', 'pipe'],
    });
    const timer = setTimeout(() => { proc.kill(); reject(new Error('Vite dev timeout')); }, 15000);
    proc.stdout.on('data', (chunk) => {
      if (chunk.toString().includes(String(port))) { clearTimeout(timer); resolve(proc); }
    });
    proc.on('error', (err) => { clearTimeout(timer); reject(err); });
  });
}

function checkBundle() {
  const leaked = [];
  const walk = (d) => {
    for (const ent of fs.readdirSync(d, { withFileTypes: true })) {
      const full = path.join(d, ent.name);
      if (ent.isDirectory()) walk(full);
      else if (ent.name.endsWith('.js') || ent.name.endsWith('.html')) {
        const txt = fs.readFileSync(full, 'utf8');
        if (txt.includes('ComponentShowcaseSection') || txt.includes('__dev/design-system')) leaked.push(path.relative(DIST, full));
      }
    }
  };
  walk(DIST);
  return { devExcluded: leaked.length === 0, leaked };
}

async function main() {
  const implSha = getSha();
  fs.mkdirSync(SHOT_DIR, { recursive: true });
  const bundleCheck = checkBundle();
  const viteProc = await startViteDev(4188);
  const baseUrl = 'http://127.0.0.1:4188';
  const browser = await chromium.launch({ headless: true, channel: 'chrome' });

  const summary = {
    phase: '7.7.6',
    implementationSha: implSha,
    executedAt: new Date().toISOString(),
    bundleCheck,
    fontsLoaded: { inter: false, devanagari: false },
    externalRequests: [],
    consoleErrors: [],
    overflows: [],
    a11yScans: 0,
    a11yFailures: [],
    a11yTags: ['wcag2a', 'wcag2aa', 'wcag21aa', 'wcag22aa'],
    interactions: { comboboxOpen: false, comboboxSingleStep: false, modalEscapeFocus: false, drawerOpen: false, chipRemoved: false },
  };
  const shots = [];

  try {
    const ctx = await browser.newContext({ viewport: { width: 1440, height: 900 }, deviceScaleFactor: 1 });
    const page = await ctx.newPage();
    page.on('pageerror', (e) => summary.consoleErrors.push(e.message));
    page.on('console', (m) => { if (m.type() === 'error') summary.consoleErrors.push(m.text()); });
    page.on('request', (req) => {
      const u = req.url();
      if (/^https?:\/\//.test(u) && !u.startsWith(baseUrl)) summary.externalRequests.push(u);
    });

    const capture = async (file, w, h, state, caption, fullPage = false) => {
      await page.setViewportSize({ width: w, height: h });
      await page.waitForTimeout(80);
      const dpr = await page.evaluate(() => window.devicePixelRatio || 1);
      const dest = path.join(SHOT_DIR, file);
      await page.screenshot({ path: dest, fullPage });
      const dec = optimizeAndReadSize(dest);
      shots.push({
        file: `screenshots/${file}`,
        requestedViewport: `${w}x${h}`,
        decodedWidth: dec.width,
        decodedHeight: dec.height,
        devicePixelRatio: dpr,
        captureMode: fullPage ? 'fullPage' : 'viewport',
        state,
        caption,
        bytes: fs.statSync(dest).size,
        sha256: sha256(dest),
        implementationSha: implSha,
      });
    };

    await page.goto(`${baseUrl}/__dev/design-system`, { waitUntil: 'networkidle' });
    await page.waitForTimeout(150);

    summary.fontsLoaded = await page.evaluate(async () => {
      await document.fonts.ready;
      const loaded = Array.from(document.fonts).filter((f) => f.status === 'loaded').map((f) => f.family);
      return { inter: loaded.some((f) => f.includes('Inter')), devanagari: loaded.some((f) => f.includes('Devanagari')) };
    });

    // Scroll to Component Showcase and capture Controls tab
    await page.getByRole('heading', { name: /Shared Enterprise Component Library/i }).scrollIntoViewIfNeeded();
    await capture('ui-controls-1440x900.png', 1440, 900, 'controls-tab', 'Controls, forms, validation & feedback states (1440×900)');

    // Selectors tab + open combobox + single-step ArrowDown
    await page.getByRole('tab', { name: 'Enterprise selectors' }).click();
    await page.waitForTimeout(80);
    await page.click('#sc-fac');
    summary.interactions.comboboxOpen = await page.locator('#sc-fac-list').isVisible();
    await page.keyboard.press('ArrowDown');
    const actClass = await page.locator('#sc-fac-opt-1').getAttribute('class');
    summary.interactions.comboboxSingleStep = Boolean(actClass?.includes('is-active'));
    await capture('ui-selectors-open-1440x900.png', 1440, 900, 'combobox-open', 'Open searchable Facility selector with Nepal/US names');
    await page.keyboard.press('Escape');

    // Multi-select chip removal
    await page.getByRole('button', { name: /Remove Apex/i }).click();
    summary.interactions.chipRemoved = (await page.getByRole('button', { name: /Remove Apex/i }).count()) === 0;

    // Warehouse & overlays tab + Modal + Drawer
    await page.getByRole('tab', { name: 'Warehouse & overlays' }).click();
    await page.waitForTimeout(80);
    await capture('ui-warehouse-1440x900.png', 1440, 900, 'warehouse-tab', 'Warehouse foundations (BarcodeInput, Currency, LocalizedDate, EvidenceBadges)');

    const openModalBtn = page.getByRole('button', { name: 'Open dialog' });
    await openModalBtn.click();
    await page.waitForTimeout(60);
    await capture('ui-modal-open-1440x900.png', 1440, 900, 'modal-open', 'Accessible Dialog overlay (Escape + focus restore)');
    const axeModal = await new AxeBuilder({ page }).withTags(summary.a11yTags).analyze();
    summary.a11yScans += 1;
    if (axeModal.violations.length) summary.a11yFailures.push({ state: 'modal-open', violations: axeModal.violations.map((v) => v.id) });
    await page.keyboard.press('Escape');
    await page.waitForTimeout(60);
    summary.interactions.modalEscapeFocus = await page.evaluate(() => document.activeElement?.textContent?.trim() === 'Open dialog');

    await page.getByRole('button', { name: 'Open drawer' }).click();
    await page.waitForTimeout(60);
    summary.interactions.drawerOpen = await page.getByRole('dialog').isVisible();
    await capture('ui-drawer-open-1440x900.png', 1440, 900, 'drawer-open', 'Slide-over Drawer overlay');
    await page.keyboard.press('Escape');

    // 8-viewport responsive overflow + axe scans
    for (const vp of [
      { id: '1920x1080', w: 1920, h: 1080, a11y: false, save: false },
      { id: '1440x900', w: 1440, h: 900, a11y: true, save: false },
      { id: '1366x768', w: 1366, h: 768, a11y: false, save: true },
      { id: '1024x768', w: 1024, h: 768, a11y: false, save: false },
      { id: '768x1024', w: 768, h: 1024, a11y: true, save: true },
      { id: '390x844', w: 390, h: 844, a11y: true, save: true },
      { id: '360x800', w: 360, h: 800, a11y: false, save: false },
      { id: '360x640', w: 360, h: 640, a11y: false, save: true },
    ]) {
      await page.setViewportSize({ width: vp.w, height: vp.h });
      await page.waitForTimeout(60);
      const ov = await page.evaluate(() => ({ sw: document.documentElement.scrollWidth, iw: window.innerWidth }));
      if (ov.sw > ov.iw + 1) summary.overflows.push({ vp: vp.id, ...ov });
      if (vp.a11y) {
        summary.a11yScans += 1;
        const axe = await new AxeBuilder({ page }).withTags(summary.a11yTags).analyze();
        if (axe.violations.length) summary.a11yFailures.push({ vp: vp.id, violations: axe.violations.map((v) => v.id) });
      }
      if (vp.save) await capture(`ui-warehouse-${vp.id}.png`, vp.w, vp.h, 'responsive', `Shared UI showcase at ${vp.id}`);
    }

    await ctx.close();
  } finally {
    await browser.close();
    viteProc.kill();
  }

  fs.writeFileSync(path.join(EVIDENCE_DIR, 'verification-summary.json'), JSON.stringify(summary, null, 2));
  fs.writeFileSync(path.join(EVIDENCE_DIR, 'manifest.json'), JSON.stringify({
    phase: '7.7.6',
    implementationSha: implSha,
    generatedAt: new Date().toISOString(),
    syntheticDataOnly: true,
    digestAlgorithm: 'sha256-full-64hex',
    totalScreenshots: shots.length,
    screenshots: shots,
  }, null, 2));
  fs.writeFileSync(path.join(EVIDENCE_DIR, 'README.md'), `# Phase 7.7.6 — Shared Enterprise Component Library Visual Evidence

- **Implementation SHA:** \`${implSha}\`
- **Fonts Loaded:** \`Inter: ${summary.fontsLoaded.inter}\` · \`Noto Sans Devanagari: ${summary.fontsLoaded.devanagari}\`
- **A11y Scans (WCAG 2.2 AA):** \`${summary.a11yScans}\`, Violations: \`${summary.a11yFailures.length}\`
- **Production Bundle Dev Exclusion:** \`${summary.bundleCheck.devExcluded}\`

| Screenshot | Viewport | Decoded | DPR | Bytes |
| --- | --- | --- | ---: | ---: |
${shots.map((s) => `| ![${s.caption}](${s.file}) | \`${s.requestedViewport}\` | \`${s.decodedWidth}x${s.decodedHeight}\` | ${s.devicePixelRatio} | ${s.bytes.toLocaleString()} |`).join('\n')}
`);

  console.log(JSON.stringify(summary, null, 2));
  const okInt = Object.values(summary.interactions).every(Boolean);
  if (!bundleCheck.devExcluded || !summary.fontsLoaded.inter || !summary.fontsLoaded.devanagari || summary.externalRequests.length || summary.consoleErrors.length || summary.overflows.length || summary.a11yFailures.length || !okInt) {
    process.exit(1);
  }
}

main().catch((e) => { console.error(e); process.exit(1); });
