import { Page, Response, Request } from '@playwright/test';
import { VisualFinding } from '../helpers/types';

export interface RuntimeCollectorOptions {
  allow404?: boolean;
  allow403?: boolean;
}

export interface RuntimeCollector {
  reset(routeId: string, route: string, persona: string, viewport: string, state: string, opts?: RuntimeCollectorOptions): void;
  collectFindings(): VisualFinding[];
  dispose(): void;
}

/** Sanitize URLs so tokens, query secrets, or emails are never persisted in reports. */
function sanitizeUrl(raw: string): string {
  try {
    const u = new URL(raw);
    return `${u.origin}${u.pathname}`;
  } catch {
    return raw.split('?')[0].slice(0, 120);
  }
}

export function attachRuntimeCollector(page: Page): RuntimeCollector {
  let ctx = { routeId: '', route: '', persona: '', viewport: '', state: '' };
  let opts: RuntimeCollectorOptions = {};
  let pageErrors: string[] = [];
  let consoleErrors: string[] = [];
  let apiFailures: Array<{ status: number; url: string; method: string }> = [];
  let abortedRequests: Array<{ url: string; method: string; reason: string }> = [];
  let succeededUrls = new Set<string>();
  let requestCounts = new Map<string, number>();

  const onPageError = (err: Error) => {
    pageErrors.push((err.message || String(err)).slice(0, 240));
  };

  const onConsole = (msg: any) => {
    if (msg.type() === 'error') {
      const txt = String(msg.text() || '').slice(0, 240);
      // Skip duplicate browser noise for intentionally allowed 403/404 network logs
      if (opts.allow404 && /404 \(Not Found\)/i.test(txt)) return;
      if (opts.allow403 && /403 \(Forbidden\)/i.test(txt)) return;
      consoleErrors.push(txt);
    }
  };

  const onResponse = (resp: Response) => {
    const url = sanitizeUrl(resp.url());
    const status = resp.status();
    if (resp.url().includes('/api/')) {
      if (status >= 200 && status < 300) {
        succeededUrls.add(url);
      } else if (status >= 400) {
        if (opts.allow404 && status === 404) return;
        if (opts.allow403 && status === 403) return;
        apiFailures.push({ status, url, method: resp.request().method() });
      }
      const key = `${resp.request().method()} ${url}`;
      requestCounts.set(key, (requestCounts.get(key) || 0) + 1);
    } else if (status >= 400 && /fonts\.googleapis|fonts\.gstatic|\.woff2?|\.css|\.js/.test(url)) {
      apiFailures.push({ status, url, method: 'GET' });
    }
  };

  const onRequestFailed = (req: Request) => {
    if (!req.url().includes('/api/')) return;
    const reason = req.failure()?.errorText || 'unknown';
    const url = sanitizeUrl(req.url());
    if (/ERR_ABORTED/i.test(reason)) {
      abortedRequests.push({ url, method: req.method(), reason });
    } else {
      apiFailures.push({ status: 0, url, method: req.method() });
    }
  };

  page.on('pageerror', onPageError);
  page.on('console', onConsole);
  page.on('response', onResponse);
  page.on('requestfailed', onRequestFailed);

  return {
    reset(routeId, route, persona, viewport, state, nextOpts) {
      ctx = { routeId, route, persona, viewport, state };
      opts = nextOpts || {};
      pageErrors = [];
      consoleErrors = [];
      apiFailures = [];
      abortedRequests = [];
      succeededUrls = new Set();
      requestCounts = new Map();
    },

    collectFindings(): VisualFinding[] {
      const findings: VisualFinding[] = [];
      let n = 1;

      for (const msg of pageErrors) {
        findings.push({
          id: `RT-${ctx.routeId}-${ctx.viewport}-${n++}`,
          severity: 'P1',
          status: 'confirmed-defect',
          category: 'runtime',
          ...ctx,
          description: `Uncaught page error: ${msg}`,
        });
      }

      for (const msg of consoleErrors) {
        findings.push({
          id: `CON-${ctx.routeId}-${ctx.viewport}-${n++}`,
          severity: 'P2',
          status: 'review-candidate',
          category: 'runtime',
          ...ctx,
          description: `Console error: ${msg}`,
        });
      }

      for (const fail of apiFailures) {
        findings.push({
          id: `NET-${ctx.routeId}-${ctx.viewport}-${n++}`,
          severity: fail.status >= 500 || fail.status === 0 ? 'P1' : 'P2',
          status: 'confirmed-defect',
          category: 'network',
          ...ctx,
          description: `Failed request (${fail.status || 'NETWORK_ERR'}): ${fail.method} ${fail.url}`,
        });
      }

      // Only flag aborted requests if NO replacement request to the same URL succeeded
      for (const ab of abortedRequests) {
        if (!succeededUrls.has(ab.url)) {
          findings.push({
            id: `ABORT-${ctx.routeId}-${ctx.viewport}-${n++}`,
            severity: 'P3',
            status: 'review-candidate',
            category: 'network',
            ...ctx,
            description: `Aborted API request without matching 2xx replacement: ${ab.method} ${ab.url} (${ab.reason}).`,
          });
        }
      }

      // Detect suspicious repeated request loops (> 10 calls to same endpoint on single load)
      for (const [key, count] of requestCounts.entries()) {
        if (count > 10) {
          findings.push({
            id: `LOOP-${ctx.routeId}-${ctx.viewport}-${n++}`,
            severity: 'P2',
            status: 'review-candidate',
            category: 'network',
            ...ctx,
            description: `Repeated API request loop candidate: ${count}× ${key} during single page load.`,
          });
        }
      }

      return findings;
    },

    dispose() {
      page.off('pageerror', onPageError);
      page.off('console', onConsole);
      page.off('response', onResponse);
      page.off('requestfailed', onRequestFailed);
    },
  };
}
