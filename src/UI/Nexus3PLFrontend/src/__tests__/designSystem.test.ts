import fs from 'node:fs';
import path from 'node:path';
import { describe, it, expect } from 'vitest';

const ROOT = path.resolve(__dirname, '../..');
const DS_DIR = path.join(ROOT, 'src/design-system');

function parseVars(css: string): Map<string, string> {
  const map = new Map<string, string>();
  const re = /(--ds-[a-z0-9-]+)\s*:\s*([^;]+);/gi;
  let m: RegExpExecArray | null;
  while ((m = re.exec(css)) !== null) {
    map.set(m[1], m[2].trim());
  }
  return map;
}

function resolveVar(name: string, vars: Map<string, string>, seen = new Set<string>()): string {
  if (seen.has(name)) {
    throw new Error(`Cyclic token reference detected: ${[...seen, name].join(' -> ')}`);
  }
  const raw = vars.get(name);
  if (raw === undefined) {
    throw new Error(`Unresolved CSS custom property: ${name}`);
  }
  const m = raw.match(/^var\((--ds-[a-z0-9-]+)\)$/);
  if (!m) return raw;
  seen.add(name);
  return resolveVar(m[1], vars, seen);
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

const dsCssFiles = ['fonts.css', 'primitives.css', 'semantic.css', 'accessibility.css', 'index.css'];
const combinedDsCss = dsCssFiles.map((f) => fs.readFileSync(path.join(DS_DIR, f), 'utf8')).join('\n');
const allVars = parseVars(combinedDsCss);

describe('Phase 7.7.5 Production Design System Foundations', () => {
  it('bundles required local OFL WOFF2 font assets and removes Google Fonts CDN', () => {
    expect(fs.existsSync(path.join(ROOT, 'public/fonts/inter-latin-wght-normal.woff2'))).toBe(true);
    expect(fs.existsSync(path.join(ROOT, 'public/fonts/noto-sans-devanagari-wght-normal.woff2'))).toBe(true);
    expect(fs.existsSync(path.join(ROOT, 'public/fonts/LICENSES.md'))).toBe(true);

    const indexHtml = fs.readFileSync(path.join(ROOT, 'index.html'), 'utf8');
    expect(indexHtml).not.toContain('fonts.googleapis.com');
    expect(indexHtml).not.toContain('fonts.gstatic.com');
  });

  it('defines all required foundation files and resolves every var(--ds-*) without cycles', () => {
    for (const f of dsCssFiles) {
      expect(fs.existsSync(path.join(DS_DIR, f))).toBe(true);
    }

    const reviewCss = fs.readFileSync(path.join(ROOT, 'src/pages/dev/DesignSystemReviewPage.css'), 'utf8');
    const scanText = combinedDsCss + '\n' + reviewCss;
    const refs = [...scanText.matchAll(/var\((--ds-[a-z0-9-]+)\)/gi)].map((m) => m[1]);
    expect(refs.length).toBeGreaterThan(40);
    for (const ref of new Set(refs)) {
      expect(() => resolveVar(ref, allVars)).not.toThrow();
    }
    for (const key of allVars.keys()) {
      expect(() => resolveVar(key, allVars)).not.toThrow();
    }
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
    ];

    for (const [fg, bg, min] of textPairs) {
      const fgHex = resolveVar(fg, allVars);
      const bgHex = resolveVar(bg, allVars);
      const ratio = contrastRatio(fgHex, bgHex);
      expect(ratio, `${fg} (${fgHex}) on ${bg} (${bgHex}) = ${ratio.toFixed(2)}:1`).toBeGreaterThanOrEqual(min);
    }
  });

  it('defines compact, comfortable, and 44px touch density contracts plus accessibility rules', () => {
    const semanticCss = fs.readFileSync(path.join(DS_DIR, 'semantic.css'), 'utf8');
    expect(semanticCss).toContain('[data-ds-density="compact"]');
    expect(semanticCss).toContain('[data-ds-density="comfortable"]');
    expect(semanticCss).toContain('[data-ds-density="touch"]');
    expect(semanticCss).toMatch(/\[data-ds-density="touch"\][\s\S]*--ds-density-touch-target:\s*44px/);

    const a11yCss = fs.readFileSync(path.join(DS_DIR, 'accessibility.css'), 'utf8');
    expect(a11yCss).toContain('prefers-reduced-motion: reduce');
    expect(a11yCss).toContain('forced-colors: active');
    expect(a11yCss).toContain('.ds-focus-ring:focus-visible');
    expect(a11yCss).toContain('.ds-devanagari');
    expect(a11yCss).toContain('.ds-sr-only');
  });

  it('strictly gates the dev-only review surface behind import.meta.env.DEV and preserves legacy tokens', () => {
    const appTsx = fs.readFileSync(path.join(ROOT, 'src/App.tsx'), 'utf8');
    expect(appTsx).toContain('import.meta.env.DEV');
    expect(appTsx).toContain('/__dev/design-system');

    const legacyCss = fs.readFileSync(path.join(ROOT, 'src/styles/tokens.css'), 'utf8');
    expect(legacyCss).toContain("@import '../design-system/index.css'");
    for (const v of ['--brand-primary:', '--bg-app:', '--bg-card:', '--text-main:', '--status-success-text:']) {
      expect(legacyCss).toContain(v);
    }
  });
});
