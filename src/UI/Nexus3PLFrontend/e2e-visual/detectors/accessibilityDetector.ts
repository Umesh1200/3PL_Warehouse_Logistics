import { Page } from '@playwright/test';
import AxeBuilder from '@axe-core/playwright';
import { FindingSeverity, VisualFinding } from '../helpers/types';
import { sanitizeText } from '../helpers/sanitize';

export interface AxeInspectContext {
  routeId: string;
  route: string;
  persona: string;
  viewport: string;
  state: string;
}

export interface AxeInspectionResult {
  findings: VisualFinding[];
  rulesExecuted: number;
  incompleteCount: number;
}

function mapImpactToSeverity(impact: string | null | undefined): FindingSeverity {
  if (impact === 'critical') return 'P1';
  if (impact === 'serious') return 'P2';
  return 'P3';
}

/**
 * Runs automated WCAG 2.2 AA accessibility checks via @axe-core/playwright.
 * Records executed rule counts and manual-review (incomplete) counts.
 * Note: Automated checks do NOT replace human accessibility certification.
 */
export async function runAccessibilityInspection(page: Page, ctx: AxeInspectContext): Promise<AxeInspectionResult> {
  const results = await new AxeBuilder({ page })
    .withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa'])
    .analyze();

  const prefix = `${ctx.persona}-${ctx.routeId}-${ctx.viewport}-${ctx.state}`;
  const findings: VisualFinding[] = results.violations.map((v, idx) => {
    const firstTarget = v.nodes[0]?.target?.join(' ') || undefined;
    return {
      id: `A11Y-${prefix}-${v.id}-${idx + 1}`,
      severity: mapImpactToSeverity(v.impact),
      status: 'confirmed-defect',
      category: 'accessibility',
      routeId: ctx.routeId,
      route: ctx.route,
      persona: ctx.persona,
      viewport: ctx.viewport,
      state: ctx.state,
      ruleId: v.id,
      selector: firstTarget ? sanitizeText(firstTarget, 160) : undefined,
      description: `[axe:${v.impact || 'minor'}] ${v.help} (${v.nodes.length} node${v.nodes.length === 1 ? '' : 's'}).`,
      evidence: sanitizeText(v.nodes.slice(0, 3).map((n) => n.target.join(' ')).join(' | '), 240),
      recommendation: v.helpUrl,
    };
  });

  return {
    findings,
    rulesExecuted: results.passes.length + results.violations.length + results.incomplete.length,
    incompleteCount: results.incomplete.length,
  };
}
