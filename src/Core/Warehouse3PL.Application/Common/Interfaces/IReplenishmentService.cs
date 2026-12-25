using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Application.Common.Interfaces;

public sealed record ReplenishmentTaskDto(
    Guid Id,
    Guid ClientId,
    Guid FacilityId,
    Guid? ReplenishmentPolicyId,
    Guid ItemId,
    string? Sku,
    Guid SourceLocationId,
    string? SourceLocationCode,
    Guid DestinationLocationId,
    string? DestinationLocationCode,
    Guid? LotId,
    decimal RequestedQty,
    decimal ExecutedQty,
    ReplenishmentTaskStatus Status,
    int Priority,
    Guid? ApprovedByUserId,
    DateTime? ApprovedAtUtc,
    Guid? CompletedByUserId,
    DateTime? CompletedAtUtc,
    string? Notes,
    uint Version);

public sealed record EvaluateReplenishmentRequest(
    Guid ClientId,
    Guid FacilityId,
    Guid? ItemId = null,
    Guid? DestinationLocationId = null);

public interface IReplenishmentService
{
    Task<IReadOnlyList<ReplenishmentTaskDto>> EvaluateAndCreateTasksAsync(EvaluateReplenishmentRequest request, CancellationToken ct);
    Task<IReadOnlyList<ReplenishmentTaskDto>> ListTasksAsync(Guid? facilityId, Guid? clientId, ReplenishmentTaskStatus? status, CancellationToken ct);
    Task<ReplenishmentTaskDto> GetTaskByIdAsync(Guid id, CancellationToken ct);
    Task<ReplenishmentTaskDto> ApproveTaskAsync(Guid id, CancellationToken ct);
    Task<ReplenishmentTaskDto> CompleteTaskAsync(Guid id, CancellationToken ct);
    Task<ReplenishmentTaskDto> CancelTaskAsync(Guid id, string? reason, CancellationToken ct);
}
