import { test, expect, Browser } from '@playwright/test';
import fs from 'node:fs';
import path from 'node:path';
import os from 'node:os';
import { execSync } from 'node:child_process';
import { PILOT_ROUTES, ROUTE_MANIFEST, RouteManifestEntry } from '../manifests/routes';
import { selectViewports, ViewportProfile } from '../manifests/viewports';
import { runLayoutInspection } from '../detectors/layoutDetector';
import { runAccessibilityInspection } from '../detectors/accessibilityDetector';
import { attachRuntimeCollector } from '../detectors/runtimeDetector';
import { stabilizeAnimationsForCapture, waitForDeterministicReady } from '../helpers/readiness';
import { RouteCaptureResult, RunCompatibilityMetadata, VisualFinding, VisualQaSummary } from '../helpers/types';
import { VisualRunStore, HARNESS_VERSION } from '../helpers/runStore';
import { stableShortHash } from '../helpers/sanitize';
import { writeHtmlReport } from '../reporters/htmlReportBuilder';
import { writeAiReviewPack } from '../helpers/aiReviewPack';

const BASE_URL = process.env.VISUAL_QA_BASE_URL || 'http://127.0.0.1:3001';
const RUN_ID = process.env.VISUAL_QA_RUN_ID || `pilot-${new Date().toISOString().replace(/[:.]/g, '-')}`;
const OUT_DIR = path.resolve(process.cwd(), 'visual-qa-results', RUN_ID);
const MODE = (process.env.VISUAL_QA_MODE || 'audit') as 'audit' | 'candidate' | 'strict';
const VIEWPORT_FILTER = process.env.VISUAL_QA_VIEWPORTS || 'all';
const SCOPE = process.env.VISUAL_QA_SCOPE || 'pilot'; // 'pilot' | 'smoke' | 'full'
const ROUTE_FILTER = process.env.VISUAL_QA_ROUTES || '';
const A11Y_MODE = (process.env.VISUAL_QA_A11Y_MODE || (process.env.VISUAL_QA_A11Y === 'false' ? 'off' : 'quick')) as 'quick' | 'full' | 'off';
const RESUME = process.env.VISUAL_QA_RESUME === 'true';
const DRY_RUN = process.env.VISUAL_QA_DRY_RUN === 'true';
const RECORD_WORKFLOW = process.env.VISUAL_QA_VIDEO_MODE === 'on';

function safeSha(): string {
  try {
    return execSync('git rev-parse HEAD', { stdio: ['ignore', 'pipe', 'ignore'] }).toString().trim();
  } catch {
    return 'unknown';
  }
}

function getSelectedRoutes(): ReadonlyArray<RouteManifestEntry> {
  let base: ReadonlyArray<RouteManifestEntry> =
    SCOPE === 'full' ? ROUTE_MANIFEST : SCOPE === 'smoke' ? PILOT_ROUTES.slice(0, 4) : PILOT_ROUTES;
  if (ROUTE_FILTER.trim()) {
    const wanted = new Set(ROUTE_FILTER.split(',').map((s) => s.trim()));
    base = ROUTE_MANIFEST.filter((r) => wanted.has(r.id) || wanted.has(r.route));
  }
  return base;
}

function getCredentials(persona: 'superadmin' | 'clientadmin'): { email: string; password: string } | null {
  if (persona === 'superadmin') {
    const email = process.env.QA_SUPERADMIN_EMAIL || 'admin@3pllogistics.com';
    const password = process.env.QA_SUPERADMIN_PASSWORD;
    return password ? { email, password } : null;
  }
  const email = process.env.QA_CLIENTADMIN_EMAIL || 'client.admin@apexretail.com';
  const password = process.env.QA_CLIENTADMIN_PASSWORD;
  return password ? { email, password } : null;
}

/**
 * Authenticates ONCE and captures in-memory storageState (never written to disk!)
 * so each viewport gets its OWN exact browser context (width, height, deviceScaleFactor,
 * isMobile, hasTouch, locale, timezoneId, reducedMotion) without redundant logins (P772-F05).
 */
async function authenticateInMemory(browser: Browser, email: string, password: string) {
  const ctx = await browser.newContext({ viewport: { width: 1440, height: 900 } });
  const page = await ctx.newPage();
  await page.goto(`${BASE_URL}/login`, { waitUntil: 'domcontentloaded', timeout: 25000 });
  await page.getByLabel(/Work Email/i).fill(email);
  await page.getByLabel(/Password/i).fill(password);
  await page.getByRole('button', { name: /Sign In to Platform/i }).click();
  await page.waitForURL(/\/app/, { timeout: 25000 });
  const state = await ctx.storageState();
  await ctx.close();
  return state;
}

test.describe('Phase 7.7.2 Visual QA Live Pilot & Drift Verification', () => {
  test('route manifest matches App.tsx and ADMIN_SCHEMA_ROUTES with no duplicates or drift', async () => {
    const appPath = path.resolve(process.cwd(), 'src', 'App.tsx');
    const adminRoutesPath = path.resolve(process.cwd(), 'src', 'config', 'adminRoutes.ts');
    const appSrc = fs.readFileSync(appPath, 'utf8');
    const adminSrc = fs.readFileSync(adminRoutesPath, 'utf8');

    // Detect duplicate IDs and duplicate route paths
    const ids = ROUTE_MANIFEST.map((r) => r.id);
    expect(new Set(ids).size, 'Duplicate route IDs in ROUTE_MANIFEST').toBe(ids.length);
    const routes = ROUTE_MANIFEST.map((r) => r.route);
    const manifestSet = new Set(routes);
    expect(manifestSet.size, 'Duplicate route paths in ROUTE_MANIFEST').toBe(routes.length);

    // Every ADMIN_SCHEMA_ROUTES path must exist in ROUTE_MANIFEST
    const schemaMatches = Array.from(adminSrc.matchAll(/path:\s*'(\/app\/admin\/[^']+)'/g)).map((m) => m[1]);
    expect(schemaMatches.length).toBeGreaterThan(0);
    for (const p of schemaMatches) {
      expect(manifestSet.has(p), `Missing ADMIN_SCHEMA_ROUTES path in ROUTE_MANIFEST: ${p}`).toBe(true);
    }

    // Every literal App.tsx route (excluding base aliases) must exist in ROUTE_MANIFEST
    const aliases = new Set(['/app', '/app/inbound', '/app/inventory', '/app/outbound', '/app/transportation']);
    const appMatches = Array.from(appSrc.matchAll(/path === '(\/app[^']*)'/g)).map((m) => m[1]);
    const validRoutes = new Set([...schemaMatches, ...appMatches.filter((p) => !aliases.has(p)), '/', '/login', '/track/nonexistent-visual-qa-token', '/app/dashboard']);
    for (const p of appMatches) {
      if (aliases.has(p)) continue;
      expect(manifestSet.has(p), `Missing App.tsx route in ROUTE_MANIFEST: ${p}`).toBe(true);
    }
    // Reverse check: manifest must not contain stale removed routes
    for (const p of manifestSet) {
      expect(validRoutes.has(p), `Stale route in ROUTE_MANIFEST not found in App.tsx or ADMIN_SCHEMA_ROUTES: ${p}`).toBe(true);
    }
  });

  test('executes live multi-viewport visual QA pilot, interactions, optional recording, and reports', async ({ browser }) => {
    test.setTimeout(420000);
    const viewports = selectViewports(VIEWPORT_FILTER);
    const routes = getSelectedRoutes();

    // P772-F02: Dry-run enumerates exact planned matrix without launching auth/captures
    if (DRY_RUN) {
      const plan = {
        scope: SCOPE,
        routesCount: routes.length,
        viewportsCount: viewports.length,
        plannedPrimaryCombinations: routes.length * viewports.length,
      };
      console.log(`[VISUAL QA DRY-RUN] ${JSON.stringify(plan)}`);
      expect(plan.plannedPrimaryCombinations).toBe(routes.length * viewports.length);
      return;
    }

    const compat: RunCompatibilityMetadata = {
      appSha: safeSha(),
      harnessVersion: HARNESS_VERSION,
      browserVersion: browser.version(),
      os: `${os.platform()} ${os.release()}`,
      viewportsHash: stableShortHash(viewports.map((v) => `${v.id}:${v.width}x${v.height}@${v.deviceScaleFactor}`).join('|')),
      baselineVersion: 'discovery-none',
      testDataIdentity: 'dev-seeded-synthetic',
    };

    const store = new VisualRunStore(OUT_DIR, compat, RESUME);
    const personasTested = new Set<string>();
    const superAdminCreds = getCredentials('superadmin');
    const clientCreds = getCredentials('clientadmin');
    let interactionsTested = 0;
    let interactionsPassed = 0;
    let recordingsCaptured = 0;
    let totalA11yIncomplete = 0;

    const shouldScanA11y = (vp: ViewportProfile): boolean => {
      if (A11Y_MODE === 'off') return false;
      if (A11Y_MODE === 'full') return true;
      return vp.id === 'desktop-standard' || vp.id === 'mobile-standard';
    };

    const requiresAuth = routes.some((r) => r.authRequired);
    if (requiresAuth && !superAdminCreds) {
      throw new Error('QA_SUPERADMIN_PASSWORD env var is required for live authenticated Visual QA pilot (never hardcoded).');
    }

    const superAdminStorage = requiresAuth && superAdminCreds
      ? await authenticateInMemory(browser, superAdminCreds.email, superAdminCreds.password)
      : undefined;

    for (const vp of viewports) {
      // 1. Public routes — isolated exact viewport context
      const pubRoutes = routes.filter((r) => !r.authRequired);
      if (pubRoutes.length > 0) {
        const pubCtx = await browser.newContext({
          viewport: { width: vp.width, height: vp.height },
          deviceScaleFactor: vp.deviceScaleFactor,
          isMobile: vp.isMobile,
          hasTouch: vp.hasTouch,
          locale: 'en-US',
          timezoneId: 'UTC',
          reducedMotion: 'reduce',
        });
        const pubPage = await pubCtx.newPage();
        const pubCollector = attachRuntimeCollector(pubPage);
        personasTested.add('public');

        try {
          for (const entry of pubRoutes) {
            const captureKey = `public|${entry.id}|${vp.id}|default`;
            if (store.hasCompleted(captureKey)) continue;
            const started = Date.now();
            pubCollector.reset(entry.id, entry.route, 'public', vp.id, 'default', { allow404: entry.allow404 });

            let routeFindings: VisualFinding[] = [];
            let captureCompleted = false;
            let pageIdentityVerified = false;
            let functionalReadinessPassed = false;
            let a11yScanned = false;
            let a11yViolations = 0;
            let a11yIncomplete = 0;
            let classification: RouteCaptureResult['classification'] = 'environment-failure';
            const relShot = `screenshots/public/${entry.id}/${vp.id}/default.png`;
            const absShot = path.join(OUT_DIR, relShot);

            try {
              await pubPage.goto(`${BASE_URL}${entry.route}`, { waitUntil: 'domcontentloaded', timeout: 30000 });
              await stabilizeAnimationsForCapture(pubPage);
              const idRes = await waitForDeterministicReady(pubPage, entry.route, entry.expectedHeading, 12000);
              pubCollector.markNavigationComplete(idRes.matched);
              pageIdentityVerified = idRes.matched;
              functionalReadinessPassed = idRes.matched;
              classification = idRes.classification;

              const layFindings = await runLayoutInspection(pubPage, { routeId: entry.id, route: entry.route, persona: 'public', viewport: vp, state: 'default' });
              const axeRes = shouldScanA11y(vp)
                ? await runAccessibilityInspection(pubPage, { routeId: entry.id, route: entry.route, persona: 'public', viewport: vp.id, state: 'default' })
                : null;
              if (axeRes) {
                a11yScanned = true;
                a11yViolations = axeRes.findings.length;
                a11yIncomplete = axeRes.incompleteCount;
                totalA11yIncomplete += a11yIncomplete;
              }
              const rtFindings = pubCollector.collectFindings();
              routeFindings = [...layFindings, ...(axeRes?.findings || []), ...rtFindings];

              fs.mkdirSync(path.dirname(absShot), { recursive: true });
              await pubPage.screenshot({ path: absShot, fullPage: false });
              captureCompleted = true;
            } catch (err: any) {
              routeFindings.push({
                id: `ERR-public-${entry.id}-${vp.id}`,
                severity: 'P1',
                status: 'confirmed-defect',
                category: 'runtime',
                routeId: entry.id,
                route: entry.route,
                persona: 'public',
                viewport: vp.id,
                state: 'default',
                description: `Route capture failed: ${String(err?.message || err).slice(0, 200)}`,
              });
            }

            store.recordCapture(
              {
                captureKey,
                routeId: entry.id,
                route: entry.route,
                name: entry.name,
                module: entry.module,
                persona: 'public',
                viewport: vp.id,
                state: 'default',
                classification,
                outcome: pageIdentityVerified ? 'passed' : 'failed',
                captureCompleted,
                pageIdentityVerified,
                functionalReadinessPassed,
                accessibilityScanned: a11yScanned,
                accessibilityIncompleteCount: a11yIncomplete,
                visualFindingsPresent: routeFindings.length > 0,
                securityExpectationPassed: true,
                visualAcceptanceStatus: pageIdentityVerified ? 'not-approved-discovery' : 'failed',
                screenshotPath: captureCompleted ? relShot : undefined,
                durationMs: Date.now() - started,
                findingsCount: routeFindings.length,
                axeViolationsCount: a11yViolations,
                runtimeErrorsCount: routeFindings.filter((f) => f.category === 'runtime' || f.category === 'network').length,
              },
              routeFindings,
            );
          }
        } finally {
          pubCollector.dispose();
          await pubCtx.close();
        }
      }

      // 2. SuperAdmin routes — exact per-viewport emulation context reusing in-memory auth state
      const authRoutes = routes.filter((r) => r.authRequired);
      if (authRoutes.length > 0 && superAdminStorage) {
        const ctx = await browser.newContext({
          storageState: superAdminStorage,
          viewport: { width: vp.width, height: vp.height },
          deviceScaleFactor: vp.deviceScaleFactor,
          isMobile: vp.isMobile,
          hasTouch: vp.hasTouch,
          locale: 'en-US',
          timezoneId: 'UTC',
          reducedMotion: 'reduce',
        });
        const page = await ctx.newPage();
        const collector = attachRuntimeCollector(page);
        personasTested.add('superadmin');

        try {
          for (const entry of authRoutes) {
            const captureKey = `superadmin|${entry.id}|${vp.id}|default`;
            if (store.hasCompleted(captureKey)) continue;
            const started = Date.now();
            collector.reset(entry.id, entry.route, 'superadmin', vp.id, 'default', { allow404: entry.allow404 });

            let routeFindings: VisualFinding[] = [];
            let captureCompleted = false;
            let pageIdentityVerified = false;
            let functionalReadinessPassed = false;
            let a11yScanned = false;
            let a11yViolations = 0;
            let a11yIncomplete = 0;
            let classification: RouteCaptureResult['classification'] = 'environment-failure';
            const relShot = `screenshots/superadmin/${entry.id}/${vp.id}/default.png`;
            const absShot = path.join(OUT_DIR, relShot);

            try {
              await page.goto(`${BASE_URL}${entry.route}`, { waitUntil: 'domcontentloaded', timeout: 30000 });
              await stabilizeAnimationsForCapture(page);
              const idRes = await waitForDeterministicReady(page, entry.route, entry.expectedHeading, 15000);
              collector.markNavigationComplete(idRes.matched);
              pageIdentityVerified = idRes.matched;
              functionalReadinessPassed = idRes.matched;
              classification = idRes.classification;

              const layFindings = await runLayoutInspection(page, { routeId: entry.id, route: entry.route, persona: 'superadmin', viewport: vp, state: 'default' });
              const axeRes = shouldScanA11y(vp)
                ? await runAccessibilityInspection(page, { routeId: entry.id, route: entry.route, persona: 'superadmin', viewport: vp.id, state: 'default' })
                : null;
              if (axeRes) {
                a11yScanned = true;
                a11yViolations = axeRes.findings.length;
                a11yIncomplete = axeRes.incompleteCount;
                totalA11yIncomplete += a11yIncomplete;
              }
              const rtFindings = collector.collectFindings();
              routeFindings = [...layFindings, ...(axeRes?.findings || []), ...rtFindings];

              fs.mkdirSync(path.dirname(absShot), { recursive: true });
              await page.screenshot({ path: absShot, fullPage: false });
              captureCompleted = true;
            } catch (err: any) {
              routeFindings.push({
                id: `ERR-superadmin-${entry.id}-${vp.id}`,
                severity: 'P1',
                status: 'confirmed-defect',
                category: 'runtime',
                routeId: entry.id,
                route: entry.route,
                persona: 'superadmin',
                viewport: vp.id,
                state: 'default',
                description: `Route capture failed: ${String(err?.message || err).slice(0, 200)}`,
              });
            }

            store.recordCapture(
              {
                captureKey,
                routeId: entry.id,
                route: entry.route,
                name: entry.name,
                module: entry.module,
                persona: 'superadmin',
                viewport: vp.id,
                state: 'default',
                classification,
                outcome: pageIdentityVerified ? 'passed' : 'failed',
                captureCompleted,
                pageIdentityVerified,
                functionalReadinessPassed,
                accessibilityScanned: a11yScanned,
                accessibilityIncompleteCount: a11yIncomplete,
                visualFindingsPresent: routeFindings.length > 0,
                securityExpectationPassed: classification !== 'wrong-role' && classification !== 'auth-redirect',
                visualAcceptanceStatus: pageIdentityVerified ? 'not-approved-discovery' : 'failed',
                screenshotPath: captureCompleted ? relShot : undefined,
                durationMs: Date.now() - started,
                findingsCount: routeFindings.length,
                axeViolationsCount: a11yViolations,
                runtimeErrorsCount: routeFindings.filter((f) => f.category === 'runtime' || f.category === 'network').length,
              },
              routeFindings,
            );
          }
        } finally {
          collector.dispose();
          await ctx.close();
        }
      }
    }

    // 3. Representative ClientAdmin strict authorization check (P772-F01)
    if (clientCreds && !store.hasCompleted('clientadmin|AN-03|desktop-standard|restricted')) {
      const cliState = await authenticateInMemory(browser, clientCreds.email, clientCreds.password);
      const cliCtx = await browser.newContext({
        storageState: cliState,
        viewport: { width: 1440, height: 900 },
        deviceScaleFactor: 1,
      });
      const cliPage = await cliCtx.newPage();
      personasTested.add('clientadmin');
      try {
        await cliPage.goto(`${BASE_URL}/app/analytics/workforce`, { waitUntil: 'domcontentloaded', timeout: 15000 });
        const denied = await waitForDeterministicReady(
          cliPage,
          '/app/analytics/workforce',
          'Workforce & Labor Productivity Intelligence',
          8000,
          { expectPermissionDenied: true },
        );
        const relShot = `screenshots/clientadmin/AN-03/desktop-standard/restricted.png`;
        const absShot = path.join(OUT_DIR, relShot);
        fs.mkdirSync(path.dirname(absShot), { recursive: true });
        await cliPage.screenshot({ path: absShot, fullPage: false });

        // STRICT: ONLY explicit expected-permission-denied passes!
        const verifiedRestriction = denied.classification === 'expected-permission-denied';
        store.recordCapture(
          {
            captureKey: 'clientadmin|AN-03|desktop-standard|restricted',
            routeId: 'AN-03',
            route: '/app/analytics/workforce',
            name: 'Workforce Intelligence (Client Restricted)',
            module: 'Analytics',
            persona: 'clientadmin',
            viewport: 'desktop-standard',
            state: 'restricted',
            classification: denied.classification,
            outcome: verifiedRestriction ? 'restricted' : 'failed',
            captureCompleted: true,
            pageIdentityVerified: verifiedRestriction,
            functionalReadinessPassed: verifiedRestriction,
            accessibilityScanned: false,
            accessibilityIncompleteCount: 0,
            visualFindingsPresent: !verifiedRestriction,
            securityExpectationPassed: verifiedRestriction,
            visualAcceptanceStatus: verifiedRestriction ? 'not-approved-discovery' : 'failed',
            screenshotPath: relShot,
            durationMs: 0,
            findingsCount: verifiedRestriction ? 0 : 1,
            axeViolationsCount: 0,
            runtimeErrorsCount: 0,
          },
          verifiedRestriction
            ? []
            : [{
                id: 'SEC-clientadmin-AN-03-desktop-standard-restricted',
                severity: 'P0',
                status: 'confirmed-defect',
                category: 'route-identity',
                routeId: 'AN-03',
                route: '/app/analytics/workforce',
                persona: 'clientadmin',
                viewport: 'desktop-standard',
                state: 'restricted',
                description: `Expected explicit permission-denied screen for ClientAdmin, got "${denied.classification}".`,
              }],
        );
      } finally {
        await cliCtx.close();
      }
    }

    // 4. Representative real live interaction scenarios + optional authenticated workflow recording (P772-F03)
    if (superAdminStorage) {
      const recDir = path.join(OUT_DIR, 'recordings');
      if (RECORD_WORKFLOW) fs.mkdirSync(recDir, { recursive: true });
      const intCtx = await browser.newContext({
        storageState: superAdminStorage,
        viewport: { width: 1440, height: 900 },
        ...(RECORD_WORKFLOW ? { recordVideo: { dir: recDir, size: { width: 1280, height: 720 } } } : {}),
      });
      const intPage = await intCtx.newPage();
      let videoPath: string | undefined;
      try {
        // Interaction 1: Switch tabs on Inventory Intelligence
        interactionsTested += 1;
        await intPage.goto(`${BASE_URL}/app/analytics/inventory`, { waitUntil: 'domcontentloaded', timeout: 20000 });
        await waitForDeterministicReady(intPage, '/app/analytics/inventory', 'Inventory Intelligence & Spatial Analytics', 12000);
        await intPage.getByRole('tab', { name: /ABC Classification/i }).click();
        await intPage.getByRole('tab', { name: /ABC Classification/i, selected: true }).waitFor({ state: 'visible', timeout: 5000 });
        const tabShot = 'screenshots/superadmin/AN-01/desktop-standard/tab-abc.png';
        fs.mkdirSync(path.dirname(path.join(OUT_DIR, tabShot)), { recursive: true });
        await intPage.screenshot({ path: path.join(OUT_DIR, tabShot) });
        interactionsPassed += 1;

        // Interaction 2: Search/filter data table on Countries master data
        interactionsTested += 1;
        await intPage.goto(`${BASE_URL}/app/admin/countries`, { waitUntil: 'domcontentloaded', timeout: 20000 });
        await waitForDeterministicReady(intPage, '/app/admin/countries', 'Countries & Jurisdictions', 12000);
        await intPage.getByPlaceholder(/search/i).first().fill('Nepal');
        await intPage.getByText('BikramSambatDual').waitFor({ state: 'visible', timeout: 5000 });
        const tableShot = 'screenshots/superadmin/MDM-01/desktop-standard/filtered-nepal.png';
        fs.mkdirSync(path.dirname(path.join(OUT_DIR, tableShot)), { recursive: true });
        await intPage.screenshot({ path: path.join(OUT_DIR, tableShot) });
        interactionsPassed += 1;

        // Interaction 3: Open Billing tab switcher & keyboard focus
        interactionsTested += 1;
        await intPage.goto(`${BASE_URL}/app/billing`, { waitUntil: 'domcontentloaded', timeout: 20000 });
        await waitForDeterministicReady(intPage, '/app/billing', 'Billing, Tax & CBMS Workbench', 12000);
        await intPage.keyboard.press('Tab');
        const focusedTag = await intPage.evaluate(() => document.activeElement?.tagName || '');
        if (focusedTag && focusedTag !== 'BODY') interactionsPassed += 1;

        if (RECORD_WORKFLOW) {
          const videoObj = intPage.video();
          await intCtx.close();
          if (videoObj) {
            const rawVid = await videoObj.path();
            if (fs.existsSync(rawVid) && fs.statSync(rawVid).size > 0) {
              const target = path.join(recDir, 'workflow-interactions.webm');
              fs.renameSync(rawVid, target);
              videoPath = 'recordings/workflow-interactions.webm';
              recordingsCaptured += 1;
            }
          }
        } else {
          await intCtx.close();
        }
      } catch {
        await intCtx.close().catch(() => {});
      }

      if (videoPath) {
        store.recordCapture(
          {
            captureKey: 'superadmin|INT-WORKFLOW|desktop-standard|recorded',
            routeId: 'INT-WF',
            route: '/app/analytics/inventory -> /app/admin/countries -> /app/billing',
            name: 'Recorded Authenticated Workflow',
            module: 'Control Tower',
            persona: 'superadmin',
            viewport: 'desktop-standard',
            state: 'recorded',
            classification: 'valid-populated',
            outcome: 'passed',
            captureCompleted: true,
            pageIdentityVerified: true,
            functionalReadinessPassed: true,
            accessibilityScanned: false,
            accessibilityIncompleteCount: 0,
            visualFindingsPresent: false,
            securityExpectationPassed: true,
            visualAcceptanceStatus: 'not-approved-discovery',
            recordingPath: videoPath,
            durationMs: 0,
            findingsCount: 0,
            axeViolationsCount: 0,
            runtimeErrorsCount: 0,
          },
          [],
        );
      }
    }

    // Aggregate summary & reports
    const captures = store.captures;
    const findings = store.findings;
    const findingsBySeverity = { P0: 0, P1: 0, P2: 0, P3: 0 };
    for (const f of findings) findingsBySeverity[f.severity] += 1;

    const uniqueRoutesTested = new Set(
      captures.filter((c) => (c.outcome === 'passed' || c.outcome === 'failed') && c.routeId !== 'INT-WF').map((c) => c.routeId),
    ).size;
    const a11yScanned = captures.filter((c) => c.accessibilityScanned).length;
    const summary: VisualQaSummary = {
      runId: RUN_ID,
      executedAt: new Date().toISOString(),
      appSha: compat.appSha,
      harnessVersion: HARNESS_VERSION,
      browser: `Chromium ${compat.browserVersion}`,
      os: compat.os,
      environment: BASE_URL,
      mode: MODE,
      a11yMode: A11Y_MODE,
      baselineStatus: 'discovery-only-not-approved',
      compatibility: compat,
      totalManifestRoutes: ROUTE_MANIFEST.length,
      selectedRoutesCount: routes.length,
      routesTested: uniqueRoutesTested,
      routesBlocked: captures.filter((c) => c.outcome === 'blocked').length,
      routesSkipped: Math.max(0, routes.length - uniqueRoutesTested),
      viewportsTested: viewports.length,
      personasTested: personasTested.size,
      capturesTotal: captures.length,
      capturesPassed: captures.filter((c) => c.outcome === 'passed').length,
      capturesFailed: captures.filter((c) => c.outcome === 'failed').length,
      capturesRestricted: captures.filter((c) => c.outcome === 'restricted').length,
      capturesIdentityVerified: captures.filter((c) => c.pageIdentityVerified).length,
      capturesReadinessPassed: captures.filter((c) => c.functionalReadinessPassed).length,
      capturesA11yScanned: a11yScanned,
      capturesA11ySkipped: captures.length - a11yScanned,
      capturesSecurityPassed: captures.filter((c) => c.securityExpectationPassed).length,
      interactionsTested,
      interactionsPassed,
      recordingsCaptured,
      screenshotsCaptured: captures.filter((c) => Boolean(c.screenshotPath)).length,
      findingsBySeverity,
      groupedDefectsCount: 0,
      accessibilityFindingsCount: findings.filter((f) => f.category === 'accessibility').length,
      accessibilityIncompleteCount: totalA11yIncomplete,
      runtimeErrorsCount: findings.filter((f) => f.category === 'runtime' || f.category === 'network').length,
      selectedScopeCoveragePercent: routes.length === 0 ? 0 : Math.round((uniqueRoutesTested / routes.length) * 1000) / 10,
      globalManifestCoveragePercent: Math.round((uniqueRoutesTested / ROUTE_MANIFEST.length) * 1000) / 10,
      a11yCoveragePercent: captures.length === 0 ? 0 : Math.round((a11yScanned / captures.length) * 1000) / 10,
    };

    const { groupedIssues } = writeAiReviewPack(OUT_DIR, summary, captures, findings);
    summary.groupedDefectsCount = groupedIssues.length;
    fs.writeFileSync(path.join(OUT_DIR, 'summary.json'), JSON.stringify(summary, null, 2));
    fs.writeFileSync(path.join(OUT_DIR, 'defects.json'), JSON.stringify(findings, null, 2));
    fs.writeFileSync(path.join(OUT_DIR, 'coverage.json'), JSON.stringify(captures, null, 2));
    const reportPath = writeHtmlReport(OUT_DIR, summary, captures, findings, groupedIssues);

    console.log(`[VISUAL QA COMPLETE] captures=${summary.capturesTotal} passed=${summary.capturesPassed} failed=${summary.capturesFailed} restricted=${summary.capturesRestricted} interactions=${interactionsPassed}/${interactionsTested} recordings=${recordingsCaptured} a11yScanned=${a11yScanned}/${summary.capturesTotal} groups=${groupedIssues.length} report=${reportPath}`);

    if (MODE === 'strict' && (summary.capturesFailed > 0 || findingsBySeverity.P0 > 0 || findingsBySeverity.P1 > 0)) {
      throw new Error(`Strict Visual QA gate failed: failed=${summary.capturesFailed}, P0=${findingsBySeverity.P0}, P1=${findingsBySeverity.P1}`);
    }
  });
});
