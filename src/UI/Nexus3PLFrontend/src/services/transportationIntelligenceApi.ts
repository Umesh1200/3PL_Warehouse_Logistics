import { apiClient } from './apiClient';

export interface TransportationDailyTrendPointDto {
  dateUtc: string;
  dispatchedCount: number;
  deliveredCount: number;
  onTimeCount: number;
  lateCount: number;
  exceptionCount: number;
}

export interface TransportationCarrierOverviewRowDto {
  carrierCode: string;
  carrierName: string;
  serviceLevels: string[];
  eligibleShipmentCount: number;
  deliveredCount: number;
  onTimeCount: number;
  lateCount: number;
  unknownSlaCount: number;
  firstAttemptEligibleCount?: number;
  firstAttemptSuccessCount?: number;
  firstAttemptFailureCount?: number;
  firstAttemptUnknownCount?: number;
  exceptionCount: number;
  onTimeDeliveryRatePercent: number | null;
  firstAttemptDeliveryRatePercent: number | null;
  averageTransitDays: number | null;
  medianTransitDays: number | null;
  sampleSize: number;
  isStatisticallyReliable: boolean;
  hasConfiguredSlaPolicy: boolean;
}

export interface TransportationServiceLevelRowDto {
  serviceLevel: string;
  shipmentCount: number;
  deliveredCount: number;
  onTimeDeliveryRatePercent: number | null;
  averageTransitDays: number | null;
  exceptionCount: number;
}

export interface TransportationOverviewDto {
  facilityId: string | null;
  clientId: string | null;
  facilityTimezone: string | null;
  facilityLocalDate: string | null;
  countryCode: string | null;
  reportingCurrencyCode: string | null;
  startDateUtc: string;
  endDateUtc: string;
  calculatedAtUtc: string;
  dataFreshnessStatus: string;
  totalShipments: number;
  pendingCount: number;
  inTransitCount: number;
  dispatchedCount: number;
  deliveredCount: number;
  onTimeCount: number;
  lateCount: number;
  unknownSlaOutcomeCount: number;
  deliveryExceptionCount: number;
  firstAttemptEligibleCount: number;
  firstAttemptSuccessCount: number;
  firstAttemptFailureCount?: number;
  firstAttemptUnknownCount?: number;
  excludedInvalidTransitCount: number;
  onTimeDeliveryRatePercent: number | null;
  firstAttemptDeliveryRatePercent: number | null;
  deliveryExceptionRatePercent: number | null;
  averageTransitDays: number | null;
  medianTransitDays: number | null;
  transitSampleSize: number;
  minimumSampleSize: number;
  isStatisticallyReliable: boolean;
  dailyTrends: TransportationDailyTrendPointDto[];
  carrierScorecards: TransportationCarrierOverviewRowDto[];
  serviceLevelBreakdowns: TransportationServiceLevelRowDto[];
  kpiDefinitions: Record<string, string>;
}

export interface CarrierScorecardDto {
  carrierCode: string;
  serviceLevel: string | null;
  periodStartUtc: string;
  periodEndUtc: string;
  totalDispatchedCount: number;
  totalDeliveredCount: number;
  onTimeDeliveryCount: number;
  lateDeliveryCount: number;
  inTransitCount: number;
  exceptionCount: number;
  onTimeDeliveryRatePercent: number | null;
  firstAttemptDeliveryRatePercent: number | null;
  exceptionRatePercent: number | null;
  averageTransitDays: number | null;
  medianTransitDays: number | null;
  p75TransitDays: number | null;
  p90TransitDays: number | null;
  p95TransitDays: number | null;
  minTransitDays: number | null;
  maxTransitDays: number | null;
  standardDeviationDays: number | null;
  averageTransitTimeVarianceDays: number | null;
  sampleSize: number;
  isStatisticallyReliable: boolean;
}

export interface TransitTimeDistributionDto {
  carrierCode: string;
  serviceLevel: string | null;
  destinationCountry: string | null;
  destinationState: string | null;
  periodStartUtc: string;
  periodEndUtc: string;
  sampleSize: number;
  isStatisticallyReliable: boolean;
  meanDays: number | null;
  medianDays: number | null;
  p75Days: number | null;
  p90Days: number | null;
  p95Days: number | null;
  minDays: number | null;
  maxDays: number | null;
  standardDeviationDays: number | null;
  lessThan1DayCount: number;
  oneToTwoDaysCount: number;
  twoToThreeDaysCount: number;
  threeToFiveDaysCount: number;
  moreThanFiveDaysCount: number;
}

export interface DeliveryExceptionIntelligenceDto {
  carrierCode: string;
  periodStartUtc: string;
  periodEndUtc: string;
  totalDispatchedShipments: number;
  totalExceptions: number;
  exceptionRatePercent: number | null;
  resolvedExceptionsCount: number;
  pendingExceptionsCount: number;
  averageResolutionHours: number | null;
  categoryBreakdown: Record<string, number>;
  attributionBreakdown: Record<string, number>;
}

export interface TransportationFreightCurrencyPartitionDto {
  currencyCode: string;
  shipmentCount: number;
  actualCostedShipmentCount?: number;
  expectedCostedShipmentCount?: number;
  monetaryComponentCount?: number;
  costedRecordCount: number;
  expectedFreightCost: number | null;
  reconstructedEstimatedFreightCost?: number | null;
  estimatedFreightCost: number | null;
  actualRecordedFreightCost: number | null;
  reconciledFreightCost: number | null;
  accessorialCost: number | null;
  freightVariance: number | null;
  estimatedFreightVariance?: number | null;
  costPerShipment: number | null;
  costPerKg: number | null;
  unreconciledCount: number;
  discrepancyCount: number;
  fxStatus: string;
  convertedReportingCurrencyCode: string | null;
  convertedActualFreightCost: number | null;
  convertedExpectedFreightCost: number | null;
  appliedFxRate: number | null;
  fxRateEffectiveDateUtc: string | null;
  fxRateSource: string | null;
  fxRateProvenance: string | null;
}

export interface TransportationCarrierFreightRowDto {
  carrierCode: string;
  serviceLevel: string;
  currencyCode: string;
  shipmentCount: number;
  monetaryComponentCount?: number;
  expectedFreightCost: number | null;
  actualRecordedFreightCost: number | null;
  accessorialCost: number | null;
  freightVariance: number | null;
  discrepancyCount: number;
}

export interface TransportationReconciliationRowDto {
  shipmentId: string;
  carrierCostRecordId: string;
  trackingNumber: string;
  carrierCode: string;
  serviceLevel: string;
  costStatus: string;
  carrierInvoiceNumber: string | null;
  expectedCharge: number | null;
  expectedCurrency: string | null;
  expectedChargeBasis?: string;
  expectedChargeProvenance: string;
  agreementCode?: string | null;
  agreementVersion?: number | null;
  estimatedReevaluatedCharge?: number | null;
  estimatedReevaluatedCurrency?: string | null;
  actualCharge: number | null;
  actualCurrency: string | null;
  actualChargeProvenance: string;
  accessorialCharge: number | null;
  accessorialCurrency?: string | null;
  varianceAmount: number | null;
  varianceCurrency: string | null;
  estimatedVarianceAmount?: number | null;
  estimatedVarianceCurrency?: string | null;
  hasCurrencyMismatch: boolean;
  reconciliationStatus: string;
  exceptionReason: string | null;
  assessedAtUtc: string;
  reconciledAtUtc: string | null;
}

export interface TransportationFreightSummaryDto {
  facilityId: string | null;
  clientId: string | null;
  facilityTimezone: string | null;
  countryCode: string | null;
  reportingCurrencyCode: string | null;
  requestedReportingCurrency: string | null;
  valuationStatus: string;
  isMonetaryDataAvailable: boolean;
  isMixedCurrency: boolean;
  startDateUtc: string;
  endDateUtc: string;
  asOfUtc: string;
  calculatedAtUtc: string;
  totalShipmentsEvaluated: number;
  shipmentsWithExpectedCost: number;
  shipmentsWithEstimatedReevaluation?: number;
  shipmentsWithActualCost: number;
  shipmentsWithReconciledCost: number;
  shipmentsWithMissingCost: number;
  shipmentsWithExplicitZeroCost: number;
  unreconciledShipmentCount: number;
  discrepancyCount: number;
  currencyMismatchCount: number;
  costCoveragePercent: number;
  displayComparisonTolerance?: number;
  comparisonToleranceNote?: string;
  currencyPartitions: TransportationFreightCurrencyPartitionDto[];
  carrierBreakdowns: TransportationCarrierFreightRowDto[];
  reconciliationRecords: TransportationReconciliationRowDto[];
}

export interface ClaimsReadinessAssessmentDto {
  shipmentId: string;
  trackingNumber: string;
  carrierCode: string;
  facilityId: string;
  clientId: string;
  claimType: string;
  readinessStatus: string;
  completenessScorePercent: number;
  missingMandatoryItems: string[];
  recommendedAction: string;
  assessedAtUtc: string;
}

export interface PagedResult<T> {
  items: T[];
  totalCount: number;
  pageNumber: number;
  pageSize: number;
}

export interface TransportationRecalculationResultDto {
  facilityId: string;
  startDateUtc: string;
  endDateUtc: string;
  calculatedAtUtc: string;
  complianceRecordsProcessed: number;
  dispatchedRecordsProcessed?: number;
  deliveredRecordsProcessed?: number;
  exceptionsAttributed?: number;
  unattributedHistoricalExceptionsCount?: number;
  dailyPerformanceRecordsRebuilt?: number;
  laneSummariesRebuilt?: number;
  costRecordsEvaluated: number;
  status: string;
}

function buildParams(obj: Record<string, string | number | undefined | null>): string {
  const sp = new URLSearchParams();
  for (const [k, v] of Object.entries(obj)) {
    if (v != null && String(v).trim() !== '') {
      sp.set(k, String(v));
    }
  }
  const q = sp.toString();
  return q ? `?${q}` : '';
}

export async function getTransportationOverview(
  params: {
    startDateUtc: string;
    endDateUtc: string;
    facilityId?: string | null;
    clientId?: string | null;
    carrierCode?: string | null;
    serviceLevel?: string | null;
  },
  signal?: AbortSignal,
): Promise<TransportationOverviewDto> {
  return apiClient<TransportationOverviewDto>(
    `/api/v1/analytics/transportation/overview${buildParams(params)}`,
    { signal },
  );
}

export async function getCarrierScorecard(
  carrierCode: string,
  params: {
    startDateUtc: string;
    endDateUtc: string;
    facilityId?: string | null;
    clientId?: string | null;
    serviceLevel?: string | null;
  },
  signal?: AbortSignal,
): Promise<CarrierScorecardDto> {
  return apiClient<CarrierScorecardDto>(
    `/api/v1/analytics/transportation/carriers/${encodeURIComponent(carrierCode)}/scorecard${buildParams(params)}`,
    { signal },
  );
}

export async function getTransitTimeDistribution(
  carrierCode: string,
  params: {
    startDateUtc: string;
    endDateUtc: string;
    facilityId?: string | null;
    clientId?: string | null;
    serviceLevel?: string | null;
    destinationCountry?: string | null;
    destinationState?: string | null;
  },
  signal?: AbortSignal,
): Promise<TransitTimeDistributionDto> {
  return apiClient<TransitTimeDistributionDto>(
    `/api/v1/analytics/transportation/carriers/${encodeURIComponent(carrierCode)}/transit-time-distribution${buildParams(params)}`,
    { signal },
  );
}

export async function getCarrierExceptions(
  carrierCode: string,
  params: {
    startDateUtc: string;
    endDateUtc: string;
    facilityId?: string | null;
    clientId?: string | null;
  },
  signal?: AbortSignal,
): Promise<DeliveryExceptionIntelligenceDto> {
  return apiClient<DeliveryExceptionIntelligenceDto>(
    `/api/v1/analytics/transportation/carriers/${encodeURIComponent(carrierCode)}/exceptions${buildParams(params)}`,
    { signal },
  );
}

export async function getTransportationFreightSummary(
  params: {
    startDateUtc: string;
    endDateUtc: string;
    facilityId?: string | null;
    clientId?: string | null;
    carrierCode?: string | null;
    serviceLevel?: string | null;
    reportingCurrency?: string | null;
    asOfUtc?: string | null;
  },
  signal?: AbortSignal,
): Promise<TransportationFreightSummaryDto> {
  return apiClient<TransportationFreightSummaryDto>(
    `/api/v1/analytics/transportation/freight/summary${buildParams(params)}`,
    { signal },
  );
}

export async function getFacilityClaimsReadiness(
  facilityId: string,
  params: {
    clientId?: string | null;
    pageNumber?: number;
    pageSize?: number;
  },
  signal?: AbortSignal,
): Promise<PagedResult<ClaimsReadinessAssessmentDto>> {
  return apiClient<PagedResult<ClaimsReadinessAssessmentDto>>(
    `/api/v1/analytics/transportation/facilities/${encodeURIComponent(facilityId)}/claims-readiness${buildParams(params)}`,
    { signal },
  );
}

export async function recalculateTransportationAnalytics(
  body: {
    facilityId: string;
    startDateUtc: string;
    endDateUtc: string;
  },
  signal?: AbortSignal,
): Promise<TransportationRecalculationResultDto> {
  return apiClient<TransportationRecalculationResultDto>(
    '/api/v1/analytics/transportation/recalculate',
    { method: 'POST', body: JSON.stringify(body), signal },
  );
}

export async function getTransportationClients(
  signal?: AbortSignal,
): Promise<Array<{ id: string; companyName: string; accountCode: string }>> {
  return apiClient<Array<{ id: string; companyName: string; accountCode: string }>>('/api/v1/clients', { signal });
}
