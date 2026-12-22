/**
 * Negative Self-Tests for Phase 7.7.6 Residual Verifier (P776-R03).
 */
import assert from 'node:assert/strict';
import { validateSectionCapture } from './verify-phase776.mjs';

const base = { tabActive: true, targetVisible: true, restrictedLeaked: false, popupInViewport: true, decodedWidth: 1440, decodedHeight: 900, reqWidth: 1440, reqHeight: 900, dpr: 1, captureMode: 'viewport' };

const cases = [
  ['rejects wrong showcase tab', { ...base, tabActive: false }, 'wrong-showcase-tab'],
  ['rejects component outside viewport', { ...base, targetVisible: false }, 'component-outside-viewport'],
  ['rejects popup clipped outside viewport (P776-R02)', { ...base, popupInViewport: false }, 'popup-clipped-outside-viewport'],
  ['rejects restricted KPI exposing amount', { ...base, restrictedLeaked: true }, 'restricted-kpi-leaked-amount'],
  ['rejects wrong DPR / width mismatch', { ...base, dpr: 2, decodedWidth: 1440 }, 'width-mismatch'],
  ['rejects height mismatch on viewport capture', { ...base, decodedHeight: 768 }, 'height-mismatch'],
  ['accepts valid DPR=2 section capture', { ...base, captureMode: 'section', dpr: 2, decodedWidth: 720, decodedHeight: 1500 }, null],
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
console.log(`Phase 7.7.6 residual negative self-tests passed: ${cases.length}/${cases.length}`);
