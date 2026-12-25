import React, { useEffect, useRef, useState } from 'react';
import {
  AnalyticsKpiCard,
  AnalyticsMethodologyNotice,
  AnalyticsLoadingState,
  AnalyticsEmptyState,
  AnalyticsErrorState,
} from '../../../components/analytics';
import {
  getFacilityWorkers,
  getWorkerProductivity,
  getWorkerTaskExecutionLogs,
  type FacilityWorkerRosterItemDto,
  type WorkerProductivityDto,
  type WorkerTaskExecutionLogDto,
} from '../../../services/workforceIntelligenceApi';
import { ApiError } from '../../../services/apiClient';

interface WorkerProductivityTasksTabProps {
  facilityId: string;
  startDate: string;
  endDate: string;
  currentUserId: string;
  isSelfViewOnly: boolean;
  canViewCosts: boolean;
  initialDepartment?: string;
  refreshTick: number;
}

export const WorkerProductivityTasksTab: React.FC<WorkerProductivityTasksTabProps> = ({
  facilityId,
  startDate,
  endDate,
  currentUserId,
  isSelfViewOnly,
  canViewCosts,
  initialDepartment = '',
  refreshTick,
}) => {
  const [departmentFilter, setDepartmentFilter] = useState(initialDepartment);
  const [activityFilter, setActivityFilter] = useState('');
  const [roster, setRoster] = useState<FacilityWorkerRosterItemDto[]>([]);
  const [selectedWorkerId, setSelectedWorkerId] = useState<string>(isSelfViewOnly ? currentUserId : '');
  const [workerDaily, setWorkerDaily] = useState<WorkerProductivityDto[]>([]);
  const [taskLogs, setTaskLogs] = useState<WorkerTaskExecutionLogDto[]>([]);
  const [loadingRoster, setLoadingRoster] = useState(!isSelfViewOnly);
  const [loadingDetail, setLoadingDetail] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [localRetry, setLocalRetry] = useState(0);

  const rosterSeq = useRef(0);
  const detailSeq = useRef(0);

  // Sync department drill-down from Overview tab
  useEffect(() => {
    setDepartmentFilter(initialDepartment);
  }, [initialDepartment]);

  // Load authorized facility worker roster ONLY for WorkforceView managers (NEVER for Self-View-Only Staff)
  useEffect(() => {
    if (isSelfViewOnly) {
      setRoster([]);
      setSelectedWorkerId(currentUserId);
      setLoadingRoster(false);
      return;
    }

    const controller = new AbortController();
    const seq = ++rosterSeq.current;
    setLoadingRoster(true);
    setError(null);

    getFacilityWorkers(facilityId, startDate, endDate, departmentFilter || undefined, controller.signal)
      .then((items) => {
        if (controller.signal.aborted || seq !== rosterSeq.current) return;
        setRoster(items);
        setSelectedWorkerId((prev) => {
          if (prev && items.some((w) => w.workerUserId === prev)) return prev;
          return items[0]?.workerUserId ?? '';
        });
        setLoadingRoster(false);
      })
      .catch((err: unknown) => {
        if (controller.signal.aborted || seq !== rosterSeq.current) return;
        if (err instanceof DOMException && err.name === 'AbortError') return;
        setError(err instanceof ApiError ? err.message : 'Unable to load authorized facility workers.');
        setLoadingRoster(false);
      });

    return () => controller.abort();
  }, [facilityId, startDate, endDate, departmentFilter, isSelfViewOnly, currentUserId, refreshTick, localRetry]);

  // Load worker productivity & task execution logs for the selected authorized worker
  useEffect(() => {
    const targetWorkerId = isSelfViewOnly ? currentUserId : selectedWorkerId;
    if (!targetWorkerId) {
      setWorkerDaily([]);
      setTaskLogs([]);
      setLoadingDetail(false);
      return;
    }

    const controller = new AbortController();
    const seq = ++detailSeq.current;
    setLoadingDetail(true);
    setError(null);

    const endTimestamp = `${endDate}T23:59:59Z`;
    Promise.all([
      getWorkerProductivity(targetWorkerId, startDate, endDate, controller.signal),
      getWorkerTaskExecutionLogs(targetWorkerId, `${startDate}T00:00:00Z`, endTimestamp, controller.signal),
    ])
      .then(([prodRes, logsRes]) => {
        if (controller.signal.aborted || seq !== detailSeq.current) return;
        setWorkerDaily(prodRes);
        setTaskLogs(logsRes);
        setLoadingDetail(false);
      })
      .catch((err: unknown) => {
        if (controller.signal.aborted || seq !== detailSeq.current) return;
        if (err instanceof DOMException && err.name === 'AbortError') return;
        setError(err instanceof ApiError ? err.message : 'Unable to load worker productivity and task logs.');
        setLoadingDetail(false);
      });

    return () => controller.abort();
  }, [selectedWorkerId, currentUserId, isSelfViewOnly, startDate, endDate, refreshTick, localRetry]);

  const filteredLogs = activityFilter
    ? taskLogs.filter((l) => l.activityType.toLowerCase() === activityFilter.toLowerCase())
    : taskLogs;

  const totalTasks = workerDaily.reduce((acc, r) => acc + r.tasksCompleted, 0);
  const totalUnits = workerDaily.reduce((acc, r) => acc + r.unitsCompleted, 0);
  const totalActualHrs = workerDaily.reduce((acc, r) => acc + r.actualLaborHours, 0);
  const totalStdHrs = workerDaily.reduce((acc, r) => acc + r.standardLaborHours, 0);
  const avgEfficiency = totalActualHrs > 0 ? (totalStdHrs / totalActualHrs) * 100 : 0;
  const avgUph = totalActualHrs > 0 ? totalUnits / totalActualHrs : 0;
  const avgTph = totalActualHrs > 0 ? totalTasks / totalActualHrs : 0;
  const totalVarianceSecs = filteredLogs.reduce((acc, l) => acc + l.varianceSeconds, 0);

  const uniqueActivities = Array.from(new Set(taskLogs.map((l) => l.activityType))).sort();
  const uniqueDepts = Array.from(new Set(roster.map((w) => w.department))).sort();

  if (loadingRoster) {
    return <AnalyticsLoadingState label="Loading authorized workforce roster..." />;
  }

  if (error) {
    return (
      <AnalyticsErrorState
        title="Worker Productivity Unavailable"
        message={error}
        onRetry={() => setLocalRetry((n) => n + 1)}
        testId="workforce-productivity-error"
      />
    );
  }

  return (
    <div data-testid="workforce-productivity-tab" style={{ display: 'flex', flexDirection: 'column', gap: '16px' }}>
      {isSelfViewOnly ? (
        <div className="analytics-notice info" data-testid="workforce-self-view-banner">
          <strong>Personal Workforce View (Self-Scoped):</strong> You are viewing your own authorized productivity and task execution records. Facility summaries, other workers&apos; records, and wage/cost figures are restricted.
        </div>
      ) : (
        <div className="analytics-panel" data-testid="workforce-worker-roster-panel">
          <div className="analytics-panel-header">
            <div>
              <h3>Authorized Facility Workers</h3>
              <p className="analytics-panel-subtitle">SQL-filtered to active facility scope. Select a worker to drill into task execution history.</p>
            </div>
            <div style={{ display: 'flex', gap: '8px', flexWrap: 'wrap' }}>
              <label className="analytics-filter-field" style={{ flexDirection: 'row', alignItems: 'center', gap: '6px' }}>
                <span>Department</span>
                <select
                  aria-label="Filter workers by department"
                  value={departmentFilter}
                  onChange={(e) => setDepartmentFilter(e.target.value)}
                  data-testid="workforce-dept-filter"
                >
                  <option value="">All Departments</option>
                  {uniqueDepts.map((dept) => (
                    <option key={dept} value={dept}>{dept}</option>
                  ))}
                </select>
              </label>
              <label className="analytics-filter-field" style={{ flexDirection: 'row', alignItems: 'center', gap: '6px' }}>
                <span>Worker</span>
                <select
                  aria-label="Select authorized worker"
                  value={selectedWorkerId}
                  onChange={(e) => setSelectedWorkerId(e.target.value)}
                  data-testid="workforce-worker-selector"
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
          </div>

          {roster.length === 0 ? (
            <AnalyticsEmptyState
              title="No Worker Activity in Period"
              description={`No worker productivity summaries found for this facility between ${startDate} and ${endDate}.`}
              testId="workforce-roster-empty"
            />
          ) : (
            <div className="analytics-table-wrap" tabIndex={0} role="region" aria-label="Worker Productivity Tasks data table">
              <table className="analytics-table">
                <thead>
                  <tr>
                    <th>Worker</th>
                    <th>Department</th>
                    <th>Tasks</th>
                    <th>Units</th>
                    <th>Actual Hrs</th>
                    <th>Std Hrs</th>
                    <th>Efficiency</th>
                    <th>UPH</th>
                    <th>TPH</th>
                    <th>Tier</th>
                    {canViewCosts && <th>Labor Cost</th>}
                    <th>Action</th>
                  </tr>
                </thead>
                <tbody>
                  {roster.map((w) => (
                    <tr
                      key={w.workerUserId}
                      style={w.workerUserId === selectedWorkerId ? { background: 'var(--bg-subtle, #f1f5f9)' } : undefined}
                    >
                      <td><strong>{w.workerName}</strong></td>
                      <td>{w.department}</td>
                      <td>{w.tasksCompleted}</td>
                      <td>{w.unitsCompleted.toLocaleString()}</td>
                      <td>{w.actualLaborHours.toFixed(2)}</td>
                      <td>{w.standardLaborHours.toFixed(2)}</td>
                      <td>{w.efficiencyPercent.toFixed(1)}%</td>
                      <td>{w.unitsPerHour.toFixed(1)}</td>
                      <td>{w.tasksPerHour.toFixed(2)}</td>
                      <td>{w.performanceTier}</td>
                      {canViewCosts && (
                        <td>
                          {w.totalLaborCost != null && w.currencyCode
                            ? `${w.currencyCode} ${w.totalLaborCost.toFixed(2)}`
                            : 'Unavailable'}
                        </td>
                      )}
                      <td>
                        <button
                          type="button"
                          className="spatial-chip"
                          onClick={() => setSelectedWorkerId(w.workerUserId)}
                          data-testid={`inspect-worker-${w.workerUserId}`}
                        >
                          {w.workerUserId === selectedWorkerId ? 'Selected' : 'Drill-Down'}
                        </button>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </div>
      )}

      {loadingDetail ? (
        <AnalyticsLoadingState label="Loading worker productivity and task execution logs..." />
      ) : workerDaily.length === 0 && taskLogs.length === 0 ? (
        <AnalyticsEmptyState
          title="No Worker Records Found"
          description="No productivity summaries or task execution logs were found for this worker in the selected date range."
          testId="workforce-worker-detail-empty"
        />
      ) : (
        <>
          <div className="analytics-kpi-grid" data-testid="workforce-worker-kpis">
            <AnalyticsKpiCard
              title="Worker Efficiency"
              value={`${avgEfficiency.toFixed(1)}%`}
              tone={avgEfficiency >= 95 ? 'success' : avgEfficiency >= 80 ? 'warning' : 'danger'}
              subtitle={`Actual ${totalActualHrs.toFixed(2)}h vs Std ${totalStdHrs.toFixed(2)}h`}
              testId="kpi-worker-efficiency"
            />
            <AnalyticsKpiCard
              title="Units Per Hour (UPH)"
              value={avgUph.toFixed(1)}
              subtitle={`${totalUnits.toLocaleString()} total units`}
              testId="kpi-worker-uph"
            />
            <AnalyticsKpiCard
              title="Tasks Per Hour (TPH)"
              value={avgTph.toFixed(2)}
              subtitle={`${totalTasks} completed tasks`}
              testId="kpi-worker-tph"
            />
            <AnalyticsKpiCard
              title="Cumulative Time Variance"
              value={`${totalVarianceSecs >= 0 ? '+' : ''}${totalVarianceSecs.toFixed(0)}s`}
              tone={totalVarianceSecs <= 0 ? 'success' : 'warning'}
              subtitle={totalVarianceSecs <= 0 ? 'Ahead of engineered standard' : 'Behind engineered standard'}
              testId="kpi-worker-variance"
            />
          </div>

          <div className="analytics-panel" data-testid="workforce-task-logs-panel">
            <div className="analytics-panel-header">
              <div>
                <h3>Task Execution History &amp; Actual vs. Standard Variance</h3>
                <p className="analytics-panel-subtitle">
                  Negative variance indicates faster-than-standard execution. Standard provenance reflects event-time engineered profile version.
                </p>
              </div>
              <label className="analytics-filter-field" style={{ flexDirection: 'row', alignItems: 'center', gap: '6px' }}>
                <span>Activity</span>
                <select
                  aria-label="Filter task logs by activity type"
                  value={activityFilter}
                  onChange={(e) => setActivityFilter(e.target.value)}
                  data-testid="workforce-activity-filter"
                >
                  <option value="">All Activities</option>
                  {uniqueActivities.map((act) => (
                    <option key={act} value={act}>{act}</option>
                  ))}
                </select>
              </label>
            </div>

            {filteredLogs.length === 0 ? (
              <p className="analytics-panel-subtitle">No task execution logs match the active filter.</p>
            ) : (
              <div className="analytics-table-wrap" tabIndex={0} role="region" aria-label="Worker Productivity Tasks data table 2">
                <table className="analytics-table">
                  <thead>
                    <tr>
                      <th>Completed (UTC)</th>
                      <th>Local Date</th>
                      <th>Activity</th>
                      <th>Department</th>
                      <th>Volume</th>
                      <th>Actual (s)</th>
                      <th>Standard (s)</th>
                      <th>Variance (s)</th>
                      <th>Efficiency</th>
                      <th>Standard Provenance</th>
                      {canViewCosts && !isSelfViewOnly && <th>Event Wage / Cost</th>}
                    </tr>
                  </thead>
                  <tbody>
                    {filteredLogs.map((l) => (
                      <tr key={l.id}>
                        <td>{l.completedAtUtc.replace('T', ' ').slice(0, 19)}</td>
                        <td>{l.facilityLocalDate ?? '—'}</td>
                        <td><strong>{l.activityType}</strong></td>
                        <td>{l.department}</td>
                        <td>{l.unitsProcessed}u / {l.linesProcessed}l / {l.cartonsProcessed}c</td>
                        <td>{l.actualDurationSeconds.toFixed(1)}</td>
                        <td>{l.standardDurationSeconds.toFixed(1)}</td>
                        <td style={{ color: l.varianceSeconds <= 0 ? '#16a34a' : '#dc2626', fontWeight: 600 }}>
                          {l.varianceSeconds >= 0 ? '+' : ''}{l.varianceSeconds.toFixed(1)}
                        </td>
                        <td>{l.efficiencyPercent.toFixed(1)}%</td>
                        <td>
                          {l.standardEvaluationSource === 'ConfiguredLaborStandard'
                            ? `Profile v${l.standardProfileVersion}`
                            : l.standardEvaluationSource ?? 'Fallback'}
                        </td>
                        {canViewCosts && !isSelfViewOnly && (
                          <td>
                            {l.calculatedLaborCost != null && l.currencyCode
                              ? `${l.currencyCode} ${l.calculatedLaborCost.toFixed(2)} (${l.hourlyWageRate?.toFixed(2)}/hr)`
                              : 'Unavailable'}
                          </td>
                        )}
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </div>
        </>
      )}

      <AnalyticsMethodologyNotice
        title="Worker Productivity & Standard Evaluation Methodology"
        methodology="Task durations are clipped against high-water marks to prevent overlapping double-counting. Variance = ActualSeconds − StandardSeconds. Historical task logs retain their event-time StandardProfileId and StandardProfileVersion even if standards are later revised."
        provenance="Enforced via DB-authoritative SQL facility filtering and independent WorkforceSelfView / WorkforceView / WorkforceCostView permissions."
      />
    </div>
  );
};
