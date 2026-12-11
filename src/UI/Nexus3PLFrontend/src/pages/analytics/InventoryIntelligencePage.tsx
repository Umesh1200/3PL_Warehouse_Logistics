import React, { useEffect, useState } from 'react';
import { AppIcon } from '../../components/common/AppIcon';
import { PermissionGuard } from '../../components/auth/PermissionGuard';
import {
  AdvisoryNoticeBanner,
  AnalyticsEmptyState,
  AnalyticsFilterBar,
} from '../../components/analytics';
import { useAuth } from '../../context/AuthContext';
import { useFacility } from '../../context/FacilityContext';
import {
  inventoryIntelligenceApi,
  type AnalyticsClientOption,
  type ObservationWindowValue,
} from '../../services/inventoryIntelligenceApi';
import { InventoryHealthHeatmapTab } from './InventoryHealthHeatmapTab';
import { AbcClassificationTab } from './AbcClassificationTab';
import { SkuVelocityTab } from './SkuVelocityTab';
import { InventoryAgingTab } from './InventoryAgingTab';
import '../../styles/analytics.css';

type InventoryTabKey = 'health' | 'abc' | 'velocity' | 'aging';

const TABS: { key: InventoryTabKey; label: string; icon: 'MapPin' | 'BarChart3' | 'TrendingUp' | 'Clock' }[] = [
  { key: 'health', label: 'Inventory Health & Spatial Heatmap', icon: 'MapPin' },
  { key: 'abc', label: 'ABC Classification & Migration', icon: 'BarChart3' },
  { key: 'velocity', label: 'SKU Velocity & Multi-Window Trends', icon: 'TrendingUp' },
  { key: 'aging', label: 'Inventory Aging & Dead Stock', icon: 'Clock' },
];

export const InventoryIntelligencePage: React.FC = () => {
  const { user, isClient, isDriver, isSuperAdmin, hasPermission } = useAuth();
  const { activeFacility, isLoadingFacilities } = useFacility();

  const [activeTab, setActiveTab] = useState<InventoryTabKey>('health');
  const [clients, setClients] = useState<AnalyticsClientOption[]>([]);
  const [selectedClientId, setSelectedClientId] = useState<string>('');
  const [asOfDate, setAsOfDate] = useState<string>(() => new Date().toISOString().slice(0, 10));
  const [observationWindow, setObservationWindow] = useState<ObservationWindowValue>('Days90');
  const [refreshTick, setRefreshTick] = useState(0);

  useEffect(() => {
    if (isDriver || isClient || !activeFacility?.id) {
      setClients([]);
      return;
    }
    // Reset client selection when switching facilities to prevent stale cross-facility filter leaks
    setSelectedClientId('');
    let cancelled = false;
    inventoryIntelligenceApi
      .getClients()
      .then((list) => {
        if (!cancelled) setClients(list);
      })
      .catch(() => {
        if (!cancelled) setClients([]);
      });
    return () => {
      cancelled = true;
    };
  }, [activeFacility?.id, isClient, isDriver]);

  // Explicit Driver exclusion complementing backend authorization
  if (isDriver) {
    return (
      <div className="analytics-state-box" role="alert" data-testid="inventory-intelligence-driver-denied">
        <AppIcon name="ShieldAlert" size={28} />
        <h4>403 — Access Denied</h4>
        <p>Driver accounts are not authorized to access Inventory Intelligence analytics.</p>
      </div>
    );
  }

  const effectiveClientId = isClient ? user?.tenantId ?? null : selectedClientId || null;
  const canManageAbc = !isClient && (isSuperAdmin || hasPermission('analytics:abc-policy:manage'));
  const canManageAging = !isClient && (isSuperAdmin || hasPermission('analytics:inventory-aging:manage'));

  return (
    <PermissionGuard requiredPermission="analytics:inventory-health:view">
      <div className="analytics-page" data-testid="inventory-intelligence-page">
        <div className="analytics-header-row">
          <div className="analytics-title-group">
            <h2>Inventory Intelligence</h2>
            <p>
              Authoritative multi-country inventory health, spatial capacity heatmap, ABC Pareto classification, velocity trends, and aging analytics.
            </p>
          </div>
        </div>

        <AdvisoryNoticeBanner />

        {isLoadingFacilities ? (
          <AnalyticsEmptyState
            title="Loading Facility Context…"
            description="Resolving your active warehouse facility before loading analytics."
          />
        ) : !activeFacility ? (
          <AnalyticsEmptyState
            title="No Active Facility Selected"
            description="Select an authorized warehouse facility in the top header to view Inventory Intelligence."
          />
        ) : (
          <>
            <AnalyticsFilterBar
              facilityCode={activeFacility.facilityCode}
              facilityName={activeFacility.name}
              facilityTimezone={activeFacility.timezone}
              countryCode={activeFacility.countryCode}
              isClientUser={isClient}
              clientLabel={user?.companyName}
              clients={clients}
              selectedClientId={selectedClientId}
              onClientChange={setSelectedClientId}
              asOfDate={asOfDate}
              onAsOfDateChange={setAsOfDate}
              showDateFilter={activeTab === 'health' || activeTab === 'aging'}
              observationWindow={observationWindow}
              onObservationWindowChange={setObservationWindow}
              showWindowFilter={activeTab === 'abc' || activeTab === 'velocity'}
              onRefresh={() => setRefreshTick((n) => n + 1)}
            />

            <div className="analytics-tabs" role="tablist" aria-label="Inventory Intelligence views">
              {TABS.map((t) => (
                <button
                  key={t.key}
                  type="button"
                  role="tab"
                  aria-selected={activeTab === t.key}
                  className={`analytics-tab-btn${activeTab === t.key ? ' active' : ''}`}
                  onClick={() => setActiveTab(t.key)}
                  data-testid={`analytics-tab-${t.key}`}
                >
                  <AppIcon name={t.icon} size={15} />
                  <span>{t.label}</span>
                </button>
              ))}
            </div>

            {activeTab === 'health' && (
              <InventoryHealthHeatmapTab
                facilityId={activeFacility.id}
                countryCode={activeFacility.countryCode}
                clientId={effectiveClientId}
                asOfDate={asOfDate}
                isClientUser={isClient}
                refreshTick={refreshTick}
              />
            )}
            {activeTab === 'abc' && (
              <AbcClassificationTab
                facilityId={activeFacility.id}
                countryCode={activeFacility.countryCode}
                clientId={effectiveClientId}
                observationWindow={observationWindow}
                canManageAbc={canManageAbc}
                refreshTick={refreshTick}
              />
            )}
            {activeTab === 'velocity' && (
              <SkuVelocityTab
                facilityId={activeFacility.id}
                clientId={effectiveClientId}
                observationWindow={observationWindow}
                isClientUser={isClient}
                refreshTick={refreshTick}
              />
            )}
            {activeTab === 'aging' && (
              <InventoryAgingTab
                facilityId={activeFacility.id}
                countryCode={activeFacility.countryCode}
                clientId={effectiveClientId}
                asOfDate={asOfDate}
                canManageAging={canManageAging}
                refreshTick={refreshTick}
              />
            )}
          </>
        )}
      </div>
    </PermissionGuard>
  );
};
