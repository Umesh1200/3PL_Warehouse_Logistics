/**
 * Independent Visual Evidence Integrity Verifier (P774A-F04).
 * Confirms every file listed in manifest.json exists on disk with EXACT matching
 * byte size and complete 64-character SHA-256 digest. Exits NON-ZERO on any mismatch.
 *
 * Usage:
 *   node prototypes/phase-7-7-4/tests/verify-evidence-integrity.mjs docs/visual-evidence/phase-7-7-4A-final
 */
import fs from 'node:fs';
import path from 'node:path';
import crypto from 'node:crypto';

const targetDir = path.resolve(process.argv[2] || 'docs/visual-evidence/phase-7-7-4A-final');
const manifestPath = path.join(targetDir, 'manifest.json');
if (!fs.existsSync(manifestPath)) {
  console.error(`Missing manifest: ${manifestPath}`);
  process.exit(1);
}

const manifest = JSON.parse(fs.readFileSync(manifestPath, 'utf-8'));
const mismatches = [];
for (const entry of manifest.screenshots || []) {
  const full = path.join(targetDir, entry.file);
  if (!fs.existsSync(full)) {
    mismatches.push({ file: entry.file, reason: 'missing' });
    continue;
  }
  const buf = fs.readFileSync(full);
  const actualBytes = buf.length;
  const actualSha = crypto.createHash('sha256').update(buf).digest('hex');
  if (actualBytes !== entry.bytes || actualSha !== entry.sha256) {
    mismatches.push({ file: entry.file, reason: 'mismatch', expectedBytes: entry.bytes, actualBytes, expectedSha: entry.sha256, actualSha });
  }
}

console.log(JSON.stringify({
  dir: targetDir,
  implementationSha: manifest.implementationSha,
  checked: (manifest.screenshots || []).length,
  mismatches: mismatches.length,
}, null, 2));

if (mismatches.length) {
  console.error('INTEGRITY CHECK FAILED:', JSON.stringify(mismatches.slice(0, 10), null, 2));
  process.exit(1);
}
console.log('INTEGRITY CHECK PASSED: All manifest byte counts and full SHA-256 digests match 100%.');
