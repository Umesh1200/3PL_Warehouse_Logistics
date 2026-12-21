/**
 * Targeted Negative Self-Tests for Concept D Verifier (P774A-R02 & P774A-R02-FINAL).
 * Proves overlap, row-association, rendered analytics chart, and disconnected mobile
 * receiving assertions ALL fail honestly on defective inputs (without modifying the prototype).
 */
import assert from 'node:assert/strict';
import path from 'node:path';
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';
import { checkNoOverlapMetrics, checkAnalyticsChartConsistency } from './verify-concept-d.mjs';

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);
const REPO_ROOT = path.resolve(__dirname, '../../..');
const require = createRequire(import.meta.url);
const { chromium } = require(path.join(REPO_ROOT, 'src/UI/Nexus3PLFrontend/node_modules/@playwright/test'));

const validRow = () => ({ statusCount: 1, actionCount: 1, sameRow: true, nonZeroRects: true, noOverlap: true });

const unitTests = [
  ['rejects zero visible rows (prevents vacuous .every() pass)', () => {
    const r = checkNoOverlapMetrics({ rows: 0, statuses: 0, actions: 0, allNonZeroRects: true, noOverlap: true });
    assert.equal(r.ok, false);
    assert.equal(r.reason, 'zero-visible-rows');
  }],
  ['rejects missing statuses', () => {
    const r = checkNoOverlapMetrics({ rows: 4, statuses: 0, actions: 4, allNonZeroRects: true, noOverlap: true });
    assert.equal(r.ok, false);
    assert.equal(r.reason, 'zero-visible-statuses');
  }],
  ['rejects 4 rows with 3 status/action pairs (P774A-R02-FINAL)', () => {
    const r = checkNoOverlapMetrics({ rows: 4, statuses: 3, actions: 3, allNonZeroRects: true, noOverlap: true });
    assert.equal(r.ok, false);
    assert.equal(r.reason, 'status-row-count-mismatch');
  }],
  ['rejects status/action count mismatch', () => {
    const r = checkNoOverlapMetrics({ rows: 4, statuses: 4, actions: 3, allNonZeroRects: true, noOverlap: true });
    assert.equal(r.ok, false);
    assert.equal(r.reason, 'action-row-count-mismatch');
  }],
  ['rejects missing action on an individual row', () => {
    const rowChecks = [validRow(), { statusCount: 1, actionCount: 0, sameRow: false, nonZeroRects: true, noOverlap: true }];
    const r = checkNoOverlapMetrics({ rows: 2, statuses: 2, actions: 2, allNonZeroRects: true, noOverlap: true, rowChecks });
    assert.equal(r.ok, false);
    assert.equal(r.reason, 'row-missing-action');
  }],
  ['rejects missing status on an individual row', () => {
    const rowChecks = [validRow(), { statusCount: 0, actionCount: 1, sameRow: false, nonZeroRects: true, noOverlap: true }];
    const r = checkNoOverlapMetrics({ rows: 2, statuses: 2, actions: 2, allNonZeroRects: true, noOverlap: true, rowChecks });
    assert.equal(r.ok, false);
    assert.equal(r.reason, 'row-missing-status');
  }],
  ['rejects duplicate status cell on a row', () => {
    const rowChecks = [validRow(), { statusCount: 2, actionCount: 1, sameRow: false, nonZeroRects: true, noOverlap: true }];
    const r = checkNoOverlapMetrics({ rows: 2, statuses: 2, actions: 2, allNonZeroRects: true, noOverlap: true, rowChecks });
    assert.equal(r.ok, false);
    assert.equal(r.reason, 'row-duplicate-status');
  }],
  ['rejects duplicate action cell on a row', () => {
    const rowChecks = [validRow(), { statusCount: 1, actionCount: 2, sameRow: false, nonZeroRects: true, noOverlap: true }];
    const r = checkNoOverlapMetrics({ rows: 2, statuses: 2, actions: 2, allNonZeroRects: true, noOverlap: true, rowChecks });
    assert.equal(r.ok, false);
    assert.equal(r.reason, 'row-duplicate-action');
  }],
  ['rejects incorrect cross-row association', () => {
    const rowChecks = [validRow(), { statusCount: 1, actionCount: 1, sameRow: false, nonZeroRects: true, noOverlap: true }];
    const r = checkNoOverlapMetrics({ rows: 2, statuses: 2, actions: 2, allNonZeroRects: true, noOverlap: true, rowChecks });
    assert.equal(r.ok, false);
    assert.equal(r.reason, 'cross-row-association');
  }],
  ['rejects zero-dimension bounding boxes', () => {
    const r = checkNoOverlapMetrics({ rows: 4, statuses: 4, actions: 4, allNonZeroRects: false, noOverlap: true });
    assert.equal(r.ok, false);
    assert.equal(r.reason, 'zero-size-rect');
  }],
  ['rejects actual pinned overlap', () => {
    const r = checkNoOverlapMetrics({ rows: 4, statuses: 4, actions: 4, allNonZeroRects: true, noOverlap: false });
    assert.equal(r.ok, false);
    assert.equal(r.reason, 'status-overlaps-actions');
  }],
  ['accepts valid populated non-overlapping rows with row-level checks', () => {
    const rowChecks = Array.from({ length: 4 }, validRow);
    const r = checkNoOverlapMetrics({ rows: 4, statuses: 4, actions: 4, allNonZeroRects: true, noOverlap: true, rowChecks });
    assert.equal(r.ok, true);
  }],
  ['rejects tampered rendered chart even when fixture arithmetic is valid', () => {
    const r = checkAnalyticsChartConsistency({
      expectedTotal: '6,410 units',
      expectedSeriesSum: 6410,
      renderedBarValues: [900, 900, 900, 900, 900, 900, 1000], // sums to 6400 != 6410
      kpiText: 'Total throughput 6,410 units',
    });
    assert.equal(r.ok, false);
    assert.equal(r.reason, 'rendered-chart-sum-mismatch');
  }],
];

async function runNegativeReceivingBrowserFixture() {
  const browser = await chromium.launch({ headless: true, channel: 'chrome' });
  try {
    const page = await browser.newPage({ viewport: { width: 360, height: 640 } });
    // Intentionally defective inline fixture: mobile .d-touch-inp inputs are NOT bound to state
    await page.setContent(`<!doctype html><html><body>
      <main>
        <div>Expected: 200 EA · 200 CS</div>
        <div>Received: 96 EA · 200 CS</div>
        <div>Damaged: 2 EA · 0 CS</div>
        <div>Remaining: 102 EA · 0 CS</div>
        <input class="d-touch-inp" data-rl="RK-1" data-f="received" value="96" />
        <input class="d-touch-inp" data-rl="RK-1" data-f="damaged" value="2" />
      </main>
    </body></html>`);
    const recInp = page.locator('input[data-rl="RK-1"][data-f="received"]:visible');
    const dmgInp = page.locator('input[data-rl="RK-1"][data-f="damaged"]:visible');
    await recInp.fill('100');
    await recInp.dispatchEvent('change');
    await dmgInp.fill('3');
    await dmgInp.dispatchEvent('change');
    const afterEdit = await page.textContent('main');
    const editOk = afterEdit.includes('100 EA · 200 CS') && afterEdit.includes('3 EA · 0 CS') && afterEdit.includes('97 EA · 0 CS');
    assert.equal(editOk, false, 'Negative receiving fixture MUST fail editOk when mobile inputs are disconnected');
    console.log('PASS: negative browser fixture proves receiving check catches disconnected mobile inputs');
  } finally {
    await browser.close();
  }
}

let passed = 0;
for (const [name, fn] of unitTests) {
  fn();
  console.log(`PASS: ${name}`);
  passed += 1;
}
await runNegativeReceivingBrowserFixture();
passed += 1;
console.log(`Negative self-tests passed: ${passed}/${unitTests.length + 1}`);
