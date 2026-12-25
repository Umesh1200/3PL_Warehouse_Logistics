import { apiClient, RequestOptions } from './apiClient';

// ── Space Utilization DTOs ───────────────────────────────────────────────────

export interface AisleSpaceUtilizationDto {
  aisleCode: string;
  locationsCount: number;
  racksCount: number;
  usableCbm: number;
  occupiedCbm: number;
  availableCbm: number;
  cubeUtilizationPercent: number;
  usablePalletPositions: number;
  occupiedPalletPositions: number;
  palletOccupancyPercent: number;
  overCapacityLocationsCount: number;
}

export interface ZoneSpaceUtilizationDto {
  zoneId?: string | null;
  zoneCode: string;
  zoneName: string;
  totalLocationsCount: number;
  activeLocationsCount: number;
  blockedLocationsCount: number;
  usableCbm: number;
  occupiedCbm: number;
  availableCbm: number;
  cubeUtilizationPercent: number;
  usablePalletPositions: number;
  occupiedPalletPositions: number;
  availablePalletPositions: number;
  palletOccupancyPercent: number;
  overCapacityLocationsCount: number;
  underutilizedLocationsCount: number;
  spaceClassification: string | number;
  aisleBreakdowns: AisleSpaceUtilizationDto[];
}

export interface FacilitySpaceUtilizationSummaryDto {
  facilityId: string;
  asOfDateUtc: string;
  totalLocationsCount: number;
  activeLocationsCount: number;
  blockedLocationsCount: number;
  emptyLocationsCount: number;
  underutilizedLocationsCount: number;
  optimalLocationsCount: number;
  nearCapacityLocationsCount: number;
  overCapacityLocationsCount: number;
  mixedSkuLocationsCount: number;
  totalPhysicalCbm: number;
  totalUsableCbm: number;
  totalOccupiedCbm: number;
  totalAvailableCbm: number;
  cubeFillPercent: number;
  totalOverCapacityExcessCbm: number;
  totalPhysicalPalletPositions: number;
  totalUsablePalletPositions: number;
  totalOccupiedPalletPositions: number;
  totalAvailablePalletPositions: number;
  palletOccupancyPercent: number;
  totalMaxWeightKg: number;
  totalOccupiedWeightKg: number;
  weightUtilizationPercent: number;
  weightConstrainedLocationsCount: number;
  occupiedCbmAvailable: number;
  occupiedCbmAllocated: number;
  occupiedCbmReserved: number;
  occupiedCbmQuarantined: number;
  occupiedCbmDamaged: number;
  occupiedCbmOnHold: number;
  missingDimensionsCount: number;
  unavailableCapacityLocationsCount?: number;
  facilityTimezone?: string | null;
  facilityLocalDate?: string | null;
  lastRefreshedAtUtc?: string | null;
  zoneBreakdowns: ZoneSpaceUtilizationDto[];
}

export interface LocationSpaceUtilizationDto {
  locationId: string;
  facilityId: string;
  zoneId?: string | null;
  locationCode: string;
  locationType: string | number;
  snapshotDateUtc: string;
  aisleCode?: string | null;
  rackCode?: string | null;
  shelfLevel?: number | null;
  binNumber?: number | null;
  xCoord?: number | null;
  yCoord?: number | null;
  zCoord?: number | null;
  physicalCubicMeters: number;
  usableCapacityFactor: number;
  usableCubicMeters: number;
  occupiedCubicMeters: number;
  availableCubicMeters: number;
  cubeUtilizationPercent: number;
  physicalPalletPositions: number;
  usablePalletPositions: number;
  occupiedPalletPositions: number;
  availablePalletPositions: number;
  palletOccupancyPercent: number;
  isBlocked: boolean;
  blockReason?: string | null;
  maxWeightKg: number;
  occupiedWeightKg: number;
  weightUtilizationPercent: number;
  isWeightConstrained: boolean;
  isOverCapacity: boolean;
  overCapacityExcessCbm: number;
  distinctSkuCount: number;
  totalUnitsStored: number;
  isMixedSkuLocation: boolean;
  hasMissingDimensionsFallback: boolean;
  isCapacityUnavailable?: boolean;
  unitsAvailable: number;
  unitsAllocated: number;
  unitsReserved: number;
  unitsQuarantined: number;
  unitsDamaged: number;
  unitsOnHold: number;
  spaceClassification: string | number;
}

export interface OverCapacityAlertDto {
  locationId: string;
  locationCode: string;
  zoneId?: string | null;
  locationType: string | number;
  cubeUtilizationPercent: number;
  palletOccupancyPercent: number;
  weightUtilizationPercent: number;
  usableCbm: number;
  occupiedCbm: number;
  excessCbm: number;
  isWeightConstrained: boolean;
  distinctSkuCount: number;
}

export interface SpaceUtilizationSnapshotRefreshResultDto {
  facilityId: string;
  snapshotDateUtc: string;
  facilityTimezone: string;
  facilityLocalDate: string;
  locationsProcessed: number;
  occupiedLocationsCount: number;
  overCapacityLocationsCount: number;
  blockedLocationsCount: number;
  missingDimensionsLocationsCount: number;
  unavailableCapacityLocationsCount: number;
  refreshedAtUtc: string;
}

export interface SpaceUtilizationHistoryPointDto {
  snapshotDateUtc: string;
  totalLocationsCount: number;
  occupiedLocationsCount: number;
  overCapacityLocationsCount: number;
  blockedLocationsCount: number;
  missingDimensionsLocationsCount: number;
  cubeFillPercent: number;
  weightUtilizationPercent: number;
  palletOccupancyPercent: number;
}

// ── Slotting Optimization & 2D Geometric Packing DTOs ────────────────────────

export interface SlottingPolicyDto {
  id: string;
  facilityId?: string | null;
  clientId?: string | null;
  zoneId?: string | null;
  name: string;
  description?: string | null;
  primaryGoal: string | number;
  secondaryGoal?: string | number | null;
  goldenZoneMinZMeters: number;
  goldenZoneMaxZMeters: number;
  goldenZoneShelfLevels: string;
  targetClassAPickFace: boolean;
  targetClassBIntermediate: boolean;
  targetClassCReserve: boolean;
  protectDeadStockFromUnnecessaryRelocation: boolean;
  maxRelocationsPerBatch: number;
  minLaborSavingsUsd: number;
  estimatedRelocationLaborMinutes: number;
  laborHourlyRateUsd: number;
  disruptionPenaltyWeight: number;
  weightTravelDistance: number;
  weightErgonomics: number;
  weightPickDensity: number;
  weightAbcAffinity: number;
  weightVelocityAffinity: number;
  weightCubeFill: number;
  weightProductAffinity: number;
  weightFinancialBenefit: number;
  weightOperationalUrgency: number;
  weightPlacementSuitability: number;
  weightDisruptionPenalty: number;
  negativeNetBenefitPolicy: string;
  urgencyThresholdForNegativeBenefit: number;
  targetMonthlySavingsUsd: number;
  maxAcceptableRelocationCostUsd: number;
  handlingCostPerUnitUsd: number;
  heavyHandlingSurchargePerTierUsd: number;
  baseDisruptionCostUsd: number;
  goldenZoneOpportunityGainUsd: number;
  amortizationMonths: number;
  maxProjectionAgeDays: number;
  version: number;
  effectiveFromUtc: string;
  effectiveToUtc?: string | null;
  isActive: boolean;
  maxAcceptableDisruptionCostUsd?: number;
  useTotalRelocationCostForDisruptionPenalty?: boolean;
  currencyCode?: string | null;
  economicCostBasis?: string | null;
  hasExplicitEconomicRates?: boolean | null;
}

export interface SlottingConstraintEvaluationDto {
  constraintType: string | number;
  severity: string | number;
  isSatisfied: boolean;
  description: string;
  violationDetail?: string | null;
  penaltyScore: number;
}

export interface SlottingCompatibilityResultDto {
  skuId: string;
  sku: string;
  locationId: string;
  locationCode: string;
  isPhysicallyFeasible: boolean;
  isOperationallyFeasible: boolean;
  isOverallCompatible: boolean;
  calculatedSuitabilityScore: number;
  ergonomicScore: number;
  abcAffinityScore: number;
  velocityAffinityScore: number;
  pickDensityScore: number;
  travelDistanceSavingsScore: number;
  coLocationAffinityScore: number;
  effectiveAbcClass: string;
  effectiveVelocityCategory: string;
  velocityTrend: string;
  isProjectionStaleOrMissing: boolean;
  classificationSource: string;
  projectionCalculatedAtUtc?: string | null;
  projectionAgeDays?: number | null;
  priorityResolutionExplanation?: string | null;
  abcProvenanceNote?: string | null;
  valuationStatus?: string | null;
  isUnrankedMonetary?: boolean;
  constraintEvaluations: SlottingConstraintEvaluationDto[];
  violatedHardConstraints: string[];
  violatedSoftPreferences: string[];
}

export interface GeometricPlacementRectDto {
  itemId: string;
  sku: string;
  quantity: number;
  xCoordCm: number;
  yCoordCm: number;
  lengthCm: number;
  widthCm: number;
  heightCm: number;
  footprintLengthCm: number;
  footprintWidthCm: number;
  orientation: string;
  verticalTierCount: number;
  isExistingPhysicalStock: boolean;
}

export interface GeometricPackingEvaluationDto {
  skuId: string;
  sku: string;
  locationId: string;
  locationCode: string;
  quantity: number;
  isGeometryAvailable: boolean;
  unavailableReason?: string | null;
  locationLengthCm?: number | null;
  locationWidthCm?: number | null;
  locationHeightCm?: number | null;
  itemLengthCm?: number | null;
  itemWidthCm?: number | null;
  itemHeightCm?: number | null;
  allowPlanarRotation: boolean;
  stackabilityFactor: number;
  canFit: boolean;
  selectedOrientation: string;
  rejectionReason?: string | null;
  existingPlacements: GeometricPlacementRectDto[];
  candidatePlacements: GeometricPlacementRectDto[];
  totalSurfaceAreaCm2: number;
  occupiedAreaCm2: number;
  candidateAreaCm2: number;
  unusedAreaCm2: number;
  surfaceUtilizationPercent: number;
  scopeDisclaimer: string;
}

export interface SkuLocationSuitabilityScoreDto {
  locationId: string;
  locationCode: string;
  zoneCode?: string | null;
  compositeSuitabilityScore: number;
  ergonomicScore: number;
  abcAffinityScore: number;
  velocityAffinityScore: number;
  pickDensityScore: number;
  travelDistanceSavingsScore: number;
  coLocationAffinityScore: number;
  isPhysicallyFeasible: boolean;
  isOperationallyFeasible: boolean;
  isOverallCompatible: boolean;
  estimatedRoundTripTravelSavedMeters: number;
  estimatedMonthlyNetSavingsUsd: number;
  currencyCode?: string | null;
  economicEvaluationStatus?: string | null;
  economicEvaluationReason?: string | null;
  violatedHardConstraints: string[];
  violatedSoftPreferences: string[];
}

export interface SkuSuitabilityProfileDto {
  itemId: string;
  sku: string;
  description: string;
  currentLocationId: string;
  currentLocationCode: string;
  abcClass: string | number;
  velocityCategory: string | number;
  velocityTrend: string;
  dailyDemandVelocity: number;
  pickFrequencyPerDay: number;
  isProjectionStaleOrMissing: boolean;
  classificationSource: string;
  projectionCalculatedAtUtc?: string | null;
  projectionAgeDays?: number | null;
  abcProvenanceNote?: string | null;
  valuationStatus?: string | null;
  currencyCode?: string | null;
  isUnrankedMonetary?: boolean;
  candidateLocations: SkuLocationSuitabilityScoreDto[];
}

export interface SlottingSuitabilityMatrixDto {
  facilityId: string;
  policyId: string;
  policyVersion: number;
  evaluatedAtUtc: string;
  skuProfiles: SkuSuitabilityProfileDto[];
}

export interface SlottingBatchSummaryDto {
  batchId: string;
  batchNumber: string;
  facilityId: string;
  clientId?: string | null;
  policyId: string;
  policyName: string;
  status: string | number;
  snapshotDateUtc: string;
  totalProposedMoves: number;
  approvedMovesCount: number;
  rejectedMovesCount: number;
  estimatedMonthlyNetSavingsUsd: number;
  averageSuitabilityScore: number;
  approvedBy?: string | null;
  approvedAtUtc?: string | null;
  notes?: string | null;
  currencyCode?: string | null;
  economicEvaluationStatus?: string | null;
  economicEvaluationReason?: string | null;
}

export interface PrioritizedRelocationRecommendationDto {
  recommendationId: string;
  itemId: string;
  itemSku: string;
  clientId: string;
  currentLocationId: string;
  currentLocationCode: string;
  proposedLocationId: string;
  proposedLocationCode: string;
  quantity: number;
  grossMonthlySavingsUsd: number;
  handlingCostUsd: number;
  movementCostUsd: number;
  disruptionCostUsd: number;
  totalRelocationCostUsd: number;
  amortizedMonthlyCostUsd: number;
  netMonthlyBenefitUsd: number;
  urgencyScore: number;
  urgencyReason: string;
  suitabilityScore: number;
  disruptionPenaltyScore: number;
  disruptionMitigationScore: number;
  priorityScore: number;
  disruptionLevel: string;
  isOperationallyFeasible: boolean;
  rankingRank: number;
  reasonCode: string;
  currencyCode?: string | null;
  economicEvaluationStatus?: string | null;
  economicEvaluationReason?: string | null;
  abcProvenanceNote?: string | null;
  violatedConstraints: string[];
}

export interface RelocationPrioritizationResultDto {
  batchId: string;
  batchNumber: string;
  facilityId: string;
  clientId?: string | null;
  policyId: string;
  policyName: string;
  evaluatedAtUtc: string;
  totalCandidatesEvaluated: number;
  feasibleCandidatesCount: number;
  disqualifiedNegativeBenefitCount: number;
  highUrgencyNegativeBenefitCount: number;
  totalProjectedGrossMonthlySavingsUsd: number;
  totalProjectedOneTimeRelocationCostUsd: number;
  totalProjectedNetMonthlyBenefitUsd: number;
  physicalInventoryTransfersTriggered: number;
  ledgerMutationsOccurred: number;
  currencyCode?: string | null;
  economicEvaluationStatus?: string | null;
  economicEvaluationReason?: string | null;
  facilityTimezone?: string | null;
  facilityLocalDate?: string | null;
  prioritizedRecommendations: PrioritizedRelocationRecommendationDto[];
}

export interface LocationComparisonDetailDto {
  locationId: string;
  locationCode: string;
  zoneCode: string;
  zoneType: string | number;
  shelfLevel: number;
  zCoord: number;
  distanceToDockMeters: number;
  isInGoldenZone: boolean;
  occupiedWeightKg: number;
  maxWeightKg: number;
  weightUtilizationPercent: number;
  occupiedVolumeCm3: number;
  maxVolumeCm3: number;
  volumeUtilizationPercent: number;
}

export interface SlottingRecommendationDetailDto {
  recommendationId: string;
  batchId: string;
  batchNumber: string;
  itemId: string;
  itemSku: string;
  itemDescription?: string | null;
  clientId: string;
  quantity: number;
  status: string | number;
  rejectionReason?: string | null;
  reasonCode: string;
  isOperationallyFeasible: boolean;
  isHardConstraintViolated: boolean;
  violatedConstraints: string[];
  suitabilityScore: number;
  ergonomicScore: number;
  abcAffinityScore: number;
  velocityAffinityScore: number;
  pickDensityScore: number;
  travelDistanceDeltaMeters: number;
  productAffinityScore: number;
  urgencyScore: number;
  urgencyReason: string;
  velocityMismatchScore: number;
  goldenZoneCongestionScore: number;
  seasonalDemandScore: number;
  ergonomicHazardScore: number;
  grossMonthlySavingsUsd: number;
  handlingCostUsd: number;
  movementCostUsd: number;
  disruptionCostUsd: number;
  totalRelocationCostUsd: number;
  amortizedMonthlyCostUsd: number;
  netMonthlyBenefitUsd: number;
  disruptionPenaltyScore: number;
  disruptionMitigationScore: number;
  priorityScore: number;
  disruptionLevel: string;
  currencyCode?: string | null;
  economicEvaluationStatus?: string | null;
  economicEvaluationReason?: string | null;
  abcProvenanceNote?: string | null;
  currentLocation: LocationComparisonDetailDto;
  proposedLocation: LocationComparisonDetailDto;
}

export interface RelocationApprovalResultDto {
  batchId: string;
  status: string | number;
  approvedCount: number;
  rejectedCount: number;
  skippedCount: number;
  physicalInventoryTransfersTriggered: number;
  ledgerMutationsOccurred: number;
  processedAtUtc: string;
  approvedBy?: string | null;
  message: string;
}

// ── Product Affinity & Clustering DTOs ───────────────────────────────────────

export interface ProductAffinityPolicyDto {
  id: string;
  facilityId?: string | null;
  clientId?: string | null;
  name: string;
  description?: string | null;
  analysisWindowDays: number;
  minOrderCount: number;
  minCoOccurrenceCount: number;
  minSupport: number;
  minConfidence: number;
  minLift: number;
  minClusterLift: number;
  maxClusterSize: number;
  weightProductAffinity: number;
  includeUnassignedFacilityOrders: boolean;
  seasonalStartDateUtc?: string | null;
  seasonalEndDateUtc?: string | null;
  isActive: boolean;
  version: number;
  alphaFdr: number;
}

export interface ProductAffinityPairDto {
  id: string;
  clientId: string;
  facilityId: string;
  miningBatchId?: string | null;
  itemAId: string;
  itemASku: string;
  itemBId: string;
  itemBSku: string;
  totalOrdersEvaluated: number;
  itemAOrderCount: number;
  itemBOrderCount: number;
  coOccurrenceCount: number;
  support: number;
  itemASupport: number;
  itemBSupport: number;
  confidenceAtoB: number;
  confidenceBtoA: number;
  maxConfidence: number;
  kulczynskiMeasure: number;
  lift: number;
  chiSquareStatistic?: number | null;
  minExpectedCellFrequency?: number | null;
  hasYatesCorrection: boolean;
  pValue?: number | null;
  isStatisticallySignificant: boolean;
  windowStartUtc: string;
  windowEndUtc: string;
  calculatedAtUtc: string;
}

export interface ProductAffinityClusterMemberDto {
  id: string;
  clusterId: string;
  itemId: string;
  sku: string;
  isAnchor: boolean;
  withinClusterDegree: number;
  averageWithinClusterLift: number;
}

export interface ProductAffinityClusterDto {
  id: string;
  clientId: string;
  facilityId: string;
  miningBatchId?: string | null;
  clusterCode: string;
  primaryAnchorItemId: string;
  primaryAnchorSku: string;
  itemCount: number;
  averageLift: number;
  maxLift: number;
  windowStartUtc: string;
  windowEndUtc: string;
  calculatedAtUtc: string;
  members: ProductAffinityClusterMemberDto[];
}

export interface ProductAffinityMiningRunProvenanceDto {
  runId: string;
  miningBatchId: string;
  facilityId: string;
  clientId: string;
  policyId?: string | null;
  policyName: string;
  policyVersion: number;
  windowStartUtc: string;
  windowEndUtc: string;
  analysisWindowDays: number;
  effectiveAlphaFdr: number;
  minOrderCount: number;
  minCoOccurrenceCount: number;
  minSupport: number;
  minConfidence: number;
  minLift: number;
  minClusterLift: number;
  maxClusterSize: number;
  totalQualifyingOrders: number;
  candidatePairsEvaluated: number;
  significantPairsCount: number;
  clustersFormedCount: number;
  outcomeStatus: string;
  outcomeReason?: string | null;
  methodologyNote: string;
  calculatedAtUtc: string;
  isPersistedAsActive: boolean;
  activePolicyAlphaFdr?: number | null;
  isStale: boolean;
  staleReason?: string | null;
}

export interface ProductAffinityPairsPageDto {
  facilityId: string;
  clientId?: string | null;
  items: ProductAffinityPairDto[];
  totalCount: number;
  page: number;
  pageSize: number;
  effectivePolicy?: ProductAffinityPolicyDto | null;
  lastMinedAtUtc?: string | null;
  totalQualifyingOrders: number;
  isInsufficientEvidence: boolean;
  insufficientEvidenceReason?: string | null;
  methodologyNote: string;
  lastRunStatus?: string;
  lastRunCalculatedAtUtc?: string | null;
  lastRunOutcomeReason?: string | null;
  isStale?: boolean;
  staleReason?: string | null;
  persistedAlphaFdr?: number | null;
  activePolicyAlphaFdr?: number | null;
  persistedRunProvenance?: ProductAffinityMiningRunProvenanceDto | null;
  clientRunProvenances?: ProductAffinityMiningRunProvenanceDto[];
}

export interface ProductAffinityClustersResponseDto {
  facilityId: string;
  clientId?: string | null;
  clusters: ProductAffinityClusterDto[];
  effectivePolicy?: ProductAffinityPolicyDto | null;
  lastMinedAtUtc?: string | null;
  totalQualifyingOrders: number;
  isInsufficientEvidence: boolean;
  insufficientEvidenceReason?: string | null;
  methodologyNote: string;
  lastRunStatus?: string;
  lastRunCalculatedAtUtc?: string | null;
  lastRunOutcomeReason?: string | null;
  isStale?: boolean;
  staleReason?: string | null;
  persistedAlphaFdr?: number | null;
  activePolicyAlphaFdr?: number | null;
  persistedRunProvenance?: ProductAffinityMiningRunProvenanceDto | null;
  clientRunProvenances?: ProductAffinityMiningRunProvenanceDto[];
}

export interface ProductAffinityMiningResultDto {
  miningBatchId: string;
  facilityId: string;
  clientId: string;
  evaluatedAtUtc: string;
  windowStartUtc: string;
  windowEndUtc: string;
  totalOrdersScanned: number;
  totalQualifyingOrders: number;
  totalUniqueItems: number;
  totalCandidatePairs: number;
  statisticallySignificantPairsCount: number;
  clustersFormedCount: number;
  sampleSizeSufficient: boolean;
  statusMessage: string;
  alphaFdrUsed: number;
  methodologyNote: string;
  significantPairs: ProductAffinityPairDto[];
  clusters: ProductAffinityClusterDto[];
}

function buildQuery(params: Record<string, string | number | boolean | undefined | null>): string {
  const sp = new URLSearchParams();
  Object.entries(params).forEach(([k, v]) => {
    if (v !== undefined && v !== null && v !== '') {
      sp.set(k, String(v));
    }
  });
  const qs = sp.toString();
  return qs ? `?${qs}` : '';
}

function getOpts(signal?: AbortSignal): RequestOptions | undefined {
  return signal ? { method: 'GET', signal } : undefined;
}

function postOpts(body: unknown, signal?: AbortSignal): RequestOptions {
  return {
    method: 'POST',
    body: JSON.stringify(body),
    ...(signal ? { signal } : {}),
  };
}

export const slottingIntelligenceApi = {
  // ── Space Utilization ──────────────────────────────────────────────────────
  getSpaceSummary: (facilityId: string, asOfDateUtc?: string, signal?: AbortSignal) =>
    apiClient<FacilitySpaceUtilizationSummaryDto>(
      `/api/v1/analytics/space-utilization/facility/${facilityId}/summary${buildQuery({ asOfDateUtc })}`,
      getOpts(signal)
    ),

  getSpaceLocations: (facilityId: string, asOfDateUtc?: string, zoneId?: string, signal?: AbortSignal) =>
    apiClient<LocationSpaceUtilizationDto[]>(
      `/api/v1/analytics/space-utilization/facility/${facilityId}/locations${buildQuery({ asOfDateUtc, zoneId })}`,
      getOpts(signal)
    ),

  getOverCapacityAlerts: (facilityId: string, asOfDateUtc?: string, signal?: AbortSignal) =>
    apiClient<OverCapacityAlertDto[]>(
      `/api/v1/analytics/space-utilization/facility/${facilityId}/alerts/over-capacity${buildQuery({ asOfDateUtc })}`,
      getOpts(signal)
    ),

  getSpaceHistory: (facilityId: string, days = 30, signal?: AbortSignal) =>
    apiClient<SpaceUtilizationHistoryPointDto[]>(
      `/api/v1/analytics/space-utilization/facility/${facilityId}/history${buildQuery({ days })}`,
      getOpts(signal)
    ),

  refreshSpaceSnapshots: (facilityId: string, asOfDateUtc?: string) =>
    apiClient<SpaceUtilizationSnapshotRefreshResultDto>(
      `/api/v1/analytics/space-utilization/facility/${facilityId}/refresh${buildQuery({ asOfDateUtc })}`,
      postOpts({})
    ),

  // ── Slotting Analysis, Compatibility & 2D Geometric Packing ────────────────
  getActivePolicy: (facilityId: string, clientId?: string, signal?: AbortSignal) =>
    apiClient<SlottingPolicyDto>(
      `/api/v1/analytics/slotting/facility/${facilityId}/active-policy${buildQuery({ clientId })}`,
      getOpts(signal)
    ),

  generateSuitabilityMatrix: (
    body: { facilityId: string; clientId?: string | null; policyId?: string | null },
    signal?: AbortSignal
  ) =>
    apiClient<SlottingSuitabilityMatrixDto>(
      '/api/v1/analytics/slotting/suitability-matrix',
      postOpts(body, signal)
    ),

  evaluateCompatibility: (
    skuId: string,
    locationId: string,
    quantity?: number,
    signal?: AbortSignal
  ) =>
    apiClient<SlottingCompatibilityResultDto>(
      `/api/v1/analytics/slotting/evaluate-compatibility${buildQuery({ skuId, locationId, quantity })}`,
      getOpts(signal)
    ),

  evaluateGeometricPacking: (
    skuId: string,
    locationId: string,
    quantity?: number,
    signal?: AbortSignal
  ) =>
    apiClient<GeometricPackingEvaluationDto>(
      `/api/v1/analytics/slotting/geometric-packing${buildQuery({ skuId, locationId, quantity })}`,
      getOpts(signal)
    ),

  // ── Simulations & Relocation Recommendations ───────────────────────────────
  getFacilityBatches: (facilityId: string, clientId?: string, limit = 20, signal?: AbortSignal) =>
    apiClient<SlottingBatchSummaryDto[]>(
      `/api/v1/analytics/slotting/facility/${facilityId}/batches${buildQuery({ clientId, limit })}`,
      getOpts(signal)
    ),

  prioritizeRelocations: (body: {
    facilityId: string;
    clientId?: string | null;
    policyId?: string | null;
    shiftType?: string;
    maxMoves?: number;
    notes?: string;
  }) =>
    apiClient<RelocationPrioritizationResultDto>(
      '/api/v1/analytics/slotting/relocations/prioritize',
      postOpts(body)
    ),

  getPrioritizedPlan: (batchId: string, signal?: AbortSignal) =>
    apiClient<RelocationPrioritizationResultDto>(
      `/api/v1/analytics/slotting/relocations/${batchId}`,
      getOpts(signal)
    ),

  inspectRecommendation: (recommendationId: string, signal?: AbortSignal) =>
    apiClient<SlottingRecommendationDetailDto>(
      `/api/v1/analytics/slotting/recommendations/${recommendationId}/inspect`,
      getOpts(signal)
    ),

  submitBatchForReview: (batchId: string) =>
    apiClient<RelocationApprovalResultDto>(
      `/api/v1/analytics/slotting/relocations/${batchId}/submit-review`,
      postOpts({})
    ),

  approveOrRejectPlan: (body: {
    batchId: string;
    approvedRecommendationIds: string[];
    rejectedRecommendationIds: string[];
    rejectionReasonsByRecommendationId?: Record<string, string>;
    approvalNotes?: string;
  }) =>
    apiClient<RelocationApprovalResultDto>(
      '/api/v1/analytics/slotting/relocations/approve',
      postOpts(body)
    ),

  cancelBatch: (batchId: string, reason: string) =>
    apiClient<RelocationApprovalResultDto>(
      `/api/v1/analytics/slotting/relocations/${batchId}/cancel`,
      postOpts({ reason })
    ),

  // ── Product Affinity & Clustering ──────────────────────────────────────────
  getAffinityPairs: (
    facilityId: string,
    params: {
      clientId?: string;
      minSupport?: number;
      minConfidence?: number;
      minLift?: number;
      onlySignificant?: boolean;
      search?: string;
      page?: number;
      pageSize?: number;
    } = {},
    signal?: AbortSignal
  ) =>
    apiClient<ProductAffinityPairsPageDto>(
      `/api/v1/analytics/affinity/facility/${facilityId}/pairs${buildQuery(params)}`,
      getOpts(signal)
    ),

  getAffinityClusters: (facilityId: string, clientId?: string, signal?: AbortSignal) =>
    apiClient<ProductAffinityClustersResponseDto>(
      `/api/v1/analytics/affinity/facility/${facilityId}/clusters${buildQuery({ clientId })}`,
      getOpts(signal)
    ),

  mineAffinity: (
    facilityId: string,
    body: {
      clientId?: string | null;
      analysisWindowDays?: number;
      minOrderCount?: number;
      minCoOccurrenceCount?: number;
      minSupport?: number;
      minConfidence?: number;
      minLift?: number;
      minClusterLift?: number;
      maxClusterSize?: number;
      alphaFdr?: number;
    } = {}
  ) =>
    apiClient<ProductAffinityMiningResultDto>(
      `/api/v1/analytics/affinity/facility/${facilityId}/mine`,
      postOpts(body)
    ),
};
