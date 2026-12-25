import React, { useId } from 'react';
import {
  Area,
  AreaChart,
  Bar,
  BarChart,
  ResponsiveContainer,
  Tooltip,
} from 'recharts';
import { Badge, type Tone } from './Display';
import { cn } from '../../lib/cn';

export interface KpiTrendPoint {
  label: string;
  value: number;
}

export interface KpiDelta {
  label: string;
  tone?: Tone;
}

export type KpiEvidenceState = 'live' | 'missing' | 'stale' | 'zero' | 'restricted';

export interface KpiStatCardProps {
  label: string;
  value?: string | number;
  unit?: string;
  subtitle?: string;
  delta?: KpiDelta;
  chartType?: 'sparkline' | 'bars';
  trendSeries?: KpiTrendPoint[];
  evidenceState?: KpiEvidenceState;
  testId?: string;
  restrictedTestId?: string;
  className?: string;
}

const CHART_COLOR_BY_STATE: Record<KpiEvidenceState, string> = {
  live: '#2563EB',
  stale: '#D97706',
  zero: '#0284C7',
  missing: '#CBD5E1',
  restricted: '#94A3B8',
};

const MiniTooltip: React.FC<{ active?: boolean; payload?: Array<{ value?: number }>; label?: string }> = ({
  active,
  payload,
  label,
}) => {
  if (!active || !payload || payload.length === 0) return null;
  const point = payload[0];
  return (
    <div
      style={{
        background: '#0B1B3D',
        color: '#FFFFFF',
        padding: '4px 8px',
        borderRadius: 6,
        fontSize: 11,
        fontWeight: 500,
        boxShadow: '0 6px 16px -4px rgba(11, 27, 61, 0.35)',
        fontVariantNumeric: 'tabular-nums',
      }}
    >
      {label && <span style={{ color: '#94A3B8', marginRight: 6 }}>{label}</span>}
      <span>{point.value}</span>
    </div>
  );
};

export const KpiStatCard: React.FC<KpiStatCardProps> = ({
  label,
  value,
  unit,
  subtitle,
  delta,
  chartType = 'sparkline',
  trendSeries,
  evidenceState = 'live',
  testId,
  restrictedTestId,
  className,
}) => {
  const gradId = `kpi-grad-${useId().replace(/[^a-zA-Z0-9_-]/g, '')}`;
  const isRestricted = evidenceState === 'restricted';
  const isMissing = evidenceState === 'missing';
  const canRenderChart =
    !isRestricted && !isMissing && Array.isArray(trendSeries) && trendSeries.length >= 2;
  const strokeColor = CHART_COLOR_BY_STATE[evidenceState] || '#2563EB';
  const barFill = evidenceState === 'stale' ? '#D97706' : '#0284C7';

  return (
    <div
      className={cn(
        'ui-kpi-card',
        isRestricted && 'is-restricted',
        isMissing && 'is-missing',
        className,
      )}
      data-testid={testId}
      data-evidence-state={evidenceState}
    >
      <div className="ui-kpi-card-head">
        <span className="kpi-label ui-kpi-card-label">{label}</span>
        {delta && !isRestricted && !isMissing && (
          <Badge tone={delta.tone ?? 'info'} className="ui-kpi-card-delta">
            {delta.label}
          </Badge>
        )}
      </div>

      {isRestricted ? (
        <div className="kpi-value-row ui-kpi-card-value-row">
          <span data-testid={restrictedTestId}>
            <Badge tone="info" dot>
              Restricted
            </Badge>
          </span>
        </div>
      ) : isMissing ? (
        <div className="kpi-value-row ui-kpi-card-value-row">
          <span className="kpi-value is-unavailable ui-kpi-card-value" aria-label="Unavailable">
            —
          </span>
          {unit && <span className="kpi-unit ui-kpi-card-unit">{unit}</span>}
        </div>
      ) : (
        <div className="kpi-value-row ui-kpi-card-value-row">
          <span className="kpi-value ui-kpi-card-value ds-tabular">
            {evidenceState === 'zero' && value === undefined ? '0' : value}
          </span>
          {unit && <span className="kpi-unit ui-kpi-card-unit">{unit}</span>}
        </div>
      )}

      {subtitle && <p className="kpi-subtitle ui-kpi-card-sub">{subtitle}</p>}

      {canRenderChart && (
        <div className="ui-kpi-card-chart" aria-hidden="true">
          {(() => {
            const chartEl =
              chartType === 'bars' ? (
                <BarChart data={trendSeries} width={140} height={36} margin={{ top: 4, right: 0, bottom: 0, left: 0 }}>
                  <Tooltip content={<MiniTooltip />} cursor={{ fill: 'rgba(37, 99, 235, 0.08)' }} />
                  <Bar dataKey="value" fill={barFill} radius={[3, 3, 0, 0]} maxBarSize={14} isAnimationActive={false} />
                </BarChart>
              ) : (
                <AreaChart data={trendSeries} width={140} height={36} margin={{ top: 4, right: 2, bottom: 0, left: 2 }}>
                  <defs>
                    <linearGradient id={gradId} x1="0" y1="0" x2="0" y2="1">
                      <stop offset="0%" stopColor={strokeColor} stopOpacity={0.22} />
                      <stop offset="100%" stopColor={strokeColor} stopOpacity={0.0} />
                    </linearGradient>
                  </defs>
                  <Tooltip content={<MiniTooltip />} />
                  <Area
                    type="monotone"
                    dataKey="value"
                    stroke={strokeColor}
                    strokeWidth={2}
                    fill={`url(#${gradId})`}
                    dot={false}
                    activeDot={{ r: 3, fill: strokeColor, stroke: '#FFFFFF', strokeWidth: 1.5 }}
                    isAnimationActive={false}
                  />
                </AreaChart>
              );

            return typeof ResizeObserver !== 'undefined' ? (
              <ResponsiveContainer width="100%" height={36}>
                {chartEl}
              </ResponsiveContainer>
            ) : (
              chartEl
            );
          })()}
        </div>
      )}
    </div>
  );
};
