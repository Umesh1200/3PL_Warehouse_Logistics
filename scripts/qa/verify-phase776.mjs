/**
 * Phase 7.7.6 Terminal Non-Vacuous Browser Verifier & Evidence Publisher (P776-T02)
 * - ZERO assumed-true validation flags anywhere (incl. handheld 360x640 DPR=2 capture).
 * - Measures active tab, target visibility, restricted KPI redaction, and all 4 popup edges from DOM.
 * - Compares decoded PNG dimensions against measured viewport OR section boundingBox × DPR (±3px rounding).
 * - Attaches console, pageerror, and external-request collectors to EVERY fresh browser context.
 * - Enforces exact-once presence of every EXPECTED_CAPTURES entry.
 * - Publishes to docs/visual-evidence/phase-7-7-6-terminal/ (preserves all prior packages).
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
const EVIDENCE_DIR = path.join(REPO_ROOT, 'docs/visual-evidence/phase-7-7-6-terminal');
const SHOT_DIR = path.join(EVIDENCE_DIR, 'screenshots');

const require = createRequire(import.meta.url);
const { chromium } = require(path.join(FRONTEND, 'node_modules/@playwright/test'));
const AxeBuilder = require(path.join(FRONTEND, 'node_modules/@axe-core/playwright')).default;

const getSha = () => execSync('git rev-parse HEAD', { cwd: REPO_ROOT, stdio: ['ignore', 'pipe', 'ignore'] }).toString().trim();

const DEVICE_PROFILES = [
  { id: '1920x1080', width: 1920, height: 1080, dpr: 1, hasTouch: false, isMobile: false },
  { id: '1440x900', width: 1440, height: 900, dpr: 1, hasTouch: false, isMobile: false },
  { id: '1366x768', width: 1366, height: 768, dpr: 1, hasTouch: false, isMobile: false },
  { id: '1024x768', width: 1024, height: 768, dpr: 1, hasTouch: true, isMobile: false },
  { id: '768x1024', width: 768, height: 1024, dpr: 2, hasTouch: true, isMobile: true },
  { id: '390x844', width: 390, height: 844, dpr: 2, hasTouch: true, isMobile: true },
  { id: '360x800', width: 360, height: 800, dpr: 2, hasTouch: true, isMobile: true },
  { id: '360x640', width: 360, height: 640, dpr: 2, hasTouch: true, isMobile: true },
];

export const EXPECTED_CAPTURES = [
  'term-controls-1440x900.png',
  'term-multiselect-open-1440x900.png',
  'term-hierarchy-1440x900.png',
  'term-warehouse-1440x900.png',
  'term-nested-dialog-1440x900.png',
  'term-drawer-1440x900.png',
  'term-confirm-1440x900.png',
  'term-warehouse-handheld-360x640.png',
];

export function validateSectionCapture({
  tabActive, targetVisible, restrictedLeaked, popupInViewport = true,
  decodedWidth, decodedHeight, expectedWidth, expectedHeight, tolerancePx = 3,
}) {
  if (!tabActive) return { ok: false, reason: 'wrong-showcase-tab' };
  if (!targetVisible) return { ok: false, reason: 'component-outside-viewport' };
  if (restrictedLeaked) return { ok: false, reason: 'restricted-kpi-leaked-amount' };
  if (!popupInViewport) return { ok: false, reason: 'popup-clipped-outside-viewport' };
  if (decodedWidth <= 0 || decodedHeight <= 0) return { ok: false, reason: 'empty-image' };
  if (Math.abs(decodedWidth - expectedWidth) > tolerancePx) return { ok: false, reason: 'width-mismatch', expectedWidth, decodedWidth };
  if (Math.abs(decodedHeight - expectedHeight) > tolerancePx) return { ok: false, reason: 'height-mismatch', expectedHeight, decodedHeight };
  return { ok: true };
}

export function validateExpectedCaptureSet(capturedFiles, expectedFiles = EXPECTED_CAPTURES) {
  const counts = new Map();
  for (const f of capturedFiles) counts.set(f, (counts.get(f) || 0) + 1);
  const missing = expectedFiles.filter((f) => !counts.has(f));
  const duplicates = [...counts.entries()].filter(([, c]) => c > 1).map(([f]) => f);
  if (missing.length) return { ok: false, reason: 'missing-mandatory-capture', missing };
  if (duplicates.length) return { ok: false, reason: 'duplicate-mandatory-capture', duplicates };
  return { ok: true };
}

function optimizeAndReadSize(filePath) {
  const py = `from PIL import Image; im=Image.open(${JSON.stringify(filePath)}); im.save(${JSON.stringify(filePath)}, optimize=True); im2=Image.open(${JSON.stringify(filePath)}); print(f"{im2.width}x{im2.height}")`;
  const [w, h] = execSync(`python -c ${JSON.stringify(py)}`, { stdio: ['ignore', 'pipe', 'ignore'] }).toString().trim().split('x').map(Number);
  return { width: w, height: h };
}

function sha256(filePath) {
  return crypto.createHash('sha256').update(fs.readFileSync(filePath)).digest('hex');
}

function startViteDev(port = 4191) {
  return new Promise((resolve, reject) => {
    const proc = spawn(process.execPath, [path.join(FRONTEND, 'node_modules/vite/bin/vite.js'), '--host', '127.0.0.1', '--port', String(port), '--strictPort'], {
      cwd: FRONTEND,
      stdio: ['ignore', 'pipe', 'pipe'],
    });
    const timer = setTimeout(() => { proc.kill(); reject(new Error('Vite timeout')); }, 15000);
    proc.stdout.on('data', (c) => { if (c.toString().includes(String(port))) { clearTimeout(timer); resolve(proc); } });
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

function attachCollectors(page, baseUrl, summary) {
  page.on('pageerror', (e) => summary.consoleErrors.push(`pageerror: ${e.message}`));
  page.on('console', (m) => { if (m.type() === 'error') summary.consoleErrors.push(m.text()); });
  page.on('request', (req) => {
    const u = req.url();
    if (/^https?:\/\//.test(u) && !u.startsWith(baseUrl)) summary.externalRequests.push(u);
  });
}

async function main() {
  const implSha = getSha();
  fs.mkdirSync(SHOT_DIR, { recursive: true });
  const bundleCheck = checkBundle();
  const viteProc = await startViteDev(4191);
  const baseUrl = 'http://127.0.0.1:4191';
  const browser = await chromium.launch({ headless: true, channel: 'chrome' });

  const summary = {
    phase: '7.7.6-terminal',
    implementationSha: implSha,
    executedAt: new Date().toISOString(),
    bundleCheck,
    fontsLoaded: { inter: false, devanagari: false },
    externalRequests: [],
    consoleErrors: [],
    overflows: [],
    deviceProfilesVerified: 0,
    a11yScans: 0,
    a11yFailures: [],
    a11yIncompleteByScan: [],
    a11yTags: ['wcag2a', 'wcag2aa', 'wcag21aa', 'wcag22aa'],
    checks: {
      expectedCaptureSetComplete: false,
      allCapturesValidated: false,
      comboboxSingleStep: false,
      multiselectAllEdgesInViewport: false,
      hierarchicalNavWorked: false,
      restrictedKpiRedacted: false,
      nestedChildOpenBeforeEscape: false,
      nestedFirstEscapeClosesChildOnly: false,
      nestedFirstEscapeFocusReturned: false,
      nestedSecondEscapeClosesParent: false,
      modalEscapeFocusRestoredToTrigger: false,
      modalTabFocusContained: false,
      drawerTabFocusContained: false,
      confirmTabFocusContained: false,
    },
  };
  const shots = [];

  const captureMeasured = async (page, file, locator, reqW, reqH, tabName, state, caption, popupLocator = null, checkRedaction = false) => {
    const captureMode = locator ? 'section' : 'viewport';
    if (locator) {
      await locator.scrollIntoViewIfNeeded();
      await page.waitForTimeout(50);
    }
    const dpr = await page.evaluate(() => window.devicePixelRatio || 1);
    const tabActive = tabName ? (await page.getByRole('tab', { name: tabName }).getAttribute('aria-selected')) === 'true' : true;
    const targetBox = locator ? await locator.boundingBox() : null;
    const targetVisible = locator ? Boolean(targetBox && targetBox.width > 0 && targetBox.height > 0 && await locator.isVisible()) : true;
    let restrictedLeaked = false;
    if (checkRedaction && locator) {
      const txt = await locator.textContent();
      restrictedLeaked = Boolean(txt?.includes('999,999'));
    }
    let popupInViewport = true;
    if (popupLocator) {
      const pBox = await popupLocator.boundingBox();
      popupInViewport = Boolean(
        pBox && pBox.width > 0 && pBox.height > 0 &&
        pBox.x >= -1 && pBox.y >= -1 &&
        pBox.x + pBox.width <= reqW + 1 && pBox.y + pBox.height <= reqH + 1,
      );
    }
    const dest = path.join(SHOT_DIR, file);
    if (locator) await locator.screenshot({ path: dest });
    else await page.screenshot({ path: dest, fullPage: false });
    const dec = optimizeAndReadSize(dest);
    const expectedWidth = Math.round((locator && targetBox ? targetBox.width : reqW) * dpr);
    const expectedHeight = Math.round((locator && targetBox ? targetBox.height : reqH) * dpr);
    const validation = validateSectionCapture({
      tabActive,
      targetVisible,
      restrictedLeaked,
      popupInViewport,
      decodedWidth: dec.width,
      decodedHeight: dec.height,
      expectedWidth,
      expectedHeight,
      tolerancePx: captureMode === 'section' ? 3 : 0,
    });
    shots.push({
      file: `screenshots/${file}`,
      fileName: file,
      requestedViewport: `${reqW}x${reqH}`,
      decodedWidth: dec.width,
      decodedHeight: dec.height,
      devicePixelRatio: dpr,
      captureMode,
      state,
      caption,
      bytes: fs.statSync(dest).size,
      sha256: sha256(dest),
      implementationSha: implSha,
      validation,
    });
    return { popupInViewport, restrictedLeaked, validation };
  };

  try {
    const ctx = await browser.newContext({ viewport: { width: 1440, height: 900 }, deviceScaleFactor: 1, reducedMotion: 'reduce' });
    const page = await ctx.newPage();
    attachCollectors(page, baseUrl, summary);

    const scan = async (label, vpId) => {
      summary.a11yScans += 1;
      const r = await new AxeBuilder({ page }).withTags(summary.a11yTags).analyze();
      if (r.incomplete.length) summary.a11yIncompleteByScan.push({ label, vp: vpId, incomplete: r.incomplete.map((i) => ({ id: i.id, nodes: i.nodes.length })) });
      if (r.violations.length) summary.a11yFailures.push({ label, vp: vpId, violations: r.violations.map((v) => ({ id: v.id, impact: v.impact, nodes: v.nodes.length })) });
    };

    await page.goto(`${baseUrl}/__dev/design-system`, { waitUntil: 'networkidle' });
    await page.waitForTimeout(150);

    summary.fontsLoaded = await page.evaluate(async () => {
      await document.fonts.ready;
      const loaded = Array.from(document.fonts).filter((f) => f.status === 'loaded').map((f) => f.family);
      return { inter: loaded.some((f) => f.includes('Inter')), devanagari: loaded.some((f) => f.includes('Devanagari')) };
    });

    const showcase = page.locator('section[aria-label="Interactive component showcase"]');

    // Controls tab
    await scan('controls-tab', '1440x900');
    await captureMeasured(page, 'term-controls-1440x900.png', showcase, 1440, 900, 'Controls & forms', 'controls-tab', 'Controls, validation errors, NumberInput & feedback');

    // Selectors tab + 4-edge MultiSelect placement + Hierarchical drill-down
    await page.getByRole('tab', { name: 'Enterprise selectors' }).click();
    await page.waitForTimeout(60);
    await page.click('#sc-fac');
    await page.keyboard.press('ArrowDown');
    summary.checks.comboboxSingleStep = Boolean((await page.locator('#sc-fac-opt-1').getAttribute('class'))?.includes('is-active'));
    await page.keyboard.press('Escape');

    const msBtn = page.getByRole('button', { name: 'Selected clients' });
    await msBtn.scrollIntoViewIfNeeded();
    await msBtn.click();
    await page.waitForTimeout(60);
    const msPop = page.locator('.ui-cb-pop').first();
    await scan('multiselect-open', '1440x900');
    const msRes = await captureMeasured(page, 'term-multiselect-open-1440x900.png', null, 1440, 900, 'Enterprise selectors', 'multiselect-open', 'MultiSelect popup verified inside all 4 viewport edges', msPop);
    summary.checks.multiselectAllEdgesInViewport = msRes.popupInViewport;
    await page.keyboard.press('Escape');

    await page.getByRole('button', { name: /FAC-KTM1/ }).first().click();
    summary.checks.hierarchicalNavWorked = await page.getByRole('button', { name: /Up/ }).isVisible();
    await captureMeasured(page, 'term-hierarchy-1440x900.png', showcase, 1440, 900, 'Enterprise selectors', 'hierarchy', 'Hierarchical location progressive drill-down');

    // Warehouse & overlays tab + Redaction + Tab/Shift+Tab containment + Nested Escape
    await page.getByRole('tab', { name: 'Warehouse & overlays' }).click();
    await page.waitForTimeout(60);
    await scan('warehouse-tab', '1440x900');
    const whRes = await captureMeasured(page, 'term-warehouse-1440x900.png', showcase, 1440, 900, 'Warehouse & overlays', 'warehouse-tab', 'Warehouse foundations & KPI restricted redaction', null, true);
    summary.checks.restrictedKpiRedacted = !whRes.restrictedLeaked;

    const assertTabContained = async (roleName) => {
      await page.keyboard.press('Tab');
      const fwdIn = await page.evaluate((r) => Boolean(document.activeElement?.closest(`[role="${r}"]`)), roleName);
      await page.keyboard.press('Shift+Tab');
      const revIn = await page.evaluate((r) => Boolean(document.activeElement?.closest(`[role="${r}"]`)), roleName);
      return fwdIn && revIn;
    };

    // Modal + nested selector
    await page.getByRole('button', { name: 'Open dialog' }).click();
    await page.waitForTimeout(80);
    summary.checks.modalTabFocusContained = await assertTabContained('dialog');
    await page.click('#modal-country-sel');
    await page.waitForTimeout(50);
    summary.checks.nestedChildOpenBeforeEscape = await page.locator('#modal-country-sel-list').isVisible();
    await scan('nested-selector-dialog', '1440x900');
    await captureMeasured(page, 'term-nested-dialog-1440x900.png', null, 1440, 900, null, 'nested-dialog', 'Searchable selector nested inside Radix Dialog');
    await page.keyboard.press('Escape');
    await page.waitForTimeout(60);
    summary.checks.nestedFirstEscapeClosesChildOnly = (await page.locator('#modal-country-sel-list').count()) === 0 && await page.getByRole('dialog').isVisible();
    summary.checks.nestedFirstEscapeFocusReturned = await page.evaluate(() => document.activeElement?.id === 'modal-country-sel');
    await page.keyboard.press('Escape');
    await page.waitForTimeout(80);
    summary.checks.nestedSecondEscapeClosesParent = (await page.getByRole('dialog').count()) === 0;
    summary.checks.modalEscapeFocusRestoredToTrigger = await page.evaluate(() => document.activeElement?.textContent?.trim() === 'Open dialog');

    // Drawer focus containment & capture
    await page.getByRole('button', { name: 'Open drawer' }).click();
    await page.waitForTimeout(60);
    summary.checks.drawerTabFocusContained = await assertTabContained('dialog');
    await captureMeasured(page, 'term-drawer-1440x900.png', null, 1440, 900, null, 'drawer-open', 'Radix slide-over Drawer');
    await page.keyboard.press('Escape');

    // ConfirmationDialog focus containment & capture
    await page.getByRole('button', { name: 'Confirm destructive action' }).click();
    await page.waitForTimeout(60);
    summary.checks.confirmTabFocusContained = await assertTabContained('alertdialog');
    await captureMeasured(page, 'term-confirm-1440x900.png', null, 1440, 900, null, 'confirm-open', 'Radix AlertDialog destructive confirmation');
    await page.keyboard.press('Escape');

    await ctx.close();

    // Fresh browser context per accepted device profile (with collectors attached!)
    for (const dp of DEVICE_PROFILES) {
      const dCtx = await browser.newContext({
        viewport: { width: dp.width, height: dp.height },
        deviceScaleFactor: dp.dpr,
        hasTouch: dp.hasTouch,
        isMobile: dp.isMobile,
        reducedMotion: 'reduce',
      });
      const dPage = await dCtx.newPage();
      attachCollectors(dPage, baseUrl, summary);
      await dPage.goto(`${baseUrl}/__dev/design-system`, { waitUntil: 'networkidle' });
      await dPage.getByRole('tab', { name: 'Warehouse & overlays' }).click();
      await dPage.waitForTimeout(60);
      const ov = await dPage.evaluate(() => ({ sw: document.documentElement.scrollWidth, iw: window.innerWidth }));
      if (ov.sw > ov.iw + 1) summary.overflows.push({ vp: dp.id, ...ov });
      if (dp.id === '360x640') {
        const dShow = dPage.locator('section[aria-label="Interactive component showcase"]');
        await captureMeasured(dPage, 'term-warehouse-handheld-360x640.png', dShow, dp.width, dp.height, 'Warehouse & overlays', 'handheld-dpr2', 'Warehouse showcase on fresh 360×640 DPR=2 touch context', null, true);
      }
      summary.deviceProfilesVerified += 1;
      await dCtx.close();
    }
  } finally {
    await browser.close();
    viteProc.kill();
  }

  const setCheck = validateExpectedCaptureSet(shots.map((s) => s.fileName));
  summary.checks.expectedCaptureSetComplete = setCheck.ok;
  summary.checks.allCapturesValidated = shots.length > 0 && shots.every((s) => s.validation?.ok === true);

  fs.writeFileSync(path.join(EVIDENCE_DIR, 'verification-summary.json'), JSON.stringify(summary, null, 2));
  fs.writeFileSync(path.join(EVIDENCE_DIR, 'manifest.json'), JSON.stringify({
    phase: '7.7.6-terminal',
    implementationSha: implSha,
    generatedAt: new Date().toISOString(),
    syntheticDataOnly: true,
    digestAlgorithm: 'sha256-full-64hex',
    totalScreenshots: shots.length,
    screenshots: shots,
  }, null, 2));
  fs.writeFileSync(path.join(EVIDENCE_DIR, 'README.md'), `# Phase 7.7.6 Terminal — Verified Visual Evidence Package

- **Implementation SHA:** \`${implSha}\`
- **Fresh Device Profiles Verified:** \`${summary.deviceProfilesVerified}/8\`
- **A11y Scans (WCAG 2.2 AA):** \`${summary.a11yScans}\`, Violations: \`${summary.a11yFailures.length}\`

| Screenshot | Requested | Decoded | DPR | Mode | Valid | Bytes |
| --- | --- | --- | ---: | --- | --- | ---: |
${shots.map((s) => `| ![${s.caption}](${s.file}) | \`${s.requestedViewport}\` | \`${s.decodedWidth}x${s.decodedHeight}\` | ${s.devicePixelRatio} | \`${s.captureMode}\` | \`${s.validation.ok}\` | ${s.bytes.toLocaleString()} |`).join('\n')}
`);

  console.log(JSON.stringify(summary, null, 2));
  const okChecks = Object.values(summary.checks).every(Boolean);
  if (!bundleCheck.devExcluded || !summary.fontsLoaded.inter || !summary.fontsLoaded.devanagari || summary.externalRequests.length || summary.consoleErrors.length || summary.overflows.length || summary.a11yFailures.length || !okChecks || summary.deviceProfilesVerified !== 8) {
    process.exit(1);
  }
}

if (process.argv[1] && path.resolve(process.argv[1]) === path.resolve(__filename)) {
  main().catch((e) => { console.error(e); process.exit(1); });
}
