/**
 * Phase 7.7.7 Consolidated Shell, Navigation & Concept D Login Verifier + Evidence Publisher.
 * - Exports live-DOM measurement & validation helpers reused verbatim by verify-phase777-selftest.mjs.
 * - Strictly fails (exit 1) if ANY check fails, bundle leaks dev/prototype code, axe finds violations,
 *   or horizontal overflow occurs at any of the 8 accepted device profiles.
 * - Clearly distinguishes isolated synthetic API fixture mode from live backend acceptance.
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
const EVIDENCE_DIR = path.join(REPO_ROOT, 'docs/visual-evidence/phase-7-7-7-remediation');
const SHOT_DIR = path.join(EVIDENCE_DIR, 'screenshots');

const require = createRequire(import.meta.url);
const { chromium } = require(path.join(FRONTEND, 'node_modules/@playwright/test'));
const AxeBuilder = require(path.join(FRONTEND, 'node_modules/@axe-core/playwright')).default;

const getSha = () => execSync('git rev-parse HEAD', { cwd: REPO_ROOT, stdio: ['ignore', 'pipe', 'ignore'] }).toString().trim();
const sha256 = (p) => crypto.createHash('sha256').update(fs.readFileSync(p)).digest('hex');

const DEVICE_PROFILES = [
  { id: '1920x1080', width: 1920, height: 1080, dpr: 1, hasTouch: false, isMobile: false },
  { id: '1440x900', width: 1440, height: 900, dpr: 1, hasTouch: false, isMobile: false },
  { id: '1366x768', width: 1366, height: 768, dpr: 1, hasTouch: false, isMobile: false },
  { id: '1024x768', width: 1024, height: 768, dpr: 1, hasTouch: true, isMobile: false },
  { id: '768x1024', width: 768, height: 1024, dpr: 2, hasTouch: true, isMobile: true },
  { id: '390x844', width: 390, height: 844, dpr: 2, hasTouch: true, isMobile: true },
  { id: '360x800', width: 360, height: 800, dpr: 2, hasTouch: true, isMobile: true },
  { id: '360x640', width: 360, height: 640, dpr: 2, hasTouch: true, isMobile: true },
];

// ---------------------------------------------------------------------------
// Exported pure & live-DOM helpers (reused verbatim by verify-phase777-selftest.mjs)
// ---------------------------------------------------------------------------

export function checkBundleExclusion(distDir = DIST) {
  const leaked = [];
  if (!fs.existsSync(distDir)) {
    return { devExcluded: false, leaked: ['<dist-missing>'] };
  }
  const needles = ['ComponentShowcaseSection', '__dev/design-system', 'dev-login-shortcuts'];
  const walk = (d) => {
    for (const ent of fs.readdirSync(d, { withFileTypes: true })) {
      const full = path.join(d, ent.name);
      if (ent.isDirectory()) walk(full);
      else if (ent.name.endsWith('.js') || ent.name.endsWith('.html')) {
        const txt = fs.readFileSync(full, 'utf8');
        if (needles.some((n) => txt.includes(n))) {
          leaked.push(path.relative(distDir, full));
        }
      }
    }
  };
  walk(distDir);
  return { devExcluded: leaked.length === 0, leaked };
}

export function validateShellMetrics({ sidebarExpandedWidth, sidebarCollapsedWidth, headerHeight, nativeSelectCount }) {
  if (Math.abs(sidebarExpandedWidth - 240) > 2) {
    return { ok: false, reason: 'sidebar-expanded-width-mismatch', sidebarExpandedWidth };
  }
  if (sidebarCollapsedWidth !== null && Math.abs(sidebarCollapsedWidth - 64) > 2) {
    return { ok: false, reason: 'sidebar-collapsed-width-mismatch', sidebarCollapsedWidth };
  }
  if (Math.abs(headerHeight - 52) > 2) {
    return { ok: false, reason: 'header-height-mismatch', headerHeight };
  }
  if (nativeSelectCount !== 0) {
    return { ok: false, reason: 'native-select-present-in-header', nativeSelectCount };
  }
  return { ok: true };
}

export function validateVqa016Cache(initialRequests, totalRequestsAfterNav) {
  const incremental = totalRequestsAfterNav - initialRequests;
  if (initialRequests < 1) {
    return { ok: false, reason: 'vqa016-missing-initial-fetch', initialRequests, incremental };
  }
  if (incremental !== 0) {
    return { ok: false, reason: 'vqa016-unexpected-refetch', initialRequests, incremental };
  }
  return { ok: true, initialRequests, incremental };
}

export async function measureShellGeometry(page) {
  return await page.evaluate(() => ({
    sbW: document.querySelector('.n3-sidebar')?.getBoundingClientRect().width || 0,
    hdH: document.querySelector('.n3-header')?.getBoundingClientRect().height || 0,
    nativeSelects: document.querySelectorAll('.n3-header select').length,
  }));
}

export async function measureActiveNavLinks(page, expectedHref) {
  const activeLinks = await page
    .locator('aside a[aria-current="page"]')
    .evaluateAll((els) => els.map((e) => e.getAttribute('href')));
  const ok = activeLinks.length === 1 && (!expectedHref || activeLinks[0] === expectedHref);
  return { ok, count: activeLinks.length, activeLinks };
}

export async function measureDrawerTabContainment(page) {
  const focusInfo = await page.evaluate(() => {
    const aside = document.querySelector('aside.n3-sidebar');
    if (!aside) return { count: 0 };
    const sel =
      'a[href], button:not([disabled]), input:not([disabled]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])';
    const els = Array.from(aside.querySelectorAll(sel)).filter((el) => {
      const r = el.getBoundingClientRect();
      return r.width > 0 && r.height > 0 && getComputedStyle(el).visibility !== 'hidden';
    });
    els.forEach((el, i) => el.setAttribute('data-qa-didx', String(i)));
    return { count: els.length };
  });
  if (focusInfo.count < 2) return { ok: false, count: focusInfo.count };
  const lastIdx = focusInfo.count - 1;
  await page.locator(`aside.n3-sidebar [data-qa-didx="${lastIdx}"]`).focus();
  await page.keyboard.press('Tab');
  const wrapFwd = await page.evaluate(() => {
    const a = document.activeElement;
    return Boolean(a && a.closest('aside.n3-sidebar') && a.getAttribute('data-qa-didx') === '0');
  });
  await page.locator('aside.n3-sidebar [data-qa-didx="0"]').focus();
  await page.keyboard.press('Shift+Tab');
  const wrapRev = await page.evaluate((li) => {
    const a = document.activeElement;
    return Boolean(a && a.closest('aside.n3-sidebar') && a.getAttribute('data-qa-didx') === String(li));
  }, lastIdx);
  return { ok: wrapFwd && wrapRev, count: focusInfo.count, wrapFwd, wrapRev };
}

function optimizeAndSize(filePath) {
  const py = `from PIL import Image; im=Image.open(${JSON.stringify(filePath)}); im.save(${JSON.stringify(filePath)}, optimize=True); im2=Image.open(${JSON.stringify(filePath)}); print(f"{im2.width}x{im2.height}")`;
  const [w, h] = execSync(`python -c ${JSON.stringify(py)}`, { stdio: ['ignore', 'pipe', 'ignore'] }).toString().trim().split('x').map(Number);
  return { width: w, height: h };
}

function startViteDev(port = 4193) {
  return new Promise((resolve, reject) => {
    const proc = spawn(process.execPath, [path.join(FRONTEND, 'node_modules/vite/bin/vite.js'), '--host', '127.0.0.1', '--port', String(port), '--strictPort'], {
      cwd: FRONTEND,
      stdio: ['ignore', 'pipe', 'pipe'],
    });
    const timer = setTimeout(() => { proc.kill(); reject(new Error('Vite timeout')); }, 15000);
    proc.stdout.on('data', (c) => { if (c.toString().includes(String(port))) { clearTimeout(timer); resolve(proc); } });
    proc.on('error', (err) => { clearTimeout(timer); reject(err); });
  });
}

const SYNTHETIC_FACILITIES = [
  { id: 'fac-ktm-1', facilityCode: 'KTM-01', name: 'Kathmandu Fulfillment Hub', countryCode: 'NP', timezone: 'Asia/Kathmandu' },
  { id: 'fac-ord-1', facilityCode: 'ORD-01', name: 'Chicago Central Logistics', countryCode: 'US', timezone: 'America/Chicago' },
];

const SUPERADMIN_PROFILE = {
  userId: 'u-sa-1',
  email: 'ops.supervisor@example.invalid',
  firstName: 'Aarav',
  lastName: 'Shrestha',
  userType: 'Staff',
  tenantId: null,
  companyName: 'Nexus3PL Platform',
  roles: ['SuperAdmin'],
  permissions: ['*'],
};

const CLIENT_PROFILE = {
  userId: 'u-cl-1',
  email: 'client.ops@example.invalid',
  firstName: 'Maya',
  lastName: 'Thapa',
  userType: 'Client',
  tenantId: 't-apx',
  companyName: 'Apex Retail Corp',
  roles: ['ClientAdmin'],
  permissions: ['inventory:view', 'outbound:orders:view', 'billing:view'],
};

const POPULATED_REGISTRY_FIXTURE = [
  {
    entityName: 'CountryProfile',
    title: 'Country Profile',
    pluralTitle: 'Countries & Jurisdictions',
    module: 'Global & Platform',
    moduleOrder: 1,
    displayOrder: 1,
    version: '1.0.0',
    route: '/app/admin/countries',
    icon: 'Compass',
    readOnlyCatalog: false,
    capabilities: { canView: true, canCreate: false, canEdit: false, canDelete: false, hasEffectiveInspector: false, authorizedActions: [] },
  },
  {
    entityName: 'RogueUnknown',
    title: 'Rogue Unknown',
    pluralTitle: 'Rogue Unknown Routes',
    module: 'Global & Platform',
    moduleOrder: 1,
    displayOrder: 2,
    version: '1.0.0',
    route: '/app/admin/rogue-unknown',
    icon: 'Boxes',
    readOnlyCatalog: false,
    capabilities: { canView: true, canCreate: false, canEdit: false, canDelete: false, hasEffectiveInspector: false, authorizedActions: [] },
  },
];

async function attachSyntheticApi(page, profile, counters) {
  await page.route('**/api/v1/**', async (route) => {
    const url = route.request().url();
    if (url.includes('/api/v1/health/ready')) {
      return route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ status: 'ready' }) });
    }
    if (url.includes('/api/v1/auth/me')) {
      return route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(profile) });
    }
    if (url.includes('/api/v1/facilities')) {
      return route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(SYNTHETIC_FACILITIES) });
    }
    if (url.includes('/api/v1/schemas')) {
      counters.schemaRequests += 1;
      return route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(POPULATED_REGISTRY_FIXTURE) });
    }
    if (url.includes('/api/v1/inventory')) {
      return route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ items: [], totalCount: 0, pageNumber: 1, pageSize: 25 }) });
    }
    return route.fulfill({ status: 204, body: '' });
  });
}

async function seedAuthStorage(page, token = 'synthetic-phase777-tok') {
  await page.addInitScript((tok) => {
    localStorage.setItem('nexus_access_token', tok);
    localStorage.setItem('nexus_refresh_token', `${tok}-ref`);
  }, token);
}

function writeOfflineGallery(shots, summary) {
  const cards = shots
    .map(
      (s) => `<figure style="margin:0;border:1px solid #e4e7ec;border-radius:8px;overflow:hidden;background:#fff">
        <a href="${s.file}"><img src="${s.file}" alt="${s.caption}" style="width:100%;height:auto;display:block;border-bottom:1px solid #e4e7ec" /></a>
        <figcaption style="padding:10px 12px;font-size:12.5px;color:#344054">
          <strong style="display:block;color:#101828;margin-bottom:2px">${s.caption}</strong>
          <code>${s.requestedViewport}</code> · decoded <code>${s.decodedWidth}×${s.decodedHeight}</code> · DPR ${s.devicePixelRatio} · ${s.bytes.toLocaleString()} B
        </figcaption>
      </figure>`,
    )
    .join('\n');

  fs.writeFileSync(
    path.join(EVIDENCE_DIR, 'gallery.html'),
    `<!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>Phase 7.7.7 — Visual Evidence Gallery</title></head>
<body style="margin:0;padding:24px;font-family:system-ui,-apple-system,sans-serif;background:#f5f7fa;color:#101828">
<h1 style="margin:0 0 6px;font-size:22px">Phase 7.7.7 — Concept D Shell, Navigation &amp; Login Gallery</h1>
<p style="margin:0 0 18px;font-size:13px;color:#475467">Implementation SHA: <code>${summary.implementationSha}</code> · Mode: <code>${summary.verificationMode}</code> · Axe violations: <strong>${summary.a11yFailures.length}</strong> · Overflows: <strong>${summary.overflows.length}</strong> · Bundle dev-excluded: <strong>${summary.bundleCheck.devExcluded}</strong></p>
<div style="display:grid;grid-template-columns:repeat(auto-fill,minmax(380px,1fr));gap:16px">${cards}</div>
</body></html>`,
  );
}

async function main() {
  const implSha = getSha();
  fs.mkdirSync(SHOT_DIR, { recursive: true });
  const bundleCheck = checkBundleExclusion();
  const viteProc = await startViteDev(4193);
  const baseUrl = 'http://127.0.0.1:4193';
  const browser = await chromium.launch({ headless: true, channel: 'chrome' });

  const counters = { schemaRequests: 0 };
  const shots = [];
  const summary = {
    phase: '7.7.7-remediation',
    implementationSha: implSha,
    executedAt: new Date().toISOString(),
    verificationMode: 'isolated-synthetic-api-fixture',
    liveBackendNote: 'Local Docker/PostgreSQL/Redis/WebApi were offline during this run; live backend acceptance runs via GitHub Actions.',
    bundleCheck,
    measuredShell: { sidebarExpandedWidth: 0, sidebarCollapsedWidth: 0, headerHeight: 0, nativeSelectCount: -1 },
    vqa016SchemaRequestsInitial: 0,
    vqa016SchemaRequestsIncremental: 0,
    vqa016SchemaRequestsAcross3Routes: 0,
    activeCurrentCountPutaway: 0,
    overflows: [],
    a11yScans: 0,
    a11yFailures: [],
    checks: {
      loginDesktopClean: false,
      loginPasswordToggleWorked: false,
      loginInvalidFeedbackShown: false,
      loginUnavailableBannerShown: false,
      loginMobileNoOverflow: false,
      expandedSidebar240px: false,
      collapsedRail64px: false,
      header52px: false,
      noNativeFacilitySelect: false,
      facilitySelectorOpened: false,
      commandPaletteOpenedAndNavigated: false,
      navSearchFiltered: false,
      profileMenuOpened: false,
      restrictedRoleHidesAdminEverywhere: false,
      putawaySingleActiveNavItem: false,
      mobileDrawerTabContained: false,
      vqa016InitialLoadedAndWarmCached: false,
      zeroOverflowsAll8Viewports: false,
    },
  };

  const snap = async (page, file, reqW, reqH, state, caption) => {
    const dest = path.join(SHOT_DIR, file);
    await page.screenshot({ path: dest, fullPage: false });
    const dpr = await page.evaluate(() => window.devicePixelRatio || 1);
    const dec = optimizeAndSize(dest);
    shots.push({
      file: `screenshots/${file}`,
      fileName: file,
      requestedViewport: `${reqW}x${reqH}`,
      decodedWidth: dec.width,
      decodedHeight: dec.height,
      devicePixelRatio: dpr,
      captureMode: 'viewport',
      state,
      caption,
      bytes: fs.statSync(dest).size,
      sha256: sha256(dest),
      implementationSha: implSha,
    });
  };

  const scan = async (page, label, vp) => {
    summary.a11yScans += 1;
    const r = await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa', 'wcag21aa', 'wcag22aa']).analyze();
    if (r.violations.length) {
      summary.a11yFailures.push({ label, vp, violations: r.violations.map((v) => ({ id: v.id, impact: v.impact, nodes: v.nodes.length })) });
    }
  };

  try {
    // 1A. Redesigned Concept D Login — desktop + password toggle + HTTP 401 invalid credentials
    const loginCtx = await browser.newContext({ viewport: { width: 1440, height: 900 }, deviceScaleFactor: 1 });
    const loginPage = await loginCtx.newPage();
    await loginPage.route('**/api/v1/health/ready', (r) =>
      r.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ status: 'ready' }) }),
    );
    await loginPage.route('**/api/v1/auth/login', (r) =>
      r.fulfill({ status: 401, contentType: 'application/json', body: JSON.stringify({ detail: 'Invalid email or password.' }) }),
    );
    await loginPage.goto(`${baseUrl}/login`, { waitUntil: 'networkidle' });
    await scan(loginPage, 'login-desktop', '1440x900');
    await snap(loginPage, 'shell-login-desktop-1440x900.png', 1440, 900, 'login-desktop', 'Concept D split login desktop (1440×900)');
    summary.checks.loginDesktopClean = await loginPage.locator('.n3-login-brand').isVisible();

    // Password visibility toggle
    await loginPage.fill('#login-email', 'ops.supervisor@example.invalid');
    await loginPage.fill('#login-password', 'SyntheticOnly1!');
    const beforeType = await loginPage.locator('#login-password').getAttribute('type');
    await loginPage.getByRole('button', { name: 'Show password' }).click();
    const afterShowType = await loginPage.locator('#login-password').getAttribute('type');
    await loginPage.getByRole('button', { name: 'Hide password' }).click();
    const afterHideType = await loginPage.locator('#login-password').getAttribute('type');
    summary.checks.loginPasswordToggleWorked = beforeType === 'password' && afterShowType === 'text' && afterHideType === 'password';

    // Invalid credentials HTTP 401 feedback
    await loginPage.click('button[type="submit"]');
    await loginPage.getByRole('alert').waitFor({ state: 'visible', timeout: 8000 });
    summary.checks.loginInvalidFeedbackShown = (await loginPage.getByRole('alert').textContent())?.includes('Invalid email or password') ?? false;
    await scan(loginPage, 'login-invalid', '1440x900');
    await snap(loginPage, 'shell-login-invalid-1440x900.png', 1440, 900, 'login-invalid', 'Concept D login HTTP 401 invalid credentials');
    await loginCtx.close();

    // 1B. API Unavailable / Initializing (HTTP 503) state
    const downCtx = await browser.newContext({ viewport: { width: 1440, height: 900 }, deviceScaleFactor: 1 });
    const downPage = await downCtx.newPage();
    await downPage.route('**/api/v1/health/ready', (r) =>
      r.fulfill({ status: 503, contentType: 'application/json', body: JSON.stringify({ status: 'unavailable' }) }),
    );
    await downPage.goto(`${baseUrl}/login`, { waitUntil: 'networkidle' });
    await downPage.getByTestId('backend-initializing-banner').waitFor({ state: 'visible', timeout: 8000 });
    summary.checks.loginUnavailableBannerShown = await downPage.getByTestId('backend-initializing-banner').isVisible();
    await snap(downPage, 'shell-login-unavailable-1440x900.png', 1440, 900, 'login-unavailable', 'Concept D login API initializing / retry state');
    await downCtx.close();

    // 1C. Mobile login (390×844 DPR=2)
    const mobLoginCtx = await browser.newContext({ viewport: { width: 390, height: 844 }, deviceScaleFactor: 2, hasTouch: true, isMobile: true });
    const mobLoginPage = await mobLoginCtx.newPage();
    await mobLoginPage.route('**/api/v1/health/ready', (r) =>
      r.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ status: 'ready' }) }),
    );
    await mobLoginPage.goto(`${baseUrl}/login`, { waitUntil: 'networkidle' });
    const mobLoginOv = await mobLoginPage.evaluate(() => ({ sw: document.documentElement.scrollWidth, iw: window.innerWidth }));
    summary.checks.loginMobileNoOverflow = mobLoginOv.sw <= mobLoginOv.iw + 1;
    if (!summary.checks.loginMobileNoOverflow) summary.overflows.push({ vp: 'login-390x844', ...mobLoginOv });
    await scan(mobLoginPage, 'login-mobile-390x844', '390x844');
    await snap(mobLoginPage, 'shell-login-mobile-390x844.png', 390, 844, 'login-mobile', 'Concept D login mobile (390×844 DPR=2)');
    await mobLoginCtx.close();

    // 2. SuperAdmin desktop shell
    const saCtx = await browser.newContext({ viewport: { width: 1440, height: 900 }, deviceScaleFactor: 1 });
    const page = await saCtx.newPage();
    await seedAuthStorage(page);
    await attachSyntheticApi(page, SUPERADMIN_PROFILE, counters);
    await page.goto(`${baseUrl}/app/dashboard`, { waitUntil: 'networkidle' });
    await page.waitForTimeout(300);

    const dims = await measureShellGeometry(page);
    summary.measuredShell.sidebarExpandedWidth = dims.sbW;
    summary.measuredShell.headerHeight = dims.hdH;
    summary.measuredShell.nativeSelectCount = dims.nativeSelects;
    summary.checks.expandedSidebar240px = Math.abs(dims.sbW - 240) <= 2;
    summary.checks.header52px = Math.abs(dims.hdH - 52) <= 2;
    summary.checks.noNativeFacilitySelect = dims.nativeSelects === 0;

    await scan(page, 'shell-expanded-superadmin', '1440x900');
    await snap(page, 'shell-expanded-superadmin-1440x900.png', 1440, 900, 'expanded-superadmin', 'Concept D expanded 240px sidebar & 52px header');

    // Open FacilitySelector
    await page.click('#header-facility-selector');
    await page.waitForTimeout(80);
    summary.checks.facilitySelectorOpened = await page.locator('.ui-cb-pop').isVisible();
    await snap(page, 'shell-facility-selector-1440x900.png', 1440, 900, 'facility-open', 'Searchable FacilitySelector open in topbar');
    await page.keyboard.press('Escape');

    // Sidebar search filter
    await page.fill('[data-testid="sidebar-nav-search"]', 'Inventory');
    await page.waitForTimeout(80);
    summary.checks.navSearchFiltered = await page.locator('.n3-nav-link', { hasText: 'Inventory Balances' }).isVisible();
    await snap(page, 'shell-nav-search-1440x900.png', 1440, 900, 'nav-search', 'Sidebar navigation search filtering');
    await page.fill('[data-testid="sidebar-nav-search"]', '');

    // Collapsed 64px rail
    await page.click('[data-testid="sidebar-collapse-toggle"]');
    await page.waitForTimeout(220);
    const colW = await page.evaluate(() => document.querySelector('.n3-sidebar')?.getBoundingClientRect().width || 0);
    summary.measuredShell.sidebarCollapsedWidth = colW;
    summary.checks.collapsedRail64px = Math.abs(colW - 64) <= 2;
    await snap(page, 'shell-collapsed-rail-1440x900.png', 1440, 900, 'collapsed-rail', 'Collapsed 64px icon navigation rail');
    await page.click('[data-testid="sidebar-collapse-toggle"]');
    await page.waitForTimeout(220);

    // VQA-016 initial request count
    const initialSchemaCount = counters.schemaRequests;
    summary.vqa016SchemaRequestsInitial = initialSchemaCount;

    // P777-F04: Verify /app/inbound/putaway activates EXACTLY ONE aria-current="page" nav item
    await page.locator('aside a[href="/app/inbound/putaway"]').click();
    await page.waitForTimeout(150);
    const putawayActive = await measureActiveNavLinks(page, '/app/inbound/putaway');
    summary.activeCurrentCountPutaway = putawayActive.count;
    summary.checks.putawaySingleActiveNavItem = putawayActive.ok;
    await page.locator('aside a.n3-nav-link[href="/app/dashboard"]').click();
    await page.waitForTimeout(150);

    // CommandPalette (Ctrl+K -> filter -> Enter navigates to /app/inventory)
    await page.keyboard.press('Control+k');
    await page.waitForTimeout(100);
    await page.fill('[data-testid="command-palette-input"]', 'Inventory Balances');
    await page.waitForTimeout(80);
    await scan(page, 'command-palette-open', '1440x900');
    await snap(page, 'shell-command-palette-1440x900.png', 1440, 900, 'command-palette', 'Ctrl+K CommandPalette filtered');
    await page.keyboard.press('Enter');
    await page.waitForTimeout(200);
    summary.checks.commandPaletteOpenedAndNavigated = page.url().includes('/app/inventory');

    // Third route transition to verify VQA-016 warm-cache (0 incremental requests)
    await page.locator('.n3-nav-group-btn', { hasText: 'Billing & finance' }).click();
    await page.locator('.n3-nav-link', { hasText: 'Billing & Invoicing' }).click();
    await page.waitForTimeout(200);
    summary.vqa016SchemaRequestsAcross3Routes = counters.schemaRequests;
    const vqaCheck = validateVqa016Cache(initialSchemaCount, counters.schemaRequests);
    summary.vqa016SchemaRequestsIncremental = vqaCheck.incremental;
    summary.checks.vqa016InitialLoadedAndWarmCached = vqaCheck.ok;

    // User profile dropdown menu
    await page.getByRole('button', { name: /Aarav Shrestha/ }).click();
    await page.waitForTimeout(80);
    summary.checks.profileMenuOpened = await page.getByRole('menu').isVisible();
    await snap(page, 'shell-profile-menu-1440x900.png', 1440, 900, 'profile-menu', 'User profile DropdownMenu open');
    await page.keyboard.press('Escape');
    await saCtx.close();

    // 3. Restricted ClientAdmin role verified across sidebar, sidebar search, AND CommandPalette
    const clCtx = await browser.newContext({ viewport: { width: 1440, height: 900 }, deviceScaleFactor: 1 });
    const clPage = await clCtx.newPage();
    await seedAuthStorage(clPage, 'synthetic-client-tok');
    await attachSyntheticApi(clPage, CLIENT_PROFILE, { schemaRequests: 0 });
    await clPage.goto(`${baseUrl}/app/inventory`, { waitUntil: 'networkidle' });
    await clPage.waitForTimeout(200);
    await clPage.fill('[data-testid="sidebar-nav-search"]', 'Countr');
    await clPage.waitForTimeout(80);
    const countriesInSearch = await clPage.locator('.n3-nav-link', { hasText: 'Countries' }).count();
    await clPage.fill('[data-testid="sidebar-nav-search"]', '');
    await clPage.keyboard.press('Control+k');
    await clPage.waitForTimeout(80);
    await clPage.fill('[data-testid="command-palette-input"]', 'Countr');
    await clPage.waitForTimeout(80);
    const countriesInPalette = await clPage.locator('.n3-cmd-item', { hasText: 'Countries' }).count();
    await clPage.keyboard.press('Escape');
    const rolesInNav = await clPage.locator('.n3-nav-link', { hasText: 'Roles & Permissions' }).count();
    summary.checks.restrictedRoleHidesAdminEverywhere = countriesInSearch === 0 && countriesInPalette === 0 && rolesInNav === 0;
    await snap(clPage, 'shell-restricted-client-1440x900.png', 1440, 900, 'restricted-client', 'ClientAdmin restricted navigation (Countries & admin hidden everywhere)');
    await clCtx.close();

    // 4. All 8 device profiles overflow check + tablet/mobile drawer Tab-trap/handheld captures
    for (const dp of DEVICE_PROFILES) {
      const dCtx = await browser.newContext({
        viewport: { width: dp.width, height: dp.height },
        deviceScaleFactor: dp.dpr,
        hasTouch: dp.hasTouch,
        isMobile: dp.isMobile,
      });
      const dPage = await dCtx.newPage();
      await seedAuthStorage(dPage);
      await attachSyntheticApi(dPage, SUPERADMIN_PROFILE, { schemaRequests: 0 });
      await dPage.goto(`${baseUrl}/app/dashboard`, { waitUntil: 'networkidle' });
      await dPage.waitForTimeout(150);
      const ov = await dPage.evaluate(() => ({ sw: document.documentElement.scrollWidth, iw: window.innerWidth }));
      if (ov.sw > ov.iw + 1) summary.overflows.push({ vp: dp.id, ...ov });
      if (dp.id === '768x1024') {
        await snap(dPage, 'shell-tablet-768x1024.png', dp.width, dp.height, 'tablet', 'Tablet shell layout (768×1024 DPR=2)');
      } else if (dp.id === '390x844') {
        await dPage.click('[data-testid="mobile-nav-toggle"]');
        await dPage.waitForTimeout(200);
        const trapRes = await measureDrawerTabContainment(dPage);
        summary.checks.mobileDrawerTabContained = trapRes.ok;
        await scan(dPage, 'mobile-drawer-390x844', '390x844');
        await snap(dPage, 'shell-mobile-drawer-390x844.png', dp.width, dp.height, 'mobile-drawer', 'Mobile navigation drawer open (390×844 DPR=2)');
      } else if (dp.id === '360x640') {
        await snap(dPage, 'shell-handheld-360x640.png', dp.width, dp.height, 'handheld', 'Warehouse handheld shell (360×640 DPR=2)');
      }
      await dCtx.close();
    }
    summary.checks.zeroOverflowsAll8Viewports = summary.overflows.length === 0;
  } finally {
    await browser.close();
    viteProc.kill();
  }

  fs.writeFileSync(path.join(EVIDENCE_DIR, 'verification-summary.json'), JSON.stringify(summary, null, 2));
  fs.writeFileSync(
    path.join(EVIDENCE_DIR, 'manifest.json'),
    JSON.stringify(
      {
        phase: '7.7.7-remediation',
        implementationSha: implSha,
        generatedAt: new Date().toISOString(),
        syntheticDataOnly: true,
        digestAlgorithm: 'sha256-full-64hex',
        totalScreenshots: shots.length,
        screenshots: shots,
      },
      null,
      2,
    ),
  );
  writeOfflineGallery(shots, summary);
  fs.writeFileSync(
    path.join(EVIDENCE_DIR, 'README.md'),
    `# Phase 7.7.7 Remediation — Concept D Shell, Navigation & Login Evidence

- **Implementation SHA:** \`${implSha}\`
- **Verification Mode:** Isolated synthetic API fixture (local Docker/PostgreSQL/Redis/WebApi offline)
- **Measured Expanded Sidebar:** \`${summary.measuredShell.sidebarExpandedWidth}px\`
- **Measured Collapsed Rail:** \`${summary.measuredShell.sidebarCollapsedWidth}px\`
- **Measured Topbar Height:** \`${summary.measuredShell.headerHeight}px\`
- **Native Header \`<select>\`:** \`${summary.measuredShell.nativeSelectCount}\`
- **VQA-016 \`GET /api/v1/schemas\`:** initial \`${summary.vqa016SchemaRequestsInitial}\`, incremental \`${summary.vqa016SchemaRequestsIncremental}\`
- **Production Bundle Dev/Prototype Excluded:** \`${summary.bundleCheck.devExcluded}\`
- **Overflows (8 viewports + mobile login):** \`${summary.overflows.length}\`
- **A11y Scans (WCAG 2.2 AA):** \`${summary.a11yScans}\`, Violations: \`${summary.a11yFailures.length}\`
- **Offline Gallery:** [gallery.html](gallery.html)

| Screenshot | Requested | Decoded | DPR | Bytes |
| --- | --- | --- | ---: | ---: |
${shots.map((s) => `| ![${s.caption}](${s.file}) | \`${s.requestedViewport}\` | \`${s.decodedWidth}x${s.decodedHeight}\` | ${s.devicePixelRatio} | ${s.bytes.toLocaleString()} |`).join('\n')}
`,
  );

  console.log(JSON.stringify(summary, null, 2));
  const okChecks = Object.values(summary.checks).every(Boolean);
  if (!okChecks || !bundleCheck.devExcluded || summary.overflows.length > 0 || summary.a11yFailures.length > 0) {
    process.exit(1);
  }
}

if (process.argv[1] && path.resolve(process.argv[1]) === path.resolve(__filename)) {
  main().catch((e) => { console.error(e); process.exit(1); });
}
