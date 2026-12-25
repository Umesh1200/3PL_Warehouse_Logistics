import React from 'react';
import { AppIcon, AppIconName } from './AppIcon';
import { Badge, type Tone } from '../ui';

export interface StatusBadgeProps {
  label: string;
  variant?: 'success' | 'warning' | 'danger' | 'info' | 'primary' | 'secondary' | string;
  icon?: AppIconName | string;
  className?: string;
  style?: React.CSSProperties;
}

const VARIANT_TO_TONE: Record<string, Tone> = {
  success: 'success',
  warning: 'warning',
  danger: 'danger',
  info: 'info',
  primary: 'info',
  secondary: 'neutral',
};

export const StatusBadge: React.FC<StatusBadgeProps> = ({
  label,
  variant = 'secondary',
  icon,
  className = '',
  style,
}) => {
  const tone: Tone = VARIANT_TO_TONE[variant] ?? 'neutral';

  return (
    <span style={style} className={className || undefined}>
      <Badge tone={tone} dot={!icon}>
        {icon && <AppIcon name={icon} size="xs" className="badge-icon" />}
        {label}
      </Badge>
    </span>
  );
};
