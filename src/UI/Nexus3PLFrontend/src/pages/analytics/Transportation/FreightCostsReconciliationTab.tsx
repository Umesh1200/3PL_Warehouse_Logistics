import React, { useEffect, useRef, useState } from 'react';
import {
  AnalyticsKpiCard,
  AnalyticsMethodologyNotice,
  AnalyticsLoadingState,
  AnalyticsEmptyState,
  AnalyticsErrorState,
} from '../../../components/analytics';
import {
  getTransportationFreightSummary,
  type TransportationFreightSummaryDto,
} from '../../../services/transportationIntelligenceApi';
import { ApiError } from '../../../services/apiClient';

interface FreightCostsReconciliationTabProps {
  facilityId: string;
  clientId: string | null;
  startDate: string;
  endDate: string;
  canViewFinancials: boolean;
  isClientUser: boolean;
  refreshTick: number;
}

export const FreightCostsReconciliationTab: React.FC<FreightCostsReconciliationTabProps> = ({
  facilityId,
  clientId,
  startDate,
  endDate,
  canViewFinancials,
  isClientUser,
  refreshTick,
}) => {
  const [reportingCurrency, setReportingCurrency] = useState<string>('');
  const [data, setData] = useState<TransportationFreightSummaryDto | null>(null);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [localRetry, setLocalRetry] = useState(0);
  const reqSeq = useRef(0);

  const allowed = canViewFinancials && !isClientUser;

  useEffect(() => {
    if (!allowed) {
      setData(null);
      setLoading(false);
      return;
    }

    const controller = new AbortController();
    const seq = ++reqSeq.current;
    setLoading(true);
    setError(null);

    getTransportationFreightSummary(
      {
        startDateUtc: startDate,
        endDateUtc: endDate,
        facilityId,
        clientId: clientId || undefined,
        reportingCurrency: reportingCurrency || undefined,
      },
      controller.signal,
    )
      .then((res) => {
        if (controller.signal.aborted || seq !== reqSeq.current) return;
        setData(res);
        setLoading(false);
      })
      .catch((err: unknown) => {
        if (controller.signal.aborted || seq !== reqSeq.current) return;
        if (err instanceof DOMException && err.name === 'AbortError') return;
        const msg = err instanceof ApiError ? err.message : 'Unable to load freight cost and reconciliation analytics.';
        setError(msg);
        setLoading(false);
      });

    return () => controller.abort();
  }, [allowed, facilityId, clientId, startDate, endDate, reportingCurrency, refreshTick, localRetry]);

  if (!allowed) {
    return (
      <div className="analytics-notice info" data-testid="transport-financial-restricted-notice">
        <strong>Freight Cost &amp; Reconciliation Restricted:</strong> Buy-side carrier freight charges, rate-card compliance, and invoice reconciliation require Staff authorization with <code>analytics:transportation:financial:view</code>. No financial endpoints were queried.
      </div>
    );
  }

  if (loading) {
    return <AnalyticsLoadingState label="Loading multi-currency freight costs and reconciliation ledger..." />;
  }

  if (error) {
    return (
      <AnalyticsErrorState
        title="Freight Cost Intelligence Unavailable"
        message={error}
        onRetry={() => setLocalRetry((n) => n + 1)}
        testId="transport-freight-error"
      />
    );
  }

  if (!data || data.totalShipmentsEvaluated === 0) {
    return (
      <AnalyticsEmptyState
        title="No Freight Cost Records"
        description={`No carrier cost or shipment records exist between ${startDate} and ${endDate} for this scope.`}
        testId="transport-freight-empty"
      />
    );
  }

  const singlePart = !data.isMixedCurrency && data.currencyPartitions.length === 1 ? data.currencyPartitions[0] : null;

  return (
    <div data-testid="transport-freight-tab" style={{ display: 'flex', flexDirection: 'column', gap: '20px' }}>
      {/* Context Pills & Optional Reporting Currency Selector */}
      <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', flexWrap: 'wrap', gap: '8px' }}>
        <div style={{ display: 'flex', flexWrap: 'wrap', gap: '8px', alignItems: 'center' }}>
          <span className="analytics-context-pill" data-testid="freight-valuation-status-pill">
            Valuation Status: <strong>{data.valuationStatus}</strong>
          </span>
          <span className="analytics-context-pill" data-testid="freight-coverage-pill">
            Coverage: <strong>{data.costCoveragePercent.toFixed(1)}%</strong> ({data.totalShipmentsEvaluated - data.shipmentsWithMissingCost}/{data.totalShipmentsEvaluated} shipments)
          </span>
          {data.shipmentsWithMissingCost > 0 && (
            <span className="analytics-context-pill" data-testid="freight-missing-cost-pill">
              Missing Cost: <strong>{data.shipmentsWithMissingCost}</strong>
            </span>
          )}
          {data.shipmentsWithExplicitZeroCost > 0 && (
            <span className="analytics-context-pill">
              Explicit Zero Cost: <strong>{data.shipmentsWithExplicitZeroCost}</strong>
            </span>
          )}
          {data.currencyMismatchCount > 0 && (
            <span className="analytics-context-pill" data-testid="freight-currency-mismatch-pill">
              Currency Mismatches: <strong>{data.currencyMismatchCount}</strong>
            </span>
          )}
        </div>

        <div style={{ display: 'flex', gap: '8px', alignItems: 'center' }}>
          <label htmlFor="freight-reporting-curr" style={{ fontSize: '12px', fontWeight: 600 }}>Reporting FX:</label>
          <select
            id="freight-reporting-curr"
            value={reportingCurrency}
            onChange={(e) => setReportingCurrency(e.target.value)}
            data-testid="freight-reporting-currency-select"
          >
            <option value="">Facility Default ({data.reportingCurrencyCode ?? 'Native'})</option>
            <option value="NPR">NPR</option>
            <option value="USD">USD</option>
            <option value="EUR">EUR</option>
          </select>
        </div>
      </div>

      {!data.isMonetaryDataAvailable ? (
        <div className="analytics-notice warning" data-testid="freight-unavailable-notice">
          <strong>Freight Monetary Evidence Unavailable ({data.valuationStatus}):</strong> No valid active-currency carrier cost records were found. Physical shipment counts remain preserved without fabricating fallback charges.
        </div>
      ) : (
        <>
          {/* Summary KPI Grid */}
          <div className="analytics-kpi-grid" data-testid="transport-freight-kpis">
            <AnalyticsKpiCard
              title="Actual Recorded Freight"
              value={
                data.isMixedCurrency
                  ? `${data.currencyPartitions.length} Currencies`
                  : singlePart && singlePart.actualRecordedFreightCost != null
                    ? `${singlePart.currencyCode} ${singlePart.actualRecordedFreightCost.toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 })}`
                    : null
              }
              unavailableLabel="Not available"
              subtitle={
                singlePart && singlePart.fxStatus === 'ConvertedApprovedFx' && singlePart.convertedActualFreightCost != null
                  ? `Approved FX (${singlePart.convertedReportingCurrencyCode}): ${singlePart.convertedActualFreightCost.toFixed(2)} @ ${singlePart.appliedFxRate}`
                  : singlePart?.fxStatus === 'FxUnavailable'
                    ? `FX Unavailable (${singlePart.fxRateProvenance})`
                    : 'Native source currency'
              }
              testId="kpi-freight-actual"
            />
            <AnalyticsKpiCard
              title="Expected / Contracted Freight"
              value={
                singlePart && singlePart.expectedFreightCost != null
                  ? `${singlePart.currencyCode} ${singlePart.expectedFreightCost.toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 })}`
                  : null
              }
              unavailableLabel={data.isMixedCurrency ? 'See Partitions' : 'Not available'}
              subtitle={`Estimated: ${singlePart ? (singlePart.estimatedFreightCost != null ? `${singlePart.currencyCode} ${singlePart.estimatedFreightCost.toFixed(2)}` : 'Not available') : 'See Partitions'}`}
              testId="kpi-freight-expected"
            />
            <AnalyticsKpiCard
              title="Freight Variance (Actual - Expected)"
              value={
                singlePart && singlePart.freightVariance != null
                  ? `${singlePart.currencyCode} ${singlePart.freightVariance >= 0 ? '+' : ''}${singlePart.freightVariance.toFixed(2)}`
                  : null
              }
              tone={singlePart?.freightVariance != null ? (singlePart.freightVariance <= 0 ? 'success' : 'warning') : 'default'}
              unavailableLabel={data.isMixedCurrency ? 'See Partitions' : 'Not available'}
              subtitle={`Accessorials: ${singlePart ? (singlePart.accessorialCost != null ? `${singlePart.currencyCode} ${singlePart.accessorialCost.toFixed(2)}` : 'Not available') : 'See Partitions'}`}
              testId="kpi-freight-variance"
            />
            <AnalyticsKpiCard
              title="Unreconciled / Discrepancies"
              value={`${data.unreconciledShipmentCount} / ${data.discrepancyCount}`}
              tone={data.discrepancyCount > 0 ? 'warning' : 'success'}
              subtitle={`Reconciled: ${data.shipmentsWithReconciledCost} shipment(s)`}
              testId="kpi-freight-discrepancies"
            />
          </div>

          {/* Native Currency Partitions (reusing .currency-partition-grid from analytics.css) */}
          <div className="analytics-panel" data-testid="freight-currency-partitions-panel">
            <div className="analytics-panel-header">
              <div>
                <h3>Native Currency-Partitioned Freight Ledger</h3>
                <p className="analytics-panel-subtitle">
                  Incompatible currencies (NPR, USD, EUR) are strictly partitioned per component and never summed raw.
                </p>
              </div>
            </div>
            <div className="currency-partition-grid">
              {data.currencyPartitions.map((p) => (
                <div
                  key={p.currencyCode}
                  className="currency-partition-item"
                  data-testid={`freight-partition-${p.currencyCode}`}
                >
                  <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginBottom: '6px' }}>
                    <strong>{p.currencyCode}</strong>
                    <span style={{ fontSize: '12px', color: 'var(--text-muted, #64748b)' }}>
                      {p.shipmentCount} shipment(s){p.monetaryComponentCount != null ? ` · ${p.monetaryComponentCount} component(s)` : ''}
                    </span>
                  </div>
                  <div style={{ fontSize: '13px', display: 'flex', flexDirection: 'column', gap: '3px' }}>
                    <div>Expected (Authoritative): <strong>{p.expectedFreightCost != null ? `${p.currencyCode} ${p.expectedFreightCost.toFixed(2)}` : 'Not available'}</strong></div>
                    {p.reconstructedEstimatedFreightCost != null && (
                      <div>Reconstructed (Estimated): <strong>{p.currencyCode} {p.reconstructedEstimatedFreightCost.toFixed(2)}</strong></div>
                    )}
                    <div>Actual Recorded: <strong>{p.actualRecordedFreightCost != null ? `${p.currencyCode} ${p.actualRecordedFreightCost.toFixed(2)}` : 'Not available'}</strong></div>
                    <div>Reconciled: <strong>{p.reconciledFreightCost != null ? `${p.currencyCode} ${p.reconciledFreightCost.toFixed(2)}` : 'Not available'}</strong></div>
                    <div>Accessorials: {p.accessorialCost != null ? `${p.currencyCode} ${p.accessorialCost.toFixed(2)}` : 'Not available'}</div>
                    <div>Variance (Authoritative): {p.freightVariance != null ? `${p.currencyCode} ${p.freightVariance >= 0 ? '+' : ''}${p.freightVariance.toFixed(2)}` : 'Not available'}</div>
                    {p.estimatedFreightVariance != null && (
                      <div>Est. Variance (Reevaluated): {p.currencyCode} {p.estimatedFreightVariance >= 0 ? '+' : ''}{p.estimatedFreightVariance.toFixed(2)}</div>
                    )}
                    <div style={{ fontSize: '11px', color: 'var(--text-muted, #64748b)', marginTop: '4px' }}>
                      FX: {p.fxStatus === 'ConvertedApprovedFx' && (p.convertedActualFreightCost != null || p.convertedExpectedFreightCost != null)
                        ? `${p.convertedReportingCurrencyCode} ${(p.convertedActualFreightCost ?? p.convertedExpectedFreightCost)!.toFixed(2)} (Rate ${p.appliedFxRate}, ${p.fxRateSource ?? 'VerifiedApproved'})`
                        : p.fxStatus === 'FxUnavailable'
                          ? `FxUnavailable (${p.fxRateProvenance})`
                          : p.fxStatus}
                    </div>
                  </div>
                </div>
              ))}
            </div>
          </div>

          {/* Freight Reconciliation Records */}
          <div className="analytics-panel" data-testid="freight-reconciliation-panel">
            <div className="analytics-panel-header">
              <div>
                <h3>Shipment Freight Reconciliation Ledger</h3>
                <p className="analytics-panel-subtitle">
                  {data.comparisonToleranceNote ?? 'Advisory analytical view — does not automatically alter billing invoices or financial ledgers.'}
                </p>
              </div>
            </div>
            <div className="analytics-table-wrap" tabIndex={0} role="region" aria-label="Freight Costs Reconciliation data table">
              <table className="analytics-table">
                <thead>
                  <tr>
                    <th>Tracking</th>
                    <th>Carrier / Svc</th>
                    <th>Expected</th>
                    <th>Actual</th>
                    <th>Accessorials</th>
                    <th>Variance</th>
                    <th>Status</th>
                    <th>Provenance / Reason</th>
                  </tr>
                </thead>
                <tbody>
                  {data.reconciliationRecords.map((r) => (
                    <tr key={r.carrierCostRecordId} data-testid={`recon-row-${r.trackingNumber || r.shipmentId}`}>
                      <td><code>{r.trackingNumber || r.shipmentId.slice(0, 8)}</code></td>
                      <td>{r.carrierCode} / {r.serviceLevel}</td>
                      <td>
                        {r.expectedCharge != null && r.expectedCurrency
                          ? `${r.expectedCurrency} ${r.expectedCharge.toFixed(2)}`
                          : r.estimatedReevaluatedCharge != null && r.estimatedReevaluatedCurrency
                            ? `Est. ${r.estimatedReevaluatedCurrency} ${r.estimatedReevaluatedCharge.toFixed(2)} (Reevaluated)`
                            : 'Not available'}
                        {r.expectedChargeBasis && (
                          <div style={{ fontSize: '11px', color: 'var(--text-muted, #64748b)' }}>{r.expectedChargeBasis}</div>
                        )}
                      </td>
                      <td>{r.actualCharge != null && r.actualCurrency ? `${r.actualCurrency} ${r.actualCharge.toFixed(2)}` : 'Not available'}</td>
                      <td>{r.accessorialCharge != null ? `${r.accessorialCurrency ?? r.actualCurrency ?? r.expectedCurrency ?? ''} ${r.accessorialCharge.toFixed(2)}` : 'Not available'}</td>
                      <td>
                        {r.varianceAmount != null && r.varianceCurrency
                          ? `${r.varianceCurrency} ${r.varianceAmount >= 0 ? '+' : ''}${r.varianceAmount.toFixed(2)}`
                          : r.estimatedVarianceAmount != null && r.estimatedVarianceCurrency
                            ? `Est. ${r.estimatedVarianceCurrency} ${r.estimatedVarianceAmount >= 0 ? '+' : ''}${r.estimatedVarianceAmount.toFixed(2)}`
                            : 'Unavailable'}
                      </td>
                      <td><strong>{r.reconciliationStatus}</strong></td>
                      <td style={{ fontSize: '12px' }}>{r.exceptionReason ?? `${r.expectedChargeProvenance} vs ${r.actualChargeProvenance}`}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </div>
        </>
      )}

      <AnalyticsMethodologyNotice
        title="Multi-Currency Freight & Historical Provenance Contract"
        methodology="Original persisted quotes (AuthoritativeQuote) and dispatch-time historical contract ratings (AuthoritativeHistoricalContract) are strictly separated from subsequent-invoice-weight reevaluations (EstimatedReevaluation) and Unavailable states. Estimated reevaluations are never mixed into authoritative Expected Freight or Authoritative Variance totals. Reporting-currency conversion uses only effective-dated VerifiedApproved FX rates."
        provenance={`AsOfUtc: ${data.asOfUtc}. Read-only analytical reconciliation — invoices are never automatically mutated.`}
      />
    </div>
  );
};
