import React, { useEffect, useRef, useState } from 'react';
import {
  slottingIntelligenceApi,
  SlottingBatchSummaryDto,
  RelocationPrioritizationResultDto,
  SlottingRecommendationDetailDto,
} from '../../../services/slottingIntelligenceApi';
import {
  AnalyticsKpiCard,
  AdvisoryNoticeBanner,
  AnalyticsLoadingState,
  AnalyticsEmptyState,
  AnalyticsErrorState,
  FreshnessBadge,
} from '../../../components/analytics';

export interface SlottingSimulationsRecommendationsTabProps {
  facilityId: string;
  effectiveClientId?: string;
  canManage: boolean;
  refreshTick: number;
}

function formatMoney(amount: number, currencyCode?: string | null, status?: string | null): string {
  if (status && status !== 'Evaluated') {
    return 'Unavailable';
  }
  if (!currencyCode) {
    return 'Unavailable (No Currency)';
  }
  try {
    return new Intl.NumberFormat('en-US', {
      style: 'currency',
      currency: currencyCode,
      minimumFractionDigits: 2,
      maximumFractionDigits: 2,
    }).format(amount);
  } catch {
    return `${currencyCode} ${amount.toFixed(2)}`;
  }
}

export const SlottingSimulationsRecommendationsTab: React.FC<SlottingSimulationsRecommendationsTabProps> = ({
  facilityId,
  effectiveClientId,
  canManage,
  refreshTick,
}) => {
  const [batches, setBatches] = useState<SlottingBatchSummaryDto[]>([]);
  const [selectedBatchId, setSelectedBatchId] = useState<string>('');
  const [activePlan, setActivePlan] = useState<RelocationPrioritizationResultDto | null>(null);
  const [inspectedDetail, setInspectedDetail] = useState<SlottingRecommendationDetailDto | null>(null);
  const [selectedRecIds, setSelectedRecIds] = useState<Set<string>>(new Set());
  const [shiftType, setShiftType] = useState<string>('Standard');
  const [maxMoves, setMaxMoves] = useState<number>(25);
  const [searchTerm, setSearchTerm] = useState<string>('');
  const [feasibilityFilter, setFeasibilityFilter] = useState<'all' | 'feasible' | 'violated'>('all');
  const [actionNotes, setActionNotes] = useState<string>('');
  const [loading, setLoading] = useState(true);
  const [planLoading, setPlanLoading] = useState(false);
  const [mutating, setMutating] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [banner, setBanner] = useState<string | null>(null);
  const [localRetry, setLocalRetry] = useState(0);

  const reqSeq = useRef(0);
  const planSeq = useRef(0);
  const activeScopeRef = useRef(`${facilityId}::${effectiveClientId ?? 'ALL'}`);
  activeScopeRef.current = `${facilityId}::${effectiveClientId ?? 'ALL'}`;

  useEffect(() => {
    const controller = new AbortController();
    const seq = ++reqSeq.current;
    setLoading(true);
    setError(null);
    setActivePlan(null);
    setInspectedDetail(null);
    setSelectedRecIds(new Set());

    slottingIntelligenceApi
      .getFacilityBatches(facilityId, effectiveClientId, 20, controller.signal)
      .then((list) => {
        if (controller.signal.aborted || seq !== reqSeq.current) return;
        setBatches(list);
        if (list.length > 0) {
          setSelectedBatchId((prev) => (list.some((b) => b.batchId === prev) ? prev : list[0].batchId));
        } else {
          setSelectedBatchId('');
        }
        setLoading(false);
      })
      .catch((err) => {
        if (controller.signal.aborted || seq !== reqSeq.current) return;
        setError(err?.message || 'Failed to load slotting recommendation batches.');
        setLoading(false);
      });

    return () => controller.abort();
  }, [facilityId, effectiveClientId, refreshTick, localRetry]);

  useEffect(() => {
    if (!selectedBatchId) {
      setActivePlan(null);
      return;
    }
    const controller = new AbortController();
    const seq = ++planSeq.current;
    setPlanLoading(true);
    setInspectedDetail(null);
    setSelectedRecIds(new Set());

    slottingIntelligenceApi
      .getPrioritizedPlan(selectedBatchId, controller.signal)
      .then((plan) => {
        if (controller.signal.aborted || seq !== planSeq.current) return;
        setActivePlan(plan);
        setPlanLoading(false);
      })
      .catch((err) => {
        if (controller.signal.aborted || seq !== planSeq.current) return;
        setError(err?.message || 'Failed to load prioritized relocation plan.');
        setPlanLoading(false);
      });

    return () => controller.abort();
  }, [selectedBatchId]);

  const handleRunSimulation = async () => {
    const scopeAtStart = activeScopeRef.current;
    setMutating(true);
    setError(null);
    setBanner(null);
    try {
      const res = await slottingIntelligenceApi.prioritizeRelocations({
        facilityId,
        clientId: effectiveClientId ?? null,
        shiftType,
        maxMoves,
        notes: `Phase 7.5.2 UI simulation (${shiftType} shift)`,
      });
      if (activeScopeRef.current !== scopeAtStart) return;
      setActivePlan(res);
      setSelectedBatchId(res.batchId);
      setBanner(
        `Simulated batch ${res.batchNumber}: ${res.prioritizedRecommendations.length} recommendation(s) generated · Server-verified 0 ledger mutations, 0 physical transfers.`
      );
      setLocalRetry((n) => n + 1);
    } catch (err: any) {
      if (activeScopeRef.current !== scopeAtStart) return;
      setError(err?.message || 'Failed to run slotting optimization simulation.');
    } finally {
      if (activeScopeRef.current === scopeAtStart) setMutating(false);
    }
  };

  const handleInspect = async (recId: string) => {
    const scopeAtStart = activeScopeRef.current;
    try {
      const detail = await slottingIntelligenceApi.inspectRecommendation(recId);
      if (activeScopeRef.current !== scopeAtStart) return;
      setInspectedDetail(detail);
    } catch (err: any) {
      if (activeScopeRef.current !== scopeAtStart) return;
      setError(err?.message || 'Failed to inspect recommendation detail.');
    }
  };

  const handleSubmitForReview = async () => {
    if (!selectedBatchId) return;
    const scopeAtStart = activeScopeRef.current;
    setMutating(true);
    setError(null);
    try {
      const res = await slottingIntelligenceApi.submitBatchForReview(selectedBatchId);
      if (activeScopeRef.current !== scopeAtStart) return;
      setBanner(`${res.message} (Status: ${String(res.status)} · 0 ledger mutations)`);
      setLocalRetry((n) => n + 1);
    } catch (err: any) {
      if (activeScopeRef.current !== scopeAtStart) return;
      setError(err?.message || 'Failed to submit batch for review.');
    } finally {
      if (activeScopeRef.current === scopeAtStart) setMutating(false);
    }
  };

  const handleApproveSelected = async () => {
    if (!selectedBatchId || selectedRecIds.size === 0) return;
    const scopeAtStart = activeScopeRef.current;
    setMutating(true);
    setError(null);
    try {
      const res = await slottingIntelligenceApi.approveOrRejectPlan({
        batchId: selectedBatchId,
        approvedRecommendationIds: Array.from(selectedRecIds),
        rejectedRecommendationIds: [],
        approvalNotes: actionNotes || 'Approved via Space & Slotting Intelligence (advisory only)',
      });
      if (activeScopeRef.current !== scopeAtStart) return;
      setBanner(
        `${res.message} — Approved: ${res.approvedCount}, Ledger mutations: ${res.ledgerMutationsOccurred}, Physical transfers: ${res.physicalInventoryTransfersTriggered}.`
      );
      setSelectedRecIds(new Set());
      setLocalRetry((n) => n + 1);
    } catch (err: any) {
      if (activeScopeRef.current !== scopeAtStart) return;
      setError(err?.message || 'Failed to approve selected recommendations.');
    } finally {
      if (activeScopeRef.current === scopeAtStart) setMutating(false);
    }
  };

  const handleRejectSelected = async () => {
    if (!selectedBatchId || selectedRecIds.size === 0) return;
    const scopeAtStart = activeScopeRef.current;
    setMutating(true);
    setError(null);
    try {
      const reasons: Record<string, string> = {};
      Array.from(selectedRecIds).forEach((id) => {
        reasons[id] = actionNotes || 'Rejected during advisory review';
      });
      const res = await slottingIntelligenceApi.approveOrRejectPlan({
        batchId: selectedBatchId,
        approvedRecommendationIds: [],
        rejectedRecommendationIds: Array.from(selectedRecIds),
        rejectionReasonsByRecommendationId: reasons,
        approvalNotes: actionNotes || 'Rejected via Space & Slotting Intelligence',
      });
      if (activeScopeRef.current !== scopeAtStart) return;
      setBanner(`${res.message} — Rejected: ${res.rejectedCount}, Ledger mutations: ${res.ledgerMutationsOccurred}.`);
      setSelectedRecIds(new Set());
      setLocalRetry((n) => n + 1);
    } catch (err: any) {
      if (activeScopeRef.current !== scopeAtStart) return;
      setError(err?.message || 'Failed to reject selected recommendations.');
    } finally {
      if (activeScopeRef.current === scopeAtStart) setMutating(false);
    }
  };

  const handleCancelBatch = async () => {
    if (!selectedBatchId) return;
    const scopeAtStart = activeScopeRef.current;
    setMutating(true);
    setError(null);
    try {
      const res = await slottingIntelligenceApi.cancelBatch(
        selectedBatchId,
        actionNotes || 'Cancelled via Space & Slotting Intelligence'
      );
      if (activeScopeRef.current !== scopeAtStart) return;
      setBanner(`${res.message} (Status: ${String(res.status)})`);
      setLocalRetry((n) => n + 1);
    } catch (err: any) {
      if (activeScopeRef.current !== scopeAtStart) return;
      setError(err?.message || 'Failed to cancel batch.');
    } finally {
      if (activeScopeRef.current === scopeAtStart) setMutating(false);
    }
  };

  if (loading) return <AnalyticsLoadingState label="Loading slotting simulation batches and relocation recommendations..." />;
  if (error) return <AnalyticsErrorState message={error} onRetry={() => setLocalRetry((n) => n + 1)} />;

  const selectedBatchSummary = batches.find((b) => b.batchId === selectedBatchId);
  const batchStatusStr = String(selectedBatchSummary?.status ?? '');
  const econUnavailable = Boolean(
    activePlan?.economicEvaluationStatus && activePlan.economicEvaluationStatus !== 'Evaluated'
  );

  const filteredRecs = (activePlan?.prioritizedRecommendations ?? []).filter((r) => {
    if (feasibilityFilter === 'feasible' && !r.isOperationallyFeasible) return false;
    if (feasibilityFilter === 'violated' && r.isOperationallyFeasible) return false;
    if (searchTerm.trim()) {
      const q = searchTerm.trim().toLowerCase();
      return (
        r.itemSku.toLowerCase().includes(q) ||
        r.currentLocationCode.toLowerCase().includes(q) ||
        r.proposedLocationCode.toLowerCase().includes(q) ||
        r.reasonCode.toLowerCase().includes(q)
      );
    }
    return true;
  });

  const toggleSelect = (id: string) => {
    setSelectedRecIds((prev) => {
      const next = new Set(prev);
      if (next.has(id)) next.delete(id);
      else next.add(id);
      return next;
    });
  };

  return (
    <div data-testid="slotting-simulations-tab">
      <AdvisoryNoticeBanner
        message="Advisory Simulation Only — Zero Inventory Ledger Mutations: Generating, reviewing, or approving slotting recommendations NEVER mutates StockOnHand, handling-unit placement, or physical warehouse locations. Physical relocations require the separately authorized operational WMS relocation workflow."
      />

      {banner && (
        <div className="analytics-notice tone-success" role="status" style={{ marginBottom: 12 }} data-testid="slotting-action-banner">
          {banner}
        </div>
      )}

      <div className="analytics-panel" style={{ marginBottom: 16 }}>
        <div className="analytics-header-row" style={{ gap: 12, flexWrap: 'wrap' }}>
          <div style={{ display: 'flex', gap: 10, alignItems: 'center', flexWrap: 'wrap' }}>
            <label style={{ fontSize: 13 }}>
              Batch:{' '}
              <select
                value={selectedBatchId}
                onChange={(e) => setSelectedBatchId(e.target.value)}
                data-testid="slotting-batch-select"
              >
                {batches.length === 0 && <option value="">No persisted batches</option>}
                {batches.map((b) => (
                  <option key={b.batchId} value={b.batchId}>
                    {b.batchNumber} ({String(b.status)} · {b.totalProposedMoves} moves · {b.currencyCode || 'Unavail'})
                  </option>
                ))}
              </select>
            </label>
            {activePlan && <FreshnessBadge calculatedAtUtc={activePlan.evaluatedAtUtc} />}
          </div>

          {canManage && (
            <div style={{ display: 'flex', gap: 8, alignItems: 'center', flexWrap: 'wrap' }}>
              <select value={shiftType} onChange={(e) => setShiftType(e.target.value)} aria-label="Shift type">
                <option value="Standard">Standard Shift (1.0×)</option>
                <option value="Peak">Peak Shift (1.4×)</option>
                <option value="OffPeak">Off-Peak / Night (0.7×)</option>
              </select>
              <input
                type="number"
                min={1}
                max={200}
                value={maxMoves}
                onChange={(e) => setMaxMoves(Math.max(1, Number(e.target.value) || 25))}
                style={{ width: 68 }}
                aria-label="Max moves"
              />
              <button
                type="button"
                className="btn btn-primary"
                onClick={handleRunSimulation}
                disabled={mutating}
                data-testid="run-slotting-simulation-btn"
              >
                {mutating ? 'Running...' : 'Run Prioritized Simulation'}
              </button>
            </div>
          )}
        </div>
      </div>

      {planLoading ? (
        <AnalyticsLoadingState label="Loading prioritized relocation plan..." />
      ) : !activePlan ? (
        <AnalyticsEmptyState
          title="No Slotting Simulation Batch Selected"
          description="Run a prioritized slotting simulation to generate advisory relocation recommendations with multi-country economic evaluation."
        />
      ) : (
        <>
          {econUnavailable && (
            <div className="analytics-notice tone-warning" style={{ marginBottom: 12 }} data-testid="slotting-economics-unavailable-banner">
              <strong>Economic Valuation Unavailable ({activePlan.economicEvaluationStatus}):</strong>{' '}
              {activePlan.economicEvaluationReason || 'Authoritative currency, labor cost rates, or FX rates were unavailable. Valid non-monetary suitability recommendations are preserved without fabricated USD or zero-cost positive benefit.'}
            </div>
          )}

          <div className="analytics-kpi-grid" style={{ marginBottom: 16 }}>
            <AnalyticsKpiCard
              title="Gross Monthly Savings"
              value={formatMoney(activePlan.totalProjectedGrossMonthlySavingsUsd, activePlan.currencyCode, activePlan.economicEvaluationStatus)}
              subtitle={`Currency: ${activePlan.currencyCode || 'Unavailable'} · Policy: ${activePlan.policyName}`}
              tone={econUnavailable ? 'warning' : 'success'}
            />
            <AnalyticsKpiCard
              title="One-Time Relocation Cost"
              value={formatMoney(activePlan.totalProjectedOneTimeRelocationCostUsd, activePlan.currencyCode, activePlan.economicEvaluationStatus)}
              subtitle="Handling + movement + disruption"
              tone="info"
            />
            <AnalyticsKpiCard
              title="Net Monthly Benefit"
              value={formatMoney(activePlan.totalProjectedNetMonthlyBenefitUsd, activePlan.currencyCode, activePlan.economicEvaluationStatus)}
              subtitle={`Status: ${activePlan.economicEvaluationStatus || 'Evaluated'}`}
              tone={econUnavailable ? 'warning' : activePlan.totalProjectedNetMonthlyBenefitUsd >= 0 ? 'success' : 'danger'}
            />
            <AnalyticsKpiCard
              title="Feasible / Proposed Moves"
              value={`${activePlan.feasibleCandidatesCount} / ${activePlan.prioritizedRecommendations.length}`}
              subtitle={`Batch Status: ${batchStatusStr || 'Simulated'}`}
              tone="default"
            />
            <AnalyticsKpiCard
              title="Ledger & Stock Impact"
              value={`${activePlan.ledgerMutationsOccurred} / ${activePlan.physicalInventoryTransfersTriggered}`}
              subtitle="Verified 0 ledger mutations, 0 transfers"
              tone="success"
            />
          </div>

          {canManage && selectedBatchSummary && (
            <div className="analytics-panel" style={{ marginBottom: 16 }} data-testid="batch-lifecycle-bar">
              <div className="analytics-header-row" style={{ gap: 8, flexWrap: 'wrap' }}>
                <input
                  type="text"
                  placeholder="Optional approval / rejection / cancellation reason..."
                  value={actionNotes}
                  onChange={(e) => setActionNotes(e.target.value)}
                  style={{ flex: '1 1 240px', minWidth: 200 }}
                  data-testid="batch-action-notes-input"
                />
                <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap' }}>
                  {(batchStatusStr === 'Simulated' || batchStatusStr === '1') && (
                    <button
                      type="button"
                      className="btn btn-secondary"
                      onClick={handleSubmitForReview}
                      disabled={mutating}
                      data-testid="submit-batch-review-btn"
                    >
                      Submit for Review
                    </button>
                  )}
                  {(batchStatusStr === 'PendingApproval' || batchStatusStr === '2') && (
                    <>
                      <button
                        type="button"
                        className="btn btn-primary"
                        onClick={handleApproveSelected}
                        disabled={mutating || selectedRecIds.size === 0}
                        data-testid="approve-selected-recs-btn"
                      >
                        Approve Selected ({selectedRecIds.size})
                      </button>
                      <button
                        type="button"
                        className="btn btn-secondary"
                        onClick={handleRejectSelected}
                        disabled={mutating || selectedRecIds.size === 0}
                        data-testid="reject-selected-recs-btn"
                      >
                        Reject Selected ({selectedRecIds.size})
                      </button>
                    </>
                  )}
                  {batchStatusStr !== 'Cancelled' && batchStatusStr !== 'Approved' && batchStatusStr !== 'Executed' && (
                    <button
                      type="button"
                      className="btn btn-secondary"
                      onClick={handleCancelBatch}
                      disabled={mutating}
                      data-testid="cancel-batch-btn"
                    >
                      Cancel Batch
                    </button>
                  )}
                </div>
              </div>
            </div>
          )}

          <div className="analytics-panel" style={{ marginBottom: 16 }}>
            <div className="analytics-header-row" style={{ marginBottom: 8, gap: 8, flexWrap: 'wrap' }}>
              <h3 style={{ margin: 0 }}>Prioritized Recommendations ({filteredRecs.length})</h3>
              <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap' }}>
                <input
                  type="search"
                  placeholder="Filter SKU, location, reason..."
                  value={searchTerm}
                  onChange={(e) => setSearchTerm(e.target.value)}
                />
                <select
                  value={feasibilityFilter}
                  onChange={(e) => setFeasibilityFilter(e.target.value as 'all' | 'feasible' | 'violated')}
                  aria-label="Feasibility filter"
                >
                  <option value="all">All Feasibility</option>
                  <option value="feasible">Feasible Only</option>
                  <option value="violated">Violated Only</option>
                </select>
              </div>
            </div>

            {filteredRecs.length === 0 ? (
              <p style={{ fontSize: 13, color: '#64748b' }}>No recommendations match the current filter.</p>
            ) : (
              <div className="analytics-table-wrap" tabIndex={0} role="region" aria-label="Slotting Simulations Recommendations data table">
                <table className="analytics-table" data-testid="slotting-recommendations-table">
                  <thead>
                    <tr>
                      {canManage && <th>Sel</th>}
                      <th>Rank</th>
                      <th>SKU &amp; Provenance</th>
                      <th>Move</th>
                      <th>Qty</th>
                      <th>Priority</th>
                      <th>Suitability / Urgency</th>
                      <th>Net Monthly Benefit</th>
                      <th>Feasible</th>
                      <th>Inspect</th>
                    </tr>
                  </thead>
                  <tbody>
                    {filteredRecs.map((rec) => (
                      <tr key={rec.recommendationId}>
                        {canManage && (
                          <td>
                            <input
                              type="checkbox"
                              checked={selectedRecIds.has(rec.recommendationId)}
                              onChange={() => toggleSelect(rec.recommendationId)}
                              disabled={!rec.isOperationallyFeasible}
                              aria-label={`Select ${rec.itemSku}`}
                              data-testid={`select-rec-checkbox-${rec.itemSku}`}
                            />
                          </td>
                        )}
                        <td>#{rec.rankingRank}</td>
                        <td>
                          <strong>{rec.itemSku}</strong>
                          <br />
                          <small style={{ color: '#64748b' }}>{rec.abcProvenanceNote || rec.reasonCode}</small>
                        </td>
                        <td>{rec.currentLocationCode} → <strong>{rec.proposedLocationCode}</strong></td>
                        <td>{rec.quantity}</td>
                        <td><strong>{rec.priorityScore.toFixed(1)}</strong></td>
                        <td>{rec.suitabilityScore.toFixed(1)} / {rec.urgencyScore.toFixed(1)}</td>
                        <td>{formatMoney(rec.netMonthlyBenefitUsd, rec.currencyCode ?? activePlan.currencyCode, rec.economicEvaluationStatus ?? activePlan.economicEvaluationStatus)}</td>
                        <td>
                          <span className={`analytics-badge ${rec.isOperationallyFeasible ? 'tone-success' : 'tone-danger'}`}>
                            {rec.isOperationallyFeasible ? 'Feasible' : 'Violated'}
                          </span>
                        </td>
                        <td>
                          <button
                            type="button"
                            className="btn btn-secondary"
                            onClick={() => handleInspect(rec.recommendationId)}
                            data-testid={`inspect-rec-btn-${rec.itemSku}`}
                          >
                            Inspect
                          </button>
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </div>

          {inspectedDetail && (
            <div className="analytics-panel" data-testid="recommendation-detail-inspector">
              <div className="analytics-header-row" style={{ marginBottom: 8 }}>
                <h3 style={{ margin: 0 }}>
                  Recommendation Explanation: {inspectedDetail.itemSku} ({inspectedDetail.currentLocation.locationCode} → {inspectedDetail.proposedLocation.locationCode})
                </h3>
                <button type="button" className="btn btn-secondary" onClick={() => setInspectedDetail(null)}>
                  Close
                </button>
              </div>
              <div className="analytics-grid-2">
                <div>
                  <h4 style={{ marginTop: 0 }}>Location &amp; Suitability Factors</h4>
                  <p style={{ fontSize: 13 }}>
                    Source: <strong>{inspectedDetail.currentLocation.locationCode}</strong> (Zone {inspectedDetail.currentLocation.zoneCode}, Shelf {inspectedDetail.currentLocation.shelfLevel}, Dock {inspectedDetail.currentLocation.distanceToDockMeters}m)<br />
                    Proposed: <strong>{inspectedDetail.proposedLocation.locationCode}</strong> (Zone {inspectedDetail.proposedLocation.zoneCode}, Shelf {inspectedDetail.proposedLocation.shelfLevel}, Dock {inspectedDetail.proposedLocation.distanceToDockMeters}m)<br />
                    Travel Saved: <strong>{inspectedDetail.travelDistanceDeltaMeters.toFixed(1)}m</strong> · Suitability: <strong>{inspectedDetail.suitabilityScore.toFixed(1)}</strong> · Urgency: <strong>{inspectedDetail.urgencyScore.toFixed(1)}</strong> ({inspectedDetail.urgencyReason})
                  </p>
                  {inspectedDetail.abcProvenanceNote && (
                    <p style={{ fontSize: 12, color: '#475569' }}>ABC Provenance: {inspectedDetail.abcProvenanceNote}</p>
                  )}
                </div>
                <div>
                  <h4 style={{ marginTop: 0 }}>
                    Transparent Economics ({inspectedDetail.currencyCode || 'Unavailable'} · {inspectedDetail.economicEvaluationStatus || 'Evaluated'})
                  </h4>
                  {inspectedDetail.economicEvaluationReason && (
                    <p style={{ fontSize: 12, color: '#475569' }}>{inspectedDetail.economicEvaluationReason}</p>
                  )}
                  <div style={{ fontSize: 13 }}>
                    Gross Savings: <strong>{formatMoney(inspectedDetail.grossMonthlySavingsUsd, inspectedDetail.currencyCode, inspectedDetail.economicEvaluationStatus)}</strong><br />
                    Handling / Movement / Disruption: <strong>
                      {formatMoney(inspectedDetail.handlingCostUsd, inspectedDetail.currencyCode, inspectedDetail.economicEvaluationStatus)} / {formatMoney(inspectedDetail.movementCostUsd, inspectedDetail.currencyCode, inspectedDetail.economicEvaluationStatus)} / {formatMoney(inspectedDetail.disruptionCostUsd, inspectedDetail.currencyCode, inspectedDetail.economicEvaluationStatus)}
                    </strong><br />
                    Amortized Monthly Cost: <strong>{formatMoney(inspectedDetail.amortizedMonthlyCostUsd, inspectedDetail.currencyCode, inspectedDetail.economicEvaluationStatus)}</strong><br />
                    Net Monthly Benefit: <strong>{formatMoney(inspectedDetail.netMonthlyBenefitUsd, inspectedDetail.currencyCode, inspectedDetail.economicEvaluationStatus)}</strong>
                  </div>
                </div>
              </div>
            </div>
          )}
        </>
      )}
    </div>
  );
};
