import React, { useEffect, useRef, useState } from 'react';
import {
  AnalyticsKpiCard,
  FreshnessBadge,
  HorizontalBarChart,
  AnalyticsMethodologyNotice,
  AnalyticsLoadingState,
  AnalyticsEmptyState,
  AnalyticsErrorState,
  WorkforceTrendSvg,
} from '../../../components/analytics';
import {
  getFacilityWorkforceSummary,
  getFacilityWorkforceTrends,
  recalculateFacilityWorkforce,
  type FacilityWorkforceSummaryDto,
  type WorkforceDailyTrendPointDto,
  type WorkforceRecalculationResultDto,
} from '../../../services/workforceIntelligenceApi';
import { ApiError } from '../../../services/apiClient';

interface WorkforceOverviewTabProps {
  facilityId: string;
  asOfDate: string;
  startDate: string;
  endDate: string;
  canViewCosts: boolean;
  canManageStandards: boolean;
  refreshTick: number;
  onSelectDepartment?: (department: string) => void;
}

export const WorkforceOverviewTab: React.FC<WorkforceOverviewTabProps> = ({
  facilityId,
  asOfDate,
  startDate,
  endDate,
  canViewCosts,
  canManageStandards,
  refreshTick,
  onSelectDepartment,
}) => {
  const [summary, setSummary] = useState<FacilityWorkforceSummaryDto | null>(null);
  const [trends, setTrends] = useState<WorkforceDailyTrendPointDto[]>([]);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<string | null>(null);
  const [localRetry, setLocalRetry] = useState(0);
  const [recalcBusy, setRecalcBusy] = useState(false);
  const [recalcBanner, setRecalcBanner] = useState<string | null>(null);
  const reqSeq = useRef(0);

  useEffect(() => {
    const controller = new AbortController();
    const seq = ++reqSeq.current;
    setLoading(true);
    setError(null);

    Promise.all([
      getFacilityWorkforceSummary(facilityId, asOfDate, controller.signal),
      getFacilityWorkforceTrends(facilityId, startDate, endDate, controller.signal),
    ])
      .then(([sumRes, trendRes]) => {
        if (controller.signal.aborted || seq !== reqSeq.current) return;
        setSummary(sumRes);
        setTrends(trendRes);
        setLoading(false);
      })
      .catch((err: unknown) => {
        if (controller.signal.aborted || seq !== reqSeq.current) return;
        if (err instanceof DOMException && err.name === 'AbortError') return;
        const msg = err instanceof ApiError ? err.message : 'Unable to load facility workforce summary.';
        setError(msg);
        setLoading(false);
      });

    return () => controller.abort();
  }, [facilityId, asOfDate, startDate, endDate, refreshTick, localRetry]);

  const handleRecalculate = async () => {
    setRecalcBusy(true);
    setRecalcBanner(null);
    try {
      const res: WorkforceRecalculationResultDto = await recalculateFacilityWorkforce(
        facilityId,
        startDate,
        endDate
      );
      setRecalcBanner(
        `[${res.evaluationMode ?? 'HistoricalReconstruction'}] Recalculated ${res.summariesRecalculated} worker-day summaries from ${res.taskLogsProcessed} task logs and ${res.idleIntervalsProcessed} idle intervals (${res.shiftMinutesSource}).`
      );
      setLocalRetry((n) => n + 1);
    } catch (err: unknown) {
      const msg = err instanceof ApiError ? err.message : 'Workforce recalculation failed.';
      setRecalcBanner(`Recalculation failed: ${msg}`);
    } finally {
      setRecalcBusy(false);
    }
  };

  if (loading) {
    return <AnalyticsLoadingState label="Loading facility workforce summary and trends..." />;
  }

  if (error) {
    return (
      <AnalyticsErrorState
        title="Workforce Overview Unavailable"
        message={error}
        onRetry={() => setLocalRetry((n) => n + 1)}
        testId="workforce-overview-error"
      />
    );
  }

  if (!summary) {
    return (
      <AnalyticsEmptyState
        title="No Workforce Summary Available"
        description="No workforce operational summaries were found for the selected facility and date."
      />
    );
  }

  const hasData = summary.activeWorkersCount > 0 || summary.totalTasksCompleted > 0;

  return (
    <div data-testid="workforce-overview-tab" style={{ display: 'flex', flexDirection: 'column', gap: '16px' }}>
      <div style={{ display: 'flex', flexWrap: 'wrap', alignItems: 'center', justifyContent: 'space-between', gap: '12px' }}>
        <div style={{ display: 'flex', flexWrap: 'wrap', alignItems: 'center', gap: '10px' }}>
          <FreshnessBadge
            calculatedAtUtc={summary.lastCalculatedAtUtc}
            isStale={summary.isStale}
            facilityTimezone={summary.facilityTimezone ?? undefined}
            facilityLocalDate={summary.facilityLocalDate ?? undefined}
            countryCode={summary.countryCode ?? undefined}
            testId="workforce-freshness-badge"
          />
          <span className="analytics-context-pill" data-testid="workforce-calendar-pill">
            Calendar: <strong>{summary.calendarStatus ?? 'Not Configured'}</strong>
            {summary.isWorkingDay != null ? ` (${summary.isWorkingDay ? 'Working Day' : 'Non-Working'})` : ''}
          </span>
          <span className="analytics-context-pill" data-testid="workforce-schedule-pill">
            Schedule: <strong>{summary.scheduleBasis ?? summary.shiftMinutesSource ?? 'UnavailableSchedule'}</strong>
            {summary.unscheduledSummaryCount != null && summary.unscheduledSummaryCount > 0
              ? ` (${(summary.scheduleCoveragePercent ?? 0).toFixed(0)}% coverage)`
              : ''}
          </span>
        </div>

        {canManageStandards && (
          <button
            type="button"
            className="btn btn-secondary"
            onClick={handleRecalculate}
            disabled={recalcBusy}
            data-testid="workforce-recalculate-btn"
          >
            {recalcBusy ? 'Recalculating...' : 'Recalculate Period Summaries'}
          </button>
        )}
      </div>

      {recalcBanner && (
        <div className="analytics-notice info" data-testid="workforce-recalc-banner">
          {recalcBanner}
        </div>
      )}

      {!summary.hasAuthoritativeSchedule && (
        <div className="analytics-notice info" data-testid="workforce-no-schedule-notice">
          <strong>Schedule Not Configured:</strong> No active Facility Calendar or Labor Standard shift duration is configured for this facility/date. Utilization percentages are marked unavailable rather than fabricating a 480-minute shift. Task and throughput metrics remain valid.
        </div>
      )}

      {!hasData ? (
        <AnalyticsEmptyState
          title="No Operational Workforce Activity Recorded"
          description={`No worker task executions or daily summaries were recorded for ${summary.dateUtc.slice(0, 10)} (Facility local date: ${summary.facilityLocalDate ?? '—'}).`}
          testId="workforce-overview-empty"
        />
      ) : (
        <>
          <div className="analytics-kpi-grid" data-testid="workforce-overview-kpis">
            <AnalyticsKpiCard
              title="Active Workers"
              value={summary.activeWorkersCount}
              subtitle={`UTC Snapshot: ${summary.dateUtc.slice(0, 10)}`}
              testId="kpi-active-workers"
            />
            <AnalyticsKpiCard
              title="Completed Tasks"
              value={summary.totalTasksCompleted}
              subtitle={`${summary.totalUnitsProcessed.toLocaleString()} units processed`}
              testId="kpi-completed-tasks"
            />
            <AnalyticsKpiCard
              title="Actual vs Standard Hours"
              value={`${summary.totalProductiveHours.toFixed(2)}h`}
              subtitle={`Standard: ${summary.totalStandardHours.toFixed(2)}h`}
              testId="kpi-labor-hours"
            />
            <AnalyticsKpiCard
              title="Blended Efficiency"
              value={`${summary.blendedLaborEfficiencyPercent.toFixed(1)}%`}
              tone={summary.blendedLaborEfficiencyPercent >= 95 ? 'success' : summary.blendedLaborEfficiencyPercent >= 80 ? 'warning' : 'danger'}
              subtitle={`${summary.blendedUnitsPerHour.toFixed(1)} units/hr`}
              testId="kpi-blended-efficiency"
            />
            <AnalyticsKpiCard
              title="Productive Utilization"
              value={summary.isUtilizationAvailable ? `${summary.blendedLaborUtilizationPercent.toFixed(1)}%` : null}
              unavailableLabel="Unavailable (No Schedule)"
              subtitle={summary.isUtilizationAvailable ? `Source: ${summary.shiftMinutesSource}` : 'Configure Facility Calendar or Standard Shift'}
              tone={summary.isUtilizationAvailable ? 'info' : 'default'}
              testId="kpi-blended-utilization"
            />
            <AnalyticsKpiCard
              title="Non-Break Idle Time"
              value={`${summary.totalIdleMinutes.toFixed(1)} min`}
              tone={summary.totalIdleMinutes >= 60 ? 'warning' : 'default'}
              subtitle="Excludes authorized breaks"
              testId="kpi-idle-minutes"
            />
            {canViewCosts && (
              <AnalyticsKpiCard
                title="Authoritative Labor Cost"
                value={
                  summary.isMixedCurrency
                    ? `${summary.currencyPartitions.length} Currencies`
                    : summary.totalLaborCost != null && summary.currencyCode
                      ? `${summary.currencyCode} ${summary.totalLaborCost.toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 })}`
                      : null
                }
                unavailableLabel={summary.wageProvenanceStatus === 'UnavailableUnknownLegacyCurrency' ? 'Unknown Currency' : 'Wage Not Configured'}
                subtitle={
                  summary.averageCostPerUnit != null && summary.currencyCode
                    ? `Avg/Unit: ${summary.currencyCode} ${summary.averageCostPerUnit.toFixed(4)}`
                    : `Status: ${summary.wageProvenanceStatus ?? 'Unavailable'}`
                }
                testId="kpi-overview-labor-cost"
              />
            )}
          </div>

          {summary.bottlenecks.length > 0 && (
            <div className="analytics-panel" data-testid="workforce-bottlenecks-panel">
              <div className="analytics-panel-header">
                <div>
                  <h3>Operational Bottlenecks (Evidence-Backed)</h3>
                  <p className="analytics-panel-subtitle">Detected strictly from persisted task efficiency and non-break idle interval records.</p>
                </div>
              </div>
              <ul style={{ margin: 0, paddingLeft: '18px', display: 'flex', flexDirection: 'column', gap: '6px' }}>
                {summary.bottlenecks.map((b, idx) => (
                  <li key={`${b.department}-${b.category}-${idx}`}>
                    <strong>[{b.severity}] {b.department}:</strong> {b.evidenceSummary}
                  </li>
                ))}
              </ul>
            </div>
          )}

          <div className="analytics-grid-2">
            <HorizontalBarChart
              title="Department Efficiency Comparison"
              subtitle="Standard hours ÷ actual productive hours (100% = engineered standard)"
              items={summary.departmentBreakdowns.map((d) => ({
                id: d.department,
                label: `${d.department} (${d.activeWorkersCount} worker${d.activeWorkersCount === 1 ? '' : 's'})`,
                value: d.efficiencyPercent,
                displayValue: `${d.efficiencyPercent.toFixed(1)}%`,
                percent: Math.min(100, (d.efficiencyPercent / 140) * 100),
                color: d.efficiencyPercent >= 95 ? '#16a34a' : d.efficiencyPercent >= 80 ? '#d97706' : '#dc2626',
                secondaryText: `${d.unitsPerHour.toFixed(1)} UPH • ${d.totalTasksCompleted} tasks • ${d.totalIdleMinutes.toFixed(0)}m idle`,
              }))}
              emptyMessage="No departmental breakdown available."
              testId="workforce-dept-efficiency-chart"
            />

            <WorkforceTrendSvg
              title="Historical Facility Efficiency & Utilization Trend"
              subtitle={`Reporting period ${startDate} to ${endDate} (UTC snapshot keys with facility-local working dates)`}
              points={trends}
              mode="efficiency"
              testId="workforce-overview-trend"
            />
          </div>

          <div className="analytics-panel" data-testid="workforce-dept-table-panel">
            <div className="analytics-panel-header">
              <div>
                <h3>Departmental Workforce Performance</h3>
                <p className="analytics-panel-subtitle">Select a department to inspect worker-level productivity and task execution logs.</p>
              </div>
            </div>
            <div className="analytics-table-wrap" tabIndex={0} role="region" aria-label="Workforce Overview data table">
              <table className="analytics-table">
                <thead>
                  <tr>
                    <th>Department</th>
                    <th>Workers</th>
                    <th>Tasks</th>
                    <th>Units</th>
                    <th>Actual Hrs</th>
                    <th>Std Hrs</th>
                    <th>Efficiency</th>
                    <th>Utilization</th>
                    <th>UPH</th>
                    <th>Idle (min)</th>
                    {canViewCosts && <th>Labor Cost</th>}
                    {onSelectDepartment && <th>Drill-Down</th>}
                  </tr>
                </thead>
                <tbody>
                  {summary.departmentBreakdowns.map((d) => (
                    <tr key={d.department}>
                      <td><strong>{d.department}</strong></td>
                      <td>{d.activeWorkersCount}</td>
                      <td>{d.totalTasksCompleted}</td>
                      <td>{d.totalUnitsProcessed.toLocaleString()}</td>
                      <td>{d.productiveHours.toFixed(2)}</td>
                      <td>{d.standardHours.toFixed(2)}</td>
                      <td>{d.efficiencyPercent.toFixed(1)}%</td>
                      <td>{d.isUtilizationAvailable ? `${d.utilizationPercent.toFixed(1)}%` : 'Unavailable'}</td>
                      <td>{d.unitsPerHour.toFixed(1)}</td>
                      <td>{d.totalIdleMinutes.toFixed(1)}</td>
                      {canViewCosts && (
                        <td>
                          {d.isMixedCurrency
                            ? 'Mixed Currencies'
                            : d.totalLaborCost != null && d.currencyCode
                              ? `${d.currencyCode} ${d.totalLaborCost.toFixed(2)}`
                              : 'Unavailable'}
                        </td>
                      )}
                      {onSelectDepartment && (
                        <td>
                          <button
                            type="button"
                            className="spatial-chip"
                            onClick={() => onSelectDepartment(d.department)}
                          >
                            Inspect Workers
                          </button>
                        </td>
                      )}
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          </div>
        </>
      )}

      <AnalyticsMethodologyNotice
        title="Workforce Overview Methodology & Provenance"
        methodology="Efficiency % = (Standard Labor Hours ÷ Actual Productive Hours) × 100. Utilization % = (Productive Minutes ÷ Net Available Shift Minutes) × 100, evaluated strictly from configured Labor Standard shift durations or active Facility Calendar workdays (overnight & DST-aware). Missing schedules are reported as Unavailable."
        provenance={`Canonical UTC Snapshot Date: ${summary.dateUtc.slice(0, 10)} | Facility Timezone: ${summary.facilityTimezone ?? 'UTC'} | Local Working Date: ${summary.facilityLocalDate ?? '—'} | Calendar: ${summary.calendarStatus ?? 'Not Configured'}`}
      />
    </div>
  );
};
