import React, { useEffect, useRef, useState } from 'react';
import {
  slottingIntelligenceApi,
  SlottingPolicyDto,
  SlottingSuitabilityMatrixDto,
  SlottingCompatibilityResultDto,
  GeometricPackingEvaluationDto,
  SkuSuitabilityProfileDto,
} from '../../../services/slottingIntelligenceApi';
import {
  AnalyticsLoadingState,
  AnalyticsEmptyState,
  AnalyticsErrorState,
  FreshnessBadge,
  GeometricPackingSvg,
  HorizontalBarChart,
} from '../../../components/analytics';

export interface SlottingAnalysisCompatibilityTabProps {
  facilityId: string;
  effectiveClientId?: string;
  refreshTick: number;
}

export const SlottingAnalysisCompatibilityTab: React.FC<SlottingAnalysisCompatibilityTabProps> = ({
  facilityId,
  effectiveClientId,
  refreshTick,
}) => {
  const [policy, setPolicy] = useState<SlottingPolicyDto | null>(null);
  const [matrix, setMatrix] = useState<SlottingSuitabilityMatrixDto | null>(null);
  const [selectedSku, setSelectedSku] = useState<SkuSuitabilityProfileDto | null>(null);
  const [selectedLocationId, setSelectedLocationId] = useState<string>('');
  const [quantity, setQuantity] = useState<number>(1);
  const [compatibility, setCompatibility] = useState<SlottingCompatibilityResultDto | null>(null);
  const [packingEval, setPackingEval] = useState<GeometricPackingEvaluationDto | null>(null);
  const [loading, setLoading] = useState(true);
  const [evalLoading, setEvalLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [evalError, setEvalError] = useState<string | null>(null);
  const [localRetry, setLocalRetry] = useState(0);

  const reqSeq = useRef(0);
  const evalSeq = useRef(0);
  const activeScopeRef = useRef(`${facilityId}::${effectiveClientId ?? 'ALL'}`);
  activeScopeRef.current = `${facilityId}::${effectiveClientId ?? 'ALL'}`;

  useEffect(() => {
    const controller = new AbortController();
    const seq = ++reqSeq.current;
    setLoading(true);
    setError(null);
    setSelectedSku(null);
    setSelectedLocationId('');
    setCompatibility(null);
    setPackingEval(null);

    Promise.all([
      slottingIntelligenceApi.getActivePolicy(facilityId, effectiveClientId, controller.signal),
      slottingIntelligenceApi.generateSuitabilityMatrix(
        { facilityId, clientId: effectiveClientId ?? null },
        controller.signal
      ),
    ])
      .then(([polRes, matRes]) => {
        if (controller.signal.aborted || seq !== reqSeq.current) return;
        setPolicy(polRes);
        setMatrix(matRes);
        if (matRes.skuProfiles.length > 0) {
          const first = matRes.skuProfiles[0];
          setSelectedSku(first);
          if (first.candidateLocations.length > 0) {
            setSelectedLocationId(first.candidateLocations[0].locationId);
          } else {
            setSelectedLocationId(first.currentLocationId);
          }
        }
        setLoading(false);
      })
      .catch((err) => {
        if (controller.signal.aborted || seq !== reqSeq.current) return;
        setError(err?.message || 'Failed to load slotting compatibility analysis.');
        setLoading(false);
      });

    return () => controller.abort();
  }, [facilityId, effectiveClientId, refreshTick, localRetry]);

  const handleEvaluatePair = async (skuId: string, locId: string, qty: number) => {
    if (!skuId || !locId) return;
    const scopeAtStart = activeScopeRef.current;
    const seq = ++evalSeq.current;
    setEvalLoading(true);
    setEvalError(null);
    try {
      const [compRes, packRes] = await Promise.all([
        slottingIntelligenceApi.evaluateCompatibility(skuId, locId, qty),
        slottingIntelligenceApi.evaluateGeometricPacking(skuId, locId, qty),
      ]);
      if (activeScopeRef.current !== scopeAtStart || seq !== evalSeq.current) return;
      setCompatibility(compRes);
      setPackingEval(packRes);
    } catch (err: any) {
      if (activeScopeRef.current !== scopeAtStart || seq !== evalSeq.current) return;
      setEvalError(err?.message || 'Failed to evaluate SKU-location compatibility and 2D packing.');
    } finally {
      if (activeScopeRef.current === scopeAtStart && seq === evalSeq.current) {
        setEvalLoading(false);
      }
    }
  };

  useEffect(() => {
    if (selectedSku && selectedLocationId) {
      handleEvaluatePair(selectedSku.itemId, selectedLocationId, quantity);
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [selectedSku?.itemId, selectedLocationId]);

  if (loading) return <AnalyticsLoadingState label="Evaluating SKU suitability matrix and active slotting policy..." />;
  if (error) return <AnalyticsErrorState message={error} onRetry={() => setLocalRetry((n) => n + 1)} />;

  return (
    <div data-testid="slotting-compatibility-tab">
      {policy && (
        <div className="analytics-panel" style={{ marginBottom: 16 }} data-testid="active-slotting-policy-summary">
          <div className="analytics-header-row" style={{ marginBottom: 8 }}>
            <div>
              <strong>Effective Slotting Policy: {policy.name}</strong> (v{policy.version})
            </div>
            <div style={{ display: 'flex', gap: 8, flexWrap: 'wrap' }}>
              <span className="analytics-badge tone-info">
                Currency: {policy.currencyCode || 'Unconfigured (Economics Unavailable)'}
              </span>
              <span
                className={`analytics-badge ${policy.hasExplicitEconomicRates === true ? 'tone-success' : 'tone-warning'}`}
                data-testid="slotting-policy-economics-provenance-badge"
              >
                {policy.hasExplicitEconomicRates === true
                  ? `Economic Rates: ${policy.economicCostBasis || 'PolicyExplicit'}`
                  : 'Economic Rates: Unavailable (Configure All Required Cost & Threshold Inputs)'}
              </span>
              <span className="analytics-badge tone-neutral">
                Golden Zone: Z {policy.goldenZoneMinZMeters}–{policy.goldenZoneMaxZMeters}m · Shelves {policy.goldenZoneShelfLevels}
              </span>
              {matrix && <FreshnessBadge calculatedAtUtc={matrix.evaluatedAtUtc} />}
            </div>
          </div>
          <div style={{ fontSize: 12, color: '#475569' }}>
            Scoring Weights — Travel: {(policy.weightTravelDistance * 100).toFixed(0)}% · Ergonomics: {(policy.weightErgonomics * 100).toFixed(0)}% · Pick Density: {(policy.weightPickDensity * 100).toFixed(0)}% · ABC: {(policy.weightAbcAffinity * 100).toFixed(0)}% · Velocity: {(policy.weightVelocityAffinity * 100).toFixed(0)}% · Affinity: {(policy.weightProductAffinity * 100).toFixed(0)}%
          </div>
        </div>
      )}

      {!matrix || matrix.skuProfiles.length === 0 ? (
        <AnalyticsEmptyState
          title="No Slotted Inventory Available for Compatibility Analysis"
          description="No active stock records were found in this facility/client scope to evaluate candidate storage locations."
        />
      ) : (
        <>
          <div className="analytics-panel" style={{ marginBottom: 16 }}>
            <h3 style={{ marginTop: 0 }}>SKU Suitability &amp; Classification Provenance ({matrix.skuProfiles.length} SKUs)</h3>
            <div className="analytics-table-wrap" tabIndex={0} role="region" aria-label="Slotting Analysis Compatibility data table">
              <table className="analytics-table" data-testid="slotting-sku-profiles-table">
                <thead>
                  <tr>
                    <th>SKU</th>
                    <th>Current Location</th>
                    <th>ABC / Velocity Provenance</th>
                    <th>Top Candidate</th>
                    <th>Best Score</th>
                    <th>Action</th>
                  </tr>
                </thead>
                <tbody>
                  {matrix.skuProfiles.map((prof) => {
                    const topCand = prof.candidateLocations[0];
                    const isSelected = selectedSku?.itemId === prof.itemId;
                    return (
                      <tr key={prof.itemId} style={{ background: isSelected ? '#eff6ff' : undefined }}>
                        <td>
                          <strong>{prof.sku}</strong>
                          <br />
                          <small>{prof.description}</small>
                        </td>
                        <td>{prof.currentLocationCode}</td>
                        <td>
                          <strong>{String(prof.abcClass)}</strong> · {String(prof.velocityCategory)} ({prof.velocityTrend})
                          <br />
                          <small style={{ color: prof.isUnrankedMonetary ? '#b45309' : '#64748b' }}>
                            {prof.abcProvenanceNote || prof.classificationSource}
                          </small>
                        </td>
                        <td>{topCand ? topCand.locationCode : 'No feasible candidate'}</td>
                        <td>{topCand ? `${topCand.compositeSuitabilityScore.toFixed(1)}` : '—'}</td>
                        <td>
                          <button
                            type="button"
                            className="btn btn-secondary"
                            onClick={() => {
                              setSelectedSku(prof);
                              setSelectedLocationId(topCand ? topCand.locationId : prof.currentLocationId);
                            }}
                            data-testid={`inspect-sku-compat-btn-${prof.sku}`}
                          >
                            Evaluate Fit
                          </button>
                        </td>
                      </tr>
                    );
                  })}
                </tbody>
              </table>
            </div>
          </div>

          {selectedSku && (
            <div className="analytics-panel" data-testid="compatibility-and-packing-inspector">
              <div className="analytics-header-row" style={{ marginBottom: 12 }}>
                <h3 style={{ margin: 0 }}>
                  Compatibility &amp; 2D Geometric Packing — {selectedSku.sku}
                </h3>
                <div style={{ display: 'flex', gap: 8, alignItems: 'center', flexWrap: 'wrap' }}>
                  <label style={{ fontSize: 13 }}>
                    Candidate Location:{' '}
                    <select
                      value={selectedLocationId}
                      onChange={(e) => setSelectedLocationId(e.target.value)}
                      data-testid="compat-location-select"
                    >
                      <option value={selectedSku.currentLocationId}>
                        {selectedSku.currentLocationCode} (Current)
                      </option>
                      {selectedSku.candidateLocations.map((c) => (
                        <option key={c.locationId} value={c.locationId}>
                          {c.locationCode} (Score {c.compositeSuitabilityScore.toFixed(1)}{c.isOverallCompatible ? '' : ' · Incompatible'})
                        </option>
                      ))}
                    </select>
                  </label>
                  <label style={{ fontSize: 13 }}>
                    Qty:{' '}
                    <input
                      type="number"
                      min={1}
                      max={1000}
                      value={quantity}
                      onChange={(e) => setQuantity(Math.max(1, Number(e.target.value) || 1))}
                      style={{ width: 72 }}
                      data-testid="compat-qty-input"
                    />
                  </label>
                  <button
                    type="button"
                    className="btn btn-primary"
                    onClick={() => handleEvaluatePair(selectedSku.itemId, selectedLocationId, quantity)}
                    disabled={evalLoading}
                    data-testid="run-compat-eval-btn"
                  >
                    {evalLoading ? 'Evaluating...' : 'Re-Evaluate'}
                  </button>
                </div>
              </div>

              {evalError && (
                <AnalyticsErrorState
                  message={evalError}
                  onRetry={() => handleEvaluatePair(selectedSku.itemId, selectedLocationId, quantity)}
                />
              )}

              {compatibility && (
                <div className="analytics-grid-2" style={{ marginBottom: 16 }}>
                  <div>
                    <h4 style={{ marginTop: 0 }}>6D Suitability Score Breakdown</h4>
                    <div style={{ marginBottom: 8 }}>
                      <span className={`analytics-badge ${compatibility.isOverallCompatible ? 'tone-success' : 'tone-danger'}`} data-testid="compat-overall-badge">
                        {compatibility.isOverallCompatible ? 'Compatible' : 'Hard Constraint Violation'}
                      </span>{' '}
                      <strong>Composite: {compatibility.calculatedSuitabilityScore.toFixed(1)} / 100</strong>
                    </div>
                    <HorizontalBarChart
                      title="Suitability Factors (0–100)"
                      items={[
                        { id: 'ergo', label: 'Ergonomics', value: compatibility.ergonomicScore, percent: compatibility.ergonomicScore, displayValue: compatibility.ergonomicScore.toFixed(1) },
                        { id: 'abc', label: 'ABC Affinity', value: compatibility.abcAffinityScore, percent: compatibility.abcAffinityScore, displayValue: compatibility.abcAffinityScore.toFixed(1) },
                        { id: 'vel', label: 'Velocity Affinity', value: compatibility.velocityAffinityScore, percent: compatibility.velocityAffinityScore, displayValue: compatibility.velocityAffinityScore.toFixed(1) },
                        { id: 'dens', label: 'Pick Density', value: compatibility.pickDensityScore, percent: compatibility.pickDensityScore, displayValue: compatibility.pickDensityScore.toFixed(1) },
                        { id: 'trav', label: 'Travel Savings', value: compatibility.travelDistanceSavingsScore, percent: compatibility.travelDistanceSavingsScore, displayValue: compatibility.travelDistanceSavingsScore.toFixed(1) },
                        { id: 'aff', label: 'Product Affinity', value: compatibility.coLocationAffinityScore, percent: compatibility.coLocationAffinityScore, displayValue: compatibility.coLocationAffinityScore.toFixed(1) },
                      ]}
                    />
                  </div>
                  <div>
                    <h4 style={{ marginTop: 0 }}>Constraint Audit &amp; Rejection Explanations</h4>
                    {compatibility.violatedHardConstraints.length > 0 && (
                      <div className="analytics-notice tone-danger" style={{ marginBottom: 8 }}>
                        <strong>Hard Violations:</strong> {compatibility.violatedHardConstraints.join(' · ')}
                      </div>
                    )}
                    <ul style={{ margin: 0, paddingLeft: 18, fontSize: 13 }}>
                      {compatibility.constraintEvaluations.map((ce, idx) => (
                        <li key={idx} style={{ marginBottom: 4, color: ce.isSatisfied ? '#15803d' : '#b91c1c' }}>
                          <strong>{String(ce.constraintType)}</strong> ({String(ce.severity)}): {ce.isSatisfied ? 'Pass' : `Fail — ${ce.violationDetail || ce.description}`}
                        </li>
                      ))}
                    </ul>
                  </div>
                </div>
              )}

              {packingEval && (
                <div>
                  <h4 style={{ marginTop: 0 }}>2D Geometric Floor Packing</h4>
                  <GeometricPackingSvg evaluation={packingEval} />
                </div>
              )}
            </div>
          )}
        </>
      )}
    </div>
  );
};
