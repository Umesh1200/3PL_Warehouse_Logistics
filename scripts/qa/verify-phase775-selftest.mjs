/**
 * Negative Self-Tests for Phase 7.7.5 Verifier (P775-F02G).
 * Proves the verifier FAILS on wrong viewport, missing focus ring, wrong density,
 * missing font, missing screen identity, and unexpected API/server error.
 */
import assert from 'node:assert/strict';
import { validateCaptureDimensions, validateDensityContract, evaluateGate } from './verify-phase775.mjs';

const basePassingGate = {
  bundleCheck: { devExcluded: true, hasInter: true, hasDeva: true },
  fontsLoaded: { inter: true, devanagari: true },
  externalRequests: [],
  unexpectedErrors: [],
  overflows: [],
  a11yFailures: [],
  densityOk: true,
  focusRingVisible: true,
  reducedMotionOk: true,
  identityFailures: [],
  dimensionFailures: [],
};

const tests = [
  ['rejects wrong viewport capture (P775-F01: 1440x900 PNG for 1366x768 request)', () => {
    const r = validateCaptureDimensions({ requestedWidth: 1366, requestedHeight: 768, decodedWidth: 1440, decodedHeight: 900, dpr: 1, fullPage: false });
    assert.equal(r.ok, false);
    assert.equal(r.reason, 'width-mismatch');
  }],
  ['accepts full-page capture taller than viewport', () => {
    const r = validateCaptureDimensions({ requestedWidth: 390, requestedHeight: 844, decodedWidth: 390, decodedHeight: 2150, dpr: 1, fullPage: true });
    assert.equal(r.ok, true);
  }],
  ['rejects incorrect touch density contract (34px instead of 44px)', () => {
    const r = validateDensityContract('touch', { btn: 34, inp: 34, rowContract: 52, rowHeight: 52 });
    assert.equal(r.ok, false);
    assert.equal(r.reason, 'btn-height-mismatch');
  }],
  ['rejects missing keyboard focus indicator', () => {
    const r = evaluateGate({ ...basePassingGate, focusRingVisible: false });
    assert.equal(r.ok, false);
    assert.ok(r.reasons.includes('focus-ring-missing'));
  }],
  ['rejects unavailable required font', () => {
    const r = evaluateGate({ ...basePassingGate, fontsLoaded: { inter: true, devanagari: false } });
    assert.equal(r.ok, false);
    assert.ok(r.reasons.includes('missing-required-font'));
  }],
  ['rejects failed screen identity', () => {
    const r = evaluateGate({ ...basePassingGate, identityFailures: [{ route: '/login', h1: 'Wrong' }] });
    assert.equal(r.ok, false);
    assert.ok(r.reasons.includes('screen-identity-failed'));
  }],
  ['rejects unexpected API / server error', () => {
    const r = evaluateGate({ ...basePassingGate, unexpectedErrors: ['HTTP 500 on /api/v1/inventory'] });
    assert.equal(r.ok, false);
    assert.ok(r.reasons.includes('unexpected-console-or-server-error'));
  }],
  ['accepts completely clean passing gate', () => {
    const r = evaluateGate(basePassingGate);
    assert.equal(r.ok, true);
  }],
];

let passed = 0;
for (const [name, fn] of tests) {
  fn();
  console.log(`PASS: ${name}`);
  passed += 1;
}
console.log(`Phase 7.7.5 negative self-tests passed: ${passed}/${tests.length}`);
