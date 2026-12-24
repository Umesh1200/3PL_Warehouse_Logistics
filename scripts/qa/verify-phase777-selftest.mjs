/**
 * Browser-Backed Negative Self-Tests for Phase 7.7.7 Verifier (P777-F05).
 * Exercises the exact helpers exported by verify-phase777.mjs against real headless Chromium DOM
 * fixtures and temporary dist/ directories.
 */
import assert from 'node:assert/strict';
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';
import {
  checkBundleExclusion,
  validateShellMetrics,
  validateVqa016Cache,
  measureShellGeometry,
  measureActiveNavLinks,
} from './verify-phase777.mjs';

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);
const FRONTEND = path.resolve(__dirname, '../../src/UI/Nexus3PLFrontend');
const require = createRequire(import.meta.url);
const { chromium } = require(path.join(FRONTEND, 'node_modules/@playwright/test'));

let passed = 0;
const pass = (label) => { passed += 1; console.log(`PASS: ${label}`); };

async function main() {
  // 1. Unit checks for VQA-016 cache validation
  assert.equal(validateVqa016Cache(0, 0).ok, false);
  assert.equal(validateVqa016Cache(0, 0).reason, 'vqa016-missing-initial-fetch');
  pass('unit: rejects VQA-016 zero initial fetches');

  assert.equal(validateVqa016Cache(1, 3).ok, false);
  assert.equal(validateVqa016Cache(1, 3).reason, 'vqa016-unexpected-refetch');
  pass('unit: rejects VQA-016 incremental refetch across route transitions');

  assert.equal(validateVqa016Cache(1, 1).ok, true);
  pass('unit: accepts VQA-016 populated initial fetch with zero incremental fetches');

  // 2. Bundle exclusion negative fixture
  const tmpDist = fs.mkdtempSync(path.join(os.tmpdir(), 'n3-dist-test-'));
  try {
    fs.writeFileSync(path.join(tmpDist, 'leak-dev.js'), 'const x = "dev-login-shortcuts";');
    assert.equal(checkBundleExclusion(tmpDist).devExcluded, false);
    pass('fs: detects leaked dev-login-shortcuts in dist/');

    fs.writeFileSync(path.join(tmpDist, 'leak-dev.js'), 'const x = "__dev/design-system";');
    assert.equal(checkBundleExclusion(tmpDist).devExcluded, false);
    pass('fs: detects leaked __dev/design-system in dist/');

    fs.writeFileSync(path.join(tmpDist, 'leak-dev.js'), 'console.log("clean");');
    assert.equal(checkBundleExclusion(tmpDist).devExcluded, true);
    pass('fs: accepts clean dist/ bundle');
  } finally {
    fs.rmSync(tmpDist, { recursive: true, force: true });
  }

  // 3. Real browser-backed negative fixtures
  const browser = await chromium.launch({ headless: true, channel: 'chrome' });
  try {
    const ctx = await browser.newContext({ viewport: { width: 1440, height: 900 }, deviceScaleFactor: 1 });
    const page = await ctx.newPage();

    // Wrong sidebar width (260px instead of 240px)
    await page.setContent(`<aside class="n3-sidebar" style="width:260px;height:600px"></aside><header class="n3-header" style="height:52px"></header>`);
    const badSb = await measureShellGeometry(page);
    assert.equal(validateShellMetrics({ sidebarExpandedWidth: badSb.sbW, sidebarCollapsedWidth: 64, headerHeight: badSb.hdH, nativeSelectCount: badSb.nativeSelects }).ok, false);
    pass('browser: rejects wrong sidebar width (260px)');

    // Wrong header height (64px instead of 52px)
    await page.setContent(`<aside class="n3-sidebar" style="width:240px;height:600px"></aside><header class="n3-header" style="height:64px"></header>`);
    const badHd = await measureShellGeometry(page);
    assert.equal(validateShellMetrics({ sidebarExpandedWidth: badHd.sbW, sidebarCollapsedWidth: 64, headerHeight: badHd.hdH, nativeSelectCount: badHd.nativeSelects }).ok, false);
    pass('browser: rejects wrong header height (64px)');

    // Native <select> present inside header
    await page.setContent(`<aside class="n3-sidebar" style="width:240px;height:600px"></aside><header class="n3-header" style="height:52px"><select><option>A</option></select></header>`);
    const badSel = await measureShellGeometry(page);
    assert.equal(validateShellMetrics({ sidebarExpandedWidth: badSel.sbW, sidebarCollapsedWidth: 64, headerHeight: badSel.hdH, nativeSelectCount: badSel.nativeSelects }).ok, false);
    pass('browser: rejects native <select> inside header');

    // Duplicate aria-current="page" links
    await page.setContent(`<aside><a href="/app/inbound" aria-current="page">Inbound</a><a href="/app/inbound/putaway" aria-current="page">Putaway</a></aside>`);
    const dupAct = await measureActiveNavLinks(page, '/app/inbound/putaway');
    assert.equal(dupAct.ok, false);
    assert.equal(dupAct.count, 2);
    pass('browser: rejects duplicate aria-current="page" links');

    await ctx.close();
  } finally {
    await browser.close();
  }

  console.log(`Phase 7.7.7 browser-backed negative self-tests passed: ${passed}/${passed}`);
}

main().catch((err) => { console.error(err); process.exit(1); });
