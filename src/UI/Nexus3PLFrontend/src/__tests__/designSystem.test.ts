import fs from 'node:fs';
import path from 'node:path';
import { describe, it, expect } from 'vitest';
import { SHELL_DIMENSIONS, DENSITY_MODES } from '../design-system/tokens';

const ROOT = path.resolve(__dirname, '../..');
const DS_DIR = path.join(ROOT, 'src/design-system');

function extractBlock(css: string, selectorRegex: RegExp): string {
  const m = css.match(selectorRegex);
  if (!m || m.index === undefined) return '';
  const open = css.indexOf('{', m.index);
  if (open === -1) return '';
  let depth = 0;
  for (let i = open; i < css.length; i += 1) {
    if (css[i] === '{') depth += 1;
    else if (css[i] === '}') {
      depth -= 1;
      if (depth === 0) return css.slice(open + 1, i);
    }
  }
  return '';
}

function parseBlockStrict(block: string): { vars: Map<string, string>; duplicates: string[] } {
  const vars = new Map<string, string>();
  const duplicates: string[] = [];
  const re = /(--ds-[a-z0-9-]+)\s*:\s*([^;]+);/gi;
  let m: RegExpExecArray | null;
  while ((m = re.exec(block)) !== null) {
    if (vars.has(m[1])) duplicates.push(m[1]);
    vars.set(m[1], m[2].trim());
  }
  return { vars, duplicates };
}

function resolveVar(name: string, vars: Map<string, string>, seen = new Set<string>()): string {
  if (seen.has(name)) {
    throw new Error(`Cyclic token reference detected: ${[...seen, name].join(' -> ')}`);
  }
  const raw = vars.get(name);
  if (raw === undefined) {
    throw new Error(`Unresolved CSS custom property: ${name}`);
  }
  const nextSeen = new Set(seen);
  nextSeen.add(name);
  return raw.replace(/var\((--ds-[a-z0-9-]+)\)/gi, (_full, ref) => resolveVar(ref, vars, nextSeen));
}

function hexToRgb(hex: string): [number, number, number] {
  const h = hex.replace('#', '');
  return [parseInt(h.slice(0, 2), 16), parseInt(h.slice(2, 4), 16), parseInt(h.slice(4, 6), 16)];
}

function luminance(hex: string): number {
  const [r, g, b] = hexToRgb(hex).map((c) => {
    const s = c / 255;
    return s <= 0.03928 ? s / 12.92 : Math.pow((s + 0.055) / 1.055, 2.4);
  });
  return 0.2126 * r + 0.7152 * g + 0.0722 * b;
}

function contrastRatio(fgHex: string, bgHex: string): number {
  const l1 = luminance(fgHex);
  const l2 = luminance(bgHex);
  return (Math.max(l1, l2) + 0.05) / (Math.min(l1, l2) + 0.05);
}

const primitivesCss = fs.readFileSync(path.join(DS_DIR, 'primitives.css'), 'utf8');
const semanticCss = fs.readFileSync(path.join(DS_DIR, 'semantic.css'), 'utf8');
const a11yCss = fs.readFileSync(path.join(DS_DIR, 'accessibility.css'), 'utf8');
const reviewCss = fs.readFileSync(path.join(ROOT, 'src/pages/dev/DesignSystemReviewPage.css'), 'utf8');

const primParsed = parseBlockStrict(extractBlock(primitivesCss, /:root\s*\{/));
const semParsed = parseBlockStrict(extractBlock(semanticCss, /:root\s*\{/));
const rootVars = new Map<string, string>([...primParsed.vars, ...semParsed.vars]);

describe('Phase 7.7.5 Production Design System Foundations (P775-F03 Strict)', () => {
  it('bundles required local OFL WOFF2 font assets with production attribution and removes Google Fonts CDN', () => {
    expect(fs.existsSync(path.join(ROOT, 'public/fonts/inter-latin-wght-normal.woff2'))).toBe(true);
    expect(fs.existsSync(path.join(ROOT, 'public/fonts/noto-sans-devanagari-wght-normal.woff2'))).toBe(true);
    const lic = fs.readFileSync(path.join(ROOT, 'public/fonts/LICENSES.md'), 'utf8');
    expect(lic).toContain('src/UI/Nexus3PLFrontend/public/fonts/');
    expect(lic).not.toContain('prototypes/phase-7-7-4');
    expect(lic).toContain('Copyright 2020 The Inter Project Authors');
    expect(lic).toContain('Google LLC');

    const indexHtml = fs.readFileSync(path.join(ROOT, 'index.html'), 'utf8');
    expect(indexHtml).not.toContain('fonts.googleapis.com');
    expect(indexHtml).not.toContain('fonts.gstatic.com');
  });

  it('has zero duplicate/conflicting declarations in :root and resolves all compound var(--ds-*) without cycles', () => {
    expect(primParsed.duplicates).toEqual([]);
    expect(semParsed.duplicates).toEqual([]);

    for (const k of rootVars.keys()) {
      expect(() => resolveVar(k, rootVars)).not.toThrow();
    }
    const scanText = primitivesCss + '\n' + semanticCss + '\n' + a11yCss + '\n' + reviewCss;
    const refs = [...scanText.matchAll(/var\((--ds-[a-z0-9-]+)\)/gi)].map((m) => m[1]);
    expect(refs.length).toBeGreaterThan(60);
    for (const ref of new Set(refs)) {
      expect(() => resolveVar(ref, rootVars), `Unresolved token ref: ${ref}`).not.toThrow();
    }
  });

  it('validates each density scope block independently and aligns with TypeScript contracts', () => {
    const expected: Record<string, { ctrl: string; row: string; touch: string }> = {
      compact: { ctrl: '34px', row: '36px', touch: '36px' },
      comfortable: { ctrl: '40px', row: '44px', touch: '40px' },
      touch: { ctrl: '44px', row: '52px', touch: '44px' },
    };
    expect([...DENSITY_MODES]).toEqual(['compact', 'comfortable', 'touch']);

    for (const mode of DENSITY_MODES) {
      const blk = extractBlock(semanticCss, new RegExp(`\\[data-ds-density="${mode}"\\]\\s*\\{`));
      expect(blk.length, `Missing density block for ${mode}`).toBeGreaterThan(0);
      const parsed = parseBlockStrict(blk);
      expect(parsed.duplicates, `Duplicate token in ${mode}`).toEqual([]);
      expect(parsed.vars.get('--ds-btn-height')).toBe(expected[mode].ctrl);
      expect(parsed.vars.get('--ds-input-height')).toBe(expected[mode].ctrl);
      expect(parsed.vars.get('--ds-table-row-height')).toBe(expected[mode].row);
      expect(parsed.vars.get('--ds-density-touch-target')).toBe(expected[mode].touch);
    }

    expect(resolveVar('--ds-shell-sidebar-width', rootVars)).toBe(`${SHELL_DIMENSIONS.sidebarExpandedPx}px`);
    expect(resolveVar('--ds-shell-sidebar-collapsed-width', rootVars)).toBe(`${SHELL_DIMENSIONS.sidebarCollapsedPx}px`);
    expect(resolveVar('--ds-shell-topbar-height', rootVars)).toBe(`${SHELL_DIMENSIONS.topbarHeightPx}px`);
  });

  it('passes WCAG 2.2 AA contrast ratios for all core semantic pairs', () => {
    const textPairs: Array<[string, string, number]> = [
      ['--ds-text-primary', '--ds-bg-surface', 4.5],
      ['--ds-text-primary', '--ds-bg-canvas', 4.5],
      ['--ds-text-secondary', '--ds-bg-surface', 4.5],
      ['--ds-text-secondary', '--ds-bg-canvas', 4.5],
      ['--ds-text-inverse', '--ds-brand-primary', 4.5],
      ['--ds-text-inverse', '--ds-nav-bg', 4.5],
      ['--ds-nav-text', '--ds-nav-bg', 4.5],
      ['--ds-nav-text-muted', '--ds-nav-bg', 4.5],
      ['--ds-status-success-text', '--ds-status-success-bg', 4.5],
      ['--ds-status-warning-text', '--ds-status-warning-bg', 4.5],
      ['--ds-status-danger-text', '--ds-status-danger-bg', 4.5],
      ['--ds-status-info-text', '--ds-status-info-bg', 4.5],
      ['--ds-status-neutral-text', '--ds-status-neutral-bg', 4.5],
      ['--ds-evidence-missing-text', '--ds-evidence-missing-bg', 4.5],
      ['--ds-evidence-stale-text', '--ds-evidence-stale-bg', 4.5],
      ['--ds-evidence-restricted-text', '--ds-evidence-restricted-bg', 4.5],
      ['--ds-evidence-zero-text', '--ds-evidence-zero-bg', 4.5],
      ['--ds-border-actionable', '--ds-bg-surface', 3.0],
      ['--ds-border-focus', '--ds-bg-surface', 3.0],
      ['--ds-chart-axis-text', '--ds-bg-surface', 4.5],
      ['--ds-chart-tooltip-text', '--ds-chart-tooltip-bg', 4.5],
    ];
    for (const [fg, bg, min] of textPairs) {
      const ratio = contrastRatio(resolveVar(fg, rootVars), resolveVar(bg, rootVars));
      expect(ratio, `${fg} on ${bg} = ${ratio.toFixed(2)}:1`).toBeGreaterThanOrEqual(min);
    }
  });

  it('contains zero independently maintained hex color literals in DesignSystemReviewPage.tsx', () => {
    const revTsx = fs.readFileSync(path.join(ROOT, 'src/pages/dev/DesignSystemReviewPage.tsx'), 'utf8');
    expect(revTsx.match(/#[0-9a-fA-F]{6}\b/g)).toBeNull();
  });

  it('preserves accessibility rules, dev-only route gate, and legacy token bridge', () => {
    expect(a11yCss).toContain('prefers-reduced-motion: reduce');
    expect(a11yCss).toContain('forced-colors: active');
    expect(a11yCss).toContain('.ds-focus-ring:focus-visible');
    expect(a11yCss).toContain('.ds-devanagari');

    const appTsx = fs.readFileSync(path.join(ROOT, 'src/App.tsx'), 'utf8');
    expect(appTsx).toContain('import.meta.env.DEV');
    expect(appTsx).toContain('/__dev/design-system');

    const legacyCss = fs.readFileSync(path.join(ROOT, 'src/styles/tokens.css'), 'utf8');
    expect(legacyCss).toContain("@import '../design-system/index.css'");
  });
});
