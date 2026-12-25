import React from 'react';

interface WorkforceTimeBreakdownSvgProps {
  title: string;
  hasAuthoritativeSchedule: boolean;
  shiftMinutesSource?: string | null;
  totalShiftMinutes: number;
  productiveMinutes: number;
  authorizedBreakMinutes: number;
  idleMinutes: number;
  unobservedMinutes: number | null;
  overtimeMinutes: number | null;
  testId?: string;
}

export const WorkforceTimeBreakdownSvg: React.FC<WorkforceTimeBreakdownSvgProps> = ({
  title,
  hasAuthoritativeSchedule,
  shiftMinutesSource,
  totalShiftMinutes,
  productiveMinutes,
  authorizedBreakMinutes,
  idleMinutes,
  unobservedMinutes,
  overtimeMinutes,
  testId = 'workforce-time-breakdown-svg',
}) => {
  const denom = hasAuthoritativeSchedule && totalShiftMinutes > 0
    ? Math.max(totalShiftMinutes, productiveMinutes + authorizedBreakMinutes + idleMinutes)
    : Math.max(1, productiveMinutes + authorizedBreakMinutes + idleMinutes);

  const segments = [
    { key: 'productive', label: 'Productive Time', mins: productiveMinutes, color: '#2563eb' },
    { key: 'break', label: 'Authorized Break', mins: authorizedBreakMinutes, color: '#64748b' },
    { key: 'idle', label: 'Non-Break Idle', mins: idleMinutes, color: '#d97706' },
    ...(hasAuthoritativeSchedule && (unobservedMinutes ?? 0) > 0
      ? [{ key: 'unobserved', label: 'Unobserved / Missing', mins: unobservedMinutes ?? 0, color: '#cbd5e1' }]
      : []),
    ...(hasAuthoritativeSchedule && (overtimeMinutes ?? 0) > 0
      ? [{ key: 'overtime', label: 'Overtime', mins: overtimeMinutes ?? 0, color: '#0f766e' }]
      : []),
  ];

  let cursor = 0;

  return (
    <div className="analytics-panel" data-testid={testId}>
      <div className="analytics-panel-header">
        <div>
          <h3>{title}</h3>
          <p className="analytics-panel-subtitle">
            {hasAuthoritativeSchedule
              ? `Authoritative schedule (${shiftMinutesSource ?? 'Configured'}): ${totalShiftMinutes.toFixed(0)} min shift. Unobserved time is never classified as idle.`
              : 'Schedule unavailable: utilization denominator is not fabricated. Observed task, break, and idle minutes are shown truthfully.'}
          </p>
        </div>
      </div>

      <svg
        viewBox="0 0 600 36"
        role="img"
        aria-label={`${title} time breakdown bar`}
        style={{ width: '100%', height: '36px', display: 'block', borderRadius: '6px', overflow: 'hidden' }}
      >
        <rect x={0} y={0} width={600} height={36} fill="#f1f5f9" />
        {segments.map((seg) => {
          const w = Math.max(0, (seg.mins / denom) * 600);
          const x = cursor;
          cursor += w;
          if (w <= 0) return null;
          return (
            <rect key={seg.key} x={x} y={0} width={w} height={36} fill={seg.color}>
              <title>{`${seg.label}: ${seg.mins.toFixed(1)} min`}</title>
            </rect>
          );
        })}
      </svg>

      <div style={{ display: 'flex', flexWrap: 'wrap', gap: '12px', marginTop: '10px', fontSize: '12px' }}>
        {segments.map((seg) => (
          <span key={seg.key} style={{ display: 'inline-flex', alignItems: 'center', gap: '6px' }}>
            <span style={{ width: '10px', height: '10px', borderRadius: '2px', background: seg.color, display: 'inline-block' }} />
            <strong>{seg.label}:</strong> {seg.mins.toFixed(1)} min
          </span>
        ))}
      </div>
    </div>
  );
};
