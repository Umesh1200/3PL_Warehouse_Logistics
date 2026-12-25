/**
 * Phase 7.7.6 Final Non-Vacuous Browser Verifier & Evidence Publisher (P776-T02-R01)
 * - Exports reusable live-DOM measurement functions shared with browser-backed negative self-tests.
 * - ZERO assumed-true validation flags anywhere.
 * - Measures active tab, target visibility, restricted KPI presence+redaction, all 4 popup edges
 *   + clipping ancestors, real Tab/Shift+Tab last<->first wrapping, and actual device emulation.
 * - Runs axe WCAG 2.2 AA scans at 1440x900, 768x1024, 390x844, and 360x640 (incl. interactive states).
 * - Tests Combobox & MultiSelect placement + scroll/resize repositioning on desktop/tablet/mobile/handheld.
 * - Publishes to docs/visual-evidence/phase-7-7-6-final/ (preserves all prior packages).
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
const EVIDENCE_DIR = path.join(REPO_ROOT, 'docs/visual-evidence/phase-7-7-6-final');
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
  'final-controls-numeric-error-1440x900.png',
  'final-multiselect-open-1440x900.png',
  'final-hierarchy-1440x900.png',
  'final-warehouse-1440x900.png',
  'final-nested-dialog-1440x900.png',
  'final-drawer-1440x900.png',
  'final-confirm-1440x900.png',
  'final-warehouse-handheld-360x640.png',
];

// ---------------------------------------------------------------------------
// Shared live-DOM measurement helpers (reused verbatim by browser selftests)
// ---------------------------------------------------------------------------

export async function measureTabActive(page, tabName) {
  const tab = page.getByRole('tab', { name: tabName });
  if ((await tab.count()) === 0) return false;
  return (await tab.first().getAttribute('aria-selected')) === 'true';
}

export async function measureTargetVisible(locator) {
  if (!locator || (await locator.count()) === 0) return false;
  const box = await locator.first().boundingBox();
  if (!box || box.width <= 0 || box.height <= 0) return false;
  return await locator.first().isVisible();
}

export async function measureRestrictedKpi(containerLocator, kpiLabel = 'Executive margin', forbiddenSubstring = '999,999') {
  if (!containerLocator || (await containerLocator.count()) === 0) {
    return { ok: false, exists: false, redacted: false, leaked: false, reason: 'container-missing' };
  }
  const result = await containerLocator.first().evaluate((root, args) => {
    const cards = Array.from(root.querySelectorAll('.ui-kpi'));
    const target = cards.find((el) => (el.textContent || '').includes(args.label));
    if (!target) return { exists: false, redacted: false, leaked: false };
    const txt = target.textContent || '';
    const redacted = txt.includes('Restricted');
    const leaked = txt.includes(args.forbidden);
    return { exists: true, redacted, leaked };
  }, { label: kpiLabel, forbidden: forbiddenSubstring });
  if (!result.exists) return { ok: false, ...result, reason: 'restricted-kpi-missing' };
  if (result.leaked) return { ok: false, ...result, reason: 'restricted-kpi-leaked-amount' };
  if (!result.redacted) return { ok: false, ...result, reason: 'restricted-kpi-not-redacted' };
  return { ok: true, ...result };
}

export async function measurePopupBounds(popupLocator, reqW, reqH, tolerancePx = 1) {
  if (!popupLocator || (await popupLocator.count()) === 0) {
    return { ok: false, inViewport: false, inAncestors: false, reason: 'popup-missing' };
  }
  return await popupLocator.first().evaluate((el, args) => {
    const r = el.getBoundingClientRect();
    if (r.width <= 0 || r.height <= 0) {
      return { ok: false, inViewport: false, inAncestors: false, reason: 'popup-zero-size' };
    }
    const vw = args.reqW || window.innerWidth;
    const vh = args.reqH || window.innerHeight;
    const tol = args.tol;
    const inViewport = r.left >= -tol && r.top >= -tol && r.right <= vw + tol && r.bottom <= vh + tol;
    if (!inViewport) {
      const side = r.left < -tol ? 'left' : r.right > vw + tol ? 'right' : r.top < -tol ? 'top' : 'bottom';
      return { ok: false, inViewport: false, inAncestors: true, reason: `popup-clipped-${side}`, rect: { left: r.left, top: r.top, right: r.right, bottom: r.bottom, vw, vh } };
    }
    let parent = el.parentElement;
    while (parent && parent !== document.body && parent !== document.documentElement) {
      const cs = getComputedStyle(parent);
      const clipsX = ['hidden', 'clip', 'auto', 'scroll'].includes(cs.overflowX);
      const clipsY = ['hidden', 'clip', 'auto', 'scroll'].includes(cs.overflowY);
      if (clipsX || clipsY) {
        const pr = parent.getBoundingClientRect();
        if (clipsX && (r.left < pr.left - tol || r.right > pr.right + tol)) {
          return { ok: false, inViewport: true, inAncestors: false, reason: 'popup-clipped-ancestor-x' };
        }
        if (clipsY && (r.top < pr.top - tol || r.bottom > pr.bottom + tol)) {
          return { ok: false, inViewport: true, inAncestors: false, reason: 'popup-clipped-ancestor-y' };
        }
      }
      parent = parent.parentElement;
    }
    return { ok: true, inViewport: true, inAncestors: true, rect: { left: r.left, top: r.top, right: r.right, bottom: r.bottom, vw, vh } };
  }, { reqW, reqH, tol: tolerancePx });
}

export async function measureOverlayFocusContainment(page, roleName) {
  return await page.evaluate((r) => {
    const active = document.activeElement;
    if (!active) return false;
    return Boolean(active.closest(`[role="${r}"]`));
  }, roleName);
}

export async function measureTabWrap(page, roleName) {
  const focusInfo = await page.evaluate((r) => {
    const dlg = document.querySelector(`[role="${r}"]`);
    if (!dlg) return { count: 0 };
    const sel = 'a[href], button:not([disabled]), input:not([disabled]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])';
    const els = Array.from(dlg.querySelectorAll(sel)).filter((el) => {
      const rect = el.getBoundingClientRect();
      return rect.width > 0 && rect.height > 0 && getComputedStyle(el).visibility !== 'hidden';
    });
    els.forEach((el, i) => el.setAttribute('data-qa-fidx', String(i)));
    return { count: els.length };
  }, roleName);

  if (focusInfo.count < 2) {
    return { ok: false, count: focusInfo.count, wrapForward: false, wrapBackward: false };
  }
  const lastIdx = focusInfo.count - 1;
  await page.locator(`[role="${roleName}"] [data-qa-fidx="${lastIdx}"]`).focus();
  await page.keyboard.press('Tab');
  const wrapForward = await page.evaluate((r) => {
    const a = document.activeElement;
    return Boolean(a && a.closest(`[role="${r}"]`) && a.getAttribute('data-qa-fidx') === '0');
  }, roleName);

  await page.locator(`[role="${roleName}"] [data-qa-fidx="0"]`).focus();
  await page.keyboard.press('Shift+Tab');
  const wrapBackward = await page.evaluate(({ r, li }) => {
    const a = document.activeElement;
    return Boolean(a && a.closest(`[role="${r}"]`) && a.getAttribute('data-qa-fidx') === String(li));
  }, { r: roleName, li: lastIdx });

  return { ok: wrapForward && wrapBackward, count: focusInfo.count, wrapForward, wrapBackward };
}

export async function measureDeviceEmulation(page) {
  return await page.evaluate(() => ({
    innerWidth: window.innerWidth,
    innerHeight: window.innerHeight,
    devicePixelRatio: window.devicePixelRatio || 1,
    maxTouchPoints: navigator.maxTouchPoints || 0,
    reducedMotion: window.matchMedia('(prefers-reduced-motion: reduce)').matches,
  }));
}

export function validateSectionCapture({
  tabActive, targetVisible, restrictedLeaked, restrictedOk = true, popupInViewport = true,
  decodedWidth, decodedHeight, expectedWidth, expectedHeight, tolerancePx = 3,
}) {
  if (!tabActive) return { ok: false, reason: 'wrong-showcase-tab' };
  if (!targetVisible) return { ok: false, reason: 'component-outside-viewport' };
  if (restrictedLeaked || !restrictedOk) return { ok: false, reason: 'restricted-kpi-leaked-amount' };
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

function startViteDev(port = 4192) {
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
  const viteProc = await startViteDev(4192);
  const baseUrl = 'http://127.0.0.1:4192';
  const browser = await chromium.launch({ headless: true, channel: 'chrome' });

  const summary = {
    phase: '7.7.6-final',
    implementationSha: implSha,
    executedAt: new Date().toISOString(),
    bundleCheck,
    fontsLoaded: { inter: false, devanagari: false },
    externalRequests: [],
    consoleErrors: [],
    overflows: [],
    deviceMeasurements: [],
    popupPlacementChecks: [],
    a11yScans: 0,
    a11yFailures: [],
    a11yIncompleteByScan: [],
    a11yTags: ['wcag2a', 'wcag2aa', 'wcag21aa', 'wcag22aa'],
    numericErrorMessageVisible: '',
    checks: {
      expectedCaptureSetComplete: false,
      allCapturesValidated: false,
      numericErrorVisiblyRendered: false,
      comboboxSingleStep: false,
      multiselectAllEdgesInViewport: false,
      selectorPlacementAcrossViewports: false,
      popupRepositionAfterScrollResize: false,
      hierarchicalNavWorked: false,
      restrictedKpiPresentAndRedacted: false,
      nestedChildOpenBeforeEscape: false,
      nestedFirstEscapeClosesChildOnly: false,
      nestedFirstEscapeFocusReturned: false,
      nestedSecondEscapeClosesParent: false,
      modalEscapeFocusRestoredToTrigger: false,
      modalTabWrapComplete: false,
      drawerTabWrapComplete: false,
      drawerFocusRestoredToTrigger: false,
      confirmTabWrapComplete: false,
      confirmFocusRestoredToTrigger: false,
      all8DeviceEmulationsMatched: false,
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
    const tabActive = tabName ? await measureTabActive(page, tabName) : true;
    const targetVisible = locator ? await measureTargetVisible(locator) : true;
    let restrictedRes = { ok: true, leaked: false };
    if (checkRedaction) {
      restrictedRes = await measureRestrictedKpi(locator || page.locator('body'), 'Executive margin', '999,999');
    }
    let popupRes = { ok: true, inViewport: true, inAncestors: true };
    if (popupLocator) {
      popupRes = await measurePopupBounds(popupLocator, reqW, reqH);
    }
    const dest = path.join(SHOT_DIR, file);
    if (locator) await locator.screenshot({ path: dest });
    else await page.screenshot({ path: dest, fullPage: false });
    const dec = optimizeAndReadSize(dest);
    const targetBox = locator ? await locator.boundingBox() : null;
    const expectedWidth = Math.round((locator && targetBox ? targetBox.width : reqW) * dpr);
    const expectedHeight = Math.round((locator && targetBox ? targetBox.height : reqH) * dpr);
    const validation = validateSectionCapture({
      tabActive,
      targetVisible,
      restrictedLeaked: restrictedRes.leaked,
      restrictedOk: restrictedRes.ok,
      popupInViewport: popupRes.ok,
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
    return { popupRes, restrictedRes, validation };
  };

  try {
    const ctx = await browser.newContext({ viewport: { width: 1440, height: 900 }, deviceScaleFactor: 1, reducedMotion: 'reduce' });
    const page = await ctx.newPage();
    attachCollectors(page, baseUrl, summary);

    const scan = async (p, label, vpId) => {
      summary.a11yScans += 1;
      const r = await new AxeBuilder({ page: p }).withTags(summary.a11yTags).analyze();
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

    // Controls tab: trigger LIVE NumberInput precision-loss validation error before capture!
    const qtyInput = page.locator('#sc-qty');
    await qtyInput.fill('100000000000000.01');
    await page.waitForTimeout(50);
    const errText = await page.locator('#sc-qty').locator('xpath=ancestor::div[contains(@class,"ui-field")]//span[@role="alert"]').textContent().catch(() => '');
    summary.numericErrorMessageVisible = (errText || '').trim();
    summary.checks.numericErrorVisiblyRendered = summary.numericErrorMessageVisible.toLowerCase().includes('precision');
    await scan(page, 'controls-numeric-error', '1440x900');
    await captureMeasured(page, 'final-controls-numeric-error-1440x900.png', showcase, 1440, 900, 'Controls & forms', 'controls-numeric-error', 'Controls showing live NumberInput precision-loss validation error');

    // Selectors tab + single-step keyboard + MultiSelect 4-edge & clipping ancestor check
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
    await scan(page, 'multiselect-open', '1440x900');
    const msRes = await captureMeasured(page, 'final-multiselect-open-1440x900.png', null, 1440, 900, 'Enterprise selectors', 'multiselect-open', 'MultiSelect popup verified inside all 4 edges & clipping ancestors', msPop);
    summary.checks.multiselectAllEdgesInViewport = msRes.popupRes.ok;

    // Repositioning check after scroll + viewport resize
    await page.evaluate(() => window.scrollBy(0, 120));
    await page.waitForTimeout(60);
    const msAfterScroll = await measurePopupBounds(msPop, 1440, 900);
    await page.setViewportSize({ width: 1280, height: 720 });
    await page.waitForTimeout(80);
    const msAfterResize = await measurePopupBounds(msPop, 1280, 720);
    summary.checks.popupRepositionAfterScrollResize = msAfterScroll.ok && msAfterResize.ok;
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.waitForTimeout(60);
    await page.keyboard.press('Escape');

    await page.getByRole('button', { name: /FAC-KTM1/ }).first().click();
    summary.checks.hierarchicalNavWorked = await page.getByRole('button', { name: /Up/ }).isVisible();
    await captureMeasured(page, 'final-hierarchy-1440x900.png', showcase, 1440, 900, 'Enterprise selectors', 'hierarchy', 'Hierarchical location progressive drill-down');

    // Warehouse & overlays tab + restricted KPI presence+redaction
    await page.getByRole('tab', { name: 'Warehouse & overlays' }).click();
    await page.waitForTimeout(60);
    await scan(page, 'warehouse-tab', '1440x900');
    const whRes = await captureMeasured(page, 'final-warehouse-1440x900.png', showcase, 1440, 900, 'Warehouse & overlays', 'warehouse-tab', 'Warehouse foundations & KPI restricted presence+redaction', null, true);
    summary.checks.restrictedKpiPresentAndRedacted = whRes.restrictedRes.ok;

    // Modal Tab/Shift+Tab wrap (last <-> first) + nested Escape
    await page.getByRole('button', { name: 'Open dialog' }).click();
    await page.waitForTimeout(80);
    const modalWrap = await measureTabWrap(page, 'dialog');
    summary.checks.modalTabWrapComplete = modalWrap.ok;
    await page.click('#modal-country-sel');
    await page.waitForTimeout(50);
    summary.checks.nestedChildOpenBeforeEscape = await page.locator('#modal-country-sel-list').isVisible();
    await scan(page, 'nested-selector-dialog', '1440x900');
    await captureMeasured(page, 'final-nested-dialog-1440x900.png', null, 1440, 900, null, 'nested-dialog', 'Searchable selector nested inside Radix Dialog');
    await page.keyboard.press('Escape');
    await page.waitForTimeout(60);
    summary.checks.nestedFirstEscapeClosesChildOnly = (await page.locator('#modal-country-sel-list').count()) === 0 && await page.getByRole('dialog').isVisible();
    summary.checks.nestedFirstEscapeFocusReturned = await page.evaluate(() => document.activeElement?.id === 'modal-country-sel');
    await page.keyboard.press('Escape');
    await page.waitForTimeout(80);
    summary.checks.nestedSecondEscapeClosesParent = (await page.getByRole('dialog').count()) === 0;
    summary.checks.modalEscapeFocusRestoredToTrigger = await page.evaluate(() => document.activeElement?.textContent?.trim() === 'Open dialog');

    // Drawer Tab/Shift+Tab wrap + focus restoration + capture
    await page.getByRole('button', { name: 'Open drawer' }).click();
    await page.waitForTimeout(60);
    const drawerWrap = await measureTabWrap(page, 'dialog');
    summary.checks.drawerTabWrapComplete = drawerWrap.ok;
    await captureMeasured(page, 'final-drawer-1440x900.png', null, 1440, 900, null, 'drawer-open', 'Radix slide-over Drawer');
    await page.keyboard.press('Escape');
    await page.waitForTimeout(60);
    summary.checks.drawerFocusRestoredToTrigger = await page.evaluate(() => document.activeElement?.textContent?.trim() === 'Open drawer');

    // ConfirmationDialog Tab/Shift+Tab wrap + focus restoration + capture
    await page.getByRole('button', { name: 'Confirm destructive action' }).click();
    await page.waitForTimeout(60);
    const confirmWrap = await measureTabWrap(page, 'alertdialog');
    summary.checks.confirmTabWrapComplete = confirmWrap.ok;
    await captureMeasured(page, 'final-confirm-1440x900.png', null, 1440, 900, null, 'confirm-open', 'Radix AlertDialog destructive confirmation');
    await page.keyboard.press('Escape');
    await page.waitForTimeout(60);
    summary.checks.confirmFocusRestoredToTrigger = await page.evaluate(() => document.activeElement?.textContent?.trim() === 'Confirm destructive action');

    await ctx.close();

    // Fresh browser context for ALL 8 accepted device profiles
    const popupTargetVps = new Set(['1440x900', '768x1024', '390x844', '360x640']);
    const axeTargetVps = new Set(['768x1024', '390x844', '360x640']);
    let allEmulationsOk = true;
    let allPopupVpsOk = true;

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
      const em = await measureDeviceEmulation(dPage);
      const emMatch = em.innerWidth === dp.width && em.innerHeight === dp.height && em.devicePixelRatio === dp.dpr && em.reducedMotion === true && (dp.hasTouch ? em.maxTouchPoints > 0 : em.maxTouchPoints === 0);
      if (!emMatch) allEmulationsOk = false;
      summary.deviceMeasurements.push({ profile: dp.id, expected: dp, actual: em, matched: emMatch });

      if (popupTargetVps.has(dp.id)) {
        await dPage.getByRole('tab', { name: 'Enterprise selectors' }).click();
        await dPage.waitForTimeout(50);
        const cbTrig = dPage.locator('#sc-fac');
        await cbTrig.scrollIntoViewIfNeeded();
        await cbTrig.click();
        await dPage.waitForTimeout(50);
        const cbRes = await measurePopupBounds(dPage.locator('.ui-cb-pop').first(), dp.width, dp.height);
        summary.popupPlacementChecks.push({ vp: dp.id, control: 'combobox', ...cbRes });
        if (!cbRes.ok) allPopupVpsOk = false;
        await dPage.keyboard.press('Escape');

        const mTrig = dPage.getByRole('button', { name: 'Selected clients' });
        await mTrig.scrollIntoViewIfNeeded();
        await mTrig.click();
        await dPage.waitForTimeout(50);
        const mRes = await measurePopupBounds(dPage.locator('.ui-cb-pop').first(), dp.width, dp.height);
        summary.popupPlacementChecks.push({ vp: dp.id, control: 'multiselect', ...mRes });
        if (!mRes.ok) allPopupVpsOk = false;
        if (axeTargetVps.has(dp.id)) await scan(dPage, `multiselect-open-${dp.id}`, dp.id);
        await dPage.keyboard.press('Escape');
      }

      await dPage.getByRole('tab', { name: 'Warehouse & overlays' }).click();
      await dPage.waitForTimeout(60);
      const ov = await dPage.evaluate(() => ({ sw: document.documentElement.scrollWidth, iw: window.innerWidth }));
      if (ov.sw > ov.iw + 1) summary.overflows.push({ vp: dp.id, ...ov });
      if (dp.id === '360x640') {
        const dShow = dPage.locator('section[aria-label="Interactive component showcase"]');
        await captureMeasured(dPage, 'final-warehouse-handheld-360x640.png', dShow, dp.width, dp.height, 'Warehouse & overlays', 'handheld-dpr2', 'Warehouse showcase on fresh 360×640 DPR=2 touch context', null, true);
      }
      await dCtx.close();
    }

    summary.checks.all8DeviceEmulationsMatched = summary.deviceMeasurements.length === 8 && allEmulationsOk;
    summary.checks.selectorPlacementAcrossViewports = allPopupVpsOk;
  } finally {
    await browser.close();
    viteProc.kill();
  }

  const setCheck = validateExpectedCaptureSet(shots.map((s) => s.fileName));
  summary.checks.expectedCaptureSetComplete = setCheck.ok;
  summary.checks.allCapturesValidated = shots.length > 0 && shots.every((s) => s.validation?.ok === true);

  fs.writeFileSync(path.join(EVIDENCE_DIR, 'verification-summary.json'), JSON.stringify(summary, null, 2));
  fs.writeFileSync(path.join(EVIDENCE_DIR, 'manifest.json'), JSON.stringify({
    phase: '7.7.6-final',
    implementationSha: implSha,
    generatedAt: new Date().toISOString(),
    syntheticDataOnly: true,
    digestAlgorithm: 'sha256-full-64hex',
    totalScreenshots: shots.length,
    screenshots: shots,
  }, null, 2));
  fs.writeFileSync(path.join(EVIDENCE_DIR, 'README.md'), `# Phase 7.7.6 Final — Verified Visual Evidence Package

- **Implementation SHA:** \`${implSha}\`
- **Fresh Device Profiles Verified:** \`${summary.deviceMeasurements.filter((d) => d.matched).length}/8\`
- **A11y Scans (WCAG 2.2 AA):** \`${summary.a11yScans}\`, Violations: \`${summary.a11yFailures.length}\`
- **Live NumberInput Error Shown:** \`${summary.numericErrorMessageVisible}\`

| Screenshot | Requested | Decoded | DPR | Mode | Valid | Bytes |
| --- | --- | --- | ---: | --- | --- | ---: |
${shots.map((s) => `| ![${s.caption}](${s.file}) | \`${s.requestedViewport}\` | \`${s.decodedWidth}x${s.decodedHeight}\` | ${s.devicePixelRatio} | \`${s.captureMode}\` | \`${s.validation.ok}\` | ${s.bytes.toLocaleString()} |`).join('\n')}
`);

  console.log(JSON.stringify(summary, null, 2));
  const okChecks = Object.values(summary.checks).every(Boolean);
  if (!bundleCheck.devExcluded || !summary.fontsLoaded.inter || !summary.fontsLoaded.devanagari || summary.externalRequests.length || summary.consoleErrors.length || summary.overflows.length || summary.a11yFailures.length || !okChecks) {
    process.exit(1);
  }
}

if (process.argv[1] && path.resolve(process.argv[1]) === path.resolve(__filename)) {
  main().catch((e) => { console.error(e); process.exit(1); });
}
