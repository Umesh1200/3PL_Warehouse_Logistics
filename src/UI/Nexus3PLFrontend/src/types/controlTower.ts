/**
 * Nexus3PL Control Tower Types
 * Strictly aligned with backend DTOs from Warehouse3PL.Application.Common.Models.AnalyticsModels
 */

export type BottleneckSeverity = 'Normal' | 'Minor' | 'Moderate' | 'Critical';

export interface BottleneckStageHealthDto {
  stage: number | string;
  severity: BottleneckSeverity;
  queueDepth: number;
  metricValue: number;
  metricUnit: string;
  summaryMessage: string;
  recommendedAction: string;
  hasOperationalEvidence?: boolean;
  evidenceBasis?: string;
  availabilityStatus?: string;
}

export interface FacilityBottleneckAnalysisDto {
  facilityId: string;
  evaluatedAtUtc: string;
  facilityTimezone?: string;
  facilityLocalDate?: string;
  hasCompleteStageEvidence?: boolean;
  verifiedStageCount?: number;
  receivingCongestion: BottleneckStageHealthDto;
  pickingBacklog: BottleneckStageHealthDto;
  packingDelays: BottleneckStageHealthDto;
  dispatchDelays: BottleneckStageHealthDto;
  overallHealthScore: number;
}

export interface DockYardOperationalStatusDto {
  totalDockDoorsCount?: number;
  occupiedDockDoorsCount?: number;
  dockDoorUtilizationPercent?: number;
  totalYardSpotsCount: number;
  occupiedYardSpotsCount: number;
  yardOccupancyPercent: number;
  trucksCheckedInCount: number;
  trucksDepartedCount: number;
  trucksWaitingInYardCount: number;
  trucksAtDockCount: number;
  averageYardWaitTimeMinutes: number;
  averageDockServiceTimeMinutes: number;
  averageTotalTurnTimeMinutes: number;
  facilityTimezone?: string;
  facilityLocalDate?: string;
  hasSnapshotEvidence?: boolean;
}

export interface OrderSlaItemDto {
  orderId: string;
  orderNumber: string;
  clientId: string;
  facilityId: string;
  customerName: string;
  serviceLevel: string | number;
  carrierCode?: string | null;
  orderDateUtc: string;
  requiredShipDateUtc?: string | null;
  remainingMinutes: number;
  slaStatus: string | number;
  currentOrderStatus: string | number;
  isHeuristicDeadline?: boolean;
}

export interface OrderFulfillmentSlaDashboardDto {
  facilityId?: string | null;
  clientId?: string | null;
  asOfUtc: string;
  onTrackCount: number;
  approachingDeadlineCount: number;
  atRiskCount: number;
  breachedCount: number;
  completedWithinSlaCount: number;
  completedOutsideSlaCount: number;
  slaAdherencePercent: number;
  authoritativeSlaAdherencePercent?: number | null;
  contractualEvaluatedOrdersCount?: number;
  contractualSlaAdherencePercent?: number | null;
  hasSlaOrders?: boolean;
  totalEvaluatedOrdersCount?: number;
  heuristicFallbackOrdersCount?: number;
  missingCompletionEvidenceOrdersCount?: number;
  hasCompleteContractualSlaCohort?: boolean;
  slaDeadlineBasis?: string;
  urgentOrders: OrderSlaItemDto[];
  facilityTimezone?: string;
  facilityLocalDate?: string;
}

export interface HourlyThroughputPacingDto {
  facilityId: string;
  hourTimestampUtc: string;
  ordersReceivedCount: number;
  ordersAllocatedCount: number;
  linesPickedCount: number;
  unitsPickedCount: number;
  cartonsPackedCount: number;
  ordersDispatchedCount: number;
  packagesDispatchedCount: number;
  inboundPalletsReceivedCount: number;
  inboundPutawayCompletedCount: number;
  returnsInspectedCount: number;
  activeWorkerHeadcount: number;
  totalLaborHours: number;
  pickDurationHours: number;
  putawayDurationHours: number;
  unitsPerLaborHour: number;
  putawayPerLaborHour: number;
  averageCycleTimeHours: number;
  sameDayDispatchAdherencePercent: number;
  projectionVersion: number;
  overlapsFractionalTimezoneBoundary?: boolean;
  reportingBucketNote?: string | null;
  isWorkforceTelemetryRedacted?: boolean;
  telemetryScopeBasis?: string;
}

export interface FacilityComparisonItemDto {
  facilityId: string;
  facilityCode: string;
  facilityName: string;
  countryCode?: string;
  facilityTimezone?: string;
  facilityLocalDate?: string;
  ordersReceivedToday: number;
  ordersDispatchedToday: number;
  unitsPickedToday: number;
  cartonsPackedToday: number;
  unitsPerLaborHour: number;
  averageCycleTimeHours: number;
  sameDayDispatchAdherencePercent: number;
  dockTurnTimeMinutes: number;
  dockDoorUtilizationPercent: number;
  yardOccupancyPercent: number;
  palletPositionOccupancyPercent: number;
  volumetricCubeFillPercent: number;
  activeBottlenecksCount: number;
  criticalSlaBreachesCount: number;
}

export interface MultiFacilityComparisonDto {
  asOfUtc: string;
  facilities: FacilityComparisonItemDto[];
  totalOrdersReceivedToday: number;
  totalOrdersDispatchedToday: number;
  networkSameDayDispatchAdherencePercent: number;
  networkBlendedUnitsPerLaborHour: number;
  networkAverageCubeFillPercent: number;
}

export interface MetricFreshnessMetadataDto {
  lastProjectionUpdateUtc?: string | null;
  freshnessStatus: string | number;
  reportingWindowStartUtc?: string;
  reportingWindowEndUtc?: string;
  facilityTimezone?: string;
  facilityLocalDate?: string;
  facilityLocalDayStartUtc?: string | null;
  facilityLocalDayEndUtc?: string | null;
  hasProjectionEvidence?: boolean;
  projectionEvidenceStatus?: string;
  projectionReportingWindowBasis?: string;
  productivityLastUpdateUtc?: string | null;
  dockYardLastUpdateUtc?: string | null;
  inventoryUtilizationLastUpdateUtc?: string | null;
  observedProjectionSourceCount?: number;
  expectedProjectionSourceCount?: number;
  hasCompleteProjectionCoverage?: boolean;
  projectionVersion?: number;
}

export interface ControlTowerCurrencyFinancialSummaryDto {
  currencyCode: string;
  netOperatingRevenue: number;
  freightRevenue: number;
  directTransportationCost: number;
  authoritativeFreightMargin?: number | null;
  authoritativeContribution?: number | null;
  isContributionAvailable: boolean;
  valuationCompletenessStatus: string;
  dataSourceBasis: string;
}

export interface ControlTowerSummaryDto {
  facilityId?: string | null;
  asOfUtc: string;
  facilityTimezone?: string;
  facilityLocalDate?: string;
  hasProductivityEvidence?: boolean;
  productivityEvidenceStatus?: string;
  hasCarrierEvidence?: boolean;
  hasCapacityEvidence?: boolean;
  isWorkforceTelemetryRedacted?: boolean;
  telemetryScopeBasis?: string;
  projectionReportingWindowBasis?: string;

  // Real-time Throughput (Today)
  ordersReceivedToday: number;
  ordersDispatchedToday: number;
  packagesDispatchedToday: number;
  unitsPickedToday: number;
  cartonsPackedToday: number;
  inboundPalletsReceivedToday: number;
  putawayCompletedToday: number;
  returnsInspectedToday: number;

  // Rates & Velocity
  unitsPerLaborHourToday: number;
  averageFulfillmentCycleTimeHours: number;
  sameDayDispatchAdherencePercent: number;

  // Commercial & Carrier
  totalBilledRevenueToday: number;
  netFreightMarginToday: number;
  onTimeDeliveryRatePercent: number;
  activeDeliveryExceptionsCount: number;

  // Phase 7.5.5 (P755-F05-R01-T01): Explicit financial availability & currency partitions
  financialValuationStatus?: string;
  financialCurrencyCode?: string | null;
  authoritativeBilledRevenueToday?: number | null;
  authoritativeNetFreightMarginToday?: number | null;
  financialCurrencyPartitions?: ControlTowerCurrencyFinancialSummaryDto[];

  // Capacity
  palletPositionOccupancyPercent: number;
  volumetricCubeFillPercent: number;
}

export interface ControlTowerExecutiveOverviewDto {
  facilityId?: string | null;
  asOfUtc: string;
  summary: ControlTowerSummaryDto;
  slaDashboard?: OrderFulfillmentSlaDashboardDto | null;
  isSlaAuthorized?: boolean;
  dockYardStatus: DockYardOperationalStatusDto;
  bottlenecks: FacilityBottleneckAnalysisDto;
  freshnessMetadata?: MetricFreshnessMetadataDto;
}
