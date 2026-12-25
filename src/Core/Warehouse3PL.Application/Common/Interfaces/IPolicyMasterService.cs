using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Application.Common.Interfaces;

public sealed record SetPolicyStatusRequest(bool IsActive);

public sealed record AllocationPolicyDto(
    Guid Id,
    Guid? ClientId,
    PolicyScope PolicyScope,
    Guid FacilityId,
    int? ItemCategoryId,
    AllocationStrategyType DefaultStrategy,
    bool AllowPartialAllocation,
    bool AllowMixedLots,
    int MinDaysBeforeExpiry,
    int Priority,
    DateTime EffectiveFromUtc,
    DateTime? EffectiveToUtc,
    int ConfigRevision,
    bool IsActive,
    uint Version);

public sealed record CreateAllocationPolicyRequest(
    Guid? ClientId,
    Guid FacilityId,
    int? ItemCategoryId,
    AllocationStrategyType DefaultStrategy = AllocationStrategyType.FIFO,
    bool AllowPartialAllocation = true,
    bool AllowMixedLots = true,
    int MinDaysBeforeExpiry = 0,
    int Priority = 100,
    DateTime? EffectiveFromUtc = null,
    DateTime? EffectiveToUtc = null);

public sealed record UpdateAllocationPolicyRequest(
    int? ItemCategoryId,
    AllocationStrategyType DefaultStrategy,
    bool AllowPartialAllocation,
    bool AllowMixedLots,
    int MinDaysBeforeExpiry,
    int Priority,
    DateTime EffectiveFromUtc,
    DateTime? EffectiveToUtc);

public sealed record PickingPolicyDto(
    Guid Id,
    Guid? ClientId,
    PolicyScope PolicyScope,
    Guid FacilityId,
    int? ItemCategoryId,
    string Name,
    PickRouteMode RouteMode,
    PickingMethod PickingMethod,
    bool RequireItemScanVerification,
    bool RequireLocationScanVerification,
    bool RequireLotScanVerification,
    bool EnforceFefoForExpiringLots,
    bool AllowShortPick,
    decimal ShortPickAutoLockThreshold,
    bool AllowSupervisorOverride,
    bool RequireSupervisorOverrideReason,
    int Priority,
    DateTime EffectiveFromUtc,
    DateTime? EffectiveToUtc,
    int ConfigRevision,
    bool IsActive,
    uint Version);

public sealed record CreatePickingPolicyRequest(
    Guid? ClientId,
    Guid FacilityId,
    int? ItemCategoryId,
    string Name,
    PickRouteMode RouteMode = PickRouteMode.Serpentine,
    PickingMethod PickingMethod = PickingMethod.Discrete,
    bool RequireItemScanVerification = true,
    bool RequireLocationScanVerification = true,
    bool RequireLotScanVerification = true,
    bool EnforceFefoForExpiringLots = true,
    bool AllowShortPick = true,
    decimal ShortPickAutoLockThreshold = 10m,
    bool AllowSupervisorOverride = true,
    bool RequireSupervisorOverrideReason = true,
    int Priority = 100,
    DateTime? EffectiveFromUtc = null,
    DateTime? EffectiveToUtc = null);

public sealed record UpdatePickingPolicyRequest(
    int? ItemCategoryId,
    string Name,
    PickRouteMode RouteMode,
    PickingMethod PickingMethod,
    bool RequireItemScanVerification,
    bool RequireLocationScanVerification,
    bool RequireLotScanVerification,
    bool EnforceFefoForExpiringLots,
    bool AllowShortPick,
    decimal ShortPickAutoLockThreshold,
    bool AllowSupervisorOverride,
    bool RequireSupervisorOverrideReason,
    int Priority,
    DateTime EffectiveFromUtc,
    DateTime? EffectiveToUtc);

public sealed record ProductAffinityPolicySummaryDto(
    Guid Id,
    Guid? ClientId,
    PolicyScope PolicyScope,
    Guid? FacilityId,
    string Name,
    int AnalysisWindowDays,
    int MinOrderCount,
    int MinCoOccurrenceCount,
    decimal MinSupport,
    decimal MinConfidence,
    decimal MinLift,
    decimal MinClusterLift,
    int MaxClusterSize,
    decimal WeightProductAffinity,
    bool IncludeUnassignedFacilityOrders,
    DateTime? SeasonalStartDateUtc,
    DateTime? SeasonalEndDateUtc,
    bool IsActive,
    int Version);

public sealed record CreateProductAffinityPolicyRequest(
    Guid? ClientId,
    Guid? FacilityId,
    string Name,
    int AnalysisWindowDays = 90,
    int MinOrderCount = 30,
    int MinCoOccurrenceCount = 3,
    decimal MinSupport = 0.01m,
    decimal MinConfidence = 0.10m,
    decimal MinLift = 1.10m,
    decimal MinClusterLift = 1.25m,
    int MaxClusterSize = 8,
    decimal WeightProductAffinity = 0.15m,
    bool IncludeUnassignedFacilityOrders = false,
    DateTime? SeasonalStartDateUtc = null,
    DateTime? SeasonalEndDateUtc = null);

public sealed record UpdateProductAffinityPolicyRequest(
    string Name,
    int AnalysisWindowDays,
    int MinOrderCount,
    int MinCoOccurrenceCount,
    decimal MinSupport,
    decimal MinConfidence,
    decimal MinLift,
    decimal MinClusterLift,
    int MaxClusterSize,
    decimal WeightProductAffinity,
    bool IncludeUnassignedFacilityOrders,
    DateTime? SeasonalStartDateUtc,
    DateTime? SeasonalEndDateUtc);

public sealed record UpdatePutawayStrategyRequest(
    int? ItemCategoryId,
    Guid? PreferredZoneId,
    LocationType? PreferredLocationType,
    int Sequence,
    string RuleName,
    StorageTempClass TempClassRequirement,
    VelocityClass? TargetVelocity,
    bool PreferConsolidation,
    bool AllowDynamicOverflow,
    DateTime? EffectiveFromUtc,
    DateTime? EffectiveToUtc);

public sealed record UpdateSlottingPolicyRequest(
    string Name,
    string? Description,
    decimal GoldenZoneMinZMeters,
    decimal GoldenZoneMaxZMeters,
    bool ProtectDeadStockFromUnnecessaryRelocation,
    int MaxRelocationsPerBatch,
    decimal MinLaborSavingsUsd,
    string? CurrencyCode = null,
    decimal? LaborHourlyRateUsd = null,
    decimal? HandlingCostPerUnitUsd = null,
    decimal? HeavyHandlingSurchargePerTierUsd = null,
    decimal? BaseDisruptionCostUsd = null,
    decimal? GoldenZoneOpportunityGainUsd = null,
    decimal? TargetMonthlySavingsUsd = null,
    decimal? MaxAcceptableRelocationCostUsd = null,
    decimal? MaxAcceptableDisruptionCostUsd = null,
    decimal? AmortizationMonths = null,
    string? EconomicCostBasis = null);

public interface IPolicyMasterService
{
    Task<List<AllocationPolicyDto>> ListAllocationPoliciesAsync(Guid facilityId, Guid? clientId, bool includeInactive, CancellationToken ct);
    Task<AllocationPolicyDto> GetAllocationPolicyAsync(Guid id, CancellationToken ct);
    Task<AllocationPolicyDto> ResolveEffectiveAllocationPolicyAsync(Guid facilityId, Guid clientId, Guid? itemId, CancellationToken ct);
    Task<AllocationPolicyDto> CreateAllocationPolicyAsync(CreateAllocationPolicyRequest request, CancellationToken ct);
    Task<AllocationPolicyDto> UpdateAllocationPolicyAsync(Guid id, UpdateAllocationPolicyRequest request, CancellationToken ct);
    Task<AllocationPolicyDto> SetAllocationPolicyStatusAsync(Guid id, bool isActive, CancellationToken ct);
    Task DeleteAllocationPolicyAsync(Guid id, CancellationToken ct);

    Task<PutawayStrategyRuleDto> GetPutawayStrategyAsync(Guid id, CancellationToken ct);
    Task<PutawayStrategyRuleDto?> ResolveEffectivePutawayStrategyAsync(Guid facilityId, Guid clientId, Guid itemId, CancellationToken ct);
    Task<PutawayStrategyRuleDto> UpdatePutawayStrategyAsync(Guid id, UpdatePutawayStrategyRequest request, CancellationToken ct);
    Task<PutawayStrategyRuleDto> SetPutawayStrategyStatusAsync(Guid id, bool isActive, CancellationToken ct);
    Task DeletePutawayStrategyAsync(Guid id, CancellationToken ct);

    Task<List<PickingPolicyDto>> ListPickingPoliciesAsync(Guid facilityId, Guid? clientId, bool includeInactive, CancellationToken ct);
    Task<PickingPolicyDto> GetPickingPolicyAsync(Guid id, CancellationToken ct);
    Task<PickingPolicy> ResolveEffectivePickingPolicyEntityAsync(Guid facilityId, Guid clientId, Guid? itemId, CancellationToken ct);
    Task<PickingPolicyDto> ResolveEffectivePickingPolicyAsync(Guid facilityId, Guid clientId, Guid? itemId, CancellationToken ct);
    Task<PickingPolicyDto> CreatePickingPolicyAsync(CreatePickingPolicyRequest request, CancellationToken ct);
    Task<PickingPolicyDto> UpdatePickingPolicyAsync(Guid id, UpdatePickingPolicyRequest request, CancellationToken ct);
    Task<PickingPolicyDto> SetPickingPolicyStatusAsync(Guid id, bool isActive, CancellationToken ct);
    Task DeletePickingPolicyAsync(Guid id, CancellationToken ct);

    Task<List<ProductAffinityPolicySummaryDto>> ListProductAffinityPoliciesAsync(Guid? facilityId, Guid? clientId, bool includeInactive, CancellationToken ct);
    Task<ProductAffinityPolicySummaryDto> GetProductAffinityPolicyAsync(Guid id, CancellationToken ct);
    Task<ProductAffinityPolicySummaryDto> CreateProductAffinityPolicyAsync(CreateProductAffinityPolicyRequest request, CancellationToken ct);
    Task<ProductAffinityPolicySummaryDto> UpdateProductAffinityPolicyAsync(Guid id, UpdateProductAffinityPolicyRequest request, CancellationToken ct);
    Task<ProductAffinityPolicySummaryDto> SetProductAffinityPolicyStatusAsync(Guid id, bool isActive, CancellationToken ct);
    Task DeleteProductAffinityPolicyAsync(Guid id, CancellationToken ct);

    Task<List<SlottingPolicyDto>> ListSlottingPoliciesAsync(Guid? facilityId, Guid? clientId, bool includeInactive, CancellationToken ct);
    Task<SlottingPolicyDto> UpdateSlottingPolicyAsync(Guid id, UpdateSlottingPolicyRequest request, CancellationToken ct);
    Task<SlottingPolicyDto> SetSlottingPolicyStatusAsync(Guid id, bool isActive, CancellationToken ct);
    Task DeleteSlottingPolicyAsync(Guid id, CancellationToken ct);
}
