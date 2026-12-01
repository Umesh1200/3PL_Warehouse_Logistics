using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Application.Features.Putaway;
using Warehouse3PL.Application.Features.WarehouseMaster;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Inventory;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Infrastructure.Services.Inventory;

/// <summary>
/// Forward-pick replenishment evaluation and execution service (MDM25-R01).
/// Reuses PutawaySafetyValidator, OperationalSafetyFloorValidator, StockOnHand, and InventoryTransaction.
/// </summary>
public sealed class ReplenishmentService : IReplenishmentService
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserContext _currentUser;
    private readonly PolicyMasterAuthorization _auth;

    public ReplenishmentService(
        IApplicationDbContext context,
        ICurrentUserContext currentUser,
        PolicyMasterAuthorization? auth = null)
    {
        _context = context;
        _currentUser = currentUser;
        _auth = auth ?? new PolicyMasterAuthorization(context, currentUser);
    }

    public async Task<IReadOnlyList<ReplenishmentTaskDto>> EvaluateAndCreateTasksAsync(
        EvaluateReplenishmentRequest request,
        CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(request.ClientId, nameof(request.ClientId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(request.FacilityId, nameof(request.FacilityId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(request.ItemId, nameof(request.ItemId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(request.DestinationLocationId, nameof(request.DestinationLocationId));

        await _auth.AuthorizeWriteAsync(request.ClientId, request.FacilityId, Permissions.Inventory.Transfer, ct);

        return await _context.ExecuteWithOperationalCommitmentLockAsync(request.ClientId, [request.FacilityId], async () =>
        {
            await _auth.AuthorizeWriteAsync(request.ClientId, request.FacilityId, Permissions.Inventory.Transfer, ct);
            await WarehouseInventoryDependencyGuard.EnsureFacilityIsActiveAsync(_context, request.FacilityId, ct);

            await using var _ = await _context.AcquireScopedIdempotencyLockAsync(
                "REPLENISH_EVAL",
                request.FacilityId,
                request.ClientId.ToString("N"),
                ct);

            var destLocationsQuery = _context.Locations
                .AsNoTracking()
                .Include(l => l.Zone)
                .Include(l => l.StorageProfile)
                .Where(l => l.FacilityId == request.FacilityId &&
                            !l.IsDeleted &&
                            l.IsActive &&
                            l.Status == LocationStatus.Active &&
                            !l.IsLocked &&
                            !l.IsDamaged &&
                            l.IsStorable &&
                            l.IsPickable);

            if (request.DestinationLocationId.HasValue)
            {
                destLocationsQuery = destLocationsQuery.Where(l => l.Id == request.DestinationLocationId.Value);
            }
            else
            {
                destLocationsQuery = destLocationsQuery.Where(l => l.Zone != null && l.Zone.ZoneType == WarehouseZoneType.PickFace);
            }

            var destLocations = await destLocationsQuery
                .OrderBy(l => l.LocationCode)
                .ToListAsync(ct);

            if (destLocations.Count == 0)
            {
                return [];
            }

            var destLocIds = destLocations.Select(l => l.Id).ToList();

            var reserveStocks = await _context.StockOnHand
                .Include(s => s.Item)
                .Include(s => s.Lot)
                .Include(s => s.Location)
                    .ThenInclude(l => l.Zone)
                .Where(s => s.ClientId == request.ClientId &&
                            s.FacilityId == request.FacilityId &&
                            s.QtyAvailable > 0m &&
                            !s.Item.IsDeleted &&
                            s.Item.Status == ItemStatus.Active &&
                            (!request.ItemId.HasValue || s.ItemId == request.ItemId.Value) &&
                            !s.Location.IsDeleted &&
                            s.Location.IsActive &&
                            s.Location.Status == LocationStatus.Active &&
                            !s.Location.IsLocked &&
                            !s.Location.IsDamaged &&
                            !s.Location.IsReceiving &&
                            s.Location.LocationType != LocationType.StagingLane &&
                            (s.Location.Zone == null || s.Location.Zone.ZoneType != WarehouseZoneType.PickFace))
                .OrderBy(s => s.Lot != null ? (s.Lot.ExpirationDate ?? DateTime.MaxValue) : DateTime.MaxValue)
                .ThenBy(s => s.ReceivedAtUtc ?? DateTime.MaxValue)
                .ThenBy(s => s.Id)
                .ToListAsync(ct);

            if (reserveStocks.Count == 0)
            {
                return [];
            }

            var eligibleReserve = reserveStocks
                .Where(s => s.Lot == null || (s.Lot.QaStatus == LotQaStatus.Released && !s.Lot.IsExpired))
                .ToList();

            if (eligibleReserve.Count == 0)
            {
                return [];
            }

            var itemIds = eligibleReserve.Select(s => s.ItemId).Distinct().ToList();
            var categoryRows = await _context.ItemCategoryMappings
                .AsNoTracking()
                .Where(m => itemIds.Contains(m.ItemId) && m.Category.IsActive)
                .Select(m => new { m.ItemId, m.CategoryId })
                .ToListAsync(ct);
            var categoryMap = categoryRows
                .GroupBy(m => m.ItemId)
                .ToDictionary(g => g.Key, g => g.Select(x => x.CategoryId).ToList());

            var nowUtc = DateTime.UtcNow;
            var activePolicies = await _context.ReplenishmentPolicies
                .AsNoTracking()
                .Where(p => p.FacilityId == request.FacilityId &&
                            !p.IsDeleted &&
                            p.IsActive &&
                            p.EffectiveFromUtc <= nowUtc &&
                            (!p.EffectiveToUtc.HasValue || p.EffectiveToUtc.Value >= nowUtc) &&
                            (p.ClientId == request.ClientId || p.ClientId == null))
                .ToListAsync(ct);

            var existingDestStocks = await _context.StockOnHand
                .AsNoTracking()
                .Where(s => s.ClientId == request.ClientId &&
                            s.FacilityId == request.FacilityId &&
                            destLocIds.Contains(s.LocationId))
                .ToListAsync(ct);

            var openTasks = await _context.ReplenishmentTasks
                .AsNoTracking()
                .Where(t => t.ClientId == request.ClientId &&
                            t.FacilityId == request.FacilityId &&
                            !t.IsDeleted &&
                            (t.Status == ReplenishmentTaskStatus.PendingApproval || t.Status == ReplenishmentTaskStatus.Approved))
                .ToListAsync(ct);

            var createdTasks = new List<ReplenishmentTask>();
            var userId = _currentUser.UserId ?? Guid.Empty;

            foreach (var dest in destLocations)
            {
                if (dest.Zone != null && (!dest.Zone.IsActive || dest.Zone.IsDeleted ||
                    (dest.Zone.DedicatedClientId.HasValue && dest.Zone.DedicatedClientId.Value != request.ClientId)))
                {
                    continue;
                }

                if (dest.StorageProfile != null && (!dest.StorageProfile.IsPutawayAllowed ||
                    (dest.StorageProfile.DedicatedClientId.HasValue && dest.StorageProfile.DedicatedClientId.Value != request.ClientId)))
                {
                    continue;
                }

                foreach (var itemGroup in eligibleReserve.GroupBy(s => s.ItemId))
                {
                    var itemId = itemGroup.Key;
                    var item = itemGroup.First().Item;
                    var itemCategories = categoryMap.GetValueOrDefault(itemId) ?? [];

                    var policy = activePolicies
                        .Where(p => (p.ItemId == itemId || p.ItemId == null) &&
                                    (!p.ItemCategoryId.HasValue || itemCategories.Contains(p.ItemCategoryId.Value)) &&
                                    (!p.DestinationZoneId.HasValue || p.DestinationZoneId == dest.ZoneId))
                        .OrderBy(p => p.ClientId.HasValue ? 0 : 1)
                        .ThenBy(p => p.ItemId.HasValue ? 0 : (p.ItemCategoryId.HasValue ? 1 : 2))
                        .ThenBy(p => p.Priority)
                        .ThenBy(p => p.ItemCategoryId ?? int.MaxValue)
                        .ThenBy(p => p.Id)
                        .FirstOrDefault();

                    if (policy == null)
                    {
                        continue;
                    }

                    // Prevent duplicate open replenishment commitments
                    if (openTasks.Any(t => t.ItemId == itemId && t.DestinationLocationId == dest.Id) ||
                        createdTasks.Any(t => t.ItemId == itemId && t.DestinationLocationId == dest.Id))
                    {
                        continue;
                    }

                    var currentDestQty = existingDestStocks
                        .Where(s => s.LocationId == dest.Id && s.ItemId == itemId)
                        .Sum(s => s.QtyAvailable);

                    if (currentDestQty > policy.TriggerThresholdQty)
                    {
                        continue;
                    }

                    var rawNeeded = Math.Max(0m, policy.MaxForwardPickQty - currentDestQty);
                    if (rawNeeded <= 0m)
                    {
                        continue;
                    }

                    var targetQty = policy.RoundingStrategy switch
                    {
                        ReplenishmentRoundingStrategy.FixedQty => policy.ReplenishmentQty ?? rawNeeded,
                        ReplenishmentRoundingStrategy.RoundUpToMultiple when policy.ReplenishmentQty is > 0m =>
                            Math.Ceiling(rawNeeded / policy.ReplenishmentQty.Value) * policy.ReplenishmentQty.Value,
                        _ => rawNeeded
                    };

                    var candidateSource = itemGroup
                        .Where(s => s.LocationId != dest.Id &&
                                    (!policy.SourceZoneId.HasValue || s.Location.ZoneId == policy.SourceZoneId.Value))
                        .FirstOrDefault();

                    if (candidateSource == null)
                    {
                        continue;
                    }

                    var qtyToRequest = Math.Min(targetQty, candidateSource.QtyAvailable);
                    if (qtyToRequest <= 0m)
                    {
                        continue;
                    }

                    try
                    {
                        await PutawaySafetyValidator.ValidateDestinationSafetyAndCapacityAsync(
                            _context,
                            dest,
                            item,
                            qtyToRequest,
                            ct,
                            candidateSource.LotId);
                    }
                    catch (ValidationException)
                    {
                        continue;
                    }

                    var task = new ReplenishmentTask
                    {
                        ClientId = request.ClientId,
                        FacilityId = request.FacilityId,
                        ReplenishmentPolicyId = policy.Id,
                        ItemId = itemId,
                        SourceLocationId = candidateSource.LocationId,
                        DestinationLocationId = dest.Id,
                        LotId = candidateSource.LotId,
                        RequestedQty = qtyToRequest,
                        ExecutedQty = 0m,
                        Status = policy.ExecutionMode == ReplenishmentExecutionMode.AutoRelease
                            ? ReplenishmentTaskStatus.Approved
                            : ReplenishmentTaskStatus.PendingApproval,
                        Priority = policy.Priority,
                        RequestedByUserId = userId,
                        ApprovedByUserId = policy.ExecutionMode == ReplenishmentExecutionMode.AutoRelease ? userId : null,
                        ApprovedAtUtc = policy.ExecutionMode == ReplenishmentExecutionMode.AutoRelease ? nowUtc : null,
                        Notes = $"Replenishment evaluated by policy '{policy.Name}'."
                    };

                    _context.ReplenishmentTasks.Add(task);
                    createdTasks.Add(task);
                }
            }

            if (createdTasks.Count > 0)
            {
                await _context.SaveChangesAsync(ct);
            }

            return createdTasks.Select(t => MapDto(t,
                eligibleReserve.FirstOrDefault(s => s.ItemId == t.ItemId)?.Item.Sku,
                eligibleReserve.FirstOrDefault(s => s.LocationId == t.SourceLocationId)?.Location.LocationCode,
                destLocations.FirstOrDefault(l => l.Id == t.DestinationLocationId)?.LocationCode)).ToList();
        }, ct);
    }

    public async Task<IReadOnlyList<ReplenishmentTaskDto>> ListTasksAsync(
        Guid? facilityId,
        Guid? clientId,
        ReplenishmentTaskStatus? status,
        CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(facilityId, nameof(facilityId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(clientId, nameof(clientId));

        var (isStaff, _, scopedClientId, scopedFacilityId) = await _auth.AuthorizeReadAsync(
            clientId, facilityId, Permissions.Inventory.View, ct);

        var query = _context.ReplenishmentTasks
            .AsNoTracking()
            .Include(t => t.Item)
            .Include(t => t.SourceLocation)
            .Include(t => t.DestinationLocation)
            .Where(t => !t.IsDeleted);

        if (scopedFacilityId.HasValue)
        {
            query = query.Where(t => t.FacilityId == scopedFacilityId.Value);
        }

        if (!isStaff && scopedClientId.HasValue)
        {
            query = query.Where(t => t.ClientId == scopedClientId.Value);
        }
        else if (clientId.HasValue)
        {
            query = query.Where(t => t.ClientId == clientId.Value);
        }

        if (status.HasValue)
        {
            query = query.Where(t => t.Status == status.Value);
        }

        var rows = await query
            .OrderBy(t => t.Priority)
            .ThenByDescending(t => t.CreatedAt)
            .ToListAsync(ct);

        return rows.Select(t => MapDto(t, t.Item?.Sku, t.SourceLocation?.LocationCode, t.DestinationLocation?.LocationCode)).ToList();
    }

    public async Task<ReplenishmentTaskDto> GetTaskByIdAsync(Guid id, CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(id, nameof(id));
        var task = await _context.ReplenishmentTasks
            .AsNoTracking()
            .Include(t => t.Item)
            .Include(t => t.SourceLocation)
            .Include(t => t.DestinationLocation)
            .FirstOrDefaultAsync(t => t.Id == id && !t.IsDeleted, ct)
            ?? throw new EntityNotFoundException(nameof(ReplenishmentTask), id);

        await _auth.AuthorizeReadAsync(task.ClientId, task.FacilityId, Permissions.Inventory.View, ct);
        return MapDto(task, task.Item?.Sku, task.SourceLocation?.LocationCode, task.DestinationLocation?.LocationCode);
    }

    public async Task<ReplenishmentTaskDto> ApproveTaskAsync(Guid id, CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(id, nameof(id));
        var preRead = await _context.ReplenishmentTasks
            .AsNoTracking()
            .Where(t => t.Id == id && !t.IsDeleted)
            .Select(t => new { t.ClientId, t.FacilityId })
            .FirstOrDefaultAsync(ct)
            ?? throw new EntityNotFoundException(nameof(ReplenishmentTask), id);

        await _auth.AuthorizeWriteAsync(preRead.ClientId, preRead.FacilityId, Permissions.Inventory.Transfer, ct);

        return await _context.ExecuteWithOperationalCommitmentLockAsync(preRead.ClientId, [preRead.FacilityId], async () =>
        {
            await _auth.AuthorizeWriteAsync(preRead.ClientId, preRead.FacilityId, Permissions.Inventory.Transfer, ct);
            var task = await _context.ReplenishmentTasks
                .Include(t => t.Item)
                .Include(t => t.SourceLocation)
                .Include(t => t.DestinationLocation)
                .FirstOrDefaultAsync(t => t.Id == id && !t.IsDeleted, ct)
                ?? throw new EntityNotFoundException(nameof(ReplenishmentTask), id);

            if (task.Status == ReplenishmentTaskStatus.Approved)
            {
                return MapDto(task, task.Item?.Sku, task.SourceLocation?.LocationCode, task.DestinationLocation?.LocationCode);
            }

            if (task.Status != ReplenishmentTaskStatus.PendingApproval)
            {
                throw new InvalidDomainStateException($"Cannot approve replenishment task in '{task.Status}' status.");
            }

            task.Status = ReplenishmentTaskStatus.Approved;
            task.ApprovedByUserId = _currentUser.UserId;
            task.ApprovedAtUtc = DateTime.UtcNow;
            task.Version++;

            await _context.SaveChangesAsync(ct);
            return MapDto(task, task.Item?.Sku, task.SourceLocation?.LocationCode, task.DestinationLocation?.LocationCode);
        }, ct);
    }

    public async Task<ReplenishmentTaskDto> CompleteTaskAsync(Guid id, CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(id, nameof(id));
        var preRead = await _context.ReplenishmentTasks
            .AsNoTracking()
            .Where(t => t.Id == id && !t.IsDeleted)
            .Select(t => new { t.ClientId, t.FacilityId, t.ItemId, t.SourceLocationId, t.DestinationLocationId })
            .FirstOrDefaultAsync(ct)
            ?? throw new EntityNotFoundException(nameof(ReplenishmentTask), id);

        await _auth.AuthorizeWriteAsync(preRead.ClientId, preRead.FacilityId, Permissions.Inventory.Transfer, ct);

        return await _context.ExecuteWithOperationalCommitmentLockAsync(preRead.ClientId, [preRead.FacilityId], async () =>
        {
            await _auth.AuthorizeWriteAsync(preRead.ClientId, preRead.FacilityId, Permissions.Inventory.Transfer, ct);
            await WarehouseInventoryDependencyGuard.EnsureFacilityIsActiveAsync(_context, preRead.FacilityId, ct);

            await using var locLocks = await _context.AcquireMultiLocationExecutionLocksAsync(
                preRead.FacilityId,
                [preRead.SourceLocationId, preRead.DestinationLocationId],
                ct);

            await _context.AcquireSharedItemLifecycleLocksAsync([preRead.ItemId], ct);

            var task = await _context.ReplenishmentTasks
                .Include(t => t.Item)
                .Include(t => t.SourceLocation)
                .Include(t => t.DestinationLocation)
                .FirstOrDefaultAsync(t => t.Id == id && !t.IsDeleted, ct)
                ?? throw new EntityNotFoundException(nameof(ReplenishmentTask), id);

            if (task.Status == ReplenishmentTaskStatus.Completed)
            {
                return MapDto(task, task.Item?.Sku, task.SourceLocation?.LocationCode, task.DestinationLocation?.LocationCode);
            }

            if (task.Status != ReplenishmentTaskStatus.Approved)
            {
                throw new InvalidDomainStateException($"Replenishment task must be Approved before completion (current status: '{task.Status}').");
            }

            var item = await _context.Items
                .IgnoreQueryFilters()
                .FirstOrDefaultAsync(i => i.Id == task.ItemId && !i.IsDeleted && i.Status == ItemStatus.Active, ct)
                ?? throw new DomainException("Item is inactive or deleted.", "ITEM_INACTIVE");

            var destLoc = await _context.Locations
                .Include(l => l.Zone)
                .Include(l => l.StorageProfile)
                .FirstOrDefaultAsync(l => l.Id == task.DestinationLocationId && l.FacilityId == task.FacilityId && !l.IsDeleted, ct)
                ?? throw new EntityNotFoundException(nameof(Location), task.DestinationLocationId);

            var sourceStock = await _context.StockOnHand
                .Include(s => s.Lot)
                .FirstOrDefaultAsync(s =>
                    s.ClientId == task.ClientId &&
                    s.FacilityId == task.FacilityId &&
                    s.LocationId == task.SourceLocationId &&
                    s.ItemId == task.ItemId &&
                    s.LotId == task.LotId, ct)
                ?? throw new InvalidDomainStateException("Source reserve stock record not found for replenishment.");

            await using var stockLock = await _context.AcquireStockAllocationLocksAsync([sourceStock.Id], ct);

            if (sourceStock.Lot != null && (sourceStock.Lot.QaStatus != LotQaStatus.Released || sourceStock.Lot.IsExpired))
            {
                throw new InvalidDomainStateException("Reserve lot is restricted or expired and cannot be replenished to forward pick.");
            }

            if (sourceStock.QtyAvailable < task.RequestedQty)
            {
                throw new InvalidDomainStateException(
                    $"Insufficient available reserve stock ({sourceStock.QtyAvailable}) to fulfill replenishment quantity ({task.RequestedQty}).");
            }

            await PutawaySafetyValidator.ValidateDestinationSafetyAndCapacityAsync(
                _context,
                destLoc,
                item,
                task.RequestedQty,
                ct,
                task.LotId);

            sourceStock.QtyAvailable -= task.RequestedQty;
            sourceStock.Version++;

            var destStock = await _context.StockOnHand.FirstOrDefaultAsync(s =>
                s.ClientId == task.ClientId &&
                s.FacilityId == task.FacilityId &&
                s.LocationId == task.DestinationLocationId &&
                s.ItemId == task.ItemId &&
                s.LotId == task.LotId &&
                s.HandlingUnitId == null, ct);

            if (destStock == null)
            {
                destStock = new StockOnHand
                {
                    ClientId = task.ClientId,
                    FacilityId = task.FacilityId,
                    ItemId = task.ItemId,
                    LocationId = task.DestinationLocationId,
                    LotId = task.LotId,
                    QtyAvailable = task.RequestedQty,
                    ReceivedAtUtc = sourceStock.ReceivedAtUtc ?? DateTime.UtcNow
                };
                _context.StockOnHand.Add(destStock);
            }
            else
            {
                destStock.QtyAvailable += task.RequestedQty;
                destStock.Version++;
            }

            _context.InventoryTransactions.Add(new InventoryTransaction
            {
                ClientId = task.ClientId,
                FacilityId = task.FacilityId,
                ItemId = task.ItemId,
                LotId = task.LotId,
                FromLocationId = task.SourceLocationId,
                ToLocationId = task.DestinationLocationId,
                TxType = InventoryTxType.Move,
                Quantity = task.RequestedQty,
                ReferenceType = "REPLENISHMENT_TASK",
                ReferenceId = task.Id,
                UserId = _currentUser.UserId,
                Notes = $"Forward-pick replenishment completed ({task.SourceLocation?.LocationCode} -> {destLoc.LocationCode})."
            });

            task.ExecutedQty = task.RequestedQty;
            task.Status = ReplenishmentTaskStatus.Completed;
            task.CompletedByUserId = _currentUser.UserId;
            task.CompletedAtUtc = DateTime.UtcNow;
            task.Version++;

            await _context.SaveChangesAsync(ct);
            return MapDto(task, item.Sku, task.SourceLocation?.LocationCode, destLoc.LocationCode);
        }, ct);
    }

    public async Task<ReplenishmentTaskDto> CancelTaskAsync(Guid id, string? reason, CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(id, nameof(id));
        var preRead = await _context.ReplenishmentTasks
            .AsNoTracking()
            .Where(t => t.Id == id && !t.IsDeleted)
            .Select(t => new { t.ClientId, t.FacilityId })
            .FirstOrDefaultAsync(ct)
            ?? throw new EntityNotFoundException(nameof(ReplenishmentTask), id);

        await _auth.AuthorizeWriteAsync(preRead.ClientId, preRead.FacilityId, Permissions.Inventory.Transfer, ct);

        return await _context.ExecuteWithOperationalCommitmentLockAsync(preRead.ClientId, [preRead.FacilityId], async () =>
        {
            await _auth.AuthorizeWriteAsync(preRead.ClientId, preRead.FacilityId, Permissions.Inventory.Transfer, ct);
            var task = await _context.ReplenishmentTasks
                .Include(t => t.Item)
                .Include(t => t.SourceLocation)
                .Include(t => t.DestinationLocation)
                .FirstOrDefaultAsync(t => t.Id == id && !t.IsDeleted, ct)
                ?? throw new EntityNotFoundException(nameof(ReplenishmentTask), id);

            if (task.Status == ReplenishmentTaskStatus.Completed)
            {
                throw new InvalidDomainStateException("Cannot cancel a completed replenishment task.");
            }

            if (task.Status != ReplenishmentTaskStatus.Cancelled)
            {
                task.Status = ReplenishmentTaskStatus.Cancelled;
                if (!string.IsNullOrWhiteSpace(reason))
                {
                    task.Notes = $"{task.Notes} [Cancelled: {reason.Trim()}]".Trim();
                }
                task.Version++;
                await _context.SaveChangesAsync(ct);
            }

            return MapDto(task, task.Item?.Sku, task.SourceLocation?.LocationCode, task.DestinationLocation?.LocationCode);
        }, ct);
    }

    private static ReplenishmentTaskDto MapDto(ReplenishmentTask t, string? sku, string? sourceCode, string? destCode) => new(
        t.Id, t.ClientId, t.FacilityId, t.ReplenishmentPolicyId, t.ItemId, sku,
        t.SourceLocationId, sourceCode, t.DestinationLocationId, destCode, t.LotId,
        t.RequestedQty, t.ExecutedQty, t.Status, t.Priority,
        t.ApprovedByUserId, t.ApprovedAtUtc, t.CompletedByUserId, t.CompletedAtUtc,
        t.Notes, t.Version);
}
