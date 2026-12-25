import { Page } from '@playwright/test';
import { VisualFinding } from '../helpers/types';
import { ViewportProfile } from '../manifests/viewports';

export interface LayoutInspectContext {
  routeId: string;
  route: string;
  persona: string;
  viewport: ViewportProfile;
  state: string;
  findingPrefix?: string;
}

/**
 * Browser-side DOM & layout detector with false-positive guards for:
 * - parent-child containment
 * - hidden / aria-hidden elements
 * - intentional horizontal table scroll containers (.table-scroll-region, overflow-x: auto/scroll)
 * - decorative icons
 * - sticky headers / portaled dialogs / tooltips
 * - legitimate empty-data states
 */
export async function runLayoutInspection(page: Page, ctx: LayoutInspectContext): Promise<VisualFinding[]> {
  const raw = await page.evaluate(
    ({ isTouchViewport }) => {
      const issues: Array<{
        severity: 'P1' | 'P2' | 'P3';
        status: 'confirmed-defect' | 'review-candidate';
        category: 'layout' | 'overflow' | 'text' | 'control' | 'data-presentation' | 'loading';
        selector: string;
        description: string;
        evidence?: string;
        recommendation?: string;
      }> = [];

      const vw = window.innerWidth;
      const vh = window.innerHeight;
      const docScrollW = document.documentElement.scrollWidth;

      const isVisible = (el: Element): boolean => {
        const htmlEl = el as HTMLElement;
        const style = window.getComputedStyle(htmlEl);
        if (style.display === 'none' || style.visibility === 'hidden' || Number(style.opacity) === 0) return false;
        if (el.getAttribute('aria-hidden') === 'true') return false;
        const r = el.getBoundingClientRect();
        return r.width > 1 && r.height > 1;
      };

      const isInsideScrollableContainer = (el: Element): boolean => {
        let cur: Element | null = el.parentElement;
        while (cur && cur !== document.body) {
          if (cur.classList.contains('table-scroll-region') || cur.getAttribute('data-allow-horizontal-scroll') === 'true') {
            return true;
          }
          const st = window.getComputedStyle(cur);
          if ((st.overflowX === 'auto' || st.overflowX === 'scroll') && cur.scrollWidth > cur.clientWidth + 1) {
            return true;
          }
          cur = cur.parentElement;
        }
        return false;
      };

      const getClippedRect = (el: Element): { left: number; right: number; top: number; bottom: number; width: number; height: number } | null => {
        const base = el.getBoundingClientRect();
        let left = base.left;
        let right = base.right;
        let top = base.top;
        let bottom = base.bottom;
        let cur: Element | null = el.parentElement;
        while (cur && cur !== document.documentElement) {
          const st = window.getComputedStyle(cur);
          const clipX = st.overflowX === 'auto' || st.overflowX === 'scroll' || st.overflowX === 'hidden' || st.overflowX === 'clip';
          const clipY = st.overflowY === 'auto' || st.overflowY === 'scroll' || st.overflowY === 'hidden' || st.overflowY === 'clip';
          if (clipX || clipY) {
            const cr = cur.getBoundingClientRect();
            if (clipX) {
              left = Math.max(left, cr.left);
              right = Math.min(right, cr.right);
            }
            if (clipY) {
              top = Math.max(top, cr.top);
              bottom = Math.min(bottom, cr.bottom);
            }
          }
          cur = cur.parentElement;
        }
        const width = right - left;
        const height = bottom - top;
        if (width <= 2 || height <= 2) return null;
        return { left, right, top, bottom, width, height };
      };

      const getSelector = (el: Element): string => {
        const tid = el.getAttribute('data-testid');
        if (tid) return `[data-testid="${tid}"]`;
        const id = (el as HTMLElement).id;
        if (id) return `#${id}`;
        const tag = el.tagName.toLowerCase();
        const cls = typeof (el as HTMLElement).className === 'string'
          ? (el as HTMLElement).className.trim().split(/\s+/).filter(Boolean).slice(0, 2).join('.')
          : '';
        return cls ? `${tag}.${cls}` : tag;
      };

      // 1. Horizontal page overflow (distinguished from intentional table overflow)
      if (docScrollW > vw + 2) {
        issues.push({
          severity: 'P2',
          status: 'confirmed-defect',
          category: 'overflow',
          selector: 'html',
          description: `Horizontal page overflow detected: scrollWidth (${docScrollW}px) exceeds viewport width (${vw}px).`,
          evidence: `overflow=${docScrollW - vw}px`,
          recommendation: 'Wrap wide tables in an overflow-x: auto container and constrain flex/grid children with min-width: 0.',
        });
      }

      // 2. Clipped or off-screen interactive controls (excluding inside intentional scroll regions)
      const controls = Array.from(document.querySelectorAll('button, a[href], input, select, textarea, [role="tab"]'))
        .filter((el) => isVisible(el) && !(el as HTMLButtonElement).disabled);

      const visibleControlRects: Array<{ el: Element; r: DOMRect; visRect: { left: number; right: number; top: number; bottom: number; width: number; height: number } | null; sel: string }> = [];

      for (const el of controls) {
        const r = el.getBoundingClientRect();
        const visRect = getClippedRect(el);
        const inScroll = isInsideScrollableContainer(el);
        const sel = getSelector(el);

        // Off-screen horizontally (not in scrollable table)
        if (!inScroll && r.right > vw + 4 && r.left < vw) {
          issues.push({
            severity: 'P2',
            status: 'confirmed-defect',
            category: 'control',
            selector: sel,
            description: `Interactive control extends beyond right viewport edge (${Math.round(r.right)}px > ${vw}px).`,
            evidence: `label="${(el.textContent || el.getAttribute('aria-label') || '').trim().slice(0, 40)}"`,
            recommendation: 'Ensure responsive wrapping, compact sizing, or horizontal scroll containment.',
          });
        }

        // Clipped by modal/dialog bounds
        const dialog = el.closest('[role="dialog"], .modal-content');
        if (dialog && isVisible(dialog)) {
          const dr = dialog.getBoundingClientRect();
          if (r.right > dr.right + 2 || r.left < dr.left - 2) {
            issues.push({
              severity: 'P1',
              status: 'confirmed-defect',
              category: 'control',
              selector: sel,
              description: `Control inside modal dialog is clipped horizontally outside dialog bounds.`,
              evidence: `control=[${Math.round(r.left)},${Math.round(r.right)}] dialog=[${Math.round(dr.left)},${Math.round(dr.right)}]`,
              recommendation: 'Adjust modal layout/width or add overflow-y/flex-wrap inside the dialog body.',
            });
          }
        }

        // Obstructed primary action button check via elementFromPoint (skip buttons scrolled out of their clipping container)
        if (el.tagName === 'BUTTON' && visRect && r.top >= 0 && r.bottom <= vh && r.left >= 0 && r.right <= vw && r.width >= 20 && r.height >= 20) {
          const cx = r.left + r.width / 2;
          const cy = r.top + r.height / 2;
          const centerVisible = cx >= visRect.left + 1 && cx <= visRect.right - 1 && cy >= visRect.top + 1 && cy <= visRect.bottom - 1;
          if (centerVisible) {
            const hit = document.elementFromPoint(cx, cy);
            if (hit && hit !== el && !el.contains(hit) && !hit.contains(el)) {
              const hitDialog = hit.closest('[role="dialog"], [role="menu"], .modal-backdrop');
              if (!hitDialog || el.closest('[role="dialog"]')) {
                issues.push({
                  severity: 'P1',
                  status: 'review-candidate',
                  category: 'control',
                  selector: sel,
                  description: `Button center appears obstructed by ${getSelector(hit)}.`,
                  evidence: `label="${(el.textContent || el.getAttribute('aria-label') || '').trim().slice(0, 40)}"`,
                  recommendation: 'Inspect z-index, fixed overlays, and sticky headers.',
                });
              }
            }
          }
        }

        // Touch target check on touch viewports (WCAG 2.5.8 minimum >= 24px, flag < 24px as confirmed P2)
        if (isTouchViewport && (r.width < 24 || r.height < 24)) {
          issues.push({
            severity: 'P2',
            status: 'confirmed-defect',
            category: 'control',
            selector: sel,
            description: `Touch target smaller than 24×24px minimum (${Math.round(r.width)}×${Math.round(r.height)}px).`,
            evidence: `label="${(el.textContent || el.getAttribute('aria-label') || '').trim().slice(0, 40)}"`,
            recommendation: 'Increase padding/min-height to at least 36–44px for tablet/mobile/handheld ergonomics.',
          });
        }

        visibleControlRects.push({ el, r, visRect, sel });
      }

      // 3. Pairwise overlapping buttons (using scroll-clipped visible rects to avoid false positives in scrollable sidebars)
      const btns = visibleControlRects.filter(
        (c): c is { el: Element; r: DOMRect; visRect: { left: number; right: number; top: number; bottom: number; width: number; height: number }; sel: string } =>
          c.el.tagName === 'BUTTON' && c.visRect !== null && c.visRect.width > 10 && c.visRect.height > 10,
      );
      for (let i = 0; i < btns.length; i++) {
        for (let j = i + 1; j < btns.length; j++) {
          const a = btns[i];
          const b = btns[j];
          if (a.el.contains(b.el) || b.el.contains(a.el)) continue;
          if (a.el.closest('[role="dialog"]') !== b.el.closest('[role="dialog"]')) continue;
          const overlapW = Math.min(a.visRect.right, b.visRect.right) - Math.max(a.visRect.left, b.visRect.left);
          const overlapH = Math.min(a.visRect.bottom, b.visRect.bottom) - Math.max(a.visRect.top, b.visRect.top);
          if (overlapW > 6 && overlapH > 6) {
            issues.push({
              severity: 'P1',
              status: 'review-candidate',
              category: 'control',
              selector: `${a.sel} <-> ${b.sel}`,
              description: `Two visible buttons overlap by ${Math.round(overlapW)}×${Math.round(overlapH)}px.`,
              evidence: `"${(a.el.textContent || '').trim().slice(0, 25)}" / "${(b.el.textContent || '').trim().slice(0, 25)}"`,
              recommendation: 'Verify spacing, flex-wrap, or absolute positioning inside parent container.',
            });
          }
        }
      }

      // 4. Clipped single-line text without ellipsis (outside intentional table cells/ellipsis)
      const textEls = Array.from(document.querySelectorAll('h1, h2, h3, label, .nav-label, [data-testid]')).filter(isVisible);
      for (const el of textEls.slice(0, 120)) {
        const st = window.getComputedStyle(el);
        if (st.textOverflow === 'ellipsis') continue; // intentional ellipsis
        if ((st.overflowX === 'hidden' || st.overflowX === 'clip') && el.scrollWidth > el.clientWidth + 4) {
          issues.push({
            severity: 'P3',
            status: 'review-candidate',
            category: 'text',
            selector: getSelector(el),
            description: `Text appears horizontally clipped (${el.scrollWidth}px > ${el.clientWidth}px) without ellipsis.`,
            evidence: `"${(el.textContent || '').trim().slice(0, 50)}"`,
            recommendation: 'Allow wrapping, widen container, or apply explicit text-overflow: ellipsis with title tooltip.',
          });
        }
      }

      // 5. Empty chart containers (exclude legitimate empty/no-data text states)
      const chartContainers = Array.from(document.querySelectorAll('[data-chart], .chart-container, .analytics-chart-wrapper')).filter(isVisible);
      for (const c of chartContainers) {
        const hasSvgOrCanvas = c.querySelector('svg, canvas') !== null;
        const hasText = (c.textContent || '').trim().length > 0;
        if (!hasSvgOrCanvas && !hasText) {
          issues.push({
            severity: 'P2',
            status: 'confirmed-defect',
            category: 'data-presentation',
            selector: getSelector(c),
            description: 'Visible chart container has neither chart SVG/canvas nor empty-state messaging.',
            recommendation: 'Render an explicit empty/unavailable state notice when no data points exist.',
          });
        }
      }

      // 6. Off-screen open dropdown menus
      const menus = Array.from(document.querySelectorAll('[role="listbox"], [role="menu"], .dropdown-menu')).filter(isVisible);
      for (const m of menus) {
        const r = m.getBoundingClientRect();
        if (r.right > vw + 2 || r.bottom > vh + 2 || r.left < -2) {
          issues.push({
            severity: 'P2',
            status: 'confirmed-defect',
            category: 'control',
            selector: getSelector(m),
            description: `Open dropdown/menu extends outside viewport bounds (${Math.round(r.left)},${Math.round(r.right)},${Math.round(r.bottom)} vs ${vw}×${vh}).`,
            recommendation: 'Use collision-aware portal positioning (e.g., Radix UI Popover/Select).',
          });
        }
      }

      // 7. Persistent loading skeleton/spinner check
      const loadingEls = Array.from(document.querySelectorAll('[aria-busy="true"], .skeleton, .loading-spinner, [data-loading="true"]')).filter(isVisible);
      if (loadingEls.length > 0) {
        issues.push({
          severity: 'P1',
          status: 'review-candidate',
          category: 'loading',
          selector: getSelector(loadingEls[0]),
          description: `${loadingEls.length} visible loading indicator(s) remained active at capture time.`,
          recommendation: 'Verify API response completed and loading state clears on both success and error paths.',
        });
      }

      return issues;
    },
    { isTouchViewport: ctx.viewport.hasTouch },
  );

  return raw.map((item, idx) => ({
    id: `${ctx.findingPrefix || 'LAY'}-${ctx.routeId}-${ctx.viewport.id}-${idx + 1}`,
    severity: item.severity,
    status: item.status,
    category: item.category,
    routeId: ctx.routeId,
    route: ctx.route,
    persona: ctx.persona,
    viewport: ctx.viewport.id,
    state: ctx.state,
    selector: item.selector,
    description: item.description,
    evidence: item.evidence,
    recommendation: item.recommendation,
  }));
}
