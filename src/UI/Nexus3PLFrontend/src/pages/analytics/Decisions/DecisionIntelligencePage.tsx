import React, { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { useAuth } from '../../../context/AuthContext';
import { useFacility } from '../../../context/FacilityContext';
import { Link } from '../../../context/RouterContext';
import { PermissionGuard } from '../../../components/auth/PermissionGuard';
import { AppIcon } from '../../../components/common/AppIcon';
import {
  AdvisoryNoticeBanner,
  AnalyticsEmptyState,
  AnalyticsErrorState,
  AnalyticsFilterBar,
  AnalyticsKpiCard,
  AnalyticsLoadingState,
  AnalyticsMethodologyNotice,
  FreshnessBadge,
  HorizontalBarChart,
} from '../../../components/analytics';
import {
  AnalyticsClientOption,
  ObservationWindowValue,
  inventoryIntelligenceApi,
} from '../../../services/inventoryIntelligenceApi';
import { decisionIntelligenceApi } from '../../../services/decisionIntelligenceApi';
import {
  CarrierDecisionDto,
  ConsolidatedDecisionOverviewDto,
  LaborDecisionDto,
} from '../../../types/decisionIntelligence';
import { UserType, normalizeUserTypeStrict } from '../../../types/auth';
import '../../../styles/analytics.css';

type DecisionTabKey = 'priorities' | 'labor' | 'carriers' | 'methodology';

const WINDOW_DAYS: Record<ObservationWindowValue, number> = {
  Days30: 30,
  Days90: 90,
  Days180: 180,
  Days365: 365,
};

function isoDaysAgo(days: number): string {
  const dt = new Date();
  dt.setUTCDate(dt.getUTCDate() - days);
  return dt.toISOString().slice(0, 10);
}

function getLocalDateIso(timeZone?: string | null): string {
  try {
    if (timeZone && timeZone.trim()) {
      return new Intl.DateTimeFormat('en-CA', {
        timeZone: timeZone.trim(),
        year: 'numeric',
        month: '2-digit',
        day: '2-digit',
      }).format(new Date());
    }
  } catch {
    // Fallback below
  }
  return new Date().toISOString().slice(0, 10);
}

function priorityBadgeClass(priority: string): string {
  switch (priority) {
    case 'Critical':
      return 'badge badge-danger';
    case 'High':
      return 'badge badge-warning';
    case 'Medium':
      return 'badge badge-info';
    default:
      return 'badge badge-success';
  }
}

function evidenceBadgeClass(status: string): string {
  switch (status) {
    case 'Authoritative':
    case 'NoExceptions':
      return 'badge badge-success';
    case 'Partial':
      return 'badge badge-info';
    case 'Stale':
    case 'Unverified':
    case 'InsufficientEvidence':
      return 'badge badge-warning';
    default:
      return 'badge badge-danger';
  }
}

export const DecisionIntelligencePage: React.FC = () => {
  const { user, hasPermission, isSuperAdmin } = useAuth();
  const { activeFacility } = useFacility();

  const normalizedType = user ? normalizeUserTypeStrict(user.userType) : null;
  const isDriver = normalizedType === UserType.Driver;
  const isClient = normalizedType === UserType.Client;

  const canViewLabor = !isClient && !isDriver && (isSuperAdmin || hasPermission('analytics:decisions:labor:view'));
  const canViewTransportation = !isDriver && (isSuperAdmin || hasPermission('analytics:decisions:transportation:view'));
  const canViewClients = isSuperAdmin || hasPermission('clients:view');

  const overviewSeqRef = useRef<number>(0);
  const laborSeqRef = useRef<number>(0);
  const carrierSeqRef = useRef<number>(0);
  const carrierAbortRef = useRef<AbortController | null>(null);

  const [activeTab, setActiveTab] = useState<DecisionTabKey>('priorities');
  const [observationWindow, setObservationWindow] = useState<ObservationWindowValue>('Days30');
  const [clients, setClients] = useState<AnalyticsClientOption[]>([]);
  const [selectedClientId, setSelectedClientId] = useState<string>('');
  const [priorityFilter, setPriorityFilter] = useState<string>('ALL');
  const [domainFilter, setDomainFilter] = useState<string>('ALL');
  const [carrierCodesInput, setCarrierCodesInput] = useState<string>('FEDEX, UPS, DHL');
  const [serviceLevelFilter, setServiceLevelFilter] = useState<string>('');
  const [refreshTick, setRefreshTick] = useState<number>(0);

  // Overview state
  const [overview, setOverview] = useState<ConsolidatedDecisionOverviewDto | null>(null);
  const [loadingOverview, setLoadingOverview] = useState<boolean>(false);
  const [overviewError, setOverviewError] = useState<string | null>(null);

  // Labor tab state (Staff-only)
  const [laborAdvice, setLaborAdvice] = useState<LaborDecisionDto | null>(null);
  const [loadingLabor, setLoadingLabor] = useState<boolean>(false);
  const [laborError, setLaborError] = useState<string | null>(null);

  // Carrier tab state
  const [carrierAdvice, setCarrierAdvice] = useState<CarrierDecisionDto | null>(null);
  const [loadingCarriers, setLoadingCarriers] = useState<boolean>(false);
  const [carrierError, setCarrierError] = useState<string | null>(null);

  const facilityId = activeFacility?.id ?? '';
  const effectiveClientId = isClient ? user?.tenantId ?? null : (selectedClientId || null);
  const windowDays = WINDOW_DAYS[observationWindow] ?? 30;
  const startDateUtc = isoDaysAgo(windowDays);
  const endDateUtc = isoDaysAgo(0);

  const parsedCarrierCodes = useMemo(
    () =>
      carrierCodesInput
        .split(',')
        .map((c) => c.trim())
        .filter((c) => c.length > 0)
        .slice(0, 20),
    [carrierCodesInput],
  );

  // Ensure activeTab respects client restrictions
  useEffect(() => {
    if (activeTab === 'labor' && !canViewLabor) {
      setActiveTab('priorities');
    } else if (activeTab === 'carriers' && !canViewTransportation) {
      setActiveTab('priorities');
    }
  }, [activeTab, canViewLabor, canViewTransportation]);

  // Immediate state wipe on facility scope change + monotonic request fencing (P757-F05)
  useEffect(() => {
    carrierAbortRef.current?.abort();
    overviewSeqRef.current += 1;
    laborSeqRef.current += 1;
    carrierSeqRef.current += 1;
    setSelectedClientId('');
    setOverview(null);
    setLaborAdvice(null);
    setCarrierAdvice(null);
    setOverviewError(null);
    setLaborError(null);
    setCarrierError(null);
  }, [facilityId]);

  // Load client selector ONLY for Staff holding clients:view (P757-F05)
  useEffect(() => {
    if (isDriver || isClient || !canViewClients || !facilityId) {
      setClients([]);
      return;
    }
    const ctrl = new AbortController();
    inventoryIntelligenceApi
      .getClients(ctrl.signal)
      .then((list) => {
        if (!ctrl.signal.aborted) setClients(list);
      })
      .catch(() => {
        if (!ctrl.signal.aborted) setClients([]);
      });
    return () => ctrl.abort();
  }, [isDriver, isClient, canViewClients, facilityId]);

  const loadOverview = useCallback(
    async (signal?: AbortSignal) => {
      if (isDriver || (!canViewLabor && !canViewTransportation)) return;
      const seq = ++overviewSeqRef.current;
      setLoadingOverview(true);
      setOverviewError(null);
      try {
        const res = await decisionIntelligenceApi.getOverview(
          {
            facilityId: facilityId || null,
            clientId: effectiveClientId,
            startDateUtc,
            endDateUtc,
            serviceLevel: serviceLevelFilter || null,
          },
          signal,
        );
        if (seq === overviewSeqRef.current && !signal?.aborted) {
          setOverview(res);
        }
      } catch (err: any) {
        if (err.name === 'AbortError') return;
        if (seq === overviewSeqRef.current && !signal?.aborted) {
          setOverview(null);
          setOverviewError(err.message || 'Failed to load consolidated decision overview.');
        }
      } finally {
        if (seq === overviewSeqRef.current && !signal?.aborted) setLoadingOverview(false);
      }
    },
    [
      isDriver,
      canViewLabor,
      canViewTransportation,
      facilityId,
      effectiveClientId,
      startDateUtc,
      endDateUtc,
      serviceLevelFilter,
    ],
  );

  useEffect(() => {
    setOverview(null);
    const ctrl = new AbortController();
    loadOverview(ctrl.signal);
    return () => ctrl.abort();
  }, [loadOverview, refreshTick]);

  // Fetch explicit Labor tab when selected & Staff
  useEffect(() => {
    if (activeTab !== 'labor' || !canViewLabor || !facilityId) {
      setLaborAdvice(null);
      return;
    }
    const seq = ++laborSeqRef.current;
    const ctrl = new AbortController();
    setLoadingLabor(true);
    setLaborError(null);
    decisionIntelligenceApi
      .getLaborAdvice(facilityId, startDateUtc, endDateUtc, ctrl.signal)
      .then((res) => {
        if (seq === laborSeqRef.current && !ctrl.signal.aborted) setLaborAdvice(res);
      })
      .catch((err: any) => {
        if (err.name === 'AbortError') return;
        if (seq === laborSeqRef.current && !ctrl.signal.aborted) setLaborError(err.message || 'Failed to load labor advice.');
      })
      .finally(() => {
        if (seq === laborSeqRef.current && !ctrl.signal.aborted) setLoadingLabor(false);
      });
    return () => ctrl.abort();
  }, [activeTab, canViewLabor, facilityId, startDateUtc, endDateUtc, refreshTick]);

  // Fetch explicit Carriers tab with dedicated AbortController & monotonic sequence fencing
  const loadCarriers = useCallback(
    async (externalSignal?: AbortSignal) => {
      carrierAbortRef.current?.abort();
      const seq = ++carrierSeqRef.current;
      if (!canViewTransportation || parsedCarrierCodes.length === 0) {
        setCarrierAdvice(null);
        setLoadingCarriers(false);
        return;
      }
      const ctrl = new AbortController();
      carrierAbortRef.current = ctrl;
      const onExternalAbort = () => ctrl.abort();
      externalSignal?.addEventListener('abort', onExternalAbort, { once: true });

      setLoadingCarriers(true);
      setCarrierError(null);
      try {
        const res = await decisionIntelligenceApi.getCarrierAdvice(
          {
            facilityId: facilityId || null,
            clientId: effectiveClientId,
            startDateUtc,
            endDateUtc,
            serviceLevel: serviceLevelFilter || null,
            carrierCodes: parsedCarrierCodes,
          },
          ctrl.signal,
        );
        if (seq === carrierSeqRef.current && !ctrl.signal.aborted) setCarrierAdvice(res);
      } catch (err: any) {
        if (err.name === 'AbortError') return;
        if (seq === carrierSeqRef.current && !ctrl.signal.aborted) {
          setCarrierAdvice(null);
          setCarrierError(err.message || 'Failed to evaluate carrier decision benchmarks.');
        }
      } finally {
        externalSignal?.removeEventListener('abort', onExternalAbort);
        if (seq === carrierSeqRef.current && !ctrl.signal.aborted) setLoadingCarriers(false);
      }
    },
    [
      canViewTransportation,
      parsedCarrierCodes,
      facilityId,
      effectiveClientId,
      startDateUtc,
      endDateUtc,
      serviceLevelFilter,
    ],
  );

  useEffect(() => {
    if (activeTab !== 'carriers') return;
    const ctrl = new AbortController();
    loadCarriers(ctrl.signal);
    return () => ctrl.abort();
  }, [activeTab, loadCarriers, refreshTick]);

  const filteredRecommendations = useMemo(() => {
    const items = overview?.recommendations ?? [];
    return items.filter((item) => {
      if (priorityFilter !== 'ALL' && item.priority !== priorityFilter) return false;
      if (domainFilter !== 'ALL' && item.domain !== domainFilter) return false;
      return true;
    });
  }, [overview?.recommendations, priorityFilter, domainFilter]);

  const domainBarData = useMemo(() => {
    const statuses = overview?.domainStatuses ?? [];
    return statuses.map((d) => ({
      id: d.domain,
      label: d.domain,
      value: d.recommendationCount,
      displayValue: `${d.recommendationCount} insight(s)`,
      secondaryText: `${d.accessStatus} • ${d.evidenceStatus}`,
    }));
  }, [overview?.domainStatuses]);

  if (isDriver) {
    return (
      <div className="analytics-page" data-testid="decisions-driver-denied">
        <div className="analytics-state-box" role="alert">
          <AppIcon name="Lock" size={26} />
          <h2>403 Forbidden — Driver Access Excluded</h2>
          <p>
            Driver accounts are strictly excluded from Warehouse Decision Intelligence, workforce capacity models, and carrier benchmark oversight.
          </p>
        </div>
      </div>
    );
  }

  return (
    <PermissionGuard
      requiredPermissions={['analytics:decisions:labor:view', 'analytics:decisions:transportation:view']}
      fallback={
        <div className="analytics-page" data-testid="decisions-permission-denied">
          <div className="analytics-state-box" role="alert">
            <AppIcon name="ShieldCheck" size={26} />
            <h2>403 Forbidden — Decision Intelligence Authorization Required</h2>
            <p>
              Viewing Decision Intelligence requires <code>analytics:decisions:labor:view</code> or{' '}
              <code>analytics:decisions:transportation:view</code>.
            </p>
          </div>
        </div>
      }
    >
      <div className="analytics-page" data-testid="decision-intelligence-page">
        <header className="analytics-header-row">
          <div className="analytics-title-group">
            <h2>Decision Intelligence &amp; Advisory Action Hub</h2>
            <p>
              Cross-domain operational oversight unifying Inventory, Space/Slotting, Workforce, Transportation SLA, Profitability, and Active Monitoring alerts.
            </p>
          </div>
          <div style={{ display: 'flex', alignItems: 'center', gap: '8px', flexWrap: 'wrap' }}>
            {overview && (
              <>
                <FreshnessBadge
                  calculatedAtUtc={overview.evaluatedAtUtc}
                  isStale={String(overview.freshnessStatus) === 'Stale'}
                  facilityTimezone={overview.facilityTimezone}
                  facilityLocalDate={overview.facilityLocalDate}
                  reason={`Readiness: ${overview.overallReadinessStatus}`}
                />
                <span className="analytics-context-pill" data-testid="decisions-evaluated-utc">
                  Readiness: {overview.overallReadinessStatus}
                </span>
              </>
            )}
          </div>
        </header>

        <AnalyticsFilterBar
          facilityCode={activeFacility?.facilityCode ?? overview?.facilityCode ?? 'ALL'}
          facilityName={activeFacility?.name ?? 'Authorized Facility Scope'}
          facilityTimezone={overview?.facilityTimezone ?? activeFacility?.timezone ?? 'UTC'}
          facilityLocalDate={overview?.facilityLocalDate ?? getLocalDateIso(activeFacility?.timezone)}
          countryCode={activeFacility?.countryCode}
          isClientUser={isClient}
          clientLabel={user?.companyName}
          clients={clients}
          selectedClientId={selectedClientId}
          onClientChange={(id) => {
            setSelectedClientId(id);
            setOverview(null);
            setCarrierAdvice(null);
          }}
          asOfDate={endDateUtc}
          observationWindow={observationWindow}
          onObservationWindowChange={(w) => {
            setObservationWindow(w);
            setOverview(null);
          }}
          showWindowFilter
          onRefresh={() => setRefreshTick((t) => t + 1)}
          isRefreshing={loadingOverview || loadingLabor || loadingCarriers}
        />

        <AdvisoryNoticeBanner
          message={
            overview?.advisoryDisclaimer ??
            'Advisory Read-Only Oversight: Recommendations summarize verified domain projections and never mutate stock balances, wave assignments, monitoring alerts, or financial ledgers.'
          }
        />

        <nav className="analytics-tabs" aria-label="Decision Intelligence Views">
          <button
            type="button"
            className={`analytics-tab-btn ${activeTab === 'priorities' ? 'active' : ''}`}
            onClick={() => setActiveTab('priorities')}
            data-testid="decisions-tab-priorities"
          >
            <AppIcon name="Compass" size={15} />
            Operational Priorities ({overview?.summary.totalRecommendations ?? 0})
          </button>

          {canViewLabor && (
            <button
              type="button"
              className={`analytics-tab-btn ${activeTab === 'labor' ? 'active' : ''}`}
              onClick={() => setActiveTab('labor')}
              data-testid="decisions-tab-labor"
            >
              <AppIcon name="Users" size={15} />
              Labor &amp; Capacity (Staff Only)
            </button>
          )}

          {canViewTransportation && (
            <button
              type="button"
              className={`analytics-tab-btn ${activeTab === 'carriers' ? 'active' : ''}`}
              onClick={() => setActiveTab('carriers')}
              data-testid="decisions-tab-carriers"
            >
              <AppIcon name="Truck" size={15} />
              Carrier Benchmarks
            </button>
          )}

          <button
            type="button"
            className={`analytics-tab-btn ${activeTab === 'methodology' ? 'active' : ''}`}
            onClick={() => setActiveTab('methodology')}
            data-testid="decisions-tab-methodology"
          >
            <AppIcon name="ShieldCheck" size={15} />
            Evidence &amp; Scope Boundaries
          </button>
        </nav>

        {/* TAB 1: Operational Priorities */}
        {activeTab === 'priorities' && (
          <>
            {loadingOverview && !overview && <AnalyticsLoadingState label="Synthesizing cross-domain advisory decisions…" />}
            {overviewError && (
              <AnalyticsErrorState
                title="Unable to synthesize consolidated decisions"
                message={overviewError}
                onRetry={() => setRefreshTick((t) => t + 1)}
              />
            )}

            {overview && !overviewError && (
              <>
                <div className="analytics-kpi-grid" data-testid="decisions-kpi-grid">
                  <AnalyticsKpiCard
                    title="Total Advisory Insights"
                    value={String(overview.summary.totalRecommendations)}
                    subtitle={`${overview.summary.criticalCount} critical • ${overview.summary.highCount} high`}
                    tone={overview.summary.criticalCount > 0 ? 'danger' : overview.summary.highCount > 0 ? 'warning' : 'success'}
                  />
                  <AnalyticsKpiCard
                    title="Authorized Domains"
                    value={`${overview.summary.authorizedDomainsCount} / ${overview.domainStatuses.length}`}
                    subtitle={`${overview.summary.restrictedDomainsCount} domain(s) restricted by role/permission`}
                    tone="info"
                  />
                  <AnalyticsKpiCard
                    title="Evidence Limitations"
                    value={String(overview.summary.insufficientEvidenceDomainsCount)}
                    subtitle="Domains with partial, stale, or insufficient evidence"
                    tone={overview.summary.insufficientEvidenceDomainsCount > 0 ? 'warning' : 'success'}
                  />
                  <AnalyticsKpiCard
                    title="Local Scope Date"
                    value={overview.facilityLocalDate}
                    subtitle={`Timezone: ${overview.facilityTimezone}`}
                    tone="default"
                  />
                </div>

                {/* Domain Filter & Horizontal Summary */}
                <div className="analytics-split-grid">
                  <div data-testid="decisions-domain-chart">
                    <HorizontalBarChart
                      title="Insights by Operational Domain"
                      items={domainBarData}
                      emptyMessage="No domain insights generated."
                    />
                  </div>

                  <section className="analytics-card" data-testid="decisions-domain-access-panel">
                    <h3>Authorized Domain Readiness</h3>
                    <div style={{ display: 'flex', flexDirection: 'column', gap: '8px' }}>
                      {overview.domainStatuses.map((ds) => (
                        <div
                          key={ds.domain}
                          data-testid={`domain-status-${ds.domain}`}
                          style={{
                            display: 'flex',
                            justifyContent: 'space-between',
                            alignItems: 'center',
                            gap: '8px',
                            padding: '8px 10px',
                            border: '1px solid var(--border-subtle)',
                            borderRadius: 'var(--radius-sm)',
                            fontSize: '12.5px',
                          }}
                        >
                          <div>
                            <strong>{ds.domain}</strong>
                            {ds.limitationNote && (
                              <div style={{ fontSize: '11.5px', color: 'var(--text-muted)' }}>{ds.limitationNote}</div>
                            )}
                          </div>
                          <div style={{ display: 'flex', gap: '6px', flexShrink: 0 }}>
                            <span className="badge badge-info">{ds.accessStatus}</span>
                            <span className={evidenceBadgeClass(ds.evidenceStatus)}>{ds.evidenceStatus}</span>
                          </div>
                        </div>
                      ))}
                    </div>
                  </section>
                </div>

                {/* Filter Controls + Recommendation Cards */}
                <section className="analytics-card" data-testid="decisions-recommendations-list">
                  <div className="analytics-header-row" style={{ marginBottom: '12px' }}>
                    <h3 style={{ margin: 0 }}>Prioritized Advisory Action Queue</h3>
                    <div style={{ display: 'flex', gap: '8px', flexWrap: 'wrap' }}>
                      <select
                        aria-label="Filter by priority"
                        data-testid="decisions-priority-filter"
                        value={priorityFilter}
                        onChange={(e) => setPriorityFilter(e.target.value)}
                      >
                        <option value="ALL">All Priorities</option>
                        <option value="Critical">Critical</option>
                        <option value="High">High</option>
                        <option value="Medium">Medium</option>
                        <option value="Low">Low</option>
                      </select>
                      <select
                        aria-label="Filter by domain"
                        data-testid="decisions-domain-filter"
                        value={domainFilter}
                        onChange={(e) => setDomainFilter(e.target.value)}
                      >
                        <option value="ALL">All Authorized Domains</option>
                        {overview.domainStatuses
                          .filter((d) => d.accessStatus === 'Authorized')
                          .map((d) => (
                            <option key={d.domain} value={d.domain}>
                              {d.domain}
                            </option>
                          ))}
                      </select>
                    </div>
                  </div>

                  {filteredRecommendations.length === 0 ? (
                    <AnalyticsEmptyState
                      title="No Advisory Exceptions Matching Filters"
                      description="No active recommendations require operator review for the active facility/client and filter selection."
                      testId="decisions-empty-state"
                    />
                  ) : (
                    <div style={{ display: 'flex', flexDirection: 'column', gap: '12px' }}>
                      {filteredRecommendations.map((rec) => (
                        <article
                          key={rec.recommendationId}
                          data-testid={`decision-rec-${rec.recommendationId}`}
                          style={{
                            padding: '14px',
                            border: '1px solid var(--border-subtle)',
                            borderRadius: 'var(--radius-md)',
                            background: 'var(--bg-card)',
                            display: 'flex',
                            flexDirection: 'column',
                            gap: '8px',
                          }}
                        >
                          <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', flexWrap: 'wrap', gap: '8px' }}>
                            <div style={{ display: 'flex', alignItems: 'center', gap: '8px', flexWrap: 'wrap' }}>
                              <span className={priorityBadgeClass(rec.priority)}>{rec.priority}</span>
                              <span className="badge badge-info">{rec.domain}</span>
                              <span className={evidenceBadgeClass(rec.evidenceStatus)}>{rec.evidenceStatus}</span>
                              {rec.currencyCode && <span className="badge badge-warning">{rec.currencyCode} Partition</span>}
                            </div>
                            <span style={{ fontSize: '12px', color: 'var(--text-muted)' }}>
                              {rec.facilityCode || 'NETWORK'} • {rec.facilityLocalDate} ({rec.facilityTimezone})
                            </span>
                          </div>

                          <h4 style={{ margin: 0, fontSize: '15px' }}>{rec.title}</h4>
                          <p style={{ margin: 0, fontSize: '13.5px' }}>{rec.summary}</p>
                          <div style={{ fontSize: '13px', color: 'var(--text-main)' }}>
                            <strong>Recommended Review:</strong> {rec.recommendedAction}
                          </div>
                          <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', flexWrap: 'wrap', gap: '8px', fontSize: '12px', color: 'var(--text-muted)' }}>
                            <span>
                              Basis: {rec.calculationBasis} • Evidence: <code>{rec.evidenceReference}</code>
                            </span>
                            <Link to={rec.drilldownRoute} className="btn btn-secondary" style={{ fontSize: '12px', padding: '5px 10px' }}>
                              Open Domain Workspace <AppIcon name="ChevronRight" size={13} />
                            </Link>
                          </div>
                        </article>
                      ))}
                    </div>
                  )}
                </section>
              </>
            )}
          </>
        )}

        {/* TAB 2: Labor & Capacity Extrapolation (Staff Only) */}
        {activeTab === 'labor' && canViewLabor && (
          <section className="analytics-card" data-testid="decisions-labor-panel">
            <h3>Facility Labor &amp; Picking Backlog Extrapolation</h3>
            {!facilityId ? (
              <AnalyticsEmptyState
                title="Facility Selection Required"
                description="Select an active facility to calculate picking workload clearance labor-hours."
              />
            ) : loadingLabor ? (
              <AnalyticsLoadingState label="Calculating historical picking labor velocity…" />
            ) : laborError ? (
              <AnalyticsErrorState message={laborError} onRetry={() => setRefreshTick((t) => t + 1)} />
            ) : laborAdvice ? (
              <div style={{ display: 'flex', flexDirection: 'column', gap: '16px' }}>
                <div className="analytics-kpi-grid">
                  <AnalyticsKpiCard title="Open Pick Tasks" value={String(laborAdvice.openTasks)} subtitle={`${laborAdvice.unassignedTasks} unassigned`} tone="warning" />
                  <AnalyticsKpiCard title="Remaining Units" value={String(laborAdvice.remainingUnits)} subtitle="From open pick tasks" tone="info" />
                  <AnalyticsKpiCard
                    title="Historical Pick Velocity"
                    value={laborAdvice.unitsPerLaborHour != null ? `${laborAdvice.unitsPerLaborHour.toFixed(2)} UPH` : 'Unavailable'}
                    subtitle={`${laborAdvice.historicalExecutions} executions • ${laborAdvice.observedLaborHours.toFixed(2)}h`}
                    tone={laborAdvice.unitsPerLaborHour != null ? 'success' : 'warning'}
                  />
                  <AnalyticsKpiCard
                    title="Est. Labor-Hours to Clear"
                    value={laborAdvice.estimatedLaborHoursToClear != null ? `${laborAdvice.estimatedLaborHoursToClear.toFixed(2)} hrs` : 'Insufficient Evidence'}
                    subtitle="Labor-hours only (not wall-clock duration)"
                    tone={laborAdvice.estimatedLaborHoursToClear != null ? 'default' : 'warning'}
                  />
                </div>
                <AnalyticsMethodologyNotice title="Labor Advisory Basis" methodology={laborAdvice.basis} />
                <ul style={{ margin: 0, paddingLeft: '1.2rem' }}>
                  {laborAdvice.recommendations.map((msg, idx) => (
                    <li key={idx} style={{ marginBottom: '6px' }}>{msg}</li>
                  ))}
                </ul>
              </div>
            ) : null}
          </section>
        )}

        {/* TAB 3: Carrier Benchmarks */}
        {activeTab === 'carriers' && canViewTransportation && (
          <section className="analytics-card" data-testid="decisions-carrier-panel">
            <h3>Historical Carrier Performance Comparison &amp; Intervention</h3>
            <div style={{ display: 'flex', flexWrap: 'wrap', gap: '10px', alignItems: 'flex-end', marginBottom: '14px' }}>
              <div className="analytics-filter-field" style={{ flex: '1 1 260px' }}>
                <label htmlFor="decision-carrier-codes">Carrier Codes (comma-separated, max 20)</label>
                <input
                  id="decision-carrier-codes"
                  data-testid="decisions-carrier-codes-input"
                  value={carrierCodesInput}
                  onChange={(e) => setCarrierCodesInput(e.target.value)}
                  placeholder="FEDEX, UPS, DHL"
                />
              </div>
              <div className="analytics-filter-field">
                <label htmlFor="decision-service-level">Service Level</label>
                <select
                  id="decision-service-level"
                  data-testid="decisions-service-level-select"
                  value={serviceLevelFilter}
                  onChange={(e) => setServiceLevelFilter(e.target.value)}
                >
                  <option value="">All Service Levels</option>
                  <option value="StandardGround">StandardGround</option>
                  <option value="ExpressAir">ExpressAir</option>
                  <option value="SameDay">SameDay</option>
                  <option value="FreightLtl">FreightLtl</option>
                </select>
              </div>
              <button
                type="button"
                className="btn btn-primary"
                onClick={() => loadCarriers()}
                data-testid="decisions-evaluate-carriers-btn"
              >
                Evaluate Carriers
              </button>
            </div>

            {loadingCarriers && <AnalyticsLoadingState label="Evaluating statistical carrier scorecards…" />}
            {carrierError && <AnalyticsErrorState message={carrierError} onRetry={() => loadCarriers()} />}

            {carrierAdvice && !loadingCarriers && !carrierError && (
              <div style={{ display: 'flex', flexDirection: 'column', gap: '14px' }}>
                <AnalyticsMethodologyNotice title="Carrier Ranking Disclosure" methodology={carrierAdvice.basis} />
                <div className="analytics-table-wrap" tabIndex={0} role="region" aria-label="Decision labor recommendations table">
                  <table className="analytics-table" style={{ width: '100%' }}>
                    <thead>
                      <tr>
                        <th>Rank</th>
                        <th>Carrier Code</th>
                        <th>Sample Size</th>
                        <th>Reliability (&ge; 30)</th>
                        <th>OTD %</th>
                        <th>Avg Transit (Days)</th>
                        <th>Explanation</th>
                      </tr>
                    </thead>
                    <tbody>
                      {carrierAdvice.candidates.map((c) => (
                        <tr key={c.carrierCode} data-testid={`carrier-row-${c.carrierCode}`}>
                          <td>{c.rank != null ? <strong>#{c.rank}</strong> : <span className="badge badge-warning">Unranked</span>}</td>
                          <td><strong>{c.carrierCode}</strong></td>
                          <td>{c.sampleSize}</td>
                          <td>
                            <span className={`badge ${c.isStatisticallyReliable ? 'badge-success' : 'badge-warning'}`}>
                              {c.isStatisticallyReliable ? 'Reliable' : 'Insufficient (< 30)'}
                            </span>
                          </td>
                          <td>{c.onTimeDeliveryRatePercent != null ? `${c.onTimeDeliveryRatePercent.toFixed(1)}%` : 'N/A'}</td>
                          <td>{c.averageTransitDays != null ? `${c.averageTransitDays.toFixed(2)}` : 'N/A'}</td>
                          <td>{c.explanation}</td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              </div>
            )}
          </section>
        )}

        {/* TAB 4: Evidence & Confidentiality Boundaries */}
        {activeTab === 'methodology' && (
          <section className="analytics-card" data-testid="decisions-methodology-panel">
            <h3>Authoritative Domain Access, Evidence Status &amp; Limitations</h3>
            <AnalyticsMethodologyNotice
              title="Zero-Fabrication & Confidentiality Contract"
              methodology="Consolidated Decision Intelligence never mixes monetary currencies across partitions, never infers unranked carrier scorecards below SampleSize >= 30, and strips internal 3PL financial, workforce, and slotting insights from unauthorized or client-scoped callers."
            />
            {overview && (
              <div className="analytics-table-wrap" tabIndex={0} role="region" aria-label="Decision carrier recommendations table" style={{ marginTop: '12px' }}>
                <table className="analytics-table" style={{ width: '100%' }}>
                  <thead>
                    <tr>
                      <th>Domain</th>
                      <th>Authorization State</th>
                      <th>Evidence Status</th>
                      <th>Last Observed (UTC)</th>
                      <th>Insights</th>
                      <th>Scope / Methodology Notes</th>
                    </tr>
                  </thead>
                  <tbody>
                    {overview.domainStatuses.map((ds) => (
                      <tr key={ds.domain}>
                        <td><strong>{ds.domain}</strong></td>
                        <td>{ds.accessStatus}</td>
                        <td><span className={evidenceBadgeClass(ds.evidenceStatus)}>{ds.evidenceStatus}</span></td>
                        <td>{ds.lastObservedAtUtc ? ds.lastObservedAtUtc.slice(0, 19).replace('T', ' ') : '—'}</td>
                        <td>{ds.recommendationCount}</td>
                        <td>{ds.limitationNote || 'Verified authoritative evidence in authorized scope.'}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </section>
        )}
      </div>
    </PermissionGuard>
  );
};
