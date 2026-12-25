import fs from 'node:fs';
import path from 'node:path';
import { RouteCaptureResult, VisualFinding, VisualQaSummary } from './types';
import { sanitizeText } from './sanitize';

export interface GroupedIssue {
  groupKey: string;
  ruleOrCategory: string;
  severity: string;
  occurrencesCount: number;
  affectedRoutesCount: number;
  affectedRoutes: string[];
  sampleDescription: string;
  sampleSelector?: string;
}

/**
 * Generates a quota-efficient, sanitized AI visual review handoff pack compatible
 * with Impeccable (/impeccable critique, /impeccable audit). Zero external API calls.
 */
export function writeAiReviewPack(
  outDir: string,
  summary: VisualQaSummary,
  captures: RouteCaptureResult[],
  findings: VisualFinding[],
): { groupedIssues: GroupedIssue[] } {
  const aiDir = path.join(outDir, 'ai-review');
  fs.mkdirSync(aiDir, { recursive: true });

  const groupsMap = new Map<string, GroupedIssue>();
  for (const f of findings) {
    const key = `${f.category}|${f.ruleId || sanitizeText(f.description, 80).replace(/\d+/g, 'N')}`;
    const existing = groupsMap.get(key);
    if (existing) {
      existing.occurrencesCount += 1;
      if (!existing.affectedRoutes.includes(f.route)) {
        existing.affectedRoutes.push(f.route);
        existing.affectedRoutesCount = existing.affectedRoutes.length;
      }
    } else {
      groupsMap.set(key, {
        groupKey: key,
        ruleOrCategory: f.ruleId ? `${f.category}:${f.ruleId}` : f.category,
        severity: f.severity,
        occurrencesCount: 1,
        affectedRoutesCount: 1,
        affectedRoutes: [f.route],
        sampleDescription: sanitizeText(f.description, 260),
        sampleSelector: f.selector ? sanitizeText(f.selector, 160) : undefined,
      });
    }
  }

  const groupedIssues = Array.from(groupsMap.values()).sort(
    (a, b) => a.severity.localeCompare(b.severity) || b.affectedRoutesCount - a.affectedRoutesCount,
  );

  const priorityScreenshots = captures
    .filter((c) => c.screenshotPath && (c.findingsCount > 0 || c.viewport === 'desktop-standard' || c.viewport === 'mobile-standard'))
    .slice(0, 24)
    .map((c) => ({
      route: c.route,
      persona: c.persona,
      viewport: c.viewport,
      classification: c.classification,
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
- **Baseline Status:** \`${summary.baselineStatus}\` (discovery evidence only — NOT approved baselines)
- **Selected Scope Coverage:** ${summary.selectedScopeCoveragePercent}% (${summary.routesTested}/${summary.selectedRoutesCount} selected; global manifest ${summary.globalManifestCoveragePercent}% of ${summary.totalManifestRoutes})
- **Accessibility Scan Coverage:** ${summary.a11yCoveragePercent}% (${summary.capturesA11yScanned} scanned / ${summary.capturesA11ySkipped} skipped; mode=\`${summary.a11yMode}\`)

## Automated Findings Grouped by Root Cause (${groupedIssues.length} groups / ${findings.length} raw occurrences)

${groupedIssues
  .slice(0, 20)
  .map(
    (g, i) =>
      `${i + 1}. **[${g.severity}] ${g.ruleOrCategory}** (${g.occurrencesCount}× across ${g.affectedRoutesCount} route${g.affectedRoutesCount === 1 ? '' : 's'}): ${g.sampleDescription}${g.sampleSelector ? ` (\`${g.sampleSelector}\`)` : ''}`,
  )
  .join('\n') || '_No automated findings recorded._'}

## 10-Dimension Reviewer Checklist (Use with \`/impeccable critique\` or \`/impeccable audit\`)

1. Enterprise visual quality (restrained palette vs. generic purple/indigo SaaS look).
2. Typography & information hierarchy (sentence case, \`tabular-nums\`).
3. Responsive layout quality (\`1920\` down to \`360×640\` handheld).
4. Component consistency (tabs, buttons, badges, inputs, modals).
5. Data-table usability (density, sticky headers, horizontal scroll containment).
6. Form usability (dropdowns, validation clarity, Save/Cancel consistency).
7. Warehouse operational efficiency (clicks, scanability, touch targets).
8. Dashboard & analytics presentation (hero size, empty/unavailable honesty, charts).
9. Accessibility observations (contrast, focus visibility, keyboard order).
10. Generic AI-generated visual anti-patterns (decorative clutter, repetitive cards, heavy shadows/radii).
`;

  fs.writeFileSync(path.join(aiDir, 'prompt.md'), promptMd);
  return { groupedIssues };
}
