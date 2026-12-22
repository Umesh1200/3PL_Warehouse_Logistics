/**
 * Browser-Backed Negative Self-Tests for Phase 7.7.6 Final Verifier (P776-T02-R01).
 * Uses real isolated headless Chromium pages to exercise the EXACT SAME measurement
 * functions exported by verify-phase776.mjs (NOT hardcoded booleans!).
 */
import assert from 'node:assert/strict';
import path from 'node:path';
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';
import {
  measureTabActive,
  measureTargetVisible,
  measureRestrictedKpi,
  measurePopupBounds,
  measureOverlayFocusContainment,
  validateSectionCapture,
  validateExpectedCaptureSet,
  EXPECTED_CAPTURES,
} from './verify-phase776.mjs';

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);
const FRONTEND = path.resolve(__dirname, '../../src/UI/Nexus3PLFrontend');
const require = createRequire(import.meta.url);
const { chromium } = require(path.join(FRONTEND, 'node_modules/@playwright/test'));

let passed = 0;
const pass = (label) => { passed += 1; console.log(`PASS: ${label}`); };

async function main() {
  // 1. Unit checks for capture-set & rounding contract
  assert.equal(validateExpectedCaptureSet(EXPECTED_CAPTURES.slice(1)).ok, false);
  pass('unit: rejects missing mandatory capture');
  assert.equal(validateExpectedCaptureSet([...EXPECTED_CAPTURES, EXPECTED_CAPTURES[0]]).ok, false);
  pass('unit: rejects duplicate mandatory capture');
  assert.equal(validateSectionCapture({
    tabActive: true, targetVisible: true, restrictedLeaked: false, restrictedOk: true, popupInViewport: true,
    decodedWidth: 681, decodedHeight: 1499, expectedWidth: 680, expectedHeight: 1500, tolerancePx: 3,
  }).ok, true);
  pass('unit: accepts section capture within 3px rounding');

  // 2. Real browser-backed negative fixtures
  const browser = await chromium.launch({ headless: true, channel: 'chrome' });
  try {
    const ctx = await browser.newContext({ viewport: { width: 800, height: 600 }, deviceScaleFactor: 1 });
    const page = await ctx.newPage();

    // Fixture A: Incorrect active showcase tab
    await page.setContent(`<div role="tablist"><button role="tab" aria-selected="true">Controls</button><button role="tab" aria-selected="false">Warehouse</button></div>`);
    assert.equal(await measureTabActive(page, 'Warehouse'), false);
    assert.equal(await measureTabActive(page, 'Controls'), true);
    pass('browser: detects incorrect active showcase tab');

    // Fixture B: Missing or hidden target component
    await page.setContent(`<div id="hidden-box" style="display:none;width:100px;height:100px">Hidden</div>`);
    assert.equal(await measureTargetVisible(page.locator('#missing-box')), false);
    assert.equal(await measureTargetVisible(page.locator('#hidden-box')), false);
    pass('browser: detects missing and hidden target component');

    // Fixture C: Horizontally clipped popup (extends right past viewport)
    await page.setContent(`<div id="pop-x" style="position:fixed;left:700px;top:100px;width:200px;height:120px;background:#fff">Clip X</div>`);
    const px = await measurePopupBounds(page.locator('#pop-x'), 800, 600);
    assert.equal(px.ok, false);
    assert.equal(px.reason, 'popup-clipped-right');
    pass('browser: detects horizontally clipped popup');

    // Fixture D: Vertically clipped popup (extends below viewport)
    await page.setContent(`<div id="pop-y" style="position:fixed;left:100px;top:520px;width:200px;height:150px;background:#fff">Clip Y</div>`);
    const py = await measurePopupBounds(page.locator('#pop-y'), 800, 600);
    assert.equal(py.ok, false);
    assert.equal(py.reason, 'popup-clipped-bottom');
    pass('browser: detects vertically clipped popup');

    // Fixture E: Restricted KPI value exposure AND absent restricted KPI
    await page.setContent(`<div id="wrap"><div class="ui-kpi"><span>Executive margin</span><strong>NPR 999,999.00</strong></div></div>`);
    const leak = await measureRestrictedKpi(page.locator('#wrap'), 'Executive margin', '999,999');
    assert.equal(leak.ok, false);
    assert.equal(leak.reason, 'restricted-kpi-leaked-amount');
    pass('browser: detects restricted KPI value exposure');

    await page.setContent(`<div id="wrap-empty"><div>Nothing here</div></div>`);
    const absent = await measureRestrictedKpi(page.locator('#wrap-empty'), 'Executive margin', '999,999');
    assert.equal(absent.ok, false);
    assert.equal(absent.reason, 'restricted-kpi-missing');
    pass('browser: rejects absent restricted KPI component');

    // Fixture F: Incorrect screenshot dimensions / DPR mismatch measured against real page viewport
    const dpr = await page.evaluate(() => window.devicePixelRatio || 1);
    const dims = validateSectionCapture({
      tabActive: true, targetVisible: true, restrictedLeaked: false, restrictedOk: true, popupInViewport: true,
      decodedWidth: 800, decodedHeight: 600, expectedWidth: 800 * 2, expectedHeight: 600 * 2, tolerancePx: 0,
    });
    assert.equal(dpr, 1);
    assert.equal(dims.ok, false);
    assert.equal(dims.reason, 'width-mismatch');
    pass('browser: detects incorrect screenshot dimensions / DPR mismatch');

    // Fixture G: Focus escaping an active overlay
    await page.setContent(`<button id="outside">Outside</button><div role="dialog"><button id="inside">Inside</button></div>`);
    await page.locator('#outside').focus();
    assert.equal(await measureOverlayFocusContainment(page, 'dialog'), false);
    await page.locator('#inside').focus();
    assert.equal(await measureOverlayFocusContainment(page, 'dialog'), true);
    pass('browser: detects focus escaping an active overlay');

    await ctx.close();
  } finally {
    await browser.close();
  }

  console.log(`Phase 7.7.6 browser-backed negative self-tests passed: ${passed}/${passed}`);
}

main().catch((err) => { console.error(err); process.exit(1); });
