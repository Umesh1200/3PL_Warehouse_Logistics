import { Page } from '@playwright/test';

export interface PageIdentityResult {
  matched: boolean;
  reason?: 'matched' | 'login-redirect' | 'dashboard-fallback' | 'permission-denied' | 'heading-mismatch';
  actualHeading: string;
  currentPath: string;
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

/**
 * Waits for fonts, loading indicators, and layout stability with bounded timeout.
 * Never relies solely on fixed delays or networkidle.
 */
export async function waitForDeterministicReady(
  page: Page,
  expectedRoute: string,
  expectedHeading: string,
  timeoutMs = 15000,
): Promise<PageIdentityResult> {
  const deadline = Date.now() + timeoutMs;

  // 1. Wait for DOM & document.fonts.ready
  await page.waitForLoadState('domcontentloaded', { timeout: Math.min(timeoutMs, 10000) }).catch(() => {});
  await page.evaluate(() => (document as any).fonts?.ready).catch(() => {});

  // 2. Poll until expected heading appears OR known fallback/redirect settles
  let actualHeading = '';
  let currentPath = '';
  while (Date.now() < deadline) {
    const state = await page.evaluate(() => {
      const h = document.querySelector('h1, h2');
      const busy = document.querySelectorAll('[aria-busy="true"], .skeleton, .loading-spinner, [data-loading="true"]').length;
      const bodyText = (document.body.innerText || '').trim();
      return {
        heading: h ? (h.textContent || '').trim() : '',
        path: window.location.pathname,
        busyCount: busy,
        isDenied: /403 forbidden|access denied|do not have permission|not authorized/i.test(bodyText),
      };
    }).catch(() => ({ heading: '', path: '', busyCount: 1, isDenied: false }));

    actualHeading = state.heading;
    currentPath = state.path;

    // Explicit login redirect check (protected route redirected to /login)
    if (expectedRoute !== '/login' && expectedRoute.startsWith('/app') && currentPath === '/login') {
      return { matched: false, reason: 'login-redirect', actualHeading, currentPath };
    }

    // Explicit permission-denied screen check (must NOT count as authorized business capture)
    if (state.isDenied && expectedRoute.startsWith('/app')) {
      return { matched: false, reason: 'permission-denied', actualHeading, currentPath };
    }

    const headingMatches = actualHeading.toLowerCase().includes(expectedHeading.toLowerCase());
    if (headingMatches && state.busyCount === 0) {
      // Allow 2 animation frames for layout to settle
      await page.evaluate(() => new Promise((r) => requestAnimationFrame(() => requestAnimationFrame(r)))).catch(() => {});
      return { matched: true, reason: 'matched', actualHeading, currentPath };
    }

    await page.waitForTimeout(250);
  }

  // Classify final mismatch reason
  if (
    expectedRoute !== '/app/dashboard' &&
    expectedRoute !== '/app' &&
    actualHeading.toLowerCase().includes('operations dashboard & control tower')
  ) {
    return { matched: false, reason: 'dashboard-fallback', actualHeading, currentPath };
  }

  return { matched: false, reason: 'heading-mismatch', actualHeading, currentPath };
}
