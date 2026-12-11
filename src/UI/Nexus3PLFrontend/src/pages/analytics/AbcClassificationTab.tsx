import React, { useEffect, useRef, useState } from 'react';
import {
  AnalyticsEmptyState,
  AnalyticsErrorState,
  AnalyticsKpiCard,
  AnalyticsLoadingState,
  AnalyticsMethodologyNotice,
  CurrencyPartitionCard,
  FreshnessBadge,
  ParetoCurveSvg,
} from '../../components/analytics';
import {
  inventoryIntelligenceApi,
  type AbcClassificationPolicyDto,
  type AbcClassificationSummaryDto,
  type AbcCriteriaValue,
  type AbcMigrationAnalysisDto,
  type AbcRankedSkuDto,
  type ObservationWindowValue,
} from '../../services/inventoryIntelligenceApi';
import { formatCurrency, formatNumber } from '../../utils/formatters';

interface Props {
  facilityId: string;
  countryCode?: string | null;
  clientId: string | null;
  observationWindow: ObservationWindowValue;
  canManageAbc: boolean;
  refreshTick: number;
}

const CRITERIA_OPTIONS: { value: AbcCriteriaValue; label: string; kind: 'Monetary' | 'Physical' }[] = [
  { value: 'AnnualConsumptionValue', label: 'Annual Consumption Value (Monetary)', kind: 'Monetary' },
  { value: 'UnitVelocity', label: 'Unit Velocity (Physical Units)', kind: 'Physical' },
  { value: 'PickFrequency', label: 'Pick Frequency (Physical Picks)', kind: 'Physical' },
  { value: 'OrderLineContribution', label: 'Order Line Contribution (Frequency)', kind: 'Physical' },
  { value: 'WeightedComposite', label: 'Weighted Composite (Multi-Factor)', kind: 'Monetary' },
];

export const AbcClassificationTab: React.FC<Props> = ({
  facilityId,
  countryCode,
  clientId,
  observationWindow,
  canManageAbc,
  refreshTick,
}) => {
  const [criteria, setCriteria] = useState<AbcCriteriaValue>('AnnualConsumptionValue');
  const [summary, setSummary] = useState<AbcClassificationSummaryDto | null>(null);
  const [rankedSkus, setRankedSkus] = useState<AbcRankedSkuDto[]>([]);
  const [policy, setPolicy] = useState<AbcClassificationPolicyDto | null>(null);
  const [migration, setMigration] = useState<AbcMigrationAnalysisDto | null>(null);
  const [page, setPage] = useState(1);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [actionBusy, setActionBusy] = useState(false);
  const [actionBanner, setActionBanner] = useState<string | null>(null);
  const [showPolicyForm, setShowPolicyForm] = useState(false);
  const [policyName, setPolicyName] = useState('Standard ABC Policy');
  const [classAPct, setClassAPct] = useState(80);
  const [classBPct, setClassBPct] = useState(95);
  const [localRefresh, setLocalRefresh] = useState(0);
  const reqSeq = useRef(0);

  useEffect(() => {
    const seq = ++reqSeq.current;
    setLoading(true);
    setError(null);

    const load = async () => {
      try {
        const [sumRes, skuRes, polRes] = await Promise.all([
          inventoryIntelligenceApi.getAbcSummary(facilityId, { clientId, criteria }).catch(() => null),
          inventoryIntelligenceApi.getAbcRankedSkus(facilityId, { clientId, criteria, page, pageSize: 20 }).catch(() => []),
          inventoryIntelligenceApi.getAbcPolicy(facilityId, clientId).catch(() => null),
        ]);

        if (seq !== reqSeq.current) return;
        setSummary(sumRes);
        setRankedSkus(skuRes);
        setPolicy(polRes);
        if (polRes) {
          setPolicyName(polRes.name);
          setClassAPct(polRes.classACumulativeThresholdPercent);
          setClassBPct(polRes.classBCumulativeThresholdPercent);
        }

        if (sumRes && sumRes.version > 1) {
          const mig = await inventoryIntelligenceApi
            .getAbcMigration(facilityId, sumRes.version - 1, sumRes.version, clientId)
            .catch(() => null);
          if (seq === reqSeq.current) setMigration(mig);
        } else {
          setMigration(null);
        }
      } catch (err: unknown) {
        if (seq !== reqSeq.current) return;
        setError(err instanceof Error ? err.message : 'Failed to load ABC Classification data.');
      } finally {
        if (seq === reqSeq.current) setLoading(false);
      }
    };

    void load();
  }, [facilityId, clientId, criteria, page, refreshTick, localRefresh]);

  const handleRunBatch = async () => {
    setActionBusy(true);
    setActionBanner(null);
    try {
      // Respect P751A-F06-R02: only pass policyId when its client scope matches the current clientId scope
      const compatiblePolicyId =
        policy && (!policy.clientId || (clientId && policy.clientId === clientId)) ? policy.id : null;
      const result = await inventoryIntelligenceApi.executeAbcBatch(facilityId, {
        facilityId,
        clientId,
        policyId: compatiblePolicyId,
        criteriaOverride: criteria,
        windowOverride: observationWindow,
      });
      setSummary(result.summary);
      setRankedSkus(result.rankedSkus.slice(0, 20));
      setActionBanner(`ABC batch v${result.summary.version} completed (${result.summary.totalSkus} SKUs classified).`);
      setLocalRefresh((n) => n + 1);
    } catch (err: unknown) {
      setActionBanner(err instanceof Error ? `Batch failed: ${err.message}` : 'Batch calculation failed.');
    } finally {
      setActionBusy(false);
    }
  };

  const handleSavePolicy = async (e: React.FormEvent) => {
    e.preventDefault();
    setActionBusy(true);
    setActionBanner(null);
    try {
      const saved = await inventoryIntelligenceApi.upsertAbcPolicy({
        id: policy?.facilityId === facilityId && (policy?.clientId ?? null) === (clientId ?? null) ? policy.id : null,
        facilityId,
        clientId,
        name: policyName.trim() || 'Facility ABC Policy',
        criteria,
        classACumulativeThresholdPercent: Number(classAPct),
        classBCumulativeThresholdPercent: Number(classBPct),
        observationWindow,
        isActive: true,
      });
      setPolicy(saved);
      setShowPolicyForm(false);
      setActionBanner(`Saved ABC policy "${saved.name}" (v${saved.version}).`);
    } catch (err: unknown) {
      setActionBanner(err instanceof Error ? `Policy save failed: ${err.message}` : 'Failed to save ABC policy.');
    } finally {
      setActionBusy(false);
    }
  };

  if (loading && !summary && rankedSkus.length === 0) {
    return <AnalyticsLoadingState label="Loading ABC Pareto Classification…" />;
  }
  if (error) return <AnalyticsErrorState message={error} onRetry={() => setLocalRefresh((n) => n + 1)} />;

  const selectedCriteriaMeta = CRITERIA_OPTIONS.find((c) => c.value === criteria);

  return (
    <div className="analytics-page" data-testid="tab-panel-abc">
      <div className="analytics-header-row">
        <div className="analytics-filter-controls">
          <div className="analytics-filter-field" style={{ minWidth: 260 }}>
            <label htmlFor="abc-criteria-select">Classification Criteria</label>
            <select
              id="abc-criteria-select"
              data-testid="abc-criteria-select"
              value={criteria}
              onChange={(e) => {
                setCriteria(e.target.value as AbcCriteriaValue);
                setPage(1);
              }}
            >
              {CRITERIA_OPTIONS.map((opt) => (
                <option key={opt.value} value={opt.value}>
                  {opt.label}
                </option>
              ))}
            </select>
          </div>
          {summary && (
            <FreshnessBadge
              calculatedAtUtc={summary.calculatedAtUtc}
              facilityTimezone={summary.facilityTimezone}
              facilityLocalDate={summary.facilityLocalDate}
              countryCode={countryCode}
            />
          )}
        </div>

        {canManageAbc && (
          <div className="analytics-filter-actions">
            <button
              type="button"
              className="btn btn-secondary"
              onClick={() => setShowPolicyForm((v) => !v)}
              data-testid="abc-toggle-policy-btn"
            >
              {showPolicyForm ? 'Close Policy Form' : 'Configure ABC Policy'}
            </button>
            <button
              type="button"
              className="btn btn-primary"
              onClick={handleRunBatch}
              disabled={actionBusy}
              data-testid="abc-run-batch-btn"
            >
              {actionBusy ? 'Calculating…' : 'Run ABC Batch Calculation'}
            </button>
          </div>
        )}
      </div>

      {actionBanner && (
        <div className="analytics-notice info" role="status" data-testid="abc-action-banner">
          <span>{actionBanner}</span>
        </div>
      )}

      {showPolicyForm && canManageAbc && (
        <form className="analytics-panel" onSubmit={handleSavePolicy} data-testid="abc-policy-form">
          <h3>Configure Effective ABC Classification Policy</h3>
          <div className="analytics-form-grid">
            <div className="analytics-form-field">
              <label htmlFor="abc-pol-name">Policy Name</label>
              <input id="abc-pol-name" value={policyName} onChange={(e) => setPolicyName(e.target.value)} required />
            </div>
            <div className="analytics-form-field">
              <label htmlFor="abc-pol-a">Class A Cutoff (%)</label>
              <input id="abc-pol-a" type="number" min={10} max={90} value={classAPct} onChange={(e) => setClassAPct(Number(e.target.value))} required />
            </div>
            <div className="analytics-form-field">
              <label htmlFor="abc-pol-b">Class B Cutoff (%)</label>
              <input id="abc-pol-b" type="number" min={20} max={99} value={classBPct} onChange={(e) => setClassBPct(Number(e.target.value))} required />
            </div>
          </div>
          <div className="analytics-filter-actions">
            <button type="submit" className="btn btn-primary" disabled={actionBusy}>
              Save Policy
            </button>
          </div>
        </form>
      )}

      {!summary || typeof summary.totalSkus !== 'number' || summary.totalSkus <= 0 ? (
        <AnalyticsEmptyState
          title="No ABC Classification Snapshot Yet"
          description="No ABC Pareto classification batch has been calculated for this facility and client scope."
          action={
            canManageAbc ? (
              <button type="button" className="btn btn-primary" onClick={handleRunBatch} disabled={actionBusy}>
                Run ABC Batch Calculation
              </button>
            ) : undefined
          }
        />
      ) : (
        <>
          <div className="analytics-kpi-grid">
            <AnalyticsKpiCard
              title="Class A SKUs"
              value={formatNumber(summary.classACount)}
              subtitle={`${(summary.classAPercentOfSkus ?? 0).toFixed(1)}% of SKUs • Cutoff ≤ ${summary.classAThresholdPercent ?? 80}%`}
              tone="info"
              testId="kpi-abc-class-a"
            />
            <AnalyticsKpiCard
              title="Class B SKUs"
              value={formatNumber(summary.classBCount)}
              subtitle={`${(summary.classBPercentOfSkus ?? 0).toFixed(1)}% of SKUs • Cutoff ≤ ${summary.classBThresholdPercent ?? 95}%`}
              testId="kpi-abc-class-b"
            />
            <AnalyticsKpiCard
              title="Class C SKUs"
              value={formatNumber(summary.classCCount)}
              subtitle={`${(summary.classCPercentOfSkus ?? 0).toFixed(1)}% of SKUs • Long tail`}
              testId="kpi-abc-class-c"
            />
            <AnalyticsKpiCard
              title="Portfolio Valuation"
              value={
                summary.isMixedCurrency
                  ? null
                  : summary.authoritativeTotalPortfolioValue !== null && summary.effectiveCurrency
                    ? formatCurrency(summary.authoritativeTotalPortfolioValue, summary.effectiveCurrency, { countryCode: countryCode ?? undefined })
                    : null
              }
              unavailableLabel={summary.isMixedCurrency ? 'Mixed Currencies (Partitioned)' : 'Cost Unavailable'}
              subtitle={`Version v${summary.version} • Policy: ${summary.policyName} • ${selectedCriteriaMeta?.kind ?? 'Monetary'} basis`}
              tone={summary.isMixedCurrency || !summary.hasCompleteValuation ? 'warning' : 'success'}
              testId="kpi-abc-portfolio"
            />
          </div>

          <CurrencyPartitionCard
            title="ABC Annualized Consumption by Currency"
            partitions={summary.currencyPartitions ?? []}
            isMixedCurrency={summary.isMixedCurrency}
            valuationStatus={summary.valuationStatus}
            costUnavailableSkuCount={summary.costUnavailableSkuCount}
            countryCode={countryCode}
          />

          <ParetoCurveSvg
            skus={rankedSkus}
            classAThresholdPercent={summary.classAThresholdPercent}
            classBThresholdPercent={summary.classBThresholdPercent}
          />

          <div className="analytics-panel" data-testid="abc-ranked-table-panel">
            <div className="analytics-panel-header">
              <h3>Ranked SKUs (v{summary.version})</h3>
              <div className="analytics-panel-subtitle">
                Basis: {summary.criteriaUsed} ({selectedCriteriaMeta?.kind === 'Physical' ? 'Physical volume/frequency' : 'Consumption value'})
              </div>
            </div>
            <div className="analytics-table-wrap">
              <table className="analytics-table">
                <thead>
                  <tr>
                    <th>Rank</th>
                    <th>SKU</th>
                    <th>Class</th>
                    <th>Units Demanded</th>
                    <th>Picks</th>
                    <th>Unit Cost</th>
                    <th>Annualized Value</th>
                    <th>Cumulative %</th>
                    <th>Valuation</th>
                  </tr>
                </thead>
                <tbody>
                  {rankedSkus.map((sku) => (
                    <tr key={sku.itemId}>
                      <td>#{sku.rank}</td>
                      <td>
                        <strong>{sku.sku}</strong>
                        <div className="analytics-panel-subtitle">{sku.description}</div>
                      </td>
                      <td>{sku.abcClass}</td>
                      <td>{formatNumber(sku.totalUnitsDemanded)}</td>
                      <td>{formatNumber(sku.totalPickTasksCount)}</td>
                      <td>
                        {sku.isCostUnavailable || sku.authoritativeUnitCost === null
                          ? 'Unavailable'
                          : sku.currency
                            ? formatCurrency(sku.authoritativeUnitCost, sku.currency, { countryCode: countryCode ?? undefined })
                            : sku.authoritativeUnitCost.toFixed(2)}
                      </td>
                      <td>
                        {sku.isCostUnavailable || sku.authoritativeAnnualizedValue === null
                          ? 'Cost Unavailable'
                          : sku.currency
                            ? formatCurrency(sku.authoritativeAnnualizedValue, sku.currency, { countryCode: countryCode ?? undefined })
                            : sku.authoritativeAnnualizedValue.toFixed(2)}
                      </td>
                      <td>{sku.cumulativeContributionPercent.toFixed(2)}%</td>
                      <td>{sku.valuationStatus}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            <div className="analytics-pagination">
              <span>Page {page}</span>
              <div className="analytics-filter-actions">
                <button type="button" className="spatial-chip" disabled={page <= 1} onClick={() => setPage((p) => Math.max(1, p - 1))}>
                  Previous
                </button>
                <button type="button" className="spatial-chip" disabled={rankedSkus.length < 20} onClick={() => setPage((p) => p + 1)}>
                  Next
                </button>
              </div>
            </div>
          </div>

          {migration && (
            <div className="analytics-panel" data-testid="abc-migration-panel">
              <div className="analytics-panel-header">
                <h3>Historical Class Migration (v{migration.baseVersion} → v{migration.targetVersion})</h3>
                <div className="analytics-panel-subtitle">
                  Promoted: {migration.promotedCount} • Demoted: {migration.demotedCount} • Unchanged: {migration.unchangedCount}
                </div>
              </div>
              {migration.migrations.length > 0 && (
                <div className="analytics-table-wrap">
                  <table className="analytics-table">
                    <thead>
                      <tr>
                        <th>SKU</th>
                        <th>Previous</th>
                        <th>Current</th>
                        <th>Direction</th>
                        <th>Rank Delta</th>
                      </tr>
                    </thead>
                    <tbody>
                      {migration.migrations.slice(0, 15).map((m) => (
                        <tr key={m.itemId}>
                          <td><strong>{m.sku}</strong></td>
                          <td>{m.previousClass}</td>
                          <td>{m.currentClass}</td>
                          <td>{m.direction}</td>
                          <td>{m.rankDelta > 0 ? `+${m.rankDelta}` : m.rankDelta}</td>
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

      <AnalyticsMethodologyNotice
        methodology="ABC stratification uses deterministic Pareto cumulative ranking. Monetary criteria require authoritative item/movement unit costs without fabricated fallbacks and partition mixed currencies cleanly; physical criteria (Unit Velocity, Pick Frequency, Order Lines) rank solely by operational volume."
        provenance={policy ? `Effective Policy: ${policy.name} (v${policy.version}, Window: ${policy.observationWindow})` : 'Default Global ABC Policy'}
      />
    </div>
  );
};
