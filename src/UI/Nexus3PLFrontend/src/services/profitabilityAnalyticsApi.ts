import { apiClient } from './apiClient';
import { getTransportationClients } from './transportationIntelligenceApi';

export interface ProfitabilityCurrencyPartitionDto {
  currencyCode: string;
  currencyMinorUnits?: number;
  clientCount: number;
  invoiceCount: number;
  hasRevenueEvidence?: boolean;
  hasAuthoritativeCostEvidence?: boolean;
  operatingRevenue: number | null;
  unbilledRatedRevenue: number | null;
  creditNotesApplied: number | null;
  creditNotesTaxReversed?: number | null;
  unresolvedTaxCreditNotesCount?: number;
  unresolvedTaxCreditNotesAmount?: number | null;
  taxCollectedExcluded: number | null;
  directAttributableCost: number | null;
  directTransportationCost: number | null;
  directLaborCost: number | null;
  allocatedSharedCost: number | null;
  unallocatedSharedCost: number | null;
  totalAuthoritativeCost: number | null;
  separatelyTrackedEstimatedCost: number | null;
  estimatedIdleLaborCost: number | null;
  estimatedUninvoicedFreightCost: number | null;
  authoritativeContribution: number | null;
  authoritativeContributionMarginPercent: number | null;
  partialContributionMarginPercent?: number | null;
  estimatedAdjustedContribution: number | null;
  estimatedAdjustedMarginPercent: number | null;
  costToServeRatioPercent: number | null;
  completenessStatus: string;
  fxStatus: string;
  convertedReportingCurrencyCode: string | null;
  convertedOperatingRevenue: number | null;
  convertedAuthoritativeCost: number | null;
  convertedAuthoritativeContribution: number | null;
  appliedFxRate: number | null;
  fxRateEffectiveDateUtc: string | null;
  fxRateSource: string | null;
  fxRateProvenance: string | null;
}

export interface ProfitabilityDailyTrendPointDto {
  dateUtc: string;
  currencyCode: string;
  hasRevenueEvidence?: boolean;
  hasAuthoritativeCostEvidence?: boolean;
  hasEstimatedCostEvidence?: boolean;
  completenessStatus?: string;
  operatingRevenue: number | null;
  authoritativeCost: number | null;
  authoritativeContribution: number | null;
  estimatedCost: number | null;
}

export interface ProfitabilityOverviewDto {
  facilityId: string | null;
  clientId: string | null;
  facilityTimezone: string | null;
  facilityLocalDate: string | null;
  countryCode: string | null;
  reportingCurrencyCode: string | null;
  requestedReportingCurrency: string | null;
  startDateUtc: string;
  endDateUtc: string;
  asOfUtc: string;
  fxValuationAsOfUtc?: string;
  reportingMode?: string;
  historicalReportingLimitationNote?: string;
  calculatedAtUtc: string;
  dataFreshnessStatus: string;
  metricLabel: string;
  revenueRecognitionBasis: string;
  valuationCompletenessStatus: string;
  isMonetaryDataAvailable: boolean;
  isMixedCurrency: boolean;
  revenueCoveragePercent: number;
  costCoveragePercent: number;
  missingCostCategories: string[];
  excludedNonOperatingItems: string[];
  activeClientsEvaluated: number;
  profitableClientSegmentsCount: number;
  lossMakingClientSegmentsCount: number;
  partialPositiveClientSegmentsCount?: number;
  partialNegativeClientSegmentsCount?: number;
  incompleteClientSegmentsCount: number;
  currencyPartitions: ProfitabilityCurrencyPartitionDto[];
  dailyTrends: ProfitabilityDailyTrendPointDto[];
  metricDefinitions: Record<string, string>;
}

export interface ClientProfitabilityRowDto {
  rankWithinCurrency: number;
  clientId: string;
  clientCode: string;
  clientName: string;
  currencyCode: string;
  operatingRevenue: number | null;
  storageRevenue: number | null;
  handlingRevenue: number | null;
  freightRevenue: number | null;
  vasRevenue: number | null;
  directAttributableCost: number | null;
  allocatedSharedCost: number | null;
  totalAuthoritativeCost: number | null;
  separatelyTrackedEstimatedCost: number | null;
  authoritativeContribution: number | null;
  contributionMarginPercent: number | null;
  partialContributionMarginPercent?: number | null;
  hasRevenueEvidence?: boolean;
  hasAuthoritativeCostEvidence?: boolean;
  unattributedInvoiceRevenue?: number | null;
  unattributedRevenueAdjustment?: number | null;
  segmentClassification: string;
  valuationCompleteness: string;
  missingEvidenceNotes: string[];
}

export interface ClientProfitabilityCurrencyGroupDto {
  currencyCode: string;
  clientCount: number;
  clients: ClientProfitabilityRowDto[];
}

export interface ServiceCategoryProfitabilityRowDto {
  serviceCategory: string;
  currencyCode: string;
  activityCount: number;
  operatingRevenue: number | null;
  directCost: number | null;
  allocatedCost: number | null;
  contribution: number | null;
  contributionMarginPercent: number | null;
  partialContributionMarginPercent?: number | null;
  costProvenance: string;
}

export interface ClientServiceProfitabilityDto {
  facilityId: string | null;
  clientId: string | null;
  startDateUtc: string;
  endDateUtc: string;
  calculatedAtUtc: string;
  isMixedCurrency: boolean;
  currencyGroups: ClientProfitabilityCurrencyGroupDto[];
  serviceBreakdowns: ServiceCategoryProfitabilityRowDto[];
}

export interface CostDriverComponentDto {
  activityCategory: string;
  costType: string;
  valuationBasis: string;
  currencyCode: string | null;
  amount: number | null;
  recordCount: number;
  sourceEvidence: string;
}

export interface SharedCostClientAllocationLineDto {
  clientId: string;
  clientCode: string;
  clientName: string;
  driverQuantity: number;
  sharePercent: number;
  assignedAmount: number;
}

export interface SharedCostAllocationPoolDto {
  sourceCostPool: string;
  policyIdentity: string;
  policyVersion?: number;
  policyEffectiveFromUtc?: string;
  allocationBasis?: string;
  allocationDriver: string;
  driverUnit?: string;
  currencyCode: string;
  currencyMinorUnits?: number;
  dateUtc?: string;
  totalPoolAmount: number;
  totalAllocatedAmount: number;
  unallocatedAmount: number;
  conservationResidual: number;
  isConservationVerified: boolean;
  allocationDenominator: number;
  calculationPeriod: string;
  clientAllocations: SharedCostClientAllocationLineDto[];
}

export interface CostToServeAnalysisDto {
  facilityId: string | null;
  clientId: string | null;
  startDateUtc: string;
  endDateUtc: string;
  calculatedAtUtc: string;
  costComponents: CostDriverComponentDto[];
  allocationPools: SharedCostAllocationPoolDto[];
  excludedNonCostNotes: string[];
}

export interface RevenueReconciliationCurrencyRowDto {
  currencyCode: string;
  issuedInvoiceCount: number;
  draftInvoiceCount: number;
  voidedInvoiceCount: number;
  creditNoteCount: number;
  unresolvedTaxCreditNotesCount?: number;
  unbilledRatedActivityCount: number;
  invoicedActivityExcludedFromUnbilledCount: number;
  postedInvoiceSubtotalRevenue: number;
  creditNotesDeducted: number;
  creditNotesTaxReversed?: number;
  unresolvedTaxCreditNotesAmount?: number;
  netOperatingRevenue: number;
  taxCollectedExcluded: number;
  grossInvoicedTotalWithTax: number;
  unbilledRatedActivityRevenue: number;
  draftInvoiceSubtotalExcluded: number;
  voidedInvoiceSubtotalExcluded: number;
  disputedInvoiceSubtotal: number;
  paymentsReceivedNotNewRevenue: number;
  outstandingReceivablesBalance: number;
}

export interface ValuationCoverageCategoryDto {
  category: string;
  status: string;
  authoritativeRecordCount: number;
  estimatedRecordCount: number;
  missingOrInvalidCurrencyCount: number;
  notes: string;
}

export interface ProfitabilityReconciliationDto {
  facilityId: string | null;
  clientId: string | null;
  startDateUtc: string;
  endDateUtc: string;
  calculatedAtUtc: string;
  revenueRecognitionBasis: string;
  currencyReconciliations: RevenueReconciliationCurrencyRowDto[];
  coverageMatrix: ValuationCoverageCategoryDto[];
  antiDoubleCountingNote: string;
}

export interface ProfitabilityRecalculationResultDto {
  facilityId: string;
  startDateUtc: string;
  endDateUtc: string;
  calculatedAtUtc: string;
  invoicesEvaluated: number;
  creditNotesEvaluated: number;
  carrierCostRecordsEvaluated: number;
  workforceSummariesEvaluated: number;
  dailySummariesRebuilt: number;
  currencyPartitionsRebuilt?: number;
  allocationPolicyIdentity?: string;
  allocationPolicyVersion?: number;
  status: string;
}

function buildQuery(params: Record<string, string | null | undefined>): string {
  const sp = new URLSearchParams();
  Object.entries(params).forEach(([k, v]) => {
    if (v !== null && v !== undefined && v !== '') {
      sp.set(k, v);
    }
  });
  const q = sp.toString();
  return q ? `?${q}` : '';
}

export async function getProfitabilityOverview(
  params: {
    startDateUtc: string;
    endDateUtc: string;
    facilityId?: string | null;
    clientId?: string | null;
    reportingCurrency?: string | null;
  },
  signal?: AbortSignal,
): Promise<ProfitabilityOverviewDto> {
  const qs = buildQuery({
    startDateUtc: params.startDateUtc,
    endDateUtc: params.endDateUtc,
    facilityId: params.facilityId,
    clientId: params.clientId,
    reportingCurrency: params.reportingCurrency,
  });
  return apiClient<ProfitabilityOverviewDto>(`/api/v1/analytics/profitability/overview${qs}`, { signal });
}

export async function getClientServiceProfitability(
  params: {
    startDateUtc: string;
    endDateUtc: string;
    facilityId?: string | null;
    clientId?: string | null;
  },
  signal?: AbortSignal,
): Promise<ClientServiceProfitabilityDto> {
  const qs = buildQuery({
    startDateUtc: params.startDateUtc,
    endDateUtc: params.endDateUtc,
    facilityId: params.facilityId,
    clientId: params.clientId,
  });
  return apiClient<ClientServiceProfitabilityDto>(`/api/v1/analytics/profitability/clients${qs}`, { signal });
}

export async function getCostToServeAnalysis(
  params: {
    startDateUtc: string;
    endDateUtc: string;
    facilityId?: string | null;
    clientId?: string | null;
  },
  signal?: AbortSignal,
): Promise<CostToServeAnalysisDto> {
  const qs = buildQuery({
    startDateUtc: params.startDateUtc,
    endDateUtc: params.endDateUtc,
    facilityId: params.facilityId,
    clientId: params.clientId,
  });
  return apiClient<CostToServeAnalysisDto>(`/api/v1/analytics/profitability/cost-to-serve${qs}`, { signal });
}

export async function getProfitabilityReconciliation(
  params: {
    startDateUtc: string;
    endDateUtc: string;
    facilityId?: string | null;
    clientId?: string | null;
  },
  signal?: AbortSignal,
): Promise<ProfitabilityReconciliationDto> {
  const qs = buildQuery({
    startDateUtc: params.startDateUtc,
    endDateUtc: params.endDateUtc,
    facilityId: params.facilityId,
    clientId: params.clientId,
  });
  return apiClient<ProfitabilityReconciliationDto>(`/api/v1/analytics/profitability/reconciliation${qs}`, { signal });
}

export async function recalculateProfitability(payload: {
  facilityId: string;
  startDateUtc: string;
  endDateUtc: string;
}): Promise<ProfitabilityRecalculationResultDto> {
  return apiClient<ProfitabilityRecalculationResultDto>('/api/v1/analytics/profitability/recalculate', {
    method: 'POST',
    body: JSON.stringify(payload),
  });
}

export function formatMoney(amount: number | null | undefined, currencyCode?: string | null): string {
  if (amount === null || amount === undefined || Number.isNaN(amount)) {
    return 'Unavailable';
  }
  const formatted = amount.toLocaleString(undefined, {
    minimumFractionDigits: 2,
    maximumFractionDigits: 2,
  });
  return currencyCode ? `${currencyCode} ${formatted}` : formatted;
}

export function formatPercent(value: number | null | undefined): string {
  if (value === null || value === undefined || Number.isNaN(value)) {
    return 'Unavailable';
  }
  return `${value.toFixed(2)}%`;
}

export { getTransportationClients as getProfitabilityClients };
