import React from 'react';
import { AppIcon } from '../common/AppIcon';

export interface AnalyticsKpiCardProps {
  title: string;
  value: string | number | null | undefined;
  unit?: string;
  subtitle?: string;
  definition?: string;
  tone?: 'default' | 'success' | 'warning' | 'danger' | 'info';
  unavailableLabel?: string;
  testId?: string;
}

export const AnalyticsKpiCard: React.FC<AnalyticsKpiCardProps> = ({
  title,
  value,
  unit,
  subtitle,
  definition,
  tone = 'default',
  unavailableLabel = 'Unavailable',
  testId,
}) => {
  const isUnavailable = value === null || value === undefined || value === '';

  return (
    <div
      className={`analytics-kpi-card${tone !== 'default' ? ` tone-${tone}` : ''}`}
      data-testid={testId}
      title={definition}
    >
      <div className="analytics-kpi-header">
        <span>{title}</span>
        {definition && <AppIcon name="Info" size={14} />}
      </div>
      <div className={`analytics-kpi-value${isUnavailable ? ' unavailable' : ''}`}>
        {isUnavailable ? unavailableLabel : `${value}${unit ? ` ${unit}` : ''}`}
      </div>
      {subtitle && <div className="analytics-kpi-sub">{subtitle}</div>}
    </div>
  );
};
