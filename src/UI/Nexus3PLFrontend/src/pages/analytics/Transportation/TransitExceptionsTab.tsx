import React, { useEffect, useRef, useState } from 'react';
import {
  PercentileRangeChartSvg,
  HorizontalBarChart,
  AnalyticsLoadingState,
  AnalyticsEmptyState,
  AnalyticsErrorState,
} from '../../../components/analytics';
import {
  getTransitTimeDistribution,
  getCarrierExceptions,
  getFacilityClaimsReadiness,
  type TransitTimeDistributionDto,
  type DeliveryExceptionIntelligenceDto,
  type ClaimsReadinessAssessmentDto,
  type TransportationCarrierOverviewRowDto,
} from '../../../services/transportationIntelligenceApi';
import { ApiError } from '../../../services/apiClient';

interface TransitExceptionsTabProps {
  facilityId: string;
  clientId: string | null;
  startDate: string;
  endDate: string;
  carriers: TransportationCarrierOverviewRowDto[];
  selectedCarrierCode: string;
  onSelectCarrier: (carrierCode: string) => void;
  canViewClaims: boolean;
  refreshTick: number;
}

export const TransitExceptionsTab: React.FC<TransitExceptionsTabProps> = ({
  facilityId,
  clientId,
  startDate,
  endDate,
  carriers,
  selectedCarrierCode,
  onSelectCarrier,
  canViewClaims,
  refreshTick,
}) => {
  const [dist, setDist] = useState<TransitTimeDistributionDto | null>(null);
  const [exceptions, setExceptions] = useState<DeliveryExceptionIntelligenceDto | null>(null);
  const [claimsRows, setClaimsRows] = useState<ClaimsReadinessAssessmentDto[]>([]);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [localRetry, setLocalRetry] = useState(0);
  const reqSeq = useRef(0);

  const activeCarrier = selectedCarrierCode || carriers[0]?.carrierCode || '';

  useEffect(() => {
    if (!activeCarrier) {
      setDist(null);
      setExceptions(null);
      setLoading(false);
      return;
    }

    const controller = new AbortController();
    const seq = ++reqSeq.current;
    setLoading(true);
    setError(null);

    const reqs: Promise<unknown>[] = [
      getTransitTimeDistribution(
        activeCarrier,
        { startDateUtc: startDate, endDateUtc: endDate, facilityId, clientId: clientId || undefined },
        controller.signal,
      ),
      getCarrierExceptions(
        activeCarrier,
        { startDateUtc: startDate, endDateUtc: endDate, facilityId, clientId: clientId || undefined },
        controller.signal,
      ),
    ];
    if (canViewClaims) {
      reqs.push(
        getFacilityClaimsReadiness(
          facilityId,
          { clientId: clientId || undefined, pageNumber: 1, pageSize: 25 },
          controller.signal,
        ),
      );
    }

    Promise.all(reqs)
      .then((results) => {
        if (controller.signal.aborted || seq !== reqSeq.current) return;
        setDist(results[0] as TransitTimeDistributionDto);
        setExceptions(results[1] as DeliveryExceptionIntelligenceDto);
        if (canViewClaims && results[2]) {
          const paged = results[2] as { items: ClaimsReadinessAssessmentDto[] };
          setClaimsRows(paged.items ?? []);
        } else {
          setClaimsRows([]);
        }
        setLoading(false);
      })
      .catch((err: unknown) => {
        if (controller.signal.aborted || seq !== reqSeq.current) return;
        if (err instanceof DOMException && err.name === 'AbortError') return;
        const msg = err instanceof ApiError ? err.message : 'Unable to load transit distribution and exceptions.';
        setError(msg);
        setLoading(false);
      });

    return () => controller.abort();
  }, [activeCarrier, facilityId, clientId, startDate, endDate, canViewClaims, refreshTick, localRetry]);

  if (carriers.length === 0) {
    return (
      <AnalyticsEmptyState
        title="No Transit or Exception Records"
        description="No carrier transit observations exist for the selected facility and window."
        testId="transit-exceptions-empty"
      />
    );
  }

  return (
    <div data-testid="transit-exceptions-tab" style={{ display: 'flex', flexDirection: 'column', gap: '20px' }}>
      <div style={{ display: 'flex', alignItems: 'center', gap: '10px', flexWrap: 'wrap' }}>
        <label htmlFor="transit-carrier-select" style={{ fontSize: '13px', fontWeight: 600 }}>Carrier:</label>
        <select
          id="transit-carrier-select"
          value={activeCarrier}
          onChange={(e) => onSelectCarrier(e.target.value)}
          data-testid="transit-carrier-select"
        >
          {carriers.map((c) => (
            <option key={c.carrierCode} value={c.carrierCode}>
              {c.carrierName} ({c.carrierCode})
            </option>
          ))}
        </select>
      </div>

      {loading ? (
        <AnalyticsLoadingState label={`Loading transit-time percentiles and delivery exceptions for ${activeCarrier}...`} />
      ) : error ? (
        <AnalyticsErrorState
          title="Transit & Exceptions Unavailable"
          message={error}
          onRetry={() => setLocalRetry((n) => n + 1)}
          testId="transit-exceptions-error"
        />
      ) : (
        <>
          {dist && (
            <>
              <PercentileRangeChartSvg
                title={`Empirical Transit-Time Percentiles — ${dist.carrierCode}`}
                subtitle="P50 / P75 / P90 / P95 elapsed transit days (delivered shipments with valid non-negative intervals)"
                p50={dist.medianDays}
                p75={dist.p75Days}
                p90={dist.p90Days}
                p95={dist.p95Days}
                unit="days"
                sampleSize={dist.sampleSize}
                minimumSampleSize={30}
                isStatisticallyReliable={dist.isStatisticallyReliable}
                observationWindow={`${startDate} to ${endDate}`}
                testId="transit-percentile-chart"
              />

              <HorizontalBarChart
                title="Transit Duration Distribution (5-Bucket Histogram)"
                subtitle={`n = ${dist.sampleSize} valid delivered shipment(s)`}
                items={[
                  { id: 'lt1', label: '< 1 day', value: dist.lessThan1DayCount, displayValue: `${dist.lessThan1DayCount}` },
                  { id: '1to2', label: '1 – 2 days', value: dist.oneToTwoDaysCount, displayValue: `${dist.oneToTwoDaysCount}` },
                  { id: '2to3', label: '2 – 3 days', value: dist.twoToThreeDaysCount, displayValue: `${dist.twoToThreeDaysCount}` },
                  { id: '3to5', label: '3 – 5 days', value: dist.threeToFiveDaysCount, displayValue: `${dist.threeToFiveDaysCount}` },
                  { id: 'gt5', label: '> 5 days', value: dist.moreThanFiveDaysCount, displayValue: `${dist.moreThanFiveDaysCount}` },
                ]}
                testId="transit-histogram-chart"
              />
            </>
          )}

          {exceptions && (
            <div className="analytics-panel" data-testid="delivery-exceptions-panel">
              <div className="analytics-panel-header">
                <div>
                  <h3>Delivery Exceptions & Reliability — {exceptions.carrierCode}</h3>
                  <p className="analytics-panel-subtitle">
                    Total Exceptions: {exceptions.totalExceptions} | Pending: {exceptions.pendingExceptionsCount} | Resolved: {exceptions.resolvedExceptionsCount} | Avg Resolution: {exceptions.averageResolutionHours != null ? `${exceptions.averageResolutionHours.toFixed(1)}h` : 'Not available'}
                  </p>
                </div>
              </div>
              {Object.keys(exceptions.categoryBreakdown ?? {}).length === 0 ? (
                <p style={{ color: 'var(--text-muted, #64748b)', fontSize: '13px' }}>
                  No delivery exceptions recorded for {exceptions.carrierCode} in this window.
                </p>
              ) : (
                <div className="analytics-table-wrap" tabIndex={0} role="region" aria-label="Transit Exceptions data table">
                  <table className="analytics-table">
                    <thead>
                      <tr>
                        <th>Exception Category</th>
                        <th>Count</th>
                      </tr>
                    </thead>
                    <tbody>
                      {Object.entries(exceptions.categoryBreakdown).map(([cat, count]) => (
                        <tr key={cat}>
                          <td><strong>{cat}</strong></td>
                          <td>{count}</td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              )}
            </div>
          )}

          {canViewClaims && (
            <div className="analytics-panel" data-testid="claims-readiness-panel">
              <div className="analytics-panel-header">
                <div>
                  <h3>Claims Readiness Evidence Checklist</h3>
                  <p className="analytics-panel-subtitle">
                    Declared goods valuation status: Unavailable — Declared goods valuation not captured
                  </p>
                </div>
              </div>
              {claimsRows.length === 0 ? (
                <p style={{ color: 'var(--text-muted, #64748b)', fontSize: '13px' }}>
                  No claims-eligible exception shipments in this facility.
                </p>
              ) : (
                <div className="analytics-table-wrap" tabIndex={0} role="region" aria-label="Transit Exceptions data table 2">
                  <table className="analytics-table">
                    <thead>
                      <tr>
                        <th>Tracking</th>
                        <th>Carrier</th>
                        <th>Claim Type</th>
                        <th>Status</th>
                        <th>Score</th>
                        <th>Missing Evidence</th>
                      </tr>
                    </thead>
                    <tbody>
                      {claimsRows.map((c) => (
                        <tr key={c.shipmentId}>
                          <td><code>{c.trackingNumber}</code></td>
                          <td>{c.carrierCode}</td>
                          <td>{c.claimType}</td>
                          <td>{c.readinessStatus}</td>
                          <td>{c.completenessScorePercent.toFixed(0)}%</td>
                          <td>{c.missingMandatoryItems.join('; ') || 'None'}</td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              )}
            </div>
          )}
        </>
      )}
    </div>
  );
};
