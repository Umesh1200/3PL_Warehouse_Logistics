import React, { useEffect, useRef, useState } from 'react';
import {
  AnalyticsKpiCard,
  HorizontalBarChart,
  AnalyticsMethodologyNotice,
  AnalyticsLoadingState,
  AnalyticsEmptyState,
  AnalyticsErrorState,
  WorkforceTimeBreakdownSvg,
  WorkforceTrendSvg,
} from '../../../components/analytics';
import {
  getFacilityWorkforceSummary,
  getFacilityWorkers,
  getFacilityWorkforceTrends,
  getWorkerProductivity,
  getWorkerIdleIntervals,
  type FacilityWorkforceSummaryDto,
  type FacilityWorkerRosterItemDto,
  type WorkforceDailyTrendPointDto,
  type WorkerProductivityDto,
  type WorkerIdleIntervalDto,
} from '../../../services/workforceIntelligenceApi';
import { ApiError } from '../../../services/apiClient';

interface UtilizationIdleAnalysisTabProps {
  facilityId: string;
  asOfDate: string;
  startDate: string;
  endDate: string;
  currentUserId: string;
  isSelfViewOnly: boolean;
  refreshTick: number;
}

export const UtilizationIdleAnalysisTab: React.FC<UtilizationIdleAnalysisTabProps> = ({
  facilityId,
  asOfDate,
  startDate,
  endDate,
  currentUserId,
  isSelfViewOnly,
  refreshTick,
}) => {
  const [summary, setSummary] = useState<FacilityWorkforceSummaryDto | null>(null);
  const [roster, setRoster] = useState<FacilityWorkerRosterItemDto[]>([]);
  const [trends, setTrends] = useState<WorkforceDailyTrendPointDto[]>([]);
  const [selectedWorkerId, setSelectedWorkerId] = useState<string>(isSelfViewOnly ? currentUserId : '');
  const [workerDaily, setWorkerDaily] = useState<WorkerProductivityDto[]>([]);
  const [idleIntervals, setIdleIntervals] = useState<WorkerIdleIntervalDto[]>([]);
  const [loading, setLoading] = useState(true);
  const [loadingWorker, setLoadingWorker] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [localRetry, setLocalRetry] = useState(0);

  const mainSeq = useRef(0);
  const workerSeq = useRef(0);

  useEffect(() => {
    if (isSelfViewOnly) {
      setSummary(null);
      setRoster([]);
      setTrends([]);
      setSelectedWorkerId(currentUserId);
      setLoading(false);
      return;
    }

    const controller = new AbortController();
    const seq = ++mainSeq.current;
    setLoading(true);
    setError(null);

    Promise.all([
      getFacilityWorkforceSummary(facilityId, asOfDate, controller.signal),
      getFacilityWorkers(facilityId, startDate, endDate, undefined, controller.signal),
      getFacilityWorkforceTrends(facilityId, startDate, endDate, controller.signal),
    ])
      .then(([sumRes, rosterRes, trendRes]) => {
        if (controller.signal.aborted || seq !== mainSeq.current) return;
        setSummary(sumRes);
        setRoster(rosterRes);
        setTrends(trendRes);
        setSelectedWorkerId((prev) => {
          if (prev && rosterRes.some((w) => w.workerUserId === prev)) return prev;
          return rosterRes[0]?.workerUserId ?? '';
        });
        setLoading(false);
      })
      .catch((err: unknown) => {
        if (controller.signal.aborted || seq !== mainSeq.current) return;
        if (err instanceof DOMException && err.name === 'AbortError') return;
        setError(err instanceof ApiError ? err.message : 'Unable to load utilization and idle analysis.');
        setLoading(false);
      });

    return () => controller.abort();
  }, [facilityId, asOfDate, startDate, endDate, isSelfViewOnly, currentUserId, refreshTick, localRetry]);

  useEffect(() => {
    const targetWorkerId = isSelfViewOnly ? currentUserId : selectedWorkerId;
    if (!targetWorkerId) {
      setWorkerDaily([]);
      setIdleIntervals([]);
      setLoadingWorker(false);
      return;
    }

    const controller = new AbortController();
    const seq = ++workerSeq.current;
    setLoadingWorker(true);
    setError(null);

    Promise.all([
      getWorkerProductivity(targetWorkerId, startDate, endDate, controller.signal),
      getWorkerIdleIntervals(targetWorkerId, `${startDate}T00:00:00Z`, `${endDate}T23:59:59Z`, controller.signal),
    ])
      .then(([dailyRes, idleRes]) => {
        if (controller.signal.aborted || seq !== workerSeq.current) return;
        setWorkerDaily(dailyRes);
        setIdleIntervals(idleRes);
        setLoadingWorker(false);
      })
      .catch((err: unknown) => {
        if (controller.signal.aborted || seq !== workerSeq.current) return;
        if (err instanceof DOMException && err.name === 'AbortError') return;
        setError(err instanceof ApiError ? err.message : 'Unable to load worker idle intervals.');
        setLoadingWorker(false);
      });

    return () => controller.abort();
  }, [selectedWorkerId, currentUserId, isSelfViewOnly, startDate, endDate, refreshTick, localRetry]);

  if (loading) {
    return <AnalyticsLoadingState label="Loading utilization, shift schedule, and idle interval analysis..." />;
  }

  if (error) {
    return (
      <AnalyticsErrorState
        title="Utilization & Idle Analysis Unavailable"
        message={error}
        onRetry={() => setLocalRetry((n) => n + 1)}
        testId="workforce-utilization-error"
      />
    );
  }

  const latestDay = workerDaily.length > 0 ? workerDaily[workerDaily.length - 1] : null;
  const totalShift = latestDay?.totalShiftMinutes ?? 0;
  const totalProd = latestDay?.productiveWorkMinutes ?? 0;
  const totalBreak = latestDay
    ? Math.max(latestDay.scheduledBreakMinutes, latestDay.observedBreakMinutes ?? 0)
    : 0;
  const totalIdle = latestDay?.idleMinutes ?? 0;
  const hasSchedule = latestDay?.hasAuthoritativeSchedule ?? summary?.hasAuthoritativeSchedule ?? false;

  return (
    <div data-testid="workforce-utilization-tab" style={{ display: 'flex', flexDirection: 'column', gap: '16px' }}>
      {!isSelfViewOnly && (
        <div style={{ display: 'flex', flexWrap: 'wrap', alignItems: 'center', justifyContent: 'space-between', gap: '12px' }}>
          <div style={{ display: 'flex', flexWrap: 'wrap', gap: '8px' }}>
            <span className="analytics-context-pill">
              Timezone: <strong>{summary?.facilityTimezone ?? 'UTC'}</strong>
            </span>
            <span className="analytics-context-pill">
              Calendar: <strong>{summary?.calendarStatus ?? 'Not Configured'}</strong>
            </span>
            <span className="analytics-context-pill">
              Shift Source: <strong>{summary?.shiftMinutesSource ?? 'UnavailableSchedule'}</strong>
            </span>
          </div>
          <label className="analytics-filter-field" style={{ flexDirection: 'row', alignItems: 'center', gap: '6px' }}>
            <span>Inspect Worker</span>
            <select
              aria-label="Select worker for time and idle breakdown"
              value={selectedWorkerId}
              onChange={(e) => setSelectedWorkerId(e.target.value)}
              data-testid="utilization-worker-selector"
            >
              {roster.length === 0 && <option value="">No workers in range</option>}
              {roster.map((w) => (
                <option key={w.workerUserId} value={w.workerUserId}>
                  {w.workerName} ({w.department})
                </option>
              ))}
            </select>
          </label>
        </div>
      )}

      {!hasSchedule && (
        <div className="analytics-notice info" data-testid="utilization-missing-schedule-banner">
          <strong>Incomplete Schedule Provenance:</strong> No authoritative Facility Calendar or Labor Standard shift duration is configured. Utilization denominators are marked unavailable — missing tracking time is never classified as idle or underperformance.
        </div>
      )}

      {loadingWorker ? (
        <AnalyticsLoadingState label="Loading worker time breakdown and idle intervals..." />
      ) : latestDay ? (
        <>
          <div className="analytics-kpi-grid" data-testid="utilization-worker-kpis">
            <AnalyticsKpiCard
              title="Scheduled Shift"
              value={latestDay.hasAuthoritativeSchedule ? `${totalShift.toFixed(0)} min` : null}
              unavailableLabel="Schedule Unavailable"
              subtitle={`Source: ${latestDay.shiftMinutesSource ?? 'Unavailable'}`}
              testId="kpi-util-shift"
            />
            <AnalyticsKpiCard
              title="Productive Time"
              value={`${totalProd.toFixed(1)} min`}
              subtitle={`Utilization: ${latestDay.isUtilizationAvailable ? `${latestDay.laborUtilizationPercent.toFixed(1)}%` : 'Unavailable'}`}
              testId="kpi-util-productive"
            />
            <AnalyticsKpiCard
              title="Authorized Break"
              value={`${totalBreak.toFixed(1)} min`}
              subtitle={latestDay.observedBreakMinutes != null ? `Observed breaks: ${latestDay.observedBreakMinutes.toFixed(1)} min` : 'Configured schedule break'}
              testId="kpi-util-break"
            />
            <AnalyticsKpiCard
              title="Non-Break Idle"
              value={`${totalIdle.toFixed(1)} min`}
              tone={totalIdle >= 45 ? 'warning' : 'default'}
              subtitle="Recorded non-break idle intervals"
              testId="kpi-util-idle"
            />
            <AnalyticsKpiCard
              title="Unobserved / Missing"
              value={latestDay.unobservedMinutes != null ? `${latestDay.unobservedMinutes.toFixed(1)} min` : null}
              unavailableLabel="Requires Schedule"
              subtitle="Not classified as idle waste"
              testId="kpi-util-unobserved"
            />
            <AnalyticsKpiCard
              title="Overtime"
              value={latestDay.overtimeMinutes != null ? `${latestDay.overtimeMinutes.toFixed(1)} min` : null}
              unavailableLabel="Requires Schedule"
              subtitle="Productive time above net shift"
              testId="kpi-util-overtime"
            />
          </div>

          <WorkforceTimeBreakdownSvg
            title={`Worker Time Breakdown — ${latestDay.workerName} (${latestDay.facilityLocalDate ?? latestDay.dateUtc.slice(0, 10)})`}
            hasAuthoritativeSchedule={latestDay.hasAuthoritativeSchedule}
            shiftMinutesSource={latestDay.shiftMinutesSource}
            totalShiftMinutes={totalShift}
            productiveMinutes={totalProd}
            authorizedBreakMinutes={totalBreak}
            idleMinutes={totalIdle}
            unobservedMinutes={latestDay.unobservedMinutes}
            overtimeMinutes={latestDay.overtimeMinutes}
            testId="worker-time-breakdown-chart"
          />
        </>
      ) : (
        <AnalyticsEmptyState
          title="No Worker Time Breakdown Available"
          description="No daily worker time records exist for the selected worker and period."
          testId="utilization-empty"
        />
      )}

      {!isSelfViewOnly && summary && summary.departmentBreakdowns.length > 0 && (
        <div className="analytics-grid-2">
          <HorizontalBarChart
            title="Department Utilization Comparison"
            subtitle="Departments without an authoritative schedule display Unavailable rather than 0%"
            items={summary.departmentBreakdowns.map((d) => ({
              id: d.department,
              label: d.department,
              value: d.isUtilizationAvailable ? d.utilizationPercent : 0,
              displayValue: d.isUtilizationAvailable ? `${d.utilizationPercent.toFixed(1)}%` : 'Unavailable',
              percent: d.isUtilizationAvailable ? Math.min(100, d.utilizationPercent) : 0,
              color: d.isUtilizationAvailable ? '#0f766e' : '#94a3b8',
              secondaryText: `${d.productiveHours.toFixed(2)}h productive • ${d.totalIdleMinutes.toFixed(0)}m idle`,
            }))}
            testId="utilization-dept-chart"
          />

          <WorkforceTrendSvg
            title="Historical Utilization Trend"
            subtitle="Daily facility utilization across configured working days"
            points={trends}
            mode="utilization"
            testId="utilization-trend-chart"
          />
        </div>
      )}

      <div className="analytics-panel" data-testid="workforce-idle-intervals-panel">
        <div className="analytics-panel-header">
          <div>
            <h3>Idle &amp; Break Interval Inspection</h3>
            <p className="analytics-panel-subtitle">
              Authorized ScheduledBreak intervals are separated from operational idle time (e.g., WaitingForReplenishment, EquipmentDowntime).
            </p>
          </div>
        </div>
        {idleIntervals.length === 0 ? (
          <p className="analytics-panel-subtitle">No idle or break intervals recorded for this worker in the selected window.</p>
        ) : (
          <div className="analytics-table-wrap" tabIndex={0} role="region" aria-label="Utilization Idle Analysis data table">
            <table className="analytics-table">
              <thead>
                <tr>
                  <th>Started (UTC)</th>
                  <th>Ended (UTC)</th>
                  <th>Department</th>
                  <th>Reason</th>
                  <th>Duration (min)</th>
                  <th>Approved</th>
                  <th>Notes</th>
                </tr>
              </thead>
              <tbody>
                {idleIntervals.map((i) => (
                  <tr key={i.id}>
                    <td>{i.startedAtUtc.replace('T', ' ').slice(0, 19)}</td>
                    <td>{i.endedAtUtc.replace('T', ' ').slice(0, 19)}</td>
                    <td>{i.department}</td>
                    <td><strong>{i.reasonCode}</strong></td>
                    <td>{i.durationMinutes.toFixed(1)}</td>
                    <td>{i.supervisorApproved ? 'Yes' : 'No'}</td>
                    <td>{i.notes ?? '—'}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </div>

      <AnalyticsMethodologyNotice
        title="Utilization & Calendar Provenance"
        methodology="Shift durations are resolved from active effective-dated LaborStandardProfile overrides or FacilityCalendar workday boundaries (accounting for overnight shifts, Nepal UTC+05:45, Saturday-only rest days, holidays, and DST transitions). Unobserved time between shift boundaries and logged tasks is explicitly separated from recorded idle time."
        provenance="No hardcoded 480-minute shift or 30-minute break fallback is applied."
      />
    </div>
  );
};
