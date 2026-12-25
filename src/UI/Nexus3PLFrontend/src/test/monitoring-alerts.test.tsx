import React from 'react';
import { describe, it, expect, vi, beforeEach } from 'vitest';
import { render, screen, fireEvent, waitFor } from '@testing-library/react';
import { RouterProvider } from '../context/RouterContext';
import { MonitoringAlertsPage } from '../pages/analytics/Monitoring/MonitoringAlertsPage';
import { monitoringAnalyticsApi } from '../services/monitoringAnalyticsApi';
import { UserType } from '../types/auth';
import type { MonitoringAlertDto } from '../types/monitoringAnalytics';

const mockUseAuth = vi.fn();
const mockUseFacility = vi.fn();

vi.mock('../context/AuthContext', () => ({
  useAuth: () => mockUseAuth(),
}));

vi.mock('../context/FacilityContext', () => ({
  useFacility: () => mockUseFacility(),
}));

vi.mock('../services/apiClient', () => ({
  apiClient: vi.fn().mockResolvedValue({ items: [{ id: 'cli-1', companyName: 'Everest Retail', accountCode: 'EVR' }] }),
}));

vi.mock('../services/monitoringAnalyticsApi', () => ({
  monitoringAnalyticsApi: {
    getOverview: vi.fn(),
    getAlerts: vi.fn(),
    getAlertDetail: vi.fn(),
    getRules: vi.fn(),
    getEvaluations: vi.fn(),
    createRule: vi.fn(),
    updateRule: vi.fn(),
    setRuleEnabled: vi.fn(),
    evaluateRule: vi.fn(),
    evaluateScope: vi.fn(),
    acknowledgeAlert: vi.fn(),
    resolveAlert: vi.fn(),
    reopenAlert: vi.fn(),
    dismissAlert: vi.fn(),
  },
}));

const sampleOverview = {
  facilityId: 'fac-np',
  facilityCode: 'NP-KTM',
  facilityName: 'Kathmandu Hub',
  facilityTimezone: 'Asia/Kathmandu',
  countryCode: 'NP',
  facilityLocalDate: '2026-12-14',
  clientId: null,
  evaluatedAtUtc: '2026-12-14T10:00:00Z',
  evaluationState: 'EvaluatedAlertsActive',
  activeAlertCount: 2,
  acknowledgedAlertCount: 1,
  resolvedAlertCount: 3,
  dismissedAlertCount: 0,
  totalHistoricalAlertCount: 6,
  newlyGenerated24hCount: 2,
  acknowledged24hCount: 1,
  resolved24hCount: 1,
  criticalActiveCount: 1,
  highActiveCount: 2,
  mediumActiveCount: 0,
  lowActiveCount: 0,
  totalRuleCount: 3,
  enabledRuleCount: 2,
  disabledRuleCount: 1,
  lastSuccessfulEvaluationUtc: '2026-12-14T09:55:00Z',
  failedOrIncompleteEvaluationsCount: 0,
  isStale: false,
  staleReason: null,
  scheduledWorkerEnabled: false,
  notificationChannelsProductionEnabled: false,
  categoryBreakdown: [{ category: 'Inventory', activeCount: 2, acknowledgedCount: 1, totalCount: 4 }],
  facilityBreakdown: [{ facilityId: 'fac-np', facilityCode: 'NP-KTM', facilityName: 'Kathmandu Hub', activeCount: 3, criticalCount: 1 }],
  clientBreakdown: [{ clientId: 'cli-1', clientName: 'Everest Retail', activeCount: 3, criticalCount: 1 }],
  trend: [{ dateUtc: '2026-12-14T00:00:00Z', alertsCreated: 2, alertsResolved: 1, evaluationRuns: 3 }],
  hiddenRestrictedDomains: [],
};

const sampleAlert: MonitoringAlertDto = {
  id: 'al-1',
  clientId: 'cli-1',
  facilityId: 'fac-np',
  ruleId: 'rule-1',
  evidenceKey: 'stock:item-1',
  observedValue: 2,
  explanation: 'StockAvailable: 2 LessThan 10 Units. Advisory evidence only.',
  severity: 'High',
  status: 'Active',
  firstObservedAtUtc: '2026-12-14T09:00:00Z',
  lastObservedAtUtc: '2026-12-14T09:55:00Z',
  resolutionNotes: '',
  ruleVersionSnapshot: 1,
  ruleNameSnapshot: 'Low Stock NP',
  metricSnapshot: 'StockAvailable',
  categorySnapshot: 'Inventory',
  comparisonSnapshot: 'LessThan',
  thresholdSnapshot: 10,
  thresholdUnitSnapshot: 'Units',
  evidenceAvailabilityStatus: 'Authoritative',
  occurrenceCount: 2,
};

describe('Phase 7.5.6: Monitoring & Alerts Frontend Module', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    mockUseAuth.mockReturnValue({
      user: { id: 'u-1', email: 'staff@nexus.local', userType: UserType.Staff, isSuperAdmin: false, roles: ['WarehouseManager'] },
      hasPermission: (p: string) =>
        ['analytics:monitoring:view', 'analytics:monitoring:manage', 'analytics:monitoring:alerts:manage', 'analytics:monitoring:evaluate'].includes(p),
      hasAnyPermission: () => true,
      hasRole: () => false,
    });
    mockUseFacility.mockReturnValue({
      activeFacility: { id: 'fac-np', facilityCode: 'NP-KTM', name: 'Kathmandu Hub', timezone: 'Asia/Kathmandu' },
    });
    vi.mocked(monitoringAnalyticsApi.getOverview).mockResolvedValue(sampleOverview);
    vi.mocked(monitoringAnalyticsApi.getAlerts).mockResolvedValue({ items: [sampleAlert], totalCount: 1, pageNumber: 1, pageSize: 20 });
    vi.mocked(monitoringAnalyticsApi.getAlertDetail).mockResolvedValue({
      alert: sampleAlert,
      facilityCode: 'NP-KTM',
      facilityName: 'Kathmandu Hub',
      facilityTimezone: 'Asia/Kathmandu',
      countryCode: 'NP',
      clientName: 'Everest Retail',
      currentRuleVersion: 2,
      currentRuleThreshold: 25,
      currentRuleEnabled: true,
      isStaleEvidence: false,
      staleEvidenceReason: 'Alert reflects the latest evaluation observation.',
      notificationDispatchedExternally: false,
    });
    vi.mocked(monitoringAnalyticsApi.getRules).mockResolvedValue([
      {
        id: 'rule-1',
        clientId: 'cli-1',
        facilityId: 'fac-np',
        name: 'Low Stock NP',
        metric: 'StockAvailable',
        comparison: 'LessThan',
        threshold: 25,
        severity: 'High',
        enabled: true,
        ruleVersion: 2,
        category: 'Inventory',
        thresholdUnit: 'Units',
        evaluationWindowDays: 30,
        cooldownMinutes: 0,
        lastEvaluatedAtUtc: '2026-12-14T09:55:00Z',
        lastEvaluationStatus: 'Succeeded',
      },
    ]);
    vi.mocked(monitoringAnalyticsApi.getEvaluations).mockResolvedValue({
      items: [
        {
          id: 'run-1',
          clientId: 'cli-1',
          facilityId: 'fac-np',
          ruleId: 'rule-1',
          ruleNameSnapshot: 'Low Stock NP',
          ruleVersionSnapshot: 2,
          metricSnapshot: 'StockAvailable',
          categorySnapshot: 'Inventory',
          triggerSource: 'Manual',
          startedAtUtc: '2026-12-14T09:54:59Z',
          completedAtUtc: '2026-12-14T09:55:00Z',
          outcome: 'EvaluatedAlertsActive',
          observationsCount: 4,
          breachesCount: 1,
          alertsCreatedCount: 1,
          alertsUpdatedCount: 0,
          alertsReopenedCount: 0,
          alertsAutoResolvedCount: 0,
          deduplicatedCount: 0,
          insufficientEvidenceCount: 0,
          evidenceBasis: 'Authoritative source observations.',
        },
      ],
      totalCount: 1,
      pageNumber: 1,
      pageSize: 20,
    });
  });

  it('blocks Driver accounts immediately without calling monitoring APIs', () => {
    mockUseAuth.mockReturnValue({
      user: { id: 'drv-1', email: 'driver@nexus.local', userType: UserType.Driver, isSuperAdmin: false, roles: [] },
      hasPermission: () => false,
      hasAnyPermission: () => false,
      hasRole: () => false,
    });
    render(<RouterProvider><MonitoringAlertsPage /></RouterProvider>);
    expect(screen.getByTestId('monitoring-role-denied')).toBeTruthy();
    expect(monitoringAnalyticsApi.getOverview).not.toHaveBeenCalled();
  });

  it('renders Monitoring Overview with evaluation state banner, KPIs, and Error/Retry recovery', async () => {
    vi.mocked(monitoringAnalyticsApi.getOverview).mockRejectedValueOnce(new Error('Service temporarily unavailable'));
    render(<RouterProvider><MonitoringAlertsPage /></RouterProvider>);

    await waitFor(() => {
      expect(screen.getByTestId('analytics-error-state')).toBeTruthy();
    });

    fireEvent.click(screen.getByRole('button', { name: /Retry/i }));

    await waitFor(() => {
      expect(screen.getByTestId('monitoring-eval-state-banner')).toBeTruthy();
      expect(screen.getByTestId('kpi-active-alerts').textContent).toContain('2');
      expect(screen.getByTestId('monitoring-severity-chart')).toBeTruthy();
    });
  });

  it('navigates across Alerts, Rules, and Evaluations tabs and inspects immutable alert snapshot', async () => {
    vi.mocked(monitoringAnalyticsApi.acknowledgeAlert).mockResolvedValue({ ...sampleAlert, status: 'Acknowledged' });
    render(<RouterProvider><MonitoringAlertsPage /></RouterProvider>);

    await waitFor(() => expect(screen.getByTestId('monitoring-overview-panel')).toBeTruthy());

    // Switch to Alerts tab and open detail modal
    fireEvent.click(screen.getByTestId('monitoring-tab-alerts'));
    await waitFor(() => expect(screen.getByTestId('monitoring-alerts-table')).toBeTruthy());

    fireEvent.click(screen.getByTestId('inspect-alert-al-1'));
    await waitFor(() => {
      const content = screen.getByTestId('alert-detail-content').textContent ?? '';
      expect(content).toContain('Low Stock NP (v1)');
      expect(content).toContain('Current Rule: v2');
    });

    fireEvent.click(screen.getByTestId('btn-acknowledge-alert'));
    await waitFor(() => expect(monitoringAnalyticsApi.acknowledgeAlert).toHaveBeenCalledWith('al-1', ''));

    // Close modal, switch to Rules tab
    fireEvent.keyDown(window, { key: 'Escape' });
    fireEvent.click(screen.getByTestId('monitoring-tab-rules'));
    await waitFor(() => expect(screen.getByTestId('monitoring-rules-table')).toBeTruthy());

    // Switch to Evaluations tab
    fireEvent.click(screen.getByTestId('monitoring-tab-evaluations'));
    await waitFor(() => expect(screen.getByTestId('monitoring-evaluations-table')).toBeTruthy());
  });

  it('surfaces StaleEvaluation overview banner and StaleEvidenceOnly evaluation outcome cleanly', async () => {
    vi.mocked(monitoringAnalyticsApi.getOverview).mockResolvedValue({
      ...sampleOverview,
      evaluationState: 'StaleEvaluation',
      isStale: true,
      staleReason: '1 of 1 applicable rules observed only stale analytical projections.',
      lastSuccessfulEvaluationUtc: '2026-12-10T09:55:00Z',
    });
    vi.mocked(monitoringAnalyticsApi.getEvaluations).mockResolvedValue({
      items: [
        {
          id: 'run-stale-1',
          clientId: 'cli-1',
          facilityId: 'fac-np',
          ruleId: 'rule-1',
          ruleNameSnapshot: 'NP Freight Variance',
          ruleVersionSnapshot: 1,
          metricSnapshot: 'FreightVariancePercent',
          categorySnapshot: 'Transportation',
          triggerSource: 'Manual',
          startedAtUtc: '2026-12-14T09:59:59Z',
          completedAtUtc: '2026-12-14T10:00:00Z',
          outcome: 'StaleEvidenceOnly',
          observationsCount: 0,
          breachesCount: 0,
          alertsCreatedCount: 0,
          alertsUpdatedCount: 0,
          alertsReopenedCount: 0,
          alertsAutoResolvedCount: 0,
          deduplicatedCount: 0,
          insufficientEvidenceCount: 1,
          evidenceBasis: 'Stale analytical projections never create, reopen, or auto-resolve alerts.',
        },
      ],
      totalCount: 1,
      pageNumber: 1,
      pageSize: 20,
    });

    render(<RouterProvider><MonitoringAlertsPage /></RouterProvider>);

    await waitFor(() => {
      const banner = screen.getByTestId('monitoring-eval-state-banner').textContent ?? '';
      expect(banner).toContain('Stale Monitoring Evaluation');
      expect(banner).toContain('stale analytical projections');
    });

    fireEvent.click(screen.getByTestId('monitoring-tab-evaluations'));
    await waitFor(() => {
      const table = screen.getByTestId('monitoring-evaluations-table').textContent ?? '';
      expect(table).toContain('StaleEvidenceOnly');
    });
  });
});
