using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Application.Common.Interfaces;

public sealed record WavePolicyDto(
    Guid Id,
    Guid? ClientId,
    PolicyScope PolicyScope,
    Guid FacilityId,
    string Name,
    PickWaveType DefaultWaveType,
    PickWaveType? AllowedWaveType,
    int MaxOrdersPerWave,
    int? MaxOrderLinesPerWave,
    decimal? MaxUnitsPerWave,
    WaveGroupingCriteria GroupingCriteria,
    bool AllowPartialAllocatedOrders,
    bool AutoReleaseOnCreate,
    TimeSpan? ShippingCutoffTimeUtc,
    PickingMethod PickingMethod,
    int Priority,
    DateTime EffectiveFromUtc,
    DateTime? EffectiveToUtc,
    int ConfigRevision,
    bool IsActive,
    uint Version);

public sealed record CreateWavePolicyRequest(
    Guid? ClientId,
    Guid FacilityId,
    string Name,
    PickWaveType DefaultWaveType = PickWaveType.BatchPick,
    PickWaveType? AllowedWaveType = null,
    int MaxOrdersPerWave = 20,
    int? MaxOrderLinesPerWave = null,
    decimal? MaxUnitsPerWave = null,
    WaveGroupingCriteria GroupingCriteria = WaveGroupingCriteria.None,
    bool AllowPartialAllocatedOrders = true,
    bool AutoReleaseOnCreate = false,
    TimeSpan? ShippingCutoffTimeUtc = null,
    PickingMethod PickingMethod = PickingMethod.Discrete,
    int Priority = 100,
    DateTime? EffectiveFromUtc = null,
    DateTime? EffectiveToUtc = null);

public sealed record UpdateWavePolicyRequest(
    string Name,
    PickWaveType DefaultWaveType,
    PickWaveType? AllowedWaveType,
    int MaxOrdersPerWave,
    int? MaxOrderLinesPerWave,
    decimal? MaxUnitsPerWave,
    WaveGroupingCriteria GroupingCriteria,
    bool AllowPartialAllocatedOrders,
    bool AutoReleaseOnCreate,
    TimeSpan? ShippingCutoffTimeUtc,
    PickingMethod PickingMethod,
    int Priority,
    DateTime EffectiveFromUtc,
    DateTime? EffectiveToUtc);

public sealed record ReplenishmentPolicyDto(
    Guid Id,
    Guid? ClientId,
    PolicyScope PolicyScope,
    Guid FacilityId,
    int? ItemCategoryId,
    Guid? ItemId,
    Guid? SourceZoneId,
    Guid? DestinationZoneId,
    string Name,
    decimal MinForwardPickQty,
    decimal MaxForwardPickQty,
    decimal TriggerThresholdQty,
    decimal? ReplenishmentQty,
    ReplenishmentRoundingStrategy RoundingStrategy,
    ReplenishmentExecutionMode ExecutionMode,
    int Priority,
    DateTime EffectiveFromUtc,
    DateTime? EffectiveToUtc,
    int ConfigRevision,
    bool IsActive,
    uint Version);

public sealed record CreateReplenishmentPolicyRequest(
    Guid? ClientId,
    Guid FacilityId,
    int? ItemCategoryId,
    Guid? ItemId,
    Guid? SourceZoneId,
    Guid? DestinationZoneId,
    string Name,
    decimal MinForwardPickQty = 5m,
    decimal MaxForwardPickQty = 50m,
    decimal TriggerThresholdQty = 10m,
    decimal? ReplenishmentQty = null,
    ReplenishmentRoundingStrategy RoundingStrategy = ReplenishmentRoundingStrategy.ExactToMax,
    ReplenishmentExecutionMode ExecutionMode = ReplenishmentExecutionMode.ManualApproval,
    int Priority = 100,
    DateTime? EffectiveFromUtc = null,
    DateTime? EffectiveToUtc = null);

public sealed record UpdateReplenishmentPolicyRequest(
    int? ItemCategoryId,
    Guid? ItemId,
    Guid? SourceZoneId,
    Guid? DestinationZoneId,
    string Name,
    decimal MinForwardPickQty,
    decimal MaxForwardPickQty,
    decimal TriggerThresholdQty,
    decimal? ReplenishmentQty,
    ReplenishmentRoundingStrategy RoundingStrategy,
    ReplenishmentExecutionMode ExecutionMode,
    int Priority,
    DateTime EffectiveFromUtc,
    DateTime? EffectiveToUtc);

public sealed record CycleCountPolicyDto(
    Guid Id,
    Guid? ClientId,
    PolicyScope PolicyScope,
    Guid FacilityId,
    Guid? ZoneId,
    int? ItemCategoryId,
    Guid? ItemId,
    string Name,
    CycleCountType? CountType,
    int AbcClassACountIntervalDays,
    int AbcClassBCountIntervalDays,
    int AbcClassCCountIntervalDays,
    bool RequireBlindCount,
    decimal AbsoluteQtyTolerance,
    decimal PercentageTolerance,
    CycleCountToleranceMode ToleranceCombinationMode,
    decimal? RecountThresholdQty,
    int MaxRecountAttempts,
    bool RequireSupervisorApproval,
    bool AllowAutoReconcileWithinTolerance,
    int Priority,
    DateTime EffectiveFromUtc,
    DateTime? EffectiveToUtc,
    int ConfigRevision,
    bool IsActive,
    uint Version);

public sealed record CreateCycleCountPolicyRequest(
    Guid? ClientId,
    Guid FacilityId,
    Guid? ZoneId,
    int? ItemCategoryId,
    Guid? ItemId,
    string Name,
    CycleCountType? CountType = null,
    int AbcClassACountIntervalDays = 30,
    int AbcClassBCountIntervalDays = 90,
    int AbcClassCCountIntervalDays = 180,
    bool RequireBlindCount = false,
    decimal AbsoluteQtyTolerance = 0m,
    decimal PercentageTolerance = 0m,
    CycleCountToleranceMode ToleranceCombinationMode = CycleCountToleranceMode.EitherWithinTolerance,
    decimal? RecountThresholdQty = null,
    int MaxRecountAttempts = 2,
    bool RequireSupervisorApproval = true,
    bool AllowAutoReconcileWithinTolerance = false,
    int Priority = 100,
    DateTime? EffectiveFromUtc = null,
    DateTime? EffectiveToUtc = null);

public sealed record UpdateCycleCountPolicyRequest(
    Guid? ZoneId,
    int? ItemCategoryId,
    Guid? ItemId,
    string Name,
    CycleCountType? CountType,
    int AbcClassACountIntervalDays,
    int AbcClassBCountIntervalDays,
    int AbcClassCCountIntervalDays,
    bool RequireBlindCount,
    decimal AbsoluteQtyTolerance,
    decimal PercentageTolerance,
    CycleCountToleranceMode ToleranceCombinationMode,
    decimal? RecountThresholdQty,
    int MaxRecountAttempts,
    bool RequireSupervisorApproval,
    bool AllowAutoReconcileWithinTolerance,
    int Priority,
    DateTime EffectiveFromUtc,
    DateTime? EffectiveToUtc);

public interface IMdm25PolicyMasterService
{
    // WavePolicy
    Task<IReadOnlyList<WavePolicyDto>> ListWavePoliciesAsync(Guid? facilityId, Guid? clientId, bool? isActive, CancellationToken ct);
    Task<WavePolicyDto> GetWavePolicyAsync(Guid id, CancellationToken ct);
    Task<WavePolicyDto?> ResolveEffectiveWavePolicyAsync(Guid facilityId, Guid? clientId, CancellationToken ct);
    Task<WavePolicyDto> CreateWavePolicyAsync(CreateWavePolicyRequest request, CancellationToken ct);
    Task<WavePolicyDto> UpdateWavePolicyAsync(Guid id, UpdateWavePolicyRequest request, CancellationToken ct);
    Task<WavePolicyDto> SetWavePolicyStatusAsync(Guid id, bool isActive, CancellationToken ct);
    Task DeleteWavePolicyAsync(Guid id, CancellationToken ct);

    // ReplenishmentPolicy
    Task<IReadOnlyList<ReplenishmentPolicyDto>> ListReplenishmentPoliciesAsync(Guid? facilityId, Guid? clientId, int? itemCategoryId, Guid? itemId, bool? isActive, CancellationToken ct);
    Task<ReplenishmentPolicyDto> GetReplenishmentPolicyAsync(Guid id, CancellationToken ct);
    Task<ReplenishmentPolicyDto?> ResolveEffectiveReplenishmentPolicyAsync(Guid facilityId, Guid clientId, Guid itemId, CancellationToken ct);
    Task<ReplenishmentPolicyDto> CreateReplenishmentPolicyAsync(CreateReplenishmentPolicyRequest request, CancellationToken ct);
    Task<ReplenishmentPolicyDto> UpdateReplenishmentPolicyAsync(Guid id, UpdateReplenishmentPolicyRequest request, CancellationToken ct);
    Task<ReplenishmentPolicyDto> SetReplenishmentPolicyStatusAsync(Guid id, bool isActive, CancellationToken ct);
    Task DeleteReplenishmentPolicyAsync(Guid id, CancellationToken ct);

    // CycleCountPolicy
    Task<IReadOnlyList<CycleCountPolicyDto>> ListCycleCountPoliciesAsync(Guid? facilityId, Guid? clientId, Guid? zoneId, int? itemCategoryId, Guid? itemId, bool? isActive, CancellationToken ct);
    Task<CycleCountPolicyDto> GetCycleCountPolicyAsync(Guid id, CancellationToken ct);
    Task<CycleCountPolicyDto?> ResolveEffectiveCycleCountPolicyAsync(Guid facilityId, Guid? clientId, Guid? zoneId, Guid? itemId, CancellationToken ct, CycleCountType? countType = null);
    Task<CycleCountPolicyDto> CreateCycleCountPolicyAsync(CreateCycleCountPolicyRequest request, CancellationToken ct);
    Task<CycleCountPolicyDto> UpdateCycleCountPolicyAsync(Guid id, UpdateCycleCountPolicyRequest request, CancellationToken ct);
    Task<CycleCountPolicyDto> SetCycleCountPolicyStatusAsync(Guid id, bool isActive, CancellationToken ct);
    Task DeleteCycleCountPolicyAsync(Guid id, CancellationToken ct);
}
