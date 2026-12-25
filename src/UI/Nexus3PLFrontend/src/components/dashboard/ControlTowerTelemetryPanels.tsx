import React, { useState } from 'react';
import {
  Area,
  AreaChart,
  CartesianGrid,
  ResponsiveContainer,
  Tooltip,
  XAxis,
  YAxis,
} from 'recharts';
import { AppIcon } from '../common/AppIcon';
import { Badge, Button } from '../ui';
import { Link } from '../../context/RouterContext';
import {
  HourlyThroughputPacingDto,
  MultiFacilityComparisonDto,
  OrderFulfillmentSlaDashboardDto,
} from '../../types/controlTower';
import { formatNumber } from '../../utils/formatters';

function formatFacilityHour(utcIso: string, tz?: string): string {
  const dt = new Date(utcIso);
  if (Number.isNaN(dt.getTime())) return utcIso;
  try {
    return new Intl.DateTimeFormat('en-US', {
      timeZone: tz || 'UTC',
      hour: '2-digit',
      minute: '2-digit',
      hour12: false,
    }).format(dt);
  } catch {
    return dt.toISOString().slice(11, 16) + 'Z';
  }
}

export interface ControlTowerTelemetryPanelsProps {
  facilityId?: string;
  facilityTimezone?: string;
  canViewSla: boolean;
  slaData: OrderFulfillmentSlaDashboardDto | null;
  loadingSla: boolean;
  slaError: string | null;
  onRetrySla: () => void;
  canViewProductivity: boolean;
  hourlyPacing: HourlyThroughputPacingDto[];
  loadingHourly: boolean;
  hourlyError: string | null;
  onRetryHourly: () => void;
  canViewMultiFacility: boolean;
  multiFacility: MultiFacilityComparisonDto | null;
  loadingMultiFacility: boolean;
  multiFacilityError: string | null;
  onRetryMultiFacility: () => void;
  selectedClientId: string;
  clientOptions: Array<{ id: string; accountCode: string; companyName: string }>;
  isClientUser: boolean;
  onClientChange: (clientId: string) => void;
  canOpenDecisions: boolean;
}

export const ControlTowerTelemetryPanels: React.FC<ControlTowerTelemetryPanelsProps> = ({
  facilityId,
  facilityTimezone,
  canViewSla,
  slaData,
  loadingSla,
  slaError,
  onRetrySla,
  canViewProductivity,
  hourlyPacing,
  loadingHourly,
  hourlyError,
  onRetryHourly,
  canViewMultiFacility,
  multiFacility,
  loadingMultiFacility,
  multiFacilityError,
  onRetryMultiFacility,
  selectedClientId,
  clientOptions,
  isClientUser,
  onClientChange,
  canOpenDecisions,
}) => {
  const [hourlyView, setHourlyView] = useState<'chart' | 'table'>('chart');
  const [hoveredIdx, setHoveredIdx] = useState<number | null>(null);

  const visibleBuckets = hourlyPacing.slice(-8);
  const rawMaxUnits = visibleBuckets.reduce(
    (max, h) => Math.max(max, h.unitsPickedCount),
    0
  );
  const chartMaxY = rawMaxUnits > 0 ? Math.ceil(rawMaxUnits / 10) * 10 : 10;

  return (
    <div className="ct-extended-stack" data-testid="control-tower-extended-panels">
      {canOpenDecisions && (
        <section
          className="bottlenecks-card ct-decisions-strip"
          aria-label="Decision Intelligence Shortcut"
          data-testid="ct-decisions-callout"
        >
          <div className="ct-decisions-copy">
            <div className="ct-decisions-icon" aria-hidden="true">
              <AppIcon name="Compass" size="sm" color="primary" />
            </div>
            <div>
              <strong className="ct-decisions-title">Integrated Decision Intelligence &amp; Advisory Oversight</strong>
              <p className="ct-decisions-desc">
                Review prioritized cross-domain advisory recommendations, labor capacity extrapolations, and statistical carrier benchmarks.
              </p>
            </div>
          </div>
          <Link to="/app/analytics/decisions" className="ui-btn ui-btn-primary ct-decisions-cta" data-testid="ct-open-decisions-link">
            <AppIcon name="ChevronRight" size="xs" color="inverse" /> Open Decision Intelligence
          </Link>
        </section>
      )}

      {/* Order Fulfillment SLA Monitor */}
      {canViewSla && (
        <section className="bottlenecks-card" aria-label="Order Fulfillment SLA Monitor" data-testid="ct-sla-panel">
          <div className="bottlenecks-header">
            <div className="bottlenecks-title-wrap">
              <h3 className="bottlenecks-title">
                <AppIcon name="Clock" size="sm" color="primary" />
                <span>Order Fulfillment SLA Monitor</span>
              </h3>
              {slaData?.facilityLocalDate && (
                <Badge tone="neutral">
                  {slaData.facilityLocalDate} ({slaData.facilityTimezone || facilityTimezone || 'UTC'})
                </Badge>
              )}
            </div>

            <div className="ct-panel-controls">
              {!isClientUser && clientOptions.length > 0 && (
                <label className="ct-inline-select-label">
                  <span>Client SLA Scope:</span>
                  <select
                    aria-label="Filter SLA by client"
                    className="ct-select"
                    value={selectedClientId}
                    onChange={(e) => onClientChange(e.target.value)}
                  >
                    <option value="">All Facility Clients</option>
                    {clientOptions.map((c) => (
                      <option key={c.id} value={c.id}>
                        {c.accountCode} — {c.companyName}
                      </option>
                    ))}
                  </select>
                </label>
              )}

              {slaData && (
                <div className="ct-badge-group">
                  {(slaData.totalEvaluatedOrdersCount === 0 || slaData.hasSlaOrders === false) &&
                  (slaData.missingCompletionEvidenceOrdersCount ?? 0) > 0 ? (
                    <span data-testid="sla-insufficient-evidence-badge">
                      <Badge tone="warning" dot>SLA: Insufficient Evidence</Badge>
                    </span>
                  ) : slaData.hasSlaOrders === false || slaData.totalEvaluatedOrdersCount === 0 ? (
                    <Badge tone="neutral" dot>SLA: No Orders</Badge>
                  ) : slaData.contractualEvaluatedOrdersCount !== undefined && slaData.contractualEvaluatedOrdersCount === 0 ? (
                    <Badge tone="warning" dot>Heuristic 24h Est: {slaData.slaAdherencePercent}%</Badge>
                  ) : (
                    <Badge
                      tone={slaData.breachedCount > 0 ? 'danger' : slaData.atRiskCount > 0 ? 'warning' : 'success'}
                      dot
                    >
                      SLA Adherence: {slaData.contractualSlaAdherencePercent ?? slaData.slaAdherencePercent}%
                    </Badge>
                  )}
                  {(slaData.missingCompletionEvidenceOrdersCount ?? 0) > 0 && (
                    <span data-testid="sla-missing-completion-badge">
                      <Badge tone="warning">
                        {slaData.missingCompletionEvidenceOrdersCount} missing completion evidence
                      </Badge>
                    </span>
                  )}
                  {(slaData.heuristicFallbackOrdersCount ?? 0) > 0 && (
                    <Badge tone="warning">
                      {slaData.heuristicFallbackOrdersCount} heuristic (24h)
                    </Badge>
                  )}
                  {slaData.hasCompleteContractualSlaCohort === false && (slaData.contractualEvaluatedOrdersCount ?? 0) > 0 && (
                    <span data-testid="sla-incomplete-cohort-badge">
                      <Badge tone="info">Incomplete Contractual Cohort</Badge>
                    </span>
                  )}
                </div>
              )}
            </div>
          </div>

          {loadingSla && <div className="skeleton-line" style={{ width: '65%' }} />}
          {slaError && !loadingSla && (
            <div className="ct-stage-error">
              <span>{slaError}</span>
              <Button variant="secondary" size="sm" onClick={onRetrySla}>
                Retry SLA
              </Button>
            </div>
          )}

          {slaData && !loadingSla && !slaError && (
            <>
              <div className="ct-sla-strip ct-tabular">
                <div className="ct-sla-cell">
                  <span className="ct-sla-label">On track / approaching</span>
                  <div className="ct-sla-value-row">
                    <strong>{slaData.onTrackCount + slaData.approachingDeadlineCount}</strong>
                    <span>{slaData.onTrackCount} track / {slaData.approachingDeadlineCount} approaching</span>
                  </div>
                </div>
                <div className={`ct-sla-cell${slaData.atRiskCount > 0 ? ' is-warning' : ''}`}>
                  <span className="ct-sla-label">At risk (&le; 60m)</span>
                  <div className="ct-sla-value-row">
                    <strong>{slaData.atRiskCount}</strong>
                    <span>active orders</span>
                  </div>
                </div>
                <div className={`ct-sla-cell${slaData.breachedCount > 0 ? ' is-danger' : ''}`}>
                  <span className="ct-sla-label">SLA breached</span>
                  <div className="ct-sla-value-row">
                    <strong>{slaData.breachedCount}</strong>
                    <span>past cutoff</span>
                  </div>
                </div>
                <div className="ct-sla-cell">
                  <span className="ct-sla-label">Completed (window)</span>
                  <div className="ct-sla-value-row">
                    <strong>{slaData.completedWithinSlaCount} in</strong>
                    <span>/ {slaData.completedOutsideSlaCount} late</span>
                  </div>
                </div>
              </div>

              {(slaData.urgentOrders ?? []).length > 0 && (
                <div
                  className="ct-table-wrap"
                  tabIndex={0}
                  role="region"
                  aria-label="Urgent SLA orders table"
                >
                  <table className="ct-table">
                    <thead>
                      <tr>
                        <th scope="col">Order</th>
                        <th scope="col">Customer</th>
                        <th scope="col">Carrier / service</th>
                        <th scope="col">Status</th>
                        <th scope="col" className="is-num">Remaining</th>
                      </tr>
                    </thead>
                    <tbody>
                      {(slaData.urgentOrders ?? []).slice(0, 6).map((ord) => (
                        <tr key={ord.orderId}>
                          <td><strong className="ct-mono">{ord.orderNumber}</strong></td>
                          <td>{ord.customerName}</td>
                          <td>{ord.carrierCode || 'Unassigned'} ({String(ord.serviceLevel)})</td>
                          <td>
                            <div className="ct-badge-group">
                              <Badge tone={String(ord.slaStatus) === 'Breached' ? 'danger' : 'warning'} dot>
                                {String(ord.slaStatus)}
                              </Badge>
                              {ord.isHeuristicDeadline && <Badge tone="info">Heuristic 24h</Badge>}
                            </div>
                          </td>
                          <td className="is-num ct-tabular">{ord.remainingMinutes} min</td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              )}
            </>
          )}
        </section>
      )}

      {/* Hourly Physical Throughput Pacing — SVG Chart + Accessible Table Toggle */}
      {canViewProductivity && facilityId && (
        <section className="bottlenecks-card" aria-label="Hourly Throughput Pacing" data-testid="ct-hourly-pacing-panel">
          <div className="bottlenecks-header">
            <div className="bottlenecks-title-wrap">
              <h3 className="bottlenecks-title">
                <AppIcon name="BarChart3" size="sm" color="primary" />
                <span>Hourly Physical Throughput ({facilityTimezone || 'UTC'})</span>
              </h3>
              <Badge tone="neutral">{hourlyPacing.length} active hour bucket(s)</Badge>
            </div>
            {visibleBuckets.length > 0 && (
              <div className="ct-segmented" role="group" aria-label="Throughput view mode">
                <button
                  type="button"
                  className={`ct-seg-btn${hourlyView === 'chart' ? ' is-active' : ''}`}
                  aria-pressed={hourlyView === 'chart'}
                  onClick={() => setHourlyView('chart')}
                  data-testid="ct-hourly-view-chart"
                >
                  Chart
                </button>
                <button
                  type="button"
                  className={`ct-seg-btn${hourlyView === 'table' ? ' is-active' : ''}`}
                  aria-pressed={hourlyView === 'table'}
                  onClick={() => setHourlyView('table')}
                  data-testid="ct-hourly-view-table"
                >
                  Table
                </button>
              </div>
            )}
          </div>

          {loadingHourly && <div className="skeleton-line" style={{ width: '60%' }} />}
          {hourlyError && !loadingHourly && (
            <div className="ct-stage-error">
              <span>{hourlyError}</span>
              <Button variant="secondary" size="sm" onClick={onRetryHourly}>
                Retry Hourly Pacing
              </Button>
            </div>
          )}

          {!loadingHourly && !hourlyError && hourlyPacing.length === 0 && (
            <div className="ct-empty-inline">
              No hourly throughput snapshots recorded in the current facility business day window.
            </div>
          )}

          {!loadingHourly && !hourlyError && visibleBuckets.length > 0 && (
            <>
              {hourlyPacing.some((b) => b.overlapsFractionalTimezoneBoundary) && (
                <p className="ct-chart-note" data-testid="ct-hourly-fractional-overlap-note">
                  Note: Initial UTC hour bucket overlaps the fractional-offset facility local-day boundary.
                </p>
              )}

              {hourlyView === 'chart' ? (
                <div className="ct-chart-wrap" data-testid="ct-hourly-svg-chart">
                  {(() => {
                    const chartData = visibleBuckets.map((b) => ({
                      hourLabel: formatFacilityHour(b.hourTimestampUtc, facilityTimezone),
                      unitsPicked: b.unitsPickedCount,
                      ordersDispatched: b.ordersDispatchedCount,
                      uphLabel: b.isWorkforceTelemetryRedacted ? 'Restricted' : `${b.unitsPerLaborHour} UPH`,
                    }));
                    const areaChartEl = (
                      <AreaChart
                        data={chartData}
                        width={560}
                        height={220}
                        margin={{ top: 10, right: 16, left: -8, bottom: 2 }}
                      >
                        <defs>
                          <linearGradient id="ctUnitsPickedGrad" x1="0" y1="0" x2="0" y2="1">
                            <stop offset="0%" stopColor="#2563EB" stopOpacity={0.22} />
                            <stop offset="100%" stopColor="#2563EB" stopOpacity={0.02} />
                          </linearGradient>
                          <linearGradient id="ctOrdersDispGrad" x1="0" y1="0" x2="0" y2="1">
                            <stop offset="0%" stopColor="#0284C7" stopOpacity={0.14} />
                            <stop offset="100%" stopColor="#0284C7" stopOpacity={0.0} />
                          </linearGradient>
                        </defs>
                        <CartesianGrid stroke="#E2E8F0" strokeDasharray="3 3" vertical={false} />
                        <XAxis
                          dataKey="hourLabel"
                          tick={{ fill: '#475569', fontSize: 11.5 }}
                          axisLine={{ stroke: '#E2E8F0' }}
                          tickLine={false}
                        />
                        <YAxis
                          domain={[0, chartMaxY]}
                          tick={{ fill: '#475569', fontSize: 11.5 }}
                          axisLine={false}
                          tickLine={false}
                        />
                        <Tooltip
                          content={({ active, payload }) => {
                            if (!active || !payload || payload.length === 0) return null;
                            const row = payload[0].payload as (typeof chartData)[number];
                            return (
                              <div
                                style={{
                                  background: '#0B1B3D',
                                  color: '#FFFFFF',
                                  padding: '8px 10px',
                                  borderRadius: 8,
                                  fontSize: 12,
                                  boxShadow: '0 10px 24px -6px rgba(11, 27, 61, 0.35)',
                                  fontVariantNumeric: 'tabular-nums',
                                }}
                              >
                                <div style={{ fontWeight: 600, marginBottom: 4, color: '#BAE6FD' }}>{row.hourLabel}</div>
                                <div>Units picked: <strong>{formatNumber(row.unitsPicked)}</strong></div>
                                <div>Dispatched: <strong>{formatNumber(row.ordersDispatched)}</strong></div>
                                <div>Velocity: <strong>{row.uphLabel}</strong></div>
                              </div>
                            );
                          }}
                        />
                        <Area
                          type="monotone"
                          dataKey="unitsPicked"
                          name="Units picked"
                          stroke="#2563EB"
                          strokeWidth={2.25}
                          fill="url(#ctUnitsPickedGrad)"
                          activeDot={{ r: 4, fill: '#2563EB', stroke: '#FFFFFF', strokeWidth: 2 }}
                          isAnimationActive={false}
                        />
                        <Area
                          type="monotone"
                          dataKey="ordersDispatched"
                          name="Orders dispatched"
                          stroke="#0284C7"
                          strokeWidth={2}
                          strokeDasharray="4 3"
                          fill="url(#ctOrdersDispGrad)"
                          activeDot={{ r: 3.5, fill: '#0284C7', stroke: '#FFFFFF', strokeWidth: 1.5 }}
                          isAnimationActive={false}
                        />
                      </AreaChart>
                    );

                    return typeof ResizeObserver !== 'undefined' ? (
                      <ResponsiveContainer width="100%" height={220}>
                        {areaChartEl}
                      </ResponsiveContainer>
                    ) : (
                      areaChartEl
                    );
                  })()}

                  <div className="ct-chart-legend ct-tabular">
                    <span className="ct-legend-item">
                      <span className="ct-legend-swatch" aria-hidden="true" />
                      Units picked (physical throughput)
                    </span>
                    <span className="ct-legend-item">
                      <span className="ct-legend-swatch" style={{ background: '#0284C7' }} aria-hidden="true" />
                      Orders dispatched
                    </span>
                    {hoveredIdx !== null && visibleBuckets[hoveredIdx] ? (
                      <span className="ct-legend-detail">
                        <strong>{formatFacilityHour(visibleBuckets[hoveredIdx].hourTimestampUtc, facilityTimezone)}</strong>:{' '}
                        {formatNumber(visibleBuckets[hoveredIdx].unitsPickedCount)} units &middot;{' '}
                        {visibleBuckets[hoveredIdx].ordersDispatchedCount} disp &middot;{' '}
                        {visibleBuckets[hoveredIdx].isWorkforceTelemetryRedacted
                          ? 'Restricted'
                          : `${visibleBuckets[hoveredIdx].unitsPerLaborHour} UPH`}
                      </span>
                    ) : (
                      <span className="ct-legend-detail">
                        Latest: {formatNumber(visibleBuckets[visibleBuckets.length - 1].unitsPickedCount)} units &middot;{' '}
                        {visibleBuckets[visibleBuckets.length - 1].ordersDispatchedCount} disp &middot;{' '}
                        {visibleBuckets[visibleBuckets.length - 1].isWorkforceTelemetryRedacted
                          ? 'Restricted'
                          : `${visibleBuckets[visibleBuckets.length - 1].unitsPerLaborHour} UPH`}
                      </span>
                    )}
                  </div>
                </div>
              ) : (
                <div
                  className="ct-table-wrap"
                  tabIndex={0}
                  role="region"
                  aria-label="Hourly throughput table"
                  data-testid="ct-hourly-table-wrap"
                >
                  <table className="ct-table">
                    <thead>
                      <tr>
                        <th scope="col">Hour</th>
                        <th scope="col" className="is-num">Units picked</th>
                        <th scope="col" className="is-num">Cartons packed</th>
                        <th scope="col" className="is-num">Orders dispatched</th>
                        <th scope="col" className="is-num">Labor velocity</th>
                      </tr>
                    </thead>
                    <tbody>
                      {visibleBuckets.map((bucket) => (
                        <tr key={bucket.hourTimestampUtc}>
                          <td className="ct-mono">{formatFacilityHour(bucket.hourTimestampUtc, facilityTimezone)}</td>
                          <td className="is-num ct-tabular">{formatNumber(bucket.unitsPickedCount)}</td>
                          <td className="is-num ct-tabular">{formatNumber(bucket.cartonsPackedCount)}</td>
                          <td className="is-num ct-tabular">{formatNumber(bucket.ordersDispatchedCount)}</td>
                          <td className="is-num ct-tabular">
                            {bucket.isWorkforceTelemetryRedacted ? 'Restricted' : `${bucket.unitsPerLaborHour} UPH`}
                          </td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              )}
            </>
          )}
        </section>
      )}

      {/* Multi-Facility Network Comparison */}
      {canViewMultiFacility && (
        <section className="bottlenecks-card" aria-label="Multi-Facility Network Comparison" data-testid="ct-multi-facility-panel">
          <div className="bottlenecks-header">
            <div className="bottlenecks-title-wrap">
              <h3 className="bottlenecks-title">
                <AppIcon name="Warehouse" size="sm" color="primary" />
                <span>Multi-Facility Network Comparison</span>
              </h3>
            </div>
            {multiFacility && (
              <Badge tone="neutral">
                {multiFacility.facilities.length} Active Facility Nodes &middot; Network SDA {multiFacility.networkSameDayDispatchAdherencePercent}%
              </Badge>
            )}
          </div>

          {loadingMultiFacility && <div className="skeleton-line" style={{ width: '75%' }} />}
          {multiFacilityError && !loadingMultiFacility && (
            <div className="ct-stage-error">
              <span>{multiFacilityError}</span>
              <Button variant="secondary" size="sm" onClick={onRetryMultiFacility}>
                Retry Multi-Facility
              </Button>
            </div>
          )}

          {multiFacility && !loadingMultiFacility && !multiFacilityError && (
            <div
              className="ct-table-wrap"
              tabIndex={0}
              role="region"
              aria-label="Multi-facility network comparison table"
            >
              <table className="ct-table">
                <thead>
                  <tr>
                    <th scope="col">Facility</th>
                    <th scope="col">Country / timezone</th>
                    <th scope="col" className="is-num">Orders (rcv / disp)</th>
                    <th scope="col" className="is-num">UPH</th>
                    <th scope="col" className="is-num">SDA %</th>
                    <th scope="col" className="is-num">Cube fill %</th>
                    <th scope="col">Bottlenecks / SLA breaches</th>
                  </tr>
                </thead>
                <tbody>
                  {multiFacility.facilities.map((fac) => (
                    <tr key={fac.facilityId}>
                      <td>
                        <strong>{fac.facilityCode}</strong> — {fac.facilityName}
                      </td>
                      <td>
                        {fac.countryCode || '—'} &middot; {fac.facilityTimezone || 'UTC'} ({fac.facilityLocalDate || '—'})
                      </td>
                      <td className="is-num ct-tabular">
                        {formatNumber(fac.ordersReceivedToday)} / {formatNumber(fac.ordersDispatchedToday)}
                      </td>
                      <td className="is-num ct-tabular">{fac.unitsPerLaborHour}</td>
                      <td className="is-num ct-tabular">{fac.sameDayDispatchAdherencePercent}%</td>
                      <td className="is-num ct-tabular">{fac.volumetricCubeFillPercent}%</td>
                      <td>
                        <Badge tone={fac.activeBottlenecksCount > 0 || fac.criticalSlaBreachesCount > 0 ? 'warning' : 'success'} dot>
                          {fac.activeBottlenecksCount} bottlenecks / {fac.criticalSlaBreachesCount} breached
                        </Badge>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </section>
      )}
    </div>
  );
};
