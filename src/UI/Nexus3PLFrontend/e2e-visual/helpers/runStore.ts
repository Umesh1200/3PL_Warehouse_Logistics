import fs from 'node:fs';
import path from 'node:path';
import { RouteCaptureResult, RunCompatibilityMetadata, VisualFinding } from './types';

export const HARNESS_VERSION = '7.7.2-r2';

export interface StoreOptions {
  resume: boolean;
  retryFailed?: boolean;
}

/**
 * Incremental JSONL run store with failure isolation, explicit failed-retry policy,
 * compatibility validation, and deduplication across resumes (P772-R02).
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

  private loadExisting(): void {
    const byKey = new Map<string, RouteCaptureResult>();
    if (fs.existsSync(this.capturesFile)) {
      for (const line of fs.readFileSync(this.capturesFile, 'utf8').split(/\r?\n/)) {
        if (!line.trim()) continue;
        try {
          const item = JSON.parse(line) as RouteCaptureResult;
          // Ignore incomplete/corrupt capture rows lacking required captureKey or outcome
          if (!item.captureKey || !item.outcome) continue;
          // Latest record wins if a failed capture was retried
          byKey.set(item.captureKey, item);
        } catch {
          // Ignore truncated trailing line after hard crash
        }
      }
    }
    for (const [k, item] of byKey.entries()) {
      this.captures.push(item);
      if (item.captureCompleted && !(this.retryFailed && item.outcome === 'failed')) {
        this.completedKeys.add(k);
      }
    }

    const seenFindingIds = new Set<string>();
    if (fs.existsSync(this.findingsFile)) {
      for (const line of fs.readFileSync(this.findingsFile, 'utf8').split(/\r?\n/)) {
        if (!line.trim()) continue;
        try {
          const f = JSON.parse(line) as VisualFinding;
          if (!f.id || seenFindingIds.has(f.id)) continue;
          seenFindingIds.add(f.id);
          this.findings.push(f);
        } catch {
          // Ignore truncated trailing line after hard crash
        }
      }
    }
  }

  recordCapture(capture: RouteCaptureResult, findings: VisualFinding[]): void {
    // Replace existing record with same captureKey (no duplicates on retry/resume)
    const existingIdx = this.captures.findIndex((c) => c.captureKey === capture.captureKey);
    if (existingIdx >= 0) {
      this.captures[existingIdx] = capture;
    } else {
      this.captures.push(capture);
    }
    if (capture.captureCompleted && !(this.retryFailed && capture.outcome === 'failed')) {
      this.completedKeys.add(capture.captureKey);
    }
    fs.appendFileSync(this.capturesFile, JSON.stringify(capture) + '\n');
    for (const f of findings) {
      if (!this.findings.some((ef) => ef.id === f.id)) {
        this.findings.push(f);
        fs.appendFileSync(this.findingsFile, JSON.stringify(f) + '\n');
      }
    }
  }

  hasCompleted(captureKey: string): boolean {
    return this.completedKeys.has(captureKey);
  }
}
