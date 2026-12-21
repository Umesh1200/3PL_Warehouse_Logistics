/**
 * Phase 7.7.5 — Production Design System Automated QA & Evidence Publisher
 * Verifies:
 *  - Dev-only review surface loads local OFL Inter + Noto Sans Devanagari (zero external CDN requests)
 *  - WCAG 2.2 AA axe scans across desktop, tablet, mobile, and handheld
 *  - Density switching (compact -> comfortable -> touch) changes row/control height
 *  - Zero console/page errors & zero horizontal overflow
 *  - Production dist/ EXCLUDES dev-only review surface & INCLUDES local WOFF2 fonts
 *  - Existing / and /login compatibility checks
 *  - Curated losslessly-optimized PNG evidence with full 64-hex SHA-256 manifest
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
const EVIDENCE_DIR = path.join(REPO_ROOT, 'docs/visual-evidence/phase-7-7-5');
const SHOT_DIR = path.join(EVIDENCE_DIR, 'screenshots');

const require = createRequire(import.meta.url);
const { chromium } = require(path.join(FRONTEND, 'node_modules/@playwright/test'));
const AxeBuilder = require(path.join(FRONTEND, 'node_modules/@axe-core/playwright')).default;

const getSha = () => execSync('git rev-parse HEAD', { cwd: REPO_ROOT, stdio: ['ignore', 'pipe', 'ignore'] }).toString().trim();

function optimizePng(filePath) {
  const py = `from PIL import Image; im=Image.open(${JSON.stringify(filePath)}); im.save(${JSON.stringify(filePath)}, optimize=True)`;
  execSync(`python -c ${JSON.stringify(py)}`, { stdio: 'ignore' });
}

function sha256(filePath) {
  return crypto.createHash('sha256').update(fs.readFileSync(filePath)).digest('hex');
}

function startViteDev(port = 4185) {
  return new Promise((resolve, reject) => {
    const proc = spawn(process.execPath, [path.join(FRONTEND, 'node_modules/vite/bin/vite.js'), '--host', '127.0.0.1', '--port', String(port), '--strictPort'], {
      cwd: FRONTEND,
      stdio: ['ignore', 'pipe', 'pipe'],
    });
    const timer = setTimeout(() => { proc.kill(); reject(new Error('Vite dev server timeout')); }, 15000);
    proc.stdout.on('data', (chunk) => {
      if (chunk.toString().includes(String(port))) {
        clearTimeout(timer);
        resolve(proc);
      }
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
  const hasInter = fs.existsSync(path.join(DIST, 'fonts/inter-latin-wght-normal.woff2'));
  const hasDeva = fs.existsSync(path.join(DIST, 'fonts/noto-sans-devanagari-wght-normal.woff2'));
  return { devExcluded: leaked.length === 0, leaked, hasInter, hasDeva };
}

async function main() {
  const implSha = getSha();
  fs.mkdirSync(SHOT_DIR, { recursive: true });

  const bundleCheck = checkProductionBundle();
  const viteProc = await startViteDev(4185);
  const baseUrl = 'http://127.0.0.1:4185';
  const browser = await chromium.launch({ headless: true, channel: 'chrome' });

  const summary = {
    phase: '7.7.5',
    implementationSha: implSha,
    executedAt: new Date().toISOString(),
    bundleCheck,
    fontsLoaded: { inter: false, devanagari: false },
    externalRequests: [],
    consoleErrors: [],
    overflows: [],
    a11yScans: 0,
    a11yFailures: [],
    a11yTags: ['wcag2a', 'wcag2aa', 'wcag21aa', 'wcag22aa'],
    densityCheck: { compact: 0, comfortable: 0, touch: 0, ok: false },
    focusRingVisible: false,
  };
  const shots = [];

  try {
    const ctx = await browser.newContext({ viewport: { width: 1440, height: 900 } });
    const page = await ctx.newPage();
    page.on('pageerror', (e) => summary.consoleErrors.push(e.message));
    page.on('console', (m) => {
      if (m.type() === 'error') {
        const txt = m.text();
        const loc = m.location()?.url || '';
        if (loc.includes('/api/') || txt.includes('status of 500')) return; // expected when backend API is offline during isolated frontend check
        summary.consoleErrors.push(txt);
      }
    });
    page.on('request', (req) => {
      const u = req.url();
      if (/^https?:\/\//.test(u) && !u.startsWith(baseUrl)) summary.externalRequests.push(u);
    });

    await page.goto(`${baseUrl}/__dev/design-system`, { waitUntil: 'networkidle' });
    await page.waitForTimeout(150);

    summary.fontsLoaded = await page.evaluate(async () => {
      await document.fonts.ready;
      const loaded = Array.from(document.fonts).filter((f) => f.status === 'loaded').map((f) => f.family);
      return { inter: loaded.some((f) => f.includes('Inter')), devanagari: loaded.some((f) => f.includes('Devanagari')) };
    });

    const capture = async (file, vp, state, caption, fullPage = false) => {
      const dest = path.join(SHOT_DIR, file);
      await page.screenshot({ path: dest, fullPage });
      optimizePng(dest);
      shots.push({
        file: `screenshots/${file}`,
        viewport: vp,
        state,
        caption,
        bytes: fs.statSync(dest).size,
        sha256: sha256(dest),
        implementationSha: implSha,
      });
    };

    // Desktop full-page review surface
    await capture('ds-review-desktop-1440x900.png', '1440x900', 'compact-full', 'Production Design System review surface (1440×900, compact)', true);

    // Density verification + touch screenshot
    const getBtnH = async () => page.locator('#ds-sample-inp').evaluate((el) => Math.round(el.getBoundingClientRect().height));
    summary.densityCheck.compact = await getBtnH();
    await page.click('[data-testid="ds-density-comfortable"]');
    summary.densityCheck.comfortable = await getBtnH();
    await page.click('[data-testid="ds-density-touch"]');
    summary.densityCheck.touch = await getBtnH();
    summary.densityCheck.ok = summary.densityCheck.compact < summary.densityCheck.comfortable && summary.densityCheck.comfortable < summary.densityCheck.touch && summary.densityCheck.touch >= 44;

    await page.locator('[data-testid="ds-density-compact"]').focus();
    await page.keyboard.press('Tab');
    summary.focusRingVisible = await page.evaluate(() => {
      const el = document.activeElement;
      if (!el) return false;
      const st = getComputedStyle(el);
      return st.outlineStyle !== 'none' || st.boxShadow !== 'none';
    });
    await capture('ds-review-touch-1366x768.png', '1366x768', 'touch-density', 'Touch density mode (44px target height) at 1366×768');

    // Reset to compact for viewport matrix
    await page.click('[data-testid="ds-density-compact"]');
    for (const vp of [
      { id: '1920x1080', width: 1920, height: 1080, a11y: false, save: false },
      { id: '1440x900', width: 1440, height: 900, a11y: true, save: false },
      { id: '1366x768', width: 1366, height: 768, a11y: false, save: true },
      { id: '1024x768', width: 1024, height: 768, a11y: false, save: false },
      { id: '768x1024', width: 768, height: 1024, a11y: true, save: true },
      { id: '390x844', width: 390, height: 844, a11y: true, save: true },
      { id: '360x800', width: 360, height: 800, a11y: false, save: false },
      { id: '360x640', width: 360, height: 640, a11y: false, save: true },
    ]) {
      await page.setViewportSize({ width: vp.width, height: vp.height });
      await page.waitForTimeout(80);
      const ov = await page.evaluate(() => ({ sw: document.documentElement.scrollWidth, iw: window.innerWidth }));
      if (ov.sw > ov.iw + 1) summary.overflows.push({ vp: vp.id, ...ov });
      if (vp.a11y) {
        summary.a11yScans += 1;
        const axe = await new AxeBuilder({ page }).withTags(summary.a11yTags).analyze();
        if (axe.violations.length) summary.a11yFailures.push({ vp: vp.id, violations: axe.violations.map((v) => ({ id: v.id, impact: v.impact, nodes: v.nodes.length })) });
      }
      if (vp.save) {
        await capture(`ds-review-${vp.id}.png`, vp.id, 'responsive', `Production Design System review at ${vp.id}`);
      }
    }

    // Existing production route compatibility screenshots
    await page.setViewportSize({ width: 1440, height: 900 });
    await page.goto(`${baseUrl}/`, { waitUntil: 'networkidle' });
    await capture('compat-landing-1440x900.png', '1440x900', 'compat', 'Existing Landing page compatibility check (local OFL fonts active)');
    await page.goto(`${baseUrl}/login`, { waitUntil: 'networkidle' });
    await capture('compat-login-1440x900.png', '1440x900', 'compat', 'Existing Login page compatibility check (local OFL fonts active)');

    await ctx.close();
  } finally {
    await browser.close();
    viteProc.kill();
  }

  fs.writeFileSync(path.join(EVIDENCE_DIR, 'verification-summary.json'), JSON.stringify(summary, null, 2));
  const manifest = {
    phase: '7.7.5',
    implementationSha: implSha,
    generatedAt: new Date().toISOString(),
    syntheticDataOnly: true,
    digestAlgorithm: 'sha256-full-64hex',
    totalScreenshots: shots.length,
    screenshots: shots,
  };
  fs.writeFileSync(path.join(EVIDENCE_DIR, 'manifest.json'), JSON.stringify(manifest, null, 2));

  const readme = `# Phase 7.7.5 — Production Design System Visual Evidence

- **Implementation SHA:** \`${implSha}\`
- **External Requests:** \`${summary.externalRequests.length}\`
- **Fonts Loaded:** \`Inter: ${summary.fontsLoaded.inter}\` · \`Noto Sans Devanagari: ${summary.fontsLoaded.devanagari}\`
- **A11y Scans (WCAG 2.2 AA):** \`${summary.a11yScans}\` scans, \`${summary.a11yFailures.length}\` violations
- **Production Bundle Dev Exclusion:** \`${summary.bundleCheck.devExcluded}\`

| Screenshot | Viewport | State | Bytes |
| --- | --- | --- | ---: |
${shots.map((s) => `| ![${s.caption}](${s.file}) | \`${s.viewport}\` | \`${s.state}\` | ${s.bytes.toLocaleString()} |`).join('\n')}
`;
  fs.writeFileSync(path.join(EVIDENCE_DIR, 'README.md'), readme);

  const gallery = `<!doctype html><html lang="en"><head><meta charset="utf-8"><title>Phase 7.7.5 Evidence Gallery</title><style>body{font-family:system-ui,sans-serif;background:#f4f6f9;color:#0f172a;padding:24px;margin:0}h1{margin:0 0 8px}.grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(360px,1fr));gap:16px;margin-top:20px}figure{background:#fff;border:1px solid #e2e8f0;border-radius:8px;margin:0;padding:12px}img{width:100%;height:auto;border-radius:4px;border:1px solid #e2e8f0}figcaption{font-size:12px;color:#475569;margin-top:8px}</style></head><body><h1>Phase 7.7.5 — Production Design System Evidence</h1><p>Implementation SHA: <code>${implSha}</code></p><div class="grid">${shots.map((s) => `<figure><img src="${s.file}" alt="${s.caption}"><figcaption><strong>${s.viewport}</strong> · ${s.caption} (${s.bytes.toLocaleString()} bytes)</figcaption></figure>`).join('')}</div></body></html>`;
  fs.writeFileSync(path.join(EVIDENCE_DIR, 'gallery.html'), gallery);

  console.log(JSON.stringify(summary, null, 2));
  if (!bundleCheck.devExcluded || !bundleCheck.hasInter || !bundleCheck.hasDeva || !summary.fontsLoaded.inter || !summary.fontsLoaded.devanagari || summary.externalRequests.length || summary.consoleErrors.length || summary.overflows.length || summary.a11yFailures.length || !summary.densityCheck.ok) {
    process.exit(1);
  }
}

main().catch((e) => { console.error(e); process.exit(1); });
