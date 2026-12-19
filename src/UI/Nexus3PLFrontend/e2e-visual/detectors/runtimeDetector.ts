import { Page, Response, Request } from '@playwright/test';
import { VisualFinding } from '../helpers/types';
import { sanitizeText, sanitizeUrl, stableShortHash } from '../helpers/sanitize';

export interface RuntimeCollectorOptions {
  allow404?: boolean;
  allow403?: boolean;
}

interface TrackedRequest {
  id: number;
  epoch: number;
  method: string;
  canonicalEndpoint: string;
  facilityKey: string;
  clientKey: string;
  filterHash: string;
  startedAt: number;
  finishedAt?: number;
  status?: number;
  aborted?: boolean;
  abortReason?: string;
}

export interface RuntimeCollector {
  reset(routeId: string, route: string, persona: string, viewport: string, state: string, opts?: RuntimeCollectorOptions): void;
  markNavigationComplete(destinationReady: boolean): void;
  collectFindings(): VisualFinding[];
  dispose(): void;
}

/**
 * Extracts non-sensitive correlation scope keys (hashes only — zero raw IDs/params persisted).
 * Normalizes repeated query parameters and sorts name=value pairs deterministically (P772-R04).
 */
function extractCorrelation(req: Request): { endpoint: string; facilityKey: string; clientKey: string; filterHash: string } {
  const endpoint = sanitizeUrl(req.url());
  const headers = req.headers();
  const facHdr = headers['x-facility-id'] || '';
  const tenantHdr = headers['x-tenant-id'] || headers['x-client-id'] || '';
  let queryFac = '';
  let queryClient = '';
  let normalizedFilter = '';
  try {
    const u = new URL(req.url());
    queryFac = u.searchParams.get('facilityId') || '';
    queryClient = u.searchParams.get('clientId') || '';
    // Normalized sorted name=value pairs including repeated params (hashed so values never leak)
    const pairs: string[] = [];
    for (const [k, v] of u.searchParams.entries()) {
      const kl = k.toLowerCase();
      if (kl === 'facilityid' || kl === 'clientid') continue;
      pairs.push(`${kl}=${v}`);
    }
    pairs.sort();
    normalizedFilter = pairs.join('&');
  } catch {
    // ignore malformed URL
  }
  return {
    endpoint,
    facilityKey: facHdr || queryFac ? stableShortHash(facHdr || queryFac) : 'none',
    clientKey: tenantHdr || queryClient ? stableShortHash(tenantHdr || queryClient) : 'none',
    filterHash: normalizedFilter ? stableShortHash(normalizedFilter) : 'none',
  };
}

/**
 * Request-correlated runtime & network collector (P772-R04).
 * - Requires SAME method + endpoint + facility + client + normalized filterHash
 *   for a later 2xx replacement to explain an earlier aborted request.
 * - Requires destinationReady === true before accepting a replacement as resolved.
 * - Prevents late responses from previous route epochs leaking into the next route.
 * - Sanitizes all URLs, console text, and exception messages.
 */
export function attachRuntimeCollector(page: Page): RuntimeCollector {
  let ctx = { routeId: '', route: '', persona: '', viewport: '', state: '' };
  let opts: RuntimeCollectorOptions = {};
  let epoch = 0;
  let seq = 0;
  let pageErrors: string[] = [];
  let consoleErrors: string[] = [];
  let requests: TrackedRequest[] = [];
  let reqMap = new WeakMap<Request, TrackedRequest>();
  let destinationReady = false;

  const onPageError = (err: Error) => {
    pageErrors.push(sanitizeText(err.message || String(err), 240));
  };

  const onConsole = (msg: any) => {
    if (msg.type() === 'error') {
      const txt = sanitizeText(msg.text() || '', 240);
      if (opts.allow404 && /404 \(Not Found\)/i.test(txt)) return;
      if (opts.allow403 && /403 \(Forbidden\)/i.test(txt)) return;
      consoleErrors.push(txt);
    }
  };

  const onRequest = (req: Request) => {
    if (!req.url().includes('/api/') && !/fonts\.googleapis|fonts\.gstatic|\.woff2?/.test(req.url())) return;
    const corr = extractCorrelation(req);
    const tracked: TrackedRequest = {
      id: ++seq,
      epoch,
      method: req.method(),
      canonicalEndpoint: corr.endpoint,
      facilityKey: corr.facilityKey,
      clientKey: corr.clientKey,
      filterHash: corr.filterHash,
      startedAt: Date.now(),
    };
    reqMap.set(req, tracked);
    requests.push(tracked);
  };

  const onResponse = (resp: Response) => {
    const req = resp.request();
    const tracked = reqMap.get(req);
    if (!tracked || tracked.epoch !== epoch) return; // fence late responses from prior epochs
    tracked.status = resp.status();
    tracked.finishedAt = Date.now();
  };

  const onRequestFailed = (req: Request) => {
    const tracked = reqMap.get(req);
    if (!tracked || tracked.epoch !== epoch) return; // fence late failures from prior epochs
    tracked.finishedAt = Date.now();
    const reason = req.failure()?.errorText || 'unknown';
    if (/ERR_ABORTED/i.test(reason)) {
      tracked.aborted = true;
      tracked.abortReason = reason;
    } else {
      tracked.status = 0;
    }
  };

  page.on('pageerror', onPageError);
  page.on('console', onConsole);
  page.on('request', onRequest);
  page.on('response', onResponse);
  page.on('requestfailed', onRequestFailed);

  return {
    reset(routeId, route, persona, viewport, state, nextOpts) {
      epoch += 1;
      ctx = { routeId, route, persona, viewport, state };
      opts = nextOpts || {};
      pageErrors = [];
      consoleErrors = [];
      requests = [];
      destinationReady = false;
    },

    markNavigationComplete(ready: boolean) {
      destinationReady = ready;
    },

    collectFindings(): VisualFinding[] {
      const findings: VisualFinding[] = [];
      const prefix = `${ctx.persona}-${ctx.routeId}-${ctx.viewport}-${ctx.state}`;
      let n = 1;

      for (const msg of pageErrors) {
        findings.push({
          id: `RT-${prefix}-${n++}`,
          severity: 'P1',
          status: 'confirmed-defect',
          category: 'runtime',
          ...ctx,
          description: `Uncaught page error: ${msg}`,
        });
      }

      for (const msg of consoleErrors) {
        findings.push({
          id: `CON-${prefix}-${n++}`,
          severity: 'P2',
          status: 'review-candidate',
          category: 'runtime',
          ...ctx,
          description: `Console error: ${msg}`,
        });
      }

      const counts = new Map<string, number>();
      for (const r of requests) {
        if (r.epoch !== epoch) continue;
        const scopeKey = `${r.method} ${r.canonicalEndpoint} [fac:${r.facilityKey},cli:${r.clientKey},flt:${r.filterHash}]`;
        counts.set(scopeKey, (counts.get(scopeKey) || 0) + 1);

        if (typeof r.status === 'number' && (r.status === 0 || r.status >= 400)) {
          if (opts.allow404 && r.status === 404) continue;
          if (opts.allow403 && r.status === 403) continue;
          findings.push({
            id: `NET-${prefix}-${n++}`,
            severity: r.status >= 500 || r.status === 0 ? 'P1' : 'P2',
            status: 'confirmed-defect',
            category: 'network',
            ...ctx,
            correlationKey: stableShortHash(scopeKey),
            description: `Failed request (${r.status || 'NETWORK_ERR'}): ${scopeKey}`,
          });
          continue;
        }

        // Strict cancellation correlation (P772-R04):
        // Expected ONLY when destinationReady is true AND a LATER request (id > r.id)
        // with identical method + endpoint + facility + client + normalized filterHash returned 2xx.
        if (r.aborted) {
          const hasValidReplacement =
            destinationReady &&
            requests.some(
              (other) =>
                other.epoch === r.epoch &&
                other.id > r.id &&
                other.method === r.method &&
                other.canonicalEndpoint === r.canonicalEndpoint &&
                other.facilityKey === r.facilityKey &&
                other.clientKey === r.clientKey &&
                other.filterHash === r.filterHash &&
                typeof other.status === 'number' &&
                other.status >= 200 &&
                other.status < 300,
            );
          if (!hasValidReplacement) {
            findings.push({
              id: `ABORT-${prefix}-${n++}`,
              severity: 'P3',
              status: 'review-candidate',
              category: 'network',
              ...ctx,
              correlationKey: stableShortHash(scopeKey),
              description: `Unresolved aborted request (no later 2xx exact-scope replacement${destinationReady ? ', destination ready' : ', destination not ready'}): ${scopeKey}`,
            });
          }
        }
      }

      for (const [key, count] of counts.entries()) {
        if (count > 10) {
          findings.push({
            id: `LOOP-${prefix}-${n++}`,
            severity: 'P2',
            status: 'review-candidate',
            category: 'network',
            ...ctx,
            correlationKey: stableShortHash(key),
            description: `Repeated API request loop candidate: ${count}× ${key} during single page load.`,
          });
        }
      }

      return findings;
    },

    dispose() {
      page.off('pageerror', onPageError);
      page.off('console', onConsole);
      page.off('request', onRequest);
      page.off('response', onResponse);
      page.off('requestfailed', onRequestFailed);
    },
  };
}
