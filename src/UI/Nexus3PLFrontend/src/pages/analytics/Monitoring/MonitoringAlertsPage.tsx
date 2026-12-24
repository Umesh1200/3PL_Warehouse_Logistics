import React, { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { useAuth } from '../../../context/AuthContext';
import { useFacility } from '../../../context/FacilityContext';
import { PermissionGuard } from '../../../components/auth/PermissionGuard';
import { AppIcon } from '../../../components/common/AppIcon';
import { Modal } from '../../../components/common/Modal';
import { StatusBadge } from '../../../components/common/StatusBadge';
import {
  AnalyticsEmptyState,
  AnalyticsErrorState,
  AnalyticsFilterBar,
  AnalyticsKpiCard,
  AnalyticsLoadingState,
  AnalyticsMethodologyNotice,
  FreshnessBadge,
  HorizontalBarChart,
} from '../../../components/analytics';

interface ClientOption {
  id: string;
  accountCode: string;
  companyName: string;
}
import { apiClient } from '../../../services/apiClient';
import { monitoringAnalyticsApi } from '../../../services/monitoringAnalyticsApi';
import { UserType, normalizeUserTypeStrict } from '../../../types/auth';
import {
  ALERT_STATUS_MAP,
  COMPARISON_MAP,
  METRIC_MAP,
  MONITORING_METRIC_OPTIONS,
  MonitoringAlertDetailDto,
  MonitoringAlertDto,
  MonitoringAlertPageDto,
  MonitoringEvaluationRunPageDto,
  MonitoringOverviewDto,
  MonitoringRuleDto,
  MonitoringRuleRequestDto,
  MonitoringScopeEvaluationResultDto,
  SEVERITY_MAP,
  normalizeEnumLabel,
} from '../../../types/monitoringAnalytics';
import '../../../styles/analytics.css';

type TabKey = 'overview' | 'alerts' | 'rules' | 'evaluations';

function formatFacilityTimestamp(utcIso?: string | null, tz?: string | null): string {
  if (!utcIso) return '—';
  const d = new Date(utcIso);
  if (Number.isNaN(d.getTime())) return utcIso;
  try {
    if (tz) {
      return new Intl.DateTimeFormat('en-US', {
        timeZone: tz,
        year: 'numeric',
        month: 'short',
        day: '2-digit',
        hour: '2-digit',
        minute: '2-digit',
        hour12: false,
      }).format(d) + ` (${tz})`;
    }
  } catch {
    // Fallback to UTC ISO if timezone is unavailable in browser Intl
  }
  return d.toISOString().replace('T', ' ').slice(0, 19) + ' UTC';
}

function severityVariant(sev: string): 'danger' | 'warning' | 'info' | 'secondary' {
  switch (sev) {
    case 'Critical':
      return 'danger';
    case 'High':
      return 'warning';
    case 'Medium':
      return 'info';
    default:
      return 'secondary';
  }
}

function statusVariant(st: string): 'danger' | 'warning' | 'success' | 'secondary' {
  switch (st) {
    case 'Active':
      return 'danger';
    case 'Acknowledged':
      return 'warning';
    case 'Resolved':
      return 'success';
    default:
      return 'secondary';
  }
}

function outcomeVariant(outcome: string): 'success' | 'warning' | 'danger' | 'info' | 'secondary' {
  switch (outcome) {
    case 'EvaluatedNoAlerts':
    case 'Succeeded':
    case 'Completed':
      return 'success';
    case 'EvaluatedAlertsActive':
    case 'PartiallyEvaluatedAlertsActive':
    case 'PartiallyEvaluatedNoAlerts':
    case 'PartiallyEvaluated':
    case 'CompletedWithFailures':
      return 'warning';
    case 'Failed':
    case 'EvaluationFailed':
      return 'danger';
    case 'InsufficientEvidence':
    case 'StaleEvidenceOnly':
    case 'StaleEvaluation':
      return 'info';
    default:
      return 'secondary';
  }
}

function evaluationStateBanner(state: string): { tone: 'info' | 'warning' | 'danger'; title: string; body: string } {
  switch (state) {
    case 'NoApplicableRules':
      return {
        tone: 'info',
        title: 'No Applicable Active Monitoring Rules',
        body: 'Zero active alerts are reported because no enabled monitoring rules apply to this scope. Create and evaluate a monitoring rule to begin oversight.',
      };
    case 'NotEvaluated':
      return {
        tone: 'warning',
        title: 'Monitoring Not Yet Evaluated',
        body: 'Enabled rules exist for this scope, but none have completed an evaluation yet. Do not interpret zero active alerts as a verified clear state.',
      };
    case 'InsufficientEvidence':
      return {
        tone: 'warning',
        title: 'Insufficient Authoritative Source Evidence',
        body: 'Recent rule evaluations found missing sources, unknown SLA outcomes, unscheduled workforce records, incomplete profitability evidence, or unapproved FX rates. Missing evidence never triggers false breaches or clears existing alerts.',
      };
    case 'EvaluationFailed':
      return {
        tone: 'danger',
        title: 'Rule Evaluation Failed',
        body: 'All applicable rule evaluations failed. Previously valid active alerts and last successful evaluation timestamps remain preserved untouched.',
      };
    case 'PartialEvaluationFailure':
      return {
        tone: 'danger',
        title: 'Partial Rule Evaluation Failure',
        body: 'Some applicable rules succeeded while others failed. Previously valid active alerts remain preserved until failed rules recover.',
      };
    case 'PartiallyEvaluated':
      return {
        tone: 'warning',
        title: 'Partially Evaluated Scope',
        body: 'Some applicable rules or monitored resources remain unevaluated or lack authoritative evidence. Do not interpret missing observations as verified clear status.',
      };
    case 'StaleEvaluation':
      return {
        tone: 'warning',
        title: 'Stale Monitoring Evaluation',
        body: 'One or more applicable rules observed only stale analytical projections or have not succeeded within the freshness window. Stale evidence never creates, reopens, or auto-resolves alerts.',
      };
    case 'EvaluatedNoAlerts':
      return {
        tone: 'info',
        title: 'Evaluated — No Active Threshold Breaches Detected',
        body: 'Applicable monitoring rules completed evaluation against authoritative source evidence with no currently active breaches.',
      };
    default:
      return {
        tone: 'warning',
        title: 'Active Threshold Breaches Require Review',
        body: 'Monitoring rules have detected active or acknowledged threshold breaches in this scope. All monitoring alerts are advisory and do not mutate stock, billing, or financial source ledgers.',
      };
  }
}

export const MonitoringAlertsPage: React.FC = () => {
  const { user, hasPermission } = useAuth();
  const { activeFacility } = useFacility();
  const normalizedUserType = normalizeUserTypeStrict(user?.userType);
  const isDriver = normalizedUserType === UserType.Driver;
  const isClient = normalizedUserType === UserType.Client;
  const isSuperAdmin = Boolean(user?.roles?.includes('SuperAdmin'));

  const canManageRules = isSuperAdmin || hasPermission('analytics:monitoring:manage');
  const canManageAlerts =
    isSuperAdmin ||
    hasPermission('analytics:monitoring:alerts:manage') ||
    hasPermission('analytics:monitoring:manage');
  const canEvaluate =
    isSuperAdmin ||
    hasPermission('analytics:monitoring:evaluate') ||
    hasPermission('analytics:monitoring:manage');

  const facilityId = activeFacility?.id ?? null;
  const [clients, setClients] = useState<ClientOption[]>([]);
  const [selectedClientId, setSelectedClientId] = useState<string>('');
  const [observationWindow, setObservationWindow] = useState<'Days30' | 'Days90' | 'Days180' | 'Days365'>('Days30');
  const [activeTab, setActiveTab] = useState<TabKey>('overview');
  const [refreshTick, setRefreshTick] = useState(0);

  const windowDays =
    observationWindow === 'Days365' ? 365 : observationWindow === 'Days180' ? 180 : observationWindow === 'Days90' ? 90 : 30;
  const effectiveClientId = isClient ? user?.tenantId ?? null : selectedClientId || null;
  const scopeKey = `${facilityId ?? 'all'}:${effectiveClientId ?? 'all'}:${windowDays}`;

  // Tab states
  const [overview, setOverview] = useState<MonitoringOverviewDto | null>(null);
  const [overviewLoading, setOverviewLoading] = useState(false);
  const [overviewError, setOverviewError] = useState<string | null>(null);

  const [alertsPage, setAlertsPage] = useState<MonitoringAlertPageDto | null>(null);
  const [alertsLoading, setAlertsLoading] = useState(false);
  const [alertsError, setAlertsError] = useState<string | null>(null);
  const [statusFilter, setStatusFilter] = useState<string>('');
  const [severityFilter, setSeverityFilter] = useState<string>('');
  const [categoryFilter, setCategoryFilter] = useState<string>('');
  const [alertsPageNum, setAlertsPageNum] = useState(1);

  const [rules, setRules] = useState<MonitoringRuleDto[]>([]);
  const [rulesLoading, setRulesLoading] = useState(false);
  const [rulesError, setRulesError] = useState<string | null>(null);

  const [evalPage, setEvalPage] = useState<MonitoringEvaluationRunPageDto | null>(null);
  const [evalLoading, setEvalLoading] = useState(false);
  const [evalError, setEvalError] = useState<string | null>(null);
  const [outcomeFilter, setOutcomeFilter] = useState<string>('');
  const [evalPageNum, setEvalPageNum] = useState(1);

  // Scope evaluation feedback
  const [evaluatingScope, setEvaluatingScope] = useState(false);
  const [scopeEvalBanner, setScopeEvalBanner] = useState<MonitoringScopeEvaluationResultDto | null>(null);
  const [actionBanner, setActionBanner] = useState<{ tone: 'info' | 'warning' | 'danger'; message: string } | null>(null);

  // Alert detail modal state
  const [detailModalOpen, setDetailModalOpen] = useState(false);
  const [alertDetail, setAlertDetail] = useState<MonitoringAlertDetailDto | null>(null);
  const [detailLoading, setDetailLoading] = useState(false);
  const [detailError, setDetailError] = useState<string | null>(null);
  const [lifecycleNote, setLifecycleNote] = useState('');
  const [lifecycleSubmitting, setLifecycleSubmitting] = useState(false);
  const [lifecycleError, setLifecycleError] = useState<string | null>(null);

  // Rule create/edit modal state
  const [ruleModalOpen, setRuleModalOpen] = useState(false);
  const [editingRule, setEditingRule] = useState<MonitoringRuleDto | null>(null);
  const [ruleFormName, setRuleFormName] = useState('');
  const [ruleFormClientId, setRuleFormClientId] = useState('');
  const [ruleFormMetric, setRuleFormMetric] = useState('StockAvailable');
  const [ruleFormComparison, setRuleFormComparison] = useState('LessThan');
  const [ruleFormThreshold, setRuleFormThreshold] = useState('10');
  const [ruleFormSeverity, setRuleFormSeverity] = useState('High');
  const [ruleFormCurrency, setRuleFormCurrency] = useState('');
  const [ruleFormWindowDays, setRuleFormWindowDays] = useState('30');
  const [ruleFormCooldown, setRuleFormCooldown] = useState('0');
  const [ruleFormEffFrom, setRuleFormEffFrom] = useState('');
  const [ruleFormEffTo, setRuleFormEffTo] = useState('');
  const [ruleFormEnabled, setRuleFormEnabled] = useState(true);
  const [ruleSubmitting, setRuleSubmitting] = useState(false);
  const [ruleFormError, setRuleFormError] = useState<string | null>(null);

  // Monotonic request sequence refs for strict scope-switch fencing
  const overviewSeqRef = useRef(0);
  const alertsSeqRef = useRef(0);
  const rulesSeqRef = useRef(0);
  const evalsSeqRef = useRef(0);
  const detailSeqRef = useRef(0);
  const mutationScopeRef = useRef(scopeKey);
  mutationScopeRef.current = scopeKey;

  // Load authorized clients for Staff dropdown
  useEffect(() => {
    if (isDriver || isClient) return;
    const ctrl = new AbortController();
    apiClient<{ items?: Array<{ id: string; companyName: string; accountCode?: string }> } | Array<{ id: string; companyName: string; accountCode?: string }>>(
      '/api/v1/clients?pageSize=200',
      { signal: ctrl.signal }
    )
      .then((res) => {
        if (ctrl.signal.aborted) return;
        const list = Array.isArray(res) ? res : res?.items ?? [];
        setClients(list.map((c) => ({ id: c.id, companyName: c.companyName, accountCode: c.accountCode || '' })));
      })
      .catch(() => {
        // Non-blocking: client dropdown remains optional
      });
    return () => ctrl.abort();
  }, [isDriver, isClient, facilityId]);

  // Reset all scoped state immediately on facility or client or window switch
  useEffect(() => {
    setOverview(null);
    setOverviewError(null);
    setAlertsPage(null);
    setAlertsError(null);
    setRules([]);
    setRulesError(null);
    setEvalPage(null);
    setEvalError(null);
    setStatusFilter('');
    setSeverityFilter('');
    setCategoryFilter('');
    setOutcomeFilter('');
    setAlertsPageNum(1);
    setEvalPageNum(1);
    setScopeEvalBanner(null);
    setActionBanner(null);
    setDetailModalOpen(false);
    setAlertDetail(null);
    setDetailError(null);
    setLifecycleNote('');
    setLifecycleError(null);
    setRuleModalOpen(false);
    setEditingRule(null);
    setRuleFormError(null);
  }, [scopeKey]);

  // Reset selectedClientId when activeFacility changes
  useEffect(() => {
    setSelectedClientId('');
  }, [facilityId]);

  // Fetch Overview
  useEffect(() => {
    if (isDriver || activeTab !== 'overview') return;
    const ctrl = new AbortController();
    const seq = ++overviewSeqRef.current;
    setOverviewLoading(true);
    setOverviewError(null);
    monitoringAnalyticsApi
      .getOverview({ facilityId, clientId: effectiveClientId, windowDays }, ctrl.signal)
      .then((data) => {
        if (ctrl.signal.aborted || seq !== overviewSeqRef.current) return;
        setOverview(data);
        setOverviewLoading(false);
      })
      .catch((err) => {
        if (ctrl.signal.aborted || seq !== overviewSeqRef.current) return;
        if (err instanceof DOMException && err.name === 'AbortError') return;
        setOverviewError(err?.message || 'Failed to load monitoring overview.');
        setOverviewLoading(false);
      });
    return () => ctrl.abort();
  }, [isDriver, activeTab, facilityId, effectiveClientId, windowDays, refreshTick]);

  // Fetch Alerts
  useEffect(() => {
    if (isDriver || activeTab !== 'alerts') return;
    const ctrl = new AbortController();
    const seq = ++alertsSeqRef.current;
    setAlertsLoading(true);
    setAlertsError(null);
    monitoringAnalyticsApi
      .getAlerts(
        {
          facilityId,
          clientId: effectiveClientId,
          status: statusFilter || undefined,
          severity: severityFilter || undefined,
          category: categoryFilter || undefined,
          page: alertsPageNum,
          size: 20,
        },
        ctrl.signal
      )
      .then((data) => {
        if (ctrl.signal.aborted || seq !== alertsSeqRef.current) return;
        setAlertsPage(data);
        setAlertsLoading(false);
      })
      .catch((err) => {
        if (ctrl.signal.aborted || seq !== alertsSeqRef.current) return;
        if (err instanceof DOMException && err.name === 'AbortError') return;
        setAlertsError(err?.message || 'Failed to load monitoring alerts.');
        setAlertsLoading(false);
      });
    return () => ctrl.abort();
  }, [isDriver, activeTab, facilityId, effectiveClientId, statusFilter, severityFilter, categoryFilter, alertsPageNum, refreshTick]);

  // Fetch Rules
  useEffect(() => {
    if (isDriver || activeTab !== 'rules') return;
    const ctrl = new AbortController();
    const seq = ++rulesSeqRef.current;
    setRulesLoading(true);
    setRulesError(null);
    monitoringAnalyticsApi
      .getRules({ facilityId, clientId: effectiveClientId }, ctrl.signal)
      .then((data) => {
        if (ctrl.signal.aborted || seq !== rulesSeqRef.current) return;
        setRules(data);
        setRulesLoading(false);
      })
      .catch((err) => {
        if (ctrl.signal.aborted || seq !== rulesSeqRef.current) return;
        if (err instanceof DOMException && err.name === 'AbortError') return;
        setRulesError(err?.message || 'Failed to load monitoring rules.');
        setRulesLoading(false);
      });
    return () => ctrl.abort();
  }, [isDriver, activeTab, facilityId, effectiveClientId, refreshTick]);

  // Fetch Evaluations
  useEffect(() => {
    if (isDriver || activeTab !== 'evaluations') return;
    const ctrl = new AbortController();
    const seq = ++evalsSeqRef.current;
    setEvalLoading(true);
    setEvalError(null);
    monitoringAnalyticsApi
      .getEvaluations(
        {
          facilityId,
          clientId: effectiveClientId,
          outcome: outcomeFilter || undefined,
          page: evalPageNum,
          size: 20,
        },
        ctrl.signal
      )
      .then((data) => {
        if (ctrl.signal.aborted || seq !== evalsSeqRef.current) return;
        setEvalPage(data);
        setEvalLoading(false);
      })
      .catch((err) => {
        if (ctrl.signal.aborted || seq !== evalsSeqRef.current) return;
        if (err instanceof DOMException && err.name === 'AbortError') return;
        setEvalError(err?.message || 'Failed to load evaluation history.');
        setEvalLoading(false);
      });
    return () => ctrl.abort();
  }, [isDriver, activeTab, facilityId, effectiveClientId, outcomeFilter, evalPageNum, refreshTick]);

  const triggerRefresh = useCallback(() => setRefreshTick((t) => t + 1), []);

  const handleEvaluateScope = async () => {
    if (!canEvaluate) return;
    const capturedScope = scopeKey;
    setEvaluatingScope(true);
    setActionBanner(null);
    try {
      const res = await monitoringAnalyticsApi.evaluateScope({ facilityId, clientId: effectiveClientId });
      if (mutationScopeRef.current !== capturedScope) return;
      setScopeEvalBanner(res);
      triggerRefresh();
    } catch (err: unknown) {
      if (mutationScopeRef.current !== capturedScope) return;
      setActionBanner({ tone: 'danger', message: (err as Error)?.message || 'Manual scope evaluation failed.' });
    } finally {
      if (mutationScopeRef.current === capturedScope) setEvaluatingScope(false);
    }
  };

  const openAlertDetail = async (alertId: string) => {
    const seq = ++detailSeqRef.current;
    setDetailModalOpen(true);
    setAlertDetail(null);
    setDetailError(null);
    setLifecycleNote('');
    setLifecycleError(null);
    setDetailLoading(true);
    try {
      const detail = await monitoringAnalyticsApi.getAlertDetail(alertId);
      if (seq !== detailSeqRef.current) return;
      setAlertDetail(detail);
    } catch (err: unknown) {
      if (seq !== detailSeqRef.current) return;
      setDetailError((err as Error)?.message || 'Failed to load alert detail.');
    } finally {
      if (seq === detailSeqRef.current) setDetailLoading(false);
    }
  };

  const handleAlertLifecycle = async (action: 'acknowledge' | 'resolve' | 'reopen' | 'dismiss') => {
    if (!alertDetail) return;
    const capturedScope = scopeKey;
    setLifecycleSubmitting(true);
    setLifecycleError(null);
    try {
      const id = alertDetail.alert.id;
      if (action === 'acknowledge') await monitoringAnalyticsApi.acknowledgeAlert(id, lifecycleNote);
      else if (action === 'resolve') await monitoringAnalyticsApi.resolveAlert(id, lifecycleNote);
      else if (action === 'reopen') await monitoringAnalyticsApi.reopenAlert(id, lifecycleNote);
      else if (action === 'dismiss') await monitoringAnalyticsApi.dismissAlert(id, lifecycleNote);

      if (mutationScopeRef.current !== capturedScope) return;
      const refreshed = await monitoringAnalyticsApi.getAlertDetail(id);
      if (mutationScopeRef.current !== capturedScope) return;
      setAlertDetail(refreshed);
      setLifecycleNote('');
      triggerRefresh();
    } catch (err: unknown) {
      if (mutationScopeRef.current !== capturedScope) return;
      setLifecycleError((err as Error)?.message || `Failed to ${action} alert.`);
    } finally {
      if (mutationScopeRef.current === capturedScope) setLifecycleSubmitting(false);
    }
  };

  const allowedMetricOptions = useMemo(() => {
    return MONITORING_METRIC_OPTIONS.filter((opt) => {
      if (isSuperAdmin) return true;
      if (isClient && opt.staffOnly) return false;
      if (opt.requiredDomainPermission && !hasPermission(opt.requiredDomainPermission)) return false;
      return true;
    });
  }, [isSuperAdmin, isClient, hasPermission]);

  const selectedMetricMeta = useMemo(
    () => MONITORING_METRIC_OPTIONS.find((m) => m.value === ruleFormMetric) ?? MONITORING_METRIC_OPTIONS[0],
    [ruleFormMetric]
  );

  const openCreateRuleModal = () => {
    setEditingRule(null);
    setRuleFormName('');
    setRuleFormClientId(effectiveClientId || clients[0]?.id || '');
    const defaultMetric = allowedMetricOptions[0]?.value ?? 'StockAvailable';
    setRuleFormMetric(defaultMetric);
    setRuleFormComparison('GreaterThan');
    setRuleFormThreshold('10');
    setRuleFormSeverity('High');
    setRuleFormCurrency('');
    setRuleFormWindowDays('30');
    setRuleFormCooldown('0');
    setRuleFormEffFrom('');
    setRuleFormEffTo('');
    setRuleFormEnabled(true);
    setRuleFormError(null);
    setRuleModalOpen(true);
  };

  const openEditRuleModal = (rule: MonitoringRuleDto) => {
    setEditingRule(rule);
    setRuleFormName(rule.name);
    setRuleFormClientId(rule.clientId);
    setRuleFormMetric(normalizeEnumLabel(rule.metric, METRIC_MAP));
    setRuleFormComparison(normalizeEnumLabel(rule.comparison, COMPARISON_MAP));
    setRuleFormThreshold(String(rule.threshold));
    setRuleFormSeverity(normalizeEnumLabel(rule.severity, SEVERITY_MAP));
    setRuleFormCurrency(rule.thresholdCurrencyCode ?? '');
    setRuleFormWindowDays(String(rule.evaluationWindowDays || 30));
    setRuleFormCooldown(String(rule.cooldownMinutes || 0));
    setRuleFormEffFrom(rule.effectiveFromUtc ? rule.effectiveFromUtc.slice(0, 10) : '');
    setRuleFormEffTo(rule.effectiveToUtc ? rule.effectiveToUtc.slice(0, 10) : '');
    setRuleFormEnabled(rule.enabled);
    setRuleFormError(null);
    setRuleModalOpen(true);
  };

  const handleSaveRule = async (e: React.FormEvent) => {
    e.preventDefault();
    const capturedScope = scopeKey;
    const targetFacId = editingRule?.facilityId ?? facilityId;
    if (!targetFacId || !ruleFormClientId) {
      setRuleFormError('Both active facility and client are required.');
      return;
    }
    const parsedThreshold = Number(ruleFormThreshold);
    if (Number.isNaN(parsedThreshold)) {
      setRuleFormError('Threshold must be a valid number.');
      return;
    }

    const payload: MonitoringRuleRequestDto = {
      clientId: ruleFormClientId,
      facilityId: targetFacId,
      name: ruleFormName.trim(),
      metric: ruleFormMetric,
      comparison: ruleFormComparison,
      threshold: parsedThreshold,
      severity: ruleFormSeverity,
      enabled: ruleFormEnabled,
      thresholdUnit: selectedMetricMeta.unit,
      thresholdCurrencyCode:
        selectedMetricMeta.requiresCurrency || (selectedMetricMeta.allowsOptionalCurrency && ruleFormCurrency.trim())
          ? ruleFormCurrency.trim().toUpperCase()
          : null,
      effectiveFromUtc: ruleFormEffFrom ? `${ruleFormEffFrom}T00:00:00Z` : null,
      effectiveToUtc: ruleFormEffTo ? `${ruleFormEffTo}T23:59:59Z` : null,
      evaluationWindowDays: Number(ruleFormWindowDays) || 30,
      cooldownMinutes: Number(ruleFormCooldown) || 0,
    };

    setRuleSubmitting(true);
    setRuleFormError(null);
    try {
      if (editingRule) {
        await monitoringAnalyticsApi.updateRule(editingRule.id, payload);
      } else {
        await monitoringAnalyticsApi.createRule(payload);
      }
      if (mutationScopeRef.current !== capturedScope) return;
      setRuleModalOpen(false);
      setActionBanner({
        tone: 'info',
        message: editingRule
          ? `Updated rule "${payload.name}" (rule version incremented; historical alert snapshots preserved).`
          : `Created monitoring rule "${payload.name}".`,
      });
      triggerRefresh();
    } catch (err: unknown) {
      if (mutationScopeRef.current !== capturedScope) return;
      setRuleFormError((err as Error)?.message || 'Failed to save monitoring rule.');
    } finally {
      if (mutationScopeRef.current === capturedScope) setRuleSubmitting(false);
    }
  };

  const handleToggleRule = async (rule: MonitoringRuleDto) => {
    const capturedScope = scopeKey;
    try {
      await monitoringAnalyticsApi.setRuleEnabled(rule.id, !rule.enabled);
      if (mutationScopeRef.current !== capturedScope) return;
      triggerRefresh();
    } catch (err: unknown) {
      if (mutationScopeRef.current !== capturedScope) return;
      setActionBanner({ tone: 'danger', message: (err as Error)?.message || 'Failed to toggle rule status.' });
    }
  };

  const handleEvaluateSingleRule = async (rule: MonitoringRuleDto) => {
    const capturedScope = scopeKey;
    try {
      const res = await monitoringAnalyticsApi.evaluateRule(rule.id);
      if (mutationScopeRef.current !== capturedScope) return;
      setActionBanner({
        tone: res.outcome === 'Failed' ? 'danger' : (res.outcome === 'InsufficientEvidence' || res.outcome === 'StaleEvidenceOnly') ? 'warning' : 'info',
        message: `Evaluated "${rule.name}" (v${res.ruleVersion}): ${res.outcome} — ${res.observations} observations, ${res.breaches} breaches (${res.created} created, ${res.updated} updated, ${res.reopened} reopened, ${res.deduplicated} deduplicated).`,
      });
      triggerRefresh();
    } catch (err: unknown) {
      if (mutationScopeRef.current !== capturedScope) return;
      setActionBanner({ tone: 'danger', message: (err as Error)?.message || 'Rule evaluation failed.' });
    }
  };

  // Explicit Driver denial before any API call
  if (isDriver) {
    return (
      <div className="analytics-page" data-testid="monitoring-role-denied">
        <div className="analytics-notice danger" role="alert">
          <AppIcon name="ShieldCheck" size="sm" />
          <div>
            <strong>Access Denied:</strong> Driver accounts are not permitted to access operational monitoring and alert administration.
          </div>
        </div>
      </div>
    );
  }

  const activeTz = overview?.facilityTimezone ?? activeFacility?.timezone ?? null;

  return (
    <PermissionGuard
      requiredPermissions={['analytics:monitoring:view']}
      fallback={
        <div className="analytics-page" data-testid="monitoring-permission-denied">
          <div className="analytics-notice danger" role="alert">
            <AppIcon name="ShieldCheck" size="sm" />
            <div>
              <strong>Permission Required:</strong> Viewing Operational Monitoring &amp; Alerts requires <code>analytics:monitoring:view</code>.
            </div>
          </div>
        </div>
      }
    >
      <div className="analytics-page" data-testid="monitoring-alerts-page">
        <div className="analytics-header-row">
          <div>
            <h2 style={{ margin: 0, fontSize: '1.25rem' }}>Operational Monitoring &amp; Alerts</h2>
            <p style={{ margin: '4px 0 0', color: 'var(--text-muted)', fontSize: '0.85rem' }}>
              Authoritative multi-domain threshold evaluation, versioned rules, immutable alert snapshots, and audit-logged lifecycle triage.
            </p>
          </div>
          {overview && (
            <FreshnessBadge
              calculatedAtUtc={overview.lastSuccessfulEvaluationUtc ?? overview.evaluatedAtUtc}
              isStale={overview.isStale || overview.evaluationState === 'NotEvaluated'}
              facilityTimezone={overview.facilityTimezone ?? undefined}
              facilityLocalDate={overview.facilityLocalDate ?? undefined}
              countryCode={overview.countryCode ?? undefined}
              reason={overview.staleReason ?? undefined}
            />
          )}
        </div>

        <AnalyticsFilterBar
          facilityCode={activeFacility?.facilityCode ?? overview?.facilityCode ?? 'ALL'}
          facilityName={activeFacility?.name ?? overview?.facilityName ?? 'All Authorized Facilities'}
          facilityTimezone={activeTz ?? undefined}
          facilityLocalDate={overview?.facilityLocalDate ?? undefined}
          countryCode={overview?.countryCode ?? undefined}
          isClientUser={isClient}
          clientLabel={user?.email ?? 'Client Scope'}
          clients={clients}
          selectedClientId={selectedClientId}
          onClientChange={(id) => setSelectedClientId(id)}
          asOfDate={overview?.facilityLocalDate ?? new Date().toISOString().slice(0, 10)}
          showDateFilter={false}
          observationWindow={observationWindow}
          onObservationWindowChange={setObservationWindow}
          showWindowFilter={true}
          onRefresh={triggerRefresh}
          isRefreshing={overviewLoading || alertsLoading || rulesLoading || evalLoading}
          extraActions={
            canEvaluate ? (
              <button
                type="button"
                className="btn btn-primary"
                onClick={handleEvaluateScope}
                disabled={evaluatingScope}
                data-testid="monitoring-evaluate-scope-btn"
              >
                <AppIcon name="Activity" size="xs" /> {evaluatingScope ? 'Evaluating...' : 'Evaluate Scope Rules'}
              </button>
            ) : undefined
          }
        />

        {actionBanner && (
          <div className={`analytics-notice ${actionBanner.tone}`} role="status" data-testid="monitoring-action-banner">
            <AppIcon name="Info" size="sm" />
            <span>{actionBanner.message}</span>
          </div>
        )}

        {scopeEvalBanner && (
          <div className="analytics-notice info" role="status" data-testid="monitoring-scope-eval-summary">
            <AppIcon name="CheckCircle2" size="sm" />
            <div>
              <strong>Scope Evaluation ({scopeEvalBanner.outcome}):</strong> {scopeEvalBanner.applicableRulesCount} applicable rules —{' '}
              {scopeEvalBanner.succeededRulesCount} succeeded, {scopeEvalBanner.insufficientEvidenceRulesCount} insufficient evidence,{' '}
              {scopeEvalBanner.failedRulesCount} failed; alerts: {scopeEvalBanner.alertsCreatedCount} created,{' '}
              {scopeEvalBanner.alertsUpdatedCount} updated, {scopeEvalBanner.alertsReopenedCount} reopened,{' '}
              {scopeEvalBanner.deduplicatedCount} deduplicated.
            </div>
          </div>
        )}

        {/* Integrated 4-Tab Bar */}
        <div className="analytics-tabs" role="tablist" aria-label="Monitoring and Alerts Sections">
          <button
            type="button"
            role="tab"
            aria-selected={activeTab === 'overview'}
            className={`analytics-tab-btn ${activeTab === 'overview' ? 'active' : ''}`}
            onClick={() => setActiveTab('overview')}
            data-testid="monitoring-tab-overview"
          >
            Monitoring Overview
          </button>
          <button
            type="button"
            role="tab"
            aria-selected={activeTab === 'alerts'}
            className={`analytics-tab-btn ${activeTab === 'alerts' ? 'active' : ''}`}
            onClick={() => setActiveTab('alerts')}
            data-testid="monitoring-tab-alerts"
          >
            Active Alerts &amp; Alert History
          </button>
          <button
            type="button"
            role="tab"
            aria-selected={activeTab === 'rules'}
            className={`analytics-tab-btn ${activeTab === 'rules' ? 'active' : ''}`}
            onClick={() => setActiveTab('rules')}
            data-testid="monitoring-tab-rules"
          >
            Monitoring Rules &amp; Thresholds
          </button>
          <button
            type="button"
            role="tab"
            aria-selected={activeTab === 'evaluations'}
            className={`analytics-tab-btn ${activeTab === 'evaluations' ? 'active' : ''}`}
            onClick={() => setActiveTab('evaluations')}
            data-testid="monitoring-tab-evaluations"
          >
            Evaluation History &amp; Evidence
          </button>
        </div>

        <div key={scopeKey}>
          {/* ─── TAB 1: MONITORING OVERVIEW ─── */}
          {activeTab === 'overview' && (
            <section aria-label="Monitoring Overview" data-testid="monitoring-overview-panel">
              {overviewLoading && <AnalyticsLoadingState label="Loading monitoring overview..." />}
              {!overviewLoading && overviewError && (
                <AnalyticsErrorState title="Failed to load monitoring overview" message={overviewError} onRetry={triggerRefresh} />
              )}
              {!overviewLoading && !overviewError && overview && (
                <>
                  {(() => {
                    const banner = evaluationStateBanner(overview.evaluationState);
                    return (
                      <div className={`analytics-notice ${banner.tone}`} data-testid="monitoring-eval-state-banner">
                        <AppIcon name="AlertCircle" size="sm" />
                        <div>
                          <strong>{banner.title}</strong> ({overview.evaluationState}) — {banner.body}
                        </div>
                      </div>
                    );
                  })()}

                  {overview.hiddenRestrictedDomains.length > 0 && (
                    <div className="analytics-notice info" data-testid="monitoring-hidden-domains-notice">
                      <AppIcon name="ShieldCheck" size="sm" />
                      <div>
                        <strong>Domain Confidentiality Active:</strong> Rules and alerts from restricted domains (
                        {overview.hiddenRestrictedDomains.join(', ')}) are excluded because your account does not hold the underlying domain view permission.
                      </div>
                    </div>
                  )}

                  <div className="analytics-kpi-grid">
                    <AnalyticsKpiCard
                      title="Active Alerts"
                      value={overview.activeAlertCount}
                      tone={overview.activeAlertCount > 0 ? 'danger' : 'success'}
                      subtitle={`${overview.newlyGenerated24hCount} generated in last 24h`}
                      definition="Currently open unacknowledged threshold breaches (distinct from historical total)."
                      testId="kpi-active-alerts"
                    />
                    <AnalyticsKpiCard
                      title="Acknowledged"
                      value={overview.acknowledgedAlertCount}
                      tone={overview.acknowledgedAlertCount > 0 ? 'warning' : 'default'}
                      subtitle={`${overview.acknowledged24hCount} acknowledged in last 24h`}
                      definition="Breaches acknowledged by an operator; acknowledgement does not imply operational recovery."
                      testId="kpi-ack-alerts"
                    />
                    <AnalyticsKpiCard
                      title="Resolved / Dismissed"
                      value={`${overview.resolvedAlertCount} / ${overview.dismissedAlertCount}`}
                      tone="info"
                      subtitle={`${overview.totalHistoricalAlertCount} total historical occurrences`}
                      definition="Resolved alerts recovered or closed with notes; dismissed alerts suppressed with operator reason."
                      testId="kpi-resolved-alerts"
                    />
                    <AnalyticsKpiCard
                      title="Monitoring Rules"
                      value={`${overview.enabledRuleCount} / ${overview.totalRuleCount}`}
                      tone="default"
                      subtitle={`${overview.applicableRuleCount ?? overview.enabledRuleCount} applicable · ${overview.outOfWindowRuleCount ?? 0} out-of-window · ${overview.disabledRuleCount} disabled`}
                      definition="Enabled, effective-window applicable, out-of-window, and disabled monitoring rules."
                      testId="kpi-rules-count"
                    />
                    <AnalyticsKpiCard
                      title="Failed / Stale / Unevaluated"
                      value={overview.failedOrIncompleteEvaluationsCount + (overview.staleRuleCount ?? 0) + (overview.unevaluatedRuleCount ?? 0)}
                      tone={(overview.failedOrIncompleteEvaluationsCount + (overview.staleRuleCount ?? 0) + (overview.unevaluatedRuleCount ?? 0)) > 0 ? 'warning' : 'success'}
                      subtitle={
                        overview.lastSuccessfulEvaluationUtc
                          ? `Last OK: ${formatFacilityTimestamp(overview.lastSuccessfulEvaluationUtc, activeTz)}`
                          : 'No successful evaluation yet'
                      }
                      definition="Per-rule freshness & completeness: one fresh rule never masks stale, failed, or unevaluated rules."
                      testId="kpi-failed-evals"
                    />
                  </div>

                  <div className="analytics-grid-2" style={{ marginTop: '16px' }}>
                    <HorizontalBarChart
                      title="Open Alerts by Severity"
                      subtitle="Active + Acknowledged open alerts"
                      items={[
                        { id: 'critical', label: 'Critical', value: overview.criticalActiveCount, displayValue: String(overview.criticalActiveCount), color: 'var(--status-danger-text)' },
                        { id: 'high', label: 'High', value: overview.highActiveCount, displayValue: String(overview.highActiveCount), color: 'var(--status-warning-text)' },
                        { id: 'medium', label: 'Medium', value: overview.mediumActiveCount, displayValue: String(overview.mediumActiveCount), color: 'var(--status-info-text)' },
                        { id: 'low', label: 'Low', value: overview.lowActiveCount, displayValue: String(overview.lowActiveCount), color: 'var(--text-muted)' },
                      ]}
                      emptyMessage="No open alerts by severity."
                      testId="monitoring-severity-chart"
                    />
                    <HorizontalBarChart
                      title="Alerts by Domain Category"
                      subtitle="Active alerts per authorized domain"
                      items={overview.categoryBreakdown.map((c) => ({
                        id: c.category,
                        label: c.category,
                        value: c.activeCount,
                        displayValue: `${c.activeCount} active (${c.totalCount} total)`,
                        secondaryText: `${c.acknowledgedCount} acknowledged`,
                      }))}
                      emptyMessage="No alerts recorded in any category."
                      testId="monitoring-category-chart"
                    />
                  </div>

                  {/* Accessible SVG 30-day Alert Activity Trend */}
                  <div className="analytics-panel" style={{ marginTop: '16px' }} data-testid="monitoring-trend-panel">
                    <div className="analytics-panel-header">
                      <div>
                        <h3 style={{ margin: 0, fontSize: '0.95rem' }}>Alert Activity Trend (UTC Daily)</h3>
                        <p style={{ margin: '2px 0 0', fontSize: '0.8rem', color: 'var(--text-muted)' }}>
                          Daily alerts newly observed vs resolved across the active scope.
                        </p>
                      </div>
                    </div>
                    {(() => {
                      const pts = overview.trend;
                      const maxVal = Math.max(1, ...pts.map((p) => Math.max(p.alertsCreated, p.alertsResolved)));
                      const w = 640;
                      const h = 140;
                      const barW = Math.max(4, Math.floor((w - 40) / Math.max(1, pts.length) - 4));
                      return (
                        <div style={{ overflowX: 'auto' }}>
                          <svg
                            viewBox={`0 0 ${w} ${h}`}
                            role="img"
                            aria-label="Daily monitoring alerts created and resolved trend chart"
                            style={{ width: '100%', maxHeight: '160px', display: 'block' }}
                          >
                            <line x1="20" y1={h - 24} x2={w - 10} y2={h - 24} stroke="var(--border-subtle)" strokeWidth="1" />
                            {pts.map((pt, idx) => {
                              const x = 24 + idx * ((w - 40) / Math.max(1, pts.length));
                              const hCreated = (pt.alertsCreated / maxVal) * (h - 44);
                              const hResolved = (pt.alertsResolved / maxVal) * (h - 44);
                              return (
                                <g key={pt.dateUtc}>
                                  {pt.alertsCreated > 0 && (
                                    <rect
                                      x={x}
                                      y={h - 24 - hCreated}
                                      width={Math.max(2, barW / 2)}
                                      height={hCreated}
                                      fill="var(--status-danger-text)"
                                      rx="2"
                                    >
                                      <title>{`${pt.dateUtc.slice(0, 10)}: ${pt.alertsCreated} created`}</title>
                                    </rect>
                                  )}
                                  {pt.alertsResolved > 0 && (
                                    <rect
                                      x={x + Math.max(2, barW / 2) + 1}
                                      y={h - 24 - hResolved}
                                      width={Math.max(2, barW / 2)}
                                      height={hResolved}
                                      fill="var(--status-success-text)"
                                      rx="2"
                                    >
                                      <title>{`${pt.dateUtc.slice(0, 10)}: ${pt.alertsResolved} resolved`}</title>
                                    </rect>
                                  )}
                                </g>
                              );
                            })}
                          </svg>
                        </div>
                      );
                    })()}
                  </div>

                  {/* Facility & Client Breakdowns */}
                  <div className="analytics-grid-2" style={{ marginTop: '16px' }}>
                    <div className="analytics-panel">
                      <h3 style={{ margin: '0 0 10px', fontSize: '0.95rem' }}>Facility Breakdown</h3>
                      {overview.facilityBreakdown.length === 0 ? (
                        <p style={{ color: 'var(--text-muted)', fontSize: '0.85rem' }}>No facility alert breakdown available.</p>
                      ) : (
                        <div className="analytics-table-wrap" tabIndex={0} role="region" aria-label="Monitoring Alerts data table">
                          <table className="analytics-table">
                            <thead>
                              <tr>
                                <th>Facility</th>
                                <th>Open Alerts</th>
                                <th>Critical</th>
                              </tr>
                            </thead>
                            <tbody>
                              {overview.facilityBreakdown.map((f) => (
                                <tr key={f.facilityId}>
                                  <td>{f.facilityCode} — {f.facilityName}</td>
                                  <td>{f.activeCount}</td>
                                  <td>{f.criticalCount}</td>
                                </tr>
                              ))}
                            </tbody>
                          </table>
                        </div>
                      )}
                    </div>

                    <div className="analytics-panel">
                      <h3 style={{ margin: '0 0 10px', fontSize: '0.95rem' }}>Authorized Client Breakdown</h3>
                      {overview.clientBreakdown.length === 0 ? (
                        <p style={{ color: 'var(--text-muted)', fontSize: '0.85rem' }}>No client alert breakdown available.</p>
                      ) : (
                        <div className="analytics-table-wrap" tabIndex={0} role="region" aria-label="Monitoring Alerts data table 2">
                          <table className="analytics-table">
                            <thead>
                              <tr>
                                <th>Client</th>
                                <th>Open Alerts</th>
                                <th>Critical</th>
                              </tr>
                            </thead>
                            <tbody>
                              {overview.clientBreakdown.map((c) => (
                                <tr key={c.clientId}>
                                  <td>{c.clientName}</td>
                                  <td>{c.activeCount}</td>
                                  <td>{c.criticalCount}</td>
                                </tr>
                              ))}
                            </tbody>
                          </table>
                        </div>
                      )}
                    </div>
                  </div>

                  <AnalyticsMethodologyNotice
                    title="Monitoring Governance, Scheduling & Notification Gates"
                    methodology={`Background scheduler (MonitoringEvaluationWorker): ${overview.scheduledWorkerEnabled ? 'Enabled' : 'Disabled in local/staging (Phase 8 activation deferred); manual evaluation is authoritative'}. External production notifications (email/SMS/webhook D2/D5 gates): ${overview.notificationChannelsProductionEnabled ? 'Enabled' : 'Disabled — internal persisted monitoring alerts only'}.`}
                    provenance="All evaluations execute under PostgreSQL advisory locks against authoritative Inventory, Space, Workforce, Transportation, and canonical Profitability evidence without mutating financial or operational source ledgers."
                  />
                </>
              )}
            </section>
          )}

          {/* ─── TAB 2: ACTIVE ALERTS & ALERT HISTORY ─── */}
          {activeTab === 'alerts' && (
            <section aria-label="Active Alerts and Alert History" data-testid="monitoring-alerts-panel">
              <div className="analytics-panel" style={{ marginBottom: '12px' }}>
                <div className="analytics-form-grid">
                  <div className="analytics-form-field">
                    <label htmlFor="alert-status-filter">Status</label>
                    <select
                      id="alert-status-filter"
                      value={statusFilter}
                      onChange={(e) => {
                        setStatusFilter(e.target.value);
                        setAlertsPageNum(1);
                      }}
                      data-testid="alert-status-filter"
                    >
                      <option value="">All Statuses</option>
                      <option value="Active">Active</option>
                      <option value="Acknowledged">Acknowledged</option>
                      <option value="Resolved">Resolved</option>
                      <option value="Dismissed">Dismissed</option>
                    </select>
                  </div>
                  <div className="analytics-form-field">
                    <label htmlFor="alert-severity-filter">Severity</label>
                    <select
                      id="alert-severity-filter"
                      value={severityFilter}
                      onChange={(e) => {
                        setSeverityFilter(e.target.value);
                        setAlertsPageNum(1);
                      }}
                      data-testid="alert-severity-filter"
                    >
                      <option value="">All Severities</option>
                      <option value="Critical">Critical</option>
                      <option value="High">High</option>
                      <option value="Medium">Medium</option>
                      <option value="Low">Low</option>
                    </select>
                  </div>
                  <div className="analytics-form-field">
                    <label htmlFor="alert-category-filter">Category</label>
                    <select
                      id="alert-category-filter"
                      value={categoryFilter}
                      onChange={(e) => {
                        setCategoryFilter(e.target.value);
                        setAlertsPageNum(1);
                      }}
                      data-testid="alert-category-filter"
                    >
                      <option value="">All Categories</option>
                      <option value="Inventory">Inventory</option>
                      <option value="Transportation">Transportation</option>
                      <option value="SpaceAndSlotting">SpaceAndSlotting</option>
                      <option value="TransportationFinancial">TransportationFinancial</option>
                      <option value="Workforce">Workforce</option>
                      <option value="ProfitabilityFinancial">ProfitabilityFinancial</option>
                    </select>
                  </div>
                </div>
              </div>

              {alertsLoading && <AnalyticsLoadingState label="Loading monitoring alerts..." />}
              {!alertsLoading && alertsError && (
                <AnalyticsErrorState title="Failed to load monitoring alerts" message={alertsError} onRetry={triggerRefresh} />
              )}
              {!alertsLoading && !alertsError && alertsPage && alertsPage.items.length === 0 && (
                <AnalyticsEmptyState
                  title="No Monitoring Alerts Match Filters"
                  description="No persisted alerts exist for the selected scope and filters."
                  testId="monitoring-alerts-empty"
                />
              )}
              {!alertsLoading && !alertsError && alertsPage && alertsPage.items.length > 0 && (
                <div className="analytics-panel">
                  <div className="analytics-table-wrap" tabIndex={0} role="region" aria-label="Monitoring Alerts data table 3">
                    <table className="analytics-table" data-testid="monitoring-alerts-table">
                      <thead>
                        <tr>
                          <th>Rule &amp; Version</th>
                          <th>Category</th>
                          <th>Severity</th>
                          <th>Status</th>
                          <th>Observed vs Threshold</th>
                          <th>Occurrences</th>
                          <th>Last Observed</th>
                          <th>Actions</th>
                        </tr>
                      </thead>
                      <tbody>
                        {alertsPage.items.map((a) => {
                          const sev = normalizeEnumLabel(a.severity, SEVERITY_MAP);
                          const st = normalizeEnumLabel(a.status, ALERT_STATUS_MAP);
                          return (
                            <tr key={a.id} data-testid={`alert-row-${a.id}`}>
                              <td>
                                <strong>{a.ruleNameSnapshot || a.metricSnapshot || a.ruleId.slice(0, 8)}</strong>
                                <div style={{ fontSize: '0.75rem', color: 'var(--text-muted)' }}>
                                  v{a.ruleVersionSnapshot || 1} · {a.evidenceKey}
                                </div>
                              </td>
                              <td>{a.categorySnapshot || 'Operational'}</td>
                              <td><StatusBadge label={sev} variant={severityVariant(sev)} /></td>
                              <td><StatusBadge label={st} variant={statusVariant(st)} /></td>
                              <td>
                                <strong>{a.observedValue}</strong> {a.thresholdUnitSnapshot}{' '}
                                {a.currencyCodeSnapshot ? `(${a.currencyCodeSnapshot})` : ''}
                                <div style={{ fontSize: '0.75rem', color: 'var(--text-muted)' }}>
                                  Threshold: {a.comparisonSnapshot} {a.thresholdSnapshot}
                                </div>
                              </td>
                              <td>{a.occurrenceCount || 1}</td>
                              <td>{formatFacilityTimestamp(a.lastObservedAtUtc, activeTz)}</td>
                              <td>
                                <button
                                  type="button"
                                  className="btn btn-secondary btn-sm"
                                  onClick={() => openAlertDetail(a.id)}
                                  data-testid={`inspect-alert-${a.id}`}
                                >
                                  <AppIcon name="Eye" size="xs" /> Inspect
                                </button>
                              </td>
                            </tr>
                          );
                        })}
                      </tbody>
                    </table>
                  </div>
                  <div className="analytics-pagination">
                    <span>
                      Showing page {alertsPage.pageNumber} ({alertsPage.totalCount} total alerts)
                    </span>
                    <div style={{ display: 'flex', gap: '8px' }}>
                      <button
                        type="button"
                        className="btn btn-secondary btn-sm"
                        disabled={alertsPageNum <= 1}
                        onClick={() => setAlertsPageNum((p) => Math.max(1, p - 1))}
                      >
                        Previous
                      </button>
                      <button
                        type="button"
                        className="btn btn-secondary btn-sm"
                        disabled={alertsPageNum * alertsPage.pageSize >= alertsPage.totalCount}
                        onClick={() => setAlertsPageNum((p) => p + 1)}
                      >
                        Next
                      </button>
                    </div>
                  </div>
                </div>
              )}
            </section>
          )}

          {/* ─── TAB 3: MONITORING RULES & THRESHOLDS ─── */}
          {activeTab === 'rules' && (
            <section aria-label="Monitoring Rules and Thresholds" data-testid="monitoring-rules-panel">
              <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', marginBottom: '12px' }}>
                <span style={{ fontSize: '0.85rem', color: 'var(--text-muted)' }}>
                  Dynamic tenant/facility rules with validated metric units, effective dates, versioned snapshots, and manual evaluation.
                </span>
                {canManageRules && (
                  <button
                    type="button"
                    className="btn btn-primary"
                    onClick={openCreateRuleModal}
                    data-testid="create-rule-btn"
                  >
                    <AppIcon name="Plus" size="xs" /> New Monitoring Rule
                  </button>
                )}
              </div>

              {rulesLoading && <AnalyticsLoadingState label="Loading monitoring rules..." />}
              {!rulesLoading && rulesError && (
                <AnalyticsErrorState title="Failed to load monitoring rules" message={rulesError} onRetry={triggerRefresh} />
              )}
              {!rulesLoading && !rulesError && rules.length === 0 && (
                <AnalyticsEmptyState
                  title="No Monitoring Rules Configured"
                  description="No authorized monitoring rules exist for this facility/client scope."
                  testId="monitoring-rules-empty"
                />
              )}
              {!rulesLoading && !rulesError && rules.length > 0 && (
                <div className="analytics-panel">
                  <div className="analytics-table-wrap" tabIndex={0} role="region" aria-label="Monitoring Alerts data table 4">
                    <table className="analytics-table" data-testid="monitoring-rules-table">
                      <thead>
                        <tr>
                          <th>Rule &amp; Version</th>
                          <th>Category / Metric</th>
                          <th>Condition &amp; Threshold</th>
                          <th>Severity</th>
                          <th>Last Evaluation</th>
                          <th>Status</th>
                          <th>Actions</th>
                        </tr>
                      </thead>
                      <tbody>
                        {rules.map((r) => {
                          const sev = normalizeEnumLabel(r.severity, SEVERITY_MAP);
                          const met = normalizeEnumLabel(r.metric, METRIC_MAP);
                          const cmp = normalizeEnumLabel(r.comparison, COMPARISON_MAP);
                          return (
                            <tr key={r.id} data-testid={`rule-row-${r.id}`}>
                              <td>
                                <strong>{r.name}</strong>
                                <div style={{ fontSize: '0.75rem', color: 'var(--text-muted)' }}>
                                  v{r.ruleVersion || 1} · Window {r.evaluationWindowDays || 366}d
                                  {r.cooldownMinutes > 0 ? ` · Cooldown ${r.cooldownMinutes}m` : ''}
                                </div>
                              </td>
                              <td>
                                <div>{r.category}</div>
                                <div style={{ fontSize: '0.75rem', color: 'var(--text-muted)' }}>{met}</div>
                              </td>
                              <td>
                                {cmp} <strong>{r.threshold}</strong> {r.thresholdUnit}
                                {r.thresholdCurrencyCode ? ` (${r.thresholdCurrencyCode})` : ''}
                              </td>
                              <td><StatusBadge label={sev} variant={severityVariant(sev)} /></td>
                              <td>
                                <StatusBadge label={r.lastEvaluationStatus || 'NotEvaluated'} variant={outcomeVariant(r.lastEvaluationStatus || 'NotEvaluated')} />
                                <div style={{ fontSize: '0.75rem', color: 'var(--text-muted)' }}>
                                  {formatFacilityTimestamp(r.lastEvaluatedAtUtc, activeTz)}
                                </div>
                              </td>
                              <td>
                                <StatusBadge label={r.enabled ? 'Enabled' : 'Disabled'} variant={r.enabled ? 'success' : 'secondary'} />
                              </td>
                              <td>
                                <div style={{ display: 'flex', gap: '6px', flexWrap: 'wrap' }}>
                                  {canEvaluate && r.enabled && (
                                    <button
                                      type="button"
                                      className="btn btn-secondary btn-sm"
                                      onClick={() => handleEvaluateSingleRule(r)}
                                      data-testid={`evaluate-rule-${r.id}`}
                                    >
                                      Evaluate
                                    </button>
                                  )}
                                  {canManageRules && (
                                    <>
                                      <button
                                        type="button"
                                        className="btn btn-secondary btn-sm"
                                        onClick={() => openEditRuleModal(r)}
                                        data-testid={`edit-rule-${r.id}`}
                                      >
                                        Edit
                                      </button>
                                      <button
                                        type="button"
                                        className="btn btn-secondary btn-sm"
                                        onClick={() => handleToggleRule(r)}
                                        data-testid={`toggle-rule-${r.id}`}
                                      >
                                        {r.enabled ? 'Disable' : 'Enable'}
                                      </button>
                                    </>
                                  )}
                                </div>
                              </td>
                            </tr>
                          );
                        })}
                      </tbody>
                    </table>
                  </div>
                </div>
              )}
            </section>
          )}

          {/* ─── TAB 4: EVALUATION HISTORY & EVIDENCE ─── */}
          {activeTab === 'evaluations' && (
            <section aria-label="Evaluation History and Evidence" data-testid="monitoring-evaluations-panel">
              <div className="analytics-panel" style={{ marginBottom: '12px' }}>
                <div className="analytics-form-grid">
                  <div className="analytics-form-field">
                    <label htmlFor="eval-outcome-filter">Evaluation Outcome</label>
                    <select
                      id="eval-outcome-filter"
                      value={outcomeFilter}
                      onChange={(e) => {
                        setOutcomeFilter(e.target.value);
                        setEvalPageNum(1);
                      }}
                      data-testid="eval-outcome-filter"
                    >
                      <option value="">All Outcomes</option>
                      <option value="EvaluatedAlertsActive">EvaluatedAlertsActive</option>
                      <option value="EvaluatedNoAlerts">EvaluatedNoAlerts</option>
                      <option value="PartiallyEvaluatedAlertsActive">PartiallyEvaluatedAlertsActive</option>
                      <option value="PartiallyEvaluatedNoAlerts">PartiallyEvaluatedNoAlerts</option>
                      <option value="StaleEvidenceOnly">StaleEvidenceOnly</option>
                      <option value="InsufficientEvidence">InsufficientEvidence</option>
                      <option value="Failed">Failed</option>
                      <option value="SkippedOutOfEffectiveWindow">SkippedOutOfEffectiveWindow</option>
                    </select>
                  </div>
                </div>
              </div>

              {evalLoading && <AnalyticsLoadingState label="Loading evaluation history..." />}
              {!evalLoading && evalError && (
                <AnalyticsErrorState title="Failed to load evaluation history" message={evalError} onRetry={triggerRefresh} />
              )}
              {!evalLoading && !evalError && evalPage && evalPage.items.length === 0 && (
                <AnalyticsEmptyState
                  title="No Evaluation Runs Recorded"
                  description="Trigger a manual rule evaluation to record auditable evaluation evidence."
                  testId="monitoring-evaluations-empty"
                />
              )}
              {!evalLoading && !evalError && evalPage && evalPage.items.length > 0 && (
                <div className="analytics-panel">
                  <div className="analytics-table-wrap" tabIndex={0} role="region" aria-label="Monitoring Alerts data table 5">
                    <table className="analytics-table" data-testid="monitoring-evaluations-table">
                      <thead>
                        <tr>
                          <th>Rule &amp; Version</th>
                          <th>Trigger</th>
                          <th>Outcome</th>
                          <th>Observations / Breaches</th>
                          <th>Alerts (C / U / R / D)</th>
                          <th>Insufficient Ev.</th>
                          <th>Completed</th>
                        </tr>
                      </thead>
                      <tbody>
                        {evalPage.items.map((run) => (
                          <tr key={run.id} data-testid={`eval-row-${run.id}`}>
                            <td>
                              <strong>{run.ruleNameSnapshot}</strong>
                              <div style={{ fontSize: '0.75rem', color: 'var(--text-muted)' }}>
                                v{run.ruleVersionSnapshot} · {run.metricSnapshot}
                              </div>
                            </td>
                            <td>{run.triggerSource}</td>
                            <td>
                              <StatusBadge label={run.outcome} variant={outcomeVariant(run.outcome)} />
                              {run.errorMessage && (
                                <div style={{ fontSize: '0.75rem', color: 'var(--status-danger-text)', marginTop: '2px' }}>
                                  {run.errorMessage}
                                </div>
                              )}
                            </td>
                            <td>{run.observationsCount} / {run.breachesCount}</td>
                            <td>
                              {run.alertsCreatedCount} / {run.alertsUpdatedCount} / {run.alertsReopenedCount} / {run.deduplicatedCount}
                            </td>
                            <td>{run.insufficientEvidenceCount}</td>
                            <td>{formatFacilityTimestamp(run.completedAtUtc, activeTz)}</td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  </div>
                </div>
              )}
            </section>
          )}
        </div>

        {/* ─── ALERT DETAIL & LIFECYCLE MODAL ─── */}
        <Modal
          isOpen={detailModalOpen}
          onClose={() => setDetailModalOpen(false)}
          title="Alert Evidence & Lifecycle Inspection"
          subtitle="Immutable evaluation-time rule snapshot and operator audit trail"
          maxWidth="720px"
        >
          {detailLoading && <AnalyticsLoadingState label="Loading alert detail..." />}
          {!detailLoading && detailError && (
            <div className="analytics-notice danger" role="alert" data-testid="alert-detail-error">
              <AppIcon name="AlertTriangle" size="sm" />
              <span>{detailError}</span>
            </div>
          )}
          {!detailLoading && !detailError && alertDetail && (() => {
            const a = alertDetail.alert;
            const st = normalizeEnumLabel(a.status, ALERT_STATUS_MAP);
            const sev = normalizeEnumLabel(a.severity, SEVERITY_MAP);
            return (
              <div data-testid="alert-detail-content" style={{ display: 'flex', flexDirection: 'column', gap: '12px' }}>
                <div style={{ display: 'flex', gap: '8px', alignItems: 'center', flexWrap: 'wrap' }}>
                  <StatusBadge label={st} variant={statusVariant(st)} />
                  <StatusBadge label={sev} variant={severityVariant(sev)} />
                  <StatusBadge label={`Occurrence #${a.occurrenceNumber ?? 1} of ${alertDetail.totalOccurrencesForEvidence ?? 1}`} variant="info" />
                  {a.observationScope && <StatusBadge label={a.observationScope} variant="secondary" />}
                  <span style={{ fontSize: '0.85rem', color: 'var(--text-muted)' }}>
                    Rule Snapshot: <strong>{a.ruleNameSnapshot} (v{a.ruleVersionSnapshot})</strong> · Current Rule: v{alertDetail.currentRuleVersion} (threshold {alertDetail.currentRuleThreshold})
                  </span>
                </div>

                {alertDetail.isStaleEvidence && (
                  <div className="analytics-notice warning" data-testid="alert-stale-warning">
                    <AppIcon name="AlertTriangle" size="sm" />
                    <span>{alertDetail.staleEvidenceReason}</span>
                  </div>
                )}

                <div className="analytics-panel" style={{ padding: '12px' }}>
                  <div style={{ display: 'grid', gridTemplateColumns: 'repeat(2, minmax(0, 1fr))', gap: '8px', fontSize: '0.85rem' }}>
                    <div><strong>Evidence Key:</strong> {a.evidenceKey}</div>
                    <div><strong>Category / Metric:</strong> {a.categorySnapshot} / {a.metricSnapshot}</div>
                    <div><strong>Observed Value:</strong> {a.observedValue} {a.thresholdUnitSnapshot} {a.currencyCodeSnapshot ? `(${a.currencyCodeSnapshot})` : ''}</div>
                    <div><strong>Evaluation-Time Threshold:</strong> {a.comparisonSnapshot} {a.thresholdSnapshot} {a.thresholdUnitSnapshot}</div>
                    <div><strong>Facility:</strong> {alertDetail.facilityCode} — {alertDetail.facilityName} ({alertDetail.countryCode || '—'})</div>
                    <div><strong>Client:</strong> {alertDetail.clientName || a.clientId}</div>
                    <div><strong>First Observed:</strong> {formatFacilityTimestamp(a.firstObservedAtUtc, alertDetail.facilityTimezone)}</div>
                    <div><strong>Last Observed:</strong> {formatFacilityTimestamp(a.lastObservedAtUtc, alertDetail.facilityTimezone)}</div>
                    <div><strong>Evidence Availability:</strong> {a.evidenceAvailabilityStatus}</div>
                    <div><strong>FX / Currency Provenance:</strong> {a.fxProvenanceSnapshot || 'Native / Non-monetary'}</div>
                  </div>
                  <p style={{ margin: '10px 0 0', fontSize: '0.85rem' }}>
                    <strong>Explanation:</strong> {a.explanation}
                  </p>
                  <p style={{ margin: '6px 0 0', fontSize: '0.8rem', color: 'var(--text-muted)' }}>
                    External notification dispatched: {alertDetail.notificationDispatchedExternally ? 'Yes' : 'No (internal persisted alert only; D2/D5 production gates remain disabled)'}
                  </p>
                </div>

                <div style={{ fontSize: '0.82rem', color: 'var(--text-muted)' }}>
                  {a.acknowledgedAtUtc && <div>Acknowledged at {formatFacilityTimestamp(a.acknowledgedAtUtc, alertDetail.facilityTimezone)} {a.acknowledgeNotes ? `— "${a.acknowledgeNotes}"` : ''}</div>}
                  {a.resolvedAtUtc && <div>Resolved at {formatFacilityTimestamp(a.resolvedAtUtc, alertDetail.facilityTimezone)} — "{a.resolutionNotes}"</div>}
                  {a.dismissedAtUtc && <div>Dismissed at {formatFacilityTimestamp(a.dismissedAtUtc, alertDetail.facilityTimezone)} — "{a.dismissReason}" (dismissal does not establish operational recovery)</div>}
                </div>

                {alertDetail.transitions && alertDetail.transitions.length > 0 && (
                  <div className="analytics-panel" style={{ padding: '10px' }} data-testid="alert-transition-history">
                    <h4 style={{ margin: '0 0 8px', fontSize: '0.85rem' }}>Immutable Lifecycle Transition History ({alertDetail.transitions.length})</h4>
                    <div className="analytics-table-wrap" tabIndex={0} role="region" aria-label="Monitoring Alerts data table 6">
                      <table className="analytics-table">
                        <thead>
                          <tr>
                            <th>Action</th>
                            <th>Transition</th>
                            <th>Rule v</th>
                            <th>Observed</th>
                            <th>Notes</th>
                            <th>Occurred</th>
                          </tr>
                        </thead>
                        <tbody>
                          {alertDetail.transitions.map((t) => (
                            <tr key={t.id}>
                              <td><strong>{t.action}</strong></td>
                              <td>{t.fromStatus ? `${t.fromStatus} → ${t.toStatus}` : t.toStatus}</td>
                              <td>v{t.ruleVersionSnapshot}</td>
                              <td>{t.observedValueSnapshot}</td>
                              <td>{t.notes}</td>
                              <td>{formatFacilityTimestamp(t.occurredAtUtc, alertDetail.facilityTimezone)}</td>
                            </tr>
                          ))}
                        </tbody>
                      </table>
                    </div>
                  </div>
                )}

                {canManageAlerts && (
                  <div className="analytics-panel" style={{ padding: '12px' }}>
                    <div className="analytics-form-field">
                      <label htmlFor="alert-lifecycle-note">Operator Note / Reason</label>
                      <input
                        id="alert-lifecycle-note"
                        type="text"
                        value={lifecycleNote}
                        onChange={(e) => setLifecycleNote(e.target.value)}
                        placeholder="Required for Resolve, Dismiss, or Reopen..."
                        data-testid="alert-lifecycle-note"
                      />
                    </div>
                    {lifecycleError && (
                      <div className="analytics-notice danger" role="alert" style={{ marginTop: '8px' }} data-testid="alert-lifecycle-error">
                        <span>{lifecycleError}</span>
                      </div>
                    )}
                    <div style={{ display: 'flex', gap: '8px', marginTop: '10px', flexWrap: 'wrap' }}>
                      {st === 'Active' && (
                        <button
                          type="button"
                          className="btn btn-secondary"
                          disabled={lifecycleSubmitting}
                          onClick={() => handleAlertLifecycle('acknowledge')}
                          data-testid="btn-acknowledge-alert"
                        >
                          Acknowledge
                        </button>
                      )}
                      {(st === 'Active' || st === 'Acknowledged') && (
                        <>
                          <button
                            type="button"
                            className="btn btn-primary"
                            disabled={lifecycleSubmitting}
                            onClick={() => handleAlertLifecycle('resolve')}
                            data-testid="btn-resolve-alert"
                          >
                            Resolve
                          </button>
                          <button
                            type="button"
                            className="btn btn-secondary"
                            disabled={lifecycleSubmitting}
                            onClick={() => handleAlertLifecycle('dismiss')}
                            data-testid="btn-dismiss-alert"
                          >
                            Dismiss (Suppress)
                          </button>
                        </>
                      )}
                      {(st === 'Resolved' || st === 'Dismissed') && (
                        <button
                          type="button"
                          className="btn btn-primary"
                          disabled={lifecycleSubmitting}
                          onClick={() => handleAlertLifecycle('reopen')}
                          data-testid="btn-reopen-alert"
                        >
                          Reopen Alert
                        </button>
                      )}
                    </div>
                  </div>
                )}
              </div>
            );
          })()}
        </Modal>

        {/* ─── CREATE / EDIT RULE MODAL ─── */}
        <Modal
          isOpen={ruleModalOpen}
          onClose={() => setRuleModalOpen(false)}
          title={editingRule ? `Edit Monitoring Rule (v${editingRule.ruleVersion})` : 'Create Monitoring Rule'}
          subtitle={
            editingRule
              ? 'Updating thresholds increments RuleVersion and preserves immutable snapshots on historical alerts.'
              : 'Configure dynamic threshold rules validated against metric units and active CurrencyMaster.'
          }
          maxWidth="680px"
        >
          <form onSubmit={handleSaveRule} data-testid="monitoring-rule-form" style={{ display: 'flex', flexDirection: 'column', gap: '12px' }}>
            <div className="analytics-form-grid">
              <div className="analytics-form-field">
                <label htmlFor="rule-name">Rule Name</label>
                <input
                  id="rule-name"
                  type="text"
                  required
                  maxLength={150}
                  value={ruleFormName}
                  onChange={(e) => setRuleFormName(e.target.value)}
                  data-testid="rule-name-input"
                />
              </div>

              {!editingRule && !isClient && (
                <div className="analytics-form-field">
                  <label htmlFor="rule-client">Client</label>
                  <select
                    id="rule-client"
                    required
                    value={ruleFormClientId}
                    onChange={(e) => setRuleFormClientId(e.target.value)}
                    data-testid="rule-client-select"
                  >
                    <option value="">Select client...</option>
                    {clients.map((c) => (
                      <option key={c.id} value={c.id}>{c.companyName}</option>
                    ))}
                  </select>
                </div>
              )}

              <div className="analytics-form-field">
                <label htmlFor="rule-metric">Metric</label>
                <select
                  id="rule-metric"
                  disabled={Boolean(editingRule)}
                  value={ruleFormMetric}
                  onChange={(e) => setRuleFormMetric(e.target.value)}
                  data-testid="rule-metric-select"
                >
                  {allowedMetricOptions.map((m) => (
                    <option key={m.value} value={m.value}>{m.label} ({m.unit})</option>
                  ))}
                </select>
              </div>

              <div className="analytics-form-field">
                <label htmlFor="rule-comparison">Comparison Operator</label>
                <select
                  id="rule-comparison"
                  value={ruleFormComparison}
                  onChange={(e) => setRuleFormComparison(e.target.value)}
                  data-testid="rule-comparison-select"
                >
                  <option value="GreaterThan">GreaterThan (&gt;)</option>
                  <option value="GreaterThanOrEqual">GreaterThanOrEqual (&gt;=)</option>
                  <option value="LessThan">LessThan (&lt;)</option>
                  <option value="LessThanOrEqual">LessThanOrEqual (&lt;=)</option>
                </select>
              </div>

              <div className="analytics-form-field">
                <label htmlFor="rule-threshold">Threshold ({selectedMetricMeta.unit})</label>
                <input
                  id="rule-threshold"
                  type="number"
                  step="any"
                  required
                  value={ruleFormThreshold}
                  onChange={(e) => setRuleFormThreshold(e.target.value)}
                  data-testid="rule-threshold-input"
                />
              </div>

              <div className="analytics-form-field">
                <label htmlFor="rule-severity">Severity</label>
                <select
                  id="rule-severity"
                  value={ruleFormSeverity}
                  onChange={(e) => setRuleFormSeverity(e.target.value)}
                  data-testid="rule-severity-select"
                >
                  <option value="Low">Low</option>
                  <option value="Medium">Medium</option>
                  <option value="High">High</option>
                  <option value="Critical">Critical</option>
                </select>
              </div>

              {(selectedMetricMeta.requiresCurrency || selectedMetricMeta.allowsOptionalCurrency) && (
                <div className="analytics-form-field">
                  <label htmlFor="rule-currency">
                    Currency Code {selectedMetricMeta.requiresCurrency ? '(Required ISO 4217)' : '(Optional Native Filter)'}
                  </label>
                  <input
                    id="rule-currency"
                    type="text"
                    maxLength={3}
                    required={selectedMetricMeta.requiresCurrency}
                    placeholder="e.g. NPR, USD, EUR"
                    value={ruleFormCurrency}
                    onChange={(e) => setRuleFormCurrency(e.target.value.toUpperCase())}
                    data-testid="rule-currency-input"
                  />
                </div>
              )}

              <div className="analytics-form-field">
                <label htmlFor="rule-window-days">Evaluation Window (Days)</label>
                <input
                  id="rule-window-days"
                  type="number"
                  min={1}
                  max={366}
                  value={ruleFormWindowDays}
                  onChange={(e) => setRuleFormWindowDays(e.target.value)}
                />
              </div>

              <div className="analytics-form-field">
                <label htmlFor="rule-cooldown">Cooldown (Minutes)</label>
                <input
                  id="rule-cooldown"
                  type="number"
                  min={0}
                  max={43200}
                  value={ruleFormCooldown}
                  onChange={(e) => setRuleFormCooldown(e.target.value)}
                />
              </div>

              <div className="analytics-form-field">
                <label htmlFor="rule-eff-from">Effective From (UTC Date)</label>
                <input
                  id="rule-eff-from"
                  type="date"
                  value={ruleFormEffFrom}
                  onChange={(e) => setRuleFormEffFrom(e.target.value)}
                />
              </div>

              <div className="analytics-form-field">
                <label htmlFor="rule-eff-to">Effective To (UTC Date)</label>
                <input
                  id="rule-eff-to"
                  type="date"
                  value={ruleFormEffTo}
                  onChange={(e) => setRuleFormEffTo(e.target.value)}
                />
              </div>
            </div>

            {ruleFormError && (
              <div className="analytics-notice danger" role="alert" data-testid="rule-form-error">
                <span>{ruleFormError}</span>
              </div>
            )}

            <div style={{ display: 'flex', justifyContent: 'flex-end', gap: '8px' }}>
              <button type="button" className="btn btn-secondary" onClick={() => setRuleModalOpen(false)}>
                Cancel
              </button>
              <button type="submit" className="btn btn-primary" disabled={ruleSubmitting} data-testid="rule-submit-btn">
                {ruleSubmitting ? 'Saving...' : editingRule ? 'Save Rule (Increment Version)' : 'Create Rule'}
              </button>
            </div>
          </form>
        </Modal>
      </div>
    </PermissionGuard>
  );
};
