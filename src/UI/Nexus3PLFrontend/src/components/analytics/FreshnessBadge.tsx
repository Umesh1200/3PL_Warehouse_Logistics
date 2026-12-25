import React from 'react';
import { AppIcon } from '../common/AppIcon';
import { formatDateTime } from '../../utils/formatters';

export interface FreshnessBadgeProps {
  calculatedAtUtc: string | null | undefined;
  isStale?: boolean;
  facilityTimezone?: string | null;
  facilityLocalDate?: string | null;
  countryCode?: string | null;
  reason?: string | null;
  testId?: string;
}

export const FreshnessBadge: React.FC<FreshnessBadgeProps> = ({
  calculatedAtUtc,
  isStale,
  facilityTimezone,
  facilityLocalDate,
  countryCode,
  reason,
  testId = 'freshness-badge',
}) => {
  const missing = !calculatedAtUtc;
  const statusClass = missing ? 'missing' : isStale ? 'stale' : 'fresh';
  const label = missing
    ? 'No snapshot / calculation available'
    : isStale
      ? 'Stale (>24h)'
      : 'Fresh';

  const formattedLocal = calculatedAtUtc
    ? formatDateTime(calculatedAtUtc, {
        timeZone: facilityTimezone ?? undefined,
        countryCode: countryCode ?? undefined,
      })
    : null;

  const tooltipParts = [
    reason,
    facilityTimezone ? `Timezone: ${facilityTimezone}` : null,
    facilityLocalDate ? `Local date: ${facilityLocalDate}` : null,
  ].filter(Boolean);

  return (
    <span
      className={`freshness-badge ${statusClass}`}
      data-testid={testId}
      title={tooltipParts.length ? tooltipParts.join(' · ') : undefined}
    >
      <AppIcon name={missing ? 'AlertCircle' : isStale ? 'Clock' : 'CheckCircle2'} size={13} />
      <span>{label}</span>
      {formattedLocal && <span>· {formattedLocal}</span>}
    </span>
  );
};
