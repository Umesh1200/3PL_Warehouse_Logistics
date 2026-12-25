import React, { useMemo, useState } from 'react';
import { AppIcon } from '../common/AppIcon';
import type {
  HeatmapLocationCellDto,
  SpatialHeatmapProjectionDto,
} from '../../services/inventoryIntelligenceApi';

export type HeatmapLayerKey =
  | 'CubeUtilization'
  | 'PalletOccupancy'
  | 'InventoryAging'
  | 'SkuVelocity'
  | 'BlockedQuarantine';

export interface SpatialGridHeatmapSvgProps {
  projection: SpatialHeatmapProjectionDto | null;
  locations: HeatmapLocationCellDto[];
  selectedLocationId: string | null;
  onSelectLocation: (loc: HeatmapLocationCellDto) => void;
  activeLayer: HeatmapLayerKey;
  onLayerChange: (layer: HeatmapLayerKey) => void;
  testId?: string;
}

const LAYER_OPTIONS: { key: HeatmapLayerKey; label: string }[] = [
  { key: 'CubeUtilization', label: 'Cube Utilization' },
  { key: 'PalletOccupancy', label: 'Pallet Occupancy' },
  { key: 'InventoryAging', label: 'Aging / Dead Stock' },
  { key: 'SkuVelocity', label: 'SKU Velocity' },
  { key: 'BlockedQuarantine', label: 'Blocked / Quarantine' },
];

function getCellFill(loc: HeatmapLocationCellDto, layer: HeatmapLayerKey): string {
  if (layer === 'BlockedQuarantine') {
    if (loc.blockedColorHex) return loc.blockedColorHex;
    return loc.isBlocked ? '#dc2626' : '#cbd5e1';
  }
  if (layer === 'InventoryAging') {
    if (loc.agingColorHex) return loc.agingColorHex;
    if (loc.isExpired || loc.isDeadStock) return '#dc2626';
    if (loc.isNearExpiry) return '#d97706';
    return '#16a34a';
  }
  if (layer === 'SkuVelocity') {
    if (loc.velocityColorHex) return loc.velocityColorHex;
    const v = String(loc.velocityCategory ?? '').toLowerCase();
    if (v.includes('fast')) return '#16a34a';
    if (v.includes('medium')) return '#0284c7';
    if (v.includes('slow')) return '#d97706';
    return '#94a3b8';
  }
  if (layer === 'PalletOccupancy' && loc.palletOccupancyColorHex) return loc.palletOccupancyColorHex;
  if (layer === 'CubeUtilization' && loc.cubeFillColorHex) return loc.cubeFillColorHex;

  const pct = layer === 'PalletOccupancy' ? (loc.palletOccupancyPercent ?? 0) : (loc.cubeUtilizationPercent ?? 0);
  if (loc.isOverCapacity || pct > 100) return '#dc2626';
  if (pct >= 85) return '#ea580c';
  if (pct >= 60) return '#eab308';
  if (pct > 0) return '#16a34a';
  return '#cbd5e1';
}

export const SpatialGridHeatmapSvg: React.FC<SpatialGridHeatmapSvgProps> = ({
  projection,
  locations,
  selectedLocationId,
  onSelectLocation,
  activeLayer,
  onLayerChange,
  testId = 'spatial-grid-heatmap',
}) => {
  const [zoom, setZoom] = useState(1);
  const [selectedLevel, setSelectedLevel] = useState<string>('ALL');
  const [showTable, setShowTable] = useState(false);

  const levels = useMemo(() => {
    const set = new Set<string>();
    for (const l of locations) {
      if (l.shelfLevel !== null && l.shelfLevel !== undefined) set.add(String(l.shelfLevel));
    }
    return Array.from(set).sort();
  }, [locations]);

  const filteredLocations = useMemo(
    () => (selectedLevel === 'ALL' ? locations : locations.filter((l) => String(l.shelfLevel ?? '') === selectedLevel)),
    [locations, selectedLevel],
  );

  const mappedLocations = useMemo(
    () =>
      filteredLocations.filter(
        (l) => l.coordinate && l.coordinate.x !== null && l.coordinate.x !== undefined && l.coordinate.y !== null && l.coordinate.y !== undefined,
      ),
    [filteredLocations],
  );
  const unmappedCount = filteredLocations.length - mappedLocations.length;

  const env = projection?.facilityEnvelope;
  const bounds = useMemo(() => {
    const ox = env?.originXMeters ?? 0;
    const oy = env?.originYMeters ?? 0;
    const len = env && env.lengthMeters > 0 ? env.lengthMeters : 150;
    const wid = env && env.widthMeters > 0 ? env.widthMeters : 100;
    return { ox, oy, len, wid };
  }, [env]);

  const vbW = bounds.len / zoom;
  const vbH = bounds.wid / zoom;
  const vbX = bounds.ox + (bounds.len - vbW) / 2;
  const vbY = bounds.oy + (bounds.wid - vbH) / 2;

  return (
    <div className="analytics-panel" data-testid={testId}>
      <div className="spatial-toolbar">
        <div>
          <h3>Warehouse Spatial Heatmap (2D Floorplan)</h3>
          <div className="analytics-panel-subtitle">
            {mappedLocations.length} mapped • {unmappedCount} unmapped locations •{' '}
            {env?.isAuthoritative ? 'Authoritative facility geometry' : 'Coordinate-derived envelope'}
          </div>
        </div>

        <div className="analytics-filter-actions">
          {levels.length > 1 && (
            <select
              aria-label="Filter shelf level"
              value={selectedLevel}
              onChange={(e) => setSelectedLevel(e.target.value)}
              style={{ height: 32, padding: '0 0.5rem', borderRadius: 6, border: '1px solid var(--border-subtle)' }}
            >
              <option value="ALL">All Levels</option>
              {levels.map((lv) => (
                <option key={lv} value={lv}>
                  Level {lv}
                </option>
              ))}
            </select>
          )}
          <button type="button" className="spatial-chip" onClick={() => setZoom((z) => Math.min(3, +(z + 0.25).toFixed(2)))}>
            Zoom +
          </button>
          <button type="button" className="spatial-chip" onClick={() => setZoom((z) => Math.max(0.75, +(z - 0.25).toFixed(2)))}>
            Zoom −
          </button>
          <button type="button" className="spatial-chip" onClick={() => setZoom(1)}>
            Reset
          </button>
          <button type="button" className="spatial-chip" onClick={() => setShowTable((v) => !v)}>
            {showTable ? 'Floorplan SVG' : 'Location Table'}
          </button>
        </div>
      </div>

      <div className="spatial-layer-chips" role="group" aria-label="Heatmap overlay layers">
        {LAYER_OPTIONS.map((opt) => (
          <button
            key={opt.key}
            type="button"
            className={`spatial-chip${activeLayer === opt.key ? ' active' : ''}`}
            onClick={() => onLayerChange(opt.key)}
            aria-pressed={activeLayer === opt.key}
            data-testid={`heatmap-layer-${opt.key}`}
          >
            {opt.label}
          </button>
        ))}
      </div>

      {unmappedCount > 0 && (
        <div className="analytics-notice warning" role="status" data-testid="spatial-unmapped-notice">
          <AppIcon name="AlertTriangle" size={16} />
          <span>
            <strong>{unmappedCount} location(s)</strong> lack authoritative X/Y spatial coordinates and are excluded from the 2D floorplan (visible in Location Table view).
          </span>
        </div>
      )}

      {showTable || mappedLocations.length === 0 ? (
        <div>
          {!showTable && mappedLocations.length === 0 && (
            <div className="analytics-notice info" style={{ marginBottom: '0.75rem' }} data-testid="spatial-missing-geometry">
              <AppIcon name="MapPin" size={16} />
              <span>
                No locations with explicit X/Y spatial coordinates are available for this filter. Showing accessible location breakdown below.
              </span>
            </div>
          )}
          <div className="analytics-table-wrap" tabIndex={0} role="region" aria-label="Spatial Grid Heatmap data table">
            <table className="analytics-table">
              <thead>
                <tr>
                  <th>Location</th>
                  <th>Zone</th>
                  <th>Cube %</th>
                  <th>Pallet %</th>
                  <th>Occupied / Usable CBM</th>
                  <th>Flags</th>
                </tr>
              </thead>
              <tbody>
                {filteredLocations.slice(0, 50).map((loc) => (
                  <tr
                    key={loc.locationId}
                    className={`clickable${selectedLocationId === loc.locationId ? ' selected' : ''}`}
                    onClick={() => onSelectLocation(loc)}
                  >
                    <td><strong>{loc.locationCode}</strong></td>
                    <td>{loc.zoneCode || '—'}</td>
                    <td>{(loc.cubeUtilizationPercent ?? 0).toFixed(1)}%</td>
                    <td>{(loc.palletOccupancyPercent ?? 0).toFixed(1)}%</td>
                    <td>{(loc.occupiedCbm ?? 0).toFixed(2)} / {(loc.usableCbm ?? 0).toFixed(2)}</td>
                    <td>
                      {loc.isOverCapacity ? 'Over-Cap ' : ''}
                      {loc.isBlocked ? 'Blocked ' : ''}
                      {loc.isDeadStock ? 'Dead-Stock ' : ''}
                      {!loc.isOverCapacity && !loc.isBlocked && !loc.isDeadStock ? 'Normal' : ''}
                    </td>
                  </tr>
                ))}
                {filteredLocations.length === 0 && (
                  <tr>
                    <td colSpan={6} style={{ textAlign: 'center', color: 'var(--text-muted)' }}>
                      No locations found for the selected facility / zone filter.
                    </td>
                  </tr>
                )}
              </tbody>
            </table>
          </div>
        </div>
      ) : (
        <div className="spatial-canvas-frame">
          <svg
            viewBox={`${vbX} ${vbY} ${vbW} ${vbH}`}
            style={{ width: '100%', height: 340, display: 'block' }}
            role="img"
            aria-label={`Warehouse 2D spatial heatmap showing ${mappedLocations.length} mapped locations`}
          >
            <rect
              x={bounds.ox}
              y={bounds.oy}
              width={bounds.len}
              height={bounds.wid}
              fill="#ffffff"
              stroke="#94a3b8"
              strokeWidth={0.4}
            />
            {mappedLocations.map((loc) => {
              const x = loc.coordinate?.x ?? 0;
              const y = loc.coordinate?.y ?? 0;
              const w = Math.max(1.5, ((loc.coordinate?.lengthCm ?? 150) || 150) / 100);
              const h = Math.max(1.5, ((loc.coordinate?.widthCm ?? 120) || 120) / 100);
              const fill = getCellFill(loc, activeLayer);
              const isSelected = selectedLocationId === loc.locationId;
              return (
                <g key={loc.locationId} style={{ cursor: 'pointer' }} onClick={() => onSelectLocation(loc)}>
                  <rect
                    x={x}
                    y={y}
                    width={w}
                    height={h}
                    rx={0.2}
                    fill={fill}
                    fillOpacity={0.85}
                    stroke={isSelected ? '#0f172a' : '#334155'}
                    strokeWidth={isSelected ? 0.5 : 0.15}
                  >
                    <title>
                      {`${loc.locationCode} (${loc.zoneCode || 'Unzoned'}) — Cube: ${(loc.cubeUtilizationPercent ?? 0).toFixed(1)}%, Pallet: ${(loc.palletOccupancyPercent ?? 0).toFixed(1)}%`}
                    </title>
                  </rect>
                  {loc.isBlocked && <line x1={x} y1={y} x2={x + w} y2={y + h} stroke="#ffffff" strokeWidth={0.2} />}
                </g>
              );
            })}
          </svg>
        </div>
      )}

      <div className="spatial-legend" aria-label="Heatmap color legend">
        <span className="spatial-legend-item">
          <span className="spatial-legend-swatch" style={{ background: '#16a34a' }} /> Healthy / Normal
        </span>
        <span className="spatial-legend-item">
          <span className="spatial-legend-swatch" style={{ background: '#eab308' }} /> Moderate (60–84%)
        </span>
        <span className="spatial-legend-item">
          <span className="spatial-legend-swatch" style={{ background: '#ea580c' }} /> High (85–100%)
        </span>
        <span className="spatial-legend-item">
          <span className="spatial-legend-swatch" style={{ background: '#dc2626' }} /> Over-Capacity / Dead Stock / Blocked
        </span>
        <span className="spatial-legend-item">
          <span className="spatial-legend-swatch" style={{ background: '#cbd5e1' }} /> Empty / Inactive
        </span>
      </div>
    </div>
  );
};
