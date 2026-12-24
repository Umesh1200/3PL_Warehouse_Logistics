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

function getHttpStatus(err: unknown): number | null {
  if (!err || typeof err !== 'object') return null;
  const e = err as { response?: { status?: number }; status?: number };
  return e.response?.status ?? e.status ?? null;
}

export const AbcClassificationTab: React.FC<Props> = ({
  facilityId,
  countryCode,
  clientId,
  observationWindow,
  canManageAbc,
  refreshTick,
}) => {
  const [criteria, setCriteria] = useState<AbcCriteriaValue>('AnnualConsumptionValue');
  const [selectedCurrency, setSelectedCurrency] = useState<string>('');
  const [knownCurrencies, setKnownCurrencies] = useState<string[]>([]);
  const [summary, setSummary] = useState<AbcClassificationSummaryDto | null>(null);
  const [rankedSkus, setRankedSkus] = useState<AbcRankedSkuDto[]>([]);
  const [paretoSkus, setParetoSkus] = useState<AbcRankedSkuDto[]>([]);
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
  const activeScopeRef = useRef(`${facilityId}::${clientId ?? 'all'}::${observationWindow}`);
  activeScopeRef.current = `${facilityId}::${clientId ?? 'all'}::${observationWindow}`;

  useEffect(() => {
    const seq = ++reqSeq.current;
    const controller = new AbortController();
    setLoading(true);
    setError(null);
    setSummary(null);
    setRankedSkus([]);
    setParetoSkus([]);
    setMigration(null);

    const load = async () => {
      try {
        // Primary summary query: only 404 is treated as empty; 401/403/5xx/network errors surface explicitly.
        let sumRes: AbcClassificationSummaryDto | null = null;
        try {
          sumRes = await inventoryIntelligenceApi.getAbcSummary(facilityId, {
            clientId,
            criteria,
            window: observationWindow,
            currency: selectedCurrency || null,
            signal: controller.signal,
          });
        } catch (sumErr: unknown) {
          if (controller.signal.aborted || seq !== reqSeq.current) return;
          const status = getHttpStatus(sumErr);
          if (status === 404) {
            sumRes = null;
          } else {
            throw sumErr;
          }
        }

        const polRes = await inventoryIntelligenceApi
          .getAbcPolicy(facilityId, clientId, controller.signal)
          .catch((polErr: unknown) => {
            if (getHttpStatus(polErr) === 404) return null;
            return null;
          });

        if (controller.signal.aborted || seq !== reqSeq.current) return;

        let skuRes: AbcRankedSkuDto[] = [];
        let paretoRes: AbcRankedSkuDto[] = [];
        if (sumRes && sumRes.totalSkus > 0) {
          const paretoCurrency =
            selectedCurrency ||
            (sumRes.isMixedCurrency && sumRes.currencyPartitions.length > 0
              ? sumRes.currencyPartitions[0].currency
              : null);

          const [pageRows, fullParetoRows] = await Promise.all([
            inventoryIntelligenceApi.getAbcRankedSkus(facilityId, {
              clientId,
              criteria,
              window: observationWindow,
              currency: selectedCurrency || null,
              page,
              pageSize: 20,
              signal: controller.signal,
            }),
            inventoryIntelligenceApi.getAbcRankedSkus(facilityId, {
              clientId,
              criteria,
              window: observationWindow,
              currency: paretoCurrency,
              page: 1,
              pageSize: 100,
              signal: controller.signal,
            }),
          ]);
          skuRes = pageRows;
          paretoRes = fullParetoRows;
        }

        if (controller.signal.aborted || seq !== reqSeq.current) return;
        setSummary(sumRes);
        if (sumRes && (sumRes.currencyPartitions?.length ?? 0) > 1) {
          setKnownCurrencies(sumRes.currencyPartitions.map((p) => p.currency));
        }
        setRankedSkus(skuRes);
        setParetoSkus(paretoRes);
        setPolicy(polRes);
        if (polRes) {
          setPolicyName(polRes.name);
          setClassAPct(polRes.classACumulativeThresholdPercent);
          setClassBPct(polRes.classBCumulativeThresholdPercent);
        }

        if (sumRes && sumRes.version > 1) {
          const mig = await inventoryIntelligenceApi
            .getAbcMigration(facilityId, sumRes.version - 1, sumRes.version, {
              clientId,
              criteria,
              window: observationWindow,
              currency: selectedCurrency || null,
              signal: controller.signal,
            })
            .catch(() => null);
          if (!controller.signal.aborted && seq === reqSeq.current) {
            setMigration(mig);
          }
        } else {
          setMigration(null);
        }
      } catch (err: unknown) {
        if (controller.signal.aborted || seq !== reqSeq.current) return;
        const status = getHttpStatus(err);
        if (status === 401 || status === 403) {
          setError(`Access denied (HTTP ${status}): You are not authorized to view ABC Classification for this scope.`);
        } else {
          setError(err instanceof Error ? err.message : 'Failed to load ABC Classification data.');
        }
      } finally {
        if (!controller.signal.aborted && seq === reqSeq.current) setLoading(false);
      }
    };

    void load();
    return () => controller.abort();
  }, [facilityId, clientId, criteria, observationWindow, selectedCurrency, page, refreshTick, localRefresh]);

  const handleRunBatch = async () => {
    const scopeAtStart = activeScopeRef.current;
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
      if (activeScopeRef.current !== scopeAtStart) return;
      setSummary(result.summary);
      setRankedSkus(result.rankedSkus.slice(0, 20));
      setParetoSkus(result.rankedSkus.slice(0, 100));
      setActionBanner(`ABC batch v${result.summary.version} completed (${result.summary.totalSkus} SKUs classified).`);
      setLocalRefresh((n) => n + 1);
    } catch (err: unknown) {
      if (activeScopeRef.current !== scopeAtStart) return;
      setActionBanner(err instanceof Error ? `Batch failed: ${err.message}` : 'Batch calculation failed.');
    } finally {
      if (activeScopeRef.current === scopeAtStart) setActionBusy(false);
    }
  };

  const handleSavePolicy = async (e: React.FormEvent) => {
    e.preventDefault();
    const scopeAtStart = activeScopeRef.current;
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
      if (activeScopeRef.current !== scopeAtStart) return;
      setPolicy(saved);
      setShowPolicyForm(false);
      setActionBanner(`Saved ABC policy "${saved.name}" (v${saved.version}).`);
    } catch (err: unknown) {
      if (activeScopeRef.current !== scopeAtStart) return;
      setActionBanner(err instanceof Error ? `Policy save failed: ${err.message}` : 'Failed to save ABC policy.');
    } finally {
      if (activeScopeRef.current === scopeAtStart) setActionBusy(false);
    }
  };

  if (loading && !summary && rankedSkus.length === 0) {
    return <AnalyticsLoadingState label="Loading ABC Pareto Classification…" />;
  }
  if (error) return <AnalyticsErrorState message={error} onRetry={() => setLocalRefresh((n) => n + 1)} />;

  const selectedCriteriaMeta = CRITERIA_OPTIONS.find((c) => c.value === criteria);
  const availableCurrencies =
    (summary?.currencyPartitions?.length ?? 0) > 1
      ? summary!.currencyPartitions.map((p) => p.currency)
      : knownCurrencies.length > 1
        ? knownCurrencies
        : (summary?.currencyPartitions ?? []).map((p) => p.currency);
  const paretoCurrencyLabel =
    selectedCurrency ||
    (summary?.isMixedCurrency && availableCurrencies.length > 0
      ? availableCurrencies[0]
      : summary?.effectiveCurrency ?? null);
  const paretoTotalSkusInScope =
    paretoCurrencyLabel && summary?.currencyPartitions
      ? summary.currencyPartitions.find((p) => p.currency === paretoCurrencyLabel)?.skuCount ?? paretoSkus.length
      : summary?.totalSkus ?? paretoSkus.length;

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
                setSelectedCurrency('');
                setKnownCurrencies([]);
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
          {(availableCurrencies.length > 1 || selectedCurrency !== '') && (
            <div className="analytics-filter-field" style={{ minWidth: 180 }}>
              <label htmlFor="abc-currency-select">Currency Partition</label>
              <select
                id="abc-currency-select"
                data-testid="abc-currency-select"
                value={selectedCurrency}
                onChange={(e) => {
                  setSelectedCurrency(e.target.value);
                  setPage(1);
                }}
              >
                <option value="">All Partitions ({availableCurrencies.join(' / ')})</option>
                {availableCurrencies.map((c) => (
                  <option key={c} value={c}>
                    {c} Partition Only
                  </option>
                ))}
              </select>
            </div>
          )}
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
          description={`No ABC Pareto classification batch has been calculated for this scope (${criteria}, ${observationWindow}).`}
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
              unavailableLabel={
                summary.isMixedCurrency
                  ? 'Mixed Currencies (Partitioned)'
                  : summary.valuationStatus === 'HistoricalProvenanceUnavailable'
                    ? 'Historical Provenance Unavailable'
                    : 'Cost Unavailable'
              }
              subtitle={`Version v${summary.version} • Window: ${observationWindow} • ${selectedCriteriaMeta?.kind ?? 'Monetary'} basis`}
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
            skus={paretoSkus}
            totalSkusInScope={paretoTotalSkusInScope}
            currencyLabel={paretoCurrencyLabel}
            classAThresholdPercent={summary.classAThresholdPercent}
            classBThresholdPercent={summary.classBThresholdPercent}
          />

          <div className="analytics-panel" data-testid="abc-ranked-table-panel">
            <div className="analytics-panel-header">
              <h3>Ranked SKUs (v{summary.version})</h3>
              <div className="analytics-panel-subtitle">
                Basis: {summary.criteriaUsed} ({selectedCriteriaMeta?.kind === 'Physical' ? 'Physical volume/frequency' : 'Currency-partitioned consumption value'}) • Window: {observationWindow}
              </div>
            </div>
            <div className="analytics-table-wrap" tabIndex={0} role="region" aria-label="Abc Classification data table">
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
                    <tr key={`${sku.itemId}-${sku.currency ?? 'none'}`}>
                      <td>{sku.isUnrankedMonetary || sku.rank <= 0 ? 'Unranked' : `#${sku.rank}`}</td>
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
                      <td>{sku.isUnrankedMonetary ? '—' : `${sku.cumulativeContributionPercent.toFixed(2)}%`}</td>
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
                {migration.isCompatible && (
                  <div className="analytics-panel-subtitle">
                    Promoted: {migration.promotionsCount} • Demoted: {migration.demotionsCount} • Unchanged: {migration.unchangedCount}
                  </div>
                )}
              </div>
              {!migration.isCompatible ? (
                <div className="analytics-notice warning" data-testid="abc-migration-incompatible">
                  <span>{migration.incompatibilityReason || 'Selected ABC versions have incompatible criteria, observation window, or currency partitions.'}</span>
                </div>
              ) : (
                migration.migrations.length > 0 && (
                  <div className="analytics-table-wrap" tabIndex={0} role="region" aria-label="Abc Classification data table 2">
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
                            <td>{m.baseClass ?? 'New'}</td>
                            <td>{m.targetClass}</td>
                            <td>{m.migrationType}</td>
                            <td>{m.rankDelta > 0 ? `+${m.rankDelta}` : m.rankDelta}</td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  </div>
                )
              )}
            </div>
          )}
        </>
      )}

      <AnalyticsMethodologyNotice
        methodology="ABC stratification uses deterministic Pareto cumulative ranking inside independent currency partitions for monetary criteria (never comparing raw values across currencies) and volume/frequency ranking for physical criteria. SKUs lacking valuation evidence remain unranked for monetary classification."
        provenance={policy ? `Effective Policy: ${policy.name} (v${policy.version}, Window: ${policy.observationWindow})` : 'Default Global ABC Policy'}
      />
    </div>
  );
};
