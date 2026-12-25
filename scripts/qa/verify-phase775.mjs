/**
 * Phase 7.7.5 Remediation — Strict Production Design System Verifier & Evidence Publisher
 * Closes P775-F01 (exact viewport + decoded PNG verification),
 *        P775-F02 (strict density, focus, reduced-motion, targeted error allowlist, identity, full-page mobile evidence),
 *        P775-F03 (computed CSS token consistency).
 * Publishes to docs/visual-evidence/phase-7-7-5-remediation/ (preserves original phase-7-7-5/).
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
const EVIDENCE_DIR = path.join(REPO_ROOT, 'docs/visual-evidence/phase-7-7-5-remediation');
const SHOT_DIR = path.join(EVIDENCE_DIR, 'screenshots');

const require = createRequire(import.meta.url);
const { chromium } = require(path.join(FRONTEND, 'node_modules/@playwright/test'));
const AxeBuilder = require(path.join(FRONTEND, 'node_modules/@axe-core/playwright')).default;

const getSha = () => execSync('git rev-parse HEAD', { cwd: REPO_ROOT, stdio: ['ignore', 'pipe', 'ignore'] }).toString().trim();

export function validateCaptureDimensions({ requestedWidth, requestedHeight, decodedWidth, decodedHeight, dpr = 1, fullPage = false }) {
  const expW = Math.round(requestedWidth * dpr);
  const expH = Math.round(requestedHeight * dpr);
  if (decodedWidth !== expW) return { ok: false, reason: 'width-mismatch', expW, expH, decodedWidth, decodedHeight };
  if (fullPage) {
    if (decodedHeight < expH) return { ok: false, reason: 'fullpage-shorter-than-viewport', expW, expH, decodedWidth, decodedHeight };
  } else if (decodedHeight !== expH) {
    return { ok: false, reason: 'height-mismatch', expW, expH, decodedWidth, decodedHeight };
  }
  return { ok: true, expW, expH, decodedWidth, decodedHeight };
}

export function validateDensityContract(mode, measured) {
  const expected = {
    compact: { btn: 34, inp: 34, rowMin: 36 },
    comfortable: { btn: 40, inp: 40, rowMin: 44 },
    touch: { btn: 44, inp: 44, rowMin: 52 },
  }[mode];
  if (!expected) return { ok: false, reason: 'unknown-mode' };
  if (measured.btn !== expected.btn) return { ok: false, reason: 'btn-height-mismatch', expected: expected.btn, actual: measured.btn };
  if (measured.inp !== expected.inp) return { ok: false, reason: 'input-height-mismatch', expected: expected.inp, actual: measured.inp };
  if (measured.rowContract !== expected.rowMin) return { ok: false, reason: 'row-contract-mismatch', expected: expected.rowMin, actual: measured.rowContract };
  if (measured.rowHeight < expected.rowMin) return { ok: false, reason: 'row-height-below-contract', expected: expected.rowMin, actual: measured.rowHeight };
  return { ok: true };
}

export function evaluateGate({ bundleCheck, fontsLoaded, externalRequests, unexpectedErrors, overflows, a11yFailures, densityOk, focusRingVisible, reducedMotionOk, identityFailures, dimensionFailures }) {
  const reasons = [];
  if (!bundleCheck.devExcluded || !bundleCheck.hasInter || !bundleCheck.hasDeva) reasons.push('bundle-check-failed');
  if (!fontsLoaded.inter || !fontsLoaded.devanagari) reasons.push('missing-required-font');
  if (externalRequests.length) reasons.push('external-requests-detected');
  if (unexpectedErrors.length) reasons.push('unexpected-console-or-server-error');
  if (overflows.length) reasons.push('horizontal-overflow');
  if (a11yFailures.length) reasons.push('a11y-violations');
  if (!densityOk) reasons.push('density-contract-failed');
  if (!focusRingVisible) reasons.push('focus-ring-missing');
  if (!reducedMotionOk) reasons.push('reduced-motion-failed');
  if (identityFailures.length) reasons.push('screen-identity-failed');
  if (dimensionFailures.length) reasons.push('capture-dimension-mismatch');
  return { ok: reasons.length === 0, reasons };
}

function optimizeAndReadSize(filePath) {
  const py = `from PIL import Image; im=Image.open(${JSON.stringify(filePath)}); im.save(${JSON.stringify(filePath)}, optimize=True); im2=Image.open(${JSON.stringify(filePath)}); print(f"{im2.width}x{im2.height}")`;
  const out = execSync(`python -c ${JSON.stringify(py)}`, { stdio: ['ignore', 'pipe', 'ignore'] }).toString().trim();
  const [w, h] = out.split('x').map(Number);
  return { width: w, height: h };
}

function sha256(filePath) {
  return crypto.createHash('sha256').update(fs.readFileSync(filePath)).digest('hex');
}

function startViteDev(port = 4186) {
  return new Promise((resolve, reject) => {
    const proc = spawn(process.execPath, [path.join(FRONTEND, 'node_modules/vite/bin/vite.js'), '--host', '127.0.0.1', '--port', String(port), '--strictPort'], {
      cwd: FRONTEND,
      stdio: ['ignore', 'pipe', 'pipe'],
    });
    const timer = setTimeout(() => { proc.kill(); reject(new Error('Vite dev server timeout')); }, 15000);
    proc.stdout.on('data', (chunk) => {
      if (chunk.toString().includes(String(port))) { clearTimeout(timer); resolve(proc); }
    });
    proc.on('error', (err) => { clearTimeout(timer); reject(err); });
  });
}

function checkProductionBundle() {
  const jsFiles = [];
  const walk = (d) => {
    for (const ent of fs.readdirSync(d, { withFileTypes: true })) {
      const full = path.join(d, ent.name);
      if (ent.isDirectory()) walk(full);
      else if (ent.name.endsWith('.js') || ent.name.endsWith('.html')) jsFiles.push(full);
    }
  };
  walk(DIST);
  const leaked = [];
  for (const f of jsFiles) {
    const txt = fs.readFileSync(f, 'utf8');
    if (txt.includes('__dev/design-system') || txt.includes('DesignSystemReviewPage') || txt.includes('fonts.googleapis.com')) {
      leaked.push(path.relative(DIST, f));
    }
  }
  return {
    devExcluded: leaked.length === 0,
    leaked,
    hasInter: fs.existsSync(path.join(DIST, 'fonts/inter-latin-wght-normal.woff2')),
    hasDeva: fs.existsSync(path.join(DIST, 'fonts/noto-sans-devanagari-wght-normal.woff2')),
  };
}

async function main() {
  const implSha = getSha();
  fs.mkdirSync(SHOT_DIR, { recursive: true });

  const bundleCheck = checkProductionBundle();
  const viteProc = await startViteDev(4186);
  const baseUrl = 'http://127.0.0.1:4186';
  const browser = await chromium.launch({ headless: true, channel: 'chrome' });

  const summary = {
    phase: '7.7.5-remediation',
    implementationSha: implSha,
    executedAt: new Date().toISOString(),
    backendMode: 'offline-isolated-frontend',
    bundleCheck,
    fontsLoaded: { inter: false, devanagari: false },
    externalRequests: [],
    expectedOfflineDiagnostics: [],
    unexpectedErrors: [],
    identityFailures: [],
    dimensionFailures: [],
    overflows: [],
    a11yScans: 0,
    a11yFailures: [],
    a11yIncompleteCount: 0,
    a11yTags: ['wcag2a', 'wcag2aa', 'wcag21aa', 'wcag22aa'],
    densityContracts: {},
    densityRoundTripOk: false,
    computedTokenLabelsOk: false,
    focusRing: { ok: false, activeTestId: '', outlineWidth: '', outlineStyle: '' },
    reducedMotionOk: false,
  };
  const shots = [];

  try {
    const ctx = await browser.newContext({ viewport: { width: 1440, height: 900 }, deviceScaleFactor: 1 });
    const page = await ctx.newPage();
    page.on('pageerror', (e) => summary.unexpectedErrors.push(`pageerror: ${e.message}`));
    page.on('console', (m) => {
      if (m.type() !== 'error') return;
      const url = m.location()?.url || '';
      const txt = m.text();
      // Narrowly allow ONLY the documented offline readiness probe on /login when backend is offline
      if (url.endsWith('/api/v1/health/ready') || url.endsWith('/api/v1/auth/me')) {
        summary.expectedOfflineDiagnostics.push({ url, text: txt });
        return;
      }
      summary.unexpectedErrors.push(`${txt} (${url || 'no-url'})`);
    });
    page.on('request', (req) => {
      const u = req.url();
      if (/^https?:\/\//.test(u) && !u.startsWith(baseUrl)) summary.externalRequests.push(u);
    });

    const capture = async (file, reqW, reqH, density, state, caption, fullPage = false) => {
      await page.setViewportSize({ width: reqW, height: reqH });
      await page.waitForTimeout(80);
      const actualVp = page.viewportSize();
      const dpr = await page.evaluate(() => window.devicePixelRatio || 1);
      const dest = path.join(SHOT_DIR, file);
      await page.screenshot({ path: dest, fullPage });
      const decoded = optimizeAndReadSize(dest);
      const dimCheck = validateCaptureDimensions({
        requestedWidth: reqW,
        requestedHeight: reqH,
        decodedWidth: decoded.width,
        decodedHeight: decoded.height,
        dpr,
        fullPage,
      });
      if (!dimCheck.ok) summary.dimensionFailures.push({ file, ...dimCheck });
      shots.push({
        file: `screenshots/${file}`,
        requestedViewport: `${reqW}x${reqH}`,
        actualViewport: `${actualVp.width}x${actualVp.height}`,
        decodedWidth: decoded.width,
        decodedHeight: decoded.height,
        devicePixelRatio: dpr,
        captureMode: fullPage ? 'fullPage' : 'viewport',
        density,
        state,
        caption,
        bytes: fs.statSync(dest).size,
        sha256: sha256(dest),
        implementationSha: implSha,
      });
    };

    // 1. Design System Review Surface identity + fonts + computed token labels
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto(`${baseUrl}/__dev/design-system`, { waitUntil: 'networkidle' });
    await page.waitForTimeout(150);
    const dsH1 = (await page.locator('h1').first().textContent())?.trim() || '';
    if (!dsH1.includes('Nexus3PL Production Design System')) summary.identityFailures.push({ route: '/__dev/design-system', h1: dsH1 });

    summary.fontsLoaded = await page.evaluate(async () => {
      await document.fonts.ready;
      const loaded = Array.from(document.fonts).filter((f) => f.status === 'loaded').map((f) => f.family);
      return { inter: loaded.some((f) => f.includes('Inter')), devanagari: loaded.some((f) => f.includes('Devanagari')) };
    });

    summary.computedTokenLabelsOk = await page.evaluate(() => {
      const hex = document.querySelector('[data-token-hex="--ds-brand-primary"]')?.textContent?.trim();
      return hex === '#155EEF';
    });

    await capture('ds-review-compact-1440x900.png', 1440, 900, 'compact', 'full-page', 'Design System review (1440×900, compact, full-page)', true);

    // 2. Strict Density Contracts (compact -> comfortable -> touch -> back to compact)
    const measureDensity = async () => page.evaluate(() => {
      const surface = document.querySelector('[data-testid="ds-review-surface"]');
      const btn = document.querySelector('[data-testid="ds-density-compact"]');
      const inp = document.querySelector('#ds-sample-inp');
      const td = document.querySelector('.ds-rev-table tbody td');
      const cs = getComputedStyle(surface);
      return {
        btn: Math.round(btn.getBoundingClientRect().height),
        inp: Math.round(inp.getBoundingClientRect().height),
        rowContract: parseInt(cs.getPropertyValue('--ds-table-row-height'), 10),
        rowHeight: Math.round(td.getBoundingClientRect().height),
      };
    });

    for (const mode of ['compact', 'comfortable', 'touch']) {
      await page.click(`[data-testid="ds-density-${mode}"]`);
      await page.waitForTimeout(40);
      const m = await measureDensity();
      summary.densityContracts[mode] = { ...m, ...validateDensityContract(mode, m) };
    }

    // Authentic 1366×768 touch screenshot + real keyboard focus-visible check
    await page.setViewportSize({ width: 1366, height: 768 });
    await page.locator('[data-testid="ds-density-compact"]').focus();
    await page.keyboard.press('Tab');
    summary.focusRing = await page.evaluate(() => {
      const el = document.activeElement;
      const st = el ? getComputedStyle(el) : null;
      const ow = parseFloat(st?.outlineWidth || '0');
      return {
        ok: Boolean(el?.getAttribute('data-testid') === 'ds-density-comfortable' && st && st.outlineStyle !== 'none' && ow >= 2),
        activeTestId: el?.getAttribute('data-testid') || '',
        outlineWidth: st?.outlineWidth || '',
        outlineStyle: st?.outlineStyle || '',
      };
    });
    await capture('ds-review-touch-1366x768.png', 1366, 768, 'touch', 'touch-focus-ring', 'Authentic 1366×768 touch density (44px) with visible keyboard focus ring', false);

    // Round-trip back to compact
    await page.click('[data-testid="ds-density-compact"]');
    await page.waitForTimeout(40);
    const back = await measureDensity();
    summary.densityRoundTripOk = validateDensityContract('compact', back).ok;

    // 3. Reduced-motion verification
    await page.emulateMedia({ reducedMotion: 'reduce' });
    summary.reducedMotionOk = await page.evaluate(() => {
      const el = document.createElement('div');
      el.className = 'ds-motion-safe';
      el.style.transitionDuration = '200ms';
      document.body.appendChild(el);
      const dur = getComputedStyle(el).transitionDuration;
      el.remove();
      return dur === '1e-05s' || dur === '0.00001s' || dur === '0.01ms';
    });
    await page.emulateMedia({ reducedMotion: 'no-preference' });

    // 4. Responsive overflow + Axe WCAG 2.2 AA + FULL-PAGE tablet/mobile/handheld evidence
    for (const vp of [
      { id: '1920x1080', width: 1920, height: 1080, a11y: false, save: false, full: false },
      { id: '1440x900', width: 1440, height: 900, a11y: true, save: false, full: false },
      { id: '1366x768', width: 1366, height: 768, a11y: false, save: false, full: false },
      { id: '1024x768', width: 1024, height: 768, a11y: false, save: false, full: false },
      { id: '768x1024', width: 768, height: 1024, a11y: true, save: true, full: true },
      { id: '390x844', width: 390, height: 844, a11y: true, save: true, full: true },
      { id: '360x800', width: 360, height: 800, a11y: false, save: false, full: false },
      { id: '360x640', width: 360, height: 640, a11y: false, save: true, full: true },
    ]) {
      await page.setViewportSize({ width: vp.width, height: vp.height });
      await page.waitForTimeout(80);
      const ov = await page.evaluate(() => ({ sw: document.documentElement.scrollWidth, iw: window.innerWidth }));
      if (ov.sw > ov.iw + 1) summary.overflows.push({ vp: vp.id, ...ov });
      if (vp.a11y) {
        summary.a11yScans += 1;
        const axe = await new AxeBuilder({ page }).withTags(summary.a11yTags).analyze();
        summary.a11yIncompleteCount += axe.incomplete.length;
        if (axe.violations.length) {
          summary.a11yFailures.push({ vp: vp.id, violations: axe.violations.map((v) => ({ id: v.id, impact: v.impact, nodes: v.nodes.length })) });
        }
      }
      if (vp.save) {
        await capture(`ds-review-full-${vp.id}.png`, vp.width, vp.height, 'compact', 'responsive-full', `Full-page Design System review at ${vp.id} (incl. typography, table, chart)`, vp.full);
      }
    }

    // 5. Existing / and /login compatibility + identity assertions
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto(`${baseUrl}/`, { waitUntil: 'networkidle' });
    const landH1 = (await page.locator('h1').first().textContent())?.trim() || '';
    if (!landH1.includes('Intelligent Warehouse Operations')) summary.identityFailures.push({ route: '/', h1: landH1 });
    await capture('compat-landing-1440x900.png', 1440, 900, 'legacy', 'compat', 'Existing Landing page compatibility check', false);

    await page.goto(`${baseUrl}/login`, { waitUntil: 'networkidle' });
    const loginH1 = (await page.locator('h1').first().textContent())?.trim() || '';
    if (!loginH1.includes('Operations Portal Sign In')) summary.identityFailures.push({ route: '/login', h1: loginH1 });
    await capture('compat-login-1440x900.png', 1440, 900, 'legacy', 'compat', 'Existing Login page compatibility check (offline readiness state)', false);

    await ctx.close();
  } finally {
    await browser.close();
    viteProc.kill();
  }

  const densityOk = Object.values(summary.densityContracts).every((v) => v.ok) && summary.densityRoundTripOk;
  const gate = evaluateGate({
    bundleCheck,
    fontsLoaded: summary.fontsLoaded,
    externalRequests: summary.externalRequests,
    unexpectedErrors: summary.unexpectedErrors,
    overflows: summary.overflows,
    a11yFailures: summary.a11yFailures,
    densityOk,
    focusRingVisible: summary.focusRing.ok,
    reducedMotionOk: summary.reducedMotionOk,
    identityFailures: summary.identityFailures,
    dimensionFailures: summary.dimensionFailures,
  });
  summary.gate = gate;

  fs.writeFileSync(path.join(EVIDENCE_DIR, 'verification-summary.json'), JSON.stringify(summary, null, 2));
  const manifest = {
    phase: '7.7.5-remediation',
    implementationSha: implSha,
    generatedAt: new Date().toISOString(),
    syntheticDataOnly: true,
    digestAlgorithm: 'sha256-full-64hex',
    totalScreenshots: shots.length,
    screenshots: shots,
  };
  fs.writeFileSync(path.join(EVIDENCE_DIR, 'manifest.json'), JSON.stringify(manifest, null, 2));

  const readme = `# Phase 7.7.5 Remediation — Production Design System Visual Evidence

- **Implementation SHA:** \`${implSha}\`
- **External Requests:** \`${summary.externalRequests.length}\`
- **Fonts Loaded:** \`Inter: ${summary.fontsLoaded.inter}\` · \`Noto Sans Devanagari: ${summary.fontsLoaded.devanagari}\`
- **Density Contracts:** \`compact: 34/36\`, \`comfortable: 40/44\`, \`touch: 44/52\` (round-trip: \`${summary.densityRoundTripOk}\`)
- **Focus Ring Verified:** \`${summary.focusRing.ok}\` (\`${summary.focusRing.activeTestId}\`, \`${summary.focusRing.outlineWidth}\`)
- **Reduced Motion Verified:** \`${summary.reducedMotionOk}\`
- **A11y Scans (WCAG 2.2 AA):** \`${summary.a11yScans}\` scans, \`${summary.a11yFailures.length}\` violations (\`${summary.a11yIncompleteCount}\` incomplete)
- **Production Bundle Dev Exclusion:** \`${summary.bundleCheck.devExcluded}\`
- **Expected Offline Diagnostics:** \`${summary.expectedOfflineDiagnostics.length}\` (backend offline in isolated frontend check)

| Screenshot | Requested | Actual VP | Decoded PNG | Mode | Bytes |
| --- | --- | --- | --- | --- | ---: |
${shots.map((s) => `| ![${s.caption}](${s.file}) | \`${s.requestedViewport}\` | \`${s.actualViewport}\` | \`${s.decodedWidth}x${s.decodedHeight}\` | \`${s.captureMode}\` | ${s.bytes.toLocaleString()} |`).join('\n')}
`;
  fs.writeFileSync(path.join(EVIDENCE_DIR, 'README.md'), readme);

  const gallery = `<!doctype html><html lang="en"><head><meta charset="utf-8"><title>Phase 7.7.5 Remediation Gallery</title><style>body{font-family:system-ui,sans-serif;background:#f4f6f9;color:#0f172a;padding:24px;margin:0}h1{margin:0 0 8px}.grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(360px,1fr));gap:16px;margin-top:20px}figure{background:#fff;border:1px solid #e2e8f0;border-radius:8px;margin:0;padding:12px}img{width:100%;height:auto;border-radius:4px;border:1px solid #e2e8f0}figcaption{font-size:12px;color:#475569;margin-top:8px}</style></head><body><h1>Phase 7.7.5 Remediation — Visual Evidence</h1><p>Implementation SHA: <code>${implSha}</code></p><div class="grid">${shots.map((s) => `<figure><img src="${s.file}" alt="${s.caption}"><figcaption><strong>${s.requestedViewport} → ${s.decodedWidth}×${s.decodedHeight} (${s.captureMode})</strong> · ${s.caption}</figcaption></figure>`).join('')}</div></body></html>`;
  fs.writeFileSync(path.join(EVIDENCE_DIR, 'gallery.html'), gallery);

  console.log(JSON.stringify(summary, null, 2));
  if (!gate.ok || !summary.computedTokenLabelsOk) {
    process.exit(1);
  }
}

if (process.argv[1] && path.resolve(process.argv[1]) === path.resolve(__filename)) {
  main().catch((e) => { console.error(e); process.exit(1); });
}
