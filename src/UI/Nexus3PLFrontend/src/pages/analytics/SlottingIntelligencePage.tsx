import React, { useEffect, useState } from 'react';
import { useAuth } from '../../context/AuthContext';
import { useFacility } from '../../context/FacilityContext';
import { PermissionGuard } from '../../components/auth/PermissionGuard';
import { apiClient } from '../../services/apiClient';
import { UserType } from '../../types/auth';
import { AnalyticsFilterBar, AnalyticsEmptyState } from '../../components/analytics';
import { SpaceUtilizationCapacityTab } from './Slotting/SpaceUtilizationCapacityTab';
import { SlottingAnalysisCompatibilityTab } from './Slotting/SlottingAnalysisCompatibilityTab';
import { SlottingSimulationsRecommendationsTab } from './Slotting/SlottingSimulationsRecommendationsTab';
import { ProductAffinityClusteringTab } from './Slotting/ProductAffinityClusteringTab';
import '../../styles/analytics.css';

type SlottingTabKey = 'space' | 'compatibility' | 'simulations' | 'affinity';

interface ClientSummary {
  id: string;
  accountCode: string;
  companyName: string;
}

function getCanonicalUtcDateIso(): string {
  return new Date().toISOString().slice(0, 10);
}

function getFacilityLocalDateIso(timeZone?: string | null): string {
  const tz = timeZone && timeZone.trim() ? timeZone.trim() : 'UTC';
  try {
    return new Intl.DateTimeFormat('en-CA', {
      timeZone: tz,
      year: 'numeric',
      month: '2-digit',
      day: '2-digit',
    }).format(new Date());
  } catch {
    return new Date().toISOString().slice(0, 10);
  }
}

export const SlottingIntelligencePage: React.FC = () => {
  const { user, hasPermission, hasAnyPermission } = useAuth();
  const { activeFacility } = useFacility();

  const isDriver = user?.userType === UserType.Driver;
  const isClient = user?.userType === UserType.Client;
  const canViewSpace = hasPermission('analytics:warehouse-heatmap:view');
  const canViewSlotting = hasPermission('analytics:slotting:view');
  const canManageSlotting = hasPermission('analytics:slotting:manage');

  const [activeTab, setActiveTab] = useState<SlottingTabKey>(canViewSpace ? 'space' : 'compatibility');
  const [selectedClientId, setSelectedClientId] = useState<string>('');
  const [asOfDate, setAsOfDate] = useState<string>(() => getCanonicalUtcDateIso());
  const [clients, setClients] = useState<ClientSummary[]>([]);
  const [refreshTick, setRefreshTick] = useState<number>(0);

  // Scope-switch reset on facility change
  useEffect(() => {
    setSelectedClientId('');
    setAsOfDate(getCanonicalUtcDateIso());
    setClients([]);

    if (!activeFacility || isDriver || isClient) return;
    if (!hasAnyPermission(['analytics:warehouse-heatmap:view', 'analytics:slotting:view'])) return;

    const controller = new AbortController();
    apiClient<any>(`/api/v1/clients?facilityId=${activeFacility.id}&pageSize=100`, { signal: controller.signal })
      .then((res) => {
        if (controller.signal.aborted) return;
        const list = Array.isArray(res) ? res : Array.isArray(res?.items) ? res.items : [];
        setClients(
          list.map((c: any) => ({
            id: c.id || c.clientId,
            accountCode: c.accountCode || c.clientCode || 'CLI',
            companyName: c.companyName || c.name || c.clientCode || 'Client',
          }))
        );
      })
      .catch(() => {
        if (!controller.signal.aborted) setClients([]);
      });

    return () => controller.abort();
  }, [activeFacility?.id, isDriver, isClient, hasAnyPermission]);

  if (isDriver) {
    return (
      <div className="analytics-page" data-testid="slotting-intelligence-driver-denied">
        <div className="analytics-state-box tone-danger" role="alert">
          <h3>403 Forbidden — Driver Access Restricted</h3>
          <p>Driver principals are explicitly prohibited from accessing warehouse space utilization, slotting optimization, and product affinity intelligence.</p>
        </div>
      </div>
    );
  }

  if (isClient) {
    return (
      <div className="analytics-page" data-testid="slotting-intelligence-client-denied">
        <div className="analytics-state-box tone-danger" role="alert">
          <h3>403 Forbidden — Internal Staff Analytics Only</h3>
          <p>Warehouse-wide geometry, slotting optimization economics, and multi-tenant affinity mining are restricted to authorized internal warehouse staff.</p>
        </div>
      </div>
    );
  }

  const effectiveClientId = selectedClientId || undefined;
  const scopeKey = `${activeFacility?.id ?? 'NONE'}::${effectiveClientId ?? 'ALL'}::${asOfDate}`;
  const facilityTz = activeFacility?.timezone || 'UTC';
  const facilityLocalDate = getFacilityLocalDateIso(facilityTz);

  return (
    <PermissionGuard requiredPermissions={['analytics:warehouse-heatmap:view', 'analytics:slotting:view']}>
      <div className="analytics-page" data-testid="slotting-intelligence-page">
        <div className="analytics-header-row" style={{ marginBottom: 14 }}>
          <div>
            <h1 style={{ margin: 0, fontSize: 22 }}>Space Utilization, Slotting Optimization &amp; Product Affinity</h1>
            <p style={{ margin: '4px 0 0', fontSize: 13, color: '#64748b' }}>
              Deterministic capacity snapshots, 2D geometric floor packing, multi-country advisory relocation simulations, and frequentist BY-FDR market-basket affinity clustering.
            </p>
          </div>
          <button
            type="button"
            className="btn btn-secondary"
            onClick={() => setRefreshTick((t) => t + 1)}
            data-testid="slotting-global-refresh-btn"
          >
            Refresh View
          </button>
        </div>

        {!activeFacility ? (
          <AnalyticsEmptyState
            title="Select an Active Facility"
            description="Choose an authorized warehouse facility in the top bar to inspect space utilization, slotting compatibility, simulations, and product affinity."
          />
        ) : (
          <>
            <AnalyticsFilterBar
              facilityName={activeFacility.name}
              facilityCode={activeFacility.facilityCode}
              facilityTimezone={facilityTz}
              facilityLocalDate={facilityLocalDate}
              clients={clients}
              selectedClientId={selectedClientId}
              onClientChange={(cid) => setSelectedClientId(cid)}
              asOfDate={asOfDate}
              onAsOfDateChange={setAsOfDate}
              showDateFilter={activeTab === 'space'}
              isClientUser={false}
              onRefresh={() => setRefreshTick((t) => t + 1)}
            />

            <div className="analytics-tabs" role="tablist" aria-label="Space and Slotting Intelligence Tabs" style={{ marginBottom: 16 }}>
              {canViewSpace && (
                <button
                  type="button"
                  role="tab"
                  aria-selected={activeTab === 'space'}
                  className={`analytics-tab-btn ${activeTab === 'space' ? 'active' : ''}`}
                  onClick={() => setActiveTab('space')}
                  data-testid="tab-btn-space"
                >
                  Space Utilization &amp; Capacity
                </button>
              )}
              {canViewSlotting && (
                <>
                  <button
                    type="button"
                    role="tab"
                    aria-selected={activeTab === 'compatibility'}
                    className={`analytics-tab-btn ${activeTab === 'compatibility' ? 'active' : ''}`}
                    onClick={() => setActiveTab('compatibility')}
                    data-testid="tab-btn-compatibility"
                  >
                    Slotting Analysis &amp; 2D Packing
                  </button>
                  <button
                    type="button"
                    role="tab"
                    aria-selected={activeTab === 'simulations'}
                    className={`analytics-tab-btn ${activeTab === 'simulations' ? 'active' : ''}`}
                    onClick={() => setActiveTab('simulations')}
                    data-testid="tab-btn-simulations"
                  >
                    Optimization Simulations &amp; Recommendations
                  </button>
                  <button
                    type="button"
                    role="tab"
                    aria-selected={activeTab === 'affinity'}
                    className={`analytics-tab-btn ${activeTab === 'affinity' ? 'active' : ''}`}
                    onClick={() => setActiveTab('affinity')}
                    data-testid="tab-btn-affinity"
                  >
                    Product Affinity &amp; Clustering
                  </button>
                </>
              )}
            </div>

            {activeTab === 'space' && canViewSpace && (
              <SpaceUtilizationCapacityTab
                key={`space::${scopeKey}`}
                facilityId={activeFacility.id}
                facilityName={activeFacility.name}
                facilityTimezone={facilityTz}
                asOfDateUtc={asOfDate}
                effectiveClientId={effectiveClientId}
                canManage={canManageSlotting}
                refreshTick={refreshTick}
              />
            )}

            {activeTab === 'compatibility' && canViewSlotting && (
              <SlottingAnalysisCompatibilityTab
                key={`compat::${scopeKey}`}
                facilityId={activeFacility.id}
                effectiveClientId={effectiveClientId}
                refreshTick={refreshTick}
              />
            )}

            {activeTab === 'simulations' && canViewSlotting && (
              <SlottingSimulationsRecommendationsTab
                key={`sim::${scopeKey}`}
                facilityId={activeFacility.id}
                effectiveClientId={effectiveClientId}
                canManage={canManageSlotting}
                refreshTick={refreshTick}
              />
            )}

            {activeTab === 'affinity' && canViewSlotting && (
              <ProductAffinityClusteringTab
                key={`affinity::${scopeKey}`}
                facilityId={activeFacility.id}
                effectiveClientId={effectiveClientId}
                canManage={canManageSlotting}
                refreshTick={refreshTick}
              />
            )}
          </>
        )}
      </div>
    </PermissionGuard>
  );
};
