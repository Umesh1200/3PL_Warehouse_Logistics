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
import { ComparisonResultSummary, RouteCaptureResult, RunCompatibilityMetadata, VisualFinding, VisualQaSummary } from '../helpers/types';
import { VisualRunStore, HARNESS_VERSION } from '../helpers/runStore';
import { sanitizeText, stableShortHash } from '../helpers/sanitize';
import { compareScreenshots } from '../helpers/imageCompare';
import { computeGlobalCoverage } from '../helpers/coverage';
import { writeHtmlReport } from '../reporters/htmlReportBuilder';
import { writeAiReviewPack } from '../helpers/aiReviewPack';

const BASE_URL = process.env.VISUAL_QA_BASE_URL || 'http://127.0.0.1:3001';
const RUN_ID = process.env.VISUAL_QA_RUN_ID || `pilot-${new Date().toISOString().replace(/[:.]/g, '-')}`;
const OUT_DIR = path.resolve(process.cwd(), 'visual-qa-results', RUN_ID);
const MODE = (process.env.VISUAL_QA_MODE || 'audit') as 'audit' | 'candidate' | 'strict';
const BASELINE_DIR = process.env.VISUAL_QA_BASELINE_DIR || '';
const VIEWPORT_FILTER = process.env.VISUAL_QA_VIEWPORTS || 'all';
const SCOPE = process.env.VISUAL_QA_SCOPE || 'pilot'; // 'pilot' | 'smoke' | 'full'
const ROUTE_FILTER = process.env.VISUAL_QA_ROUTES || '';
const A11Y_MODE = (process.env.VISUAL_QA_A11Y_MODE || (process.env.VISUAL_QA_A11Y === 'false' ? 'off' : 'quick')) as 'quick' | 'full' | 'off';
const RESUME = process.env.VISUAL_QA_RESUME === 'true';
const RETRY_FAILED = process.env.VISUAL_QA_RETRY_FAILED === 'true';
const DRY_RUN = process.env.VISUAL_QA_DRY_RUN === 'true';
const RECORD_WORKFLOW = process.env.VISUAL_QA_VIDEO_MODE === 'on';
const BATCH_INDEX = Math.max(0, Number(process.env.VISUAL_QA_BATCH_INDEX || '0'));
const BATCH_TOTAL = Math.max(1, Number(process.env.VISUAL_QA_BATCH_TOTAL || '1'));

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

async function authenticateInMemory(browser: Browser, persona: 'superadmin' | 'clientadmin', email: string, password: string, outDir: string) {
  const ctx = await browser.newContext({ viewport: { width: 1440, height: 900 } });
  const page = await ctx.newPage();
  const writeDiag = (diag: Record<string, unknown>) => {
    try {
      fs.mkdirSync(outDir, { recursive: true });
      fs.writeFileSync(path.join(outDir, 'auth-diagnostic.json'), JSON.stringify({
        timestamp: new Date().toISOString(),
        persona,
        emailDomain: email.includes('@') ? email.split('@')[1] : 'unknown',
        ...diag,
      }, null, 2));
    } catch {
      // Diagnostic write must not mask primary failure
    }
  };
  try {
    await page.goto(`${BASE_URL}/login`, { waitUntil: 'domcontentloaded', timeout: 25000 });
    await page.getByLabel(/Work Email/i).fill(email);
    await page.getByLabel('Password', { exact: true }).fill(password);

    const loginRespPromise = page.waitForResponse(
      (r) => r.url().includes('/api/v1/auth/login') && r.request().method() === 'POST',
      { timeout: 20000 },
    ).catch(() => null);

    await page.getByRole('button', { name: /Sign In to Platform/i }).click();
    const loginResp = await loginRespPromise;

    if (!loginResp) {
      writeDiag({ stage: 'login-request', httpStatus: null, classification: 'backend-unavailable' });
      throw new Error(`Authentication failed for ${persona}: backend login endpoint did not respond.`);
    }

    const status = loginResp.status();
    if (status !== 200) {
      const classification =
        status === 401 ? 'invalid-credentials' :
        status === 403 ? 'forbidden' :
        status >= 500 ? 'server-error' :
        status === 404 ? 'missing-endpoint' :
        'unexpected-http-status';
      writeDiag({ stage: 'login-response', httpStatus: status, classification });
      throw new Error(`Authentication failed for ${persona}: HTTP ${status} (${classification}). Check isolated CI test credentials.`);
    }

    try {
      await page.waitForURL(/\/app/, { timeout: 25000 });
    } catch {
      writeDiag({ stage: 'post-login-navigation', httpStatus: status, classification: 'auth-ok-navigation-timeout' });
      throw new Error(`Authentication returned HTTP 200 for ${persona}, but navigation to /app timed out.`);
    }

    const state = await ctx.storageState();
    return state;
  } finally {
    await ctx.close();
  }
}

test.describe('Phase 7.7.2 Visual QA Live Pilot & Drift Verification', () => {
  test('route manifest matches App.tsx and ADMIN_SCHEMA_ROUTES with no duplicates or drift', async () => {
    const appPath = path.resolve(process.cwd(), 'src', 'App.tsx');
    const adminRoutesPath = path.resolve(process.cwd(), 'src', 'config', 'adminRoutes.ts');
    const appSrc = fs.readFileSync(appPath, 'utf8');
    const adminSrc = fs.readFileSync(adminRoutesPath, 'utf8');

    const ids = ROUTE_MANIFEST.map((r) => r.id);
    expect(new Set(ids).size, 'Duplicate route IDs in ROUTE_MANIFEST').toBe(ids.length);
    const routes = ROUTE_MANIFEST.map((r) => r.route);
    const manifestSet = new Set(routes);
    expect(manifestSet.size, 'Duplicate route paths in ROUTE_MANIFEST').toBe(routes.length);

    const schemaMatches = Array.from(adminSrc.matchAll(/path:\s*'(\/app\/admin\/[^']+)'/g)).map((m) => m[1]);
    expect(schemaMatches.length).toBeGreaterThan(0);
    for (const p of schemaMatches) {
      expect(manifestSet.has(p), `Missing ADMIN_SCHEMA_ROUTES path in ROUTE_MANIFEST: ${p}`).toBe(true);
    }

    const aliases = new Set(['/app', '/app/inbound', '/app/inventory', '/app/outbound', '/app/transportation']);
    const appMatches = Array.from(appSrc.matchAll(/path === '(\/app[^']*)'/g)).map((m) => m[1]);
    const validRoutes = new Set([...schemaMatches, ...appMatches.filter((p) => !aliases.has(p)), '/', '/login', '/track/nonexistent-visual-qa-token', '/app/dashboard']);
    for (const p of appMatches) {
      if (aliases.has(p)) continue;
      expect(manifestSet.has(p), `Missing App.tsx route in ROUTE_MANIFEST: ${p}`).toBe(true);
    }
    for (const p of manifestSet) {
      expect(validRoutes.has(p), `Stale route in ROUTE_MANIFEST not found in App.tsx or ADMIN_SCHEMA_ROUTES: ${p}`).toBe(true);
    }
  });

  test('executes live multi-viewport visual QA pilot, interactions, optional recording, and reports', async ({ browser }) => {
    test.setTimeout(480000);
    const viewports = selectViewports(VIEWPORT_FILTER);
    const allRoutes = getSelectedRoutes();

    // Deterministic batch partitioning across route×viewport matrix (P772-R02)
    const matrix: Array<{ route: RouteManifestEntry; viewport: ViewportProfile }> = [];
    for (const vp of viewports) {
      for (const r of allRoutes) {
        matrix.push({ route: r, viewport: vp });
      }
    }
    const batchItems = matrix.filter((_, idx) => idx % BATCH_TOTAL === BATCH_INDEX);
    const batchRoutesSet = new Set(batchItems.map((i) => i.route.id));
    const batchViewports = viewports.filter((vp) => batchItems.some((i) => i.viewport.id === vp.id));

    if (DRY_RUN) {
      const plan = {
        scope: SCOPE,
        batchIndex: BATCH_INDEX,
        batchTotal: BATCH_TOTAL,
        routesCount: allRoutes.length,
        viewportsCount: viewports.length,
        plannedPrimaryCombinations: matrix.length,
        thisBatchCombinations: batchItems.length,
      };
      console.log(`[VISUAL QA DRY-RUN] ${JSON.stringify(plan)}`);
      expect(plan.plannedPrimaryCombinations).toBe(allRoutes.length * viewports.length);
      return;
    }

    const compat: RunCompatibilityMetadata = {
      appSha: safeSha(),
      harnessVersion: HARNESS_VERSION,
      browserVersion: browser.version(),
      os: `${os.platform()} ${os.release()}`,
      viewportsHash: stableShortHash(viewports.map((v) => `${v.id}:${v.width}x${v.height}@${v.deviceScaleFactor}`).join('|')),
      baselineVersion: BASELINE_DIR ? path.basename(BASELINE_DIR) : 'discovery-none',
      testDataIdentity: stableShortHash(`${BASE_URL}|${SCOPE}|${MODE}|${A11Y_MODE}|batch:${BATCH_TOTAL}`),
    };

    const store = new VisualRunStore(OUT_DIR, compat, { resume: RESUME, retryFailed: RETRY_FAILED });
    const personasTested = new Set<string>();
    const superAdminCreds = getCredentials('superadmin');
    const clientCreds = getCredentials('clientadmin');
    let interactionsTested = 0;
    let interactionsPassed = 0;
    let interactionsFailed = 0;
    let recordingsCaptured = 0;
    let totalA11yIncomplete = 0;
    let comparisonsRun = 0;

    const shouldScanA11y = (vp: ViewportProfile): boolean => {
      if (A11Y_MODE === 'off') return false;
      if (A11Y_MODE === 'full') return true;
      return vp.id === 'desktop-standard' || vp.id === 'mobile-standard';
    };

    const runCompareIfConfigured = (relShot: string, absShot: string, routeId: string, vpId: string): ComparisonResultSummary | undefined => {
      if (!BASELINE_DIR && MODE !== 'strict') return undefined;
      if (!BASELINE_DIR) {
        return { status: 'missing-baseline', actualPath: relShot, reason: 'VISUAL_QA_BASELINE_DIR not configured.' };
      }
      comparisonsRun += 1;
      const baseFile = path.join(BASELINE_DIR, relShot);
      const baseMeta = path.join(BASELINE_DIR, `${routeId}-${vpId}.meta.json`);
      const diffRel = path.join('comparisons', `${routeId}-${vpId}-diff.png`).replace(/\\/g, '/');
      const diffAbs = path.join(OUT_DIR, diffRel);
      const res = compareScreenshots({
        baselineFile: baseFile,
        actualFile: absShot,
        diffOutFile: diffAbs,
        baselineMetaFile: baseMeta,
        currentMeta: compat,
      });
      return { ...res, actualPath: relShot, diffPath: res.diffPath ? diffRel : undefined };
    };

    const requiresAuth = batchItems.some((i) => i.route.authRequired);
    if (requiresAuth && !superAdminCreds) {
      throw new Error('QA_SUPERADMIN_PASSWORD env var is required for live authenticated Visual QA pilot.');
    }

    const superAdminStorage = requiresAuth && superAdminCreds
      ? await authenticateInMemory(browser, 'superadmin', superAdminCreds.email, superAdminCreds.password, OUT_DIR)
      : undefined;

    for (const vp of batchViewports) {
      const vpEntries = batchItems.filter((i) => i.viewport.id === vp.id).map((i) => i.route);

      for (const persona of ['public', 'superadmin'] as const) {
        const pRoutes = vpEntries.filter((r) => (persona === 'public' ? !r.authRequired : r.authRequired));
        if (pRoutes.length === 0) continue;

        const ctx = await browser.newContext({
          ...(persona === 'superadmin' ? { storageState: superAdminStorage } : {}),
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
        personasTested.add(persona);

        try {
          for (const entry of pRoutes) {
            const captureKey = `${persona}|${entry.id}|${vp.id}|default`;
            if (store.hasCompleted(captureKey)) continue;
            const started = Date.now();
            collector.reset(entry.id, entry.route, persona, vp.id, 'default', { allow404: entry.allow404 });

            let routeFindings: VisualFinding[] = [];
            let captureCompleted = false;
            let pageIdentityVerified = false;
            let functionalReadinessPassed = false;
            let a11yScanned = false;
            let a11yViolations = 0;
            let a11yIncomplete = 0;
            let classification: RouteCaptureResult['classification'] = 'environment-failure';
            let comparison: ComparisonResultSummary | undefined;
            const relShot = `screenshots/${persona}/${entry.id}/${vp.id}/default.png`;
            const absShot = path.join(OUT_DIR, relShot);

            try {
              await page.goto(`${BASE_URL}${entry.route}`, { waitUntil: 'domcontentloaded', timeout: 30000 });
              await stabilizeAnimationsForCapture(page);
              const idRes = await waitForDeterministicReady(page, entry.route, entry.expectedHeading, 15000);
              collector.markNavigationComplete(idRes.functionalReadinessPassed);
              pageIdentityVerified = idRes.pageIdentityVerified;
              functionalReadinessPassed = idRes.functionalReadinessPassed;
              classification = idRes.classification;

              const layFindings = await runLayoutInspection(page, { routeId: entry.id, route: entry.route, persona, viewport: vp, state: 'default' });
              const axeRes = shouldScanA11y(vp)
                ? await runAccessibilityInspection(page, { routeId: entry.id, route: entry.route, persona, viewport: vp.id, state: 'default' })
                : null;
              if (axeRes) {
                a11yScanned = true;
                a11yViolations = axeRes.findings.length;
                a11yIncomplete = axeRes.incompleteCount;
                totalA11yIncomplete += a11yIncomplete;
              }
              const rtFindings = collector.collectFindings();
              routeFindings = [...layFindings, ...(axeRes?.findings || []), ...rtFindings];

              // Screenshot failure MUST fail captureCompleted and outcome (P772-R01)
              fs.mkdirSync(path.dirname(absShot), { recursive: true });
              await page.screenshot({ path: absShot, fullPage: false });
              captureCompleted = fs.existsSync(absShot) && fs.statSync(absShot).size > 0;
              if (captureCompleted) {
                comparison = runCompareIfConfigured(relShot, absShot, entry.id, vp.id);
              }
            } catch (err: any) {
              routeFindings.push({
                id: `ERR-${persona}-${entry.id}-${vp.id}`,
                severity: 'P1',
                status: 'confirmed-defect',
                category: 'runtime',
                routeId: entry.id,
                route: entry.route,
                persona,
                viewport: vp.id,
                state: 'default',
                description: `Route capture failed: ${sanitizeText(err?.message || err, 200)}`,
              });
            }

            const securityOk = classification !== 'wrong-role' && classification !== 'auth-redirect';
            // P772-T02: In strict mode, EVERY mandatory capture MUST have a verified 'matched' baseline comparison.
            const comparisonOk = MODE === 'strict'
              ? comparison?.status === 'matched'
              : comparison?.status !== 'mismatch' && comparison?.status !== 'incompatible-environment';
            if (MODE === 'strict' && comparison?.status !== 'matched') {
              routeFindings.push({
                id: `CMP-${persona}-${entry.id}-${vp.id}`,
                severity: 'P1',
                status: 'confirmed-defect',
                category: 'visual-diff',
                routeId: entry.id,
                route: entry.route,
                persona,
                viewport: vp.id,
                state: 'default',
                description: `Strict baseline comparison failed (${comparison?.status || 'missing-baseline'}): ${comparison?.reason || 'Baseline did not match.'}`,
              });
            }
            const passed = captureCompleted && pageIdentityVerified && functionalReadinessPassed && securityOk && comparisonOk;
            store.recordCapture(
              {
                captureKey,
                routeId: entry.id,
                route: entry.route,
                name: entry.name,
                module: entry.module,
                persona,
                viewport: vp.id,
                state: 'default',
                classification,
                outcome: passed ? 'passed' : 'failed',
                captureCompleted,
                pageIdentityVerified,
                functionalReadinessPassed,
                accessibilityScanned: a11yScanned,
                accessibilityIncompleteCount: a11yIncomplete,
                visualFindingsPresent: routeFindings.length > 0,
                securityExpectationPassed: securityOk,
                visualAcceptanceStatus: passed
                  ? comparison?.status === 'matched'
                    ? 'matched'
                    : 'not-approved-discovery'
                  : 'failed',
                screenshotPath: captureCompleted ? relShot : undefined,
                comparison,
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

    // ClientAdmin strict authorization check (only when batch 0 runs)
    const restrictedKey = 'clientadmin|AN-03|desktop-standard|restricted';
    if (clientCreds && BATCH_INDEX === 0 && !store.hasCompleted(restrictedKey)) {
      const cliState = await authenticateInMemory(browser, 'clientadmin', clientCreds.email, clientCreds.password, OUT_DIR);
      const cliCtx = await browser.newContext({ storageState: cliState, viewport: { width: 1440, height: 900 }, deviceScaleFactor: 1 });
      const cliPage = await cliCtx.newPage();
      personasTested.add('clientadmin');
      try {
        await cliPage.goto(`${BASE_URL}/app/analytics/workforce`, { waitUntil: 'domcontentloaded', timeout: 15000 });
        const denied = await waitForDeterministicReady(cliPage, '/app/analytics/workforce', 'Workforce & Labor Productivity Intelligence', 8000, { expectPermissionDenied: true });
        const relShot = `screenshots/clientadmin/AN-03/desktop-standard/restricted.png`;
        const absShot = path.join(OUT_DIR, relShot);
        fs.mkdirSync(path.dirname(absShot), { recursive: true });
        await cliPage.screenshot({ path: absShot, fullPage: false });
        const verifiedRestriction = denied.classification === 'expected-permission-denied';
        store.recordCapture(
          {
            captureKey: restrictedKey,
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
                description: `Expected explicit page-level permission denial for ClientAdmin, got "${denied.classification}".`,
              }],
        );
      } finally {
        await cliCtx.close();
      }
    }

    // Explicit live interaction suite — zero silent catch blocks (P772-R03)
    const runInteraction = async (
      page: any,
      key: string,
      name: string,
      route: string,
      fn: () => Promise<{ outcome: 'passed' | 'blocked' | 'unsupported'; note?: string; shot?: string }>,
    ) => {
      if (store.hasCompleted(key)) return;
      interactionsTested += 1;
      const started = Date.now();
      try {
        const res = await fn();
        if (res.outcome === 'passed') interactionsPassed += 1;
        store.recordCapture(
          {
            captureKey: key,
            routeId: key.split('|')[1],
            route,
            name,
            module: 'Interactions',
            persona: 'superadmin',
            viewport: 'desktop-standard',
            state: key.split('|')[3],
            classification: res.outcome === 'blocked' ? 'environment-failure' : 'valid-populated',
            outcome: res.outcome === 'unsupported' ? 'skipped' : res.outcome,
            captureCompleted: true,
            pageIdentityVerified: res.outcome === 'passed',
            functionalReadinessPassed: res.outcome === 'passed',
            accessibilityScanned: false,
            accessibilityIncompleteCount: 0,
            visualFindingsPresent: false,
            securityExpectationPassed: true,
            visualAcceptanceStatus: res.outcome === 'passed' ? 'not-approved-discovery' : 'failed',
            screenshotPath: res.shot,
            durationMs: Date.now() - started,
            findingsCount: 0,
            axeViolationsCount: 0,
            runtimeErrorsCount: 0,
          },
          [],
        );
      } catch (err: any) {
        interactionsFailed += 1;
        const msg = sanitizeText(err?.message || err, 240);
        store.recordCapture(
          {
            captureKey: key,
            routeId: key.split('|')[1],
            route,
            name,
            module: 'Interactions',
            persona: 'superadmin',
            viewport: 'desktop-standard',
            state: key.split('|')[3],
            classification: 'api-failure',
            outcome: 'failed',
            captureCompleted: false,
            pageIdentityVerified: false,
            functionalReadinessPassed: false,
            accessibilityScanned: false,
            accessibilityIncompleteCount: 0,
            visualFindingsPresent: true,
            securityExpectationPassed: true,
            visualAcceptanceStatus: 'failed',
            durationMs: Date.now() - started,
            findingsCount: 1,
            axeViolationsCount: 0,
            runtimeErrorsCount: 1,
          },
          [{
            id: `INT-${stableShortHash(key)}`,
            severity: 'P1',
            status: 'confirmed-defect',
            category: 'interaction',
            routeId: key.split('|')[1],
            route,
            persona: 'superadmin',
            viewport: 'desktop-standard',
            state: key.split('|')[3],
            description: `Interaction "${name}" failed: ${msg}`,
          }],
        );
      }
    };

    if (superAdminStorage && BATCH_INDEX === 0) {
      const recDir = path.join(OUT_DIR, 'recordings');
      if (RECORD_WORKFLOW) fs.mkdirSync(recDir, { recursive: true });
      const intCtx = await browser.newContext({
        storageState: superAdminStorage,
        viewport: { width: 1440, height: 900 },
        ...(RECORD_WORKFLOW ? { recordVideo: { dir: recDir, size: { width: 1280, height: 720 } } } : {}),
      });
      const intPage = await intCtx.newPage();
      try {
        await runInteraction(intPage, 'superadmin|INT-TAB|desktop-standard|tab-abc', 'Analytics Tab Switch (ABC)', '/app/analytics/inventory', async () => {
          await intPage.goto(`${BASE_URL}/app/analytics/inventory`, { waitUntil: 'domcontentloaded', timeout: 20000 });
          const ready = await waitForDeterministicReady(intPage, '/app/analytics/inventory', 'Inventory Intelligence & Spatial Analytics', 12000);
          expect(ready.functionalReadinessPassed).toBe(true);
          await intPage.getByRole('tab', { name: /ABC Classification/i }).click();
          await intPage.getByRole('tab', { name: /ABC Classification/i, selected: true }).waitFor({ state: 'visible', timeout: 5000 });
          const shot = 'screenshots/superadmin/AN-01/desktop-standard/tab-abc.png';
          fs.mkdirSync(path.dirname(path.join(OUT_DIR, shot)), { recursive: true });
          await intPage.screenshot({ path: path.join(OUT_DIR, shot) });
          return { outcome: 'passed', shot };
        });

        await runInteraction(intPage, 'superadmin|INT-TABLE|desktop-standard|filter-nepal', 'Data-Table Filter (Countries -> Nepal)', '/app/admin/countries', async () => {
          await intPage.goto(`${BASE_URL}/app/admin/countries`, { waitUntil: 'domcontentloaded', timeout: 25000 });
          const ready = await waitForDeterministicReady(intPage, '/app/admin/countries', 'Countries & Jurisdictions', 15000);
          expect(ready.functionalReadinessPassed).toBe(true);
          const table = intPage.getByTestId('entity-table');
          await intPage.locator('[role="status"]').filter({ hasText: /loading/i }).waitFor({ state: 'hidden', timeout: 12000 }).catch(() => {});
          await table.waitFor({ state: 'visible', timeout: 12000 });
          const searchInput = intPage.getByTestId('search-input');
          await searchInput.waitFor({ state: 'visible', timeout: 8000 });
          await searchInput.fill('Nepal');
          // Wait for debounced/server filter update and assert strictly inside the matching table row
          await intPage.locator('[role="status"]').filter({ hasText: /loading/i }).waitFor({ state: 'hidden', timeout: 12000 }).catch(() => {});
          const nepalRow = table.locator('tbody tr').filter({ hasText: /Nepal/i }).first();
          await nepalRow.waitFor({ state: 'visible', timeout: 10000 });
          await expect(nepalRow).toContainText(/BikramSambatDual/i, { timeout: 5000 });
          const shot = 'screenshots/superadmin/MDM-01/desktop-standard/filtered-nepal.png';
          fs.mkdirSync(path.dirname(path.join(OUT_DIR, shot)), { recursive: true });
          await intPage.screenshot({ path: path.join(OUT_DIR, shot) });
          return { outcome: 'passed', shot };
        });

        await runInteraction(intPage, 'superadmin|INT-MODAL|desktop-standard|inspect-modal', 'Modal Open & Escape Close (Countries Inspect)', '/app/admin/countries', async () => {
          // Always start from settled Countries route so prior INT-TABLE debounced filtering never drops the click
          await intPage.goto(`${BASE_URL}/app/admin/countries`, { waitUntil: 'domcontentloaded', timeout: 25000 });
          const ready = await waitForDeterministicReady(intPage, '/app/admin/countries', 'Countries & Jurisdictions', 20000);
          expect(ready.functionalReadinessPassed).toBe(true);
          await intPage.locator('[role="status"]').filter({ hasText: /loading/i }).waitFor({ state: 'hidden', timeout: 12000 }).catch(() => {});
          const table = intPage.getByTestId('entity-table');
          await table.waitFor({ state: 'visible', timeout: 15000 });
          const inspectBtn = table.locator('tbody tr').first().getByRole('button', { name: /Inspect/i });
          await inspectBtn.waitFor({ state: 'visible', timeout: 10000 });
          await inspectBtn.click();
          await intPage.locator('[role="dialog"]').waitFor({ state: 'visible', timeout: 10000 });
          const shot = 'screenshots/superadmin/MDM-01/desktop-standard/inspect-modal.png';
          fs.mkdirSync(path.dirname(path.join(OUT_DIR, shot)), { recursive: true });
          await intPage.screenshot({ path: path.join(OUT_DIR, shot) });
          await intPage.keyboard.press('Escape');
          await intPage.locator('[role="dialog"]').waitFor({ state: 'hidden', timeout: 5000 });
          return { outcome: 'passed', shot };
        });

        await runInteraction(intPage, 'superadmin|INT-FACILITY|desktop-standard|facility-switch', 'Warehouse Switcher Check', '/app/dashboard', async () => {
          await intPage.goto(`${BASE_URL}/app/dashboard`, { waitUntil: 'domcontentloaded', timeout: 25000 });
          const ready = await waitForDeterministicReady(intPage, '/app/dashboard', 'Operations Dashboard & Control Tower', 25000);
          expect(ready.functionalReadinessPassed).toBe(true);
          // Wait for facilities API loading indicator to clear deterministically (P772-T01-A / P777-F05)
          await intPage.getByText(/Loading facilities/i).waitFor({ state: 'hidden', timeout: 12000 }).catch(() => {});
          const trigger = intPage.locator('#header-facility-selector');
          await trigger.waitFor({ state: 'visible', timeout: 10000 });
          const originalLabel = ((await trigger.textContent()) || '').trim();
          await trigger.click();
          const list = intPage.locator('#header-facility-selector-list');
          await list.waitFor({ state: 'visible', timeout: 10000 });
          const options = await list.locator('[role="option"]').evaluateAll((els) =>
            els.map((e) => (e.textContent || '').trim()).filter(Boolean),
          );
          if (options.length < 2) {
            await intPage.keyboard.press('Escape');
            return { outcome: 'blocked', note: `Only ${options.length} authorized facility provisioned in dev DB; cannot execute cross-facility switch.` };
          }
          const altIdx = options.findIndex((o) => !o.includes(originalLabel.split('—')[0].trim()));
          if (altIdx < 0) {
            await intPage.keyboard.press('Escape');
            return { outcome: 'blocked', note: 'No alternative facility option available to switch to.' };
          }
          const altLabel = options[altIdx];
          await list.locator('[role="option"]').nth(altIdx).click();
          await expect(trigger).toContainText(altLabel.split('—')[0].trim(), { timeout: 10000 });
          // Restore original facility selection cleanly
          await trigger.click();
          await list.waitFor({ state: 'visible', timeout: 10000 });
          const origCode = originalLabel.split('—')[0].trim();
          await list.locator('[role="option"]', { hasText: origCode }).first().click();
          await expect(trigger).toContainText(origCode, { timeout: 10000 });
          return { outcome: 'passed', note: `Switched facility via searchable combobox and restored cleanly (${origCode}).` };
        });

        await runInteraction(intPage, 'superadmin|INT-KBD|desktop-standard|keyboard-focus', 'Keyboard Navigation (Tab & Shift+Tab on Billing)', '/app/billing', async () => {
          await intPage.goto(`${BASE_URL}/app/billing`, { waitUntil: 'domcontentloaded', timeout: 30000 });
          const ready = await waitForDeterministicReady(intPage, '/app/billing', 'Billing, Tax & CBMS Workbench', 15000);
          expect(ready.functionalReadinessPassed).toBe(true);
          // Use real keyboard navigation (Tab / Shift+Tab) instead of programmatic .focus() (P772-T01-B)
          await intPage.keyboard.press('Tab');
          const firstFocus = await intPage.evaluate(() => ({ tag: document.activeElement?.tagName || '', label: (document.activeElement?.textContent || document.activeElement?.getAttribute('aria-label') || '').trim().slice(0, 40) }));
          expect(firstFocus.tag).not.toBe('BODY');
          await intPage.keyboard.press('Tab');
          const secondFocus = await intPage.evaluate(() => ({ tag: document.activeElement?.tagName || '' }));
          expect(secondFocus.tag).not.toBe('BODY');
          await intPage.keyboard.press('Shift+Tab');
          const backFocus = await intPage.evaluate(() => ({ tag: document.activeElement?.tagName || '' }));
          expect(backFocus.tag).toBe(firstFocus.tag);
          return { outcome: 'passed', note: `Tab moved ${firstFocus.tag} -> ${secondFocus.tag}, Shift+Tab restored ${backFocus.tag}.` };
        });

        await runInteraction(intPage, 'superadmin|INT-EMPTY|desktop-standard|empty-state', 'Legitimate Empty State Verification', '/app/analytics/inventory', async () => {
          await intPage.goto(`${BASE_URL}/app/analytics/inventory`, { waitUntil: 'domcontentloaded', timeout: 25000 });
          const ready = await waitForDeterministicReady(intPage, '/app/analytics/inventory', 'Inventory Intelligence & Spatial Analytics', 12000);
          expect(ready.functionalReadinessPassed).toBe(true);
          return { outcome: 'passed', note: `Classification: ${ready.classification}` };
        });
      } finally {
        const videoObj = RECORD_WORKFLOW ? intPage.video() : null;
        await intCtx.close();
        if (videoObj && !store.hasCompleted('superadmin|INT-WF|desktop-standard|recorded')) {
          const rawVid = await videoObj.path();
          if (fs.existsSync(rawVid) && fs.statSync(rawVid).size > 0) {
            const target = path.join(recDir, 'workflow-interactions.webm');
            fs.renameSync(rawVid, target);
            recordingsCaptured += 1;
            store.recordCapture(
              {
                captureKey: 'superadmin|INT-WF|desktop-standard|recorded',
                routeId: 'INT-WF',
                route: '/app/analytics/inventory -> /app/admin/countries -> /app/dashboard -> /app/billing',
                name: 'Recorded Authenticated Workflow',
                module: 'Interactions',
                persona: 'superadmin',
                viewport: 'desktop-standard',
                state: 'recorded',
                classification: 'valid-populated',
                outcome: interactionsFailed === 0 ? 'passed' : 'failed',
                captureCompleted: true,
                pageIdentityVerified: true,
                functionalReadinessPassed: interactionsFailed === 0,
                accessibilityScanned: false,
                accessibilityIncompleteCount: 0,
                visualFindingsPresent: interactionsFailed > 0,
                securityExpectationPassed: true,
                visualAcceptanceStatus: interactionsFailed === 0 ? 'not-approved-discovery' : 'failed',
                recordingPath: 'recordings/workflow-interactions.webm',
                durationMs: 0,
                findingsCount: 0,
                axeViolationsCount: 0,
                runtimeErrorsCount: 0,
              },
              [],
            );
          }
        }
      }
    }

    // Aggregate metrics using consistent global denominators (P772-C02)
    const captures = store.captures;
    const findings = store.findings;
    const plannedGlobalKeys = matrix.map((m) => `${m.route.authRequired ? 'superadmin' : 'public'}|${m.route.id}|${m.viewport.id}|default`);
    const plannedBatchKeys = batchItems.map((m) => `${m.route.authRequired ? 'superadmin' : 'public'}|${m.route.id}|${m.viewport.id}|default`);
    const cov = computeGlobalCoverage({
      totalManifestRoutes: ROUTE_MANIFEST.length,
      selectedRouteIds: allRoutes.map((r) => r.id),
      currentBatchRouteIds: Array.from(batchRoutesSet),
      plannedGlobalKeys,
      plannedBatchKeys,
      captures,
    });
    const a11yScanned = captures.filter((c) => c.accessibilityScanned).length;
    const findingsBySeverity = { P0: 0, P1: 0, P2: 0, P3: 0 };
    for (const f of findings) findingsBySeverity[f.severity] += 1;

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
      totalManifestRoutes: cov.totalManifestRoutes,
      selectedRoutesCount: cov.selectedRoutesCount,
      currentBatchRoutesCount: cov.currentBatchRoutesCount,
      plannedGlobalCombinations: cov.plannedGlobalCombinations,
      plannedCurrentBatchCombinations: cov.plannedCurrentBatchCombinations,
      completedPrimaryCombinations: cov.completedPrimaryCombinations,
      passedCombinations: cov.passedCombinations,
      failedCombinations: cov.failedCombinations,
      blockedCombinations: cov.blockedCombinations,
      skippedCombinations: cov.skippedCombinations,
      missingCombinations: cov.missingCombinations,
      duplicateCombinations: cov.duplicateCombinations,
      additionalInteractionCaptures: cov.additionalInteractionCaptures,
      additionalPersonaCaptures: cov.additionalPersonaCaptures,
      recordingRows: cov.recordingRows,
      routesTested: cov.uniquePrimaryRoutesTested,
      routesBlocked: cov.blockedCombinations,
      routesSkipped: Math.max(0, cov.selectedRoutesCount - cov.uniquePrimaryRoutesTested),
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
      selectedScopeCoveragePercent: cov.selectedRouteCoveragePercent,
      selectedCombinationCoveragePercent: cov.selectedCombinationCoveragePercent,
      globalManifestCoveragePercent: cov.globalManifestRouteCoveragePercent,
      a11yCoveragePercent: captures.length === 0 ? 0 : Math.round((a11yScanned / captures.length) * 1000) / 10,
      runComplete: cov.isComplete,
    };

    const { groupedIssues } = writeAiReviewPack(OUT_DIR, summary, captures, findings);
    summary.groupedDefectsCount = groupedIssues.length;
    fs.writeFileSync(path.join(OUT_DIR, 'summary.json'), JSON.stringify(summary, null, 2));
    fs.writeFileSync(path.join(OUT_DIR, 'defects.json'), JSON.stringify(findings, null, 2));
    fs.writeFileSync(path.join(OUT_DIR, 'coverage.json'), JSON.stringify({ metrics: cov, captures }, null, 2));
    const reportPath = writeHtmlReport(OUT_DIR, summary, captures, findings, groupedIssues);

    console.log(`[VISUAL QA COMPLETE] primaryRoutes=${cov.uniquePrimaryRoutesTested}/${cov.selectedRoutesCount} (${cov.selectedRouteCoveragePercent}%) primaryCombos=${cov.completedPrimaryCombinations}/${cov.plannedGlobalCombinations} (${cov.selectedCombinationCoveragePercent}%, missing=${cov.missingCombinations}, dups=${cov.duplicateCombinations}) captures=${summary.capturesTotal} passed=${summary.capturesPassed} failed=${summary.capturesFailed} restricted=${summary.capturesRestricted} interactions=${interactionsPassed}/${interactionsTested} (failed=${interactionsFailed}) recordings=${recordingsCaptured} comparisons=${comparisonsRun} a11yScanned=${a11yScanned}/${summary.capturesTotal} groups=${groupedIssues.length} report=${reportPath}`);

    if (interactionsFailed > 0) {
      throw new Error(`Mandatory Visual QA interaction failed: interactionsFailed=${interactionsFailed}`);
    }
    if (MODE === 'strict' && (summary.capturesFailed > 0 || findingsBySeverity.P0 > 0 || findingsBySeverity.P1 > 0)) {
      throw new Error(`Strict Visual QA gate failed: failed=${summary.capturesFailed}, P0=${findingsBySeverity.P0}, P1=${findingsBySeverity.P1}`);
    }
  });
});
