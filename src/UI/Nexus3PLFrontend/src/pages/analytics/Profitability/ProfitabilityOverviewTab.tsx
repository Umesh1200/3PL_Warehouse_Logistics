import React, { useEffect, useState } from 'react';
import {
  AnalyticsKpiCard,
  AnalyticsMethodologyNotice,
  FreshnessBadge,
  HorizontalBarChart,
} from '../../../components/analytics';
import {
  formatMoney,
  formatPercent,
  getProfitabilityOverview,
  recalculateProfitability,
  type ProfitabilityOverviewDto,
  type ProfitabilityRecalculationResultDto,
} from '../../../services/profitabilityAnalyticsApi';

interface ProfitabilityOverviewTabProps {
  facilityId: string;
  clientId: string | null;
  startDate: string;
  endDate: string;
  refreshTick: number;
  canRecalculate: boolean;
  onRecalculated: () => void;
}

export const ProfitabilityOverviewTab: React.FC<ProfitabilityOverviewTabProps> = ({
  facilityId,
  clientId,
  startDate,
  endDate,
  refreshTick,
  canRecalculate,
  onRecalculated,
}) => {
  const [data, setData] = useState<ProfitabilityOverviewDto | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [retryCount, setRetryCount] = useState(0);
  const [reportingCurrency, setReportingCurrency] = useState<string>('');
  const [recalcBusy, setRecalcBusy] = useState(false);
  const [recalcResult, setRecalcResult] = useState<ProfitabilityRecalculationResultDto | null>(null);
  const [recalcError, setRecalcError] = useState<string | null>(null);

  useEffect(() => {
    const controller = new AbortController();
    setLoading(true);
    setError(null);

    getProfitabilityOverview(
      {
        startDateUtc: startDate,
        endDateUtc: endDate,
        facilityId: facilityId || null,
        clientId,
        reportingCurrency: reportingCurrency || null,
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
          setError(err instanceof Error ? err.message : 'Failed to load profitability overview.');
          setLoading(false);
        }
      });

    return () => controller.abort();
  }, [facilityId, clientId, startDate, endDate, reportingCurrency, refreshTick, retryCount]);

  const handleRecalculate = async () => {
    if (!facilityId || recalcBusy) return;
    setRecalcBusy(true);
    setRecalcError(null);
    setRecalcResult(null);
    try {
      const res = await recalculateProfitability({
        facilityId,
        startDateUtc: startDate,
        endDateUtc: endDate,
      });
      setRecalcResult(res);
      onRecalculated();
    } catch (err) {
      setRecalcError(err instanceof Error ? err.message : 'Profitability recalculation failed.');
    } finally {
      setRecalcBusy(false);
    }
  };

  if (loading) {
    return (
      <div className="analytics-loading" data-testid="prof-overview-loading">
        Loading Operational Contribution &amp; Profitability overview...
      </div>
    );
  }

  if (error) {
    return (
      <div className="analytics-notice error" data-testid="prof-overview-error">
        <strong>Error loading profitability overview:</strong> {error}
        <button
          type="button"
          className="btn btn-secondary"
          style={{ marginLeft: '1rem' }}
          onClick={() => setRetryCount((c) => c + 1)}
          data-testid="prof-overview-retry"
        >
          Retry
        </button>
      </div>
    );
  }

  if (!data) {
    return null;
  }

  const singlePartition = data.currencyPartitions.length === 1 ? data.currencyPartitions[0] : null;

  return (
    <div className="analytics-tab-content" data-testid="prof-overview-tab">
      <div className="analytics-section-header" style={{ display: 'flex', justifyContent: 'space-between', flexWrap: 'wrap', gap: '0.75rem', alignItems: 'center', marginBottom: '1rem' }}>
        <div style={{ display: 'flex', alignItems: 'center', gap: '0.75rem', flexWrap: 'wrap' }}>
          <FreshnessBadge
            calculatedAtUtc={data.calculatedAtUtc}
            facilityTimezone={data.facilityTimezone}
            facilityLocalDate={data.facilityLocalDate}
            countryCode={data.countryCode}
          />
          <span className="analytics-badge" data-testid="prof-completeness-badge">
            Completeness: {data.valuationCompletenessStatus}
          </span>
          <span className="analytics-badge" data-testid="prof-metric-label-badge">
            Metric: {data.metricLabel} (Tax-Excluded)
          </span>
          {data.facilityTimezone && (
            <span className="analytics-meta-chip">
              TZ: {data.facilityTimezone} ({data.facilityLocalDate ?? 'N/A'})
            </span>
          )}
        </div>

        <div style={{ display: 'flex', alignItems: 'center', gap: '0.75rem', flexWrap: 'wrap' }}>
          <label style={{ fontSize: '0.85rem', display: 'flex', alignItems: 'center', gap: '0.4rem' }}>
            Reporting FX:
            <select
              value={reportingCurrency}
              onChange={(e) => setReportingCurrency(e.target.value)}
              data-testid="prof-fx-currency-select"
              style={{ padding: '0.35rem 0.5rem' }}
            >
              <option value="">Native Partitions Only</option>
              <option value="USD">Convert to USD (Approved FX)</option>
              <option value="NPR">Convert to NPR (Approved FX)</option>
              <option value="EUR">Convert to EUR (Approved FX)</option>
            </select>
          </label>

          {canRecalculate && !clientId && (
            <button
              type="button"
              className="btn btn-primary"
              disabled={recalcBusy || !facilityId}
              onClick={handleRecalculate}
              data-testid="prof-recalculate-btn"
            >
              {recalcBusy ? 'Recalculating...' : 'Recalculate Profitability'}
            </button>
          )}
        </div>
      </div>

      {recalcResult && (
        <div className="analytics-notice success" data-testid="prof-recalc-success" style={{ marginBottom: '1rem' }}>
          <strong>Recalculation Completed:</strong> Evaluated {recalcResult.invoicesEvaluated} invoice(s),{' '}
          {recalcResult.creditNotesEvaluated} credit note(s), {recalcResult.carrierCostRecordsEvaluated} carrier cost record(s),
          and rebuilt {recalcResult.currencyPartitionsRebuilt ?? recalcResult.dailySummariesRebuilt} currency-partitioned daily row(s).
        </div>
      )}

      {recalcError && (
        <div className="analytics-notice error" data-testid="prof-recalc-error" style={{ marginBottom: '1rem' }}>
          <strong>Recalculation Failed:</strong> {recalcError}
        </div>
      )}

      {data.isMixedCurrency && (
        <div className="analytics-notice warning" data-testid="prof-mixed-currency-banner" style={{ marginBottom: '1rem' }}>
          <strong>Multi-Currency Partitioning Active:</strong> Monetary values span {data.currencyPartitions.length} currencies (
          {data.currencyPartitions.map((p) => p.currencyCode).join(', ')}). Native partitions are never summed raw; select an Approved FX reporting currency to view converted equivalents where authoritative FX rates exist.
        </div>
      )}

      {/* Executive KPI Summary Strip */}
      <div className="analytics-kpi-grid" data-testid="prof-kpi-grid">
        <AnalyticsKpiCard
          title="Net Operating Revenue (Tax-Excluded)"
          value={
            singlePartition
              ? formatMoney(singlePartition.operatingRevenue, singlePartition.currencyCode)
              : data.currencyPartitions.length > 1
                ? `${data.currencyPartitions.length} Currency Partitions`
                : 'No Data'
          }
          subtitle={
            singlePartition
              ? `${singlePartition.invoiceCount} issued invoice(s) • Tax excluded: ${formatMoney(singlePartition.taxCollectedExcluded, singlePartition.currencyCode)}`
              : 'View native currency partitions below'
          }
        />
        <AnalyticsKpiCard
          title="Authoritative Operating Cost"
          value={
            singlePartition
              ? formatMoney(singlePartition.totalAuthoritativeCost, singlePartition.currencyCode)
              : data.currencyPartitions.length > 1
                ? 'Partitioned Below'
                : 'Unavailable'
          }
          subtitle={
            singlePartition
              ? `Direct: ${formatMoney(singlePartition.directAttributableCost, singlePartition.currencyCode)} • Allocated: ${formatMoney(singlePartition.allocatedSharedCost, singlePartition.currencyCode)}`
              : 'Direct + Allocated Shared (Excludes Estimated)'
          }
        />
        <AnalyticsKpiCard
          title="Partial Operational Contribution"
          value={
            singlePartition
              ? formatMoney(singlePartition.authoritativeContribution, singlePartition.currencyCode)
              : data.currencyPartitions.length > 1
                ? 'Partitioned Below'
                : 'Unavailable'
          }
          subtitle={
            singlePartition
              ? `Partial Margin: ${formatPercent(singlePartition.partialContributionMarginPercent ?? singlePartition.authoritativeContributionMarginPercent)} • Status: ${singlePartition.completenessStatus}`
              : 'Not audited Net Profit (excludes unmodeled facility lease/depreciation)'
          }
        />
        <AnalyticsKpiCard
          title="Client Segments Evaluated"
          value={String(data.activeClientsEvaluated)}
          subtitle={`Partial Positive: ${data.partialPositiveClientSegmentsCount ?? 0} • Partial Negative: ${data.partialNegativeClientSegmentsCount ?? data.lossMakingClientSegmentsCount} • Incomplete: ${data.incompleteClientSegmentsCount}`}
        />
      </div>

      {/* Native Currency Partitions Table */}
      <div className="analytics-card" style={{ marginTop: '1.25rem' }}>
        <h2 className="analytics-card-title">Native Currency Operational Contribution Partitions</h2>
        {data.currencyPartitions.length === 0 ? (
          <div className="analytics-empty" data-testid="prof-overview-empty">
            No authoritative commercial billing or cost records found in the selected facility and date window.
          </div>
        ) : (
          <div className="analytics-table-wrapper" tabIndex={0} role="region" aria-label="Profitability Overview data table">
            <table className="analytics-table" data-testid="prof-currency-partitions-table">
              <thead>
                <tr>
                  <th>Currency</th>
                  <th>Net Operating Revenue</th>
                  <th>Tax Excluded</th>
                  <th>Direct Cost</th>
                  <th>Allocated Shared Cost</th>
                  <th>Authoritative Contribution</th>
                  <th>Partial Margin %</th>
                  <th>Estimated Cost (Separate)</th>
                  <th>Completeness</th>
                  {reportingCurrency && <th>Approved FX ({reportingCurrency})</th>}
                </tr>
              </thead>
              <tbody>
                {data.currencyPartitions.map((p) => (
                  <tr key={p.currencyCode} data-testid={`prof-partition-row-${p.currencyCode}`}>
                    <td><strong>{p.currencyCode}</strong></td>
                    <td>{formatMoney(p.operatingRevenue, p.currencyCode)}</td>
                    <td>{formatMoney(p.taxCollectedExcluded, p.currencyCode)}</td>
                    <td>{formatMoney(p.directAttributableCost, p.currencyCode)}</td>
                    <td>{formatMoney(p.allocatedSharedCost, p.currencyCode)}</td>
                    <td><strong>{formatMoney(p.authoritativeContribution, p.currencyCode)}</strong></td>
                    <td>{formatPercent(p.partialContributionMarginPercent ?? p.authoritativeContributionMarginPercent)}</td>
                    <td>{formatMoney(p.separatelyTrackedEstimatedCost, p.currencyCode)}</td>
                    <td>{p.completenessStatus}</td>
                    {reportingCurrency && (
                      <td data-testid={`prof-fx-cell-${p.currencyCode}`}>
                        {p.fxStatus === 'ConvertedApprovedFx' || p.fxStatus === 'SameCurrency'
                          ? `${formatMoney(p.convertedAuthoritativeContribution, p.convertedReportingCurrencyCode)} (@ ${p.appliedFxRate})`
                          : p.fxStatus}
                      </td>
                    )}
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </div>

      {/* Daily Contribution Trend Chart (per currency) */}
      {data.dailyTrends.length > 0 && (
        <div className="analytics-card" style={{ marginTop: '1.25rem' }}>
          <h2 className="analytics-card-title">Daily Net Operating Revenue vs Authoritative Cost</h2>
          <HorizontalBarChart
            title="Daily Net Operating Revenue vs Authoritative Cost"
            items={data.dailyTrends.slice(-14).map((t) => ({
              id: `${t.dateUtc}-${t.currencyCode}`,
              label: `${t.dateUtc.slice(0, 10)} (${t.currencyCode})`,
              value: Math.max(0, t.operatingRevenue ?? 0),
              displayValue: `Rev ${formatMoney(t.operatingRevenue, t.currencyCode)} | Cost ${formatMoney(t.authoritativeCost, t.currencyCode)} | Contrib ${formatMoney(t.authoritativeContribution, t.currencyCode)}`,
            }))}
          />
        </div>
      )}

      <AnalyticsMethodologyNotice
        title="Accounting Methodology & Non-Operating Exclusions"
        methodology={[
          ...Object.entries(data.metricDefinitions).map(([k, v]) => `${k}: ${v}`),
          ...data.missingCostCategories.map((c) => `Unmodeled Cost Pool: ${c}`),
          ...data.excludedNonOperatingItems.map((e) => `Excluded: ${e}`),
        ].join(' ')}
        provenance={`Basis: ${data.revenueRecognitionBasis} | Completeness: ${data.valuationCompletenessStatus}`}
      />
    </div>
  );
};
