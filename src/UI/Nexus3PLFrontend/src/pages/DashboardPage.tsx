import React, { useEffect, useState, useCallback, useRef } from 'react';
import { useAuth } from '../context/AuthContext';
import { useFacility } from '../context/FacilityContext';
import { ControlTowerHeader, TelemetryFreshnessStatus } from '../components/dashboard/ControlTowerHeader';
import { KpiMetricsGrid } from '../components/dashboard/KpiMetricsGrid';
import { WorkQueuesSection } from '../components/dashboard/WorkQueuesSection';
import { BottlenecksCard } from '../components/dashboard/BottlenecksCard';
import { ControlTowerTelemetryPanels } from '../components/dashboard/ControlTowerTelemetryPanels';
import { LaunchpadGrid } from '../components/dashboard/LaunchpadGrid';
import { controlTowerApi } from '../services/controlTowerApi';
import { inventoryIntelligenceApi } from '../services/inventoryIntelligenceApi';
import { putawayApi } from '../services/putawayApi';
import { receivingApi } from '../services/receivingApi';
import {
  ControlTowerExecutiveOverviewDto,
  ControlTowerSummaryDto,
  FacilityBottleneckAnalysisDto,
  DockYardOperationalStatusDto,
  HourlyThroughputPacingDto,
  MultiFacilityComparisonDto,
  OrderFulfillmentSlaDashboardDto,
} from '../types/controlTower';
import { UserType, normalizeUserTypeStrict } from '../types/auth';
import '../styles/analytics.css';
import { PutawayTaskDto, ReceivingSessionDto, PutawayTaskStatus, ReceivingStatus } from '../types/inbound';

export const DashboardPage: React.FC = () => {
  const { user, hasPermission, hasAnyPermission, isSuperAdmin } = useAuth();
  const { activeFacility } = useFacility();

  // Metrics telemetry state
  const [summary, setSummary] = useState<ControlTowerSummaryDto | null>(null);
  const [loadingMetrics, setLoadingMetrics] = useState<boolean>(true);
  const [metricsRestricted, setMetricsRestricted] = useState<boolean>(false);
  const [metricsError, setMetricsError] = useState<string | null>(null);

  // Independent auxiliary telemetry states (P-CT-04)
  const [bottlenecks, setBottlenecks] = useState<FacilityBottleneckAnalysisDto | null>(null);
  const [loadingBottlenecks, setLoadingBottlenecks] = useState<boolean>(false);
  const [bottlenecksError, setBottlenecksError] = useState<string | null>(null);

  const [dockYard, setDockYard] = useState<DockYardOperationalStatusDto | null>(null);
  const [loadingDockYard, setLoadingDockYard] = useState<boolean>(false);
  const [dockYardError, setDockYardError] = useState<string | null>(null);

  const [overviewMeta, setOverviewMeta] = useState<ControlTowerExecutiveOverviewDto | null>(null);
  const [slaData, setSlaData] = useState<OrderFulfillmentSlaDashboardDto | null>(null);
  const [loadingSla, setLoadingSla] = useState<boolean>(false);
  const [slaError, setSlaError] = useState<string | null>(null);
  const [slaClientFilter, setSlaClientFilter] = useState<string>('');
  const [clientOptions, setClientOptions] = useState<Array<{ id: string; accountCode: string; companyName: string }>>([]);

  const [hourlyPacing, setHourlyPacing] = useState<HourlyThroughputPacingDto[]>([]);
  const [loadingHourly, setLoadingHourly] = useState<boolean>(false);
  const [hourlyError, setHourlyError] = useState<string | null>(null);

  const [multiFacility, setMultiFacility] = useState<MultiFacilityComparisonDto | null>(null);
  const [loadingMultiFacility, setLoadingMultiFacility] = useState<boolean>(false);
  const [multiFacilityError, setMultiFacilityError] = useState<string | null>(null);

  // Operational Queues state (P-CT-01 & P-CT-02)
  const [putawayTasks, setPutawayTasks] = useState<PutawayTaskDto[]>([]);
  const [putawayTotalCount, setPutawayTotalCount] = useState<number>(0);
  const [loadingPutaway, setLoadingPutaway] = useState<boolean>(true);
  const [putawayRestricted, setPutawayRestricted] = useState<boolean>(false);
  const [putawayError, setPutawayError] = useState<string | null>(null);

  const [receivingSessions, setReceivingSessions] = useState<ReceivingSessionDto[]>([]);
  const [receivingTotalCount, setReceivingTotalCount] = useState<number>(0);
  const [loadingReceiving, setLoadingReceiving] = useState<boolean>(true);
  const [receivingRestricted, setReceivingRestricted] = useState<boolean>(false);
  const [receivingError, setReceivingError] = useState<string | null>(null);

  // Telemetry freshness & auto-refresh (P-CT-03)
  const [lastSuccessfulSync, setLastSuccessfulSync] = useState<Date | null>(null);
  const [isRefreshing, setIsRefreshing] = useState<boolean>(false);
  const [autoRefresh, setAutoRefresh] = useState<boolean>(true);

  const inFlightRef = useRef<boolean>(false);
  const abortControllerRef = useRef<AbortController | null>(null);
  const slaAbortRef = useRef<AbortController | null>(null);
  const hourlyAbortRef = useRef<AbortController | null>(null);
  const multiFacilityAbortRef = useRef<AbortController | null>(null);
  const bottlenecksAbortRef = useRef<AbortController | null>(null);
  const dockYardAbortRef = useRef<AbortController | null>(null);

  const metricsSeqRef = useRef<number>(0);
  const slaSeqRef = useRef<number>(0);
  const hourlySeqRef = useRef<number>(0);
  const multiFacilitySeqRef = useRef<number>(0);
  const bottlenecksSeqRef = useRef<number>(0);
  const dockYardSeqRef = useRef<number>(0);
  const putawaySeqRef = useRef<number>(0);
  const receivingSeqRef = useRef<number>(0);
  const slaClientFilterRef = useRef<string>(slaClientFilter);
  const slaFilterInitializedRef = useRef<boolean>(false);
  const currentFacilityRef = useRef<string | undefined>(activeFacility?.id);

  slaClientFilterRef.current = slaClientFilter;

  // Periodic clock ensures live-to-stale transition triggers even when auto-refresh polling is disabled
  const [clockNow, setClockNow] = useState<number>(() => Date.now());

  useEffect(() => {
    const timer = setInterval(() => {
      setClockNow(Date.now());
    }, 5000);
    return () => clearInterval(timer);
  }, []);

  useEffect(() => {
    currentFacilityRef.current = activeFacility?.id;
  }, [activeFacility?.id]);

  const normalizedUserType = user ? normalizeUserTypeStrict(user.userType) : null;
  const isClientUser = normalizedUserType === UserType.Client;

  // Backend RBAC permissions (verified Staff + SuperAdmin handled centrally in AuthContext)
  const canViewAnalytics = hasPermission('analytics:control-tower:view');
  const canViewProductivity = hasPermission('analytics:productivity:view');
  const canViewSla = hasPermission('analytics:sla:view');
  const canViewClients = isSuperAdmin || hasPermission('clients:view');
  const canViewMultiFacility = !isClientUser && hasPermission('analytics:multi-facility:view');
  const canOpenDecisions = hasAnyPermission(['analytics:decisions:labor:view', 'analytics:decisions:transportation:view']);
  // Listing queues requires inbound:view per backend controller authorization
  const canListPutawayQueue = hasPermission('inbound:view');
  const canListReceivingQueue = hasPermission('inbound:view');

  // Execution privileges for floor operators strictly require execution permission or superadmin
  const canExecutePutaway =
    hasPermission('inbound:putaway:execute');

  const canExecuteReceiving =
    hasPermission('inbound:receive');

  // Immediate facility wipe upon facility change (P-CT-03 & P757-F05) and cancel all in-flight requests
  useEffect(() => {
    abortControllerRef.current?.abort();
    slaAbortRef.current?.abort();
    hourlyAbortRef.current?.abort();
    multiFacilityAbortRef.current?.abort();
    bottlenecksAbortRef.current?.abort();
    dockYardAbortRef.current?.abort();
    metricsSeqRef.current += 1;
    slaSeqRef.current += 1;
    hourlySeqRef.current += 1;
    multiFacilitySeqRef.current += 1;
    bottlenecksSeqRef.current += 1;
    dockYardSeqRef.current += 1;
    putawaySeqRef.current += 1;
    receivingSeqRef.current += 1;
    slaClientFilterRef.current = '';

    setSummary(null);
    setOverviewMeta(null);
    setBottlenecks(null);
    setDockYard(null);
    setSlaData(null);
    setSlaClientFilter('');
    setHourlyPacing([]);
    setMultiFacility(null);
    setPutawayTasks([]);
    setReceivingSessions([]);
    setPutawayTotalCount(0);
    setReceivingTotalCount(0);
    setLastSuccessfulSync(null);
    setMetricsError(null);
    setBottlenecksError(null);
    setDockYardError(null);
    setSlaError(null);
    setHourlyError(null);
    setMultiFacilityError(null);
    setPutawayError(null);
    setReceivingError(null);
  }, [activeFacility?.id]);

  // Load client selector for SLA panel ONLY when Staff holds clients:view (P757-F05)
  useEffect(() => {
    if (isClientUser || !canViewClients || !canViewSla || !activeFacility?.id) {
      setClientOptions([]);
      return;
    }
    const ctrl = new AbortController();
    inventoryIntelligenceApi
      .getClients(ctrl.signal)
      .then((list) => {
        if (!ctrl.signal.aborted) {
          setClientOptions(list.map((c) => ({ id: c.id, accountCode: c.accountCode, companyName: c.companyName })));
        }
      })
      .catch(() => {
        if (!ctrl.signal.aborted) setClientOptions([]);
      });
    return () => ctrl.abort();
  }, [isClientUser, canViewClients, canViewSla, activeFacility?.id]);

  const fetchSla = useCallback(async (externalSignal?: AbortSignal, clientFilterOverride?: string) => {
    slaAbortRef.current?.abort();
    const seq = ++slaSeqRef.current;
    if (!canViewSla) {
      setSlaData(null);
      setLoadingSla(false);
      return;
    }
    const facId = activeFacility?.id;
    const ctrl = new AbortController();
    slaAbortRef.current = ctrl;
    const onExternalAbort = () => ctrl.abort();
    externalSignal?.addEventListener('abort', onExternalAbort, { once: true });

    setLoadingSla(true);
    setSlaError(null);
    try {
      const selectedFilter = clientFilterOverride !== undefined ? clientFilterOverride : slaClientFilterRef.current;
      const effectiveClient = isClientUser ? user?.tenantId ?? null : (selectedFilter || null);
      const res = await controlTowerApi.getSlaDashboard(facId, effectiveClient, undefined, ctrl.signal);
      if (seq !== slaSeqRef.current || ctrl.signal.aborted || currentFacilityRef.current !== facId) return;
      setSlaData(res);
    } catch (err: any) {
      if (err.name === 'AbortError' || seq !== slaSeqRef.current || ctrl.signal.aborted) return;
      if (currentFacilityRef.current !== facId) return;
      if (err.status !== 403) setSlaError(err.message || 'Failed to load SLA monitor');
    } finally {
      externalSignal?.removeEventListener('abort', onExternalAbort);
      if (seq === slaSeqRef.current && currentFacilityRef.current === facId) setLoadingSla(false);
    }
  }, [canViewSla, activeFacility?.id, isClientUser, user?.tenantId]);

  const fetchHourly = useCallback(async (externalSignal?: AbortSignal) => {
    hourlyAbortRef.current?.abort();
    const seq = ++hourlySeqRef.current;
    const facId = activeFacility?.id;
    if (!canViewProductivity || !facId) {
      setHourlyPacing([]);
      setLoadingHourly(false);
      return;
    }
    const ctrl = new AbortController();
    hourlyAbortRef.current = ctrl;
    const onExternalAbort = () => ctrl.abort();
    externalSignal?.addEventListener('abort', onExternalAbort, { once: true });

    setLoadingHourly(true);
    setHourlyError(null);
    try {
      const res = await controlTowerApi.getHourlyPacing(facId, undefined, undefined, ctrl.signal);
      if (seq !== hourlySeqRef.current || ctrl.signal.aborted || currentFacilityRef.current !== facId) return;
      setHourlyPacing(Array.isArray(res) ? res : []);
    } catch (err: any) {
      if (err.name === 'AbortError' || seq !== hourlySeqRef.current || ctrl.signal.aborted) return;
      if (currentFacilityRef.current !== facId) return;
      if (err.status !== 403) setHourlyError(err.message || 'Failed to load hourly pacing');
    } finally {
      externalSignal?.removeEventListener('abort', onExternalAbort);
      if (seq === hourlySeqRef.current && currentFacilityRef.current === facId) setLoadingHourly(false);
    }
  }, [canViewProductivity, activeFacility?.id]);

  const fetchMultiFacility = useCallback(async (externalSignal?: AbortSignal) => {
    multiFacilityAbortRef.current?.abort();
    const seq = ++multiFacilitySeqRef.current;
    if (!canViewMultiFacility) {
      setMultiFacility(null);
      setLoadingMultiFacility(false);
      return;
    }
    const ctrl = new AbortController();
    multiFacilityAbortRef.current = ctrl;
    const onExternalAbort = () => ctrl.abort();
    externalSignal?.addEventListener('abort', onExternalAbort, { once: true });

    setLoadingMultiFacility(true);
    setMultiFacilityError(null);
    try {
      const res = await controlTowerApi.getMultiFacilityComparison(undefined, ctrl.signal);
      if (seq !== multiFacilitySeqRef.current || ctrl.signal.aborted) return;
      setMultiFacility(res);
    } catch (err: any) {
      if (err.name === 'AbortError' || seq !== multiFacilitySeqRef.current || ctrl.signal.aborted) return;
      if (err.status !== 403) setMultiFacilityError(err.message || 'Failed to load multi-facility comparison');
    } finally {
      externalSignal?.removeEventListener('abort', onExternalAbort);
      if (seq === multiFacilitySeqRef.current) setLoadingMultiFacility(false);
    }
  }, [canViewMultiFacility]);

  // Independent auxiliary fetchers with facility change & monotonic request fencing (P757-F05)
  const fetchBottlenecks = useCallback(async (externalSignal?: AbortSignal) => {
    bottlenecksAbortRef.current?.abort();
    const seq = ++bottlenecksSeqRef.current;
    const facId = activeFacility?.id;
    if (!canViewAnalytics || !facId) {
      setBottlenecks(null);
      setLoadingBottlenecks(false);
      return;
    }
    const ctrl = new AbortController();
    bottlenecksAbortRef.current = ctrl;
    const onExternalAbort = () => ctrl.abort();
    externalSignal?.addEventListener('abort', onExternalAbort, { once: true });

    setLoadingBottlenecks(true);
    setBottlenecksError(null);
    try {
      const bResult = await controlTowerApi.getBottlenecks(facId, undefined, ctrl.signal);
      if (seq !== bottlenecksSeqRef.current || ctrl.signal.aborted || currentFacilityRef.current !== facId) return;
      setBottlenecks(bResult);
    } catch (err: any) {
      if (err.name === 'AbortError' || seq !== bottlenecksSeqRef.current || ctrl.signal.aborted) return;
      if (currentFacilityRef.current !== facId) return;
      setBottlenecksError(err.message || 'Failed to load bottleneck analysis');
    } finally {
      externalSignal?.removeEventListener('abort', onExternalAbort);
      if (seq === bottlenecksSeqRef.current && currentFacilityRef.current === facId) {
        setLoadingBottlenecks(false);
      }
    }
  }, [canViewAnalytics, activeFacility?.id]);

  const fetchDockYard = useCallback(async (externalSignal?: AbortSignal) => {
    dockYardAbortRef.current?.abort();
    const seq = ++dockYardSeqRef.current;
    const facId = activeFacility?.id;
    if (!canViewAnalytics || !facId) {
      setDockYard(null);
      setLoadingDockYard(false);
      return;
    }
    const ctrl = new AbortController();
    dockYardAbortRef.current = ctrl;
    const onExternalAbort = () => ctrl.abort();
    externalSignal?.addEventListener('abort', onExternalAbort, { once: true });

    setLoadingDockYard(true);
    setDockYardError(null);
    try {
      const dResult = await controlTowerApi.getDockYardStatus(facId, undefined, ctrl.signal);
      if (seq !== dockYardSeqRef.current || ctrl.signal.aborted || currentFacilityRef.current !== facId) return;
      setDockYard(dResult);
    } catch (err: any) {
      if (err.name === 'AbortError' || seq !== dockYardSeqRef.current || ctrl.signal.aborted) return;
      if (currentFacilityRef.current !== facId) return;
      setDockYardError(err.message || 'Failed to load dock and yard telemetry');
    } finally {
      externalSignal?.removeEventListener('abort', onExternalAbort);
      if (seq === dockYardSeqRef.current && currentFacilityRef.current === facId) {
        setLoadingDockYard(false);
      }
    }
  }, [canViewAnalytics, activeFacility?.id]);

  const loadData = useCallback(async (isManualRefresh = false) => {
    if (inFlightRef.current && isManualRefresh) {
      abortControllerRef.current?.abort();
    }
    inFlightRef.current = true;
    const ctrl = new AbortController();
    abortControllerRef.current = ctrl;
    const metricsSeq = ++metricsSeqRef.current;

    if (isManualRefresh) {
      setIsRefreshing(true);
    } else {
      setLoadingMetrics(true);
      setLoadingPutaway(true);
      setLoadingReceiving(true);
    }

    setMetricsError(null);
    setPutawayError(null);
    setReceivingError(null);

    const facilityId = activeFacility?.id;

    // 1. Executive Summary & Overview Metadata (Control Tower view)
    const fetchMetricsPromise = (async () => {
      if (!canViewAnalytics) {
        setMetricsRestricted(true);
        setSummary(null);
        setOverviewMeta(null);
        setLoadingMetrics(false);
        return;
      }

      setMetricsRestricted(false);
      try {
        const sumResult = await controlTowerApi.getSummary(facilityId, undefined, ctrl.signal);
        if (metricsSeq !== metricsSeqRef.current || ctrl.signal.aborted || currentFacilityRef.current !== facilityId) return;
        setSummary(sumResult);
        // Only mark lastSuccessfulSync when backend successfully responds with HTTP 200
        setLastSuccessfulSync(new Date());

        // Fetch executive overview metadata safely when available
        controlTowerApi
          .getExecutiveOverview(facilityId, undefined, ctrl.signal)
          .then((ov) => {
            if (metricsSeq === metricsSeqRef.current && !ctrl.signal.aborted && currentFacilityRef.current === facilityId && ov) {
              setOverviewMeta(ov);
            }
          })
          .catch(() => {
            // Preserve independent summary/bottlenecks state if executive overview mock or endpoint is unavailable
          });
      } catch (err: any) {
        if (err.name === 'AbortError' || metricsSeq !== metricsSeqRef.current || ctrl.signal.aborted) return;
        if (err.status === 403) {
          setMetricsRestricted(true);
        } else {
          setMetricsError(err.message || 'Failed to load control tower metrics');
        }
      } finally {
        if (metricsSeq === metricsSeqRef.current) setLoadingMetrics(false);
      }
    })();

    // 1b. Independent Auxiliary & Extended Telemetry (P-CT-04 & P757-F05: never blocked by summary failure or canViewAnalytics!)
    const fetchBottlenecksPromise = facilityId ? fetchBottlenecks(ctrl.signal) : Promise.resolve();
    const fetchDockYardPromise = facilityId ? fetchDockYard(ctrl.signal) : Promise.resolve();
    const fetchHourlyPromise = facilityId ? fetchHourly(ctrl.signal) : Promise.resolve();
    const fetchSlaPromise = fetchSla(ctrl.signal);
    const fetchMultiFacilityPromise = fetchMultiFacility(ctrl.signal);

    // 2. Putaway Staging Queue (Filtered to Active Tasks; P757-F05-R01 request-generation fencing)
    const fetchPutawayPromise = (async () => {
      const seq = ++putawaySeqRef.current;
      if (!canListPutawayQueue) {
        setPutawayRestricted(true);
        setPutawayTasks([]);
        setPutawayTotalCount(0);
        setLoadingPutaway(false);
        return;
      }

      setPutawayRestricted(false);
      try {
        const pResult = await putawayApi.getTasks(
          {
            facilityId,
            statuses: [PutawayTaskStatus.Pending, PutawayTaskStatus.Assigned, PutawayTaskStatus.InTransit],
            pageNumber: 1,
            pageSize: 5,
          },
          ctrl.signal
        );
        if (seq !== putawaySeqRef.current || ctrl.signal.aborted || currentFacilityRef.current !== facilityId) return;
        setPutawayTasks(pResult.items || []);
        setPutawayTotalCount(pResult.totalCount ?? (pResult.items?.length || 0));
      } catch (err: any) {
        if (err.name === 'AbortError' || seq !== putawaySeqRef.current || ctrl.signal.aborted || currentFacilityRef.current !== facilityId) return;
        if (err.status === 403) {
          setPutawayRestricted(true);
        } else {
          setPutawayError(err.message || 'Failed to load putaway queue');
        }
      } finally {
        if (seq === putawaySeqRef.current && !ctrl.signal.aborted && currentFacilityRef.current === facilityId) {
          setLoadingPutaway(false);
        }
      }
    })();

    // 3. Receiving Sessions Queue (Filtered to Active Sessions; P757-F05-R01 request-generation fencing)
    const fetchReceivingPromise = (async () => {
      const seq = ++receivingSeqRef.current;
      if (!canListReceivingQueue) {
        setReceivingRestricted(true);
        setReceivingSessions([]);
        setReceivingTotalCount(0);
        setLoadingReceiving(false);
        return;
      }

      setReceivingRestricted(false);
      try {
        const rResult = await receivingApi.getSessions(
          {
            facilityId,
            statuses: [ReceivingStatus.Started, ReceivingStatus.InProgress, ReceivingStatus.Flagged],
            pageNumber: 1,
            pageSize: 5,
          },
          ctrl.signal
        );
        if (seq !== receivingSeqRef.current || ctrl.signal.aborted || currentFacilityRef.current !== facilityId) return;
        setReceivingSessions(rResult.items || []);
        setReceivingTotalCount(rResult.totalCount ?? (rResult.items?.length || 0));
      } catch (err: any) {
        if (err.name === 'AbortError' || seq !== receivingSeqRef.current || ctrl.signal.aborted || currentFacilityRef.current !== facilityId) return;
        if (err.status === 403) {
          setReceivingRestricted(true);
        } else {
          setReceivingError(err.message || 'Failed to load receiving sessions');
        }
      } finally {
        if (seq === receivingSeqRef.current && !ctrl.signal.aborted && currentFacilityRef.current === facilityId) {
          setLoadingReceiving(false);
        }
      }
    })();

    await Promise.allSettled([
      fetchMetricsPromise,
      fetchBottlenecksPromise,
      fetchDockYardPromise,
      fetchHourlyPromise,
      fetchSlaPromise,
      fetchMultiFacilityPromise,
      fetchPutawayPromise,
      fetchReceivingPromise,
    ]);
    if (metricsSeq === metricsSeqRef.current) {
      setIsRefreshing(false);
      inFlightRef.current = false;
    }
  }, [activeFacility?.id, canViewAnalytics, canListPutawayQueue, canListReceivingQueue, fetchBottlenecks, fetchDockYard, fetchSla, fetchHourly, fetchMultiFacility]);

  // Refetch SLA ONLY when client filter changes after initial mount (1 SLA request, zero dashboard reload)
  useEffect(() => {
    if (!slaFilterInitializedRef.current) {
      slaFilterInitializedRef.current = true;
      return;
    }
    if (canViewSla) {
      fetchSla(undefined, slaClientFilter);
    }
  }, [slaClientFilter, canViewSla, fetchSla]);

  // Initial load & unmount cleanup
  useEffect(() => {
    loadData();
    return () => {
      abortControllerRef.current?.abort();
      slaAbortRef.current?.abort();
      hourlyAbortRef.current?.abort();
      multiFacilityAbortRef.current?.abort();
      bottlenecksAbortRef.current?.abort();
      dockYardAbortRef.current?.abort();
    };
  }, [loadData]);

  // Bounded 60s auto-refresh polling with overlap and visibility protection (P-CT-03)
  useEffect(() => {
    if (!autoRefresh) return;

    const interval = setInterval(() => {
      if (document.hidden) return;
      if (inFlightRef.current) return;
      loadData(false);
    }, 60000);

    return () => clearInterval(interval);
  }, [autoRefresh, loadData]);

  const handleRefresh = () => {
    loadData(true);
  };

  // Compute telemetry freshness status (respects lastSuccessfulSync age & backend snapshot asOfUtc age)
  const FRESHNESS_THRESHOLD_MS = 120000; // 2 minutes sync age
  const BACKEND_SNAPSHOT_STALE_MS = 300000; // 5 minutes backend snapshot age

  const isSyncExpired = !lastSuccessfulSync || (clockNow - lastSuccessfulSync.getTime() > FRESHNESS_THRESHOLD_MS);
  const overviewFreshnessRaw = overviewMeta?.freshnessMetadata?.freshnessStatus;
  const overviewFreshnessStr = typeof overviewFreshnessRaw === 'string' ? overviewFreshnessRaw.toLowerCase() : '';
  const isOverviewUnavailable =
    overviewFreshnessStr === 'unavailable' ||
    overviewFreshnessRaw === 5 ||
    overviewMeta?.freshnessMetadata?.hasProjectionEvidence === false;
  const isOverviewPartial =
    !isOverviewUnavailable &&
    (overviewMeta?.freshnessMetadata?.projectionEvidenceStatus === 'PartialProjectionSnapshots' ||
      overviewMeta?.freshnessMetadata?.hasCompleteProjectionCoverage === false);
  const isOverviewFreshnessStale =
    overviewFreshnessStr === 'stale' || overviewFreshnessRaw === 4;
  const isBackendSnapshotStale =
    isOverviewFreshnessStale ||
    (summary?.asOfUtc
      ? (clockNow - new Date(summary.asOfUtc).getTime() > BACKEND_SNAPSHOT_STALE_MS)
      : false);

  let telemetryStatus: TelemetryFreshnessStatus = 'live';
  if (metricsRestricted) {
    telemetryStatus = 'restricted';
  } else if (isRefreshing) {
    telemetryStatus = 'refreshing';
  } else if (metricsError) {
    telemetryStatus = 'error';
  } else if (isOverviewUnavailable) {
    telemetryStatus = 'unavailable';
  } else if (isSyncExpired || isBackendSnapshotStale) {
    telemetryStatus = 'stale';
  } else if (isOverviewPartial) {
    telemetryStatus = 'partial';
  } else {
    telemetryStatus = 'live';
  }

  return (
    <div className="control-tower" data-testid="control-tower-dashboard">
      {/* 1. Header & Live Clock / Freshness Context (P-CT-03) */}
      <ControlTowerHeader
        user={user}
        activeFacility={activeFacility}
        onRefresh={handleRefresh}
        isRefreshing={isRefreshing}
        lastSuccessfulSync={lastSuccessfulSync}
        backendAsOfUtc={summary?.asOfUtc || null}
        telemetryStatus={telemetryStatus}
        autoRefresh={autoRefresh}
        onToggleAutoRefresh={() => setAutoRefresh((prev) => !prev)}
      />

      {/* 2. Executive & Floor Throughput KPIs */}
      <KpiMetricsGrid
        summary={summary}
        isLoading={loadingMetrics}
        isRestricted={metricsRestricted}
        error={metricsError}
        telemetryStatus={telemetryStatus}
        hourlyPacing={hourlyPacing}
        facilityTimezone={activeFacility?.timezone}
        onRetry={handleRefresh}
      />

      {/* 3. Operational Flow & Bottleneck Diagnostics (P-CT-04 Independent Loading & Errors) */}
      <BottlenecksCard
        bottlenecks={bottlenecks}
        loadingBottlenecks={loadingBottlenecks}
        bottlenecksError={bottlenecksError}
        dockYard={dockYard}
        loadingDockYard={loadingDockYard}
        dockYardError={dockYardError}
        isRestricted={metricsRestricted}
        onRetryBottlenecks={() => fetchBottlenecks()}
        onRetryDockYard={() => fetchDockYard()}
      />

      {/* 3b. Phase 7.5.7 Extended Telemetry: Decision Link, SLA Monitor, Hourly Pacing, Multi-Facility */}
      <ControlTowerTelemetryPanels
        facilityId={activeFacility?.id}
        facilityTimezone={overviewMeta?.freshnessMetadata?.facilityTimezone || summary?.facilityTimezone || activeFacility?.timezone}
        canViewSla={canViewSla}
        slaData={slaData}
        loadingSla={loadingSla}
        slaError={slaError}
        onRetrySla={() => fetchSla()}
        canViewProductivity={canViewProductivity}
        hourlyPacing={hourlyPacing}
        loadingHourly={loadingHourly}
        hourlyError={hourlyError}
        onRetryHourly={() => fetchHourly()}
        canViewMultiFacility={canViewMultiFacility}
        multiFacility={multiFacility}
        loadingMultiFacility={loadingMultiFacility}
        multiFacilityError={multiFacilityError}
        onRetryMultiFacility={() => fetchMultiFacility()}
        selectedClientId={slaClientFilter}
        clientOptions={clientOptions}
        isClientUser={isClientUser}
        onClientChange={setSlaClientFilter}
        canOpenDecisions={canOpenDecisions}
      />

      {/* 4. Active Floor Execution Queues (P-CT-01 & P-CT-02) */}
      <WorkQueuesSection
        putawayTasks={putawayTasks}
        putawayTotalCount={putawayTotalCount}
        loadingPutaway={loadingPutaway}
        putawayRestricted={putawayRestricted}
        putawayError={putawayError}
        canExecutePutaway={canExecutePutaway}
        receivingSessions={receivingSessions}
        receivingTotalCount={receivingTotalCount}
        loadingReceiving={loadingReceiving}
        receivingRestricted={receivingRestricted}
        receivingError={receivingError}
        canExecuteReceiving={canExecuteReceiving}
      />

      {/* 5. Enterprise Navigation Launchpad */}
      <LaunchpadGrid />
    </div>
  );
};
