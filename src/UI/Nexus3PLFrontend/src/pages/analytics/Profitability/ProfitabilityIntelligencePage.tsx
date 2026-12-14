import React, { useEffect, useState } from 'react';
import { useAuth } from '../../../context/AuthContext';
import { useFacility } from '../../../context/FacilityContext';
import { PermissionGuard } from '../../../components/auth/PermissionGuard';
import { AnalyticsFilterBar } from '../../../components/analytics';
import type { AnalyticsClientOption, ObservationWindowValue } from '../../../services/inventoryIntelligenceApi';
import { getProfitabilityClients } from '../../../services/profitabilityAnalyticsApi';
import { ProfitabilityOverviewTab } from './ProfitabilityOverviewTab';
import { ClientServiceProfitabilityTab } from './ClientServiceProfitabilityTab';
import { CostToServeDriversTab } from './CostToServeDriversTab';
import { RevenueReconciliationCoverageTab } from './RevenueReconciliationCoverageTab';

type ProfitabilityTab = 'overview' | 'clients' | 'cost-to-serve' | 'reconciliation';

const WINDOW_DAYS: Record<ObservationWindowValue, number> = {
  Days30: 30,
  Days90: 90,
  Days180: 180,
  Days365: 365,
};

function isoDaysAgo(days: number): string {
  const d = new Date();
  d.setUTCDate(d.getUTCDate() - days);
  return d.toISOString().slice(0, 10);
}

export const ProfitabilityIntelligencePage: React.FC = () => {
  const { user, hasPermission } = useAuth();
  const { activeFacility } = useFacility();

  const userType = String(user?.userType ?? '');
  const isDriver = userType === 'Driver';
  const isClient = userType === 'Client';

  const canViewProfitability = hasPermission('analytics:profitability:view') && !isClient && !isDriver;
  const canRecalculate = hasPermission('analytics:profitability:manage') && !isClient && !isDriver;

  const [activeTab, setActiveTab] = useState<ProfitabilityTab>('overview');
  const [windowCode, setWindowCode] = useState<ObservationWindowValue>('Days30');
  const [clients, setClients] = useState<AnalyticsClientOption[]>([]);
  const [selectedClientId, setSelectedClientId] = useState<string>('');
  const [refreshTick, setRefreshTick] = useState(0);

  const facilityId = activeFacility?.id ?? '';
  const effectiveClientId = selectedClientId || null;
  const windowDays = WINDOW_DAYS[windowCode] ?? 30;
  const startDate = isoDaysAgo(windowDays);
  const endDate = isoDaysAgo(0);

  // Scope-switch reset: clear selected client immediately when switching facility
  useEffect(() => {
    setSelectedClientId('');
  }, [facilityId]);

  // Load authorized facility clients for Staff/SuperAdmin filter
  useEffect(() => {
    if (isDriver || isClient || !canViewProfitability || !facilityId) {
      setClients([]);
      return;
    }
    const controller = new AbortController();
    getProfitabilityClients(controller.signal)
      .then((list) => {
        if (!controller.signal.aborted) {
          setClients(list.map((c) => ({ id: c.id, companyName: c.companyName, accountCode: c.accountCode })));
        }
      })
      .catch(() => {
        if (!controller.signal.aborted) setClients([]);
      });
    return () => controller.abort();
  }, [isDriver, isClient, canViewProfitability, facilityId]);

  // Explicit Driver & Client confidentiality denial (zero API calls fired)
  if (isDriver || isClient) {
    return (
      <div className="analytics-page" data-testid="profitability-role-denied">
        <div className="analytics-notice error">
          <strong>403 Forbidden — Internal 3PL Confidentiality Boundary:</strong> Profitability &amp; Cost-to-Serve Analytics
          contains internal buy-side carrier costs, labor wage pools, and commercial contribution margins and is restricted
          exclusively to authorized warehouse Staff and SuperAdmin principals.
        </div>
      </div>
    );
  }

  const scopeKey = `${facilityId}:${effectiveClientId ?? 'all'}:${windowDays}`;

  return (
    <PermissionGuard
      requiredPermissions={['analytics:profitability:view']}
      fallback={
        <div className="analytics-page" data-testid="profitability-permission-denied">
          <div className="analytics-notice error">
            <strong>403 Forbidden:</strong> You do not have permission (<code>analytics:profitability:view</code>) to view
            Profitability &amp; Cost-to-Serve Analytics.
          </div>
        </div>
      }
    >
      <div className="analytics-page" data-testid="profitability-intelligence-page">
        <div className="analytics-page-header">
          <div>
            <h1>Profitability &amp; Cost-to-Serve Analytics</h1>
            <p className="analytics-page-subtitle">
              Multi-country Operational Contribution, tax-excluded commercial revenue reconciliation, verified shared-cost
              allocation conservation, and client/service contribution rankings.
            </p>
          </div>
        </div>

        <AnalyticsFilterBar
          facilityCode={activeFacility?.facilityCode ?? 'FAC'}
          facilityName={activeFacility?.name ?? 'Active Facility'}
          facilityTimezone={activeFacility?.timezone}
          countryCode={activeFacility?.countryCode}
          isClientUser={false}
          clients={clients}
          selectedClientId={selectedClientId}
          onClientChange={(cid) => setSelectedClientId(cid)}
          asOfDate={endDate}
          showDateFilter={false}
          observationWindow={windowCode}
          onObservationWindowChange={(w) => setWindowCode(w)}
          showWindowFilter={true}
          onRefresh={() => setRefreshTick((t) => t + 1)}
          extraActions={
            <button
              type="button"
              className="btn-secondary"
              onClick={() => setRefreshTick((t) => t + 1)}
              data-testid="prof-refresh-btn"
            >
              Refresh Data
            </button>
          }
        />

        <div className="analytics-tabs" role="tablist" aria-label="Profitability Analytics Sections">
          <button
            type="button"
            role="tab"
            aria-selected={activeTab === 'overview'}
            className={`analytics-tab ${activeTab === 'overview' ? 'active' : ''}`}
            onClick={() => setActiveTab('overview')}
            data-testid="prof-tab-overview"
          >
            Contribution Overview
          </button>
          <button
            type="button"
            role="tab"
            aria-selected={activeTab === 'clients'}
            className={`analytics-tab ${activeTab === 'clients' ? 'active' : ''}`}
            onClick={() => setActiveTab('clients')}
            data-testid="prof-tab-clients"
          >
            Client &amp; Service Profitability
          </button>
          <button
            type="button"
            role="tab"
            aria-selected={activeTab === 'cost-to-serve'}
            className={`analytics-tab ${activeTab === 'cost-to-serve' ? 'active' : ''}`}
            onClick={() => setActiveTab('cost-to-serve')}
            data-testid="prof-tab-cts"
          >
            Cost-to-Serve &amp; Allocation
          </button>
          <button
            type="button"
            role="tab"
            aria-selected={activeTab === 'reconciliation'}
            className={`analytics-tab ${activeTab === 'reconciliation' ? 'active' : ''}`}
            onClick={() => setActiveTab('reconciliation')}
            data-testid="prof-tab-reconciliation"
          >
            Reconciliation &amp; Coverage
          </button>
        </div>

        <div key={scopeKey}>
          {activeTab === 'overview' && (
            <ProfitabilityOverviewTab
              facilityId={facilityId}
              clientId={effectiveClientId}
              startDate={startDate}
              endDate={endDate}
              refreshTick={refreshTick}
              canRecalculate={canRecalculate}
              onRecalculated={() => setRefreshTick((t) => t + 1)}
            />
          )}
          {activeTab === 'clients' && (
            <ClientServiceProfitabilityTab
              facilityId={facilityId}
              clientId={effectiveClientId}
              startDate={startDate}
              endDate={endDate}
              refreshTick={refreshTick}
              onSelectClientFilter={(cid) => setSelectedClientId(cid)}
            />
          )}
          {activeTab === 'cost-to-serve' && (
            <CostToServeDriversTab
              facilityId={facilityId}
              clientId={effectiveClientId}
              startDate={startDate}
              endDate={endDate}
              refreshTick={refreshTick}
            />
          )}
          {activeTab === 'reconciliation' && (
            <RevenueReconciliationCoverageTab
              facilityId={facilityId}
              clientId={effectiveClientId}
              startDate={startDate}
              endDate={endDate}
              refreshTick={refreshTick}
            />
          )}
        </div>
      </div>
    </PermissionGuard>
  );
};
