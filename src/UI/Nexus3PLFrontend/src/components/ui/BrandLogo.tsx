import React from 'react';
import logoLight from '../../assets/logo-mark.svg';
import logoDark from '../../assets/logo-mark-dark.svg';
import { cn } from '../../lib/cn';

export interface BrandLogoProps {
  /** 'dark' renders crisp white/bright-blue mark for #0B1B3D surfaces; 'light' renders Deep Navy/Royal Blue/Cyan mark. */
  variant?: 'light' | 'dark';
  /** Mark size in pixels. */
  size?: number;
  /** Render only the hexagonal N mark (e.g. collapsed 64px sidebar rail). */
  iconOnly?: boolean;
  /** Optional subtitle below wordmark. */
  subtitle?: string;
  /** Optional explicit alt text for the emblem <img> (useful for accessibility / existing tests). */
  imgAlt?: string;
  className?: string;
}

export const BrandLogo: React.FC<BrandLogoProps> = ({
  variant = 'light',
  size = 30,
  iconOnly = false,
  subtitle,
  imgAlt,
  className,
}) => {
  const isDark = variant === 'dark';
  const resolvedAlt = imgAlt ?? (iconOnly ? 'Nexus3PL' : '');

  return (
    <span className={cn('inline-flex items-center gap-2.5 min-w-0 select-none', className)}>
      <img
        src={isDark ? logoDark : logoLight}
        alt={resolvedAlt}
        aria-hidden={resolvedAlt === '' ? true : undefined}
        width={size}
        height={size}
        style={{ width: size, height: size, flexShrink: 0 }}
      />
      {!iconOnly && (
        <span className="flex flex-col leading-tight min-w-0">
          <span
            className="font-bold tracking-tight whitespace-nowrap"
            style={{
              fontSize: size >= 32 ? 16 : 15,
              color: isDark ? '#FFFFFF' : '#0B1B3D',
              letterSpacing: '-0.02em',
            }}
          >
            NEXUS
            <span style={{ color: isDark ? '#60A5FA' : '#2563EB' }}>3PL</span>
          </span>
          {subtitle && (
            <span
              className="whitespace-nowrap truncate"
              style={{
                fontSize: 10.5,
                fontWeight: 500,
                letterSpacing: '0.04em',
                color: isDark ? '#94A3B8' : '#475569',
              }}
            >
              {subtitle}
            </span>
          )}
        </span>
      )}
    </span>
  );
};
