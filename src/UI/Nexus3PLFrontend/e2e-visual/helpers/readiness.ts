import { Page } from '@playwright/test';
import { CaptureClassification } from './types';

export type ReadinessProfile =
  | 'public'
  | 'login'
  | 'dashboard'
  | 'analytics'
  | 'admin-mdm'
  | 'operations'
  | 'billing';

export interface PageIdentityResult {
  matched: boolean;
  pageIdentityVerified: boolean;
  functionalReadinessPassed: boolean;
  classification: CaptureClassification;
  actualHeading: string;
  currentPath: string;
  hasEmptyState: boolean;
  reasonDetail?: string;
}

export interface ReadinessContract {
  expectedRoute: string;
  expectedHeading: string;
  profile?: ReadinessProfile;
  expectPermissionDenied?: boolean;
  approvedAliases?: string[];
  timeoutMs?: number;
}

/**
 * Injects test-only CSS to stabilize animations & transitions during screenshot capture
 * without modifying production application code.
 */
export async function stabilizeAnimationsForCapture(page: Page): Promise<void> {
  await page.addStyleTag({
    content: `
      *, *::before, *::after {
        animation-duration: 0s !important;
        animation-delay: 0s !important;
        transition-duration: 0s !important;
        transition-delay: 0s !important;
        scroll-behavior: auto !important;
      }
    `,
  }).catch(() => {});
}

function inferProfile(route: string): ReadinessProfile {
  if (route === '/login') return 'login';
  if (!route.startsWith('/app')) return 'public';
  if (route === '/app/dashboard' || route === '/app') return 'dashboard';
  if (route.startsWith('/app/analytics/')) return 'analytics';
  if (route === '/app/billing') return 'billing';
  if (route.startsWith('/app/admin/')) return 'admin-mdm';
  return 'operations';
}

/**
 * Authoritative, independent page-identity & functional-readiness contract (P772-R01).
 * - Checks canonical pathname (or approved alias), heading, and route-family content
 *   inside the main workspace container (never shell/sidebar text length alone).
 * - Requires a PAGE-LEVEL permission-denied indicator (never broad body-text "restricted",
 *   so legitimate redacted KPI cards do NOT falsely trigger permission-denied).
 * - Keeps pageIdentityVerified and functionalReadinessPassed distinct.
 */
export async function waitForDeterministicReady(
  page: Page,
  expectedRoute: string,
  expectedHeading: string,
  timeoutMs = 15000,
  contract?: Partial<ReadinessContract>,
): Promise<PageIdentityResult> {
  const expectDenied = Boolean(contract?.expectPermissionDenied);
  const profile = contract?.profile || inferProfile(expectedRoute);
  const allowedPaths = new Set([expectedRoute.split('?')[0], ...(contract?.approvedAliases || [])]);
  const deadline = Date.now() + timeoutMs;

  await page.waitForLoadState('domcontentloaded', { timeout: Math.min(timeoutMs, 10000) }).catch(() => {});
  await page.evaluate(() => (document as any).fonts?.ready).catch(() => {});

  let actualHeading = '';
  let currentPath = '';
  let sawBusy = false;
  let lastBusyReason = '';
  let hasEmptyState = false;
  let identityMatched = false;

  while (Date.now() < deadline) {
    const state = await page.evaluate(({ prof, expRoute }) => {
      const mainEl = document.querySelector('main, .app-content, .page-content, [role="main"]') || document.body;
      const h = mainEl.querySelector('h1, h2') || document.querySelector('h1, h2');
      const heading = h ? (h.textContent || '').trim() : '';
      const mainText = ((mainEl as HTMLElement).innerText || '').trim();
      const bodyText = (document.body?.innerText || '').trim();
      const busy = mainEl.querySelectorAll('[aria-busy="true"], .skeleton, .skeleton-line, .skeleton-kpi, .loading-spinner, [data-loading="true"]').length;

      // Transient unresolved facility state in shell or Control Tower (P775-R01)
      const isInventoryRoute = expRoute.startsWith('/app/inventory');
      const needsFacility = prof === 'dashboard' || isInventoryRoute;
      const hasUnresolvedFacility = needsFacility && /loading facilities|default hub/i.test(bodyText);
      const hasInventoryLoading = isInventoryRoute && /loading real-time stock balances/i.test(mainText);

      // Strict PAGE-LEVEL permission-denied detection (ignores component-level "Restricted" KPI cards)
      const hasDeniedContainer = mainEl.querySelector('[data-testid*="permission-denied"], [data-testid*="access-denied"], [data-testid*="forbidden"]') !== null;
      const hasDeniedHeading = /403 forbidden|access denied|permission denied|not authorized/i.test(heading);
      const hasDeniedBanner = /^(?:403\s*forbidden|access denied|you do not have permission)/im.test(mainText);
      const isPageDenied = hasDeniedContainer || hasDeniedHeading || hasDeniedBanner;

      // Blocking error state detection
      const hasBlockingError = /something went wrong|unexpected application error|unhandled error/i.test(mainText);

      // Legitimate empty-state detection inside main workspace
      const hasExplicitEmpty = /no (active |priced |integration |matching )?(inventory|stock|records|data|connections|results)|projections unavailable|unavailable|select a client above|no shipment found|not found|0 records|verified zero/i.test(mainText);

      // Route-family distinctive business landmark / control checks (beyond heading & shell text)
      let hasDistinctiveContent = false;
      if (prof === 'login') {
        hasDistinctiveContent = document.querySelector('input[type="password"]') !== null && document.querySelector('button[type="submit"]') !== null;
      } else if (prof === 'public') {
        hasDistinctiveContent = mainText.length >= 40 && mainEl.querySelector('a, button, input') !== null;
      } else if (prof === 'dashboard') {
        hasDistinctiveContent = mainText.length >= 80 && mainEl.querySelectorAll('div, section, article').length >= 6;
      } else if (isInventoryRoute) {
        const hasRows = mainEl.querySelectorAll('table tbody tr').length > 0;
        hasDistinctiveContent = !hasInventoryLoading && (hasRows || hasExplicitEmpty);
      } else if (prof === 'analytics') {
        hasDistinctiveContent = mainEl.querySelector('[role="tablist"], [data-testid*="filter"], table, svg, .analytics-kpi-grid, .analytics-page') !== null || hasExplicitEmpty;
      } else if (prof === 'billing') {
        hasDistinctiveContent = mainEl.querySelector('[role="tablist"], table, select') !== null || hasExplicitEmpty;
      } else if (prof === 'admin-mdm') {
        hasDistinctiveContent = mainEl.querySelector('table, input[type="search"], input[placeholder*="search" i], button, form') !== null || hasExplicitEmpty;
      } else {
        hasDistinctiveContent = mainEl.querySelector('table, [role="tablist"], form, input, button') !== null || hasExplicitEmpty;
      }

      const effectiveBusy = busy > 0 || hasUnresolvedFacility || hasInventoryLoading;
      const busyReason = busy > 0
        ? `skeleton/busy markers active (${busy})`
        : hasUnresolvedFacility
          ? 'transient facility fallback active (Loading facilities / Default Hub)'
          : hasInventoryLoading
            ? 'inventory loading message still visible'
            : '';

      return {
        heading,
        path: window.location.pathname,
        busyCount: busy,
        effectiveBusy,
        busyReason,
        isPageDenied,
        hasBlockingError,
        hasExplicitEmpty,
        hasDistinctiveContent,
        mainTextLen: mainText.length,
      };
    }, { prof: profile, expRoute: expectedRoute }).catch(() => ({
      heading: '',
      path: '',
      busyCount: 1,
      effectiveBusy: true,
      busyReason: 'page evaluation failed during load',
      isPageDenied: false,
      hasBlockingError: false,
      hasExplicitEmpty: false,
      hasDistinctiveContent: false,
      mainTextLen: 0,
    }));

    actualHeading = state.heading;
    currentPath = state.path;
    sawBusy = state.effectiveBusy;
    if (state.busyReason) lastBusyReason = state.busyReason;
    hasEmptyState = state.hasExplicitEmpty;

    // 1. Unexpected redirect to /login on protected route
    if (expectedRoute !== '/login' && expectedRoute.startsWith('/app') && currentPath === '/login') {
      return {
        matched: false,
        pageIdentityVerified: false,
        functionalReadinessPassed: false,
        classification: 'auth-redirect',
        actualHeading,
        currentPath,
        hasEmptyState: false,
        reasonDetail: 'Protected route redirected to /login.',
      };
    }

    // 2. Strict page-level permission denial
    if (state.isPageDenied && expectedRoute.startsWith('/app')) {
      return {
        matched: expectDenied,
        pageIdentityVerified: true,
        functionalReadinessPassed: expectDenied,
        classification: expectDenied ? 'expected-permission-denied' : 'unexpected-permission-denied',
        actualHeading,
        currentPath,
        hasEmptyState: false,
        reasonDetail: expectDenied ? 'Expected page-level access denial verified.' : 'Unexpected page-level access denial.',
      };
    }

    const pathMatches =
      allowedPaths.has(currentPath) || (expectedRoute.startsWith('/track/') && currentPath.startsWith('/track/'));
    const headingMatches = actualHeading.toLowerCase().includes(expectedHeading.toLowerCase());
    if (pathMatches && headingMatches) {
      identityMatched = true;
      if (state.hasBlockingError) {
        return {
          matched: false,
          pageIdentityVerified: true,
          functionalReadinessPassed: false,
          classification: 'api-failure',
          actualHeading,
          currentPath,
          hasEmptyState,
          reasonDetail: 'Blocking error boundary/message rendered inside main content.',
        };
      }
      if (!state.effectiveBusy && state.hasDistinctiveContent) {
        if (expectDenied) {
          return {
            matched: false,
            pageIdentityVerified: true,
            functionalReadinessPassed: false,
            classification: 'wrong-role',
            actualHeading,
            currentPath,
            hasEmptyState,
            reasonDetail: 'Security violation: restricted persona gained access to prohibited page.',
          };
        }
        await page.evaluate(() => new Promise((r) => requestAnimationFrame(() => requestAnimationFrame(r)))).catch(() => {});
        return {
          matched: true,
          pageIdentityVerified: true,
          functionalReadinessPassed: true,
          classification: state.hasExplicitEmpty ? 'valid-empty' : 'valid-populated',
          actualHeading,
          currentPath,
          hasEmptyState,
        };
      }
    }

    await page.waitForTimeout(200);
  }

  if (sawBusy) {
    return {
      matched: false,
      pageIdentityVerified: identityMatched,
      functionalReadinessPassed: false,
      classification: 'loading-timeout',
      actualHeading,
      currentPath,
      hasEmptyState,
      reasonDetail: lastBusyReason || 'Loading indicators remained active past timeout.',
    };
  }
  if (
    expectedRoute !== '/app/dashboard' &&
    expectedRoute !== '/app' &&
    actualHeading.toLowerCase().includes('operations dashboard & control tower')
  ) {
    return {
      matched: false,
      pageIdentityVerified: false,
      functionalReadinessPassed: false,
      classification: 'dashboard-fallback',
      actualHeading,
      currentPath,
      hasEmptyState,
      reasonDetail: 'Router fell back to DashboardPage instead of requested route.',
    };
  }
  return {
    matched: false,
    pageIdentityVerified: identityMatched,
    functionalReadinessPassed: false,
    classification: 'wrong-page',
    actualHeading,
    currentPath,
    hasEmptyState,
    reasonDetail: identityMatched
      ? 'Heading matched, but distinctive route-family content did not render.'
      : `Expected "${expectedHeading}" at "${expectedRoute}", got "${actualHeading}" at "${currentPath}".`,
  };
}
