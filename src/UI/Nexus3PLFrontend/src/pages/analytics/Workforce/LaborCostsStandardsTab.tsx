import React, { useEffect, useRef, useState } from 'react';
import {
  AnalyticsKpiCard,
  AnalyticsMethodologyNotice,
  AnalyticsLoadingState,
  AnalyticsEmptyState,
  AnalyticsErrorState,
} from '../../../components/analytics';
import {
  getLaborCostAnalysis,
  getLaborStandardProfiles,
  createLaborStandardProfile,
  updateLaborStandardProfile,
  type LaborCostAnalysisDto,
  type LaborStandardProfileDto,
} from '../../../services/workforceIntelligenceApi';
import { ApiError } from '../../../services/apiClient';

interface LaborCostsStandardsTabProps {
  facilityId: string;
  startDate: string;
  endDate: string;
  canViewCosts: boolean;
  canViewStandards: boolean;
  canManageStandards: boolean;
  refreshTick: number;
}

const ACTIVITY_TYPES = ['Picking', 'Packing', 'Putaway', 'Receiving', 'CycleCount', 'Shipping', 'Replenishment'];

export const LaborCostsStandardsTab: React.FC<LaborCostsStandardsTabProps> = ({
  facilityId,
  startDate,
  endDate,
  canViewCosts,
  canViewStandards,
  canManageStandards,
  refreshTick,
}) => {
  const [costAnalysis, setCostAnalysis] = useState<LaborCostAnalysisDto | null>(null);
  const [standards, setStandards] = useState<LaborStandardProfileDto[]>([]);
  const [includeInactive, setIncludeInactive] = useState(true);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [localRetry, setLocalRetry] = useState(0);

  // Standard create/edit form state (reset on scopeKey remount)
  const [editingId, setEditingId] = useState<string | null>(null);
  const [activityType, setActivityType] = useState('Picking');
  const [department, setDepartment] = useState('Outbound');
  const [baseSetupSeconds, setBaseSetupSeconds] = useState('25');
  const [secondsPerUnit, setSecondsPerUnit] = useState('4');
  const [secondsPerLine, setSecondsPerLine] = useState('8');
  const [defaultShiftMinutes, setDefaultShiftMinutes] = useState('480');
  const [defaultBreakMinutes, setDefaultBreakMinutes] = useState('30');
  const [currencyCode, setCurrencyCode] = useState('');
  const [standardHourlyWageRate, setStandardHourlyWageRate] = useState('');
  const [version, setVersion] = useState('1');
  const [savingStandard, setSavingStandard] = useState(false);
  const [formMessage, setFormMessage] = useState<{ tone: 'info' | 'error'; text: string } | null>(null);

  const reqSeq = useRef(0);

  useEffect(() => {
    const controller = new AbortController();
    const seq = ++reqSeq.current;
    setLoading(true);
    setError(null);

    const endTs = `${endDate}T23:59:59Z`;
    const costPromise = canViewCosts
      ? getLaborCostAnalysis(facilityId, `${startDate}T00:00:00Z`, endTs, controller.signal)
      : Promise.resolve(null);
    const stdPromise = canViewStandards || canManageStandards
      ? getLaborStandardProfiles(facilityId, undefined, undefined, includeInactive, controller.signal)
      : Promise.resolve([]);

    Promise.all([costPromise, stdPromise])
      .then(([costRes, stdRes]) => {
        if (controller.signal.aborted || seq !== reqSeq.current) return;
        setCostAnalysis(costRes);
        setStandards(stdRes);
        setLoading(false);
      })
      .catch((err: unknown) => {
        if (controller.signal.aborted || seq !== reqSeq.current) return;
        if (err instanceof DOMException && err.name === 'AbortError') return;
        setError(err instanceof ApiError ? err.message : 'Unable to load labor costs or standards.');
        setLoading(false);
      });

    return () => controller.abort();
  }, [facilityId, startDate, endDate, canViewCosts, canViewStandards, canManageStandards, includeInactive, refreshTick, localRetry]);

  const handleSaveStandard = async (e: React.FormEvent) => {
    e.preventDefault();
    setSavingStandard(true);
    setFormMessage(null);
    try {
      const payload = {
        activityType,
        department: department.trim() || activityType,
        baseSetupSeconds: Number(baseSetupSeconds),
        secondsPerUnit: Number(secondsPerUnit),
        secondsPerLine: Number(secondsPerLine),
        facilityId,
        version: Number(version) || 1,
        defaultShiftMinutes: defaultShiftMinutes.trim() ? Number(defaultShiftMinutes) : null,
        defaultScheduledBreakMinutes: defaultBreakMinutes.trim() ? Number(defaultBreakMinutes) : null,
        currencyCode: currencyCode.trim() ? currencyCode.trim().toUpperCase() : null,
        standardHourlyWageRate: standardHourlyWageRate.trim() ? Number(standardHourlyWageRate) : null,
      };

      if (editingId) {
        await updateLaborStandardProfile(editingId, payload);
        setFormMessage({ tone: 'info', text: 'Updated labor standard profile. Historical task execution provenance remains preserved.' });
      } else {
        await createLaborStandardProfile(payload);
        setFormMessage({ tone: 'info', text: 'Created engineered labor standard profile.' });
      }

      setEditingId(null);
      setLocalRetry((n) => n + 1);
    } catch (err: unknown) {
      const msg = err instanceof ApiError ? err.message : 'Failed to save labor standard profile.';
      setFormMessage({ tone: 'error', text: msg });
    } finally {
      setSavingStandard(false);
    }
  };

  const handleToggleActive = async (profile: LaborStandardProfileDto) => {
    setFormMessage(null);
    try {
      await updateLaborStandardProfile(profile.id, { isActive: !profile.isActive });
      setFormMessage({
        tone: 'info',
        text: `Standard profile v${profile.version} (${profile.activityType}) marked ${!profile.isActive ? 'Active' : 'Inactive'}.`,
      });
      setLocalRetry((n) => n + 1);
    } catch (err: unknown) {
      const msg = err instanceof ApiError ? err.message : 'Failed to update standard lifecycle state.';
      setFormMessage({ tone: 'error', text: msg });
    }
  };

  const startEdit = (p: LaborStandardProfileDto) => {
    setEditingId(p.id);
    setActivityType(p.activityType);
    setDepartment(p.department);
    setBaseSetupSeconds(String(p.baseSetupSeconds));
    setSecondsPerUnit(String(p.secondsPerUnit));
    setSecondsPerLine(String(p.secondsPerLine));
    setDefaultShiftMinutes(p.defaultShiftMinutes != null ? String(p.defaultShiftMinutes) : '');
    setDefaultBreakMinutes(p.defaultScheduledBreakMinutes != null ? String(p.defaultScheduledBreakMinutes) : '');
    setCurrencyCode(p.currencyCode ?? '');
    setStandardHourlyWageRate(p.standardHourlyWageRate != null ? String(p.standardHourlyWageRate) : '');
    setVersion(String(p.version + 1));
    setFormMessage(null);
  };

  const startNewVersion = (p: LaborStandardProfileDto) => {
    setEditingId(null);
    setActivityType(p.activityType);
    setDepartment(p.department);
    setBaseSetupSeconds(String(p.baseSetupSeconds));
    setSecondsPerUnit(String(p.secondsPerUnit));
    setSecondsPerLine(String(p.secondsPerLine));
    setDefaultShiftMinutes(p.defaultShiftMinutes != null ? String(p.defaultShiftMinutes) : '');
    setDefaultBreakMinutes(p.defaultScheduledBreakMinutes != null ? String(p.defaultScheduledBreakMinutes) : '');
    setCurrencyCode(p.currencyCode ?? '');
    setStandardHourlyWageRate(p.standardHourlyWageRate != null ? String(p.standardHourlyWageRate) : '');
    setVersion(String(p.version + 1));
    setFormMessage({ tone: 'info', text: `Preparing new effective version v${p.version + 1} for ${p.activityType} / ${p.department}.` });
  };

  if (loading) {
    return <AnalyticsLoadingState label="Loading labor cost intelligence and engineered standards..." />;
  }

  if (error) {
    return (
      <AnalyticsErrorState
        title="Labor Costs & Standards Unavailable"
        message={error}
        onRetry={() => setLocalRetry((n) => n + 1)}
        testId="workforce-costs-error"
      />
    );
  }

  return (
    <div data-testid="workforce-costs-standards-tab" style={{ display: 'flex', flexDirection: 'column', gap: '20px' }}>
      {/* Section 1: Labor Cost Intelligence (strictly gated by WorkforceCostView) */}
      {!canViewCosts ? (
        <div className="analytics-notice info" data-testid="workforce-cost-restricted-notice">
          <strong>Labor Cost Analytics Restricted:</strong> Wage rates, labor costs, and cost-per-unit metrics require the independent <code>analytics:workforce:cost-view</code> permission. No labor-cost endpoints were queried.
        </div>
      ) : costAnalysis ? (
        <div style={{ display: 'flex', flexDirection: 'column', gap: '16px' }} data-testid="workforce-cost-analysis-section">
          <div style={{ display: 'flex', flexWrap: 'wrap', gap: '8px', alignItems: 'center' }}>
            <span className="analytics-context-pill" data-testid="cost-valuation-status-pill">
              Valuation Status: <strong>{costAnalysis.valuationStatus}</strong>
            </span>
            <span className="analytics-context-pill" data-testid="cost-coverage-pill">
              Coverage: <strong>{costAnalysis.valuationCoveragePercent.toFixed(1)}%</strong> ({costAnalysis.costedTaskCount}/{costAnalysis.totalTasksEvaluated} tasks)
            </span>
            {costAnalysis.missingWageTaskCount > 0 && (
              <span className="analytics-context-pill" data-testid="cost-missing-wage-pill">
                Missing Wage Tasks: <strong>{costAnalysis.missingWageTaskCount}</strong>
              </span>
            )}
            {costAnalysis.unknownCurrencyTaskCount > 0 && (
              <span className="analytics-context-pill" data-testid="cost-unknown-currency-pill">
                Unknown Legacy Currency: <strong>{costAnalysis.unknownCurrencyTaskCount}</strong>
              </span>
            )}
            <span className="analytics-context-pill">
              Excluded Scheduled Breaks: <strong>{costAnalysis.excludedScheduledBreakMinutes.toFixed(1)} min</strong>
            </span>
            <span className="analytics-context-pill" data-testid="cost-idle-method-pill">
              Idle Allocation: <strong>{costAnalysis.idleCostAllocationMethod ?? 'AuthoritativeIntervalWage'}</strong>
            </span>
            {(costAnalysis.estimatedIdleMinutes ?? 0) > 0 && (
              <span className="analytics-context-pill" data-testid="cost-estimated-idle-pill">
                Estimated Idle (Separate): <strong>{(costAnalysis.estimatedIdleMinutes ?? 0).toFixed(1)} min</strong> ({costAnalysis.estimatedIdleIntervalCount ?? 0})
              </span>
            )}
            {(costAnalysis.ambiguousIdleMinutes ?? 0) > 0 && (
              <span className="analytics-context-pill" data-testid="cost-ambiguous-idle-pill">
                Ambiguous Idle Excluded: <strong>{(costAnalysis.ambiguousIdleMinutes ?? 0).toFixed(1)} min</strong> ({costAnalysis.ambiguousIdleIntervalCount ?? 0})
              </span>
            )}
            {(costAnalysis.unpricedIdleMinutes ?? 0) > 0 && (
              <span className="analytics-context-pill" data-testid="cost-unpriced-idle-pill">
                Unpriced Idle: <strong>{(costAnalysis.unpricedIdleMinutes ?? 0).toFixed(1)} min</strong> ({costAnalysis.unpricedIdleIntervalCount ?? 0})
              </span>
            )}
          </div>

          {!costAnalysis.isMonetaryDataAvailable ? (
            <div className="analytics-notice info" data-testid="cost-unavailable-notice">
              <strong>Monetary Evidence Unavailable ({costAnalysis.valuationStatus}):</strong> No authoritative event-time wage + currency evidence is available for this period. Physical task and time metrics remain preserved without fabricating fallback wages.
            </div>
          ) : (
            <>
              <div className="analytics-kpi-grid" data-testid="workforce-cost-kpis">
                <AnalyticsKpiCard
                  title="Total Authoritative Labor Cost"
                  value={
                    costAnalysis.isMixedCurrency
                      ? `${costAnalysis.currencyPartitions.length} Currencies`
                      : costAnalysis.authoritativeTotalLaborCost != null && costAnalysis.currencyCode
                        ? `${costAnalysis.currencyCode} ${costAnalysis.authoritativeTotalLaborCost.toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 })}`
                        : null
                  }
                  subtitle={
                    costAnalysis.convertedTotalLaborCost != null && costAnalysis.reportingCurrencyCode
                      ? `Reporting (${costAnalysis.reportingCurrencyCode}): ${costAnalysis.convertedTotalLaborCost.toFixed(2)} (${costAnalysis.fxRateProvenance ?? ''})`
                      : costAnalysis.fxRateProvenance ?? 'Event-time source currency'
                  }
                  testId="kpi-total-labor-cost"
                />
                <AnalyticsKpiCard
                  title="Direct Productive Cost"
                  value={
                    costAnalysis.authoritativeDirectProductiveCost != null && costAnalysis.currencyCode
                      ? `${costAnalysis.currencyCode} ${costAnalysis.authoritativeDirectProductiveCost.toFixed(2)}`
                      : null
                  }
                  unavailableLabel={costAnalysis.isMixedCurrency ? 'See Partitions' : 'Unavailable'}
                  subtitle={
                    costAnalysis.standardLaborCost != null && costAnalysis.currencyCode
                      ? `Standard: ${costAnalysis.currencyCode} ${costAnalysis.standardLaborCost.toFixed(2)}`
                      : 'Standard cost unavailable'
                  }
                  testId="kpi-direct-labor-cost"
                />
                <AnalyticsKpiCard
                  title="Non-Break Idle Cost (Authoritative)"
                  value={
                    costAnalysis.authoritativeIdleTimeCost != null && costAnalysis.currencyCode
                      ? `${costAnalysis.currencyCode} ${costAnalysis.authoritativeIdleTimeCost.toFixed(2)}`
                      : null
                  }
                  unavailableLabel={costAnalysis.isMixedCurrency ? 'See Partitions' : 'Unavailable'}
                  subtitle={
                    costAnalysis.estimatedIdleTimeCost != null && costAnalysis.estimatedIdleTimeCost > 0 && costAnalysis.currencyCode
                      ? `Estimated Idle (Separate): ${costAnalysis.currencyCode} ${costAnalysis.estimatedIdleTimeCost.toFixed(2)} | Est. Total: ${costAnalysis.currencyCode} ${(costAnalysis.estimatedTotalLaborCost ?? 0).toFixed(2)}`
                      : 'Authorized breaks excluded'
                  }
                  testId="kpi-idle-labor-cost"
                />
                <AnalyticsKpiCard
                  title="Actual vs Standard Cost Variance"
                  value={
                    costAnalysis.costVariance != null && costAnalysis.currencyCode
                      ? `${costAnalysis.currencyCode} ${costAnalysis.costVariance >= 0 ? '+' : ''}${costAnalysis.costVariance.toFixed(2)}`
                      : null
                  }
                  tone={costAnalysis.costVariance != null ? (costAnalysis.costVariance <= 0 ? 'success' : 'warning') : 'default'}
                  unavailableLabel={costAnalysis.isMixedCurrency ? 'See Partitions' : 'Unavailable'}
                  subtitle={
                    costAnalysis.averageCostPerUnit != null && costAnalysis.currencyCode
                      ? `Per Unit: ${costAnalysis.currencyCode} ${costAnalysis.averageCostPerUnit.toFixed(4)} | Per Task: ${costAnalysis.averageCostPerTask?.toFixed(2) ?? '—'}`
                      : undefined
                  }
                  testId="kpi-cost-variance"
                />
              </div>

              {costAnalysis.currencyPartitions.length > 0 && (
                <div className="analytics-panel" data-testid="workforce-currency-partitions-panel">
                  <div className="analytics-panel-header">
                    <div>
                      <h3>Currency-Partitioned Labor Cost Ledger</h3>
                      <p className="analytics-panel-subtitle">
                        Monetary denominations are partitioned strictly by event-time currency — incompatible currencies are never summed raw.
                      </p>
                    </div>
                  </div>
                  <div className="analytics-table-wrap" tabIndex={0} role="region" aria-label="Labor Costs Standards data table">
                    <table className="analytics-table">
                      <thead>
                        <tr>
                          <th>Currency</th>
                          <th>Costed Tasks</th>
                          <th>Direct Cost</th>
                          <th>Auth. Idle</th>
                          <th>Est. Idle (Sep.)</th>
                          <th>Auth. Total</th>
                          <th>Std Cost</th>
                          <th>Variance</th>
                          <th>Cost / Pick Unit</th>
                          <th>Cost / Pack Carton</th>
                          <th>Cost / Putaway Pallet</th>
                        </tr>
                      </thead>
                      <tbody>
                        {costAnalysis.currencyPartitions.map((p) => (
                          <tr key={p.currencyCode} data-testid={`currency-partition-${p.currencyCode}`}>
                            <td><strong>{p.currencyCode}</strong></td>
                            <td>{p.costedTaskCount}</td>
                            <td>{p.currencyCode} {p.directProductiveCost.toFixed(2)}</td>
                            <td>{p.currencyCode} {(p.authoritativeIdleTimeCost ?? p.idleTimeCost).toFixed(2)}</td>
                            <td>{p.estimatedIdleTimeCost != null && p.estimatedIdleTimeCost > 0 ? `${p.currencyCode} ${p.estimatedIdleTimeCost.toFixed(2)}` : '—'}</td>
                            <td><strong>{p.currencyCode} {(p.authoritativeTotalLaborCost ?? p.totalLaborCost).toFixed(2)}</strong></td>
                            <td>{p.standardLaborCost != null ? `${p.currencyCode} ${p.standardLaborCost.toFixed(2)}` : '—'}</td>
                            <td>{p.costVariance != null ? `${p.currencyCode} ${p.costVariance >= 0 ? '+' : ''}${p.costVariance.toFixed(2)}` : '—'}</td>
                            <td>{p.averageCostPerPickUnit != null ? `${p.currencyCode} ${p.averageCostPerPickUnit.toFixed(4)}` : '—'}</td>
                            <td>{p.averageCostPerPackCarton != null ? `${p.currencyCode} ${p.averageCostPerPackCarton.toFixed(4)}` : '—'}</td>
                            <td>{p.averageCostPerPutawayPallet != null ? `${p.currencyCode} ${p.averageCostPerPutawayPallet.toFixed(4)}` : '—'}</td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  </div>
                </div>
              )}

              {costAnalysis.departmentCosts.length > 0 && (
                <div className="analytics-panel" data-testid="workforce-dept-costs-panel">
                  <div className="analytics-panel-header">
                    <div>
                      <h3>Department Labor Cost Breakdown</h3>
                    </div>
                  </div>
                  <div className="analytics-table-wrap" tabIndex={0} role="region" aria-label="Labor Costs Standards data table 2">
                    <table className="analytics-table">
                      <thead>
                        <tr>
                          <th>Department</th>
                          <th>Currency</th>
                          <th>Direct Cost</th>
                          <th>Idle Cost</th>
                          <th>Total Cost</th>
                          <th>Variance</th>
                          <th>Costed / Missing</th>
                        </tr>
                      </thead>
                      <tbody>
                        {costAnalysis.departmentCosts.map((d) => (
                          <tr key={d.department}>
                            <td><strong>{d.department}</strong></td>
                            <td>{d.isMixedCurrency ? 'Mixed' : d.currencyCode ?? 'Unavailable'}</td>
                            <td>{d.directProductiveCost != null && d.currencyCode ? `${d.currencyCode} ${d.directProductiveCost.toFixed(2)}` : 'Unavailable'}</td>
                            <td>{d.idleTimeCost != null && d.currencyCode ? `${d.currencyCode} ${d.idleTimeCost.toFixed(2)}` : 'Unavailable'}</td>
                            <td>{d.totalLaborCost != null && d.currencyCode ? `${d.currencyCode} ${d.totalLaborCost.toFixed(2)}` : 'Unavailable'}</td>
                            <td>{d.costVariance != null && d.currencyCode ? `${d.currencyCode} ${d.costVariance >= 0 ? '+' : ''}${d.costVariance.toFixed(2)}` : '—'}</td>
                            <td>{d.costedTaskCount} / {d.missingWageTaskCount}</td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  </div>
                </div>
              )}
            </>
          )}
        </div>
      ) : null}

      {/* Section 2: Engineered Labor Standards */}
      {(canViewStandards || canManageStandards) && (
        <div className="analytics-panel" data-testid="workforce-standards-panel">
          <div className="analytics-panel-header">
            <div>
              <h3>Engineered Labor Standards &amp; Shift Policies</h3>
              <p className="analytics-panel-subtitle">
                Effective-dated duration standards and facility shift/break overrides. Updating a standard preserves event-time provenance on historical task logs.
              </p>
            </div>
            <label style={{ display: 'inline-flex', alignItems: 'center', gap: '6px', fontSize: '13px' }}>
              <input
                type="checkbox"
                checked={includeInactive}
                onChange={(e) => setIncludeInactive(e.target.checked)}
              />
              Show Inactive
            </label>
          </div>

          {canManageStandards && (
            <form onSubmit={handleSaveStandard} className="analytics-form-grid" style={{ marginBottom: '16px' }} data-testid="labor-standard-form">
              <div className="analytics-form-field">
                <label htmlFor="std-activity">Activity Type</label>
                <select id="std-activity" value={activityType} onChange={(e) => setActivityType(e.target.value)}>
                  {ACTIVITY_TYPES.map((a) => (
                    <option key={a} value={a}>{a}</option>
                  ))}
                </select>
              </div>
              <div className="analytics-form-field">
                <label htmlFor="std-dept">Department</label>
                <input id="std-dept" type="text" value={department} onChange={(e) => setDepartment(e.target.value)} required />
              </div>
              <div className="analytics-form-field">
                <label htmlFor="std-base">Base Setup (s)</label>
                <input id="std-base" type="number" step="0.1" min="0" value={baseSetupSeconds} onChange={(e) => setBaseSetupSeconds(e.target.value)} required />
              </div>
              <div className="analytics-form-field">
                <label htmlFor="std-unit">Sec / Unit</label>
                <input id="std-unit" type="number" step="0.1" min="0" value={secondsPerUnit} onChange={(e) => setSecondsPerUnit(e.target.value)} required />
              </div>
              <div className="analytics-form-field">
                <label htmlFor="std-line">Sec / Line</label>
                <input id="std-line" type="number" step="0.1" min="0" value={secondsPerLine} onChange={(e) => setSecondsPerLine(e.target.value)} required />
              </div>
              <div className="analytics-form-field">
                <label htmlFor="std-shift">Shift (min)</label>
                <input id="std-shift" type="number" step="1" min="1" value={defaultShiftMinutes} onChange={(e) => setDefaultShiftMinutes(e.target.value)} placeholder="Optional" />
              </div>
              <div className="analytics-form-field">
                <label htmlFor="std-break">Break (min)</label>
                <input id="std-break" type="number" step="1" min="0" value={defaultBreakMinutes} onChange={(e) => setDefaultBreakMinutes(e.target.value)} placeholder="Optional" />
              </div>
              <div className="analytics-form-field">
                <label htmlFor="std-version">Version</label>
                <input id="std-version" type="number" step="1" min="1" value={version} onChange={(e) => setVersion(e.target.value)} required />
              </div>
              {canViewCosts && (
                <>
                  <div className="analytics-form-field">
                    <label htmlFor="std-currency">Wage Currency (ISO)</label>
                    <input id="std-currency" type="text" maxLength={3} value={currencyCode} onChange={(e) => setCurrencyCode(e.target.value)} placeholder="e.g. NPR / USD" />
                  </div>
                  <div className="analytics-form-field">
                    <label htmlFor="std-wage">Std Hourly Wage</label>
                    <input id="std-wage" type="number" step="0.01" min="0" value={standardHourlyWageRate} onChange={(e) => setStandardHourlyWageRate(e.target.value)} placeholder="Optional" />
                  </div>
                </>
              )}
              <div style={{ display: 'flex', alignItems: 'flex-end', gap: '8px' }}>
                <button type="submit" className="btn btn-primary" disabled={savingStandard} data-testid="save-labor-standard-btn">
                  {savingStandard ? 'Saving...' : editingId ? 'Update Standard' : 'Create Standard'}
                </button>
                {editingId && (
                  <button type="button" className="btn btn-secondary" onClick={() => setEditingId(null)}>
                    Cancel
                  </button>
                )}
              </div>
            </form>
          )}

          {formMessage && (
            <div
              className={`analytics-notice ${formMessage.tone === 'error' ? 'warning' : 'info'}`}
              style={{ marginBottom: '12px' }}
              data-testid="labor-standard-form-message"
            >
              {formMessage.text}
            </div>
          )}

          {standards.length === 0 ? (
            <AnalyticsEmptyState
              title="No Engineered Labor Standards Configured"
              description="No active or historical labor standards exist for this facility scope."
              testId="workforce-standards-empty"
            />
          ) : (
            <div className="analytics-table-wrap" tabIndex={0} role="region" aria-label="Labor Costs Standards data table 3">
              <table className="analytics-table">
                <thead>
                  <tr>
                    <th>Activity</th>
                    <th>Department</th>
                    <th>Scope</th>
                    <th>Base / Unit / Line (s)</th>
                    <th>Shift / Break (min)</th>
                    <th>Effective From</th>
                    <th>Ver</th>
                    <th>Status</th>
                    {canViewCosts && <th>Std Wage</th>}
                    {canManageStandards && <th>Actions</th>}
                  </tr>
                </thead>
                <tbody>
                  {standards.map((s) => (
                    <tr key={s.id} data-testid={`labor-standard-row-${s.id}`}>
                      <td><strong>{s.activityType}</strong></td>
                      <td>{s.department}</td>
                      <td>{s.facilityId ? (s.zoneId ? 'Facility + Zone' : 'Facility') : 'Global Default'}</td>
                      <td>{s.baseSetupSeconds}s / {s.secondsPerUnit}s / {s.secondsPerLine}s</td>
                      <td>{s.defaultShiftMinutes != null ? `${s.defaultShiftMinutes}m / ${s.defaultScheduledBreakMinutes ?? 0}m` : 'Facility Calendar'}</td>
                      <td>{s.effectiveFromUtc.slice(0, 10)}{s.effectiveToUtc ? ` → ${s.effectiveToUtc.slice(0, 10)}` : ''}</td>
                      <td>v{s.version}</td>
                      <td>{s.isActive ? 'Active' : 'Inactive'}</td>
                      {canViewCosts && (
                        <td>
                          {s.standardHourlyWageRate != null && s.currencyCode
                            ? `${s.currencyCode} ${s.standardHourlyWageRate.toFixed(2)}/hr`
                            : 'Not Configured'}
                        </td>
                      )}
                      {canManageStandards && (
                        <td style={{ display: 'flex', gap: '6px' }}>
                          <button type="button" className="spatial-chip" onClick={() => startEdit(s)}>
                            Edit
                          </button>
                          <button type="button" className="spatial-chip" onClick={() => startNewVersion(s)}>
                            New Version
                          </button>
                          <button type="button" className="spatial-chip" onClick={() => handleToggleActive(s)}>
                            {s.isActive ? 'Deactivate' : 'Activate'}
                          </button>
                        </td>
                      )}
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </div>
      )}

      <AnalyticsMethodologyNotice
        title="Labor Cost & Monetary Provenance Methodology"
        methodology="Labor costs are aggregated strictly from event-time HourlyWageRate and validated ISO-4217 CurrencyCode. Zero hardcoded fallback wages are ever substituted. Scheduled breaks are excluded from idle cost. Mixed currencies are partitioned independently and converted to the facility reporting currency only when VerifiedApproved FX rates exist."
        provenance="Protected by independent Permissions.Analytics.WorkforceCostView and Permissions.Analytics.WorkforceManageStandards."
      />
    </div>
  );
};
