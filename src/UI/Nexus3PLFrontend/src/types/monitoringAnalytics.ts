export type MonitoringMetric =
  | 'StockAvailable'
  | 'ShipmentTransitHours'
  | 'SlaLateHours'
  | 'FreightVariancePercent'
  | 'DamagedStockPercent'
  | 'WorkforceUtilizationPercent'
  | 'ProfitabilityContributionMarginPercent'
  | 'ProfitabilityNetContributionAmount'
  | 'SpaceCubeUtilizationPercent'
  | number;

export type MonitoringComparison =
  | 'GreaterThan'
  | 'LessThan'
  | 'GreaterThanOrEqual'
  | 'LessThanOrEqual'
  | number;

export type MonitoringSeverity = 'Low' | 'Medium' | 'High' | 'Critical' | number;

export type MonitoringAlertStatus = 'Active' | 'Acknowledged' | 'Resolved' | 'Dismissed' | number;

export interface MonitoringRuleDto {
  id: string;
  clientId: string;
  facilityId: string;
  name: string;
  metric: MonitoringMetric;
  comparison: MonitoringComparison;
  threshold: number;
  severity: MonitoringSeverity;
  enabled: boolean;
  ruleVersion: number;
  category: string;
  thresholdUnit: string;
  thresholdCurrencyCode?: string | null;
  effectiveFromUtc?: string | null;
  effectiveToUtc?: string | null;
  evaluationWindowDays: number;
  cooldownMinutes: number;
  lastEvaluatedAtUtc?: string | null;
  lastSuccessfulEvaluationAtUtc?: string | null;
  lastEvaluationStatus: string;
  lastEvaluationError?: string | null;
  createdAt?: string;
  updatedAt?: string;
}

export interface MonitoringRuleRequestDto {
  clientId: string;
  facilityId: string;
  name: string;
  metric: string;
  comparison: string;
  threshold: number;
  severity: string;
  enabled: boolean;
  thresholdUnit?: string | null;
  thresholdCurrencyCode?: string | null;
  effectiveFromUtc?: string | null;
  effectiveToUtc?: string | null;
  evaluationWindowDays?: number | null;
  cooldownMinutes?: number | null;
}

export interface MonitoringAlertDto {
  id: string;
  clientId: string;
  facilityId: string;
  ruleId: string;
  evidenceKey: string;
  observedValue: number;
  explanation: string;
  severity: MonitoringSeverity;
  status: MonitoringAlertStatus;
  firstObservedAtUtc: string;
  lastObservedAtUtc: string;
  acknowledgedBy?: string | null;
  acknowledgedAtUtc?: string | null;
  acknowledgeNotes?: string | null;
  resolvedBy?: string | null;
  resolvedAtUtc?: string | null;
  resolutionNotes: string;
  dismissedBy?: string | null;
  dismissedAtUtc?: string | null;
  dismissReason?: string | null;
  ruleVersionSnapshot: number;
  ruleNameSnapshot: string;
  metricSnapshot: string;
  categorySnapshot: string;
  comparisonSnapshot: string;
  thresholdSnapshot: number;
  thresholdUnitSnapshot: string;
  currencyCodeSnapshot?: string | null;
  fxProvenanceSnapshot?: string | null;
  evidenceTimestampUtc?: string | null;
  evidenceAvailabilityStatus: string;
  occurrenceCount: number;
  occurrenceNumber?: number;
  isActiveOccurrence?: boolean;
  observationScope?: string;
}

export interface MonitoringAlertTransitionDto {
  id: string;
  alertId: string;
  ruleId: string;
  occurrenceNumber: number;
  fromStatus?: string | null;
  toStatus: string;
  action: string;
  ruleVersionSnapshot: number;
  thresholdSnapshot: number;
  observedValueSnapshot: number;
  actorUserId?: string | null;
  occurredAtUtc: string;
  notes: string;
}

export interface MonitoringAlertPageDto {
  items: MonitoringAlertDto[];
  totalCount: number;
  pageNumber: number;
  pageSize: number;
}

export interface MonitoringAlertDetailDto {
  alert: MonitoringAlertDto;
  facilityCode?: string | null;
  facilityName?: string | null;
  facilityTimezone?: string | null;
  countryCode?: string | null;
  clientName?: string | null;
  currentRuleVersion: number;
  currentRuleThreshold: number;
  currentRuleEnabled: boolean;
  isStaleEvidence: boolean;
  staleEvidenceReason: string;
  notificationDispatchedExternally: boolean;
  transitions?: MonitoringAlertTransitionDto[];
  totalOccurrencesForEvidence?: number;
}

export interface MonitoringEvaluationRunDto {
  id: string;
  clientId: string;
  facilityId: string;
  ruleId: string;
  ruleNameSnapshot: string;
  ruleVersionSnapshot: number;
  metricSnapshot: string;
  categorySnapshot: string;
  triggerSource: string;
  startedAtUtc: string;
  completedAtUtc: string;
  outcome: string;
  observationsCount: number;
  breachesCount: number;
  alertsCreatedCount: number;
  alertsUpdatedCount: number;
  alertsReopenedCount: number;
  alertsAutoResolvedCount: number;
  deduplicatedCount: number;
  insufficientEvidenceCount: number;
  evidenceBasis: string;
  errorMessage?: string | null;
  evaluatedByUserId?: string | null;
}

export interface MonitoringEvaluationRunPageDto {
  items: MonitoringEvaluationRunDto[];
  totalCount: number;
  pageNumber: number;
  pageSize: number;
}

export interface MonitoringEvaluationResultDto {
  evaluationRunId: string;
  observations: number;
  breaches: number;
  created: number;
  updated: number;
  reopened: number;
  autoResolved: number;
  deduplicated: number;
  insufficientEvidence: number;
  outcome: string;
  evidenceBasis: string;
  startedAtUtc: string;
  completedAtUtc: string;
  ruleVersion: number;
}

export interface MonitoringScopeEvaluationResultDto {
  facilityId?: string | null;
  clientId?: string | null;
  startedAtUtc: string;
  completedAtUtc: string;
  applicableRulesCount: number;
  succeededRulesCount: number;
  failedRulesCount: number;
  insufficientEvidenceRulesCount: number;
  skippedOutOfWindowRulesCount: number;
  alertsCreatedCount: number;
  alertsUpdatedCount: number;
  alertsReopenedCount: number;
  alertsAutoResolvedCount: number;
  deduplicatedCount: number;
  outcome: string;
  runs: MonitoringEvaluationRunDto[];
}

export interface MonitoringCategoryBreakdownDto {
  category: string;
  activeCount: number;
  acknowledgedCount: number;
  totalCount: number;
}

export interface MonitoringFacilityBreakdownDto {
  facilityId: string;
  facilityCode: string;
  facilityName: string;
  activeCount: number;
  criticalCount: number;
}

export interface MonitoringClientBreakdownDto {
  clientId: string;
  clientName: string;
  activeCount: number;
  criticalCount: number;
}

export interface MonitoringTrendPointDto {
  dateUtc: string;
  alertsCreated: number;
  alertsResolved: number;
  evaluationRuns: number;
}

export interface MonitoringOverviewDto {
  facilityId?: string | null;
  facilityCode?: string | null;
  facilityName?: string | null;
  facilityTimezone?: string | null;
  countryCode?: string | null;
  facilityLocalDate?: string | null;
  clientId?: string | null;
  evaluatedAtUtc: string;
  evaluationState: string;
  activeAlertCount: number;
  acknowledgedAlertCount: number;
  resolvedAlertCount: number;
  dismissedAlertCount: number;
  totalHistoricalAlertCount: number;
  newlyGenerated24hCount: number;
  acknowledged24hCount: number;
  resolved24hCount: number;
  criticalActiveCount: number;
  highActiveCount: number;
  mediumActiveCount: number;
  lowActiveCount: number;
  totalRuleCount: number;
  enabledRuleCount: number;
  disabledRuleCount: number;
  lastSuccessfulEvaluationUtc?: string | null;
  failedOrIncompleteEvaluationsCount: number;
  isStale: boolean;
  staleReason?: string | null;
  scheduledWorkerEnabled: boolean;
  notificationChannelsProductionEnabled: boolean;
  categoryBreakdown: MonitoringCategoryBreakdownDto[];
  facilityBreakdown: MonitoringFacilityBreakdownDto[];
  clientBreakdown: MonitoringClientBreakdownDto[];
  trend: MonitoringTrendPointDto[];
  hiddenRestrictedDomains: string[];
  applicableRuleCount?: number;
  outOfWindowRuleCount?: number;
  staleRuleCount?: number;
  unevaluatedRuleCount?: number;
  failedRuleCount?: number;
  partiallyEvaluatedRuleCount?: number;
  freshnessThresholdMinutes?: number;
}

export interface MetricMetadataOption {
  value: string;
  label: string;
  category: string;
  unit: string;
  requiresCurrency: boolean;
  allowsOptionalCurrency: boolean;
  staffOnly: boolean;
  requiredDomainPermission?: string;
}

export const MONITORING_METRIC_OPTIONS: MetricMetadataOption[] = [
  { value: 'StockAvailable', label: 'Available Stock Quantity', category: 'Inventory', unit: 'Units', requiresCurrency: false, allowsOptionalCurrency: false, staffOnly: false },
  { value: 'DamagedStockPercent', label: 'Damaged Stock %', category: 'Inventory', unit: 'Percent', requiresCurrency: false, allowsOptionalCurrency: false, staffOnly: false },
  { value: 'ShipmentTransitHours', label: 'Shipment Transit Elapsed Hours', category: 'Transportation', unit: 'Hours', requiresCurrency: false, allowsOptionalCurrency: false, staffOnly: false },
  { value: 'SlaLateHours', label: 'SLA Late Hours (Evaluated Only)', category: 'Transportation', unit: 'Hours', requiresCurrency: false, allowsOptionalCurrency: false, staffOnly: false },
  { value: 'SpaceCubeUtilizationPercent', label: 'Space Cube Utilization %', category: 'SpaceAndSlotting', unit: 'Percent', requiresCurrency: false, allowsOptionalCurrency: false, staffOnly: false },
  { value: 'FreightVariancePercent', label: 'Freight Variance % (Native Currency)', category: 'TransportationFinancial', unit: 'Percent', requiresCurrency: false, allowsOptionalCurrency: true, staffOnly: true, requiredDomainPermission: 'analytics:transportation:financial:view' },
  { value: 'WorkforceUtilizationPercent', label: 'Workforce Utilization % (Scheduled)', category: 'Workforce', unit: 'Percent', requiresCurrency: false, allowsOptionalCurrency: false, staffOnly: true, requiredDomainPermission: 'analytics:workforce:view' },
  { value: 'ProfitabilityContributionMarginPercent', label: 'Profitability Partial Margin %', category: 'ProfitabilityFinancial', unit: 'Percent', requiresCurrency: false, allowsOptionalCurrency: true, staffOnly: true, requiredDomainPermission: 'analytics:profitability:view' },
  { value: 'ProfitabilityNetContributionAmount', label: 'Profitability Net Contribution Amount', category: 'ProfitabilityFinancial', unit: 'CurrencyAmount', requiresCurrency: true, allowsOptionalCurrency: true, staffOnly: true, requiredDomainPermission: 'analytics:profitability:view' },
];

export function normalizeEnumLabel(val: string | number | undefined | null, map: Record<number, string>): string {
  if (val === undefined || val === null) return '';
  if (typeof val === 'number') return map[val] ?? String(val);
  return val;
}

export const ALERT_STATUS_MAP: Record<number, string> = { 0: 'Active', 1: 'Acknowledged', 2: 'Resolved', 3: 'Dismissed' };
export const SEVERITY_MAP: Record<number, string> = { 1: 'Low', 2: 'Medium', 3: 'High', 4: 'Critical' };
export const METRIC_MAP: Record<number, string> = {
  0: 'StockAvailable',
  1: 'ShipmentTransitHours',
  2: 'SlaLateHours',
  3: 'FreightVariancePercent',
  4: 'DamagedStockPercent',
  5: 'WorkforceUtilizationPercent',
  6: 'ProfitabilityContributionMarginPercent',
  7: 'ProfitabilityNetContributionAmount',
  8: 'SpaceCubeUtilizationPercent',
};
export const COMPARISON_MAP: Record<number, string> = {
  0: 'GreaterThan',
  1: 'LessThan',
  2: 'GreaterThanOrEqual',
  3: 'LessThanOrEqual',
};
