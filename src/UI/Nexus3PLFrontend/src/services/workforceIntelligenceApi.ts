import { apiClient } from './apiClient';

export interface WorkforceCurrencyCostPartitionDto {
  currencyCode: string;
  directProductiveCost: number;
  idleTimeCost: number;
  totalLaborCost: number;
  authoritativeIdleTimeCost?: number | null;
  estimatedIdleTimeCost?: number | null;
  authoritativeTotalLaborCost?: number | null;
  estimatedTotalLaborCost?: number | null;
  standardLaborCost: number | null;
  costVariance: number | null;
  configuredStandardWageCost?: number | null;
  standardWageRateVariance?: number | null;
  averageCostPerTask: number | null;
  averageCostPerUnit: number | null;
  averageCostPerPickUnit: number | null;
  averageCostPerPackCarton: number | null;
  averageCostPerPutawayPallet: number | null;
  costedTaskCount: number;
  unitsProcessed: number;
}

export interface WorkforceDepartmentCostDto {
  department: string;
  currencyCode: string | null;
  isMixedCurrency: boolean;
  directProductiveCost: number | null;
  idleTimeCost: number | null;
  totalLaborCost: number | null;
  estimatedIdleTimeCost?: number | null;
  estimatedTotalLaborCost?: number | null;
  standardLaborCost: number | null;
  costVariance: number | null;
  costedTaskCount: number;
  missingWageTaskCount: number;
}

export interface WorkforceBottleneckDto {
  category: string;
  department: string;
  severity: string;
  evidenceSummary: string;
  metricValue: number;
}

export interface DepartmentWorkforceDto {
  department: string;
  activeWorkersCount: number;
  productiveHours: number;
  standardHours: number;
  efficiencyPercent: number;
  utilizationPercent: number;
  isUtilizationAvailable: boolean;
  unitsPerHour: number;
  linesPerHour: number;
  cartonsPerHour: number;
  totalIdleMinutes: number;
  totalTasksCompleted: number;
  totalUnitsProcessed: number;
  totalLaborCost: number | null;
  currencyCode: string | null;
  wageProvenanceStatus: string | null;
  isMixedCurrency: boolean;
}

export interface FacilityWorkforceSummaryDto {
  facilityId: string;
  dateUtc: string;
  facilityTimezone: string | null;
  facilityLocalDate: string | null;
  countryCode: string | null;
  isWorkingDay: boolean | null;
  calendarStatus: string | null;
  shiftMinutesSource: string | null;
  scheduleBasis?: string | null;
  hasAuthoritativeSchedule: boolean;
  isUtilizationAvailable: boolean;
  scheduleCoveragePercent?: number;
  unscheduledSummaryCount?: number;
  lastCalculatedAtUtc: string | null;
  isStale: boolean;
  activeWorkersCount: number;
  totalProductiveHours: number;
  totalStandardHours: number;
  totalIdleMinutes: number;
  totalTasksCompleted: number;
  totalUnitsProcessed: number;
  totalLinesProcessed: number;
  totalCartonsProcessed: number;
  blendedLaborEfficiencyPercent: number;
  blendedLaborUtilizationPercent: number;
  blendedUnitsPerHour: number;
  blendedLinesPerHour: number;
  blendedCartonsPerHour: number;
  totalLaborCost: number | null;
  averageCostPerUnit: number | null;
  currencyCode: string | null;
  wageProvenanceStatus: string | null;
  isMixedCurrency: boolean;
  currencyPartitions: WorkforceCurrencyCostPartitionDto[];
  bottlenecks: WorkforceBottleneckDto[];
  departmentBreakdowns: DepartmentWorkforceDto[];
}

export interface WorkerProductivityDto {
  workerUserId: string;
  workerName: string;
  facilityId: string;
  department: string;
  dateUtc: string;
  timeGrain: string;
  totalShiftMinutes: number;
  productiveWorkMinutes: number;
  idleMinutes: number;
  scheduledBreakMinutes: number;
  tasksCompleted: number;
  unitsCompleted: number;
  linesCompleted: number;
  cartonsCompleted: number;
  palletsCompleted: number;
  actualLaborHours: number;
  standardLaborHours: number;
  laborEfficiencyPercent: number;
  laborUtilizationPercent: number;
  unitsPerHour: number;
  linesPerHour: number;
  cartonsPerHour: number;
  tasksPerHour: number;
  performanceTier: string;
  hourlyWageRate: number | null;
  totalLaborCost: number | null;
  laborCostPerUnit: number | null;
  laborCostPerTask: number | null;
  currencyCode: string | null;
  wageProvenanceStatus: string | null;
  hasAuthoritativeSchedule: boolean;
  isUtilizationAvailable: boolean;
  shiftMinutesSource: string | null;
  facilityLocalDate: string | null;
  facilityTimezone: string | null;
  isWorkingDay: boolean | null;
  calendarStatus: string | null;
  observedBreakMinutes: number | null;
  overtimeMinutes: number | null;
  unobservedMinutes: number | null;
  lastCalculatedAtUtc: string | null;
  scheduleBasis?: string | null;
  evaluationMode?: string | null;
  hasAuthoritativeBreakConfig?: boolean | null;
  isOvernightShift?: boolean | null;
}

export interface WorkerTaskExecutionLogDto {
  id: string;
  taskId: string;
  activityType: string;
  workerUserId: string;
  facilityId: string;
  zoneId: string | null;
  department: string;
  unitsProcessed: number;
  linesProcessed: number;
  cartonsProcessed: number;
  palletsProcessed: number;
  travelDistanceMeters: number;
  startedAtUtc: string;
  completedAtUtc: string;
  actualDurationSeconds: number;
  standardDurationSeconds: number;
  standardProfileId: string | null;
  standardProfileVersion: number;
  varianceSeconds: number;
  efficiencyPercent: number;
  complexity: string;
  equipment: string;
  hourlyWageRate: number | null;
  calculatedLaborCost: number | null;
  currencyCode: string | null;
  wageProvenanceStatus: string | null;
  standardEvaluationSource: string | null;
  facilityLocalDate: string | null;
}

export interface WorkerIdleIntervalDto {
  id: string;
  workerUserId: string;
  facilityId: string;
  department: string;
  startedAtUtc: string;
  endedAtUtc: string;
  durationMinutes: number;
  durationSeconds: number;
  reasonCode: string;
  supervisorApproved: boolean;
  notes: string | null;
}

export interface LaborStandardProfileDto {
  id: string;
  facilityId: string | null;
  zoneId: string | null;
  zoneType: string | null;
  activityType: string;
  department: string;
  baseSetupSeconds: number;
  secondsPerUnit: number;
  secondsPerLine: number;
  secondsPerCarton: number;
  secondsPerPallet: number;
  secondsPerTravelMeter: number;
  equipmentFactor: number;
  complexityMultiplier: number;
  version: number;
  effectiveFromUtc: string;
  effectiveToUtc: string | null;
  isActive: boolean;
  defaultShiftMinutes: number | null;
  defaultScheduledBreakMinutes: number | null;
  currencyCode: string | null;
  standardHourlyWageRate: number | null;
  economicCostBasis: string | null;
}

export interface LaborCostAnalysisDto {
  facilityId: string;
  reportingPeriodStartUtc: string;
  reportingPeriodEndUtc: string;
  facilityTimezone: string | null;
  reportingCurrencyCode: string | null;
  currencyCode: string | null;
  valuationStatus: string;
  isMonetaryDataAvailable: boolean;
  isMixedCurrency: boolean;
  totalTasksEvaluated: number;
  costedTaskCount: number;
  missingWageTaskCount: number;
  unknownCurrencyTaskCount: number;
  valuationCoveragePercent: number;
  excludedScheduledBreakMinutes: number;
  unpricedIdleMinutes?: number;
  unpricedIdleIntervalCount?: number;
  estimatedIdleMinutes?: number;
  estimatedIdleIntervalCount?: number;
  ambiguousIdleMinutes?: number;
  ambiguousIdleIntervalCount?: number;
  idleCostAllocationMethod?: string;
  idleCostEstimationContract?: string | null;
  totalLaborCost: number;
  directProductiveCost: number;
  idleTimeCost: number;
  authoritativeTotalLaborCost: number | null;
  authoritativeDirectProductiveCost: number | null;
  authoritativeIdleTimeCost: number | null;
  estimatedIdleTimeCost?: number | null;
  estimatedTotalLaborCost?: number | null;
  standardLaborCost: number | null;
  costVariance: number | null;
  configuredStandardWageCost?: number | null;
  standardWageRateVariance?: number | null;
  averageCostPerTask: number | null;
  averageCostPerUnit: number | null;
  convertedTotalLaborCost: number | null;
  fxRateSource?: string | null;
  appliedFxRate?: number | null;
  fxRateEffectiveDateUtc?: string | null;
  fxRateProvenance: string | null;
  averageCostPerPickUnit: number;
  averageCostPerPackCarton: number;
  averageCostPerPutawayPallet: number;
  currencyPartitions: WorkforceCurrencyCostPartitionDto[];
  departmentCosts: WorkforceDepartmentCostDto[];
}

export interface FacilityWorkerRosterItemDto {
  workerUserId: string;
  workerName: string;
  facilityId: string;
  department: string;
  daysActive: number;
  tasksCompleted: number;
  unitsCompleted: number;
  actualLaborHours: number;
  standardLaborHours: number;
  efficiencyPercent: number;
  utilizationPercent: number;
  isUtilizationAvailable: boolean;
  unitsPerHour: number;
  tasksPerHour: number;
  idleMinutes: number;
  performanceTier: string;
  totalLaborCost: number | null;
  currencyCode: string | null;
  wageProvenanceStatus: string | null;
  lastCalculatedAtUtc: string | null;
}

export interface WorkforceDailyTrendPointDto {
  dateUtc: string;
  facilityLocalDate: string | null;
  activeWorkersCount: number;
  totalTasksCompleted: number;
  totalUnitsProcessed: number;
  productiveHours: number;
  standardHours: number;
  efficiencyPercent: number;
  utilizationPercent: number;
  isUtilizationAvailable: boolean;
  totalIdleMinutes: number;
  isWorkingDay: boolean | null;
  calendarStatus: string | null;
  totalLaborCost: number | null;
  currencyCode: string | null;
}

export interface WorkforceRecalculationResultDto {
  facilityId: string;
  startDateUtc: string;
  endDateUtc: string;
  summariesRecalculated: number;
  taskLogsProcessed: number;
  idleIntervalsProcessed: number;
  calculatedAtUtc: string;
  shiftMinutesSource: string;
  evaluationMode?: string;
  hasAuthoritativeSchedule: boolean;
  facilityTimezone: string | null;
}

export interface CreateLaborStandardProfileRequest {
  activityType: string;
  department: string;
  baseSetupSeconds: number;
  secondsPerUnit?: number;
  secondsPerLine?: number;
  secondsPerCarton?: number;
  secondsPerPallet?: number;
  secondsPerTravelMeter?: number;
  facilityId?: string | null;
  zoneId?: string | null;
  zoneType?: string | null;
  equipmentFactor?: number;
  complexityMultiplier?: number;
  version?: number;
  effectiveFromUtc?: string | null;
  effectiveToUtc?: string | null;
  isActive?: boolean;
  defaultShiftMinutes?: number | null;
  defaultScheduledBreakMinutes?: number | null;
  currencyCode?: string | null;
  standardHourlyWageRate?: number | null;
}

export interface UpdateLaborStandardProfileRequest {
  activityType?: string;
  department?: string;
  baseSetupSeconds?: number;
  secondsPerUnit?: number;
  secondsPerLine?: number;
  secondsPerCarton?: number;
  secondsPerPallet?: number;
  secondsPerTravelMeter?: number;
  facilityId?: string | null;
  zoneId?: string | null;
  zoneType?: string | null;
  equipmentFactor?: number;
  complexityMultiplier?: number;
  version?: number;
  effectiveFromUtc?: string | null;
  effectiveToUtc?: string | null;
  isActive?: boolean;
  defaultShiftMinutes?: number | null;
  defaultScheduledBreakMinutes?: number | null;
  currencyCode?: string | null;
  standardHourlyWageRate?: number | null;
}

function buildQuery(params: Record<string, string | number | boolean | null | undefined>): string {
  const qs = new URLSearchParams();
  for (const [k, v] of Object.entries(params)) {
    if (v !== undefined && v !== null && v !== '') {
      qs.set(k, String(v));
    }
  }
  const s = qs.toString();
  return s ? `?${s}` : '';
}

export async function getFacilityWorkforceSummary(
  facilityId: string,
  dateUtc: string,
  signal?: AbortSignal
): Promise<FacilityWorkforceSummaryDto> {
  return apiClient<FacilityWorkforceSummaryDto>(
    `/api/v1/analytics/workforce/facility/${facilityId}${buildQuery({ dateUtc })}`,
    { signal }
  );
}

export async function getFacilityWorkers(
  facilityId: string,
  startDateUtc: string,
  endDateUtc: string,
  department?: string,
  signal?: AbortSignal
): Promise<FacilityWorkerRosterItemDto[]> {
  return apiClient<FacilityWorkerRosterItemDto[]>(
    `/api/v1/analytics/workforce/facility/${facilityId}/workers${buildQuery({ startDateUtc, endDateUtc, department })}`,
    { signal }
  );
}

export async function getFacilityWorkforceTrends(
  facilityId: string,
  startDateUtc: string,
  endDateUtc: string,
  signal?: AbortSignal
): Promise<WorkforceDailyTrendPointDto[]> {
  return apiClient<WorkforceDailyTrendPointDto[]>(
    `/api/v1/analytics/workforce/facility/${facilityId}/trends${buildQuery({ startDateUtc, endDateUtc })}`,
    { signal }
  );
}

export async function getWorkerProductivity(
  workerUserId: string,
  startDateUtc: string,
  endDateUtc: string,
  signal?: AbortSignal
): Promise<WorkerProductivityDto[]> {
  return apiClient<WorkerProductivityDto[]>(
    `/api/v1/analytics/workforce/worker/${workerUserId}${buildQuery({ startDateUtc, endDateUtc })}`,
    { signal }
  );
}

export async function getWorkerTaskExecutionLogs(
  workerUserId: string,
  startDateUtc: string,
  endDateUtc: string,
  signal?: AbortSignal
): Promise<WorkerTaskExecutionLogDto[]> {
  return apiClient<WorkerTaskExecutionLogDto[]>(
    `/api/v1/analytics/workforce/worker/${workerUserId}/task-logs${buildQuery({ startDateUtc, endDateUtc })}`,
    { signal }
  );
}

export async function getWorkerIdleIntervals(
  workerUserId: string,
  startDateUtc: string,
  endDateUtc: string,
  signal?: AbortSignal
): Promise<WorkerIdleIntervalDto[]> {
  return apiClient<WorkerIdleIntervalDto[]>(
    `/api/v1/analytics/workforce/worker/${workerUserId}/idle-intervals${buildQuery({ startDateUtc, endDateUtc })}`,
    { signal }
  );
}

export async function getLaborStandardProfiles(
  facilityId: string | undefined,
  activityType?: string,
  zoneId?: string,
  includeInactive = true,
  signal?: AbortSignal
): Promise<LaborStandardProfileDto[]> {
  return apiClient<LaborStandardProfileDto[]>(
    `/api/v1/analytics/workforce/standards${buildQuery({ facilityId, activityType, zoneId, includeInactive })}`,
    { signal }
  );
}

export async function createLaborStandardProfile(
  payload: CreateLaborStandardProfileRequest,
  signal?: AbortSignal
): Promise<LaborStandardProfileDto> {
  return apiClient<LaborStandardProfileDto>('/api/v1/analytics/workforce/standards', {
    method: 'POST',
    body: JSON.stringify(payload),
    signal,
  });
}

export async function updateLaborStandardProfile(
  standardId: string,
  payload: UpdateLaborStandardProfileRequest,
  signal?: AbortSignal
): Promise<LaborStandardProfileDto> {
  return apiClient<LaborStandardProfileDto>(`/api/v1/analytics/workforce/standards/${standardId}`, {
    method: 'PUT',
    body: JSON.stringify(payload),
    signal,
  });
}

export async function getLaborCostAnalysis(
  facilityId: string,
  startDateUtc: string,
  endDateUtc: string,
  signal?: AbortSignal
): Promise<LaborCostAnalysisDto> {
  return apiClient<LaborCostAnalysisDto>(
    `/api/v1/analytics/workforce/facility/${facilityId}/cost-analysis${buildQuery({ startDateUtc, endDateUtc })}`,
    { signal }
  );
}

export async function recalculateFacilityWorkforce(
  facilityId: string,
  startDateUtc: string,
  endDateUtc: string,
  signal?: AbortSignal
): Promise<WorkforceRecalculationResultDto> {
  return apiClient<WorkforceRecalculationResultDto>(
    `/api/v1/analytics/workforce/facility/${facilityId}/recalculate`,
    {
      method: 'POST',
      body: JSON.stringify({ startDateUtc, endDateUtc }),
      signal,
    }
  );
}
