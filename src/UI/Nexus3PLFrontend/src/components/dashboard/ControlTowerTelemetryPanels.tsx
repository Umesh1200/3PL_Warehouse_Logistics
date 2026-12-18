import React from 'react';
import { AppIcon } from '../common/AppIcon';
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
  const maxUnitsInHour = hourlyPacing.reduce(
    (max, h) => Math.max(max, h.unitsPickedCount, h.ordersDispatchedCount),
    0,
  );

  return (
    <div style={{ display: 'flex', flexDirection: 'column', gap: '20px' }} data-testid="control-tower-extended-panels">
      {canOpenDecisions && (
        <div
          className="bottlenecks-card"
          role="region"
          aria-label="Decision Intelligence Shortcut"
          data-testid="ct-decisions-callout"
          style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', flexWrap: 'wrap', gap: '12px' }}
        >
          <div style={{ display: 'flex', alignItems: 'center', gap: '10px', flexWrap: 'wrap' }}>
            <AppIcon name="Compass" size="sm" color="primary" />
            <div>
              <strong style={{ fontSize: '14px' }}>Integrated Decision Intelligence &amp; Advisory Oversight</strong>
              <div style={{ fontSize: '12.5px', color: 'var(--text-muted)' }}>
                Review prioritized cross-domain advisory recommendations, labor capacity extrapolations, and statistical carrier benchmarks.
              </div>
            </div>
          </div>
          <Link to="/app/analytics/decisions" className="btn btn-primary" data-testid="ct-open-decisions-link">
            <AppIcon name="ChevronRight" size="xs" /> Open Decision Intelligence
          </Link>
        </div>
      )}

      {/* Order Fulfillment SLA Monitor */}
      {canViewSla && (
        <section className="bottlenecks-card" role="region" aria-label="Order Fulfillment SLA Monitor" data-testid="ct-sla-panel">
          <div className="bottlenecks-header" style={{ flexWrap: 'wrap', gap: '10px' }}>
            <h3 className="bottlenecks-title">
              <AppIcon name="Clock" size="sm" color="primary" />
              <span>Order Fulfillment SLA Monitor</span>
              {slaData?.facilityLocalDate && (
                <span className="badge badge-info" style={{ fontSize: '11px', marginLeft: '6px' }}>
                  {slaData.facilityLocalDate} ({slaData.facilityTimezone || facilityTimezone || 'UTC'})
                </span>
              )}
            </h3>
            <div style={{ display: 'flex', alignItems: 'center', gap: '10px', flexWrap: 'wrap' }}>
              {!isClientUser && clientOptions.length > 0 && (
                <label style={{ fontSize: '12px', display: 'flex', alignItems: 'center', gap: '6px' }}>
                  <span>Client SLA Scope:</span>
                  <select
                    aria-label="Filter SLA by client"
                    value={selectedClientId}
                    onChange={(e) => onClientChange(e.target.value)}
                    style={{ height: '30px', padding: '0 8px', borderRadius: '6px', border: '1px solid var(--border-subtle)' }}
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
                <div style={{ display: 'flex', alignItems: 'center', gap: '6px', flexWrap: 'wrap' }}>
                  {(slaData.totalEvaluatedOrdersCount === 0 || slaData.hasSlaOrders === false) &&
                  (slaData.missingCompletionEvidenceOrdersCount ?? 0) > 0 ? (
                    <span className="badge badge-warning" data-testid="sla-insufficient-evidence-badge">
                      SLA: Insufficient Evidence
                    </span>
                  ) : slaData.hasSlaOrders === false || slaData.totalEvaluatedOrdersCount === 0 ? (
                    <span className="badge badge-info">SLA: No Orders</span>
                  ) : slaData.contractualEvaluatedOrdersCount !== undefined && slaData.contractualEvaluatedOrdersCount === 0 ? (
                    <span className="badge badge-warning">Heuristic 24h Est: {slaData.slaAdherencePercent}%</span>
                  ) : (
                    <span
                      className={`badge ${
                        slaData.breachedCount > 0 ? 'badge-danger' : slaData.atRiskCount > 0 ? 'badge-warning' : 'badge-success'
                      }`}
                    >
                      SLA Adherence: {slaData.contractualSlaAdherencePercent ?? slaData.slaAdherencePercent}%
                    </span>
                  )}
                  {(slaData.missingCompletionEvidenceOrdersCount ?? 0) > 0 && (
                    <span className="badge badge-warning" style={{ fontSize: '11px' }} data-testid="sla-missing-completion-badge">
                      {slaData.missingCompletionEvidenceOrdersCount} missing completion evidence
                    </span>
                  )}
                  {(slaData.heuristicFallbackOrdersCount ?? 0) > 0 && (
                    <span className="badge badge-warning" style={{ fontSize: '11px' }}>
                      {slaData.heuristicFallbackOrdersCount} heuristic (24h)
                    </span>
                  )}
                  {slaData.hasCompleteContractualSlaCohort === false && (slaData.contractualEvaluatedOrdersCount ?? 0) > 0 && (
                    <span className="badge badge-info" style={{ fontSize: '11px' }} data-testid="sla-incomplete-cohort-badge">
                      Incomplete Contractual Cohort
                    </span>
                  )}
                </div>
              )}
            </div>
          </div>

          {loadingSla && <div className="skeleton-line" style={{ width: '65%' }} />}
          {slaError && !loadingSla && (
            <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', gap: '10px', color: 'var(--status-danger-text)' }}>
              <span>{slaError}</span>
              <button type="button" className="btn btn-secondary" onClick={onRetrySla}>
                Retry SLA
              </button>
            </div>
          )}

          {slaData && !loadingSla && !slaError && (
            <>
              <div className="bottlenecks-stages-grid">
                <div className="stage-pill Normal">
                  <span className="stage-name">On Track / Approaching</span>
                  <div className="stage-status-row">
                    <strong>{slaData.onTrackCount + slaData.approachingDeadlineCount}</strong>
                    <span>
                      ({slaData.onTrackCount} track / {slaData.approachingDeadlineCount} approaching)
                    </span>
                  </div>
                </div>
                <div className={`stage-pill ${slaData.atRiskCount > 0 ? 'Warning' : 'Normal'}`}>
                  <span className="stage-name">At Risk (&le; 60m)</span>
                  <div className="stage-status-row">
                    <strong>{slaData.atRiskCount}</strong>
                    <span>active orders</span>
                  </div>
                </div>
                <div className={`stage-pill ${slaData.breachedCount > 0 ? 'Critical' : 'Normal'}`}>
                  <span className="stage-name">SLA Breached</span>
                  <div className="stage-status-row">
                    <strong>{slaData.breachedCount}</strong>
                    <span>past cutoff</span>
                  </div>
                </div>
                <div className="stage-pill Normal">
                  <span className="stage-name">Completed (Window)</span>
                  <div className="stage-status-row">
                    <strong>{slaData.completedWithinSlaCount} in</strong>
                    <span>/ {slaData.completedOutsideSlaCount} late</span>
                  </div>
                </div>
              </div>

              {(slaData.urgentOrders ?? []).length > 0 && (
                <div style={{ marginTop: '12px', overflowX: 'auto' }}>
                  <table className="analytics-table" style={{ width: '100%' }}>
                    <thead>
                      <tr>
                        <th>Order</th>
                        <th>Customer</th>
                        <th>Carrier / Service</th>
                        <th>Status</th>
                        <th>Remaining</th>
                      </tr>
                    </thead>
                    <tbody>
                      {(slaData.urgentOrders ?? []).slice(0, 6).map((ord) => (
                        <tr key={ord.orderId}>
                          <td><strong>{ord.orderNumber}</strong></td>
                          <td>{ord.customerName}</td>
                          <td>{ord.carrierCode || 'Unassigned'} ({String(ord.serviceLevel)})</td>
                          <td>
                            <span className={`badge ${String(ord.slaStatus) === 'Breached' ? 'badge-danger' : 'badge-warning'}`}>
                              {String(ord.slaStatus)}
                            </span>
                            {ord.isHeuristicDeadline && (
                              <span className="badge badge-info" style={{ fontSize: '10px', marginLeft: '4px' }}>
                                Heuristic 24h
                              </span>
                            )}
                          </td>
                          <td>{ord.remainingMinutes} min</td>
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

      {/* Hourly Throughput Pacing */}
      {canViewProductivity && facilityId && (
        <section className="bottlenecks-card" role="region" aria-label="Hourly Throughput Pacing" data-testid="ct-hourly-pacing-panel">
          <div className="bottlenecks-header">
            <h3 className="bottlenecks-title">
              <AppIcon name="BarChart3" size="sm" color="primary" />
              <span>Hourly Throughput Pacing ({facilityTimezone || 'UTC'})</span>
            </h3>
            <span className="badge badge-info" style={{ fontSize: '11px' }}>
              {hourlyPacing.length} active hour bucket(s)
            </span>
          </div>

          {loadingHourly && <div className="skeleton-line" style={{ width: '60%' }} />}
          {hourlyError && !loadingHourly && (
            <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', color: 'var(--status-danger-text)' }}>
              <span>{hourlyError}</span>
              <button type="button" className="btn btn-secondary" onClick={onRetryHourly}>
                Retry Hourly Pacing
              </button>
            </div>
          )}

          {!loadingHourly && !hourlyError && hourlyPacing.length === 0 && (
            <div style={{ fontSize: '13px', color: 'var(--text-muted)' }}>
              No hourly throughput snapshots recorded in the current facility business day window.
            </div>
          )}

          {!loadingHourly && !hourlyError && hourlyPacing.length > 0 && (
            <div style={{ display: 'flex', flexDirection: 'column', gap: '8px' }}>
              {hourlyPacing.some((b) => b.overlapsFractionalTimezoneBoundary) && (
                <div style={{ fontSize: '11.5px', color: 'var(--text-muted)' }} data-testid="ct-hourly-fractional-overlap-note">
                  Note: Initial UTC hour bucket overlaps the fractional-offset facility local-day boundary.
                </div>
              )}
              {hourlyPacing.slice(-8).map((bucket) => {
                const widthPct = maxUnitsInHour > 0 ? Math.max(6, Math.round((bucket.unitsPickedCount / maxUnitsInHour) * 100)) : 6;
                return (
                  <div
                    key={bucket.hourTimestampUtc}
                    style={{
                      display: 'grid',
                      gridTemplateColumns: '76px 1fr auto',
                      alignItems: 'center',
                      gap: '10px',
                      fontSize: '12.5px',
                    }}
                  >
                    <span style={{ fontFamily: 'monospace', fontWeight: 600 }}>
                      {formatFacilityHour(bucket.hourTimestampUtc, facilityTimezone)}
                    </span>
                    <div style={{ background: 'var(--bg-page)', borderRadius: '6px', height: '14px', overflow: 'hidden' }}>
                      <div
                        style={{
                          width: `${widthPct}%`,
                          height: '100%',
                          background: 'var(--accent-primary)',
                          borderRadius: '6px',
                        }}
                      />
                    </div>
                    <span style={{ color: 'var(--text-muted)', whiteSpace: 'nowrap' }}>
                      <strong>{formatNumber(bucket.unitsPickedCount)}</strong> units &bull;{' '}
                      <strong>{bucket.ordersDispatchedCount}</strong> disp &bull;{' '}
                      <span>{bucket.isWorkforceTelemetryRedacted ? 'Restricted' : `${bucket.unitsPerLaborHour} UPH`}</span>
                    </span>
                  </div>
                );
              })}
            </div>
          )}
        </section>
      )}

      {/* Multi-Facility Network Comparison */}
      {canViewMultiFacility && (
        <section className="bottlenecks-card" role="region" aria-label="Multi-Facility Network Comparison" data-testid="ct-multi-facility-panel">
          <div className="bottlenecks-header">
            <h3 className="bottlenecks-title">
              <AppIcon name="Warehouse" size="sm" color="primary" />
              <span>Multi-Facility Network Comparison</span>
            </h3>
            {multiFacility && (
              <span className="badge badge-info" style={{ fontSize: '11px' }}>
                {multiFacility.facilities.length} Active Facility Nodes &bull; Network SDA {multiFacility.networkSameDayDispatchAdherencePercent}%
              </span>
            )}
          </div>

          {loadingMultiFacility && <div className="skeleton-line" style={{ width: '75%' }} />}
          {multiFacilityError && !loadingMultiFacility && (
            <div style={{ display: 'flex', justifyContent: 'space-between', alignItems: 'center', color: 'var(--status-danger-text)' }}>
              <span>{multiFacilityError}</span>
              <button type="button" className="btn btn-secondary" onClick={onRetryMultiFacility}>
                Retry Multi-Facility
              </button>
            </div>
          )}

          {multiFacility && !loadingMultiFacility && !multiFacilityError && (
            <div style={{ overflowX: 'auto' }}>
              <table className="analytics-table" style={{ width: '100%' }}>
                <thead>
                  <tr>
                    <th>Facility</th>
                    <th>Country / Timezone</th>
                    <th>Orders (Rcv / Disp)</th>
                    <th>UPH</th>
                    <th>SDA %</th>
                    <th>Cube Fill %</th>
                    <th>Bottlenecks / SLA Breaches</th>
                  </tr>
                </thead>
                <tbody>
                  {multiFacility.facilities.map((fac) => (
                    <tr key={fac.facilityId}>
                      <td>
                        <strong>{fac.facilityCode}</strong> — {fac.facilityName}
                      </td>
                      <td>
                        {fac.countryCode || '—'} &bull; {fac.facilityTimezone || 'UTC'} ({fac.facilityLocalDate || '—'})
                      </td>
                      <td>
                        {formatNumber(fac.ordersReceivedToday)} / {formatNumber(fac.ordersDispatchedToday)}
                      </td>
                      <td>{fac.unitsPerLaborHour}</td>
                      <td>{fac.sameDayDispatchAdherencePercent}%</td>
                      <td>{fac.volumetricCubeFillPercent}%</td>
                      <td>
                        <span className={`badge ${fac.activeBottlenecksCount > 0 || fac.criticalSlaBreachesCount > 0 ? 'badge-warning' : 'badge-success'}`}>
                          {fac.activeBottlenecksCount} bottlenecks / {fac.criticalSlaBreachesCount} breached
                        </span>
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
