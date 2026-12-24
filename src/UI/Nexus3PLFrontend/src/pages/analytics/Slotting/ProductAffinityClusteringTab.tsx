import React, { useEffect, useRef, useState } from 'react';
import {
  slottingIntelligenceApi,
  ProductAffinityPairsPageDto,
  ProductAffinityClustersResponseDto,
  ProductAffinityPairDto,
  ProductAffinityClusterDto,
} from '../../../services/slottingIntelligenceApi';
import {
  AnalyticsKpiCard,
  AnalyticsMethodologyNotice,
  AnalyticsLoadingState,
  AnalyticsEmptyState,
  AnalyticsErrorState,
  FreshnessBadge,
  AffinityClusterSvg,
} from '../../../components/analytics';

export interface ProductAffinityClusteringTabProps {
  facilityId: string;
  effectiveClientId?: string;
  canManage: boolean;
  refreshTick: number;
}

export const ProductAffinityClusteringTab: React.FC<ProductAffinityClusteringTabProps> = ({
  facilityId,
  effectiveClientId,
  canManage,
  refreshTick,
}) => {
  const [pairsPage, setPairsPage] = useState<ProductAffinityPairsPageDto | null>(null);
  const [clustersResp, setClustersResp] = useState<ProductAffinityClustersResponseDto | null>(null);
  const [selectedPair, setSelectedPair] = useState<ProductAffinityPairDto | null>(null);
  const [selectedCluster, setSelectedCluster] = useState<ProductAffinityClusterDto | null>(null);

  const [search, setSearch] = useState('');
  const [minLift, setMinLift] = useState('');
  const [minSupport, setMinSupport] = useState('');
  const [minConfidence, setMinConfidence] = useState('');
  const [onlySignificant, setOnlySignificant] = useState(false);
  const [page, setPage] = useState(1);
  const pageSize = 20;

  const [loading, setLoading] = useState(true);
  const [mining, setMining] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [miningBanner, setMiningBanner] = useState<string | null>(null);
  const [localRetry, setLocalRetry] = useState(0);

  const reqSeq = useRef(0);
  const activeScopeRef = useRef(`${facilityId}::${effectiveClientId ?? 'ALL'}`);
  activeScopeRef.current = `${facilityId}::${effectiveClientId ?? 'ALL'}`;

  useEffect(() => {
    const controller = new AbortController();
    const seq = ++reqSeq.current;
    setLoading(true);
    setError(null);

    Promise.all([
      slottingIntelligenceApi.getAffinityPairs(
        facilityId,
        {
          clientId: effectiveClientId,
          search: search.trim() || undefined,
          minLift: minLift ? Number(minLift) : undefined,
          minSupport: minSupport ? Number(minSupport) : undefined,
          minConfidence: minConfidence ? Number(minConfidence) : undefined,
          onlySignificant,
          page,
          pageSize,
        },
        controller.signal
      ),
      slottingIntelligenceApi.getAffinityClusters(facilityId, effectiveClientId, controller.signal),
    ])
      .then(([pRes, cRes]) => {
        if (controller.signal.aborted || seq !== reqSeq.current) return;
        setPairsPage(pRes);
        setClustersResp(cRes);
        setLoading(false);
      })
      .catch((err) => {
        if (controller.signal.aborted || seq !== reqSeq.current) return;
        setError(err?.message || 'Failed to load product affinity pairs and clusters.');
        setLoading(false);
      });

    return () => controller.abort();
  }, [facilityId, effectiveClientId, search, minLift, minSupport, minConfidence, onlySignificant, page, refreshTick, localRetry]);

  const handleRunMining = async () => {
    const scopeAtStart = activeScopeRef.current;
    setMining(true);
    setError(null);
    setMiningBanner(null);
    try {
      const res = await slottingIntelligenceApi.mineAffinity(facilityId, {
        clientId: effectiveClientId ?? null,
      });
      if (activeScopeRef.current !== scopeAtStart) return;
      setMiningBanner(
        `${res.statusMessage} (Qualifying Orders: ${res.totalQualifyingOrders}, Significant Pairs: ${res.statisticallySignificantPairsCount}, Clusters: ${res.clustersFormedCount}, BY-FDR α = ${res.alphaFdrUsed})`
      );
      setPage(1);
      setLocalRetry((n) => n + 1);
    } catch (err: any) {
      if (activeScopeRef.current !== scopeAtStart) return;
      setError(err?.message || 'Failed to execute product affinity mining.');
    } finally {
      if (activeScopeRef.current === scopeAtStart) setMining(false);
    }
  };

  if (loading) return <AnalyticsLoadingState label="Loading product affinity pairs and co-location clusters..." />;
  if (error) return <AnalyticsErrorState message={error} onRetry={() => setLocalRetry((n) => n + 1)} />;

  const policy = pairsPage?.effectivePolicy ?? clustersResp?.effectivePolicy;
  const activeAlpha = pairsPage?.activePolicyAlphaFdr ?? policy?.alphaFdr ?? 0.05;
  const persistedAlpha = pairsPage?.persistedAlphaFdr ?? pairsPage?.persistedRunProvenance?.effectiveAlphaFdr ?? null;
  const isStale = Boolean(pairsPage?.isStale || clustersResp?.isStale);
  const staleReason = pairsPage?.staleReason || clustersResp?.staleReason || null;
  const clientProvenances = pairsPage?.clientRunProvenances ?? [];
  const totalPages = pairsPage ? Math.max(1, Math.ceil(pairsPage.totalCount / pairsPage.pageSize)) : 1;
  const sigCount = pairsPage?.items.filter((p) => p.isStatisticallySignificant).length ?? 0;

  return (
    <div data-testid="product-affinity-tab">
      <AnalyticsMethodologyNotice
        title="Deterministic Frequentist Market-Basket Association Analysis (Non-ML)"
        methodology={
          pairsPage?.methodologyNote ||
          `Frequentist Market-Basket Association Analysis with Yates-corrected Chi-Square (df=1) and Benjamini-Yekutieli FDR control (active policy α = ${activeAlpha}) — deterministic statistics, not trained ML. Statistical association does not imply causation.`
        }
      />

      <div className="analytics-header-row" style={{ marginBottom: 12, gap: 8, flexWrap: 'wrap' }}>
        <div style={{ display: 'flex', gap: 8, alignItems: 'center', flexWrap: 'wrap' }}>
          <FreshnessBadge
            calculatedAtUtc={pairsPage?.lastMinedAtUtc}
          />
          <span className="analytics-badge tone-info">
            {effectiveClientId ? 'Client-Isolated Baskets' : 'Per-Client Isolated Baskets (Zero Cross-Client Mixing)'}
          </span>
          {policy && (
            <span className="analytics-badge tone-neutral" data-testid="affinity-policy-badge">
              Active Policy: {policy.name} · α={activeAlpha} · Min Orders={policy.minOrderCount} · Min Lift={policy.minLift}× · Window={policy.analysisWindowDays}d
            </span>
          )}
          {persistedAlpha !== null && (
            <span className="analytics-badge tone-info" data-testid="affinity-persisted-alpha-badge">
              Persisted Run α={persistedAlpha} ({pairsPage?.lastRunStatus ?? 'Succeeded'})
            </span>
          )}
        </div>
        {canManage && (
          <button
            type="button"
            className="btn btn-primary"
            onClick={handleRunMining}
            disabled={mining}
            data-testid="run-affinity-mining-btn"
          >
            {mining ? 'Mining Order Baskets...' : 'Run Affinity Mining'}
          </button>
        )}
      </div>

      {isStale && (
        <div className="analytics-notice tone-warning" role="status" style={{ marginBottom: 12 }} data-testid="affinity-stale-banner">
          <strong>Historical / Stale Affinity Results ({pairsPage?.lastRunStatus ?? 'Stale'}):</strong>{' '}
          {staleReason || 'Persisted results do not reflect the latest mining attempt or current policy configuration.'}
        </div>
      )}

      {!effectiveClientId && clientProvenances.length > 1 && (
        <div className="analytics-notice tone-info" style={{ marginBottom: 12 }} data-testid="affinity-client-provenance-summary">
          <strong>Independent Per-Client Run Provenance ({clientProvenances.length} clients):</strong>{' '}
          {clientProvenances.map((cp) => `Client ${cp.clientId.slice(0, 8)}: α=${cp.effectiveAlphaFdr}, ${cp.analysisWindowDays}d, ${cp.outcomeStatus}`).join(' · ')}
        </div>
      )}

      {miningBanner && (
        <div className="analytics-notice tone-success" role="status" style={{ marginBottom: 12 }} data-testid="affinity-mining-banner">
          {miningBanner}
        </div>
      )}

      <div className="analytics-kpi-grid" style={{ marginBottom: 16 }}>
        <AnalyticsKpiCard
          title="Qualifying Order Sample (n)"
          value={String(pairsPage?.totalQualifyingOrders ?? 0)}
          subtitle={`Policy minimum: ${policy?.minOrderCount ?? 30} orders`}
          tone={pairsPage?.isInsufficientEvidence ? 'warning' : 'success'}
        />
        <AnalyticsKpiCard
          title="Persisted Pairs (Page / Total)"
          value={`${pairsPage?.items.length ?? 0} / ${pairsPage?.totalCount ?? 0}`}
          subtitle={`${sigCount} BY-FDR significant on page`}
          tone="info"
        />
        <AnalyticsKpiCard
          title="Co-Location Clusters"
          value={String(clustersResp?.clusters.length ?? 0)}
          subtitle={`Max cluster size: ${policy?.maxClusterSize ?? 8} SKUs`}
          tone="default"
        />
        <AnalyticsKpiCard
          title="Persisted Run FDR α"
          value={persistedAlpha !== null ? `α = ${persistedAlpha}` : `Policy α = ${activeAlpha}`}
          subtitle={persistedAlpha !== null && persistedAlpha !== activeAlpha ? `Active policy α = ${activeAlpha} (re-mine needed)` : 'Benjamini-Yekutieli (arbitrary dependence)'}
          tone={persistedAlpha !== null && persistedAlpha !== activeAlpha ? 'warning' : 'default'}
        />
      </div>

      {pairsPage?.isInsufficientEvidence && (
        <div className="analytics-notice tone-warning" style={{ marginBottom: 16 }} data-testid="affinity-insufficient-evidence">
          <strong>Insufficient Statistical Evidence:</strong>{' '}
          {pairsPage.insufficientEvidenceReason || 'Order history is below the configured minimum sample threshold.'}
        </div>
      )}

      {/* Clusters Visualization + Accessible Table Alternative */}
      <div className="analytics-panel" style={{ marginBottom: 16 }}>
        <h3 style={{ marginTop: 0 }}>Co-Location Affinity Clusters</h3>
        {!clustersResp || clustersResp.clusters.length === 0 ? (
          <AnalyticsEmptyState
            title="No Statistically Significant Co-Location Clusters"
            description="No product clusters meet the policy minimum cluster lift and BY-FDR significance thresholds. No decorative graph is rendered."
          />
        ) : (
          <>
            <AffinityClusterSvg
              clusters={clustersResp.clusters}
              selectedClusterId={selectedCluster?.id}
              onSelectCluster={setSelectedCluster}
            />
            <div className="analytics-table-wrap" tabIndex={0} role="region" aria-label="Product Affinity Clustering data table" style={{ marginTop: 12 }}>
              <table className="analytics-table" data-testid="affinity-clusters-table">
                <thead>
                  <tr>
                    <th>Cluster</th>
                    <th>Anchor SKU</th>
                    <th>Co-Located Members</th>
                    <th>Avg / Max Lift</th>
                    <th>Co-Location Rationale</th>
                  </tr>
                </thead>
                <tbody>
                  {clustersResp.clusters.map((c) => (
                    <tr key={c.id} style={{ background: selectedCluster?.id === c.id ? '#eff6ff' : undefined }}>
                      <td><strong>{c.clusterCode}</strong> ({c.itemCount} SKUs)</td>
                      <td><strong>{c.primaryAnchorSku}</strong></td>
                      <td>{c.members.map((m) => `${m.sku}${m.isAnchor ? ' ★' : ''}`).join(', ')}</td>
                      <td>{c.averageLift.toFixed(2)}× / {c.maxLift.toFixed(2)}×</td>
                      <td>
                        Adjacent pick-face co-location around anchor {c.primaryAnchorSku} (deterministic union-find; advisory only).
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </>
        )}
      </div>

      {/* Filterable & Paginated Pairs Table */}
      <div className="analytics-panel" style={{ marginBottom: 16 }}>
        <div className="analytics-header-row" style={{ marginBottom: 10, gap: 8, flexWrap: 'wrap' }}>
          <h3 style={{ margin: 0 }}>Mined Product Affinity Pairs</h3>
          <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap', alignItems: 'center' }}>
            <input
              type="search"
              placeholder="Search SKU..."
              value={search}
              onChange={(e) => { setSearch(e.target.value); setPage(1); }}
              data-testid="affinity-search-input"
            />
            <input
              type="number"
              step="0.1"
              placeholder="Min Lift"
              value={minLift}
              onChange={(e) => { setMinLift(e.target.value); setPage(1); }}
              style={{ width: 92 }}
              aria-label="Min lift"
            />
            <input
              type="number"
              step="0.01"
              placeholder="Min Supp"
              value={minSupport}
              onChange={(e) => { setMinSupport(e.target.value); setPage(1); }}
              style={{ width: 96 }}
              aria-label="Min support"
            />
            <input
              type="number"
              step="0.05"
              placeholder="Min Conf"
              value={minConfidence}
              onChange={(e) => { setMinConfidence(e.target.value); setPage(1); }}
              style={{ width: 96 }}
              aria-label="Min confidence"
            />
            <label style={{ fontSize: 13, display: 'flex', gap: 4, alignItems: 'center' }}>
              <input
                type="checkbox"
                checked={onlySignificant}
                onChange={(e) => { setOnlySignificant(e.target.checked); setPage(1); }}
                data-testid="affinity-only-significant-checkbox"
              />
              BY-FDR Significant Only
            </label>
          </div>
        </div>

        {!pairsPage || pairsPage.items.length === 0 ? (
          <p style={{ fontSize: 13, color: '#64748b' }}>No product affinity pairs match the current scope and filter criteria.</p>
        ) : (
          <>
            <div className="analytics-table-wrap" tabIndex={0} role="region" aria-label="Product Affinity Clustering data table 2">
              <table className="analytics-table" data-testid="affinity-pairs-table">
                <thead>
                  <tr>
                    <th>SKU Pair</th>
                    <th>Co-Occur (n)</th>
                    <th>Support</th>
                    <th>Confidence (A→B / B→A)</th>
                    <th>Lift</th>
                    <th>Kulczynski</th>
                    <th>Chi² / p-value</th>
                    <th>BY-FDR</th>
                    <th>Inspect</th>
                  </tr>
                </thead>
                <tbody>
                  {pairsPage.items.map((pair) => (
                    <tr key={pair.id}>
                      <td><strong>{pair.itemASku}</strong> ↔ <strong>{pair.itemBSku}</strong></td>
                      <td>{pair.coOccurrenceCount} / {pair.totalOrdersEvaluated}</td>
                      <td>{(pair.support * 100).toFixed(2)}%</td>
                      <td>{(pair.confidenceAtoB * 100).toFixed(1)}% / {(pair.confidenceBtoA * 100).toFixed(1)}%</td>
                      <td><strong>{pair.lift.toFixed(2)}×</strong></td>
                      <td>{pair.kulczynskiMeasure.toFixed(3)}</td>
                      <td>
                        {pair.chiSquareStatistic != null ? pair.chiSquareStatistic.toFixed(2) : '—'} /{' '}
                        {pair.pValue != null ? pair.pValue.toExponential(2) : '—'}
                      </td>
                      <td>
                        <span className={`analytics-badge ${pair.isStatisticallySignificant ? 'tone-success' : 'tone-neutral'}`}>
                          {pair.isStatisticallySignificant ? 'Significant' : 'Not Significant'}
                        </span>
                      </td>
                      <td>
                        <button
                          type="button"
                          className="btn btn-secondary"
                          onClick={() => setSelectedPair(pair)}
                          data-testid={`inspect-pair-btn-${pair.itemASku}`}
                        >
                          Details
                        </button>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>

            <div className="analytics-pagination" style={{ marginTop: 10 }}>
              <button type="button" className="btn btn-secondary" disabled={page <= 1} onClick={() => setPage((p) => Math.max(1, p - 1))}>
                Previous
              </button>
              <span style={{ fontSize: 13 }}>Page {page} of {totalPages} ({pairsPage.totalCount} total pairs)</span>
              <button type="button" className="btn btn-secondary" disabled={page >= totalPages} onClick={() => setPage((p) => Math.min(totalPages, p + 1))}>
                Next
              </button>
            </div>
          </>
        )}
      </div>

      {selectedPair && (
        <div className="analytics-panel" data-testid="affinity-pair-drilldown">
          <div className="analytics-header-row" style={{ marginBottom: 8 }}>
            <h3 style={{ margin: 0 }}>Pair Statistical Breakdown: {selectedPair.itemASku} ↔ {selectedPair.itemBSku}</h3>
            <button type="button" className="btn btn-secondary" onClick={() => setSelectedPair(null)}>Close</button>
          </div>
          <div style={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fit, minmax(210px, 1fr))', gap: 10, fontSize: 13 }}>
            <div>Orders with A / B / Both: <strong>{selectedPair.itemAOrderCount} / {selectedPair.itemBOrderCount} / {selectedPair.coOccurrenceCount}</strong> (of {selectedPair.totalOrdersEvaluated})</div>
            <div>Directional Confidence: <strong>A→B {(selectedPair.confidenceAtoB * 100).toFixed(2)}% · B→A {(selectedPair.confidenceBtoA * 100).toFixed(2)}%</strong></div>
            <div>Lift / Kulczynski: <strong>{selectedPair.lift.toFixed(3)}× / {selectedPair.kulczynskiMeasure.toFixed(3)}</strong></div>
            <div>Yates Correction / Min Expected: <strong>{selectedPair.hasYatesCorrection ? 'Applied' : 'Standard'} / {selectedPair.minExpectedCellFrequency?.toFixed(2) ?? '—'}</strong></div>
            <div>Observation Window: <strong>{selectedPair.windowStartUtc.slice(0, 10)} → {selectedPair.windowEndUtc.slice(0, 10)} UTC</strong></div>
            <div>Calculated At: <strong>{selectedPair.calculatedAtUtc.slice(0, 19).replace('T', ' ')} UTC</strong></div>
          </div>
        </div>
      )}
    </div>
  );
};
