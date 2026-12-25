import React from 'react';
import { FacilityBottleneckAnalysisDto, DockYardOperationalStatusDto } from '../../types/controlTower';
import { AppIcon } from '../common/AppIcon';
import { Badge, Button } from '../ui';

export interface BottlenecksCardProps {
  bottlenecks: FacilityBottleneckAnalysisDto | null;
  loadingBottlenecks: boolean;
  bottlenecksError: string | null;
  dockYard: DockYardOperationalStatusDto | null;
  loadingDockYard: boolean;
  dockYardError: string | null;
  isRestricted: boolean;
  onRetryBottlenecks?: () => void;
  onRetryDockYard?: () => void;
}

export const BottlenecksCard: React.FC<BottlenecksCardProps> = ({
  bottlenecks,
  loadingBottlenecks,
  bottlenecksError,
  dockYard,
  loadingDockYard,
  dockYardError,
  isRestricted,
  onRetryBottlenecks,
  onRetryDockYard,
}) => {
  if (isRestricted) {
    return null;
  }

  if (!loadingBottlenecks && !loadingDockYard && !bottlenecks && !dockYard) {
    if (bottlenecksError || dockYardError) {
      return (
        <div className="bottlenecks-card is-error" role="region" aria-label="Operational Flow Diagnostics Error">
          <div className="ct-inline-error-row">
            <div>
              <h4 className="ct-inline-error-title">
                <AppIcon name="AlertTriangle" size="xs" color="danger" />
                <span>Auxiliary Telemetry Unavailable</span>
              </h4>
              <p className="ct-inline-error-desc">
                {bottlenecksError || dockYardError}
              </p>
            </div>
            <div className="ct-inline-actions">
              {onRetryBottlenecks && onRetryDockYard ? (
                <Button
                  variant="secondary"
                  size="sm"
                  onClick={() => {
                    onRetryBottlenecks();
                    onRetryDockYard();
                  }}
                  aria-label="Retry All Auxiliary Diagnostics"
                  leftIcon={<AppIcon name="RefreshCw" size="xs" />}
                >
                  Retry All Auxiliary Diagnostics
                </Button>
              ) : onRetryBottlenecks ? (
                <Button variant="secondary" size="sm" onClick={onRetryBottlenecks} leftIcon={<AppIcon name="RefreshCw" size="xs" />}>
                  Retry Bottlenecks
                </Button>
              ) : onRetryDockYard ? (
                <Button variant="secondary" size="sm" onClick={onRetryDockYard} leftIcon={<AppIcon name="RefreshCw" size="xs" />}>
                  Retry Yard
                </Button>
              ) : null}
            </div>
          </div>
        </div>
      );
    }
    return null;
  }

  if (loadingBottlenecks && loadingDockYard && !bottlenecks && !dockYard) {
    return (
      <div className="bottlenecks-card" data-testid="bottlenecks-card" aria-label="Loading Bottleneck Diagnostics">
        <div className="skeleton-line" style={{ width: '30%', marginBottom: '14px' }} />
        <div className="bottlenecks-stages-grid">
          {[1, 2, 3, 4].map((i) => (
            <div key={i} className="stage-pill Normal">
              <div className="skeleton-line" style={{ width: '50%' }} />
              <div className="skeleton-line" style={{ width: '80%' }} />
            </div>
          ))}
        </div>
      </div>
    );
  }

  const stages = bottlenecks
    ? [
        { num: 1, label: 'Receiving Inflow', data: bottlenecks.receivingCongestion },
        { num: 2, label: 'Picking Backlog', data: bottlenecks.pickingBacklog },
        { num: 3, label: 'Packing Buffer', data: bottlenecks.packingDelays },
        { num: 4, label: 'Dispatch Staging', data: bottlenecks.dispatchDelays },
      ]
    : [];

  const allStagesUnverified =
    stages.length > 0 && stages.every((st) => st.data?.hasOperationalEvidence === false);
  const noHealthEvidence =
    Boolean(bottlenecks) &&
    (allStagesUnverified ||
      (bottlenecks!.hasCompleteStageEvidence === false && (bottlenecks!.verifiedStageCount ?? 0) === 0));
  const partialHealthEvidence =
    Boolean(bottlenecks) && !noHealthEvidence && bottlenecks!.hasCompleteStageEvidence === false;

  const renderHealthBadge = () => {
    if (!bottlenecks) return null;
    if (noHealthEvidence) {
      return (
        <span data-testid="facility-health-unavailable">
          <Badge tone="warning" dot>
            Health Unavailable
          </Badge>
        </span>
      );
    }
    if (partialHealthEvidence) {
      return (
        <Badge tone="warning" dot>
          Facility Health: {bottlenecks.overallHealthScore}/100 (Partial)
        </Badge>
      );
    }
    const tone =
      bottlenecks.overallHealthScore >= 90
        ? 'success'
        : bottlenecks.overallHealthScore >= 70
          ? 'warning'
          : 'danger';
    return (
      <Badge tone={tone} dot>
        Facility Health: {bottlenecks.overallHealthScore}/100
      </Badge>
    );
  };

  const dockUnavailable = dockYard?.hasSnapshotEvidence === false;

  return (
    <section className="bottlenecks-card" aria-label="Operational Flow Diagnostics" data-testid="bottlenecks-card">
      <div className="bottlenecks-header">
        <div className="bottlenecks-title-wrap">
          <h3 className="bottlenecks-title">
            <AppIcon name="Activity" size="sm" color="primary" />
            <span>Flow Velocity &amp; Bottleneck Diagnostics</span>
          </h3>
          {bottlenecks?.facilityLocalDate && (
            <Badge tone="neutral">
              {bottlenecks.facilityLocalDate} ({bottlenecks.facilityTimezone || 'UTC'})
            </Badge>
          )}
        </div>
        {renderHealthBadge()}
      </div>

      {loadingBottlenecks && (
        <div className="bottlenecks-stages-grid">
          {[1, 2, 3, 4].map((i) => (
            <div key={i} className="stage-pill Normal">
              <div className="skeleton-line" style={{ width: '50%' }} />
              <div className="skeleton-line" style={{ width: '80%' }} />
            </div>
          ))}
        </div>
      )}

      {bottlenecksError && !loadingBottlenecks && (
        <div className="ct-stage-error">
          <span>Bottleneck diagnostics error: {bottlenecksError}</span>
          {onRetryBottlenecks && (
            <Button variant="secondary" size="sm" onClick={onRetryBottlenecks}>
              Retry
            </Button>
          )}
        </div>
      )}

      {bottlenecks && !loadingBottlenecks && (
        <div className="bottlenecks-stages-grid">
          {stages.map((st) => {
            const sev = st.data?.severity || 'Normal';
            const unverified = st.data?.hasOperationalEvidence === false;
            const isEstimated = !unverified && st.data?.availabilityStatus === 'Estimated';
            const pillState = unverified ? 'Unverified' : sev;
            return (
              <div key={st.num} className={`stage-pill ${pillState}`} title={st.data?.summaryMessage || ''}>
                <div className="stage-head">
                  <span className="stage-index">{st.num}</span>
                  <span className="stage-name">{st.label}</span>
                </div>
                <div className="stage-status-row">
                  <span className="stage-status-label">
                    {unverified ? 'No data' : isEstimated ? `${sev} (Estimated)` : sev}
                  </span>
                  <span className="stage-queue ct-tabular">
                    Queue: <strong>{unverified ? '—' : st.data?.queueDepth ?? 0}</strong>
                  </span>
                </div>
                {st.data && (st.data.metricValue > 0 || unverified) && (
                  <div className="stage-meta">
                    {unverified ? st.data.summaryMessage : `${st.data.metricValue} ${st.data.metricUnit}`}
                  </div>
                )}
              </div>
            );
          })}
        </div>
      )}

      {loadingDockYard && (
        <div className="ct-dock-strip">
          <div className="skeleton-line" style={{ width: '70%' }} />
        </div>
      )}

      {dockYardError && !loadingDockYard && (
        <div className="ct-dock-strip is-error">
          <span>Dock &amp; Yard telemetry: {dockYardError}</span>
          {onRetryDockYard && (
            <Button variant="secondary" size="sm" onClick={onRetryDockYard}>
              Retry Yard
            </Button>
          )}
        </div>
      )}

      {dockYard && !loadingDockYard && (
        <div className="ct-dock-strip ct-tabular">
          <span>
            Trucks at Dock: <strong>{dockUnavailable ? '—' : dockYard.trucksAtDockCount}</strong>
          </span>
          <span>
            Waiting in Yard: <strong>{dockUnavailable ? '—' : dockYard.trucksWaitingInYardCount}</strong>
          </span>
          <span>
            Yard Spots Occupied:{' '}
            <strong>
              {dockUnavailable
                ? '—'
                : `${dockYard.occupiedYardSpotsCount} / ${dockYard.totalYardSpotsCount} (${dockYard.yardOccupancyPercent}%)`}
            </strong>
          </span>
          <span>
            Avg Turn Time: <strong>{dockUnavailable ? '—' : `${dockYard.averageTotalTurnTimeMinutes}m`}</strong>
          </span>
          {dockUnavailable && <Badge tone="neutral">No dock/yard snapshot</Badge>}
        </div>
      )}
    </section>
  );
};
