import React, { useEffect, useRef, useState } from 'react';
import {
  AnalyticsKpiCard,
  AnalyticsLoadingState,
  AnalyticsEmptyState,
  AnalyticsErrorState,
} from '../../../components/analytics';
import {
  getCarrierScorecard,
  type CarrierScorecardDto,
  type TransportationCarrierOverviewRowDto,
} from '../../../services/transportationIntelligenceApi';
import { ApiError } from '../../../services/apiClient';

interface CarrierPerformanceTabProps {
  facilityId: string;
  clientId: string | null;
  startDate: string;
  endDate: string;
  carriers: TransportationCarrierOverviewRowDto[];
  selectedCarrierCode: string;
  onSelectCarrier: (carrierCode: string) => void;
  refreshTick: number;
}

export const CarrierPerformanceTab: React.FC<CarrierPerformanceTabProps> = ({
  facilityId,
  clientId,
  startDate,
  endDate,
  carriers,
  selectedCarrierCode,
  onSelectCarrier,
  refreshTick,
}) => {
  const [serviceLevel, setServiceLevel] = useState<string>('');
  const [scorecard, setScorecard] = useState<CarrierScorecardDto | null>(null);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [localRetry, setLocalRetry] = useState(0);
  const reqSeq = useRef(0);

  const activeCarrier = selectedCarrierCode || carriers[0]?.carrierCode || '';

  useEffect(() => {
    if (!activeCarrier) {
      setScorecard(null);
      setLoading(false);
      return;
    }

    const controller = new AbortController();
    const seq = ++reqSeq.current;
    setLoading(true);
    setError(null);

    getCarrierScorecard(
      activeCarrier,
      {
        startDateUtc: startDate,
        endDateUtc: endDate,
        facilityId,
        clientId: clientId || undefined,
        serviceLevel: serviceLevel || undefined,
      },
      controller.signal,
    )
      .then((res) => {
        if (controller.signal.aborted || seq !== reqSeq.current) return;
        setScorecard(res);
        setLoading(false);
      })
      .catch((err: unknown) => {
        if (controller.signal.aborted || seq !== reqSeq.current) return;
        if (err instanceof DOMException && err.name === 'AbortError') return;
        const msg = err instanceof ApiError ? err.message : 'Unable to load carrier scorecard.';
        setError(msg);
        setLoading(false);
      });

    return () => controller.abort();
  }, [activeCarrier, facilityId, clientId, startDate, endDate, serviceLevel, refreshTick, localRetry]);

  if (carriers.length === 0) {
    return (
      <AnalyticsEmptyState
        title="No Carrier Activity Found"
        description="No dispatched shipments with carrier compliance records exist for this facility and observation window."
        testId="carrier-performance-empty"
      />
    );
  }

  return (
    <div data-testid="carrier-performance-tab" style={{ display: 'flex', flexDirection: 'column', gap: '20px' }}>
      {/* Carrier Comparison Table */}
      <div className="analytics-panel" data-testid="carrier-comparison-panel">
        <div className="analytics-panel-header">
          <div>
            <h3>Carrier Scorecard Comparison</h3>
            <p className="analytics-panel-subtitle">
              Empirical carrier performance across configured MDM carriers. Select any row to drill down.
            </p>
          </div>
          <div style={{ display: 'flex', gap: '8px', alignItems: 'center', flexWrap: 'wrap' }}>
            <label htmlFor="carrier-drill-select" style={{ fontSize: '12px', fontWeight: 600 }}>Carrier:</label>
            <select
              id="carrier-drill-select"
              value={activeCarrier}
              onChange={(e) => {
                onSelectCarrier(e.target.value);
                setServiceLevel('');
              }}
              data-testid="carrier-select"
            >
              {carriers.map((c) => (
                <option key={c.carrierCode} value={c.carrierCode}>
                  {c.carrierName} ({c.carrierCode})
                </option>
              ))}
            </select>
            <label htmlFor="carrier-svc-select" style={{ fontSize: '12px', fontWeight: 600 }}>Service:</label>
            <select
              id="carrier-svc-select"
              value={serviceLevel}
              onChange={(e) => setServiceLevel(e.target.value)}
              data-testid="carrier-service-select"
            >
              <option value="">All Service Levels</option>
              <option value="StandardGround">StandardGround</option>
              <option value="SecondDayAir">SecondDayAir</option>
              <option value="NextDayAir">NextDayAir</option>
              <option value="PriorityOvernight">PriorityOvernight</option>
              <option value="FreightLTL">FreightLTL</option>
            </select>
          </div>
        </div>

        <div className="analytics-table-wrap" tabIndex={0} role="region" aria-label="Carrier Performance data table">
          <table className="analytics-table">
            <thead>
              <tr>
                <th>Carrier</th>
                <th>Service Levels</th>
                <th>Eligible</th>
                <th>Delivered</th>
                <th>On-Time</th>
                <th>Late</th>
                <th>Unknown SLA</th>
                <th>OTDR</th>
                <th>FADR</th>
                <th>Median (d)</th>
                <th>Exceptions</th>
                <th>Sample</th>
              </tr>
            </thead>
            <tbody>
              {carriers.map((c) => {
                const isSelected = c.carrierCode === activeCarrier;
                return (
                  <tr
                    key={c.carrierCode}
                    onClick={() => onSelectCarrier(c.carrierCode)}
                    style={{
                      cursor: 'pointer',
                      background: isSelected ? 'var(--bg-selected, rgba(37,99,235,0.08))' : undefined,
                    }}
                    data-testid={`carrier-comparison-row-${c.carrierCode}`}
                  >
                    <td><strong>{c.carrierName}</strong> ({c.carrierCode})</td>
                    <td>{c.serviceLevels.join(', ') || '—'}</td>
                    <td>{c.eligibleShipmentCount}</td>
                    <td>{c.deliveredCount}</td>
                    <td>{c.onTimeCount}</td>
                    <td>{c.lateCount}</td>
                    <td>{c.unknownSlaCount}</td>
                    <td>{c.onTimeDeliveryRatePercent != null ? `${c.onTimeDeliveryRatePercent.toFixed(1)}%` : 'Not available'}</td>
                    <td>{c.firstAttemptDeliveryRatePercent != null ? `${c.firstAttemptDeliveryRatePercent.toFixed(1)}%` : 'Not available'}</td>
                    <td>{c.medianTransitDays != null ? c.medianTransitDays.toFixed(2) : 'Not available'}</td>
                    <td>{c.exceptionCount}</td>
                    <td>n={c.sampleSize} {c.isStatisticallyReliable ? 'Reliable' : '(<30)'}</td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      </div>

      {/* Selected Carrier Detailed Scorecard */}
      {loading ? (
        <AnalyticsLoadingState label={`Loading detailed scorecard for ${activeCarrier}...`} />
      ) : error ? (
        <AnalyticsErrorState
          title="Carrier Scorecard Error"
          message={error}
          onRetry={() => setLocalRetry((n) => n + 1)}
          testId="carrier-scorecard-error"
        />
      ) : scorecard ? (
        <div className="analytics-panel" data-testid="carrier-detail-scorecard">
          <div className="analytics-panel-header">
            <div>
              <h3>Detailed Carrier Scorecard — {scorecard.carrierCode}</h3>
              <p className="analytics-panel-subtitle">
                Service Level: {scorecard.serviceLevel ?? 'All'} | Sample Size: n = {scorecard.sampleSize} ({scorecard.isStatisticallyReliable ? 'Statistically Reliable' : 'Insufficient (< 30)'})
              </p>
            </div>
          </div>

          {!scorecard.isStatisticallyReliable && (
            <div className="analytics-notice warning" style={{ marginBottom: '12px' }} data-testid="scorecard-insufficient-sample">
              <strong>Sample-Size Disclosure:</strong> n = {scorecard.sampleSize} delivered observation(s) (minimum 30 required for statistical reliability).
            </div>
          )}

          <div className="analytics-kpi-grid">
            <AnalyticsKpiCard
              title="Carrier OTDR"
              value={scorecard.onTimeDeliveryRatePercent != null ? `${scorecard.onTimeDeliveryRatePercent.toFixed(1)}%` : null}
              unavailableLabel="Not available"
              subtitle={`${scorecard.onTimeDeliveryCount} on-time / ${scorecard.lateDeliveryCount} late`}
              testId="kpi-carrier-otdr"
            />
            <AnalyticsKpiCard
              title="Carrier FADR"
              value={scorecard.firstAttemptDeliveryRatePercent != null ? `${scorecard.firstAttemptDeliveryRatePercent.toFixed(1)}%` : null}
              unavailableLabel="Not available"
              subtitle={`Dispatched: ${scorecard.totalDispatchedCount} | Delivered: ${scorecard.totalDeliveredCount}`}
              testId="kpi-carrier-fadr"
            />
            <AnalyticsKpiCard
              title="Transit P50 / P95"
              value={
                scorecard.medianTransitDays != null && scorecard.p95TransitDays != null
                  ? `${scorecard.medianTransitDays.toFixed(2)}d / ${scorecard.p95TransitDays.toFixed(2)}d`
                  : null
              }
              unavailableLabel="Not available"
              subtitle={
                scorecard.averageTransitDays != null
                  ? `Mean: ${scorecard.averageTransitDays.toFixed(2)}d | StdDev: ${scorecard.standardDeviationDays != null ? scorecard.standardDeviationDays.toFixed(2) : 'N/A'}d`
                  : 'No transit observations'
              }
              testId="kpi-carrier-transit"
            />
            <AnalyticsKpiCard
              title="Exception Rate"
              value={scorecard.exceptionRatePercent != null ? `${scorecard.exceptionRatePercent.toFixed(1)}%` : null}
              unavailableLabel="Not available"
              subtitle={`${scorecard.exceptionCount} exception(s) | In-Transit: ${scorecard.inTransitCount}`}
              testId="kpi-carrier-exceptions"
            />
          </div>
        </div>
      ) : null}
    </div>
  );
};
