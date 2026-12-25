import React from 'react';
import { ControlTowerSummaryDto, HourlyThroughputPacingDto } from '../../types/controlTower';
import { TelemetryFreshnessStatus } from './ControlTowerHeader';
import { AppIcon } from '../common/AppIcon';
import { Alert, Button } from '../ui';
import { KpiStatCard, type KpiTrendPoint } from '../ui/KpiStatCard';
import { formatNumber } from '../../utils/formatters';

function formatHourTick(utcIso: string, tz?: string): string {
  const dt = new Date(utcIso);
  if (Number.isNaN(dt.getTime())) return utcIso;
  try {
    return new Intl.DateTimeFormat('en-US', {
      timeZone: tz || 'UTC',
      hour: '2-digit',
      minute: '2-digit',
      hour12: false,
    }).format(dt);
  } catch {
    return dt.toISOString().slice(11, 16) + 'Z';
  }
}

export interface KpiMetricsGridProps {
  summary: ControlTowerSummaryDto | null;
  isLoading: boolean;
  isRestricted: boolean;
  error: string | null;
  telemetryStatus?: TelemetryFreshnessStatus;
  hourlyPacing?: HourlyThroughputPacingDto[];
  facilityTimezone?: string;
  onRetry?: () => void;
}

export const KpiMetricsGrid: React.FC<KpiMetricsGridProps> = ({
  summary,
  isLoading,
  isRestricted,
  error,
  telemetryStatus,
  hourlyPacing,
  facilityTimezone,
  onRetry,
}) => {
  if (isRestricted) {
    return (
      <div role="region" aria-label="KPI Metrics Permission Required">
        <Alert tone="info" title="Executive Analytics Restricted">
          High-level warehouse throughput and capacity KPIs require <code>analytics:control-tower:view</code> authorization.
          Floor execution queues and assigned tasks remain fully accessible below.
        </Alert>
      </div>
    );
  }

  if (error) {
    return (
      <div role="region" aria-label="KPI Metrics Load Error">
        <Alert
          tone="danger"
          title="Failed to load warehouse metrics"
          action={
            onRetry && (
              <Button variant="secondary" size="sm" onClick={onRetry} leftIcon={<AppIcon name="RefreshCw" size="xs" />}>
                Retry Metrics
              </Button>
            )
          }
        >
          {error}
        </Alert>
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
  const productivityEvidence = isProductivityUnavailable
    ? 'missing'
    : telemetryStatus === 'stale'
      ? 'stale'
      : 'live';
  const capacityEvidence = isCapacityUnavailable
    ? 'missing'
    : telemetryStatus === 'stale'
      ? 'stale'
      : 'live';

  const recentBuckets =
    Array.isArray(hourlyPacing) && hourlyPacing.length >= 2 ? hourlyPacing.slice(-8) : null;
  const pickedSeries: KpiTrendPoint[] | undefined = recentBuckets?.map((b) => ({
    label: formatHourTick(b.hourTimestampUtc, facilityTimezone),
    value: b.unitsPickedCount,
  }));
  const dispatchedSeries: KpiTrendPoint[] | undefined = recentBuckets?.map((b) => ({
    label: formatHourTick(b.hourTimestampUtc, facilityTimezone),
    value: b.ordersDispatchedCount,
  }));
  const uphSeries: KpiTrendPoint[] | undefined =
    recentBuckets && !summary.isWorkforceTelemetryRedacted
      ? recentBuckets
          .filter((b) => !b.isWorkforceTelemetryRedacted && typeof b.unitsPerLaborHour === 'number')
          .map((b) => ({
            label: formatHourTick(b.hourTimestampUtc, facilityTimezone),
            value: b.unitsPerLaborHour,
          }))
      : undefined;

  return (
    <div className="ct-kpi-band is-v2-cards" role="region" aria-label="Operational KPI Metrics">
      <KpiStatCard
        className="ct-kpi-cell"
        testId="kpi-inbound-pallets"
        label="Inbound Pallets"
        value={isProductivityUnavailable ? undefined : formatNumber(summary.inboundPalletsReceivedToday)}
        unit="pallets"
        evidenceState={productivityEvidence}
        subtitle={
          isProductivityUnavailable
            ? 'Snapshot unavailable'
            : summary.returnsInspectedToday > 0
              ? `${summary.returnsInspectedToday} returns inspected today`
              : 'Receiving docks active today'
        }
      />

      <KpiStatCard
        className="ct-kpi-cell"
        testId="kpi-putaway-completed"
        label="Directed Putaway"
        value={isProductivityUnavailable ? undefined : formatNumber(summary.putawayCompletedToday)}
        unit="tasks"
        evidenceState={productivityEvidence}
        subtitle={
          isProductivityUnavailable ? 'Snapshot unavailable' : 'Confirmed to primary racks'
        }
      />

      <KpiStatCard
        className="ct-kpi-cell"
        testId="kpi-units-picked"
        label="Fulfillment Picking"
        value={isProductivityUnavailable ? undefined : formatNumber(summary.unitsPickedToday)}
        unit="units"
        chartType="sparkline"
        trendSeries={pickedSeries}
        evidenceState={productivityEvidence}
        subtitle={
          isProductivityUnavailable
            ? 'Snapshot unavailable'
            : `${formatNumber(summary.cartonsPackedToday)} cartons packed`
        }
      />

      <KpiStatCard
        className="ct-kpi-cell"
        testId="kpi-orders-dispatched"
        label="Outbound Dispatch"
        value={isProductivityUnavailable ? undefined : formatNumber(summary.ordersDispatchedToday)}
        unit="orders"
        chartType="bars"
        trendSeries={dispatchedSeries}
        evidenceState={productivityEvidence}
        subtitle={
          isProductivityUnavailable
            ? 'Snapshot unavailable'
            : `${formatNumber(summary.packagesDispatchedToday)} packages manifested`
        }
      />

      <KpiStatCard
        className="ct-kpi-cell"
        testId="kpi-labor-velocity"
        restrictedTestId="kpi-labor-restricted"
        label="Labor Velocity"
        value={
          summary.isWorkforceTelemetryRedacted || isProductivityUnavailable
            ? undefined
            : summary.unitsPerLaborHourToday
        }
        unit={summary.isWorkforceTelemetryRedacted ? undefined : 'UPH'}
        chartType="sparkline"
        trendSeries={uphSeries}
        evidenceState={summary.isWorkforceTelemetryRedacted ? 'restricted' : productivityEvidence}
        subtitle={
          summary.isWorkforceTelemetryRedacted
            ? 'Internal 3PL workforce telemetry is Staff-only'
            : isProductivityUnavailable
              ? 'No projection recorded'
              : `Avg cycle: ${summary.averageFulfillmentCycleTimeHours}h (${summary.sameDayDispatchAdherencePercent}% same-day)`
        }
      />

      <KpiStatCard
        className="ct-kpi-cell"
        testId="kpi-pallet-occupancy"
        label="Rack Utilization"
        value={isCapacityUnavailable ? undefined : `${summary.palletPositionOccupancyPercent}%`}
        unit={isCapacityUnavailable ? undefined : 'positions'}
        evidenceState={capacityEvidence}
        subtitle={
          isCapacityUnavailable
            ? 'Snapshot missing'
            : `Cube fill: ${summary.volumetricCubeFillPercent}%`
        }
      />
    </div>
  );
};
