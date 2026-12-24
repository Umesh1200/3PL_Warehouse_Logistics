import React from 'react';
import { ControlTowerSummaryDto } from '../../types/controlTower';
import { TelemetryFreshnessStatus } from './ControlTowerHeader';
import { AppIcon } from '../common/AppIcon';
import { Badge, Button } from '../ui';
import { formatNumber } from '../../utils/formatters';

export interface KpiMetricsGridProps {
  summary: ControlTowerSummaryDto | null;
  isLoading: boolean;
  isRestricted: boolean;
  error: string | null;
  telemetryStatus?: TelemetryFreshnessStatus;
  onRetry?: () => void;
}

export const KpiMetricsGrid: React.FC<KpiMetricsGridProps> = ({
  summary,
  isLoading,
  isRestricted,
  error,
  telemetryStatus,
  onRetry,
}) => {
  if (isRestricted) {
    return (
      <div className="kpi-permission-banner" role="region" aria-label="KPI Metrics Permission Required">
        <AppIcon name="ShieldCheck" size="lg" color="muted" />
        <h4>Executive Analytics Restricted</h4>
        <p>
          High-level warehouse throughput and capacity KPIs require <code>analytics:control-tower:view</code> authorization.
          Floor execution queues and assigned tasks remain fully accessible below.
        </p>
      </div>
    );
  }

  if (error) {
    return (
      <div className="kpi-permission-banner is-error" role="region" aria-label="KPI Metrics Load Error">
        <AppIcon name="AlertTriangle" size="lg" color="danger" />
        <h4>Failed to load warehouse metrics</h4>
        <p>{error}</p>
        {onRetry && (
          <Button variant="secondary" size="sm" onClick={onRetry} leftIcon={<AppIcon name="RefreshCw" size="xs" />}>
            Retry Metrics
          </Button>
        )}
      </div>
    );
  }

  if (isLoading || !summary) {
    return (
      <div className="ct-kpi-band" role="status" aria-label="Loading KPI Metrics">
        {[1, 2, 3, 4, 5, 6].map((i) => (
          <div key={i} className="ct-kpi-cell">
            <div className="skeleton-line" style={{ width: '58%', height: '12px' }} />
            <div className="skeleton-line skeleton-kpi" />
            <div className="skeleton-line" style={{ width: '74%', height: '12px' }} />
          </div>
        ))}
      </div>
    );
  }

  const isProductivityUnavailable =
    telemetryStatus === 'unavailable' || summary.hasProductivityEvidence === false;
  const isCapacityUnavailable =
    telemetryStatus === 'unavailable' || summary.hasCapacityEvidence === false;

  return (
    <div className="ct-kpi-band" role="region" aria-label="Operational KPI Metrics">
      {/* 1. Inbound Pallets */}
      <div className="ct-kpi-cell" data-testid="kpi-inbound-pallets">
        <span className="kpi-label">Inbound Pallets</span>
        <div className="kpi-value-row">
          {isProductivityUnavailable ? (
            <span className="kpi-value is-unavailable" aria-label="Unavailable">—</span>
          ) : (
            <span className="kpi-value">{formatNumber(summary.inboundPalletsReceivedToday)}</span>
          )}
          <span className="kpi-unit">pallets</span>
        </div>
        <p className="kpi-subtitle">
          {isProductivityUnavailable
            ? 'Snapshot unavailable'
            : summary.returnsInspectedToday > 0
              ? `${summary.returnsInspectedToday} returns inspected today`
              : 'Receiving docks active today'}
        </p>
      </div>

      {/* 2. Putaway Completed */}
      <div className="ct-kpi-cell" data-testid="kpi-putaway-completed">
        <span className="kpi-label">Directed Putaway</span>
        <div className="kpi-value-row">
          {isProductivityUnavailable ? (
            <span className="kpi-value is-unavailable" aria-label="Unavailable">—</span>
          ) : (
            <span className="kpi-value">{formatNumber(summary.putawayCompletedToday)}</span>
          )}
          <span className="kpi-unit">tasks</span>
        </div>
        <p className="kpi-subtitle">
          {isProductivityUnavailable ? 'Snapshot unavailable' : 'Confirmed to primary racks'}
        </p>
      </div>

      {/* 3. Units Picked & Cartons Packed */}
      <div className="ct-kpi-cell" data-testid="kpi-units-picked">
        <span className="kpi-label">Fulfillment Picking</span>
        <div className="kpi-value-row">
          {isProductivityUnavailable ? (
            <span className="kpi-value is-unavailable" aria-label="Unavailable">—</span>
          ) : (
            <span className="kpi-value">{formatNumber(summary.unitsPickedToday)}</span>
          )}
          <span className="kpi-unit">units</span>
        </div>
        <p className="kpi-subtitle">
          {isProductivityUnavailable
            ? 'Snapshot unavailable'
            : `${formatNumber(summary.cartonsPackedToday)} cartons packed`}
        </p>
      </div>

      {/* 4. Outbound Orders Dispatched */}
      <div className="ct-kpi-cell" data-testid="kpi-orders-dispatched">
        <span className="kpi-label">Outbound Dispatch</span>
        <div className="kpi-value-row">
          {isProductivityUnavailable ? (
            <span className="kpi-value is-unavailable" aria-label="Unavailable">—</span>
          ) : (
            <span className="kpi-value">{formatNumber(summary.ordersDispatchedToday)}</span>
          )}
          <span className="kpi-unit">orders</span>
        </div>
        <p className="kpi-subtitle">
          {isProductivityUnavailable
            ? 'Snapshot unavailable'
            : `${formatNumber(summary.packagesDispatchedToday)} packages manifested`}
        </p>
      </div>

      {/* 5. Labor Velocity (Staff-only or Restricted for Clients; never 0 UPH when unavailable) */}
      <div className="ct-kpi-cell" data-testid="kpi-labor-velocity">
        <span className="kpi-label">Labor Velocity</span>
        {summary.isWorkforceTelemetryRedacted ? (
          <>
            <div className="kpi-value-row">
              <span data-testid="kpi-labor-restricted">
                <Badge tone="info" dot>Restricted</Badge>
              </span>
            </div>
            <p className="kpi-subtitle">Internal 3PL workforce telemetry is Staff-only</p>
          </>
        ) : isProductivityUnavailable ? (
          <>
            <div className="kpi-value-row">
              <span className="kpi-value is-unavailable" aria-label="Unavailable">—</span>
              <span className="kpi-unit">UPH</span>
            </div>
            <p className="kpi-subtitle">No projection recorded</p>
          </>
        ) : (
          <>
            <div className="kpi-value-row">
              <span className="kpi-value">{summary.unitsPerLaborHourToday}</span>
              <span className="kpi-unit">UPH</span>
            </div>
            <p className="kpi-subtitle">
              Avg cycle: {summary.averageFulfillmentCycleTimeHours}h ({summary.sameDayDispatchAdherencePercent}% same-day)
            </p>
          </>
        )}
      </div>

      {/* 6. Rack Utilization */}
      <div className="ct-kpi-cell" data-testid="kpi-pallet-occupancy">
        <span className="kpi-label">Rack Utilization</span>
        <div className="kpi-value-row">
          {isCapacityUnavailable ? (
            <span className="kpi-value is-unavailable" aria-label="Unavailable">—</span>
          ) : (
            <span className="kpi-value">{summary.palletPositionOccupancyPercent}%</span>
          )}
          {!isCapacityUnavailable && <span className="kpi-unit">positions</span>}
        </div>
        <p className="kpi-subtitle">
          {isCapacityUnavailable
            ? 'Snapshot missing'
            : `Cube fill: ${summary.volumetricCubeFillPercent}%`}
        </p>
      </div>
    </div>
  );
};
