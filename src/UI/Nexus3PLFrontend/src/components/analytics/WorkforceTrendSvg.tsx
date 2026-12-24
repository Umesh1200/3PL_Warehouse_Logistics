import React, { useState } from 'react';
import type { WorkforceDailyTrendPointDto } from '../../services/workforceIntelligenceApi';

interface WorkforceTrendSvgProps {
  title: string;
  subtitle?: string;
  points: WorkforceDailyTrendPointDto[];
  mode?: 'efficiency' | 'utilization';
  testId?: string;
}

export const WorkforceTrendSvg: React.FC<WorkforceTrendSvgProps> = ({
  title,
  subtitle,
  points,
  mode = 'efficiency',
  testId = 'workforce-trend-svg',
}) => {
  const [showTable, setShowTable] = useState(false);

  if (!points || points.length === 0) {
    return (
      <div className="analytics-panel" data-testid={testId}>
        <div className="analytics-panel-header">
          <div>
            <h3>{title}</h3>
            {subtitle && <p className="analytics-panel-subtitle">{subtitle}</p>}
          </div>
        </div>
        <p className="analytics-panel-subtitle">No historical daily trend evidence in this reporting period.</p>
      </div>
    );
  }

  const width = 640;
  const height = 220;
  const padL = 44;
  const padR = 20;
  const padT = 20;
  const padB = 34;
  const plotW = width - padL - padR;
  const plotH = height - padT - padB;

  const maxVal = Math.max(
    120,
    ...points.map((p) => (mode === 'efficiency' ? p.efficiencyPercent : p.isUtilizationAvailable ? p.utilizationPercent : 0))
  );

  const getX = (idx: number) =>
    points.length === 1 ? padL + plotW / 2 : padL + (idx / (points.length - 1)) * plotW;
  const getY = (val: number) => padT + plotH - Math.min(val, maxVal) / maxVal * plotH;

  const effPath = points
    .map((p, i) => `${i === 0 ? 'M' : 'L'} ${getX(i).toFixed(1)} ${getY(p.efficiencyPercent).toFixed(1)}`)
    .join(' ');

  const utilPoints = points
    .map((p, i) => ({ p, i }))
    .filter(({ p }) => p.isUtilizationAvailable);
  const utilPath = utilPoints
    .map(({ p, i }, k) => `${k === 0 ? 'M' : 'L'} ${getX(i).toFixed(1)} ${getY(p.utilizationPercent).toFixed(1)}`)
    .join(' ');

  return (
    <div className="analytics-panel" data-testid={testId}>
      <div className="analytics-panel-header">
        <div>
          <h3>{title}</h3>
          {subtitle && <p className="analytics-panel-subtitle">{subtitle}</p>}
        </div>
        <button
          type="button"
          className="spatial-chip"
          onClick={() => setShowTable((v) => !v)}
          aria-pressed={showTable}
        >
          {showTable ? 'Chart View' : 'Table Equivalent'}
        </button>
      </div>

      {!showTable ? (
        <div style={{ width: '100%', overflowX: 'auto' }}>
          <svg
            viewBox={`0 0 ${width} ${height}`}
            role="img"
            aria-label={`${title} trend chart`}
            style={{ width: '100%', maxWidth: '100%', height: 'auto', display: 'block' }}
          >
            {[0, 50, 100].map((tick) => {
              const y = getY(tick);
              return (
                <g key={tick}>
                  <line
                    x1={padL}
                    y1={y}
                    x2={width - padR}
                    y2={y}
                    stroke={tick === 100 ? 'var(--color-primary, #2563eb)' : 'var(--border-subtle, #e2e8f0)'}
                    strokeDasharray={tick === 100 ? '4 4' : undefined}
                    strokeWidth={1}
                  />
                  <text x={padL - 8} y={y + 4} textAnchor="end" fontSize="11" fill="var(--text-secondary, #64748b)">
                    {tick}%
                  </text>
                </g>
              );
            })}

            {mode === 'efficiency' && points.length > 1 && (
              <path d={effPath} fill="none" stroke="var(--color-primary, #2563eb)" strokeWidth={2.5} />
            )}
            {utilPoints.length > 1 && (
              <path
                d={utilPath}
                fill="none"
                stroke="#0f766e"
                strokeWidth={mode === 'utilization' ? 2.5 : 1.75}
                strokeDasharray={mode === 'utilization' ? undefined : '5 3'}
              />
            )}

            {points.map((p, i) => {
              const x = getX(i);
              const label = (p.facilityLocalDate ?? p.dateUtc.slice(0, 10)).slice(5);
              return (
                <g key={p.dateUtc}>
                  {mode === 'efficiency' && (
                    <circle cx={x} cy={getY(p.efficiencyPercent)} r={4} fill="var(--color-primary, #2563eb)">
                      <title>{`${label}: Efficiency ${p.efficiencyPercent.toFixed(1)}% (${p.totalTasksCompleted} tasks)`}</title>
                    </circle>
                  )}
                  {p.isUtilizationAvailable && (
                    <circle cx={x} cy={getY(p.utilizationPercent)} r={3.5} fill="#0f766e">
                      <title>{`${label}: Utilization ${p.utilizationPercent.toFixed(1)}%`}</title>
                    </circle>
                  )}
                  <text x={x} y={height - 10} textAnchor="middle" fontSize="10" fill="var(--text-secondary, #64748b)">
                    {label}
                  </text>
                </g>
              );
            })}
          </svg>
          <div style={{ display: 'flex', gap: '16px', fontSize: '12px', color: 'var(--text-secondary, #64748b)', marginTop: '6px' }}>
            {mode === 'efficiency' && <span><strong style={{ color: 'var(--color-primary, #2563eb)' }}>●</strong> Efficiency % (100% = Engineered Standard)</span>}
            <span><strong style={{ color: '#0f766e' }}>●</strong> Utilization % (Authoritative Schedule Only)</span>
          </div>
        </div>
      ) : (
        <div className="analytics-table-wrap" tabIndex={0} role="region" aria-label="Workforce Trend data table">
          <table className="analytics-table">
            <thead>
              <tr>
                <th>UTC Date</th>
                <th>Local Date</th>
                <th>Calendar</th>
                <th>Workers</th>
                <th>Tasks</th>
                <th>Efficiency %</th>
                <th>Utilization %</th>
                <th>Idle (min)</th>
              </tr>
            </thead>
            <tbody>
              {points.map((p) => (
                <tr key={p.dateUtc}>
                  <td>{p.dateUtc.slice(0, 10)}</td>
                  <td>{p.facilityLocalDate ?? '—'}</td>
                  <td>{p.calendarStatus ?? '—'}</td>
                  <td>{p.activeWorkersCount}</td>
                  <td>{p.totalTasksCompleted}</td>
                  <td>{p.efficiencyPercent.toFixed(1)}%</td>
                  <td>{p.isUtilizationAvailable ? `${p.utilizationPercent.toFixed(1)}%` : 'Unavailable'}</td>
                  <td>{p.totalIdleMinutes.toFixed(1)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </div>
  );
};
