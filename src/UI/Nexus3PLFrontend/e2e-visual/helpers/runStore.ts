import fs from 'node:fs';
import path from 'node:path';
import { RouteCaptureResult, RunCompatibilityMetadata, VisualFinding } from './types';

export const HARNESS_VERSION = '7.7.2-r1';

/**
 * Incremental JSONL run store enabling failure isolation, safe interruption recovery,
 * and compatibility-checked resume (P772-F02).
 */
export class VisualRunStore {
  private readonly capturesFile: string;
  private readonly findingsFile: string;
  private readonly metaFile: string;
  readonly completedKeys = new Set<string>();
  readonly captures: RouteCaptureResult[] = [];
  readonly findings: VisualFinding[] = [];

  constructor(private readonly outDir: string, private readonly meta: RunCompatibilityMetadata, resume: boolean) {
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
    return null;
  }

  private loadExisting(): void {
    if (fs.existsSync(this.capturesFile)) {
      for (const line of fs.readFileSync(this.capturesFile, 'utf8').split(/\r?\n/)) {
        if (!line.trim()) continue;
        try {
          const item = JSON.parse(line) as RouteCaptureResult;
          this.captures.push(item);
          this.completedKeys.add(item.captureKey);
        } catch {
          // Ignore truncated trailing line after hard crash
        }
      }
    }
    if (fs.existsSync(this.findingsFile)) {
      for (const line of fs.readFileSync(this.findingsFile, 'utf8').split(/\r?\n/)) {
        if (!line.trim()) continue;
        try {
          this.findings.push(JSON.parse(line) as VisualFinding);
        } catch {
          // Ignore truncated trailing line after hard crash
        }
      }
    }
  }

  recordCapture(capture: RouteCaptureResult, findings: VisualFinding[]): void {
    this.captures.push(capture);
    this.completedKeys.add(capture.captureKey);
    fs.appendFileSync(this.capturesFile, JSON.stringify(capture) + '\n');
    for (const f of findings) {
      this.findings.push(f);
      fs.appendFileSync(this.findingsFile, JSON.stringify(f) + '\n');
    }
  }

  hasCompleted(captureKey: string): boolean {
    return this.completedKeys.has(captureKey);
  }
}
