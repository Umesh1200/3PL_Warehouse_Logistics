import React from 'react';
import { ProductAffinityClusterDto } from '../../services/slottingIntelligenceApi';

export interface AffinityClusterSvgProps {
  clusters: ProductAffinityClusterDto[];
  selectedClusterId?: string | null;
  onSelectCluster?: (cluster: ProductAffinityClusterDto) => void;
}

/**
 * Lightweight accessible SVG visualization of persisted deterministic Product Affinity clusters.
 * Strictly renders actual backend-persisted clusters (anchor SKU + connected co-location members).
 * Never generates decorative network graphs when no statistically significant clusters exist.
 */
export const AffinityClusterSvg: React.FC<AffinityClusterSvgProps> = ({
  clusters,
  selectedClusterId,
  onSelectCluster,
}) => {
  if (!clusters || clusters.length === 0) {
    return null;
  }

  const displayed = clusters.slice(0, 6);
  const cardW = 240;
  const cardH = 175;
  const cols = Math.min(3, displayed.length);
  const rows = Math.ceil(displayed.length / cols);
  const gap = 16;
  const svgW = cols * cardW + (cols + 1) * gap;
  const svgH = rows * cardH + (rows + 1) * gap;

  return (
    <div data-testid="affinity-cluster-svg-container" style={{ overflowX: 'auto' }}>
      <svg
        width="100%"
        viewBox={`0 0 ${svgW} ${svgH}`}
        style={{ maxWidth: svgW, height: 'auto', display: 'block' }}
        role="img"
        aria-label={`Product affinity co-location clusters diagram showing ${displayed.length} persisted cluster(s)`}
      >
        {displayed.map((cluster, cIdx) => {
          const col = cIdx % cols;
          const row = Math.floor(cIdx / cols);
          const ox = gap + col * (cardW + gap);
          const oy = gap + row * (cardH + gap);
          const cx = ox + cardW / 2;
          const cy = oy + 96;
          const radius = 52;
          const isSelected = selectedClusterId === cluster.id;

          const nonAnchorMembers = cluster.members.filter((m) => !m.isAnchor);

          return (
            <g
              key={cluster.id}
              onClick={() => onSelectCluster?.(cluster)}
              style={{ cursor: onSelectCluster ? 'pointer' : 'default' }}
            >
              <rect
                x={ox}
                y={oy}
                width={cardW}
                height={cardH}
                rx={10}
                fill={isSelected ? '#eff6ff' : '#ffffff'}
                stroke={isSelected ? '#2563eb' : '#cbd5e1'}
                strokeWidth={isSelected ? 2 : 1}
              />
              <text x={ox + 12} y={oy + 20} fontSize={11} fontWeight={700} fill="#0f172a">
                {cluster.clusterCode} ({cluster.itemCount} SKUs)
              </text>
              <text x={ox + cardW - 12} y={oy + 20} textAnchor="end" fontSize={10} fontWeight={600} fill="#0369a1">
                Avg Lift {cluster.averageLift.toFixed(2)}×
              </text>

              {/* Edges from anchor to co-located members */}
              {nonAnchorMembers.map((member, mIdx) => {
                const angle = (2 * Math.PI * mIdx) / Math.max(1, nonAnchorMembers.length) - Math.PI / 2;
                const mx = cx + radius * Math.cos(angle);
                const my = cy + radius * Math.sin(angle);
                return (
                  <g key={member.id}>
                    <line x1={cx} y1={cy} x2={mx} y2={my} stroke="#64748b" strokeWidth={1.5} strokeDasharray="3 2" />
                    <circle cx={mx} cy={my} r={14} fill="#e0f2fe" stroke="#0284c7" strokeWidth={1.5}>
                      <title>
                        Member SKU: {member.sku} · Degree: {member.withinClusterDegree} · Avg Lift: {member.averageWithinClusterLift.toFixed(2)}×
                      </title>
                    </circle>
                    <text x={mx} y={my + 3} textAnchor="middle" fontSize={8} fontWeight={600} fill="#0c4a6e">
                      {member.sku.slice(-6)}
                    </text>
                  </g>
                );
              })}

              {/* Anchor SKU node */}
              <circle cx={cx} cy={cy} r={20} fill="#1d4ed8" stroke="#1e3a8a" strokeWidth={2}>
                <title>
                  Anchor SKU: {cluster.primaryAnchorSku} · Max Lift: {cluster.maxLift.toFixed(2)}×
                </title>
              </circle>
              <text x={cx} y={cy - 2} textAnchor="middle" fontSize={8} fontWeight={700} fill="#ffffff">
                ANCHOR
              </text>
              <text x={cx} y={cy + 9} textAnchor="middle" fontSize={8} fontWeight={600} fill="#dbeafe">
                {cluster.primaryAnchorSku.slice(-7)}
              </text>
            </g>
          );
        })}
      </svg>
    </div>
  );
};
