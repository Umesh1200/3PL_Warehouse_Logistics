/**
 * Targeted Negative Self-Tests for Concept D Verifier (P774A-R02).
 * Proves overlap & empty-row assertions fail honestly on defective inputs.
 */
import assert from 'node:assert/strict';
import { checkNoOverlapMetrics } from './verify-concept-d.mjs';

const tests = [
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
  ['rejects status/action count mismatch', () => {
    const r = checkNoOverlapMetrics({ rows: 4, statuses: 4, actions: 3, allNonZeroRects: true, noOverlap: true });
    assert.equal(r.ok, false);
    assert.equal(r.reason, 'status-action-count-mismatch');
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
  ['accepts valid populated non-overlapping rows', () => {
    const r = checkNoOverlapMetrics({ rows: 10, statuses: 10, actions: 10, allNonZeroRects: true, noOverlap: true });
    assert.equal(r.ok, true);
  }],
];

let passed = 0;
for (const [name, fn] of tests) {
  fn();
  console.log(`PASS: ${name}`);
  passed += 1;
}
console.log(`Negative self-tests passed: ${passed}/${tests.length}`);
