import React, { useState, useEffect } from 'react';
import { FacilityDto, CurrentUserDto } from '../../types/auth';
import warehouseHeroBg from '../../assets/warehouse-hero-bg.jpg';
import { AppIcon } from '../common/AppIcon';
import { Alert, Badge, Button } from '../ui';
import { formatTime } from '../../utils/formatters';

export type TelemetryFreshnessStatus = 'live' | 'partial' | 'unavailable' | 'refreshing' | 'stale' | 'error' | 'restricted';

export interface ControlTowerHeaderProps {
  user: CurrentUserDto | null;
  activeFacility: FacilityDto | null;
  onRefresh: () => void;
  isRefreshing: boolean;
  lastSuccessfulSync: Date | null;
  backendAsOfUtc: string | null;
  telemetryStatus: TelemetryFreshnessStatus;
  autoRefresh: boolean;
  onToggleAutoRefresh: () => void;
}

export const ControlTowerHeader: React.FC<ControlTowerHeaderProps> = ({
  user,
  activeFacility,
  onRefresh,
  isRefreshing,
  lastSuccessfulSync,
  backendAsOfUtc,
  telemetryStatus,
  autoRefresh,
  onToggleAutoRefresh,
}) => {
  const [currentTime, setCurrentTime] = useState<string>('');

  useEffect(() => {
    const updateTime = () => {
      const now = new Date();
      setCurrentTime(
        formatTime(now, {
          timeZone: activeFacility?.timezone,
          countryCode: activeFacility?.countryCode,
        })
      );
    };
    updateTime();
    const interval = setInterval(updateTime, 1000);
    return () => clearInterval(interval);
  }, [activeFacility?.timezone, activeFacility?.countryCode]);

  const renderFreshnessBadge = () => {
    switch (telemetryStatus) {
      case 'refreshing':
        return (
          <Badge tone="info">
            <AppIcon name="RefreshCw" size="xs" color="info" className="spinning" />
            <span>Refreshing…</span>
          </Badge>
        );
      case 'live':
        return (
          <Badge tone="success" dot>
            Live Snapshot
          </Badge>
        );
      case 'partial':
        return (
          <Badge tone="info" dot>
            Partial Projections
          </Badge>
        );
      case 'unavailable':
        return (
          <Badge tone="warning" dot>
            Projections Unavailable
          </Badge>
        );
      case 'stale':
        return (
          <Badge tone="warning" dot>
            Snapshot Stale (Sync Required)
          </Badge>
        );
      case 'error':
        return (
          <Badge tone="danger" dot>
            Telemetry Offline
          </Badge>
        );
      case 'restricted':
        return (
          <Badge tone="neutral" dot>
            Operational Mode
          </Badge>
        );
    }
  };

  return (
    <div className="ct-header-stack">
      <section
        className="control-tower-header"
        aria-label="Control Tower Operational Telemetry"
        style={{ '--ct-hero-bg': `url(${warehouseHeroBg})` } as React.CSSProperties}
      >
        <div className="ct-header-left">
          <div className="ct-title-row">
            <h2 className="ct-title">Enterprise Control Tower</h2>
            {renderFreshnessBadge()}
            {user && (
              <span className="ct-welcome">
                Welcome back, {user.firstName} {user.lastName}
              </span>
            )}
          </div>
          <div className="ct-facility-meta">
            <span>
              Active Facility:{' '}
              <strong>
                {activeFacility ? `${activeFacility.facilityCode} — ${activeFacility.name}` : 'Unassigned facility'}
              </strong>
            </span>
            {activeFacility?.timezone && (
              <>
                <span className="ct-meta-sep" aria-hidden="true">&middot;</span>
                <span>
                  Timezone: <strong>{activeFacility.timezone}</strong>
                </span>
              </>
            )}
            {user?.companyName && (
              <>
                <span className="ct-meta-sep" aria-hidden="true">&middot;</span>
                <span>
                  Tenant: <strong>{user.companyName}</strong>
                </span>
              </>
            )}
            {backendAsOfUtc && (
              <>
                <span className="ct-meta-sep" aria-hidden="true">&middot;</span>
                <span>
                  Backend As-Of:{' '}
                  <strong className="ct-tabular">
                    {formatTime(backendAsOfUtc, {
                      timeZone: activeFacility?.timezone,
                      countryCode: activeFacility?.countryCode,
                    })}
                  </strong>
                </span>
              </>
            )}
            <span className="ct-meta-sep" aria-hidden="true">&middot;</span>
            {lastSuccessfulSync ? (
              <span className="ct-sync-ok ct-tabular">
                Last Synchronized:{' '}
                {formatTime(lastSuccessfulSync, {
                  timeZone: activeFacility?.timezone,
                  countryCode: activeFacility?.countryCode,
                })}
              </span>
            ) : (
              <span className="ct-sync-missing">
                Snapshot Not Synchronized
              </span>
            )}
          </div>
        </div>

        <div className="ct-header-right">
          <div className="ct-clock-widget" aria-label="Current Operating Time">
            <span className="ct-clock-label">Shift clock</span>
            <span className="ct-clock-time">{currentTime || '--:--:--'}</span>
          </div>

          <div className="ct-header-actions">
            <Button
              variant="secondary"
              size="sm"
              className="ct-refresh-btn"
              onClick={onToggleAutoRefresh}
              title={autoRefresh ? 'Disable automatic polling' : 'Enable 60s automatic polling'}
              aria-label={autoRefresh ? 'Auto: 60s — disable 60s auto-refresh' : 'Auto: Off — enable 60s auto-refresh'}
              leftIcon={<AppIcon name="Clock" size="xs" />}
            >
              Auto: {autoRefresh ? '60s' : 'Off'}
            </Button>

            <Button
              variant="primary"
              size="sm"
              className="ct-refresh-btn"
              onClick={onRefresh}
              disabled={isRefreshing}
              aria-label={isRefreshing ? 'Updating... — refresh operational metrics' : 'Sync Now — refresh operational metrics'}
              leftIcon={<AppIcon name="RefreshCw" size="xs" color="inverse" className={isRefreshing ? 'spinning' : ''} />}
            >
              {isRefreshing ? 'Updating...' : 'Sync Now'}
            </Button>
          </div>
        </div>
      </section>

      {telemetryStatus === 'unavailable' && (
        <div className="ct-unavailable-alert" data-testid="ct-projections-unavailable-banner">
          <Alert tone="warning">
            <div className="ct-alert-row">
              <span>
                <strong>Projections unavailable:</strong> No snapshot has been computed for{' '}
                {activeFacility ? `${activeFacility.facilityCode}` : 'this facility'}. Unavailable KPI figures display{' '}
                <strong>—</strong> rather than zero.
              </span>
              <Button variant="secondary" size="sm" onClick={onRefresh} disabled={isRefreshing}>
                Retry sync
              </Button>
            </div>
          </Alert>
        </div>
      )}
    </div>
  );
};
