import { Page } from '@playwright/test';
import AxeBuilder from '@axe-core/playwright';
import { FindingSeverity, VisualFinding } from '../helpers/types';

export interface AxeInspectContext {
  routeId: string;
  route: string;
  persona: string;
  viewport: string;
  state: string;
}

function mapImpactToSeverity(impact: string | null | undefined): FindingSeverity {
  if (impact === 'critical') return 'P1';
  if (impact === 'serious') return 'P2';
  return 'P3';
}

/**
 * Runs automated WCAG 2.2 AA accessibility checks via @axe-core/playwright.
 * Note: Automated checks do NOT replace human accessibility certification.
 */
export async function runAccessibilityInspection(page: Page, ctx: AxeInspectContext): Promise<VisualFinding[]> {
  const results = await new AxeBuilder({ page })
    .withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa'])
    .analyze();

  return results.violations.map((v, idx) => {
    const firstTarget = v.nodes[0]?.target?.join(' ') || undefined;
    return {
      id: `A11Y-${ctx.routeId}-${ctx.viewport}-${idx + 1}`,
      severity: mapImpactToSeverity(v.impact),
      status: 'confirmed-defect',
      category: 'accessibility',
      routeId: ctx.routeId,
      route: ctx.route,
      persona: ctx.persona,
      viewport: ctx.viewport,
      state: ctx.state,
      ruleId: v.id,
      selector: firstTarget,
      description: `[axe:${v.impact || 'minor'}] ${v.help} (${v.nodes.length} node${v.nodes.length === 1 ? '' : 's'}).`,
      evidence: v.nodes.slice(0, 3).map((n) => n.target.join(' ')).join(' | '),
      recommendation: v.helpUrl,
    };
  });
}
