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

/**
 * P751B-F04-R01 / P751B-F05-R01: Canonical UTC snapshot date (YYYY-MM-DD) used for all
 * DailyInventoryAgingSnapshot queries and refresh-snapshot requests.
 */
export function getCanonicalUtcDateIso(now: Date = new Date()): string {
  return now.toISOString().slice(0, 10);
}

/**
 * P751B-F04-R01: Resolve the facility's truthful local civil reporting date (YYYY-MM-DD)
 * in its authoritative IANA timezone (Nepal UTC+05:45, US DST, Europe/Berlin, etc.) for display metadata.
 */
export function getFacilityLocalDateIso(timeZone?: string | null, now: Date = new Date()): string {
  try {
    if (timeZone && timeZone.trim()) {
      return new Intl.DateTimeFormat('en-CA', {
        timeZone: timeZone.trim(),
        year: 'numeric',
        month: '2-digit',
        day: '2-digit',
      }).format(now);
    }
  } catch {
    // Fallback to UTC if timezone identifier is unrecognized by runtime
  }
  return getCanonicalUtcDateIso(now);
}

export const InventoryIntelligencePage: React.FC = () => {
  const { user, isClient, isDriver, isSuperAdmin, hasPermission } = useAuth();
  const { activeFacility, isLoadingFacilities } = useFacility();

  const [activeTab, setActiveTab] = useState<InventoryTabKey>('health');
  const [clients, setClients] = useState<AnalyticsClientOption[]>([]);
  const [selectedClientId, setSelectedClientId] = useState<string>('');
  const [asOfDate, setAsOfDate] = useState<string>(() => getCanonicalUtcDateIso());
  const [observationWindow, setObservationWindow] = useState<ObservationWindowValue>('Days90');
  const [refreshTick, setRefreshTick] = useState(0);

  // P751B-F02 & F04-R01: Synchronously reset client selection, re-initialize canonical UTC snapshot date, and abort stale client list fetches on facility change
  useEffect(() => {
    setAsOfDate(getCanonicalUtcDateIso());
    setSelectedClientId('');

    if (isDriver || isClient || !activeFacility?.id) {
      setClients([]);
      return;
    }

    const controller = new AbortController();
    inventoryIntelligenceApi
      .getClients(controller.signal)
      .then((list) => {
        if (!controller.signal.aborted) setClients(list);
      })
      .catch(() => {
        if (!controller.signal.aborted) setClients([]);
      });
    return () => {
      controller.abort();
    };
  }, [activeFacility?.id, activeFacility?.timezone, isClient, isDriver]);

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
  const selectedClient = clients.find((c) => c.id === selectedClientId) ?? null;
  const scopeKey = `${activeFacility?.id ?? 'NONE'}::${effectiveClientId ?? 'ALL'}`;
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
              facilityLocalDate={getFacilityLocalDateIso(activeFacility.timezone)}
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
                key={`health::${scopeKey}`}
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
                key={`abc::${scopeKey}`}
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
                key={`velocity::${scopeKey}`}
                facilityId={activeFacility.id}
                clientId={effectiveClientId}
                observationWindow={observationWindow}
                isClientUser={isClient}
                canCalculateVelocity={canManageAbc}
                refreshTick={refreshTick}
              />
            )}
            {activeTab === 'aging' && (
              <InventoryAgingTab
                key={`aging::${scopeKey}`}
                facilityId={activeFacility.id}
                countryCode={activeFacility.countryCode}
                facilityDefaultCurrency={activeFacility.defaultCurrencyCode}
                selectedClientCurrency={selectedClient?.currency ?? null}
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
