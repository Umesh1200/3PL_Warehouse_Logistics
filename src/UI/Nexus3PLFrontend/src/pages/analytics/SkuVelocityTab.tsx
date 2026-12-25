import React, { useEffect, useRef, useState } from 'react';
import {
  AnalyticsEmptyState,
  AnalyticsErrorState,
  AnalyticsKpiCard,
  AnalyticsLoadingState,
  AnalyticsMethodologyNotice,
  HorizontalBarChart,
} from '../../components/analytics';
import {
  inventoryIntelligenceApi,
  type InventoryTurnoverAnalysisDto,
  type ObservationWindowValue,
  type SkuVelocityClassificationDto,
  type SkuVelocityMultiWindowComparisonDto,
  type SkuVelocitySummaryDto,
  type ZoneVelocityProfileDto,
} from '../../services/inventoryIntelligenceApi';
import { formatNumber } from '../../utils/formatters';

interface Props {
  facilityId: string;
  clientId: string | null;
  observationWindow: ObservationWindowValue;
  isClientUser: boolean;
  canCalculateVelocity: boolean;
  refreshTick: number;
}

export const SkuVelocityTab: React.FC<Props> = ({
  facilityId,
  clientId,
  observationWindow,
  isClientUser,
  canCalculateVelocity,
  refreshTick,
}) => {
  const [summary, setSummary] = useState<SkuVelocitySummaryDto | null>(null);
  const [rows, setRows] = useState<SkuVelocityClassificationDto[]>([]);
  const [zones, setZones] = useState<ZoneVelocityProfileDto[]>([]);
  const [turnover, setTurnover] = useState<InventoryTurnoverAnalysisDto | null>(null);
  const [selectedSku, setSelectedSku] = useState<SkuVelocityMultiWindowComparisonDto | null>(null);
  const [selectedSkuLoading, setSelectedSkuLoading] = useState(false);
  const [selectedSkuError, setSelectedSkuError] = useState<string | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [actionBusy, setActionBusy] = useState(false);
  const [actionBanner, setActionBanner] = useState<string | null>(null);
  const [localRefresh, setLocalRefresh] = useState(0);
  const reqSeq = useRef(0);
  const skuDrillSeq = useRef(0);
  const activeScopeRef = useRef(`${facilityId}::${clientId ?? 'all'}::${observationWindow}`);
  activeScopeRef.current = `${facilityId}::${clientId ?? 'all'}::${observationWindow}`;

  useEffect(() => {
    const seq = ++reqSeq.current;
    const controller = new AbortController();
    setSummary(null);
    setRows([]);
    setZones([]);
    setTurnover(null);
    setLoading(true);
    setError(null);
    setSelectedSku(null);
    setSelectedSkuError(null);

    const load = async () => {
      try {
        const [sumRes, listRes, zoneRes, turnoverRes] = await Promise.all([
          inventoryIntelligenceApi.getSkuVelocitySummary(facilityId, clientId, observationWindow, controller.signal),
          inventoryIntelligenceApi.getSkuVelocityClassifications(facilityId, {
            clientId,
            window: observationWindow,
            signal: controller.signal,
          }),
          isClientUser
            ? Promise.resolve([])
            : inventoryIntelligenceApi.getZoneVelocityProfiles(facilityId, null, controller.signal).catch(() => []),
          inventoryIntelligenceApi
            .getInventoryTurnover(facilityId, clientId, observationWindow, controller.signal)
            .catch(() => null),
        ]);
        if (controller.signal.aborted || seq !== reqSeq.current) return;
        setSummary(sumRes);
        setRows(listRes);
        setZones(zoneRes);
        setTurnover(turnoverRes);
      } catch (err: unknown) {
        if (controller.signal.aborted || seq !== reqSeq.current) return;
        setSummary(null);
        setRows([]);
        setError(err instanceof Error ? err.message : 'Failed to load SKU Velocity analytics.');
      } finally {
        if (!controller.signal.aborted && seq === reqSeq.current) setLoading(false);
      }
    };

    void load();
    return () => controller.abort();
  }, [facilityId, clientId, observationWindow, isClientUser, refreshTick, localRefresh]);

  const handleSelectSku = async (itemId: string) => {
    const scopeAtStart = activeScopeRef.current;
    const drillSeq = ++skuDrillSeq.current;
    setSelectedSkuLoading(true);
    setSelectedSkuError(null);
    try {
      const mw = await inventoryIntelligenceApi.getSkuVelocityMultiWindow(facilityId, itemId, clientId);
      if (activeScopeRef.current !== scopeAtStart || drillSeq !== skuDrillSeq.current) return;
      setSelectedSku(mw);
    } catch (err: unknown) {
      if (activeScopeRef.current !== scopeAtStart || drillSeq !== skuDrillSeq.current) return;
      setSelectedSku(null);
      setSelectedSkuError(err instanceof Error ? err.message : 'No multi-window velocity history found for this SKU.');
    } finally {
      if (activeScopeRef.current === scopeAtStart && drillSeq === skuDrillSeq.current) {
        setSelectedSkuLoading(false);
      }
    }
  };

  const handleRecalculateVelocity = async () => {
    const scopeAtStart = activeScopeRef.current;
    setActionBusy(true);
    setActionBanner(null);
    try {
      const res = await inventoryIntelligenceApi.calculateFacilitySkuVelocity(facilityId, {
        clientId,
        window: observationWindow,
      });
      if (activeScopeRef.current !== scopeAtStart) return;
      setActionBanner(
        `SKU velocity recalculated for ${res.skusCalculated} SKU(s) (${res.window}).`,
      );
      setLocalRefresh((n) => n + 1);
    } catch (err: unknown) {
      if (activeScopeRef.current !== scopeAtStart) return;
      setActionBanner(err instanceof Error ? `Velocity recalculation failed: ${err.message}` : 'Velocity recalculation failed.');
    } finally {
      if (activeScopeRef.current === scopeAtStart) setActionBusy(false);
    }
  };

  if (loading && !summary) return <AnalyticsLoadingState label="Loading SKU Velocity & Multi-Window Trends…" />;
  if (error) return <AnalyticsErrorState message={error} onRetry={() => setLocalRefresh((n) => n + 1)} />;

  const totalTracked = summary?.totalTrackedSkus ?? rows.length;
  const barItems = summary
    ? [
        { id: 'fast', label: 'Fast-Moving', value: summary.fastMovingCount, displayValue: `${summary.fastMovingCount} SKUs`, percent: totalTracked > 0 ? (summary.fastMovingCount / totalTracked) * 100 : 0, color: '#16a34a' },
        { id: 'med', label: 'Medium-Moving', value: summary.mediumMovingCount, displayValue: `${summary.mediumMovingCount} SKUs`, percent: totalTracked > 0 ? (summary.mediumMovingCount / totalTracked) * 100 : 0, color: '#0284c7' },
        { id: 'slow', label: 'Slow-Moving', value: summary.slowMovingCount, displayValue: `${summary.slowMovingCount} SKUs`, percent: totalTracked > 0 ? (summary.slowMovingCount / totalTracked) * 100 : 0, color: '#d97706' },
        { id: 'non', label: 'Non-Moving / Dead', value: summary.nonMovingCount + summary.deadStockCount, displayValue: `${summary.nonMovingCount + summary.deadStockCount} SKUs`, percent: totalTracked > 0 ? ((summary.nonMovingCount + summary.deadStockCount) / totalTracked) * 100 : 0, color: '#dc2626' },
      ]
    : [];

  return (
    <div className="analytics-page" data-testid="tab-panel-velocity">
      {canCalculateVelocity && (
        <div className="analytics-header-row">
          <div className="analytics-panel-subtitle">
            Observation Window: <strong>{observationWindow}</strong>
            {clientId ? ' • Client-Scoped' : ' • Facility-Wide'}
          </div>
          <div className="analytics-filter-actions">
            <button
              type="button"
              className="btn btn-primary"
              onClick={handleRecalculateVelocity}
              disabled={actionBusy}
              data-testid="velocity-recalculate-btn"
            >
              {actionBusy ? 'Recalculating…' : 'Recalculate SKU Velocity'}
            </button>
          </div>
        </div>
      )}

      {actionBanner && (
        <div className="analytics-notice info" role="status" data-testid="velocity-action-banner">
          <span>{actionBanner}</span>
        </div>
      )}

      <div className="analytics-kpi-grid">
        <AnalyticsKpiCard title="Tracked SKUs" value={formatNumber(totalTracked)} subtitle={`Window: ${observationWindow}`} tone="info" testId="kpi-vel-tracked" />
        <AnalyticsKpiCard title="Fast-Moving SKUs" value={formatNumber(summary?.fastMovingCount ?? 0)} subtitle={`Medium: ${summary?.mediumMovingCount ?? 0} • Slow: ${summary?.slowMovingCount ?? 0}`} tone="success" testId="kpi-vel-fast" />
        <AnalyticsKpiCard
          title="Avg Daily Demand"
          value={(summary?.averageDailyDemandVelocity ?? 0).toFixed(2)}
          unit="units/day"
          subtitle={
            turnover && typeof turnover.overallAnnualizedTurnoverRatio === 'number'
              ? `Portfolio Turnover: ${turnover.overallAnnualizedTurnoverRatio.toFixed(2)}x (${(turnover.averageDaysOfSupply ?? 9999) >= 9999 ? '∞' : `${(turnover.averageDaysOfSupply ?? 0).toFixed(1)}d`} avg DOS)`
              : `Avg Turnover: ${(summary?.averageInventoryTurnoverRatio ?? 0).toFixed(2)}x`
          }
          testId="kpi-vel-avg"
        />
        <AnalyticsKpiCard title="Demand Spikes" value={formatNumber(summary?.demandSpikeSkusCount ?? 0)} subtitle={`Seasonal heuristic flags: ${summary?.seasonalPatternSkusCount ?? 0}`} tone={(summary?.demandSpikeSkusCount ?? 0) > 0 ? 'warning' : 'default'} testId="kpi-vel-spikes" />
      </div>

      <HorizontalBarChart
        title="SKU Velocity Distribution"
        subtitle={`Authoritative movement velocity breakdown (${observationWindow})`}
        items={barItems}
        emptyMessage="No velocity classifications recorded for this observation window."
      />

      {rows.length === 0 ? (
        <AnalyticsEmptyState
          title="No SKU Velocity Classifications Yet"
          description="Ingest inventory movement events or run SKU Velocity recalculation for this facility and client scope to populate velocity records."
          action={
            canCalculateVelocity ? (
              <button type="button" className="btn btn-primary" onClick={handleRecalculateVelocity} disabled={actionBusy}>
                Recalculate SKU Velocity
              </button>
            ) : undefined
          }
        />
      ) : (
        <div className="analytics-panel" data-testid="velocity-table-panel">
          <div className="analytics-panel-header">
            <h3>SKU Velocity Details (Click a SKU for 30/90/180/365d Comparison)</h3>
          </div>
          <div className="analytics-table-wrap" tabIndex={0} role="region" aria-label="Sku Velocity data table">
            <table className="analytics-table">
              <thead>
                <tr>
                  <th>SKU</th>
                  <th>Velocity</th>
                  <th>ABC</th>
                  <th>Daily Demand</th>
                  <th>Picks / Day</th>
                  <th>Turnover</th>
                  <th>Days of Supply</th>
                  <th>On Hand</th>
                </tr>
              </thead>
              <tbody>
                {rows.slice(0, 40).map((r) => (
                  <tr
                    key={r.id}
                    className={`clickable${selectedSku?.itemId === r.itemId ? ' selected' : ''}`}
                    onClick={() => void handleSelectSku(r.itemId)}
                  >
                    <td><strong>{r.sku}</strong></td>
                    <td>{r.velocityCategory}</td>
                    <td>{r.abcClass}</td>
                    <td>{r.dailyDemandVelocity.toFixed(2)}</td>
                    <td>{r.pickFrequencyPerDay.toFixed(2)}</td>
                    <td>{r.inventoryTurnoverRatio.toFixed(2)}x</td>
                    <td>{r.daysOfSupply >= 9999 ? '∞ (No Demand)' : `${r.daysOfSupply.toFixed(1)}d`}</td>
                    <td>{formatNumber(r.currentOnHandUnits)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </div>
      )}

      {selectedSkuLoading && <AnalyticsLoadingState label="Loading 30/90/180/365-day multi-window comparison…" />}
      {selectedSkuError && <AnalyticsErrorState title="Multi-Window Comparison Unavailable" message={selectedSkuError} />}

      {selectedSku && (
        <div className="analytics-panel" data-testid="sku-multiwindow-drilldown">
          <div className="analytics-panel-header">
            <div>
              <h3>Multi-Window Trend Drill-Down: {selectedSku.sku}</h3>
              <div className="analytics-panel-subtitle">
                Trend: <strong>{selectedSku.demandTrend}</strong> • Methodology: {selectedSku.seasonalClassificationMethodology}
              </div>
            </div>
            <button type="button" className="spatial-chip" onClick={() => setSelectedSku(null)}>
              Close
            </button>
          </div>
          <div className="analytics-kpi-grid">
            <AnalyticsKpiCard title="30-Day Velocity" value={selectedSku.demandVelocity30d.toFixed(2)} unit="units/day" subtitle={`Turnover: ${selectedSku.turnoverRatio30d.toFixed(2)}x`} />
            <AnalyticsKpiCard title="90-Day Velocity" value={selectedSku.demandVelocity90d.toFixed(2)} unit="units/day" subtitle={`Turnover: ${selectedSku.turnoverRatio90d.toFixed(2)}x`} />
            <AnalyticsKpiCard title="180-Day Velocity" value={selectedSku.demandVelocity180d.toFixed(2)} unit="units/day" subtitle={`Turnover: ${selectedSku.turnoverRatio180d.toFixed(2)}x`} />
            <AnalyticsKpiCard title="365-Day Velocity" value={selectedSku.demandVelocity365d.toFixed(2)} unit="units/day" subtitle={`Operational DOS: ${selectedSku.daysOfSupplyOperational >= 9999 ? '∞' : `${selectedSku.daysOfSupplyOperational.toFixed(1)}d`}`} />
          </div>
          {!selectedSku.hasSufficientSeasonalHistory && (
            <div className="analytics-notice warning">
              <span>
                Seasonal classification is marked unavailable because fewer than 150 days of historical demand evidence exist for this SKU.
              </span>
            </div>
          )}
        </div>
      )}

      {!isClientUser && zones.length > 0 && (
        <div className="analytics-panel" data-testid="zone-velocity-panel">
          <div className="analytics-panel-header">
            <div>
              <h3>Zone-Level Velocity Profiles</h3>
              {clientId && (
                <div className="analytics-panel-subtitle" data-testid="zone-velocity-scope-badge">
                  Facility-Wide (Not Client-Filtered)
                </div>
              )}
            </div>
          </div>
          <div className="analytics-table-wrap" tabIndex={0} role="region" aria-label="Sku Velocity data table 2">
            <table className="analytics-table">
              <thead>
                <tr>
                  <th>Zone</th>
                  <th>Occupied / Total Locs</th>
                  <th>Fast / Slow / Dead SKUs</th>
                  <th>Daily Pick Tasks</th>
                  <th>Class A / B / C %</th>
                </tr>
              </thead>
              <tbody>
                {zones.map((z) => (
                  <tr key={z.zoneId}>
                    <td><strong>{z.zoneCode}</strong> ({z.zoneType})</td>
                    <td>{z.occupiedLocations ?? 0} / {z.totalLocations ?? 0}</td>
                    <td>{z.fastMovingSkuCount ?? 0} / {z.slowMovingSkuCount ?? 0} / {z.deadStockSkuCount ?? 0}</td>
                    <td>{(z.dailyPickTasksTotal ?? 0).toFixed(2)}</td>
                    <td>{(z.classAPercent ?? 0).toFixed(0)}% / {(z.classBPercent ?? 0).toFixed(0)}% / {(z.classCPercent ?? 0).toFixed(0)}%</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </div>
      )}

      <AnalyticsMethodologyNotice
        title="Deterministic Velocity & Seasonal Heuristic"
        methodology="Velocity, turnover, and seasonal trend indicators use deterministic rule-based multi-window heuristics (30d/90d/180d/365d) over canonical outbound demand events. These are NOT trained AI/ML forecasts."
      />
    </div>
  );
};
