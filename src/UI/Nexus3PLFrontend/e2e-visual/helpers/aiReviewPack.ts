import fs from 'node:fs';
import path from 'node:path';
import { RouteCaptureResult, VisualFinding, VisualQaSummary } from './types';

export interface GroupedIssue {
  groupKey: string;
  ruleOrCategory: string;
  severity: string;
  affectedRoutesCount: number;
  affectedRoutes: string[];
  sampleDescription: string;
  sampleSelector?: string;
}

/**
 * Generates a quota-efficient AI visual review handoff pack compatible with
 * Impeccable (/impeccable critique, /impeccable audit) — zero external API calls.
 * Groups repeated shared-component findings under one root cause.
 */
export function writeAiReviewPack(
  outDir: string,
  summary: VisualQaSummary,
  captures: RouteCaptureResult[],
  findings: VisualFinding[],
): void {
  const aiDir = path.join(outDir, 'ai-review');
  fs.mkdirSync(aiDir, { recursive: true });

  // Group identical root causes across routes/viewports to minimize AI quota
  const groupsMap = new Map<string, GroupedIssue>();
  for (const f of findings) {
    const key = `${f.category}|${f.ruleId || f.description.replace(/\d+/g, 'N').slice(0, 80)}`;
    const existing = groupsMap.get(key);
    if (existing) {
      if (!existing.affectedRoutes.includes(f.route)) {
        existing.affectedRoutes.push(f.route);
        existing.affectedRoutesCount = existing.affectedRoutes.length;
      }
    } else {
      groupsMap.set(key, {
        groupKey: key,
        ruleOrCategory: f.ruleId ? `${f.category}:${f.ruleId}` : f.category,
        severity: f.severity,
        affectedRoutesCount: 1,
        affectedRoutes: [f.route],
        sampleDescription: f.description,
        sampleSelector: f.selector,
      });
    }
  }

  const groupedIssues = Array.from(groupsMap.values()).sort(
    (a, b) => a.severity.localeCompare(b.severity) || b.affectedRoutesCount - a.affectedRoutesCount,
  );

  // Pick representative screenshots (failed or flagged first, deduplicated by route at standard + mobile)
  const priorityScreenshots = captures
    .filter((c) => c.screenshotPath && (c.findingsCount > 0 || c.viewport === 'desktop-standard' || c.viewport === 'mobile-standard'))
    .slice(0, 24)
    .map((c) => ({
      route: c.route,
      persona: c.persona,
      viewport: c.viewport,
      outcome: c.outcome,
      findingsCount: c.findingsCount,
      screenshot: c.screenshotPath,
    }));

  fs.writeFileSync(
    path.join(aiDir, 'manifest.json'),
    JSON.stringify({ summary, groupedIssues, priorityScreenshots }, null, 2),
  );

  const promptMd = `# Nexus3PL AI-Assisted Visual Review Handoff

- **Run ID:** \`${summary.runId}\`
- **App SHA:** \`${summary.appSha}\`
- **Environment:** ${summary.environment} (synthetic data only; do not transmit externally without authorization)
- **Baseline Status:** \`${summary.baselineStatus}\` (existing screenshots are **discovery evidence**, NOT approved golden baselines)
- **Coverage:** ${summary.routesTested}/${summary.totalManifestRoutes} routes, ${summary.viewportsTested} viewports, ${summary.screenshotsCaptured} screenshots

## Automated Findings Grouped by Root Cause (${groupedIssues.length} unique groups from ${findings.length} raw findings)

${groupedIssues
  .slice(0, 20)
  .map(
    (g, i) =>
      `${i + 1}. **[${g.severity}] ${g.ruleOrCategory}** (${g.affectedRoutesCount} route${g.affectedRoutesCount === 1 ? '' : 's'}): ${g.sampleDescription}${g.sampleSelector ? ` (\`${g.sampleSelector}\`)` : ''}`,
  )
  .join('\n') || '_No automated findings recorded._'}

## Structured Reviewer Checklist (Use with \`/impeccable critique\` or \`/impeccable audit\`)

Evaluate only the representative screenshots in \`priorityScreenshots\` above across all 10 dimensions:
1. Enterprise visual quality (restrained palette vs. generic purple/indigo SaaS look).
2. Typography & information hierarchy (sentence case vs. unnecessary uppercase, \`tabular-nums\`).
3. Responsive layout quality (desktop 1920/1440/1366, tablet 1024/768, mobile/handheld 390/360).
4. Component consistency (tabs, buttons, badges, inputs, modals).
5. Data-table usability (density, sticky headers, horizontal table scroll vs. page overflow).
6. Form usability (native dropdowns, validation clarity, Save/Cancel consistency).
7. Warehouse operational efficiency (clicks, scanability, touch targets).
8. Dashboard & analytics presentation (oversized banners, empty/unavailable honesty, chart clarity).
9. Accessibility observations (contrast, focus visibility, keyboard order, accessible names).
10. Generic AI-generated visual anti-patterns (decorative clutter, repetitive card grids, heavy shadows/radii).

> Distinguish **confirmed functional defects** from **subjective design preferences**, and cite exact screenshot filenames.
`;

  fs.writeFileSync(path.join(aiDir, 'prompt.md'), promptMd);
}
