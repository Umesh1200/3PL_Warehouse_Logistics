import React from 'react';
import { GeometricPackingEvaluationDto } from '../../services/slottingIntelligenceApi';

export interface GeometricPackingSvgProps {
  evaluation: GeometricPackingEvaluationDto;
}

/**
 * Accessible SVG visualization of backend-calculated 2D planar rectangle packing.
 * Renders storage floor boundary, existing physical stock footprints, candidate placement rectangles,
 * orientation labels, unused area summary, and mandatory 2D-scope disclaimer.
 * Never fabricates geometry when backend reports IsGeometryAvailable = false.
 */
export const GeometricPackingSvg: React.FC<GeometricPackingSvgProps> = ({ evaluation }) => {
  if (!evaluation.isGeometryAvailable || !evaluation.locationLengthCm || !evaluation.locationWidthCm) {
    return (
      <div className="analytics-notice tone-warning" data-testid="geometric-packing-unavailable" role="status">
        <div>
          <strong>2D Geometric Packing Unavailable</strong>
          <p style={{ margin: '4px 0 0' }}>
            {evaluation.unavailableReason || 'Authoritative location or item dimensions are not configured.'}
          </p>
        </div>
      </div>
    );
  }

  const locL = evaluation.locationLengthCm;
  const locW = evaluation.locationWidthCm;
  const padLeft = 44;
  const padTop = 26;
  const padRight = 24;
  const padBottom = 38;
  const maxDrawW = 460;
  const maxDrawH = 260;

  const scale = Math.min(maxDrawW / Math.max(locL, 1), maxDrawH / Math.max(locW, 1));
  const drawW = locL * scale;
  const drawH = locW * scale;
  const svgW = Math.round(padLeft + drawW + padRight);
  const svgH = Math.round(padTop + drawH + padBottom);

  return (
    <div data-testid="geometric-packing-svg-container">
      <div className="analytics-notice tone-info" style={{ marginBottom: 12 }}>
        <div>
          <strong>2D Planar Surface Fit Scope:</strong> {evaluation.scopeDisclaimer}
        </div>
      </div>

      <div style={{ display: 'flex', flexWrap: 'wrap', gap: 16, alignItems: 'flex-start' }}>
        <svg
          width="100%"
          viewBox={`0 0 ${svgW} ${svgH}`}
          style={{ maxWidth: svgW, height: 'auto', display: 'block', background: '#f8fafc', borderRadius: 8, border: '1px solid #cbd5e1' }}
          role="img"
          aria-label={`2D geometric packing floor map for ${evaluation.sku} in location ${evaluation.locationCode}: ${evaluation.canFit ? 'Fits' : 'Does not fit'}`}
        >
          {/* Title axis */}
          <text x={padLeft} y={16} fontSize={11} fontWeight={700} fill="#1e293b">
            {evaluation.locationCode} Floor ({locL.toFixed(1)} × {locW.toFixed(1)} cm · H: {evaluation.locationHeightCm?.toFixed(1)} cm)
          </text>

          {/* Storage location boundary */}
          <rect
            x={padLeft}
            y={padTop}
            width={drawW}
            height={drawH}
            fill="#ffffff"
            stroke="#334155"
            strokeWidth={2}
          />

          {/* Existing physical stock placements */}
          {evaluation.existingPlacements.map((p, idx) => {
            const rx = padLeft + p.xCoordCm * scale;
            const ry = padTop + (locW - p.yCoordCm - p.footprintWidthCm) * scale;
            const rw = Math.max(2, p.footprintLengthCm * scale);
            const rh = Math.max(2, p.footprintWidthCm * scale);
            return (
              <g key={`existing-${idx}`}>
                <rect
                  x={rx}
                  y={ry}
                  width={rw}
                  height={rh}
                  fill="#94a3b8"
                  fillOpacity={0.65}
                  stroke="#475569"
                  strokeWidth={1.5}
                >
                  <title>
                    Existing stock: {p.sku} ({p.quantity} units, {p.footprintLengthCm}×{p.footprintWidthCm} cm, {p.orientation})
                  </title>
                </rect>
                {rw > 34 && rh > 16 && (
                  <text x={rx + rw / 2} y={ry + rh / 2 + 4} textAnchor="middle" fontSize={9} fontWeight={600} fill="#0f172a">
                    {p.sku.slice(0, 10)}
                  </text>
                )}
              </g>
            );
          })}

          {/* Candidate placements */}
          {evaluation.candidatePlacements.map((p, idx) => {
            const rx = padLeft + p.xCoordCm * scale;
            const ry = padTop + (locW - p.yCoordCm - p.footprintWidthCm) * scale;
            const rw = Math.max(2, p.footprintLengthCm * scale);
            const rh = Math.max(2, p.footprintWidthCm * scale);
            return (
              <g key={`candidate-${idx}`}>
                <rect
                  x={rx}
                  y={ry}
                  width={rw}
                  height={rh}
                  fill="#0ea5e9"
                  fillOpacity={0.55}
                  stroke="#0369a1"
                  strokeWidth={1.75}
                  strokeDasharray="4 2"
                >
                  <title>
                    Candidate placement: {p.sku} ({p.quantity} units, {p.footprintLengthCm}×{p.footprintWidthCm} cm, {p.orientation}, tiers: {p.verticalTierCount})
                  </title>
                </rect>
                {rw > 34 && rh > 16 && (
                  <text x={rx + rw / 2} y={ry + rh / 2 + 4} textAnchor="middle" fontSize={9} fontWeight={700} fill="#0c4a6e">
                    {p.orientation === 'Rotated' ? '90°' : '0°'} ({p.verticalTierCount}t)
                  </text>
                )}
              </g>
            );
          })}

          {/* Dimension labels */}
          <text x={padLeft + drawW / 2} y={padTop + drawH + 20} textAnchor="middle" fontSize={10} fill="#475569">
            Length X: {locL.toFixed(1)} cm
          </text>
          <text
            x={14}
            y={padTop + drawH / 2}
            textAnchor="middle"
            fontSize={10}
            fill="#475569"
            transform={`rotate(-90 14 ${padTop + drawH / 2})`}
          >
            Width Y: {locW.toFixed(1)} cm
          </text>
        </svg>

        <div style={{ flex: '1 1 220px', minWidth: 220, fontSize: 13 }}>
          <div style={{ marginBottom: 8 }}>
            <strong>Placement Result: </strong>
            <span
              className={`analytics-badge ${evaluation.canFit ? 'tone-success' : 'tone-danger'}`}
              data-testid="geometric-packing-result-badge"
            >
              {evaluation.canFit ? `Fits (${evaluation.selectedOrientation})` : 'Rejected'}
            </span>
          </div>
          {evaluation.rejectionReason && (
            <p style={{ color: '#b91c1c', margin: '0 0 8px' }} data-testid="geometric-packing-rejection">
              {evaluation.rejectionReason}
            </p>
          )}
          <div style={{ display: 'grid', gridTemplateColumns: '1fr auto', gap: '4px 12px', color: '#334155' }}>
            <span>Item Dimensions:</span>
            <strong>
              {evaluation.itemLengthCm?.toFixed(1)} × {evaluation.itemWidthCm?.toFixed(1)} × {evaluation.itemHeightCm?.toFixed(1)} cm
            </strong>
            <span>Rotation / Max Stack:</span>
            <strong>
              {evaluation.allowPlanarRotation ? '0° / 90°' : '0° Fixed'} · {evaluation.stackabilityFactor}×
            </strong>
            <span>Total Floor Area:</span>
            <strong>{evaluation.totalSurfaceAreaCm2.toLocaleString()} cm²</strong>
            <span>Existing Occupied:</span>
            <strong>{evaluation.occupiedAreaCm2.toLocaleString()} cm²</strong>
            <span>Candidate Area:</span>
            <strong>{evaluation.candidateAreaCm2.toLocaleString()} cm²</strong>
            <span>Unused Area:</span>
            <strong>{evaluation.unusedAreaCm2.toLocaleString()} cm²</strong>
            <span>2D Surface Utilization:</span>
            <strong>{evaluation.surfaceUtilizationPercent.toFixed(1)}%</strong>
          </div>
          <div style={{ display: 'flex', gap: 12, marginTop: 10, fontSize: 11, color: '#475569' }}>
            <span>
              <span style={{ display: 'inline-block', width: 10, height: 10, background: '#94a3b8', border: '1px solid #475569', marginRight: 4 }} />
              Existing Stock
            </span>
            <span>
              <span style={{ display: 'inline-block', width: 10, height: 10, background: '#0ea5e9', border: '1px dashed #0369a1', marginRight: 4 }} />
              Candidate Placement
            </span>
          </div>
        </div>
      </div>
    </div>
  );
};
