/**
 * Negative Self-Tests for Phase 7.7.6 Terminal Verifier (P776-T02).
 */
import assert from 'node:assert/strict';
import { validateSectionCapture, validateExpectedCaptureSet, EXPECTED_CAPTURES } from './verify-phase776.mjs';

const base = { tabActive: true, targetVisible: true, restrictedLeaked: false, popupInViewport: true, decodedWidth: 1440, decodedHeight: 900, expectedWidth: 1440, expectedHeight: 900, tolerancePx: 0 };

const cases = [
  ['rejects wrong showcase tab', { ...base, tabActive: false }, 'wrong-showcase-tab'],
  ['rejects component outside viewport', { ...base, targetVisible: false }, 'component-outside-viewport'],
  ['rejects popup clipped outside viewport', { ...base, popupInViewport: false }, 'popup-clipped-outside-viewport'],
  ['rejects restricted KPI exposing amount', { ...base, restrictedLeaked: true }, 'restricted-kpi-leaked-amount'],
  ['rejects wrong width / DPR mismatch', { ...base, expectedWidth: 2880, decodedWidth: 1440 }, 'width-mismatch'],
  ['rejects wrong section height', { ...base, tolerancePx: 3, expectedHeight: 820, decodedHeight: 900 }, 'height-mismatch'],
  ['accepts exact viewport capture', base, null],
  ['accepts section capture within 3px rounding', { ...base, tolerancePx: 3, expectedWidth: 680, decodedWidth: 681, expectedHeight: 1500, decodedHeight: 1499 }, null],
];

for (const [name, input, expectedReason] of cases) {
  const res = validateSectionCapture(input);
  if (expectedReason) {
    assert.equal(res.ok, false, name);
    assert.equal(res.reason, expectedReason, name);
  } else {
    assert.equal(res.ok, true, name);
  }
  console.log(`PASS: ${name}`);
}

const missingSet = validateExpectedCaptureSet(EXPECTED_CAPTURES.slice(1));
assert.equal(missingSet.ok, false);
assert.equal(missingSet.reason, 'missing-mandatory-capture');
console.log('PASS: rejects missing mandatory capture');

const dupSet = validateExpectedCaptureSet([...EXPECTED_CAPTURES, EXPECTED_CAPTURES[0]]);
assert.equal(dupSet.ok, false);
assert.equal(dupSet.reason, 'duplicate-mandatory-capture');
console.log('PASS: rejects duplicate mandatory capture');

console.log(`Phase 7.7.6 terminal negative self-tests passed: ${cases.length + 2}/${cases.length + 2}`);
