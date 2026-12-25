import React, { useEffect, useRef, useState } from 'react';
import { DENSITY_MODES, type DensityMode } from '../../design-system/tokens';
import { ComponentShowcaseSection } from './ComponentShowcaseSection';
import './DesignSystemReviewPage.css';

const CORE_SWATCHES = [
  { name: 'Brand Primary', varName: '--ds-brand-primary' },
  { name: 'Brand Hover', varName: '--ds-brand-primary-hover' },
  { name: 'Brand Soft', varName: '--ds-brand-primary-soft' },
  { name: 'Teal Accent', varName: '--ds-brand-accent' },
  { name: 'Nav Slate 900', varName: '--ds-nav-bg' },
  { name: 'Nav Slate 800', varName: '--ds-nav-bg-hover' },
  { name: 'Canvas', varName: '--ds-bg-canvas' },
  { name: 'Surface', varName: '--ds-bg-surface' },
  { name: 'Border Subtle', varName: '--ds-border-subtle' },
  { name: 'Border Action', varName: '--ds-border-actionable' },
];

const STATUS_BADGES = [
  { label: 'Available', bg: '--ds-status-success-bg', fg: '--ds-status-success-text', br: '--ds-status-success-border', dot: '--ds-status-success-dot' },
  { label: 'Expiring', bg: '--ds-status-warning-bg', fg: '--ds-status-warning-text', br: '--ds-status-warning-border', dot: '--ds-status-warning-dot' },
  { label: 'Quarantine', bg: '--ds-status-danger-bg', fg: '--ds-status-danger-text', br: '--ds-status-danger-border', dot: '--ds-status-danger-dot' },
  { label: 'In Transit', bg: '--ds-status-info-bg', fg: '--ds-status-info-text', br: '--ds-status-info-border', dot: '--ds-status-info-dot' },
  { label: 'Missing Evidence', bg: '--ds-evidence-missing-bg', fg: '--ds-evidence-missing-text', br: '--ds-evidence-missing-border', dot: '--ds-status-neutral-dot' },
  { label: 'Stale Snapshot', bg: '--ds-evidence-stale-bg', fg: '--ds-evidence-stale-text', br: '--ds-evidence-stale-border', dot: '--ds-status-warning-dot' },
  { label: 'Restricted', bg: '--ds-evidence-restricted-bg', fg: '--ds-evidence-restricted-text', br: '--ds-evidence-restricted-border', dot: '--ds-status-neutral-dot' },
  { label: 'Verified Zero', bg: '--ds-evidence-zero-bg', fg: '--ds-evidence-zero-text', br: '--ds-evidence-zero-border', dot: '--ds-status-info-dot' },
];

const SPACING_TOKENS = [
  '--ds-primitive-space-1',
  '--ds-primitive-space-2',
  '--ds-primitive-space-3',
  '--ds-primitive-space-4',
  '--ds-primitive-space-5',
  '--ds-primitive-space-6',
  '--ds-primitive-space-8',
  '--ds-primitive-space-12',
];

const CHART_BARS = [
  { label: '08:00', actual: 112, planned: 110 },
  { label: '10:00', actual: 138, planned: 125 },
  { label: '12:00', actual: 94, planned: 120 },
  { label: '14:00', actual: 146, planned: 130 },
  { label: '16:00', actual: 128, planned: 125 },
  { label: '18:00', actual: 105, planned: 110 },
];

const SAMPLE_ROWS = [
  { sku: 'APX-GELATO-VANILLA-1L-COLDCHAIN-RESERVE', lot: 'LOT-APX-GEL26', avail: '420 EA', cost: 'NPR 41,250.00', status: STATUS_BADGES[1] },
  { sku: 'HSE-TEA-ILAM-ORTHODOX-250G', lot: 'LOT-HSE-2601', avail: '1,240 CS', cost: 'NPR 128,400.00', status: STATUS_BADGES[0] },
  { sku: 'ORD-PHARMA-INSULIN-COLD-2ML', lot: 'LOT-ORD-991A', avail: '85 PK', cost: 'USD -1,240.50', status: STATUS_BADGES[2] },
];

function rgbToHex(rgb: string): string {
  const m = rgb.match(/rgba?\((\d+),\s*(\d+),\s*(\d+)/i);
  if (!m) return rgb.trim();
  const hex = (n: string) => Number(n).toString(16).padStart(2, '0').toUpperCase();
  return `#${hex(m[1])}${hex(m[2])}${hex(m[3])}`;
}

export const DesignSystemReviewPage: React.FC = () => {
  const [density, setDensity] = useState<DensityMode>('compact');
  const rootRef = useRef<HTMLDivElement>(null);
  const swatchRefs = useRef<Record<string, HTMLDivElement | null>>({});
  const [computedColors, setComputedColors] = useState<Record<string, string>>({});
  const [computedDims, setComputedDims] = useState<{
    sidebar: string;
    collapsed: string;
    topbar: string;
    ctrlH: string;
    rowH: string;
    spacing: Record<string, string>;
  }>({ sidebar: '', collapsed: '', topbar: '', ctrlH: '', rowH: '', spacing: {} });

  useEffect(() => {
    const el = rootRef.current;
    if (!el) return;
    const cs = getComputedStyle(el);
    const colors: Record<string, string> = {};
    for (const sw of CORE_SWATCHES) {
      const box = swatchRefs.current[sw.varName];
      colors[sw.varName] = box ? rgbToHex(getComputedStyle(box).backgroundColor) : cs.getPropertyValue(sw.varName).trim();
    }
    const spacing: Record<string, string> = {};
    for (const tok of SPACING_TOKENS) {
      spacing[tok] = cs.getPropertyValue(tok).trim();
    }
    setComputedColors(colors);
    setComputedDims({
      sidebar: cs.getPropertyValue('--ds-shell-sidebar-width').trim(),
      collapsed: cs.getPropertyValue('--ds-shell-sidebar-collapsed-width').trim(),
      topbar: cs.getPropertyValue('--ds-shell-topbar-height').trim(),
      ctrlH: cs.getPropertyValue('--ds-btn-height').trim(),
      rowH: cs.getPropertyValue('--ds-table-row-height').trim(),
      spacing,
    });
  }, [density]);

  return (
    <div ref={rootRef} className="ds-rev ds-motion-safe" data-ds-density={density} data-testid="ds-review-surface">
      <div className="ds-rev-inner">
        <header className="ds-rev-header">
          <div>
            <h1 className="ds-rev-title">Nexus3PL Production Design System</h1>
            <p className="ds-rev-sub">
              Phase 7.7.5 foundation review · Concept D tokens · Local OFL Inter &amp; Noto Sans Devanagari · Zero external CDN
            </p>
          </div>
          <span className="ds-rev-dev-pill">DEV-ONLY · Excluded from production build</span>
        </header>

        <section className="ds-rev-sheet" aria-labelledby="ds-sec-density">
          <h2 className="ds-rev-h2" id="ds-sec-density">Density modes &amp; foundational controls</h2>
          <div className="ds-rev-row">
            {DENSITY_MODES.map((m) => (
              <button
                key={m}
                type="button"
                className="ds-rev-density-btn ds-focus-ring"
                aria-pressed={density === m}
                onClick={() => setDensity(m)}
                data-testid={`ds-density-${m}`}
              >
                {m.charAt(0).toUpperCase() + m.slice(1)}
              </button>
            ))}
            <label htmlFor="ds-sample-inp" className="ds-sr-only">Sample SKU location input</label>
            <input
              id="ds-sample-inp"
              className="ds-rev-ctrl-input ds-focus-ring"
              defaultValue="FAC-KTM1 · C1-A01-R02-L1-B01"
            />
          </div>
          <p className="ds-rev-sub">
            Active density: <strong className="ds-mono">{density}</strong> · Controls: <strong className="ds-mono">{computedDims.ctrlH || '—'}</strong> · Row contract: <strong className="ds-mono">{computedDims.rowH || '—'}</strong> · Shell: sidebar <strong className="ds-mono">{computedDims.sidebar || '—'}</strong> / collapsed <strong className="ds-mono">{computedDims.collapsed || '—'}</strong> / topbar <strong className="ds-mono">{computedDims.topbar || '—'}</strong>
          </p>
        </section>

        <section className="ds-rev-sheet" aria-labelledby="ds-sec-colors">
          <h2 className="ds-rev-h2" id="ds-sec-colors">Core semantic color system (computed live from CSS tokens)</h2>
          <div className="ds-rev-swatches">
            {CORE_SWATCHES.map((sw) => (
              <div key={sw.varName} className="ds-rev-swatch">
                <div
                  ref={(node) => { swatchRefs.current[sw.varName] = node; }}
                  className="ds-rev-swatch-box"
                  style={{ backgroundColor: `var(${sw.varName})` }}
                />
                <div className="ds-rev-swatch-meta">
                  <strong>{sw.name}</strong>
                  <span className="ds-mono" data-token-hex={sw.varName}>{computedColors[sw.varName] || '…'}</span>
                </div>
              </div>
            ))}
          </div>
        </section>

        <section className="ds-rev-sheet" aria-labelledby="ds-sec-status">
          <h2 className="ds-rev-h2" id="ds-sec-status">Operational status &amp; data-honesty evidence states</h2>
          <div className="ds-rev-row">
            {STATUS_BADGES.map((st) => (
              <span
                key={st.label}
                className="ds-status-marker"
                style={{
                  backgroundColor: `var(${st.bg})`,
                  color: `var(${st.fg})`,
                  borderColor: `var(${st.br})`,
                }}
              >
                <span className="ds-status-dot" style={{ backgroundColor: `var(${st.dot})` }} aria-hidden="true" />
                {st.label}
              </span>
            ))}
          </div>
        </section>

        <section className="ds-rev-sheet" aria-labelledby="ds-sec-type">
          <h2 className="ds-rev-h2" id="ds-sec-type">Typography, Devanagari &amp; tabular numeric alignment</h2>
          <div className="ds-rev-grid-2">
            <div>
              <p style={{ fontSize: 'var(--ds-type-page-title-size)', fontWeight: 600 }}>Control Tower — FAC-KTM1</p>
              <p style={{ fontSize: 'var(--ds-type-secondary-size)', color: 'var(--ds-text-secondary)', marginTop: 4 }}>
                Gregorian: 2026-12-21 · Bikram Sambat: २०८३ पौष ०६ · Asia/Kathmandu (NPT)
              </p>
              <p className="ds-devanagari" style={{ marginTop: 8, fontSize: 15 }}>
                काठमाडौं गोदाम केन्द्र — मौज्दात सन्तुलन र प्राप्तिका विवरणहरू
              </p>
              <p className="ds-mono" style={{ marginTop: 6, color: 'var(--ds-text-secondary)', wordBreak: 'break-all' }}>
                APX-GELATO-VANILLA-1L-COLDCHAIN-RESERVE · LOT-APX-GEL26
              </p>
            </div>
            <div className="ds-rev-nav-preview" role="region" aria-label="Deep slate navigation surface preview">
              <div className="ds-rev-nav-item is-active">Control Tower</div>
              <div className="ds-rev-nav-item">Inbound &amp; Receiving</div>
              <div className="ds-rev-nav-item">Inventory Balances</div>
            </div>
          </div>
        </section>

        <section className="ds-rev-sheet" aria-labelledby="ds-sec-table">
          <h2 className="ds-rev-h2" id="ds-sec-table">Density-aware inventory table foundation</h2>
          <div className="ds-rev-table-wrap ds-focus-ring" tabIndex={0} role="region" aria-label="Sample inventory table">
            <table className="ds-rev-table">
              <thead>
                <tr>
                  <th>SKU Identifier</th>
                  <th>Lot</th>
                  <th>Status</th>
                  <th style={{ textAlign: 'right' }}>Available</th>
                  <th style={{ textAlign: 'right' }}>Value (Partitioned)</th>
                </tr>
              </thead>
              <tbody>
                {SAMPLE_ROWS.map((r) => (
                  <tr key={r.sku}>
                    <td className="ds-mono">{r.sku}</td>
                    <td className="ds-mono">{r.lot}</td>
                    <td>
                      <span
                        className="ds-status-marker"
                        style={{
                          backgroundColor: `var(${r.status.bg})`,
                          color: `var(${r.status.fg})`,
                          borderColor: `var(${r.status.br})`,
                        }}
                      >
                        <span className="ds-status-dot" style={{ backgroundColor: `var(${r.status.dot})` }} aria-hidden="true" />
                        {r.status.label}
                      </span>
                    </td>
                    <td className="ds-rev-num">{r.avail}</td>
                    <td className="ds-rev-num">{r.cost}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </section>

        <div className="ds-rev-grid-2">
          <section className="ds-rev-sheet" aria-labelledby="ds-sec-space">
            <h2 className="ds-rev-h2" id="ds-sec-space">4px spacing scale &amp; elevation (computed)</h2>
            {SPACING_TOKENS.map((tok) => {
              const raw = computedDims.spacing[tok] || '0px';
              const px = parseFloat(raw) || 0;
              return (
                <div key={tok} className="ds-rev-space-bar">
                  <span className="ds-mono" style={{ width: 42 }}>{raw}</span>
                  <div className="ds-rev-space-fill" style={{ width: `calc(var(${tok}) * 4)` }} />
                  <span className="ds-sr-only">{tok}: {px}px</span>
                </div>
              );
            })}
            <div className="ds-rev-row" style={{ marginTop: 12 }}>
              <div className="ds-rev-elev-card" style={{ boxShadow: 'var(--ds-shadow-xs)' }}>Surface XS</div>
              <div className="ds-rev-elev-card" style={{ boxShadow: 'var(--ds-shadow-dropdown)' }}>Dropdown</div>
              <div className="ds-rev-elev-card" style={{ boxShadow: 'var(--ds-shadow-dialog)' }}>Dialog</div>
            </div>
          </section>

          <section className="ds-rev-sheet" aria-labelledby="ds-sec-chart">
            <h2 className="ds-rev-h2" id="ds-sec-chart">SVG chart visualization tokens (units/hr)</h2>
            <svg viewBox="0 0 420 180" className="ds-rev-chart" role="img" aria-label="Hourly throughput actual versus planned using design system chart tokens">
              {[0, 80, 160].map((v) => {
                const y = 148 - (v / 160) * 124;
                return (
                  <g key={v}>
                    <line x1="36" y1={y} x2="404" y2={y} stroke="var(--ds-chart-grid)" strokeWidth="1" />
                    <text x="30" y={y + 4} textAnchor="end" fontSize="11" fill="var(--ds-chart-axis-text)">{v}</text>
                  </g>
                );
              })}
              {CHART_BARS.map((b, idx) => {
                const cx = 66 + idx * 58;
                const bh = (b.actual / 160) * 124;
                const by = 148 - bh;
                return (
                  <g key={b.label}>
                    <rect x={cx - 14} y={by} width="28" height={bh} rx="3" fill="var(--ds-chart-actual)" />
                    <text x={cx} y="168" textAnchor="middle" fontSize="11" fill="var(--ds-chart-axis-text)">{b.label}</text>
                  </g>
                );
              })}
              <polyline
                fill="none"
                stroke="var(--ds-chart-planned)"
                strokeWidth="2"
                strokeDasharray="4 3"
                points={CHART_BARS.map((b, idx) => `${66 + idx * 58},${148 - (b.planned / 160) * 124}`).join(' ')}
              />
            </svg>
          </section>
        </div>

        <section className="ds-rev-sheet" aria-label="Interactive component showcase">
          <ComponentShowcaseSection />
        </section>
      </div>
    </div>
  );
};
