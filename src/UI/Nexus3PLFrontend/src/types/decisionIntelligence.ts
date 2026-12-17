export interface LaborDecisionDto {
  facilityId: string;
  observedAtUtc: string;
  historyStartUtc: string;
  historyEndUtc: string;
  openTasks: number;
  unassignedTasks: number;
  remainingUnits: number;
  historicalExecutions: number;
  observedUnits: number;
  observedLaborHours: number;
  unitsPerLaborHour?: number | null;
  estimatedLaborHoursToClear?: number | null;
  recommendations: string[];
  basis: string;
}

export interface CarrierDecisionCandidateDto {
  carrierCode: string;
  sampleSize: number;
  isStatisticallyReliable: boolean;
  onTimeDeliveryRatePercent?: number | null;
  averageTransitDays?: number | null;
  rank?: number | null;
  explanation: string;
}

export interface CarrierDecisionDto {
  startDateUtc: string;
  endDateUtc: string;
  clientId?: string | null;
  facilityId?: string | null;
  serviceLevel?: string | number | null;
  candidates: CarrierDecisionCandidateDto[];
  basis: string;
}

export interface DecisionDomainStatusDto {
  domain: string;
  accessStatus: string;
  evidenceStatus: string;
  lastObservedAtUtc?: string | null;
  recommendationCount: number;
  limitationNote?: string | null;
}

export interface DecisionRecommendationDto {
  recommendationId: string;
  domain: string;
  priority: string;
  evidenceStatus: string;
  title: string;
  summary: string;
  recommendedAction: string;
  calculationBasis: string;
  evidenceReference: string;
  facilityId?: string | null;
  facilityCode?: string | null;
  facilityTimezone: string;
  facilityLocalDate: string;
  clientId?: string | null;
  currencyCode?: string | null;
  observedAtUtc: string;
  drilldownRoute: string;
}

export interface DecisionOverviewSummaryDto {
  totalRecommendations: number;
  criticalCount: number;
  highCount: number;
  mediumCount: number;
  lowCount: number;
  authorizedDomainsCount: number;
  restrictedDomainsCount: number;
  insufficientEvidenceDomainsCount: number;
}

export interface ConsolidatedDecisionOverviewDto {
  facilityId?: string | null;
  facilityCode?: string | null;
  facilityTimezone: string;
  facilityLocalDate: string;
  clientId?: string | null;
  startDateUtc: string;
  endDateUtc: string;
  evaluatedAtUtc: string;
  freshnessStatus: string | number;
  overallReadinessStatus: string;
  isAdvisoryOnly: boolean;
  advisoryDisclaimer: string;
  summary: DecisionOverviewSummaryDto;
  domainStatuses: DecisionDomainStatusDto[];
  recommendations: DecisionRecommendationDto[];
  laborPreview?: LaborDecisionDto | null;
  carrierBenchmarks?: CarrierDecisionDto | null;
}
