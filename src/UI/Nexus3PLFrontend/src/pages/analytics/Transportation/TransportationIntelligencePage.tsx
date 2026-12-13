import React, { useEffect, useState } from 'react';
import { useAuth } from '../../../context/AuthContext';
import { useFacility } from '../../../context/FacilityContext';
import { PermissionGuard } from '../../../components/auth/PermissionGuard';
import { AnalyticsFilterBar } from '../../../components/analytics';
import type { AnalyticsClientOption, ObservationWindowValue } from '../../../services/inventoryIntelligenceApi';
import {
  getTransportationClients,
  type TransportationCarrierOverviewRowDto,
  type TransportationOverviewDto,
} from '../../../services/transportationIntelligenceApi';

const WINDOW_DAYS: Record<ObservationWindowValue, number> = {
  Days30: 30,
  Days90: 90,
  Days180: 180,
  Days365: 365,
};
import { TransportationOverviewTab } from './TransportationOverviewTab';
import { CarrierPerformanceTab } from './CarrierPerformanceTab';
import { TransitExceptionsTab } from './TransitExceptionsTab';
import { FreightCostsReconciliationTab } from './FreightCostsReconciliationTab';

type TransportTab = 'overview' | 'carriers' | 'transit' | 'freight';

function isoDaysAgo(days: number): string {
  const d = new Date();
  d.setUTCDate(d.getUTCDate() - days);
  return d.toISOString().slice(0, 10);
}

export const TransportationIntelligencePage: React.FC = () => {
  const { user, hasPermission, hasAnyPermission } = useAuth();
  const { activeFacility } = useFacility();

  const userType = String(user?.userType ?? '');
  const isDriver = userType === 'Driver';
  const isClient = userType === 'Client';

  const canViewPerformance = hasPermission('analytics:transportation:view');
  const canRecalculate = hasPermission('analytics:transportation:manage') && !isClient;
  const canViewFinancials = hasPermission('analytics:transportation:financial:view') && !isClient;
  const canViewClaims = hasPermission('analytics:transportation:claims:view');
  const canAccessAny = hasAnyPermission([
    'analytics:transportation:view',
    'analytics:transportation:claims:view',
    'analytics:transportation:financial:view',
  ]);

  const [activeTab, setActiveTab] = useState<TransportTab>(() =>
    canViewPerformance ? 'overview' : canViewFinancials ? 'freight' : 'transit',
  );
  const [windowCode, setWindowCode] = useState<ObservationWindowValue>('Days30');
  const [clients, setClients] = useState<AnalyticsClientOption[]>([]);
  const [selectedClientId, setSelectedClientId] = useState<string>('');
  const [carriers, setCarriers] = useState<TransportationCarrierOverviewRowDto[]>([]);
  const [selectedCarrierCode, setSelectedCarrierCode] = useState<string>('');
  const [refreshTick, setRefreshTick] = useState(0);

  const facilityId = activeFacility?.id ?? '';
  const effectiveClientId = isClient ? (user?.tenantId ?? null) : (selectedClientId || null);
  const windowDays = WINDOW_DAYS[windowCode] ?? 30;
  const startDate = isoDaysAgo(windowDays);
  const endDate = isoDaysAgo(0);

  // Scope-switch reset: clear carrier drill-down & stale overview cache immediately on facility/client change
  useEffect(() => {
    setCarriers([]);
    setSelectedCarrierCode('');
  }, [facilityId, effectiveClientId]);

  // Load authorized clients for Staff facility filter
  useEffect(() => {
    if (isDriver || isClient || !canAccessAny || !facilityId) {
      setClients([]);
      return;
    }
    const controller = new AbortController();
    getTransportationClients(controller.signal)
      .then((list) => {
        if (!controller.signal.aborted) {
          setClients(list.map((c) => ({ id: c.id, companyName: c.companyName, accountCode: c.accountCode })));
        }
      })
      .catch(() => {
        if (!controller.signal.aborted) setClients([]);
      });
    return () => controller.abort();
  }, [isDriver, isClient, canAccessAny, facilityId]);

  // Explicit Driver denial (zero API calls fired)
  if (isDriver) {
    return (
      <div className="analytics-page" data-testid="transport-driver-denied">
        <div className="analytics-notice error">
          <strong>403 Forbidden — Driver Access Prohibited:</strong> Transportation &amp; Carrier Analytics is restricted to authorized warehouse Staff and scoped Client accounts.
        </div>
      </div>
    );
  }

  const handleOverviewLoaded = (ov: TransportationOverviewDto) => {
    setCarriers(ov.carrierScorecards);
    if (!selectedCarrierCode && ov.carrierScorecards.length > 0) {
      setSelectedCarrierCode(ov.carrierScorecards[0].carrierCode);
    }
  };

  const handleSelectCarrierFromOverview = (code: string) => {
    setSelectedCarrierCode(code);
    setActiveTab('carriers');
  };

  const scopeKey = `${facilityId}:${effectiveClientId ?? 'all'}:${windowDays}`;

  return (
    <PermissionGuard
      requiredPermissions={[
        'analytics:transportation:view',
        'analytics:transportation:claims:view',
        'analytics:transportation:financial:view',
      ]}
      fallback={
        <div className="analytics-page" data-testid="transport-permission-denied">
          <div className="analytics-notice error">
            <strong>403 Forbidden:</strong> You do not have permission to view Transportation &amp; Carrier Analytics.
          </div>
        </div>
      }
    >
      <div className="analytics-page" data-testid="transportation-intelligence-page">
        <div className="analytics-page-header">
          <div>
            <h1>Transportation &amp; Carrier Intelligence</h1>
            <p className="analytics-page-subtitle">
              Multi-country carrier SLA compliance, empirical transit-time percentiles, delivery exceptions, and native-currency freight reconciliation.
            </p>
          </div>
        </div>

        <AnalyticsFilterBar
          facilityCode={activeFacility?.facilityCode ?? 'FAC'}
          facilityName={activeFacility?.name ?? 'Active Facility'}
          facilityTimezone={activeFacility?.timezone}
          countryCode={activeFacility?.countryCode}
          isClientUser={isClient}
          clientLabel={isClient ? 'Your Tenant Scope (Locked)' : undefined}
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
              data-testid="transport-refresh-btn"
            >
              Refresh Data
            </button>
          }
        />

        {/* Enterprise Tab Navigation */}
        <div className="analytics-tabs" role="tablist" aria-label="Transportation Intelligence Sections">
          {canViewPerformance && (
            <button
              type="button"
              role="tab"
              aria-selected={activeTab === 'overview'}
              className={`analytics-tab ${activeTab === 'overview' ? 'active' : ''}`}
              onClick={() => setActiveTab('overview')}
              data-testid="transport-tab-overview"
            >
              Overview &amp; Performance
            </button>
          )}
          {canViewPerformance && (
            <button
              type="button"
              role="tab"
              aria-selected={activeTab === 'carriers'}
              className={`analytics-tab ${activeTab === 'carriers' ? 'active' : ''}`}
              onClick={() => setActiveTab('carriers')}
              data-testid="transport-tab-carriers"
            >
              Carrier Scorecards &amp; SLA
            </button>
          )}
          {(canViewPerformance || canViewClaims) && (
            <button
              type="button"
              role="tab"
              aria-selected={activeTab === 'transit'}
              className={`analytics-tab ${activeTab === 'transit' ? 'active' : ''}`}
              onClick={() => setActiveTab('transit')}
              data-testid="transport-tab-transit"
            >
              Transit Times &amp; Exceptions
            </button>
          )}
          <button
            type="button"
            role="tab"
            aria-selected={activeTab === 'freight'}
            className={`analytics-tab ${activeTab === 'freight' ? 'active' : ''}`}
            onClick={() => setActiveTab('freight')}
            data-testid="transport-tab-freight"
          >
            Freight Costs &amp; Reconciliation
          </button>
        </div>

        {/* Scope-keyed tab mount prevents stale cross-facility/client state */}
        {!facilityId ? (
          <div className="analytics-notice info" data-testid="transport-no-facility">
            Select an active facility from the header to inspect transportation analytics.
          </div>
        ) : (
          <div key={scopeKey}>
            {activeTab === 'overview' && canViewPerformance && (
              <TransportationOverviewTab
                facilityId={facilityId}
                clientId={effectiveClientId}
                startDate={startDate}
                endDate={endDate}
                isClientUser={isClient}
                canRecalculate={canRecalculate}
                refreshTick={refreshTick}
                onSelectCarrier={handleSelectCarrierFromOverview}
                onOverviewLoaded={handleOverviewLoaded}
              />
            )}
            {activeTab === 'carriers' && canViewPerformance && (
              <CarrierPerformanceTab
                facilityId={facilityId}
                clientId={effectiveClientId}
                startDate={startDate}
                endDate={endDate}
                carriers={carriers}
                selectedCarrierCode={selectedCarrierCode}
                onSelectCarrier={setSelectedCarrierCode}
                refreshTick={refreshTick}
              />
            )}
            {activeTab === 'transit' && (canViewPerformance || canViewClaims) && (
              <TransitExceptionsTab
                facilityId={facilityId}
                clientId={effectiveClientId}
                startDate={startDate}
                endDate={endDate}
                carriers={carriers}
                selectedCarrierCode={selectedCarrierCode}
                onSelectCarrier={setSelectedCarrierCode}
                canViewClaims={canViewClaims}
                refreshTick={refreshTick}
              />
            )}
            {activeTab === 'freight' && (
              <FreightCostsReconciliationTab
                facilityId={facilityId}
                clientId={effectiveClientId}
                startDate={startDate}
                endDate={endDate}
                canViewFinancials={canViewFinancials}
                isClientUser={isClient}
                refreshTick={refreshTick}
              />
            )}
          </div>
        )}
      </div>
    </PermissionGuard>
  );
};
