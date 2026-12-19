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
import { RouteCaptureResult, VisualFinding, VisualQaSummary } from '../helpers/types';
import { writeHtmlReport } from '../reporters/htmlReportBuilder';
import { writeAiReviewPack } from '../helpers/aiReviewPack';

const BASE_URL = process.env.VISUAL_QA_BASE_URL || 'http://127.0.0.1:3001';
const RUN_ID = process.env.VISUAL_QA_RUN_ID || `pilot-${new Date().toISOString().replace(/[:.]/g, '-')}`;
const OUT_DIR = path.resolve(process.cwd(), 'visual-qa-results', RUN_ID);
const MODE = (process.env.VISUAL_QA_MODE || 'audit') as 'audit' | 'strict';
const VIEWPORT_FILTER = process.env.VISUAL_QA_VIEWPORTS || 'all';
const SCOPE = process.env.VISUAL_QA_SCOPE || 'pilot'; // 'pilot' | 'smoke' | 'full'

const RUN_A11Y = process.env.VISUAL_QA_A11Y !== 'false';

function safeSha(): string {
  try {
    return execSync('git rev-parse HEAD', { stdio: ['ignore', 'pipe', 'ignore'] }).toString().trim();
  } catch {
    return 'unknown';
  }
}

function getSelectedRoutes(): ReadonlyArray<RouteManifestEntry> {
  if (SCOPE === 'full') return ROUTE_MANIFEST;
  if (SCOPE === 'smoke') return PILOT_ROUTES.slice(0, 4);
  return PILOT_ROUTES;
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

async function loginReal(browser: Browser, vp: ViewportProfile, email: string, password: string) {
  const ctx = await browser.newContext({
    viewport: { width: vp.width, height: vp.height },
    deviceScaleFactor: vp.deviceScaleFactor,
    isMobile: vp.isMobile,
    hasTouch: vp.hasTouch,
  });
  const page = await ctx.newPage();
  await page.goto(`${BASE_URL}/login`, { waitUntil: 'domcontentloaded', timeout: 20000 });
  await page.getByLabel(/Work Email/i).fill(email);
  await page.getByLabel(/Password/i).fill(password);
  await page.getByRole('button', { name: /Sign In to Platform/i }).click();
  await page.waitForURL(/\/app/, { timeout: 20000 });
  return { ctx, page };
}

test.describe('Phase 7.7.2 Visual QA Live Pilot & Drift Verification', () => {
  test('route manifest matches App.tsx and ADMIN_SCHEMA_ROUTES (zero silent drift)', async () => {
    const appPath = path.resolve(process.cwd(), 'src', 'App.tsx');
    const adminRoutesPath = path.resolve(process.cwd(), 'src', 'config', 'adminRoutes.ts');
    const appSrc = fs.readFileSync(appPath, 'utf8');
    const adminSrc = fs.readFileSync(adminRoutesPath, 'utf8');

    const manifestSet = new Set(ROUTE_MANIFEST.map((r) => r.route));
    expect(manifestSet.size).toBe(64);

    // Every path in ADMIN_SCHEMA_ROUTES must exist in ROUTE_MANIFEST
    const schemaMatches = Array.from(adminSrc.matchAll(/path:\s*'(\/app\/admin\/[^']+)'/g)).map((m) => m[1]);
    expect(schemaMatches.length).toBeGreaterThanOrEqual(34);
    for (const p of schemaMatches) {
      expect(manifestSet.has(p), `Missing ADMIN_SCHEMA_ROUTES path in ROUTE_MANIFEST: ${p}`).toBe(true);
    }

    // Every explicit literal path === '/app/...' in App.tsx (excluding base aliases) must be represented
    const aliases = new Set(['/app', '/app/inbound', '/app/inventory', '/app/outbound', '/app/transportation']);
    const appMatches = Array.from(appSrc.matchAll(/path === '(\/app[^']*)'/g)).map((m) => m[1]);
    for (const p of appMatches) {
      if (aliases.has(p)) continue;
      expect(manifestSet.has(p), `Missing App.tsx route in ROUTE_MANIFEST: ${p}`).toBe(true);
    }
  });

  test('executes live multi-viewport visual QA pilot and generates reports', async ({ browser }) => {
    test.setTimeout(360000);
    fs.mkdirSync(OUT_DIR, { recursive: true });
    const viewports = selectViewports(VIEWPORT_FILTER);
    const routes = getSelectedRoutes();
    const superAdminCreds = getCredentials('superadmin');
    const clientCreds = getCredentials('clientadmin');

    const captures: RouteCaptureResult[] = [];
    const findings: VisualFinding[] = [];
    const personasTested = new Set<string>();

    // Ensure at least public routes run; fail fast if auth creds missing for protected routes
    const requiresAuth = routes.some((r) => r.authRequired);
    if (requiresAuth && !superAdminCreds) {
      throw new Error('QA_SUPERADMIN_PASSWORD env var is required for live authenticated Visual QA pilot (never hardcoded).');
    }

    // Reuse contexts per touch-class (desktop vs touch/mobile) so hasTouch/isMobile stay accurate while avoiding redundant logins
    const runBatch = async (batchViewports: ViewportProfile[]) => {
      if (batchViewports.length === 0) return;
      const sampleVp = batchViewports[0];

      // 1. Public pilot routes
      const pubRoutes = routes.filter((r) => !r.authRequired);
      if (pubRoutes.length > 0) {
        const pubCtx = await browser.newContext({
          viewport: { width: sampleVp.width, height: sampleVp.height },
          deviceScaleFactor: sampleVp.deviceScaleFactor,
          isMobile: sampleVp.isMobile,
          hasTouch: sampleVp.hasTouch,
        });
        const pubPage = await pubCtx.newPage();
        const pubCollector = attachRuntimeCollector(pubPage);
        personasTested.add('public');

        for (const vp of batchViewports) {
          await pubPage.setViewportSize({ width: vp.width, height: vp.height });
          for (const entry of pubRoutes) {
            const started = Date.now();
            pubCollector.reset(entry.id, entry.route, 'public', vp.id, 'default', { allow404: entry.allow404 });
            await pubPage.goto(`${BASE_URL}${entry.route}`, { waitUntil: 'domcontentloaded', timeout: 30000 });
            await stabilizeAnimationsForCapture(pubPage);
            const idRes = await waitForDeterministicReady(pubPage, entry.route, entry.expectedHeading, 12000);
            const layFindings = await runLayoutInspection(pubPage, { routeId: entry.id, route: entry.route, persona: 'public', viewport: vp, state: 'default' });
            const axeFindings = RUN_A11Y && (vp.id === 'desktop-standard' || vp.id === 'mobile-standard')
              ? await runAccessibilityInspection(pubPage, { routeId: entry.id, route: entry.route, persona: 'public', viewport: vp.id, state: 'default' })
              : [];
            const rtFindings = pubCollector.collectFindings();

            const relShot = `screenshots/public/${entry.id}/${vp.id}/default.png`;
            const absShot = path.join(OUT_DIR, relShot);
            fs.mkdirSync(path.dirname(absShot), { recursive: true });
            await pubPage.screenshot({ path: absShot, fullPage: false });

            const routeFindings = [...layFindings, ...axeFindings, ...rtFindings];
            if (!idRes.matched) {
              routeFindings.push({
                id: `ID-${entry.id}-${vp.id}`,
                severity: 'P1',
                status: 'confirmed-defect',
                category: 'route-identity',
                routeId: entry.id,
                route: entry.route,
                persona: 'public',
                viewport: vp.id,
                state: 'default',
                description: `Route identity mismatch (${idRes.reason}): expected "${entry.expectedHeading}", got "${idRes.actualHeading}".`,
              });
            }
            findings.push(...routeFindings);
            captures.push({
              routeId: entry.id,
              route: entry.route,
              name: entry.name,
              module: entry.module,
              persona: 'public',
              viewport: vp.id,
              state: 'default',
              outcome: idRes.matched ? 'passed' : 'failed',
              screenshotPath: relShot,
              durationMs: Date.now() - started,
              pageIdentityMatched: idRes.matched,
              findingsCount: routeFindings.length,
              axeViolationsCount: axeFindings.length,
              runtimeErrorsCount: rtFindings.length,
            });
          }
        }
        pubCollector.dispose();
        await pubCtx.close();
      }

      // 2. SuperAdmin authenticated pilot routes
      const authRoutes = routes.filter((r) => r.authRequired);
      if (authRoutes.length > 0 && superAdminCreds) {
        const { ctx, page } = await loginReal(browser, sampleVp, superAdminCreds.email, superAdminCreds.password);
        const collector = attachRuntimeCollector(page);
        personasTested.add('superadmin');

        for (const vp of batchViewports) {
          await page.setViewportSize({ width: vp.width, height: vp.height });
          for (const entry of authRoutes) {
            const started = Date.now();
            collector.reset(entry.id, entry.route, 'superadmin', vp.id, 'default', { allow404: entry.allow404 });
            await page.goto(`${BASE_URL}${entry.route}`, { waitUntil: 'domcontentloaded', timeout: 30000 });
            await stabilizeAnimationsForCapture(page);
            const idRes = await waitForDeterministicReady(page, entry.route, entry.expectedHeading, 15000);
            const layFindings = await runLayoutInspection(page, { routeId: entry.id, route: entry.route, persona: 'superadmin', viewport: vp, state: 'default' });
            const axeFindings = RUN_A11Y && (vp.id === 'desktop-standard' || vp.id === 'mobile-standard')
              ? await runAccessibilityInspection(page, { routeId: entry.id, route: entry.route, persona: 'superadmin', viewport: vp.id, state: 'default' })
              : [];
            const rtFindings = collector.collectFindings();

            const relShot = `screenshots/superadmin/${entry.id}/${vp.id}/default.png`;
            const absShot = path.join(OUT_DIR, relShot);
            fs.mkdirSync(path.dirname(absShot), { recursive: true });
            await page.screenshot({ path: absShot, fullPage: false });

            const routeFindings = [...layFindings, ...axeFindings, ...rtFindings];
            if (!idRes.matched) {
              routeFindings.push({
                id: `ID-${entry.id}-${vp.id}`,
                severity: 'P1',
                status: 'confirmed-defect',
                category: 'route-identity',
                routeId: entry.id,
                route: entry.route,
                persona: 'superadmin',
                viewport: vp.id,
                state: 'default',
                description: `Route identity mismatch (${idRes.reason}): expected "${entry.expectedHeading}", got "${idRes.actualHeading}".`,
              });
            }
            findings.push(...routeFindings);
            captures.push({
              routeId: entry.id,
              route: entry.route,
              name: entry.name,
              module: entry.module,
              persona: 'superadmin',
              viewport: vp.id,
              state: 'default',
              outcome: idRes.matched ? 'passed' : 'failed',
              screenshotPath: relShot,
              durationMs: Date.now() - started,
              pageIdentityMatched: idRes.matched,
              findingsCount: routeFindings.length,
              axeViolationsCount: axeFindings.length,
              runtimeErrorsCount: rtFindings.length,
            });
          }
        }
        collector.dispose();
        await ctx.close();
      }
    };

    await runBatch(viewports.filter((v) => !v.hasTouch));
    await runBatch(viewports.filter((v) => v.hasTouch));

    // 3. Representative ClientAdmin isolation & interactive tab check (desktop-standard)
    if (clientCreds) {
      const stdVp = selectViewports('desktop-standard')[0];
      const { ctx, page } = await loginReal(browser, stdVp, clientCreds.email, clientCreds.password);
      personasTested.add('clientadmin');
      await page.goto(`${BASE_URL}/app/analytics/workforce`, { waitUntil: 'domcontentloaded', timeout: 15000 });
      const denied = await waitForDeterministicReady(page, '/app/analytics/workforce', 'Workforce & Labor Productivity Intelligence', 6000);
      const relShot = `screenshots/clientadmin/AN-03/${stdVp.id}/restricted.png`;
      const absShot = path.join(OUT_DIR, relShot);
      fs.mkdirSync(path.dirname(absShot), { recursive: true });
      await page.screenshot({ path: absShot, fullPage: false });
      captures.push({
        routeId: 'AN-03',
        route: '/app/analytics/workforce',
        name: 'Workforce Intelligence (Client Restricted)',
        module: 'Analytics',
        persona: 'clientadmin',
        viewport: stdVp.id,
        state: 'restricted',
        outcome: denied.reason === 'permission-denied' || !denied.matched ? 'restricted' : 'failed',
        screenshotPath: relShot,
        durationMs: 0,
        pageIdentityMatched: false,
        findingsCount: 0,
        axeViolationsCount: 0,
        runtimeErrorsCount: 0,
      });
      await ctx.close();
    }

    // Build summary, JSON artifacts, HTML viewer, and AI review handoff pack
    const findingsBySeverity = { P0: 0, P1: 0, P2: 0, P3: 0 };
    for (const f of findings) findingsBySeverity[f.severity] += 1;

    const uniqueRoutesTested = new Set(captures.filter((c) => c.outcome === 'passed' || c.outcome === 'failed').map((c) => c.routeId)).size;
    const summary: VisualQaSummary = {
      runId: RUN_ID,
      executedAt: new Date().toISOString(),
      appSha: safeSha(),
      browser: `Chromium ${browser.version()}`,
      os: `${os.platform()} ${os.release()}`,
      environment: BASE_URL,
      mode: MODE,
      baselineStatus: 'discovery-only-not-approved',
      totalManifestRoutes: ROUTE_MANIFEST.length,
      routesTested: uniqueRoutesTested,
      routesBlocked: captures.filter((c) => c.outcome === 'blocked').length,
      routesSkipped: ROUTE_MANIFEST.length - uniqueRoutesTested,
      viewportsTested: viewports.length,
      personasTested: personasTested.size,
      capturesTotal: captures.length,
      capturesPassed: captures.filter((c) => c.outcome === 'passed').length,
      capturesFailed: captures.filter((c) => c.outcome === 'failed').length,
      capturesRestricted: captures.filter((c) => c.outcome === 'restricted').length,
      screenshotsCaptured: captures.filter((c) => Boolean(c.screenshotPath)).length,
      findingsBySeverity,
      accessibilityFindingsCount: findings.filter((f) => f.category === 'accessibility').length,
      runtimeErrorsCount: findings.filter((f) => f.category === 'runtime' || f.category === 'network').length,
      coveragePercent: Math.round((uniqueRoutesTested / ROUTE_MANIFEST.length) * 1000) / 10,
    };

    fs.writeFileSync(path.join(OUT_DIR, 'summary.json'), JSON.stringify(summary, null, 2));
    fs.writeFileSync(path.join(OUT_DIR, 'defects.json'), JSON.stringify(findings, null, 2));
    fs.writeFileSync(path.join(OUT_DIR, 'coverage.json'), JSON.stringify(captures, null, 2));
    const reportPath = writeHtmlReport(OUT_DIR, summary, captures, findings);
    writeAiReviewPack(OUT_DIR, summary, captures, findings);

    console.log(`[VISUAL QA COMPLETE] captures=${summary.capturesTotal} passed=${summary.capturesPassed} failed=${summary.capturesFailed} restricted=${summary.capturesRestricted} axe=${summary.accessibilityFindingsCount} report=${reportPath}`);

    if (MODE === 'strict' && (summary.capturesFailed > 0 || findingsBySeverity.P0 > 0 || findingsBySeverity.P1 > 0)) {
      throw new Error(`Strict Visual QA gate failed: failed=${summary.capturesFailed}, P0=${findingsBySeverity.P0}, P1=${findingsBySeverity.P1}`);
    }
  });
});
