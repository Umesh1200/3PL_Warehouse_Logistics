import React, { useState } from 'react';

export interface HorizontalBarItem {
  id: string;
  label: string;
  value: number;
  displayValue: string;
  percent?: number;
  color?: string;
  secondaryText?: string;
}

export interface HorizontalBarChartProps {
  title: string;
  subtitle?: string;
  items: HorizontalBarItem[];
  emptyMessage?: string;
  testId?: string;
}

export const HorizontalBarChart: React.FC<HorizontalBarChartProps> = ({
  title,
  subtitle,
  items,
  emptyMessage = 'No data available for chart.',
  testId = 'horizontal-bar-chart',
}) => {
  const [showTable, setShowTable] = useState(false);
  const maxVal = items.reduce((m, it) => Math.max(m, it.value), 0);

  return (
    <div className="analytics-panel" data-testid={testId}>
      <div className="analytics-panel-header">
        <div>
          <h3>{title}</h3>
          {subtitle && <div className="analytics-panel-subtitle">{subtitle}</div>}
        </div>
        {items.length > 0 && (
          <button
            type="button"
            className="spatial-chip"
            onClick={() => setShowTable((v) => !v)}
            aria-pressed={showTable}
          >
            {showTable ? 'Chart View' : 'Table Equivalent'}
          </button>
        )}
      </div>

      {items.length === 0 ? (
        <div className="analytics-panel-subtitle">{emptyMessage}</div>
      ) : showTable ? (
        <div className="analytics-table-wrap" tabIndex={0} role="region" aria-label="Horizontal Bar Chart data table">
          <table className="analytics-table">
            <thead>
              <tr>
                <th>Category</th>
                <th>Value</th>
                <th>Share</th>
              </tr>
            </thead>
            <tbody>
              {items.map((it) => (
                <tr key={it.id}>
                  <td>{it.label}</td>
                  <td>{it.displayValue}</td>
                  <td>{it.percent !== undefined ? `${it.percent.toFixed(1)}%` : '—'}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      ) : (
        <div className="hbar-list" role="list" aria-label={title}>
          {items.map((it) => {
            const widthPct = it.percent !== undefined ? Math.min(100, Math.max(0, it.percent)) : maxVal > 0 ? (it.value / maxVal) * 100 : 0;
            return (
              <div key={it.id} className="hbar-row" role="listitem">
                <div className="hbar-label-row">
                  <span>
                    <strong>{it.label}</strong>
                    {it.secondaryText && <span className="analytics-panel-subtitle"> — {it.secondaryText}</span>}
                  </span>
                  <span>{it.displayValue}</span>
                </div>
                <div className="hbar-track" aria-hidden="true">
                  <div
                    className="hbar-fill"
                    style={{
                      width: `${widthPct}%`,
                      backgroundColor: it.color ?? 'var(--brand-primary)',
                    }}
                  />
                </div>
              </div>
            );
          })}
        </div>
      )}
    </div>
  );
};
