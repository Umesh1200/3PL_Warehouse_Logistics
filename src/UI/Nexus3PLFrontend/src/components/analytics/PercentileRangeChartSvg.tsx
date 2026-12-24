import React, { useState } from 'react';

export interface PercentileRangeChartProps {
  title: string;
  subtitle?: string;
  p50: number | null | undefined;
  p75: number | null | undefined;
  p90: number | null | undefined;
  p95: number | null | undefined;
  unit?: string;
  sampleSize: number;
  minimumSampleSize?: number;
  isStatisticallyReliable: boolean;
  observationWindow?: string;
  testId?: string;
}

/**
 * Accessible pure-SVG empirical percentile range visualization (P50 / P75 / P90 / P95).
 * Explicitly NOT labeled as a quartile box plot (which requires Q1/P25 and min/max whiskers).
 * Surfaces insufficient-sample-size state truthfully without fabricating distributions.
 */
export const PercentileRangeChartSvg: React.FC<PercentileRangeChartProps> = ({
  title,
  subtitle,
  p50,
  p75,
  p90,
  p95,
  unit = 'days',
  sampleSize,
  minimumSampleSize = 30,
  isStatisticallyReliable,
  observationWindow,
  testId = 'percentile-range-chart',
}) => {
  const [viewMode, setViewMode] = useState<'chart' | 'table'>('chart');

  const points = [
    { label: 'P50 (Median)', value: p50 ?? null, color: '#2563eb' },
    { label: 'P75', value: p75 ?? null, color: '#0891b2' },
    { label: 'P90', value: p90 ?? null, color: '#d97706' },
    { label: 'P95', value: p95 ?? null, color: '#dc2626' },
  ];

  const numericValues = points.map((p) => p.value).filter((v): v is number => v != null && Number.isFinite(v));
  const hasData = sampleSize > 0 && numericValues.length > 0;
  const maxVal = hasData ? Math.max(...numericValues, 1) : 1;

  const width = 560;
  const height = 132;
  const padLeft = 48;
  const padRight = 32;
  const plotW = width - padLeft - padRight;
  const scaleX = (v: number) => padLeft + (Math.max(0, v) / maxVal) * plotW;

  return (
    <div className="analytics-panel" data-testid={testId}>
      <div className="analytics-panel-header">
        <div>
          <h3>{title}</h3>
          {subtitle && <p className="analytics-panel-subtitle">{subtitle}</p>}
        </div>
        <div style={{ display: 'flex', gap: '6px', alignItems: 'center', flexWrap: 'wrap' }}>
          <span className="analytics-context-pill" data-testid={`${testId}-sample-badge`}>
            n = <strong>{sampleSize}</strong> ({isStatisticallyReliable ? 'Reliable' : `< ${minimumSampleSize} min`})
          </span>
          <button
            type="button"
            className="btn-secondary"
            style={{ padding: '4px 10px', fontSize: '12px' }}
            onClick={() => setViewMode((m) => (m === 'chart' ? 'table' : 'chart'))}
            aria-label="Toggle percentile chart and table view"
          >
            {viewMode === 'chart' ? 'Table View' : 'Chart View'}
          </button>
        </div>
      </div>

      {!isStatisticallyReliable && (
        <div
          className="analytics-notice warning"
          style={{ marginBottom: '12px' }}
          data-testid={`${testId}-insufficient-sample`}
        >
          <strong>Insufficient Sample Size (n = {sampleSize} / {minimumSampleSize} required):</strong>{' '}
          {sampleSize === 0
            ? 'No completed non-negative transit observations exist in this observation window.'
            : 'Empirical percentiles are directional only and do not meet the 30-observation statistical reliability threshold.'}
        </div>
      )}

      {!hasData ? (
        <div className="analytics-empty-inline" data-testid={`${testId}-empty`}>
          Not available — no valid transit-time observations recorded{observationWindow ? ` for ${observationWindow}` : ''}.
        </div>
      ) : viewMode === 'table' ? (
        <div className="analytics-table-wrap" tabIndex={0} role="region" aria-label="Percentile Range Chart data table">
          <table className="analytics-table">
            <thead>
              <tr>
                <th>Empirical Percentile</th>
                <th>Observed Value ({unit})</th>
                <th>Sample Size</th>
                <th>Reliability</th>
              </tr>
            </thead>
            <tbody>
              {points.map((pt) => (
                <tr key={pt.label}>
                  <td><strong>{pt.label}</strong></td>
                  <td>{pt.value != null ? `${pt.value.toFixed(2)} ${unit}` : 'Not available'}</td>
                  <td>{sampleSize}</td>
                  <td>{isStatisticallyReliable ? 'Reliable (n >= 30)' : `Insufficient (n = ${sampleSize} < ${minimumSampleSize})`}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      ) : (
        <div style={{ width: '100%', overflowX: 'auto' }}>
          <svg
            viewBox={`0 0 ${width} ${height}`}
            role="img"
            aria-label={`${title}: empirical P50 to P95 percentile range across ${sampleSize} observations`}
            style={{ width: '100%', maxWidth: '640px', height: 'auto', display: 'block' }}
          >
            {/* Axis baseline */}
            <line x1={padLeft} y1={72} x2={padLeft + plotW} y2={72} stroke="var(--border-subtle, #cbd5e1)" strokeWidth={2} />
            {/* P50 -> P95 empirical span bar */}
            {p50 != null && p95 != null && (
              <rect
                x={scaleX(p50)}
                y={62}
                width={Math.max(4, scaleX(p95) - scaleX(p50))}
                height={20}
                rx={4}
                fill="rgba(37, 99, 235, 0.16)"
                stroke="#2563eb"
                strokeWidth={1.5}
              />
            )}
            {/* P50 -> P75 inner band */}
            {p50 != null && p75 != null && (
              <rect
                x={scaleX(p50)}
                y={64}
                width={Math.max(3, scaleX(p75) - scaleX(p50))}
                height={16}
                rx={3}
                fill="rgba(8, 145, 178, 0.28)"
              />
            )}
            {/* Individual percentile markers */}
            {points.map((pt, idx) => {
              if (pt.value == null) return null;
              const cx = scaleX(pt.value);
              const labelY = idx % 2 === 0 ? 32 : 114;
              return (
                <g key={pt.label}>
                  <line x1={cx} y1={52} x2={cx} y2={92} stroke={pt.color} strokeWidth={2} strokeDasharray={idx === 0 ? undefined : '3,2'} />
                  <circle cx={cx} cy={72} r={5} fill={pt.color} />
                  <text x={cx} y={labelY} textAnchor="middle" fontSize="11" fontWeight="600" fill={pt.color}>
                    {pt.label.split(' ')[0]}: {pt.value.toFixed(2)}d
                  </text>
                </g>
              );
            })}
            {/* Axis ticks */}
            <text x={padLeft} y={102} fontSize="10" fill="var(--text-muted, #64748b)">0 {unit}</text>
            <text x={padLeft + plotW} y={102} textAnchor="end" fontSize="10" fill="var(--text-muted, #64748b)">
              {maxVal.toFixed(1)} {unit}
            </text>
          </svg>
          <p style={{ fontSize: '12px', color: 'var(--text-muted, #64748b)', marginTop: '4px' }}>
            Methodology: Empirical linear-interpolation percentile range (P50–P95; not a quartile box plot).
            {observationWindow ? ` Window: ${observationWindow}.` : ''}
          </p>
        </div>
      )}
    </div>
  );
};
