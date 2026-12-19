import fs from 'node:fs';
import path from 'node:path';
import { RouteCaptureResult, RunCompatibilityMetadata, VisualFinding } from './types';

export const HARNESS_VERSION = '7.7.2-r3';

export interface StoreOptions {
  resume: boolean;
  retryFailed?: boolean;
}

/**
 * Incremental JSONL run store with:
 * - compatibility validation before resume
 * - explicit failed-retry policy that REPLACES obsolete findings for retried captures (P772-T03-B)
 * - evidence-file existence validation before treating a capture as complete
 * - duplicate-free consolidated capture & finding arrays
 */
export class VisualRunStore {
  private readonly capturesFile: string;
  private readonly findingsFile: string;
  private readonly metaFile: string;
  readonly completedKeys = new Set<string>();
  readonly captures: RouteCaptureResult[] = [];
  readonly findings: VisualFinding[] = [];
  private readonly retryFailed: boolean;

  constructor(private readonly outDir: string, private readonly meta: RunCompatibilityMetadata, opts: boolean | StoreOptions) {
    const resume = typeof opts === 'boolean' ? opts : opts.resume;
    this.retryFailed = typeof opts === 'boolean' ? false : Boolean(opts.retryFailed);

    fs.mkdirSync(outDir, { recursive: true });
    this.capturesFile = path.join(outDir, 'captures.jsonl');
    this.findingsFile = path.join(outDir, 'findings.jsonl');
    this.metaFile = path.join(outDir, 'run-meta.json');

    if (resume && fs.existsSync(this.metaFile)) {
      const existingMeta = JSON.parse(fs.readFileSync(this.metaFile, 'utf8')) as RunCompatibilityMetadata;
      const incompatible = this.findIncompatibility(existingMeta, meta);
      if (incompatible) {
        throw new Error(`Cannot resume incompatible run: ${incompatible}`);
      }
      this.loadExisting();
    } else {
      fs.writeFileSync(this.metaFile, JSON.stringify(meta, null, 2));
      if (fs.existsSync(this.capturesFile)) fs.unlinkSync(this.capturesFile);
      if (fs.existsSync(this.findingsFile)) fs.unlinkSync(this.findingsFile);
    }
  }

  private findIncompatibility(a: RunCompatibilityMetadata, b: RunCompatibilityMetadata): string | null {
    if (a.appSha !== b.appSha) return `appSha mismatch (${a.appSha} vs ${b.appSha})`;
    if (a.harnessVersion !== b.harnessVersion) return `harnessVersion mismatch (${a.harnessVersion} vs ${b.harnessVersion})`;
    if (a.browserVersion !== b.browserVersion) return `browserVersion mismatch (${a.browserVersion} vs ${b.browserVersion})`;
    if (a.os !== b.os) return `os mismatch (${a.os} vs ${b.os})`;
    if (a.viewportsHash !== b.viewportsHash) return `viewportsHash mismatch (${a.viewportsHash} vs ${b.viewportsHash})`;
    if (a.baselineVersion !== b.baselineVersion) return `baselineVersion mismatch (${a.baselineVersion} vs ${b.baselineVersion})`;
    if (a.testDataIdentity !== b.testDataIdentity) return `testDataIdentity mismatch (${a.testDataIdentity} vs ${b.testDataIdentity})`;
    return null;
  }

  private evidenceExists(item: RouteCaptureResult): boolean {
    if (item.screenshotPath) {
      const abs = path.join(this.outDir, item.screenshotPath);
      return fs.existsSync(abs) && fs.statSync(abs).size > 0;
    }
    if (item.recordingPath) {
      const abs = path.join(this.outDir, item.recordingPath);
      return fs.existsSync(abs) && fs.statSync(abs).size > 0;
    }
    return item.outcome === 'blocked' || item.outcome === 'skipped' || item.captureCompleted;
  }

  private findingMatchesCapture(f: VisualFinding, c: RouteCaptureResult): boolean {
    return f.persona === c.persona && f.routeId === c.routeId && f.viewport === c.viewport && f.state === c.state;
  }

  private loadExisting(): void {
    const byKey = new Map<string, RouteCaptureResult>();
    if (fs.existsSync(this.capturesFile)) {
      for (const line of fs.readFileSync(this.capturesFile, 'utf8').split(/\r?\n/)) {
        if (!line.trim()) continue;
        try {
          const item = JSON.parse(line) as RouteCaptureResult;
          if (!item.captureKey || !item.outcome) continue;
          byKey.set(item.captureKey, item);
        } catch {
          // Ignore truncated trailing line after hard crash
        }
      }
    }

    const retriedKeys = new Set<string>();
    for (const [k, item] of byKey.entries()) {
      this.captures.push(item);
      const validEvidence = this.evidenceExists(item);
      if (item.captureCompleted && validEvidence && !(this.retryFailed && item.outcome === 'failed')) {
        this.completedKeys.add(k);
      } else if (this.retryFailed && item.outcome === 'failed') {
        retriedKeys.add(k);
      }
    }

    const seenFindingIds = new Set<string>();
    if (fs.existsSync(this.findingsFile)) {
      for (const line of fs.readFileSync(this.findingsFile, 'utf8').split(/\r?\n/)) {
        if (!line.trim()) continue;
        try {
          const f = JSON.parse(line) as VisualFinding;
          if (!f.id || seenFindingIds.has(f.id)) continue;
          // Exclude obsolete findings belonging to captures queued for retry
          const staleForRetry = Array.from(retriedKeys).some((rk) => {
            const c = byKey.get(rk);
            return c ? this.findingMatchesCapture(f, c) : false;
          });
          if (staleForRetry) continue;
          seenFindingIds.add(f.id);
          this.findings.push(f);
        } catch {
          // Ignore truncated trailing line after hard crash
        }
      }
    }
  }

  recordCapture(capture: RouteCaptureResult, findings: VisualFinding[]): void {
    // Remove obsolete findings from any prior attempt of this exact captureKey (P772-T03-B)
    for (let i = this.findings.length - 1; i >= 0; i--) {
      if (this.findingMatchesCapture(this.findings[i], capture)) {
        this.findings.splice(i, 1);
      }
    }

    const existingIdx = this.captures.findIndex((c) => c.captureKey === capture.captureKey);
    if (existingIdx >= 0) {
      this.captures[existingIdx] = capture;
    } else {
      this.captures.push(capture);
    }

    if (capture.captureCompleted && this.evidenceExists(capture) && !(this.retryFailed && capture.outcome === 'failed')) {
      this.completedKeys.add(capture.captureKey);
    } else {
      this.completedKeys.delete(capture.captureKey);
    }

    for (const f of findings) {
      if (!this.findings.some((ef) => ef.id === f.id)) {
        this.findings.push(f);
      }
    }

    // Rewrite JSONL atomically on retry/replacement; append fast path for fresh keys
    if (existingIdx >= 0) {
      this.flushConsolidated();
    } else {
      fs.appendFileSync(this.capturesFile, JSON.stringify(capture) + '\n');
      for (const f of findings) {
        fs.appendFileSync(this.findingsFile, JSON.stringify(f) + '\n');
      }
    }
  }

  flushConsolidated(): void {
    const capTmp = `${this.capturesFile}.tmp`;
    const findTmp = `${this.findingsFile}.tmp`;
    fs.writeFileSync(capTmp, this.captures.map((c) => JSON.stringify(c)).join('\n') + (this.captures.length ? '\n' : ''));
    fs.writeFileSync(findTmp, this.findings.map((f) => JSON.stringify(f)).join('\n') + (this.findings.length ? '\n' : ''));
    fs.renameSync(capTmp, this.capturesFile);
    fs.renameSync(findTmp, this.findingsFile);
  }

  hasCompleted(captureKey: string): boolean {
    return this.completedKeys.has(captureKey);
  }
}
