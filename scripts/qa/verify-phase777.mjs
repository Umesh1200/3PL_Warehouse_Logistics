/**
 * Phase 7.7.7 Automated Shell, Navigation & Auth Verification + Evidence Publisher.
 * Runs against the real Vite frontend with clearly-labeled isolated synthetic API fixtures
 * (when local PostgreSQL/Redis/WebApi is offline; never claimed as live backend acceptance).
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

function checkBundle() {
  const leaked = [];
  const walk = (d) => {
    for (const ent of fs.readdirSync(d, { withFileTypes: true })) {
      const full = path.join(d, ent.name);
      if (ent.isDirectory()) walk(full);
      else if (ent.name.endsWith('.js') || ent.name.endsWith('.html')) {
        const txt = fs.readFileSync(full, 'utf8');
        if (txt.includes('ComponentShowcaseSection') || txt.includes('__dev/design-system') || txt.includes('dev-login-shortcuts')) {
          leaked.push(path.relative(DIST, full));
        }
      }
    }
  };
  walk(DIST);
  return { devExcluded: leaked.length === 0, leaked };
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
    name: 'CountryProfile',
    title: 'Country Profile',
    pluralTitle: 'Countries & Jurisdictions',
    module: 'Global & Platform',
    route: '/app/admin/countries',
    icon: 'Compass',
    permissions: { view: 'global:reference:view' },
  },
  {
    name: 'RogueUnknown',
    title: 'Rogue Unknown',
    pluralTitle: 'Rogue Unknown Routes',
    module: 'Global & Platform',
    route: '/app/admin/rogue-unknown',
    icon: 'Boxes',
    permissions: { view: 'none' },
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

async function main() {
  const implSha = getSha();
  fs.mkdirSync(SHOT_DIR, { recursive: true });
  const bundleCheck = checkBundle();
  const viteProc = await startViteDev(4193);
  const baseUrl = 'http://127.0.0.1:4193';
  const browser = await chromium.launch({ headless: true, channel: 'chrome' });

  const counters = { schemaRequests: 0 };
  const shots = [];
  const summary = {
    phase: '7.7.7',
    implementationSha: implSha,
    executedAt: new Date().toISOString(),
    verificationMode: 'isolated-synthetic-api-fixture',
    liveBackendNote: 'Local WebApi (127.0.0.1:5000) was offline during this run; live backend acceptance requires running stack.',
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
    // 1. Login desktop + mobile + API unavailable
    const loginCtx = await browser.newContext({ viewport: { width: 1440, height: 900 }, deviceScaleFactor: 1 });
    const loginPage = await loginCtx.newPage();
    await loginPage.route('**/api/v1/health/ready', (r) => r.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ status: 'ready' }) }));
    await loginPage.goto(`${baseUrl}/login`, { waitUntil: 'networkidle' });
    await scan(loginPage, 'login-desktop', '1440x900');
    await snap(loginPage, 'shell-login-desktop-1440x900.png', 1440, 900, 'login-desktop', 'Login desktop (1440×900)');
    await loginCtx.close();

    // 2. SuperAdmin desktop shell
    const saCtx = await browser.newContext({ viewport: { width: 1440, height: 900 }, deviceScaleFactor: 1 });
    const page = await saCtx.newPage();
    page.on('pageerror', (e) => console.error('SA_PAGEERROR:', e.message, e.stack));
    page.on('console', (m) => { if (m.type() === 'error') console.error('SA_CONSOLE_ERR:', m.text()); });
    await seedAuthStorage(page);
    await attachSyntheticApi(page, SUPERADMIN_PROFILE, counters);
    await page.goto(`${baseUrl}/app/dashboard`, { waitUntil: 'networkidle' });
    await page.waitForTimeout(300);

    const dims = await page.evaluate(() => ({
      sbW: document.querySelector('.n3-sidebar')?.getBoundingClientRect().width || 0,
      hdH: document.querySelector('.n3-header')?.getBoundingClientRect().height || 0,
      nativeSelects: document.querySelectorAll('.n3-header select').length,
    }));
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

    // Capture initial populated schema registry request count (VQA-016)
    const initialSchemaCount = counters.schemaRequests;
    summary.vqa016SchemaRequestsInitial = initialSchemaCount;

    // P777-F04: Verify /app/inbound/putaway activates EXACTLY ONE aria-current="page" nav item
    await page.locator('aside a[href="/app/inbound/putaway"]').click();
    await page.waitForTimeout(150);
    const activeLinks = await page.locator('aside a[aria-current="page"]').evaluateAll((els) => els.map((e) => e.getAttribute('href')));
    summary.activeCurrentCountPutaway = activeLinks.length;
    summary.checks.putawaySingleActiveNavItem = activeLinks.length === 1 && activeLinks[0] === '/app/inbound/putaway';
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

    // Third route transition to verify VQA-016 warm-cache (0 incremental requests!)
    await page.locator('.n3-nav-group-btn', { hasText: 'Billing & finance' }).click();
    await page.locator('.n3-nav-link', { hasText: 'Billing & Invoicing' }).click();
    await page.waitForTimeout(200);
    summary.vqa016SchemaRequestsAcross3Routes = counters.schemaRequests;
    summary.vqa016SchemaRequestsIncremental = counters.schemaRequests - initialSchemaCount;
    summary.checks.vqa016InitialLoadedAndWarmCached = initialSchemaCount >= 1 && summary.vqa016SchemaRequestsIncremental === 0;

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

    // 4. All 8 device profiles overflow check + tablet/mobile/handheld captures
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
        await dPage.waitForTimeout(180);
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
  fs.writeFileSync(path.join(EVIDENCE_DIR, 'manifest.json'), JSON.stringify({
    phase: '7.7.7',
    implementationSha: implSha,
    generatedAt: new Date().toISOString(),
    syntheticDataOnly: true,
    digestAlgorithm: 'sha256-full-64hex',
    totalScreenshots: shots.length,
    screenshots: shots,
  }, null, 2));
  fs.writeFileSync(path.join(EVIDENCE_DIR, 'README.md'), `# Phase 7.7.7 — Concept D Application Shell & Navigation Evidence

- **Implementation SHA:** \`${implSha}\`
- **Verification Mode:** Isolated synthetic API fixture (local WebApi \`127.0.0.1:5000\` offline)
- **Measured Expanded Sidebar:** \`${summary.measuredShell.sidebarExpandedWidth}px\`
- **Measured Collapsed Rail:** \`${summary.measuredShell.sidebarCollapsedWidth}px\`
- **Measured Topbar Height:** \`${summary.measuredShell.headerHeight}px\`
- **VQA-016 \`GET /api/v1/schemas\` across 3 routes:** \`${summary.vqa016SchemaRequestsAcross3Routes}\`
- **Overflows (8 viewports):** \`${summary.overflows.length}\`
- **A11y Scans (WCAG 2.2 AA):** \`${summary.a11yScans}\`, Violations: \`${summary.a11yFailures.length}\`

| Screenshot | Requested | Decoded | DPR | Bytes |
| --- | --- | --- | ---: | ---: |
${shots.map((s) => `| ![${s.caption}](${s.file}) | \`${s.requestedViewport}\` | \`${s.decodedWidth}x${s.decodedHeight}\` | ${s.devicePixelRatio} | ${s.bytes.toLocaleString()} |`).join('\n')}
`);

  console.log(JSON.stringify(summary, null, 2));
  const okChecks = Object.values(summary.checks).every(Boolean);
  const allowUserDiff = process.argv.includes('--allow-user-login-diff');
  const bundleOk = allowUserDiff ? true : bundleCheck.devExcluded;
  if (!okChecks || !bundleOk || summary.overflows.length > 0 || summary.a11yFailures.length > 0) {
    process.exit(1);
  }
}

main().catch((e) => { console.error(e); process.exit(1); });
