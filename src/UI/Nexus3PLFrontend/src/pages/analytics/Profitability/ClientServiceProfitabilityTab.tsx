import React, { useEffect, useState } from 'react';
import {
  formatMoney,
  formatPercent,
  getClientServiceProfitability,
  type ClientServiceProfitabilityDto,
} from '../../../services/profitabilityAnalyticsApi';

interface ClientServiceProfitabilityTabProps {
  facilityId: string;
  clientId: string | null;
  startDate: string;
  endDate: string;
  refreshTick: number;
  onSelectClientFilter: (clientId: string) => void;
}

export const ClientServiceProfitabilityTab: React.FC<ClientServiceProfitabilityTabProps> = ({
  facilityId,
  clientId,
  startDate,
  endDate,
  refreshTick,
  onSelectClientFilter,
}) => {
  const [data, setData] = useState<ClientServiceProfitabilityDto | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [retryCount, setRetryCount] = useState(0);

  useEffect(() => {
    const controller = new AbortController();
    setLoading(true);
    setError(null);

    getClientServiceProfitability(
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
          setError(err instanceof Error ? err.message : 'Failed to load client profitability rankings.');
          setLoading(false);
        }
      });

    return () => controller.abort();
  }, [facilityId, clientId, startDate, endDate, refreshTick, retryCount]);

  if (loading) {
    return (
      <div className="analytics-loading" data-testid="prof-clients-loading">
        Loading Client &amp; Service Profitability rankings...
      </div>
    );
  }

  if (error) {
    return (
      <div className="analytics-notice error" data-testid="prof-clients-error">
        <strong>Error loading client profitability:</strong> {error}
        <button
          type="button"
          className="btn btn-secondary"
          style={{ marginLeft: '1rem' }}
          onClick={() => setRetryCount((c) => c + 1)}
          data-testid="prof-clients-retry"
        >
          Retry
        </button>
      </div>
    );
  }

  if (!data) return null;

  return (
    <div className="analytics-tab-content" data-testid="prof-clients-tab">
      {data.isMixedCurrency && (
        <div className="analytics-notice warning" style={{ marginBottom: '1rem' }}>
          <strong>Currency-Partitioned Ranking:</strong> Clients are ranked strictly within compatible currency groups. Incomparable denominations are never ranked together.
        </div>
      )}

      {data.currencyGroups.length === 0 ? (
        <div className="analytics-card">
          <div className="analytics-empty" data-testid="prof-clients-empty">
            No client billing or operating cost records found for this scope and period.
          </div>
        </div>
      ) : (
        data.currencyGroups.map((group) => (
          <div className="analytics-card" key={group.currencyCode} style={{ marginBottom: '1.25rem' }}>
            <h2 className="analytics-card-title">
              Client Contribution Ranking — {group.currencyCode} ({group.clientCount} client{group.clientCount === 1 ? '' : 's'})
            </h2>
            <div className="analytics-table-wrapper" tabIndex={0} role="region" aria-label="Client Service Profitability data table">
              <table className="analytics-table" data-testid={`prof-clients-table-${group.currencyCode}`}>
                <thead>
                  <tr>
                    <th>Rank</th>
                    <th>Client</th>
                    <th>Operating Revenue</th>
                    <th>Direct Cost</th>
                    <th>Allocated Shared Cost</th>
                    <th>Authoritative Contribution</th>
                    <th>Partial Margin %</th>
                    <th>Estimated Cost</th>
                    <th>Classification</th>
                    <th>Completeness</th>
                    <th>Action</th>
                  </tr>
                </thead>
                <tbody>
                  {group.clients.map((c) => (
                    <tr key={`${group.currencyCode}-${c.clientId}`} data-testid={`prof-client-row-${c.clientCode}`}>
                      <td>#{c.rankWithinCurrency}</td>
                      <td>
                        <strong>{c.clientName}</strong>
                        <div style={{ fontSize: '0.8rem', opacity: 0.75 }}>{c.clientCode}</div>
                      </td>
                      <td>{formatMoney(c.operatingRevenue, c.currencyCode)}</td>
                      <td>{formatMoney(c.directAttributableCost, c.currencyCode)}</td>
                      <td>{formatMoney(c.allocatedSharedCost, c.currencyCode)}</td>
                      <td><strong>{formatMoney(c.authoritativeContribution, c.currencyCode)}</strong></td>
                      <td>{formatPercent(c.partialContributionMarginPercent ?? c.contributionMarginPercent)}</td>
                      <td>{formatMoney(c.separatelyTrackedEstimatedCost, c.currencyCode)}</td>
                      <td>
                        <span
                          className={`analytics-badge ${
                            c.segmentClassification === 'PartialPositiveContribution'
                              ? 'success'
                              : c.segmentClassification === 'PartialNegativeContribution'
                                ? 'error'
                                : 'warning'
                          }`}
                          data-testid={`prof-client-class-${c.clientCode}`}
                        >
                          {c.segmentClassification}
                        </span>
                      </td>
                      <td>{c.valuationCompleteness}</td>
                      <td>
                        <button
                          type="button"
                          className="btn btn-secondary"
                          onClick={() => onSelectClientFilter(c.clientId)}
                          data-testid={`prof-drilldown-${c.clientCode}`}
                        >
                          Filter Client
                        </button>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </div>
        ))
      )}

      {/* Service Category Profitability Breakdown */}
      <div className="analytics-card">
        <h2 className="analytics-card-title">Service Category Breakdown (Storage / Handling / Freight / VAS)</h2>
        {data.serviceBreakdowns.length === 0 ? (
          <div className="analytics-empty">No invoiced service category lines found for this period.</div>
        ) : (
          <div className="analytics-table-wrapper" tabIndex={0} role="region" aria-label="Client Service Profitability data table 2">
            <table className="analytics-table" data-testid="prof-services-table">
              <thead>
                <tr>
                  <th>Service Category</th>
                  <th>Currency</th>
                  <th>Line Count</th>
                  <th>Operating Revenue</th>
                  <th>Direct Cost</th>
                  <th>Allocated Cost</th>
                  <th>Contribution</th>
                  <th>Margin %</th>
                  <th>Cost Provenance</th>
                </tr>
              </thead>
              <tbody>
                {data.serviceBreakdowns.map((s) => (
                  <tr key={`${s.currencyCode}-${s.serviceCategory}`}>
                    <td><strong>{s.serviceCategory}</strong></td>
                    <td>{s.currencyCode}</td>
                    <td>{s.activityCount}</td>
                    <td>{formatMoney(s.operatingRevenue, s.currencyCode)}</td>
                    <td>{formatMoney(s.directCost, s.currencyCode)}</td>
                    <td>{formatMoney(s.allocatedCost, s.currencyCode)}</td>
                    <td>{formatMoney(s.contribution, s.currencyCode)}</td>
                    <td>{formatPercent(s.partialContributionMarginPercent ?? s.contributionMarginPercent)}</td>
                    <td>{s.costProvenance}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </div>
    </div>
  );
};
