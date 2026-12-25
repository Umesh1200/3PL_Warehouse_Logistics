import React, { useEffect, useRef, useState } from 'react';
import {
  AnalyticsKpiCard,
  FreshnessBadge,
  HorizontalBarChart,
  AnalyticsMethodologyNotice,
  AnalyticsLoadingState,
  AnalyticsEmptyState,
  AnalyticsErrorState,
} from '../../../components/analytics';
import {
  getTransportationOverview,
  recalculateTransportationAnalytics,
  type TransportationOverviewDto,
  type TransportationRecalculationResultDto,
} from '../../../services/transportationIntelligenceApi';
import { ApiError } from '../../../services/apiClient';

interface TransportationOverviewTabProps {
  facilityId: string;
  clientId: string | null;
  startDate: string;
  endDate: string;
  isClientUser: boolean;
  canRecalculate: boolean;
  refreshTick: number;
  onSelectCarrier?: (carrierCode: string) => void;
  onOverviewLoaded?: (overview: TransportationOverviewDto) => void;
}

export const TransportationOverviewTab: React.FC<TransportationOverviewTabProps> = ({
  facilityId,
  clientId,
  startDate,
  endDate,
  isClientUser,
  canRecalculate,
  refreshTick,
  onSelectCarrier,
  onOverviewLoaded,
}) => {
  const [data, setData] = useState<TransportationOverviewDto | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [localRetry, setLocalRetry] = useState(0);
  const [recalcBusy, setRecalcBusy] = useState(false);
  const [recalcBanner, setRecalcBanner] = useState<string | null>(null);
  const reqSeq = useRef(0);

  useEffect(() => {
    const controller = new AbortController();
    const seq = ++reqSeq.current;
    setLoading(true);
    setError(null);

    getTransportationOverview(
      {
        startDateUtc: startDate,
        endDateUtc: endDate,
        facilityId,
        clientId: clientId || undefined,
      },
      controller.signal,
    )
      .then((res) => {
        if (controller.signal.aborted || seq !== reqSeq.current) return;
        setData(res);
        onOverviewLoaded?.(res);
        setLoading(false);
      })
      .catch((err: unknown) => {
        if (controller.signal.aborted || seq !== reqSeq.current) return;
        if (err instanceof DOMException && err.name === 'AbortError') return;
        const msg = err instanceof ApiError ? err.message : 'Unable to load transportation overview.';
        setError(msg);
        setLoading(false);
      });

    return () => controller.abort();
  }, [facilityId, clientId, startDate, endDate, refreshTick, localRetry]);

  const handleRecalculate = async () => {
    if (!canRecalculate || isClientUser) return;
    setRecalcBusy(true);
    setRecalcBanner(null);
    try {
      const res: TransportationRecalculationResultDto = await recalculateTransportationAnalytics({
        facilityId,
        startDateUtc: startDate,
        endDateUtc: endDate,
      });
      setRecalcBanner(
        `Recalculation ${res.status}: processed ${res.complianceRecordsProcessed} SLA compliance records and ${res.costRecordsEvaluated} freight cost records.`,
      );
      setLocalRetry((n) => n + 1);
    } catch (err: unknown) {
      const msg = err instanceof ApiError ? err.message : 'Transportation recalculation failed.';
      setRecalcBanner(`Error: ${msg}`);
    } finally {
      setRecalcBusy(false);
    }
  };

  if (loading) {
    return <AnalyticsLoadingState label="Loading transportation overview and shipment performance..." />;
  }

  if (error) {
    return (
      <AnalyticsErrorState
        title="Transportation Overview Unavailable"
        message={error}
        onRetry={() => setLocalRetry((n) => n + 1)}
        testId="transport-overview-error"
      />
    );
  }

  if (!data || data.totalShipments === 0) {
    return (
      <AnalyticsEmptyState
        title="No Shipments in Observation Window"
        description={`No dispatched or pending shipments were recorded between ${startDate} and ${endDate} for the active scope.`}
        testId="transport-overview-empty"
      />
    );
  }

  const slaEvaluated = data.onTimeCount + data.lateCount;

  return (
    <div data-testid="transport-overview-tab" style={{ display: 'flex', flexDirection: 'column', gap: '20px' }}>
      <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', flexWrap: 'wrap', gap: '8px' }}>
        <div style={{ display: 'flex', gap: '8px', flexWrap: 'wrap', alignItems: 'center' }}>
          <FreshnessBadge
            calculatedAtUtc={data.calculatedAtUtc}
            isStale={data.dataFreshnessStatus === 'Stale'}
            facilityTimezone={data.facilityTimezone}
            facilityLocalDate={data.facilityLocalDate}
            countryCode={data.countryCode}
            testId="transport-freshness-badge"
          />
          <span className="analytics-context-pill" data-testid="transport-sample-pill">
            Transit Observations: <strong>n = {data.transitSampleSize}</strong>{' '}
            ({data.isStatisticallyReliable ? 'Reliable' : `< ${data.minimumSampleSize} min`})
          </span>
          {data.unknownSlaOutcomeCount > 0 && (
            <span className="analytics-context-pill" data-testid="transport-unknown-sla-pill">
              Unknown SLA Outcome: <strong>{data.unknownSlaOutcomeCount}</strong> (excluded from OTDR)
            </span>
          )}
          {data.excludedInvalidTransitCount > 0 && (
            <span className="analytics-context-pill">
              Invalid Transit Intervals Excluded: <strong>{data.excludedInvalidTransitCount}</strong>
            </span>
          )}
        </div>

        {canRecalculate && !isClientUser && (
          <button
            type="button"
            className="btn btn-secondary"
            onClick={handleRecalculate}
            disabled={recalcBusy}
            data-testid="transport-recalculate-btn"
          >
            {recalcBusy ? 'Recalculating...' : 'Recalculate Projections'}
          </button>
        )}
      </div>

      {recalcBanner && (
        <div className="analytics-notice info" data-testid="transport-recalc-banner">
          {recalcBanner}
        </div>
      )}

      {data.unknownSlaOutcomeCount > 0 && slaEvaluated === 0 && (
        <div className="analytics-notice warning" data-testid="transport-missing-sla-notice">
          <strong>SLA Policy Evidence Unavailable:</strong> {data.unknownSlaOutcomeCount} delivered shipment(s) have no governing contractual SLA commitment. Delivery evidence is preserved without fabricating OTDR.
        </div>
      )}

      {/* Primary KPI Grid */}
      <div className="analytics-kpi-grid" data-testid="transport-overview-kpis">
        <AnalyticsKpiCard
          title="On-Time Delivery Rate (OTDR)"
          value={data.onTimeDeliveryRatePercent != null ? `${data.onTimeDeliveryRatePercent.toFixed(1)}%` : null}
          unavailableLabel="Not available"
          tone={
            data.onTimeDeliveryRatePercent == null
              ? 'default'
              : data.onTimeDeliveryRatePercent >= 95
                ? 'success'
                : data.onTimeDeliveryRatePercent >= 85
                  ? 'warning'
                  : 'danger'
          }
          subtitle={
            slaEvaluated > 0
              ? `${data.onTimeCount} on-time / ${slaEvaluated} SLA-evaluated (${data.lateCount} late)`
              : 'No SLA-evaluated deliveries'
          }
          definition={data.kpiDefinitions.OTDR}
          testId="kpi-transport-otdr"
        />
        <AnalyticsKpiCard
          title="First-Attempt Delivery Rate (FADR)"
          value={data.firstAttemptDeliveryRatePercent != null ? `${data.firstAttemptDeliveryRatePercent.toFixed(1)}%` : null}
          unavailableLabel="Not available"
          tone={
            data.firstAttemptDeliveryRatePercent == null
              ? 'default'
              : data.firstAttemptDeliveryRatePercent >= 90
                ? 'success'
                : 'warning'
          }
          subtitle={
            data.firstAttemptEligibleCount > 0
              ? `${data.firstAttemptSuccessCount} / ${data.firstAttemptEligibleCount} attempt-tracked`
              : 'No attempt-tracked deliveries'
          }
          definition={data.kpiDefinitions.FADR}
          testId="kpi-transport-fadr"
        />
        <AnalyticsKpiCard
          title="Dispatched / Delivered"
          value={`${data.dispatchedCount} / ${data.deliveredCount}`}
          subtitle={`In-Transit: ${data.inTransitCount} | Pending: ${data.pendingCount}`}
          testId="kpi-transport-volumes"
        />
        <AnalyticsKpiCard
          title="Delivery Exceptions"
          value={data.deliveryExceptionCount}
          tone={data.deliveryExceptionCount > 0 ? 'warning' : 'success'}
          subtitle={
            data.deliveryExceptionRatePercent != null
              ? `Rate: ${data.deliveryExceptionRatePercent.toFixed(1)}% of dispatched`
              : 'Not available'
          }
          testId="kpi-transport-exceptions"
        />
        <AnalyticsKpiCard
          title="Median / Mean Transit"
          value={
            data.medianTransitDays != null && data.averageTransitDays != null
              ? `${data.medianTransitDays.toFixed(2)}d / ${data.averageTransitDays.toFixed(2)}d`
              : null
          }
          unavailableLabel="Not available"
          subtitle={`n = ${data.transitSampleSize} valid deliveries`}
          testId="kpi-transport-transit"
        />
      </div>

      {/* Daily Shipment Throughput Trend */}
      {data.dailyTrends.length > 0 && (
        <HorizontalBarChart
          title="Daily Shipment Dispatch & Delivery Throughput"
          subtitle="Canonical UTC dispatch dates with confirmed deliveries and on-time counts"
          items={data.dailyTrends.slice(-14).map((pt) => ({
            id: pt.dateUtc,
            label: pt.dateUtc.slice(0, 10),
            value: pt.dispatchedCount,
            displayValue: `${pt.dispatchedCount} disp / ${pt.deliveredCount} del`,
            secondaryText: `On-Time: ${pt.onTimeCount} | Late: ${pt.lateCount} | Exc: ${pt.exceptionCount}`,
          }))}
          testId="transport-daily-trends-chart"
        />
      )}

      {/* Service-Level Breakdown */}
      {data.serviceLevelBreakdowns.length > 0 && (
        <div className="analytics-panel" data-testid="transport-service-levels-panel">
          <div className="analytics-panel-header">
            <div>
              <h3>Service-Level Performance Breakdown</h3>
              <p className="analytics-panel-subtitle">
                Segmented by actual configured carrier service level (zero hardcoded defaults)
              </p>
            </div>
          </div>
          <div className="analytics-table-wrap" tabIndex={0} role="region" aria-label="Transportation Overview data table">
            <table className="analytics-table">
              <thead>
                <tr>
                  <th>Service Level</th>
                  <th>Dispatched</th>
                  <th>Delivered</th>
                  <th>OTDR</th>
                  <th>Avg Transit (d)</th>
                  <th>Exceptions</th>
                </tr>
              </thead>
              <tbody>
                {data.serviceLevelBreakdowns.map((s) => (
                  <tr key={s.serviceLevel}>
                    <td><strong>{s.serviceLevel}</strong></td>
                    <td>{s.shipmentCount}</td>
                    <td>{s.deliveredCount}</td>
                    <td>{s.onTimeDeliveryRatePercent != null ? `${s.onTimeDeliveryRatePercent.toFixed(1)}%` : 'Not available'}</td>
                    <td>{s.averageTransitDays != null ? `${s.averageTransitDays.toFixed(2)} d` : 'Not available'}</td>
                    <td>{s.exceptionCount}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </div>
      )}

      {/* Quick Carrier Overview Table */}
      {data.carrierScorecards.length > 0 && (
        <div className="analytics-panel" data-testid="transport-overview-carriers-panel">
          <div className="analytics-panel-header">
            <div>
              <h3>Carrier Performance Snapshot</h3>
              <p className="analytics-panel-subtitle">Click a carrier to inspect detailed scorecard, percentiles, and exceptions</p>
            </div>
          </div>
          <div className="analytics-table-wrap" tabIndex={0} role="region" aria-label="Transportation Overview data table 2">
            <table className="analytics-table">
              <thead>
                <tr>
                  <th>Carrier</th>
                  <th>Eligible</th>
                  <th>Delivered</th>
                  <th>OTDR</th>
                  <th>FADR</th>
                  <th>Median Transit</th>
                  <th>SLA Policy</th>
                  <th>Sample</th>
                </tr>
              </thead>
              <tbody>
                {data.carrierScorecards.map((c) => (
                  <tr
                    key={c.carrierCode}
                    style={{ cursor: onSelectCarrier ? 'pointer' : 'default' }}
                    onClick={() => onSelectCarrier?.(c.carrierCode)}
                    data-testid={`overview-carrier-row-${c.carrierCode}`}
                  >
                    <td>
                      <strong>{c.carrierName}</strong>{' '}
                      <span style={{ color: 'var(--text-muted, #64748b)', fontSize: '12px' }}>({c.carrierCode})</span>
                    </td>
                    <td>{c.eligibleShipmentCount}</td>
                    <td>{c.deliveredCount}</td>
                    <td>{c.onTimeDeliveryRatePercent != null ? `${c.onTimeDeliveryRatePercent.toFixed(1)}%` : 'Not available'}</td>
                    <td>{c.firstAttemptDeliveryRatePercent != null ? `${c.firstAttemptDeliveryRatePercent.toFixed(1)}%` : 'Not available'}</td>
                    <td>{c.medianTransitDays != null ? `${c.medianTransitDays.toFixed(2)} d` : 'Not available'}</td>
                    <td>{c.hasConfiguredSlaPolicy ? 'Configured' : 'Missing Policy'}</td>
                    <td>n={c.sampleSize} {c.isStatisticallyReliable ? '✓' : '(<30)'}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </div>
      )}

      <AnalyticsMethodologyNotice
        title="Transportation KPI Definitions & Eligibility Contract"
        methodology="OTDR = On-Time / (On-Time + Late); undelivered shipments and deliveries lacking SLA policy evidence are excluded from the denominator rather than scored as late. FADR counts only attempt-tracked deliveries. Elapsed transit time excludes invalid negative intervals."
        provenance={`Canonical UTC window: ${startDate} to ${endDate}. Local facility calendar & holiday rules applied at dispatch time.`}
      />
    </div>
  );
};
