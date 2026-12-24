import React, { useState } from 'react';
import type { AbcRankedSkuDto } from '../../services/inventoryIntelligenceApi';

export interface ParetoCurveSvgProps {
  skus: AbcRankedSkuDto[];
  classAThresholdPercent?: number;
  classBThresholdPercent?: number;
  totalSkusInScope?: number;
  currencyLabel?: string | null;
  onSelectSku?: (sku: AbcRankedSkuDto) => void;
  testId?: string;
}

const CLASS_COLORS: Record<string, string> = {
  ClassA: '#155eef',
  ClassB: '#0284c7',
  ClassC: '#94a3b8',
};

export const ParetoCurveSvg: React.FC<ParetoCurveSvgProps> = ({
  skus,
  classAThresholdPercent = 80,
  classBThresholdPercent = 95,
  totalSkusInScope,
  currencyLabel,
  onSelectSku,
  testId = 'pareto-curve-svg',
}) => {
  const [showTable, setShowTable] = useState(false);
  const rankedOnly = skus.filter((s) => !s.isUnrankedMonetary && s.rank > 0);
  const topSkus = rankedOnly.slice(0, 20);
  const totalCount = totalSkusInScope ?? rankedOnly.length;
  const isPartial = totalCount > topSkus.length;
  const width = 680;
  const height = 240;
  const padL = 44;
  const padR = 44;
  const padT = 20;
  const padB = 42;
  const plotW = width - padL - padR;
  const plotH = height - padT - padB;

  const maxMetric = topSkus.reduce((m, s) => Math.max(m, s.primaryMetricValue), 0) || 1;
  const stepX = topSkus.length > 0 ? plotW / topSkus.length : plotW;
  const barW = Math.max(8, Math.min(28, stepX * 0.65));

  const yPct = (pct: number) => padT + plotH - (Math.min(100, Math.max(0, pct)) / 100) * plotH;
  const linePoints = topSkus
    .map((s, idx) => `${(padL + idx * stepX + stepX / 2).toFixed(1)},${yPct(s.cumulativeContributionPercent).toFixed(1)}`)
    .join(' ');

  return (
    <div className="analytics-panel" data-testid={testId}>
      <div className="analytics-panel-header">
        <div>
          <h3>ABC Pareto Cumulative Curve</h3>
          <div className="analytics-panel-subtitle" data-testid={`${testId}-subtitle`}>
            {isPartial
              ? `Showing top ${topSkus.length} of ${totalCount} ranked SKUs (partial portfolio)`
              : `Showing ${topSkus.length} of ${totalCount} ranked SKUs (complete portfolio)`}
            {currencyLabel ? ` • Partition: ${currencyLabel}` : ''}
            {` • Thresholds: Class A ≤ ${classAThresholdPercent}%, Class B ≤ ${classBThresholdPercent}%`}
          </div>
        </div>
        {topSkus.length > 0 && (
          <button type="button" className="spatial-chip" onClick={() => setShowTable((v) => !v)}>
            {showTable ? 'SVG Curve' : 'Table Equivalent'}
          </button>
        )}
      </div>

      {topSkus.length === 0 ? (
        <div className="analytics-panel-subtitle">No ranked SKUs available to render Pareto curve.</div>
      ) : showTable ? (
        <div className="analytics-table-wrap" tabIndex={0} role="region" aria-label="Pareto Curve data table">
          <table className="analytics-table">
            <thead>
              <tr>
                <th>Rank</th>
                <th>SKU</th>
                <th>Class</th>
                <th>Primary Metric</th>
                <th>Cumulative %</th>
              </tr>
            </thead>
            <tbody>
              {topSkus.map((s) => (
                <tr key={s.itemId}>
                  <td>#{s.rank}</td>
                  <td>{s.sku}</td>
                  <td>{s.abcClass}</td>
                  <td>{s.primaryMetricValue.toFixed(2)}</td>
                  <td>{s.cumulativeContributionPercent.toFixed(2)}%</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      ) : (
        <div className="analytics-svg-wrap">
          <svg
            viewBox={`0 0 ${width} ${height}`}
            role="img"
            aria-label={`ABC Pareto curve showing cumulative contribution across top ${topSkus.length} SKUs`}
          >
            {/* Threshold guide lines */}
            <line x1={padL} y1={yPct(classAThresholdPercent)} x2={width - padR} y2={yPct(classAThresholdPercent)} stroke="#155eef" strokeDasharray="4 4" strokeWidth={1} opacity={0.65} />
            <text x={width - padR + 4} y={yPct(classAThresholdPercent) + 3} fontSize="10" fill="#155eef">
              {classAThresholdPercent}%
            </text>
            <line x1={padL} y1={yPct(classBThresholdPercent)} x2={width - padR} y2={yPct(classBThresholdPercent)} stroke="#0284c7" strokeDasharray="4 4" strokeWidth={1} opacity={0.65} />
            <text x={width - padR + 4} y={yPct(classBThresholdPercent) + 3} fontSize="10" fill="#0284c7">
              {classBThresholdPercent}%
            </text>

            {/* Axes */}
            <line x1={padL} y1={padT + plotH} x2={width - padR} y2={padT + plotH} stroke="#cbd5e1" strokeWidth={1} />
            <line x1={padL} y1={padT} x2={padL} y2={padT + plotH} stroke="#cbd5e1" strokeWidth={1} />

            {/* Bars */}
            {topSkus.map((s, idx) => {
              const bh = (s.primaryMetricValue / maxMetric) * plotH;
              const bx = padL + idx * stepX + (stepX - barW) / 2;
              const by = padT + plotH - bh;
              return (
                <g key={s.itemId} style={{ cursor: onSelectSku ? 'pointer' : 'default' }} onClick={() => onSelectSku?.(s)}>
                  <rect x={bx} y={by} width={barW} height={Math.max(2, bh)} rx={2} fill={CLASS_COLORS[s.abcClass] ?? '#64748b'} opacity={0.85}>
                    <title>{`#${s.rank} ${s.sku} (${s.abcClass}): ${s.cumulativeContributionPercent.toFixed(1)}% cumulative`}</title>
                  </rect>
                  <text
                    x={bx + barW / 2}
                    y={padT + plotH + 14}
                    textAnchor="middle"
                    fontSize="9"
                    fill="#475569"
                  >
                    {s.sku.length > 8 ? `${s.sku.slice(0, 7)}…` : s.sku}
                  </text>
                </g>
              );
            })}

            {/* Cumulative line */}
            {topSkus.length > 1 && (
              <polyline fill="none" stroke="#ea580c" strokeWidth={2} points={linePoints} />
            )}
            {topSkus.map((s, idx) => (
              <circle
                key={`pt-${s.itemId}`}
                cx={padL + idx * stepX + stepX / 2}
                cy={yPct(s.cumulativeContributionPercent)}
                r={3}
                fill="#ea580c"
              />
            ))}
          </svg>
        </div>
      )}
    </div>
  );
};
