import { Page } from '@playwright/test';
import { CaptureClassification } from './types';

export interface PageIdentityResult {
  matched: boolean;
  classification: CaptureClassification;
  actualHeading: string;
  currentPath: string;
  hasEmptyState: boolean;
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

export interface ReadinessContract {
  expectedRoute: string;
  expectedHeading: string;
  expectPermissionDenied?: boolean;
  approvedAliases?: string[];
  timeoutMs?: number;
}

/**
 * Authoritative deterministic page-readiness contract (P772-F01).
 * Verifies canonical pathname (or approved alias), expected heading,
 * non-busy settlement, absence of unintended /login redirect,
 * absence of DashboardPage fallback, and explicit permission-denial classification.
 */
export async function waitForDeterministicReady(
  page: Page,
  expectedRoute: string,
  expectedHeading: string,
  timeoutMs = 15000,
  contract?: Partial<ReadinessContract>,
): Promise<PageIdentityResult> {
  const expectDenied = Boolean(contract?.expectPermissionDenied);
  const allowedPaths = new Set([expectedRoute.split('?')[0], ...(contract?.approvedAliases || [])]);
  const deadline = Date.now() + timeoutMs;

  await page.waitForLoadState('domcontentloaded', { timeout: Math.min(timeoutMs, 10000) }).catch(() => {});
  await page.evaluate(() => (document as any).fonts?.ready).catch(() => {});

  let actualHeading = '';
  let currentPath = '';
  let sawBusy = false;
  let hasEmptyState = false;

  while (Date.now() < deadline) {
    const state = await page.evaluate(() => {
      const h = document.querySelector('h1, h2');
      const busy = document.querySelectorAll('[aria-busy="true"], .skeleton, .loading-spinner, [data-loading="true"]').length;
      const bodyText = (document.body.innerText || '').trim();
      const isDenied = /403 forbidden|access denied|do not have permission|not authorized|restricted/i.test(bodyText)
        && !/operations dashboard & control tower/i.test((h?.textContent || '').trim());
      const hasExplicitEmpty = /no (active |priced |integration |matching )?(inventory|records|data|connections|results)|unavailable|select a client above/i.test(bodyText);
      const hasMainContent = bodyText.length > 60;
      return {
        heading: h ? (h.textContent || '').trim() : '',
        path: window.location.pathname,
        busyCount: busy,
        isDenied,
        hasExplicitEmpty,
        hasMainContent,
      };
    }).catch(() => ({ heading: '', path: '', busyCount: 1, isDenied: false, hasExplicitEmpty: false, hasMainContent: false }));

    actualHeading = state.heading;
    currentPath = state.path;
    sawBusy = state.busyCount > 0;
    hasEmptyState = state.hasExplicitEmpty;

    // 1. Unexpected redirect to /login on protected route
    if (expectedRoute !== '/login' && expectedRoute.startsWith('/app') && currentPath === '/login') {
      return { matched: false, classification: 'auth-redirect', actualHeading, currentPath, hasEmptyState: false };
    }

    // 2. Explicit permission-denied screen
    if (state.isDenied && expectedRoute.startsWith('/app')) {
      return {
        matched: expectDenied,
        classification: expectDenied ? 'expected-permission-denied' : 'unexpected-permission-denied',
        actualHeading,
        currentPath,
        hasEmptyState: false,
      };
    }

    // 3. Authorized route identity check (pathname + heading + content + settled)
    const pathMatches = allowedPaths.has(currentPath) || (expectedRoute.startsWith('/track/') && currentPath.startsWith('/track/'));
    const headingMatches = actualHeading.toLowerCase().includes(expectedHeading.toLowerCase());
    if (pathMatches && headingMatches && state.busyCount === 0 && state.hasMainContent) {
      if (expectDenied) {
        // Security failure: restricted persona gained access to prohibited page
        return { matched: false, classification: 'wrong-role', actualHeading, currentPath, hasEmptyState };
      }
      await page.evaluate(() => new Promise((r) => requestAnimationFrame(() => requestAnimationFrame(r)))).catch(() => {});
      return {
        matched: true,
        classification: state.hasExplicitEmpty ? 'valid-empty' : 'valid-populated',
        actualHeading,
        currentPath,
        hasEmptyState,
      };
    }

    await page.waitForTimeout(200);
  }

  // Final deterministic failure classification
  if (sawBusy) {
    return { matched: false, classification: 'loading-timeout', actualHeading, currentPath, hasEmptyState };
  }
  if (
    expectedRoute !== '/app/dashboard' &&
    expectedRoute !== '/app' &&
    actualHeading.toLowerCase().includes('operations dashboard & control tower')
  ) {
    return { matched: false, classification: 'dashboard-fallback', actualHeading, currentPath, hasEmptyState };
  }
  return { matched: false, classification: 'wrong-page', actualHeading, currentPath, hasEmptyState };
}
