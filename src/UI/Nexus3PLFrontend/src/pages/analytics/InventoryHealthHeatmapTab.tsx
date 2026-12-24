import React, { useEffect, useRef, useState } from 'react';
import {
  AnalyticsEmptyState,
  AnalyticsErrorState,
  AnalyticsKpiCard,
  AnalyticsLoadingState,
  AnalyticsMethodologyNotice,
  CurrencyPartitionCard,
  FreshnessBadge,
  SpatialGridHeatmapSvg,
  type HeatmapLayerKey,
} from '../../components/analytics';
import {
  inventoryIntelligenceApi,
  type HeatmapLocationCellDto,
  type SpatialHeatmapProjectionDto,
  type SpatialHotspotDto,
  type UnifiedInventoryHealthDashboardDto,
  type WarehouseHeatmapResponseDto,
  type ZoneSpatialRollupDto,
} from '../../services/inventoryIntelligenceApi';
import { formatCurrency, formatNumber } from '../../utils/formatters';

interface Props {
  facilityId: string;
  countryCode?: string | null;
  clientId: string | null;
  asOfDate: string;
  isClientUser: boolean;
  refreshTick: number;
}

const LAYER_BITMASK: Record<HeatmapLayerKey, number> = {
  CubeUtilization: 1,
  PalletOccupancy: 2,
  InventoryAging: 8,
  SkuVelocity: 16,
  BlockedQuarantine: 64,
};

export const InventoryHealthHeatmapTab: React.FC<Props> = ({
  facilityId,
  countryCode,
  clientId,
  asOfDate,
  isClientUser,
  refreshTick,
}) => {
  const [dashboard, setDashboard] = useState<UnifiedInventoryHealthDashboardDto | null>(null);
  const [heatmap, setHeatmap] = useState<WarehouseHeatmapResponseDto | null>(null);
  const [projection, setProjection] = useState<SpatialHeatmapProjectionDto | null>(null);
  const [hotspots, setHotspots] = useState<SpatialHotspotDto[]>([]);
  const [zoneRollups, setZoneRollups] = useState<ZoneSpatialRollupDto[]>([]);
  const [selectedZoneId, setSelectedZoneId] = useState<string>('');
  const [activeLayer, setActiveLayer] = useState<HeatmapLayerKey>('CubeUtilization');
  const [selectedLoc, setSelectedLoc] = useState<HeatmapLocationCellDto | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [localRefresh, setLocalRefresh] = useState(0);
  const reqSeq = useRef(0);

  useEffect(() => {
    const seq = ++reqSeq.current;
    const controller = new AbortController();
    // Clear stale state immediately when scope changes
    setDashboard(null);
    setHeatmap(null);
    setProjection(null);
    setHotspots([]);
    setZoneRollups([]);
    setLoading(true);
    setError(null);
    setSelectedLoc(null);

    const asOfIso = asOfDate ? `${asOfDate}T00:00:00Z` : undefined;
    const layerMask = LAYER_BITMASK[activeLayer] ?? 75;

    const load = async () => {
      try {
        const [dashRes, mapRes, projRes, hsRes, zrRes] = await Promise.all([
          inventoryIntelligenceApi.getUnifiedDashboard(facilityId, clientId, asOfIso, controller.signal),
          inventoryIntelligenceApi.getWarehouseHeatmap(facilityId, {
            clientId,
            zoneId: selectedZoneId || null,
            activeLayers: layerMask,
            asOfDateUtc: asOfIso,
            signal: controller.signal,
          }),
          inventoryIntelligenceApi.getSpatialProjection(facilityId, {
            clientId,
            zoneId: selectedZoneId || null,
            activeLayers: layerMask,
            asOfDateUtc: asOfIso,
            signal: controller.signal,
          }),
          isClientUser
            ? Promise.resolve([])
            : inventoryIntelligenceApi.getSpatialHotspots(facilityId, asOfIso, controller.signal).catch(() => []),
          isClientUser
            ? Promise.resolve([])
            : inventoryIntelligenceApi.getZoneSpatialRollups(facilityId, asOfIso, controller.signal).catch(() => []),
        ]);

        if (controller.signal.aborted || seq !== reqSeq.current) return;
        setDashboard(dashRes);
        setHeatmap(mapRes);
        setProjection(projRes);
        setHotspots(hsRes);
        setZoneRollups(zrRes);
      } catch (err: unknown) {
        if (controller.signal.aborted || seq !== reqSeq.current) return;
        setDashboard(null);
        setHeatmap(null);
        setProjection(null);
        setError(err instanceof Error ? err.message : 'Failed to load Inventory Health & Spatial Heatmap.');
      } finally {
        if (!controller.signal.aborted && seq === reqSeq.current) setLoading(false);
      }
    };

    void load();
    return () => controller.abort();
  }, [facilityId, clientId, asOfDate, selectedZoneId, activeLayer, isClientUser, refreshTick, localRefresh]);

  if (loading && !dashboard) return <AnalyticsLoadingState label="Loading Inventory Health & Spatial Heatmap…" />;
  if (error) return <AnalyticsErrorState message={error} onRetry={() => setLocalRefresh((n) => n + 1)} />;
  if (!dashboard) {
    return (
      <AnalyticsEmptyState
        title="No Inventory Health Data"
        description="No inventory health projections are available for the selected facility and client scope."
      />
    );
  }

  const valuationDisplay =
    dashboard.isMixedCurrency
      ? null
      : dashboard.authoritativeTotalInventoryValuation !== null && dashboard.authoritativeTotalInventoryValuation !== undefined && dashboard.effectiveCurrency
        ? formatCurrency(dashboard.authoritativeTotalInventoryValuation, dashboard.effectiveCurrency, { countryCode: countryCode ?? undefined })
        : null;

  const locations = heatmap?.locations ?? [];

  return (
    <div className="analytics-page" data-testid="tab-panel-health">
      <div className="analytics-header-row">
        <FreshnessBadge
          calculatedAtUtc={dashboard.freshness?.agingSnapshotDateUtc ?? dashboard.generatedAtUtc}
          isStale={dashboard.freshness?.isStale}
          facilityTimezone={dashboard.facilityTimezone}
          facilityLocalDate={dashboard.facilityLocalDate}
          countryCode={countryCode}
          reason={dashboard.freshness?.stalenessReason}
        />

        {!isClientUser && zoneRollups.length > 0 && (
          <div className="analytics-filter-field" style={{ minWidth: 180 }}>
            <label htmlFor="heatmap-zone-filter">Zone Filter</label>
            <select
              id="heatmap-zone-filter"
              value={selectedZoneId}
              onChange={(e) => setSelectedZoneId(e.target.value)}
            >
              <option value="">All Zones</option>
              {zoneRollups
                .filter((z) => z.zoneId)
                .map((z) => (
                  <option key={z.zoneId} value={z.zoneId}>
                    {z.zoneName || z.zoneCode} ({z.totalLocationsCount ?? 0} locs)
                  </option>
                ))}
            </select>
          </div>
        )}
      </div>

      <div className="analytics-kpi-grid">
        <AnalyticsKpiCard
          title="Health Score"
          value={dashboard.scoreStatus === 'NoInventory' ? null : `${dashboard.overallHealthScore.toFixed(1)} / 100`}
          unavailableLabel="No Active Inventory"
          subtitle={dashboard.healthScoreBreakdown?.explanation ?? dashboard.healthScoreGrade}
          tone={dashboard.overallHealthScore >= 80 ? 'success' : dashboard.overallHealthScore >= 60 ? 'warning' : 'danger'}
          testId="kpi-health-score"
        />
        <AnalyticsKpiCard
          title="Active SKUs / Units"
          value={formatNumber(dashboard.totalActiveSkusCount)}
          unit="SKUs"
          subtitle={`${formatNumber(dashboard.totalUnitsOnHand)} total units on hand`}
          tone="info"
          testId="kpi-active-skus"
        />
        <AnalyticsKpiCard
          title="Inventory Valuation"
          value={valuationDisplay}
          unavailableLabel={dashboard.isMixedCurrency ? 'Mixed Currencies (See Partitions)' : 'Cost Unavailable'}
          subtitle={dashboard.valuationStatus}
          tone={dashboard.isMixedCurrency || !dashboard.hasCompleteValuation ? 'warning' : 'success'}
          testId="kpi-inventory-valuation"
        />
        <AnalyticsKpiCard
          title="Space / Pallet Fill"
          value={`${dashboard.spaceUtilizationPercent.toFixed(1)}%`}
          subtitle={`Pallet occupancy: ${dashboard.palletOccupancyPercent.toFixed(1)}% • Over-cap: ${dashboard.spaceCapacity?.overCapacityLocationsCount ?? 0} • Blocked: ${dashboard.spaceCapacity?.blockedLocationsCount ?? 0}`}
          tone={(dashboard.spaceCapacity?.overCapacityLocationsCount ?? 0) > 0 ? 'danger' : 'default'}
          testId="kpi-space-fill"
        />
      </div>

      <CurrencyPartitionCard
        title="Authoritative Inventory Valuation by Currency"
        partitions={dashboard.currencyPartitions ?? []}
        isMixedCurrency={dashboard.isMixedCurrency}
        valuationStatus={dashboard.valuationStatus}
        costUnavailableSkuCount={dashboard.costUnavailableSkuCount}
        countryCode={countryCode}
      />

      <SpatialGridHeatmapSvg
        projection={projection}
        locations={locations}
        selectedLocationId={selectedLoc?.locationId ?? null}
        onSelectLocation={setSelectedLoc}
        activeLayer={activeLayer}
        onLayerChange={setActiveLayer}
      />

      {selectedLoc && (
        <div className="analytics-panel" data-testid="location-drilldown-panel">
          <div className="analytics-panel-header">
            <h3>Location Drill-Down: {selectedLoc.locationCode}</h3>
            <button type="button" className="spatial-chip" onClick={() => setSelectedLoc(null)}>
              Close
            </button>
          </div>
          <div className="analytics-kpi-grid">
            <AnalyticsKpiCard title="Zone / Position" value={selectedLoc.zoneCode || 'Unassigned'} subtitle={`Aisle ${selectedLoc.aisleCode || '—'} / Rack ${selectedLoc.rackCode || '—'} / Lvl ${selectedLoc.shelfLevel ?? '—'}`} />
            <AnalyticsKpiCard title="Cube / Pallet Fill" value={`${(selectedLoc.cubeUtilizationPercent ?? 0).toFixed(1)}%`} subtitle={`Pallet: ${(selectedLoc.palletOccupancyPercent ?? 0).toFixed(1)}% • Occupied: ${(selectedLoc.occupiedCbm ?? 0).toFixed(2)} CBM`} />
            <AnalyticsKpiCard title="Velocity / Aging" value={String(selectedLoc.velocityCategory ?? '—')} subtitle={`Aging bucket: ${String(selectedLoc.agingBucket ?? '—')}`} />
            <AnalyticsKpiCard title="Status Flags" value={selectedLoc.isOverCapacity ? 'Over-Capacity' : selectedLoc.isBlocked ? 'Blocked' : selectedLoc.isDeadStock ? 'Dead Stock' : 'Normal'} tone={selectedLoc.isOverCapacity || selectedLoc.isBlocked ? 'danger' : 'success'} />
          </div>
        </div>
      )}

      {!isClientUser && (hotspots.length > 0 || zoneRollups.length > 0) && (
        <div className="analytics-grid-2">
          <div className="analytics-panel" data-testid="spatial-hotspots-panel">
            <div className="analytics-panel-header">
              <div>
                <h3>Spatial Hotspots ({hotspots.length})</h3>
                {clientId && (
                  <div className="analytics-panel-subtitle" data-testid="hotspots-scope-badge">
                    Facility-Wide (Not Client-Filtered)
                  </div>
                )}
              </div>
            </div>
            {hotspots.length === 0 ? (
              <div className="analytics-panel-subtitle">No congestion, over-capacity, or dead-stock hotspots detected.</div>
            ) : (
              <div className="analytics-table-wrap" tabIndex={0} role="region" aria-label="Inventory Health Heatmap data table">
                <table className="analytics-table">
                  <thead>
                    <tr>
                      <th>Hotspot</th>
                      <th>Zone</th>
                      <th>Severity</th>
                      <th>Locations</th>
                    </tr>
                  </thead>
                  <tbody>
                    {hotspots.map((hs) => (
                      <tr key={hs.hotspotId}>
                        <td>
                          <strong>{hs.hotspotType}</strong>
                          <div className="analytics-panel-subtitle">{hs.recommendedAction}</div>
                        </td>
                        <td>{hs.zoneCode || '—'}</td>
                        <td>{String(hs.severityTier)}</td>
                        <td>{hs.contiguousLocationsCount ?? 0}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </div>

          <div className="analytics-panel" data-testid="zone-rollups-panel">
            <div className="analytics-panel-header">
              <div>
                <h3>Zone Rollups ({zoneRollups.length})</h3>
                {clientId && (
                  <div className="analytics-panel-subtitle" data-testid="zone-rollups-scope-badge">
                    Facility-Wide (Not Client-Filtered)
                  </div>
                )}
              </div>
            </div>
            <div className="analytics-table-wrap" tabIndex={0} role="region" aria-label="Inventory Health Heatmap data table 2">
              <table className="analytics-table">
                <thead>
                  <tr>
                    <th>Zone</th>
                    <th>Active / Total</th>
                    <th>Weighted Cube %</th>
                    <th>Over-Cap / Blocked</th>
                  </tr>
                </thead>
                <tbody>
                  {zoneRollups.map((zr, idx) => (
                    <tr key={zr.zoneId ?? `z-${idx}`}>
                      <td><strong>{zr.zoneName || zr.zoneCode}</strong></td>
                      <td>{zr.activeLocationsCount ?? 0} / {zr.totalLocationsCount ?? 0}</td>
                      <td>{(zr.weightedCubeUtilizationPercent ?? 0).toFixed(1)}%</td>
                      <td>{zr.overCapacityLocationsCount ?? 0} / {zr.blockedLocationsCount ?? 0}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </div>
        </div>
      )}

      <AnalyticsMethodologyNotice
        methodology="Composite health score and spatial utilization layers are computed deterministically from daily aging snapshots, space utilization snapshots, and authoritative warehouse coordinates."
        provenance={`Endpoint: /api/v1/analytics/inventory-health/facility/${facilityId}/unified-dashboard • Facility Timezone: ${dashboard.facilityTimezone} (Local Date: ${dashboard.facilityLocalDate})`}
      />
    </div>
  );
};
