import { apiClient } from './apiClient';

// ─── Shared Valuation & Currency Partition Contracts ─────────────────────────

export interface CurrencyValuationPartitionDto {
  currency: string;
  skuCount: number;
  totalUnits: number;
  totalInventoryValue: number | null;
  deadStockValue: number | null;
  slowMovingValue: number | null;
  expiredStockValue: number | null;
  nearExpiryStockValue: number | null;
  accruedHoldingCost: number | null;
  classAValue: number | null;
  classBValue: number | null;
  classCValue: number | null;
  classACount?: number;
  classBCount?: number;
  classCCount?: number;
  costUnavailableSkuCount: number;
  isValuationComplete: boolean;
}

// ─── Tab A: Inventory Health & Spatial Heatmap Contracts ─────────────────────

export interface InventoryHealthFreshnessMetadataDto {
  agingSnapshotDateUtc: string | null;
  agingAgeHours: number | null;
  isAgingStale: boolean;
  spaceSnapshotDateUtc: string | null;
  spaceAgeHours: number | null;
  isSpaceStale: boolean;
  velocityCalculatedAtUtc: string | null;
  velocityAgeHours: number | null;
  isVelocityStale: boolean;
  abcCalculatedAtUtc: string | null;
  abcAgeHours: number | null;
  abcVersion: number | null;
  isAbcStale: boolean;
  hasClockSkewDetected: boolean;
  isStale: boolean;
  stalenessReason: string | null;
}

export interface UnifiedInventoryHealthDashboardDto {
  facilityId: string;
  facilityCode: string;
  facilityName: string;
  clientId: string | null;
  clientCode: string | null;
  clientName: string | null;
  generatedAtUtc: string;
  facilityTimezone: string;
  facilityLocalDate: string;
  totalInventoryValuation: number;
  authoritativeTotalInventoryValuation: number | null;
  effectiveCurrency: string | null;
  isMixedCurrency: boolean;
  costUnavailableSkuCount: number;
  hasCompleteValuation: boolean;
  valuationStatus: string;
  currencyPartitions: CurrencyValuationPartitionDto[];
  totalUnitsOnHand: number;
  totalActiveSkusCount: number;
  spaceUtilizationPercent: number;
  palletOccupancyPercent: number;
  deadStockValue: number;
  deadStockRatioPercent: number;
  expiredStockValue: number;
  nearExpiryStockValue: number;
  fastMovingSkuCount: number;
  fastMovingSkuRatioPercent: number;
  classASkuCount: number;
  classAValuePercent: number;
  overallHealthScore: number;
  healthScoreGrade: string;
  scoreStatus: string;
  healthScoreBreakdown: {
    baseScore: number;
    deadStockPenalty: number;
    expiredStockPenalty: number;
    overCapacityPenalty: number;
    spaceCongestionPenalty: number;
    stockoutRiskPenalty: number;
    totalDeductions: number;
    finalScore: number;
    scoreStatus: string;
    explanation: string;
  };
  agingAndExpiry: {
    totalInventoryValue: number;
    activeStockValue: number;
    agedStockValue: number;
    slowMovingStockValue: number;
    nonMovingStockValue: number;
    deadStockValue: number;
    expiredStockValue: number;
    nearExpiryStockValue: number;
    deadStockRatioPercent: number;
    estimatedAnnualHoldingCostExposure: number;
    totalAgedUnits: number;
    totalDeadStockUnits: number;
    deadStockSkuCount: number;
    expiredLotCount: number;
    nearExpiryLotCount: number;
  };
  spaceCapacity: {
    totalPhysicalCbm: number;
    totalUsableCbm: number;
    totalOccupiedCbm: number;
    availableCbm: number;
    cubeUtilizationPercent: number;
    totalPalletPositions: number;
    occupiedPalletPositions: number;
    availablePalletPositions: number;
    palletOccupancyPercent: number;
    overCapacityLocationsCount: number;
    blockedLocationsCount: number;
    weightConstrainedLocationsCount: number;
    totalLocationsEvaluated: number;
  };
  freshness: InventoryHealthFreshnessMetadataDto;
}

export interface WarehouseCoordinateDto {
  x: number | null;
  y: number | null;
  z: number | null;
  widthCm: number | null;
  lengthCm: number | null;
  heightCm: number | null;
  hasCoordinates?: boolean;
}

export interface HeatmapLocationCellDto {
  locationId: string;
  locationCode: string;
  zoneId: string | null;
  zoneCode?: string | null;
  aisleCode?: string | null;
  rackCode?: string | null;
  shelfLevel?: number | null;
  binNumber?: number | null;
  coordinate?: WarehouseCoordinateDto | null;
  cubeUtilizationPercent: number;
  usableCbm?: number;
  occupiedCbm?: number;
  palletOccupancyPercent: number;
  usablePallets?: number;
  occupiedPallets?: number;
  velocityCategory?: string;
  agingBucket?: string;
  isOverCapacity: boolean;
  isBlocked: boolean;
  blockReason?: string | null;
  isDeadStock: boolean;
  isExpired: boolean;
  isNearExpiry: boolean;
  cubeFillColorHex?: string;
  palletOccupancyColorHex?: string;
  velocityColorHex?: string;
  agingColorHex?: string;
  blockedColorHex?: string;
  primaryColorHex?: string;
  activeConditions?: string[];
}

export interface FacilitySpatialEnvelopeDto {
  originXMeters: number;
  originYMeters: number;
  lengthMeters: number;
  widthMeters: number;
  isAuthoritative: boolean;
}

export interface WarehouseHeatmapResponseDto {
  facilityId: string;
  facilityCode: string;
  facilityName?: string;
  snapshotDateUtc?: string;
  facilityEnvelope?: FacilitySpatialEnvelopeDto;
  totalLocationsCount: number;
  mappedLocationsCount: number;
  missingCoordinatesLocationsCount: number;
  overCapacityLocationsCount: number;
  blockedLocationsCount: number;
  locations: HeatmapLocationCellDto[];
}

export interface SpatialHotspotDto {
  hotspotId: string;
  hotspotType: string;
  severityTier: string;
  zoneId: string | null;
  zoneCode: string | null;
  aisleCode: string | null;
  contiguousLocationsCount: number;
  weightedCubeUtilizationPercent: number;
  recommendedAction: string;
}

export interface ZoneSpatialRollupDto {
  zoneId: string;
  zoneCode: string;
  zoneName: string;
  totalLocationsCount: number;
  activeLocationsCount: number;
  blockedLocationsCount: number;
  overCapacityLocationsCount: number;
  weightedCubeUtilizationPercent: number;
  weightedPalletOccupancyPercent: number;
}

export interface SpatialHeatmapProjectionDto {
  facilityId: string;
  facilityCode: string;
  facilityName?: string;
  snapshotDateUtc?: string;
  facilityEnvelope?: FacilitySpatialEnvelopeDto;
  totalLocationsEvaluated: number;
  missingCoordinatesLocationsCount: number;
}

// ─── Tab B: ABC Classification & Migration Contracts ─────────────────────────

export type AbcCriteriaValue =
  | 'AnnualConsumptionValue'
  | 'PickFrequency'
  | 'UnitVelocity'
  | 'OrderLineContribution'
  | 'WeightedComposite';

export type ObservationWindowValue = 'Days30' | 'Days90' | 'Days180' | 'Days365';

export interface AbcClassificationPolicyDto {
  id: string;
  name: string;
  facilityId: string | null;
  clientId: string | null;
  criteria: string;
  classACumulativeThresholdPercent: number;
  classBCumulativeThresholdPercent: number;
  observationWindowDays: number;
  observationWindow: string;
  costValuationBasis: string;
  version: number;
  isActive: boolean;
  effectiveFromUtc: string;
  effectiveToUtc: string | null;
}

export interface AbcClassificationSummaryDto {
  facilityId: string;
  clientId: string | null;
  classificationRunId: string | null;
  policyUsedId: string | null;
  policyName: string;
  criteriaUsed: string;
  costValuationBasis: string;
  classAThresholdPercent: number;
  classBThresholdPercent: number;
  observationWindowDays: number;
  totalSkus: number;
  classACount: number;
  classBCount: number;
  classCCount: number;
  classAPercentOfSkus: number;
  classBPercentOfSkus: number;
  classCPercentOfSkus: number;
  classAValue: number;
  classBValue: number;
  classCValue: number;
  totalPortfolioValue: number;
  authoritativeTotalPortfolioValue: number | null;
  periodPortfolioValue: number;
  annualizedPortfolioValue: number;
  classAValuePercent: number;
  classBValuePercent: number;
  classCValuePercent: number;
  hasPositiveConsumptionValue: boolean;
  portfolioConsumptionStatus: string;
  effectiveCurrency: string | null;
  isMixedCurrency: boolean;
  costUnavailableSkuCount: number;
  hasCompleteValuation: boolean;
  valuationStatus: string;
  currencyPartitions: CurrencyValuationPartitionDto[];
  facilityTimezone: string;
  facilityLocalDate: string;
  calculatedAtUtc: string;
  version: number;
}

export interface AbcRankedSkuDto {
  itemId: string;
  sku: string;
  description: string;
  rank: number;
  abcClass: string;
  annualConsumptionValue: number;
  periodDemandValue: number;
  annualizedConsumptionValue: number;
  totalUnitsDemanded: number;
  totalPickTasksCount: number;
  orderLinesCount: number;
  compositeScore: number;
  primaryMetricValue: number;
  cumulativeContributionPercent: number;
  inventoryTurnoverRatio: number;
  daysOfSupply: number;
  currentOnHandUnits: number;
  unitCost: number;
  authoritativeUnitCost: number | null;
  authoritativeAnnualizedValue: number | null;
  currency: string | null;
  isCostUnavailable: boolean;
  isUnrankedMonetary?: boolean;
  valuationStatus: string;
}

export interface AbcMigrationItemDto {
  itemId: string;
  sku: string;
  baseClass: string;
  targetClass: string;
  migrationType: string;
  baseRank: number;
  targetRank: number;
  rankDelta: number;
  changeReason?: string;
}

export interface AbcMigrationAnalysisDto {
  facilityId: string;
  clientId: string | null;
  baseVersion: number;
  targetVersion: number;
  isCompatible?: boolean;
  incompatibilityReason?: string | null;
  criteriaUsed?: string | null;
  observationWindow?: string | null;
  currency?: string | null;
  totalEvaluatedSkus: number;
  promotionsCount: number;
  demotionsCount: number;
  unchangedCount: number;
  migrations: AbcMigrationItemDto[];
}

export interface InventoryTurnoverAnalysisDto {
  facilityId: string;
  clientId: string | null;
  observationWindow: string;
  overallAnnualizedTurnoverRatio: number;
  averageDaysOfSupply: number;
  totalCogsConsumed: number;
  totalAverageInventoryValuation: number;
}

export interface FacilitySkuVelocityBatchResultDto {
  facilityId: string;
  clientId: string | null;
  window: string;
  skusCalculated: number;
  calculatedAtUtc: string;
}

export interface AbcClassificationBatchResultDto {
  summary: AbcClassificationSummaryDto;
  rankedSkus: AbcRankedSkuDto[];
}

// ─── Tab C: SKU Velocity & Multi-Window Trends Contracts ─────────────────────

export interface SkuVelocityClassificationDto {
  id: string;
  facilityId: string;
  clientId: string;
  itemId: string;
  sku: string;
  abcClass: string;
  criteriaUsed: string;
  velocityCategory: string;
  observationWindow: string;
  dailyDemandVelocity: number;
  pickFrequencyPerDay: number;
  totalUnitsDemanded: number;
  totalPickTasksCount: number;
  inventoryTurnoverRatio: number;
  daysOfSupply: number;
  currentOnHandUnits: number;
  isDemandSpike: boolean;
  isSeasonalPattern: boolean;
  calculatedAtUtc: string;
}

export interface SkuVelocitySummaryDto {
  facilityId: string;
  clientId: string | null;
  observationWindow: string;
  totalTrackedSkus: number;
  fastMovingCount: number;
  mediumMovingCount: number;
  slowMovingCount: number;
  nonMovingCount: number;
  deadStockCount: number;
  averageDailyDemandVelocity: number;
  averageInventoryTurnoverRatio: number;
  demandSpikeSkusCount: number;
  seasonalPatternSkusCount: number;
}

export interface SkuVelocityMultiWindowComparisonDto {
  itemId: string;
  sku: string;
  facilityId: string;
  clientId: string;
  demandVelocity30d: number;
  demandVelocity90d: number;
  demandVelocity180d: number;
  demandVelocity365d: number;
  turnoverRatio30d: number;
  turnoverRatio90d: number;
  turnoverRatio180d: number;
  turnoverRatio365d: number;
  pickFrequency30d: number;
  pickFrequency90d: number;
  movementFrequency30d: number;
  movementFrequency90d: number;
  velocityCategory90d: string;
  abcClass90d: string;
  demandTrend: string;
  seasonalSpikeDetected: boolean;
  demandSpikeDetected: boolean;
  seasonalPatternDetected: boolean;
  hasSufficientSeasonalHistory: boolean;
  seasonalClassificationMethodology: string;
  daysOfSupply: number;
  daysOfSupplyFinancial: number;
  daysOfSupplyOperational: number;
  currentOnHandUnits: number;
}

export interface ZoneVelocityProfileDto {
  zoneId: string;
  zoneCode: string;
  zoneType: string;
  totalLocations: number;
  occupiedLocations: number;
  classAPercent: number;
  classBPercent: number;
  classCPercent: number;
  fastMovingSkuCount: number;
  slowMovingSkuCount: number;
  deadStockSkuCount: number;
  dailyPickTasksTotal: number;
  misallocatedFastMoverCount: number;
  misallocatedSlowMoverCount: number;
}

// ─── Tab D: Inventory Aging & Dead Stock Contracts ───────────────────────────

export interface InventoryAgingBucketSummaryDto {
  bucket: string;
  bucketName: string;
  daysMin: number;
  daysMax: number | null;
  skuCount: number;
  totalUnits: number;
  totalValue: number;
  totalOccupiedCbm: number;
  percentageOfTotalValue: number;
}

export interface InventoryHoldingStatusBreakdownDto {
  holdingStatus: string;
  totalUnits: number;
  totalValue: number;
  totalOccupiedCbm: number;
  percentageOfTotalUnits: number;
}

export interface InventoryHealthSummaryDto {
  facilityId: string;
  clientId: string | null;
  asOfDateUtc: string;
  facilityTimezone: string;
  facilityLocalDate: string;
  lastCalculatedAtUtc: string | null;
  isStale: boolean;
  totalActiveSkus: number;
  totalUnitsOnHand: number;
  totalInventoryValue: number;
  authoritativeTotalInventoryValue: number | null;
  effectiveCurrency: string | null;
  isMixedCurrency: boolean;
  costUnavailableSkuCount: number;
  hasCompleteValuation: boolean;
  valuationStatus: string;
  currencyPartitions: CurrencyValuationPartitionDto[];
  totalOccupiedCbm: number;
  totalPalletFootprint: number;
  deadStockValue: number;
  deadStockRatioPercent: number;
  deadStockSkuCount: number;
  deadStockUnitsCount: number;
  slowMovingValue: number;
  slowMovingSkuCount: number;
  expiredStockValue: number;
  expiredLotCount: number;
  nearExpiryStockValue: number;
  nearExpiryLotCount: number;
  agingBuckets: InventoryAgingBucketSummaryDto[];
  holdingStatusBreakdown: InventoryHoldingStatusBreakdownDto[];
}

export interface DeadStockItemDto {
  itemId: string;
  sku: string;
  clientId: string;
  facilityId: string;
  quantityOnHand: number;
  totalValue: number;
  receiptAgeDays: number;
  lastMovementAgeDays: number;
  lastDemandAgeDays: number | null;
  hasDemandHistory: boolean;
  demandInactivityDays: number;
  occupiedCbm: number;
  accruedHoldingCost: number;
  currency: string;
  lotCount: number;
  primaryLocationCode: string;
}

export interface DeadStockAnalysisDto {
  facilityId: string;
  clientId: string | null;
  asOfDateUtc: string;
  facilityTimezone: string;
  facilityLocalDate: string;
  totalDeadStockSkus: number;
  totalDeadStockUnits: number;
  totalDeadStockValue: number;
  authoritativeTotalDeadStockValue: number | null;
  totalDeadStockCbm: number;
  totalAccruedHoldingCost: number;
  currency: string;
  effectiveCurrency: string | null;
  isMixedCurrency: boolean;
  costUnavailableSkuCount: number;
  hasCompleteValuation: boolean;
  valuationStatus: string;
  currencyPartitions: CurrencyValuationPartitionDto[];
  deadStockPercentageOfInventoryValue: number;
  items: DeadStockItemDto[];
}

export interface DailyInventoryAgingRecordDto {
  id: string;
  facilityId: string;
  clientId: string;
  itemId: string;
  sku: string;
  locationCode: string;
  lotNumber: string | null;
  quantityOnHand: number;
  holdingStatus: string;
  receiptAgeDays: number;
  lastMovementAgeDays: number;
  daysUntilExpiry: number | null;
  agingBucket: string;
  isDeadStock: boolean;
  isExpired: boolean;
  isNearExpiry: boolean;
  unitCost: number;
  totalInventoryValue: number;
  currency: string;
  accruedHoldingCost: number;
}

export interface LotAgingRecordDto {
  lotId: string | null;
  lotNumber: string | null;
  lpnCode: string | null;
  itemId: string;
  sku: string;
  locationCode: string;
  quantityOnHand: number;
  holdingStatus: string;
  qtyAvailable: number;
  qtyAllocated: number;
  qtyReserved: number;
  qtyQuarantined: number;
  qtyDamaged: number;
  qtyOnHold: number;
  receiptAgeDays: number;
  lastMovementAgeDays: number;
  lastDemandAgeDays: number | null;
  daysUntilExpiry: number | null;
  agingBucket: string;
  isDeadStock: boolean;
  isExpired: boolean;
  isNearExpiry: boolean;
  unitCost: number;
  totalInventoryValue: number;
  currency: string;
  accruedHoldingCost: number;
}

export interface InventoryAgingPolicyDto {
  id: string;
  name: string;
  facilityId: string | null;
  clientId: string | null;
  slowMovingThresholdDays: number;
  dormantThresholdDays: number;
  deadStockThresholdDays: number;
  nearExpiryThresholdDays: number;
  criticalExpiryThresholdDays: number;
  defaultBasis: string;
  currency: string;
  dailyHoldingCostPerCbm: number;
  dailyHoldingCostPerPallet: number;
  version: number;
  isActive: boolean;
}

export interface InventoryAgingSnapshotRefreshResultDto {
  facilityId: string;
  clientId: string | null;
  snapshotDateUtc: string;
  facilityTimezone: string;
  facilityLocalDate: string;
  snapshotsCreated: number;
  unpricedSkuCount: number;
  currenciesDetected: string[];
  policyUsedName: string;
  refreshedAtUtc: string;
}

export interface AnalyticsClientOption {
  id: string;
  accountCode: string;
  companyName: string;
  currency?: string;
}

// ─── Query Helper ────────────────────────────────────────────────────────────

function qs(params: Record<string, string | number | boolean | null | undefined>): string {
  const sp = new URLSearchParams();
  for (const [k, v] of Object.entries(params)) {
    if (v !== undefined && v !== null && v !== '') {
      sp.set(k, String(v));
    }
  }
  const str = sp.toString();
  return str ? `?${str}` : '';
}

// ─── Authoritative API Methods ───────────────────────────────────────────────

export const inventoryIntelligenceApi = {
  // Client selector options (Staff / SuperAdmin)
  async getClients(signal?: AbortSignal): Promise<AnalyticsClientOption[]> {
    const res = await apiClient<AnalyticsClientOption[] | { items?: AnalyticsClientOption[]; data?: AnalyticsClientOption[] }>(
      '/api/v1/clients?pageSize=200',
      { signal },
    );
    if (Array.isArray(res)) return res;
    return res.items ?? res.data ?? [];
  },

  // Tab A — Inventory Health & Spatial Heatmap (uses authoritative /unified-dashboard)
  getUnifiedDashboard(facilityId: string, clientId?: string | null, asOfDateUtc?: string | null, signal?: AbortSignal) {
    return apiClient<UnifiedInventoryHealthDashboardDto>(
      `/api/v1/analytics/inventory-health/facility/${facilityId}/unified-dashboard${qs({ clientId, asOfDateUtc })}`,
      { signal },
    );
  },

  getWarehouseHeatmap(
    facilityId: string,
    opts?: { clientId?: string | null; zoneId?: string | null; activeLayers?: number; asOfDateUtc?: string | null; signal?: AbortSignal },
  ) {
    return apiClient<WarehouseHeatmapResponseDto>(
      `/api/v1/analytics/inventory-health/facility/${facilityId}/heatmap${qs({
        ClientId: opts?.clientId,
        ZoneId: opts?.zoneId,
        ActiveLayers: opts?.activeLayers,
        asOfDateUtc: opts?.asOfDateUtc,
      })}`,
      { signal: opts?.signal },
    );
  },

  getSpatialProjection(
    facilityId: string,
    opts?: { clientId?: string | null; zoneId?: string | null; activeLayers?: number; asOfDateUtc?: string | null; signal?: AbortSignal },
  ) {
    return apiClient<SpatialHeatmapProjectionDto>(
      `/api/v1/analytics/inventory-health/facility/${facilityId}/spatial-projection${qs({
        ClientId: opts?.clientId,
        ZoneId: opts?.zoneId,
        ActiveLayers: opts?.activeLayers,
        asOfDateUtc: opts?.asOfDateUtc,
      })}`,
      { signal: opts?.signal },
    );
  },

  getSpatialHotspots(facilityId: string, asOfDateUtc?: string | null, signal?: AbortSignal) {
    return apiClient<SpatialHotspotDto[]>(
      `/api/v1/analytics/inventory-health/facility/${facilityId}/hotspots${qs({ asOfDateUtc })}`,
      { signal },
    );
  },

  getZoneSpatialRollups(facilityId: string, asOfDateUtc?: string | null, signal?: AbortSignal) {
    return apiClient<ZoneSpatialRollupDto[]>(
      `/api/v1/analytics/inventory-health/facility/${facilityId}/zone-rollups${qs({ asOfDateUtc })}`,
      { signal },
    );
  },

  // Tab B — ABC Classification & Migration
  getAbcSummary(
    facilityId: string,
    opts?: { clientId?: string | null; criteria?: AbcCriteriaValue; version?: number; window?: ObservationWindowValue; currency?: string | null; signal?: AbortSignal },
  ) {
    return apiClient<AbcClassificationSummaryDto>(
      `/api/v1/analytics/abc-classification/facility/${facilityId}/summary${qs({
        clientId: opts?.clientId,
        criteria: opts?.criteria,
        version: opts?.version,
        window: opts?.window,
        currency: opts?.currency,
      })}`,
      { signal: opts?.signal },
    );
  },

  getAbcRankedSkus(
    facilityId: string,
    opts?: {
      clientId?: string | null;
      abcClass?: string;
      criteria?: AbcCriteriaValue;
      version?: number;
      window?: ObservationWindowValue;
      currency?: string | null;
      page?: number;
      pageSize?: number;
      signal?: AbortSignal;
    },
  ) {
    return apiClient<AbcRankedSkuDto[]>(
      `/api/v1/analytics/abc-classification/facility/${facilityId}/ranked-skus${qs({
        clientId: opts?.clientId,
        abcClass: opts?.abcClass,
        criteria: opts?.criteria,
        version: opts?.version,
        window: opts?.window,
        currency: opts?.currency,
        page: opts?.page ?? 1,
        pageSize: opts?.pageSize ?? 25,
      })}`,
      { signal: opts?.signal },
    );
  },

  getAbcMigration(
    facilityId: string,
    baseVersion: number,
    targetVersion: number,
    opts?: { clientId?: string | null; criteria?: AbcCriteriaValue; window?: ObservationWindowValue; currency?: string | null; signal?: AbortSignal },
  ) {
    return apiClient<AbcMigrationAnalysisDto>(
      `/api/v1/analytics/abc-classification/facility/${facilityId}/migration${qs({
        clientId: opts?.clientId,
        baseVersion,
        targetVersion,
        criteria: opts?.criteria,
        window: opts?.window,
        currency: opts?.currency,
      })}`,
      { signal: opts?.signal },
    );
  },

  getAbcPolicy(facilityId?: string | null, clientId?: string | null, signal?: AbortSignal) {
    return apiClient<AbcClassificationPolicyDto>(
      `/api/v1/analytics/abc-classification/policy${qs({ facilityId, clientId })}`,
      { signal },
    );
  },

  upsertAbcPolicy(payload: {
    id?: string | null;
    facilityId?: string | null;
    clientId?: string | null;
    name: string;
    criteria: AbcCriteriaValue;
    classACumulativeThresholdPercent: number;
    classBCumulativeThresholdPercent: number;
    observationWindow: ObservationWindowValue;
    isActive?: boolean;
  }) {
    return apiClient<AbcClassificationPolicyDto>('/api/v1/analytics/abc-classification/policy', {
      method: 'POST',
      body: JSON.stringify(payload),
    });
  },

  executeAbcBatch(
    facilityId: string,
    payload: {
      facilityId: string;
      clientId?: string | null;
      policyId?: string | null;
      criteriaOverride?: AbcCriteriaValue;
      windowOverride?: ObservationWindowValue;
      asOfDateUtc?: string | null;
    },
  ) {
    return apiClient<AbcClassificationBatchResultDto>(
      `/api/v1/analytics/abc-classification/facility/${facilityId}/calculate-batch`,
      {
        method: 'POST',
        body: JSON.stringify(payload),
      },
    );
  },

  // Tab C — SKU Velocity & Multi-Window Trends
  getSkuVelocityClassifications(
    facilityId: string,
    opts?: { clientId?: string | null; window?: ObservationWindowValue; velocityCategory?: string; signal?: AbortSignal },
  ) {
    return apiClient<SkuVelocityClassificationDto[]>(
      `/api/v1/analytics/sku-velocity/facility/${facilityId}${qs({
        clientId: opts?.clientId,
        window: opts?.window,
        velocityCategory: opts?.velocityCategory,
      })}`,
      { signal: opts?.signal },
    );
  },

  getSkuVelocitySummary(facilityId: string, clientId?: string | null, window: ObservationWindowValue = 'Days90', signal?: AbortSignal) {
    return apiClient<SkuVelocitySummaryDto>(
      `/api/v1/analytics/sku-velocity/facility/${facilityId}/summary${qs({ clientId, window })}`,
      { signal },
    );
  },

  getSkuVelocityMultiWindow(facilityId: string, itemId: string, clientId?: string | null, asOfUtc?: string | null, signal?: AbortSignal) {
    return apiClient<SkuVelocityMultiWindowComparisonDto>(
      `/api/v1/analytics/sku-velocity/facility/${facilityId}/sku/${itemId}/multi-window${qs({ clientId, asOfUtc })}`,
      { signal },
    );
  },

  getInventoryTurnover(facilityId: string, clientId?: string | null, window: ObservationWindowValue = 'Days90', signal?: AbortSignal) {
    return apiClient<InventoryTurnoverAnalysisDto>(
      `/api/v1/analytics/sku-velocity/facility/${facilityId}/turnover${qs({ clientId, window })}`,
      { signal },
    );
  },

  getZoneVelocityProfiles(facilityId: string, zoneId?: string | null, signal?: AbortSignal) {
    return apiClient<ZoneVelocityProfileDto[]>(
      `/api/v1/analytics/sku-velocity/facility/${facilityId}/zones${qs({ zoneId })}`,
      { signal },
    );
  },

  calculateFacilitySkuVelocity(
    facilityId: string,
    payload: { clientId?: string | null; window: ObservationWindowValue; asOfUtc?: string | null },
  ) {
    return apiClient<FacilitySkuVelocityBatchResultDto>(
      `/api/v1/analytics/sku-velocity/facility/${facilityId}/calculate`,
      {
        method: 'POST',
        body: JSON.stringify(payload),
      },
    );
  },

  // Tab D — Inventory Aging & Dead Stock
  getAgingSummary(facilityId: string, clientId?: string | null, asOfDateUtc?: string | null, signal?: AbortSignal) {
    return apiClient<InventoryHealthSummaryDto>(
      `/api/v1/analytics/inventory-aging/facility/${facilityId}/summary${qs({ clientId, asOfDateUtc })}`,
      { signal },
    );
  },

  getAgingRecords(
    facilityId: string,
    opts?: { clientId?: string | null; asOfDateUtc?: string | null; bucket?: string; isDeadStock?: boolean; signal?: AbortSignal },
  ) {
    return apiClient<DailyInventoryAgingRecordDto[]>(
      `/api/v1/analytics/inventory-aging/facility/${facilityId}/records${qs({
        clientId: opts?.clientId,
        asOfDateUtc: opts?.asOfDateUtc,
        bucket: opts?.bucket,
        isDeadStock: opts?.isDeadStock,
      })}`,
      { signal: opts?.signal },
    );
  },

  getLotAgingBreakdown(facilityId: string, itemId: string, clientId?: string | null, asOfDateUtc?: string | null, signal?: AbortSignal) {
    return apiClient<LotAgingRecordDto[]>(
      `/api/v1/analytics/inventory-aging/facility/${facilityId}/sku/${itemId}/lots${qs({ clientId, asOfDateUtc })}`,
      { signal },
    );
  },

  getDeadStockAnalysis(facilityId: string, clientId?: string | null, asOfDateUtc?: string | null, signal?: AbortSignal) {
    return apiClient<DeadStockAnalysisDto>(
      `/api/v1/analytics/inventory-aging/facility/${facilityId}/dead-stock${qs({ clientId, asOfDateUtc })}`,
      { signal },
    );
  },

  getAgingPolicy(facilityId?: string | null, clientId?: string | null, signal?: AbortSignal) {
    return apiClient<InventoryAgingPolicyDto>(
      `/api/v1/analytics/inventory-aging/policy${qs({ facilityId, clientId })}`,
      { signal },
    );
  },

  upsertAgingPolicy(payload: {
    id?: string | null;
    facilityId?: string | null;
    clientId?: string | null;
    name: string;
    slowMovingThresholdDays: number;
    dormantThresholdDays: number;
    deadStockThresholdDays: number;
    nearExpiryThresholdDays: number;
    criticalExpiryThresholdDays: number;
    currency: string;
    isActive?: boolean;
  }) {
    return apiClient<InventoryAgingPolicyDto>('/api/v1/analytics/inventory-aging/policy', {
      method: 'POST',
      body: JSON.stringify(payload),
    });
  },

  refreshAgingSnapshot(facilityId: string, payload?: { clientId?: string | null; asOfDateUtc?: string | null }) {
    return apiClient<InventoryAgingSnapshotRefreshResultDto>(
      `/api/v1/analytics/inventory-aging/facility/${facilityId}/refresh-snapshot`,
      {
        method: 'POST',
        body: JSON.stringify(payload ?? {}),
      },
    );
  },
};
