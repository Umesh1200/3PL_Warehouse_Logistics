/**
 * Negative Self-Tests for Phase 7.7.6 Verifier (P776-F05).
 */
import assert from 'node:assert/strict';
import { validateSectionCapture } from './verify-phase776.mjs';

const base = { tabActive: true, targetVisible: true, restrictedLeaked: false, decodedWidth: 1440, decodedHeight: 900, reqWidth: 1440, reqHeight: 900, dpr: 1, fullPage: false };

const cases = [
  ['rejects wrong showcase tab', { ...base, tabActive: false }, 'wrong-showcase-tab'],
  ['rejects component outside viewport', { ...base, targetVisible: false }, 'component-outside-viewport'],
  ['rejects restricted KPI exposing amount', { ...base, restrictedLeaked: true }, 'restricted-kpi-leaked-amount'],
  ['rejects width mismatch', { ...base, decodedWidth: 1366 }, 'width-mismatch'],
  ['rejects height mismatch on viewport capture', { ...base, decodedHeight: 768 }, 'height-mismatch'],
  ['accepts valid section capture', base, null],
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
console.log(`Phase 7.7.6 negative self-tests passed: ${cases.length}/${cases.length}`);
