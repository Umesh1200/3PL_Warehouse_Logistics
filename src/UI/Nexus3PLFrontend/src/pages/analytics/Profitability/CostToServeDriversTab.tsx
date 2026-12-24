import React, { useEffect, useState } from 'react';
import { AnalyticsMethodologyNotice } from '../../../components/analytics';
import {
  formatMoney,
  getCostToServeAnalysis,
  type CostToServeAnalysisDto,
} from '../../../services/profitabilityAnalyticsApi';

interface CostToServeDriversTabProps {
  facilityId: string;
  clientId: string | null;
  startDate: string;
  endDate: string;
  refreshTick: number;
}

export const CostToServeDriversTab: React.FC<CostToServeDriversTabProps> = ({
  facilityId,
  clientId,
  startDate,
  endDate,
  refreshTick,
}) => {
  const [data, setData] = useState<CostToServeAnalysisDto | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [retryCount, setRetryCount] = useState(0);

  useEffect(() => {
    const controller = new AbortController();
    setLoading(true);
    setError(null);

    getCostToServeAnalysis(
      {
        startDateUtc: startDate,
        endDateUtc: endDate,
        facilityId: facilityId || null,
        clientId,
      },
      controller.signal,
    )
      .then((res) => {
        if (!controller.signal.aborted) {
          setData(res);
          setLoading(false);
        }
      })
      .catch((err) => {
        if (!controller.signal.aborted) {
          setError(err instanceof Error ? err.message : 'Failed to load cost-to-serve analysis.');
          setLoading(false);
        }
      });

    return () => controller.abort();
  }, [facilityId, clientId, startDate, endDate, refreshTick, retryCount]);

  if (loading) {
    return (
      <div className="analytics-loading" data-testid="prof-cts-loading">
        Loading Cost-to-Serve drivers &amp; shared-cost allocation pools...
      </div>
    );
  }

  if (error) {
    return (
      <div className="analytics-notice error" data-testid="prof-cts-error">
        <strong>Error loading cost-to-serve drivers:</strong> {error}
        <button
          type="button"
          className="btn btn-secondary"
          style={{ marginLeft: '1rem' }}
          onClick={() => setRetryCount((c) => c + 1)}
          data-testid="prof-cts-retry"
        >
          Retry
        </button>
      </div>
    );
  }

  if (!data) return null;

  return (
    <div className="analytics-tab-content" data-testid="prof-cts-tab">
      <div className="analytics-card" style={{ marginBottom: '1.25rem' }}>
        <h2 className="analytics-card-title">Cost-to-Serve Activity Components (Direct vs Allocated vs Estimated vs Unavailable)</h2>
        <div className="analytics-table-wrapper" tabIndex={0} role="region" aria-label="Cost To Serve Drivers data table">
          <table className="analytics-table" data-testid="prof-cost-components-table">
            <thead>
              <tr>
                <th>Activity Category</th>
                <th>Cost Type</th>
                <th>Valuation Basis</th>
                <th>Currency</th>
                <th>Amount</th>
                <th>Records</th>
                <th>Source Evidence</th>
              </tr>
            </thead>
            <tbody>
              {data.costComponents.map((c, idx) => (
                <tr key={`${c.activityCategory}-${c.currencyCode ?? 'na'}-${idx}`}>
                  <td><strong>{c.activityCategory}</strong></td>
                  <td>
                    <span className={`analytics-badge ${c.costType === 'Unavailable' ? 'warning' : c.costType === 'Estimated' ? 'warning' : 'success'}`}>
                      {c.costType}
                    </span>
                  </td>
                  <td>{c.valuationBasis}</td>
                  <td>{c.currencyCode ?? 'N/A'}</td>
                  <td>{formatMoney(c.amount, c.currencyCode)}</td>
                  <td>{c.recordCount}</td>
                  <td>{c.sourceEvidence}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      </div>

      {/* Shared Cost Allocation Conservation Pools */}
      <div className="analytics-card" style={{ marginBottom: '1.25rem' }}>
        <h2 className="analytics-card-title">Shared-Cost Allocation Pools &amp; Conservation Verification</h2>
        {data.allocationPools.length === 0 ? (
          <div className="analytics-empty" data-testid="prof-allocation-pools-empty">
            No authoritative facility shared-cost pools recorded in this period.
          </div>
        ) : (
          data.allocationPools.map((pool, idx) => (
            <div
              key={`${pool.policyIdentity}-${pool.currencyCode}-${idx}`}
              style={{ borderTop: idx > 0 ? '1px solid var(--border-subtle, #e2e8f0)' : undefined, paddingTop: idx > 0 ? '1rem' : 0, marginTop: idx > 0 ? '1rem' : 0 }}
              data-testid={`prof-allocation-pool-${pool.currencyCode}-${idx}`}
            >
              <div style={{ display: 'flex', justifyContent: 'space-between', flexWrap: 'wrap', gap: '0.5rem', marginBottom: '0.5rem' }}>
                <div>
                  <strong>{pool.sourceCostPool}</strong> ({pool.currencyCode}, {pool.allocationBasis ?? 'Authoritative'}) — Policy:{' '}
                  <code>{pool.policyIdentity}</code> v{pool.policyVersion ?? 2} • Driver: {pool.allocationDriver} ({pool.driverUnit ?? 'NormalizedBillableActivityCount'})
                </div>
                <div>
                  <span className={`analytics-badge ${pool.isConservationVerified ? 'success' : 'error'}`} data-testid={`prof-conservation-badge-${idx}`}>
                    {pool.isConservationVerified ? 'Conservation Verified (Residual = 0.00)' : `Residual: ${pool.conservationResidual}`}
                  </span>
                </div>
              </div>
              <div style={{ fontSize: '0.85rem', marginBottom: '0.75rem', opacity: 0.85 }}>
                Total Pool: <strong>{formatMoney(pool.totalPoolAmount, pool.currencyCode)}</strong> •
                Allocated: <strong>{formatMoney(pool.totalAllocatedAmount, pool.currencyCode)}</strong> •
                Unallocated: <strong>{formatMoney(pool.unallocatedAmount, pool.currencyCode)}</strong> •
                Denominator: {pool.allocationDenominator} • Period: {pool.calculationPeriod}
              </div>

              {pool.clientAllocations.length > 0 && (
                <div className="analytics-table-wrapper" tabIndex={0} role="region" aria-label="Cost To Serve Drivers data table 2">
                  <table className="analytics-table">
                    <thead>
                      <tr>
                        <th>Client</th>
                        <th>Driver Quantity</th>
                        <th>Share %</th>
                        <th>Assigned Cost ({pool.currencyCode})</th>
                      </tr>
                    </thead>
                    <tbody>
                      {pool.clientAllocations.map((line) => (
                        <tr key={line.clientId}>
                          <td>{line.clientName} ({line.clientCode})</td>
                          <td>{line.driverQuantity}</td>
                          <td>{line.sharePercent.toFixed(2)}%</td>
                          <td>{formatMoney(line.assignedAmount, pool.currencyCode)}</td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              )}
            </div>
          ))
        )}
      </div>

      <AnalyticsMethodologyNotice
        title="Excluded Non-Cost & Non-Realized Items"
        methodology={data.excludedNonCostNotes.join(' ')}
      />
    </div>
  );
};
