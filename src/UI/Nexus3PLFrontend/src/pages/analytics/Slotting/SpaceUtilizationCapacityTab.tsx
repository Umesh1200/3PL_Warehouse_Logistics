import React, { useEffect, useRef, useState } from 'react';
import {
  slottingIntelligenceApi,
  FacilitySpaceUtilizationSummaryDto,
  LocationSpaceUtilizationDto,
  OverCapacityAlertDto,
  SpaceUtilizationHistoryPointDto,
  ZoneSpaceUtilizationDto,
} from '../../../services/slottingIntelligenceApi';
import {
  AnalyticsKpiCard,
  AnalyticsLoadingState,
  AnalyticsEmptyState,
  AnalyticsErrorState,
  FreshnessBadge,
  HorizontalBarChart,
} from '../../../components/analytics';

export interface SpaceUtilizationCapacityTabProps {
  facilityId: string;
  facilityName: string;
  facilityTimezone: string;
  asOfDateUtc: string;
  effectiveClientId?: string;
  canManage: boolean;
  refreshTick: number;
}

export const SpaceUtilizationCapacityTab: React.FC<SpaceUtilizationCapacityTabProps> = ({
  facilityId,
  facilityName,
  facilityTimezone,
  asOfDateUtc,
  effectiveClientId,
  canManage,
  refreshTick,
}) => {
  const [summary, setSummary] = useState<FacilitySpaceUtilizationSummaryDto | null>(null);
  const [locations, setLocations] = useState<LocationSpaceUtilizationDto[]>([]);
  const [alerts, setAlerts] = useState<OverCapacityAlertDto[]>([]);
  const [history, setHistory] = useState<SpaceUtilizationHistoryPointDto[]>([]);
  const [selectedZone, setSelectedZone] = useState<ZoneSpaceUtilizationDto | null>(null);
  const [selectedLocation, setSelectedLocation] = useState<LocationSpaceUtilizationDto | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [refreshing, setRefreshing] = useState(false);
  const [actionBanner, setActionBanner] = useState<string | null>(null);
  const [localRetry, setLocalRetry] = useState(0);

  const reqSeq = useRef(0);
  const activeScopeRef = useRef(`${facilityId}::${asOfDateUtc}`);
  activeScopeRef.current = `${facilityId}::${asOfDateUtc}`;

  useEffect(() => {
    const controller = new AbortController();
    const seq = ++reqSeq.current;
    setLoading(true);
    setError(null);

    Promise.all([
      slottingIntelligenceApi.getSpaceSummary(facilityId, asOfDateUtc, controller.signal),
      slottingIntelligenceApi.getSpaceLocations(facilityId, asOfDateUtc, undefined, controller.signal),
      slottingIntelligenceApi.getOverCapacityAlerts(facilityId, asOfDateUtc, controller.signal),
      slottingIntelligenceApi.getSpaceHistory(facilityId, 30, controller.signal),
    ])
      .then(([sumRes, locRes, alertRes, histRes]) => {
        if (controller.signal.aborted || seq !== reqSeq.current) return;
        setSummary(sumRes);
        setLocations(locRes);
        setAlerts(alertRes);
        setHistory(histRes);
        setSelectedZone(null);
        setSelectedLocation(null);
        setLoading(false);
      })
      .catch((err) => {
        if (controller.signal.aborted || seq !== reqSeq.current) return;
        setError(err?.message || 'Failed to load space utilization data.');
        setLoading(false);
      });

    return () => controller.abort();
  }, [facilityId, asOfDateUtc, refreshTick, localRetry]);

  const handleRefreshSnapshots = async () => {
    const scopeAtStart = activeScopeRef.current;
    setRefreshing(true);
    setActionBanner(null);
    setError(null);
    try {
      const res = await slottingIntelligenceApi.refreshSpaceSnapshots(facilityId, asOfDateUtc);
      if (activeScopeRef.current !== scopeAtStart) return;
      setActionBanner(
        `Space snapshots refreshed for ${res.snapshotDateUtc.slice(0, 10)} UTC (Local: ${res.facilityLocalDate} ${res.facilityTimezone}): ${res.locationsProcessed} locations processed, ${res.occupiedLocationsCount} occupied, ${res.overCapacityLocationsCount} over-capacity.`
      );
      setLocalRetry((n) => n + 1);
    } catch (err: any) {
      if (activeScopeRef.current !== scopeAtStart) return;
      setError(err?.message || 'Failed to refresh space utilization snapshots.');
    } finally {
      if (activeScopeRef.current === scopeAtStart) setRefreshing(false);
    }
  };

  if (loading) return <AnalyticsLoadingState label="Loading facility space utilization and capacity snapshots..." />;
  if (error) {
    return (
      <AnalyticsErrorState
        message={error}
        onRetry={() => setLocalRetry((n) => n + 1)}
      />
    );
  }

  const displayedLocations = selectedZone
    ? locations.filter((l) => (selectedZone.zoneId ? l.zoneId === selectedZone.zoneId : !l.zoneId))
    : locations;

  const hasSnapshots = summary && summary.totalLocationsCount > 0;
  const unmappedCount = locations.filter((l) => l.xCoord == null || l.yCoord == null).length;

  return (
    <div data-testid="space-utilization-tab">
      <div className="analytics-header-row" style={{ marginBottom: 12 }}>
        <div style={{ display: 'flex', flexWrap: 'wrap', gap: 8, alignItems: 'center' }}>
          <FreshnessBadge
            calculatedAtUtc={summary?.lastRefreshedAtUtc || (hasSnapshots ? summary?.asOfDateUtc : null)}
            facilityTimezone={summary?.facilityTimezone || facilityTimezone}
            facilityLocalDate={summary?.facilityLocalDate || undefined}
          />
          <span className="analytics-badge tone-neutral">
            Snapshot UTC: {asOfDateUtc} · Local: {summary?.facilityLocalDate || '—'} ({summary?.facilityTimezone || facilityTimezone})
          </span>
          {effectiveClientId && (
            <span className="analytics-badge tone-warning" data-testid="space-facility-wide-badge">
              Facility-Wide Shared Capacity (Not Client-Filtered)
            </span>
          )}
        </div>
        {canManage && (
          <button
            type="button"
            className="btn btn-primary"
            onClick={handleRefreshSnapshots}
            disabled={refreshing}
            data-testid="refresh-space-snapshots-btn"
          >
            {refreshing ? 'Refreshing Snapshots...' : 'Refresh Space Snapshots'}
          </button>
        )}
      </div>

      {actionBanner && (
        <div className="analytics-notice tone-success" role="status" style={{ marginBottom: 12 }} data-testid="space-refresh-banner">
          {actionBanner}
        </div>
      )}

      {!hasSnapshots ? (
        <AnalyticsEmptyState
          title="No Space Utilization Snapshot for Selected Date"
          description={`No persisted location space utilization snapshot exists for ${facilityName} on ${asOfDateUtc} UTC.${canManage ? ' Click "Refresh Space Snapshots" to compute current capacity from authoritative Location and StockOnHand records.' : ''}`}
        />
      ) : (
        <>
          <div className="analytics-kpi-grid" style={{ marginBottom: 16 }}>
            <AnalyticsKpiCard
              title="Cube Utilization"
              value={summary.totalUsableCbm > 0 ? `${summary.cubeFillPercent.toFixed(1)}%` : 'Unavailable'}
              subtitle={`${summary.totalOccupiedCbm.toFixed(2)} / ${summary.totalUsableCbm.toFixed(2)} m³ usable`}
              tone={summary.totalUsableCbm <= 0 ? 'warning' : summary.cubeFillPercent > 95 ? 'danger' : summary.cubeFillPercent >= 50 ? 'success' : 'info'}
            />
            <AnalyticsKpiCard
              title="Weight Utilization"
              value={summary.totalMaxWeightKg > 0 ? `${summary.weightUtilizationPercent.toFixed(1)}%` : 'Unavailable'}
              subtitle={`${summary.totalOccupiedWeightKg.toFixed(1)} / ${summary.totalMaxWeightKg.toFixed(1)} kg`}
              tone={summary.weightConstrainedLocationsCount > 0 ? 'danger' : 'default'}
            />
            <AnalyticsKpiCard
              title="Pallet Occupancy"
              value={summary.totalUsablePalletPositions > 0 ? `${summary.palletOccupancyPercent.toFixed(1)}%` : 'N/A'}
              subtitle={`${summary.totalOccupiedPalletPositions} / ${summary.totalUsablePalletPositions} positions`}
              tone="info"
            />
            <AnalyticsKpiCard
              title="Locations Active / Blocked"
              value={`${summary.activeLocationsCount} / ${summary.blockedLocationsCount}`}
              subtitle={`${summary.emptyLocationsCount} empty · ${summary.mixedSkuLocationsCount} mixed-SKU`}
              tone={summary.blockedLocationsCount > 0 ? 'warning' : 'default'}
            />
            <AnalyticsKpiCard
              title="Over-Capacity Locations"
              value={String(summary.overCapacityLocationsCount)}
              subtitle={`Excess: ${summary.totalOverCapacityExcessCbm.toFixed(2)} m³`}
              tone={summary.overCapacityLocationsCount > 0 ? 'danger' : 'success'}
            />
            <AnalyticsKpiCard
              title="Missing Dims / Unavail. Cap."
              value={`${summary.missingDimensionsCount} / ${summary.unavailableCapacityLocationsCount ?? 0}`}
              subtitle={unmappedCount > 0 ? `${unmappedCount} unmapped X/Y coords` : 'All coordinates mapped'}
              tone={summary.missingDimensionsCount > 0 ? 'warning' : 'default'}
            />
          </div>

          <div className="analytics-grid-2" style={{ marginBottom: 16 }}>
            <div className="analytics-panel">
              <div className="analytics-header-row" style={{ marginBottom: 8 }}>
                <h3 style={{ margin: 0 }}>Zone Capacity Breakdown</h3>
                {selectedZone && (
                  <button type="button" className="btn btn-secondary" onClick={() => setSelectedZone(null)}>
                    Clear Zone Filter ({selectedZone.zoneCode})
                  </button>
                )}
              </div>
              <HorizontalBarChart
                title="Zone Cube Fill (%)"
                items={summary.zoneBreakdowns.map((z) => ({
                  id: z.zoneId || z.zoneCode,
                  label: `${z.zoneCode} (${z.zoneName})`,
                  value: z.cubeUtilizationPercent,
                  percent: Math.min(100, z.cubeUtilizationPercent),
                  displayValue: z.usableCbm > 0 ? `${z.cubeUtilizationPercent.toFixed(1)}% (${z.occupiedCbm.toFixed(2)}/${z.usableCbm.toFixed(2)} m³)` : 'Capacity Unavailable',
                  color: z.overCapacityLocationsCount > 0 ? '#dc2626' : z.cubeUtilizationPercent >= 85 ? '#d97706' : '#0284c7',
                }))}
              />
              <div className="analytics-table-wrap" tabIndex={0} role="region" aria-label="Space Utilization Capacity data table" style={{ marginTop: 12 }}>
                <table className="analytics-table" data-testid="space-zones-table">
                  <thead>
                    <tr>
                      <th>Zone</th>
                      <th>Locations</th>
                      <th>Usable / Occ (m³)</th>
                      <th>Cube %</th>
                      <th>Over-Cap</th>
                      <th>Action</th>
                    </tr>
                  </thead>
                  <tbody>
                    {summary.zoneBreakdowns.map((z) => (
                      <tr key={z.zoneId || z.zoneCode}>
                        <td><strong>{z.zoneCode}</strong><br /><small>{z.zoneName}</small></td>
                        <td>{z.activeLocationsCount} active / {z.blockedLocationsCount} blocked</td>
                        <td>{z.occupiedCbm.toFixed(2)} / {z.usableCbm.toFixed(2)}</td>
                        <td>{z.usableCbm > 0 ? `${z.cubeUtilizationPercent.toFixed(1)}%` : 'Unavailable'}</td>
                        <td>{z.overCapacityLocationsCount}</td>
                        <td>
                          <button
                            type="button"
                            className="btn btn-secondary"
                            onClick={() => {
                              setSelectedZone(z);
                              setSelectedLocation(null);
                            }}
                            data-testid={`zone-drilldown-btn-${z.zoneCode}`}
                          >
                            Drill Down
                          </button>
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </div>

            <div className="analytics-panel">
              <h3 style={{ marginTop: 0 }}>Over-Capacity Alerts &amp; Historical Snapshots</h3>
              {alerts.length === 0 ? (
                <div className="analytics-notice tone-success" style={{ marginBottom: 12 }}>
                  No over-capacity locations detected for {asOfDateUtc} UTC.
                </div>
              ) : (
                <div className="analytics-table-wrap" tabIndex={0} role="region" aria-label="Space Utilization Capacity data table 2" style={{ marginBottom: 12 }}>
                  <table className="analytics-table" data-testid="over-capacity-alerts-table">
                    <thead>
                      <tr>
                        <th>Location</th>
                        <th>Cube %</th>
                        <th>Weight %</th>
                        <th>Excess (m³)</th>
                      </tr>
                    </thead>
                    <tbody>
                      {alerts.map((a) => (
                        <tr key={a.locationId}>
                          <td><strong>{a.locationCode}</strong></td>
                          <td style={{ color: '#b91c1c', fontWeight: 700 }}>{a.cubeUtilizationPercent.toFixed(1)}%</td>
                          <td>{a.weightUtilizationPercent.toFixed(1)}%</td>
                          <td>+{a.excessCbm.toFixed(2)}</td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              )}

              <h4 style={{ margin: '12px 0 8px' }}>Historical Daily Snapshots (UTC)</h4>
              {history.length === 0 ? (
                <p style={{ fontSize: 13, color: '#64748b' }}>No historical snapshot series available.</p>
              ) : (
                <div className="analytics-table-wrap" tabIndex={0} role="region" aria-label="Space Utilization Capacity data table 3">
                  <table className="analytics-table" data-testid="space-history-table">
                    <thead>
                      <tr>
                        <th>Date (UTC)</th>
                        <th>Locations</th>
                        <th>Occupied</th>
                        <th>Cube %</th>
                        <th>Weight %</th>
                        <th>Over-Cap</th>
                      </tr>
                    </thead>
                    <tbody>
                      {history.slice(0, 10).map((h) => (
                        <tr key={h.snapshotDateUtc}>
                          <td>{h.snapshotDateUtc.slice(0, 10)}</td>
                          <td>{h.totalLocationsCount}</td>
                          <td>{h.occupiedLocationsCount}</td>
                          <td>{h.cubeFillPercent.toFixed(1)}%</td>
                          <td>{h.weightUtilizationPercent.toFixed(1)}%</td>
                          <td>{h.overCapacityLocationsCount}</td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              )}
            </div>
          </div>

          <div className="analytics-panel" style={{ marginBottom: 16 }}>
            <div className="analytics-header-row" style={{ marginBottom: 8 }}>
              <h3 style={{ margin: 0 }}>
                Location Capacity Drill-Down {selectedZone ? `— Zone ${selectedZone.zoneCode}` : '(All Zones)'}
              </h3>
              <span style={{ fontSize: 12, color: '#64748b' }}>{displayedLocations.length} location(s)</span>
            </div>
            <div className="analytics-table-wrap" tabIndex={0} role="region" aria-label="Space Utilization Capacity data table 4">
              <table className="analytics-table" data-testid="space-locations-table">
                <thead>
                  <tr>
                    <th>Location</th>
                    <th>Aisle / Shelf</th>
                    <th>Coords (X,Y,Z)</th>
                    <th>Cube Fill</th>
                    <th>Weight</th>
                    <th>Units / SKUs</th>
                    <th>Status</th>
                    <th>Inspect</th>
                  </tr>
                </thead>
                <tbody>
                  {displayedLocations.slice(0, 50).map((loc) => {
                    const capUnavailable = loc.isCapacityUnavailable || (loc.usableCubicMeters <= 0 && loc.maxWeightKg <= 0);
                    return (
                      <tr key={loc.locationId}>
                        <td><strong>{loc.locationCode}</strong></td>
                        <td>{loc.aisleCode || '—'} / L{loc.shelfLevel ?? '—'}</td>
                        <td>
                          {loc.xCoord != null && loc.yCoord != null
                            ? `${loc.xCoord}, ${loc.yCoord}, ${loc.zCoord ?? 0}`
                            : <span style={{ color: '#b45309' }}>Unmapped</span>}
                        </td>
                        <td>
                          {capUnavailable ? (
                            <span className="analytics-badge tone-warning">Unavailable</span>
                          ) : loc.totalUnitsStored === 0 ? (
                            <span>0.0% (Empty)</span>
                          ) : (
                            <span>{loc.cubeUtilizationPercent.toFixed(1)}%</span>
                          )}
                        </td>
                        <td>{loc.maxWeightKg > 0 ? `${loc.occupiedWeightKg.toFixed(1)} / ${loc.maxWeightKg.toFixed(0)} kg` : 'N/A'}</td>
                        <td>{loc.totalUnitsStored} ({loc.distinctSkuCount} SKU)</td>
                        <td>
                          {loc.isBlocked ? (
                            <span className="analytics-badge tone-danger">Blocked: {loc.blockReason || 'Yes'}</span>
                          ) : loc.isOverCapacity ? (
                            <span className="analytics-badge tone-danger">Over Capacity</span>
                          ) : loc.hasMissingDimensionsFallback ? (
                            <span className="analytics-badge tone-warning">Missing Dims</span>
                          ) : (
                            <span className="analytics-badge tone-success">Active</span>
                          )}
                        </td>
                        <td>
                          <button
                            type="button"
                            className="btn btn-secondary"
                            onClick={() => setSelectedLocation(loc)}
                            data-testid={`location-inspect-btn-${loc.locationCode}`}
                          >
                            Details
                          </button>
                        </td>
                      </tr>
                    );
                  })}
                </tbody>
              </table>
            </div>

            {selectedLocation && (
              <div className="analytics-notice tone-info" style={{ marginTop: 12 }} data-testid="space-location-detail-panel">
                <div style={{ width: '100%' }}>
                  <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center' }}>
                    <strong>Location Detail: {selectedLocation.locationCode}</strong>
                    <button type="button" className="btn btn-secondary" onClick={() => setSelectedLocation(null)}>Close</button>
                  </div>
                  <div style={{ display: 'grid', gridTemplateColumns: 'repeat(auto-fit, minmax(180px, 1fr))', gap: 8, marginTop: 8, fontSize: 13 }}>
                    <div>Physical / Usable CBM: <strong>{selectedLocation.physicalCubicMeters.toFixed(3)} / {selectedLocation.usableCubicMeters.toFixed(3)} m³</strong></div>
                    <div>Occupied / Available CBM: <strong>{selectedLocation.occupiedCubicMeters.toFixed(3)} / {selectedLocation.availableCubicMeters.toFixed(3)} m³</strong></div>
                    <div>Weight: <strong>{selectedLocation.occupiedWeightKg.toFixed(1)} / {selectedLocation.maxWeightKg.toFixed(1)} kg</strong></div>
                    <div>Units Breakdown: <strong>Avail {selectedLocation.unitsAvailable} · Alloc {selectedLocation.unitsAllocated} · Res {selectedLocation.unitsReserved} · Quar {selectedLocation.unitsQuarantined}</strong></div>
                  </div>
                </div>
              </div>
            )}
          </div>
        </>
      )}
    </div>
  );
};
