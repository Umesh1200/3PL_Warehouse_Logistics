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
/// Forward-pick replenishment evaluation and execution service (MDM25-R01 / R03 / F01 / F03).
/// Enforces DB-authoritative Staff-only operational mutations, coordinated reserve commitment accounting,
/// max forward-pick bounds, stock lock-and-reload, and PutawaySafetyValidator destination safety checks.
/// </summary>
public sealed class ReplenishmentService : IReplenishmentService
{
    private const string ReplenishCoordLockScope = "REPLENISH_COORD";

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

    /// <summary>
    /// F01: Enforces DB-authoritative Staff-only identity for replenishment operational mutations.
    /// A Client with inventory:transfer and active facility access cannot execute Staff-only replenishment mutations.
    /// </summary>
    private async Task AuthorizeStaffReplenishmentMutationAsync(Guid clientId, Guid facilityId, CancellationToken ct)
    {
        if (!_currentUser.IsAuthenticated || !_currentUser.UserId.HasValue || _currentUser.UserId.Value == Guid.Empty)
        {
            throw new ForbiddenException("Authenticated staff identity is required for replenishment operations.");
        }

        if (_currentUser.UserType != UserType.Staff)
        {
            throw new ForbiddenException("Replenishment operational mutations are restricted to authorized warehouse staff.");
        }

        var partnerAuth = new PartnerMasterAuthorization(_context, _currentUser);
        var caller = await partnerAuth.VerifyAuthenticatedCallerAsync(ct);
        if (caller.UserType != UserType.Staff)
        {
            throw new ForbiddenException("Replenishment operational mutations are restricted to database-verified warehouse staff.");
        }

        await _auth.AuthorizeWriteAsync(clientId, facilityId, Permissions.Inventory.Transfer, ct);
    }

    public async Task<IReadOnlyList<ReplenishmentTaskDto>> EvaluateAndCreateTasksAsync(
        EvaluateReplenishmentRequest request,
        CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(request.ClientId, nameof(request.ClientId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(request.FacilityId, nameof(request.FacilityId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(request.ItemId, nameof(request.ItemId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(request.DestinationLocationId, nameof(request.DestinationLocationId));

        await AuthorizeStaffReplenishmentMutationAsync(request.ClientId, request.FacilityId, ct);

        return await _context.ExecuteWithOperationalCommitmentLockAsync(request.ClientId, [request.FacilityId], async () =>
        {
            await using var coordLock = await _context.AcquireScopedIdempotencyLockAsync(
                ReplenishCoordLockScope,
                request.FacilityId,
                request.ClientId.ToString("N"),
                ct);

            await AuthorizeStaffReplenishmentMutationAsync(request.ClientId, request.FacilityId, ct);
            await WarehouseInventoryDependencyGuard.EnsureFacilityIsActiveAsync(_context, request.FacilityId, ct);

            if (request.ItemId.HasValue)
            {
                var explicitItem = await _context.Items
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .FirstOrDefaultAsync(i => i.Id == request.ItemId.Value && i.ClientId == request.ClientId && !i.IsDeleted, ct);
                if (explicitItem?.IsSerialized == true)
                {
                    throw new InvalidDomainStateException(
                        $"Item '{explicitItem.Sku}' is serial-tracked; loose aggregate replenishment is not supported for serial-tracked inventory.");
                }
            }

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

            // Pre-identify candidate reserve StockOnHand IDs, lock in deterministic order, then reload authoritative balances
            var candidateReserveIds = await _context.StockOnHand
                .AsNoTracking()
                .Where(s => s.ClientId == request.ClientId &&
                            s.FacilityId == request.FacilityId &&
                            s.QtyAvailable > 0m &&
                            s.HandlingUnitId == null &&
                            !s.Item.IsDeleted &&
                            s.Item.Status == ItemStatus.Active &&
                            !s.Item.IsSerialized &&
                            (!request.ItemId.HasValue || s.ItemId == request.ItemId.Value) &&
                            !s.Location.IsDeleted &&
                            s.Location.IsActive &&
                            s.Location.Status == LocationStatus.Active &&
                            !s.Location.IsLocked &&
                            !s.Location.IsDamaged &&
                            !s.Location.IsReceiving &&
                            s.Location.LocationType != LocationType.StagingLane &&
                            (s.Location.Zone == null || s.Location.Zone.ZoneType != WarehouseZoneType.PickFace))
                .Select(s => s.Id)
                .OrderBy(id => id)
                .ToListAsync(ct);

            if (candidateReserveIds.Count == 0)
            {
                return [];
            }

            await using var reserveStockLocks = await _context.AcquireStockAllocationLocksAsync(candidateReserveIds, ct);

            // Authoritatively reload reserve stocks AFTER acquiring both coordLock and reserveStockLocks
            var reserveStocks = await _context.StockOnHand
                .AsNoTracking()
                .Include(s => s.Item)
                .Include(s => s.Lot)
                .Include(s => s.Location)
                    .ThenInclude(l => l.Zone)
                .Where(s => candidateReserveIds.Contains(s.Id) &&
                            s.QtyAvailable > 0m &&
                            s.HandlingUnitId == null &&
                            !s.Item.IsDeleted &&
                            s.Item.Status == ItemStatus.Active &&
                            !s.Item.IsSerialized &&
                            !s.Location.IsDeleted &&
                            s.Location.IsActive &&
                            s.Location.Status == LocationStatus.Active &&
                            !s.Location.IsLocked &&
                            !s.Location.IsDamaged &&
                            (s.Location.Zone == null ||
                             (s.Location.Zone.IsActive && !s.Location.Zone.IsDeleted &&
                              (!s.Location.Zone.DedicatedClientId.HasValue || s.Location.Zone.DedicatedClientId.Value == request.ClientId))))
                .OrderBy(s => s.Lot != null ? (s.Lot.ExpirationDate ?? DateTime.MaxValue) : DateTime.MaxValue)
                .ThenBy(s => s.ReceivedAtUtc ?? DateTime.MaxValue)
                .ThenBy(s => s.Id)
                .ToListAsync(ct);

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

            var committedByStockId = new Dictionary<Guid, decimal>();
            var committedByLegacyKey = new Dictionary<(Guid SourceLocId, Guid ItemId, Guid? LotId), decimal>();
            var committedByDestKey = new Dictionary<(Guid DestLocId, Guid ItemId), decimal>();

            foreach (var ot in openTasks)
            {
                if (ot.SourceStockOnHandId.HasValue)
                {
                    committedByStockId[ot.SourceStockOnHandId.Value] =
                        committedByStockId.GetValueOrDefault(ot.SourceStockOnHandId.Value) + ot.RequestedQty;
                }
                else
                {
                    var lkey = (ot.SourceLocationId, ot.ItemId, ot.LotId);
                    committedByLegacyKey[lkey] = committedByLegacyKey.GetValueOrDefault(lkey) + ot.RequestedQty;
                }

                var dkey = (ot.DestinationLocationId, ot.ItemId);
                committedByDestKey[dkey] = committedByDestKey.GetValueOrDefault(dkey) + ot.RequestedQty;
            }

            decimal GetEffectiveReserveAvailable(StockOnHand s)
            {
                var committed = committedByStockId.GetValueOrDefault(s.Id)
                    + committedByLegacyKey.GetValueOrDefault((s.LocationId, s.ItemId, s.LotId));
                return Math.Max(0m, s.QtyAvailable - committed);
            }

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

                    if (openTasks.Any(t => t.ItemId == itemId && t.DestinationLocationId == dest.Id) ||
                        createdTasks.Any(t => t.ItemId == itemId && t.DestinationLocationId == dest.Id))
                    {
                        continue;
                    }

                    var currentDestQty = existingDestStocks
                        .Where(s => s.LocationId == dest.Id && s.ItemId == itemId)
                        .Sum(s => s.QtyAvailable);
                    var outstandingDestCommitted = committedByDestKey.GetValueOrDefault((dest.Id, itemId));
                    var projectedDestQty = currentDestQty + outstandingDestCommitted;

                    if (projectedDestQty > policy.TriggerThresholdQty)
                    {
                        continue;
                    }

                    var rawNeeded = Math.Max(0m, policy.MaxForwardPickQty - projectedDestQty);
                    if (rawNeeded <= 0m)
                    {
                        continue;
                    }

                    var targetQty = ComputeBoundedReplenishmentQuantity(policy, rawNeeded);
                    if (targetQty <= 0m)
                    {
                        continue;
                    }

                    var candidateSource = itemGroup
                        .Where(s => s.LocationId != dest.Id &&
                                    (!policy.SourceZoneId.HasValue || s.Location.ZoneId == policy.SourceZoneId.Value) &&
                                    GetEffectiveReserveAvailable(s) > 0m)
                        .FirstOrDefault();

                    if (candidateSource == null)
                    {
                        continue;
                    }

                    var effectiveAvailable = GetEffectiveReserveAvailable(candidateSource);
                    var qtyToRequest = Math.Min(targetQty, effectiveAvailable);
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
                        SourceStockOnHandId = candidateSource.Id,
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

                    committedByStockId[candidateSource.Id] = committedByStockId.GetValueOrDefault(candidateSource.Id) + qtyToRequest;
                    committedByDestKey[(dest.Id, itemId)] = outstandingDestCommitted + qtyToRequest;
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

    internal static decimal ComputeBoundedReplenishmentQuantity(ReplenishmentPolicy policy, decimal rawNeeded)
    {
        if (rawNeeded <= 0m) return 0m;

        return policy.RoundingStrategy switch
        {
            ReplenishmentRoundingStrategy.ExactToMax => rawNeeded,
            ReplenishmentRoundingStrategy.FixedQty when policy.ReplenishmentQty is > 0m =>
                Math.Min(policy.ReplenishmentQty.Value, rawNeeded),
            ReplenishmentRoundingStrategy.RoundUpToMultiple when policy.ReplenishmentQty is > 0m =>
                ComputeBoundedMultiple(rawNeeded, policy.ReplenishmentQty.Value),
            _ => throw new ValidationException(nameof(policy.RoundingStrategy), $"Unsupported replenishment rounding configuration for policy '{policy.Name}'.")
        };
    }

    private static decimal ComputeBoundedMultiple(decimal rawNeeded, decimal multiple)
    {
        var roundedUp = Math.Ceiling(rawNeeded / multiple) * multiple;
        if (roundedUp <= rawNeeded)
        {
            return roundedUp;
        }

        var floored = Math.Floor(rawNeeded / multiple) * multiple;
        return floored > 0m ? floored : rawNeeded;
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
        if (_currentUser.UserType != UserType.Staff)
        {
            throw new ForbiddenException("Replenishment operational mutations are restricted to authorized warehouse staff.");
        }
        var preRead = await _context.ReplenishmentTasks
            .AsNoTracking()
            .Where(t => t.Id == id && !t.IsDeleted)
            .Select(t => new { t.ClientId, t.FacilityId })
            .FirstOrDefaultAsync(ct)
            ?? throw new EntityNotFoundException(nameof(ReplenishmentTask), id);

        await AuthorizeStaffReplenishmentMutationAsync(preRead.ClientId, preRead.FacilityId, ct);

        return await _context.ExecuteWithOperationalCommitmentLockAsync(preRead.ClientId, [preRead.FacilityId], async () =>
        {
            await using var coordLock = await _context.AcquireScopedIdempotencyLockAsync(
                ReplenishCoordLockScope,
                preRead.FacilityId,
                preRead.ClientId.ToString("N"),
                ct);

            await AuthorizeStaffReplenishmentMutationAsync(preRead.ClientId, preRead.FacilityId, ct);
            await WarehouseInventoryDependencyGuard.EnsureFacilityIsActiveAsync(_context, preRead.FacilityId, ct);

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
        if (_currentUser.UserType != UserType.Staff)
        {
            throw new ForbiddenException("Replenishment operational mutations are restricted to authorized warehouse staff.");
        }
        var preRead = await _context.ReplenishmentTasks
            .AsNoTracking()
            .Where(t => t.Id == id && !t.IsDeleted)
            .Select(t => new { t.ClientId, t.FacilityId, t.ItemId, t.SourceLocationId, t.DestinationLocationId })
            .FirstOrDefaultAsync(ct)
            ?? throw new EntityNotFoundException(nameof(ReplenishmentTask), id);

        await AuthorizeStaffReplenishmentMutationAsync(preRead.ClientId, preRead.FacilityId, ct);

        return await _context.ExecuteWithOperationalCommitmentLockAsync(preRead.ClientId, [preRead.FacilityId], async () =>
        {
            await using var coordLock = await _context.AcquireScopedIdempotencyLockAsync(
                ReplenishCoordLockScope,
                preRead.FacilityId,
                preRead.ClientId.ToString("N"),
                ct);

            await AuthorizeStaffReplenishmentMutationAsync(preRead.ClientId, preRead.FacilityId, ct);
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

            if (item.IsSerialized)
            {
                throw new InvalidDomainStateException($"Serial-tracked item '{item.Sku}' cannot be replenished via loose aggregate movement.");
            }

            var sourceLoc = await _context.Locations
                .Include(l => l.Zone)
                .FirstOrDefaultAsync(l => l.Id == task.SourceLocationId && l.FacilityId == task.FacilityId && !l.IsDeleted, ct)
                ?? throw new EntityNotFoundException(nameof(Location), task.SourceLocationId);

            if (!sourceLoc.IsActive || sourceLoc.Status != LocationStatus.Active || sourceLoc.IsLocked || sourceLoc.IsDamaged)
            {
                throw new InvalidDomainStateException($"Source location '{sourceLoc.LocationCode}' is inactive, locked, or damaged.");
            }

            if (sourceLoc.Zone != null && (!sourceLoc.Zone.IsActive || sourceLoc.Zone.IsDeleted ||
                (sourceLoc.Zone.DedicatedClientId.HasValue && sourceLoc.Zone.DedicatedClientId.Value != task.ClientId)))
            {
                throw new InvalidDomainStateException($"Source zone '{sourceLoc.Zone.ZoneCode}' is inactive or dedicated to another client.");
            }

            var destLoc = await _context.Locations
                .Include(l => l.Zone)
                .Include(l => l.StorageProfile)
                .FirstOrDefaultAsync(l => l.Id == task.DestinationLocationId && l.FacilityId == task.FacilityId && !l.IsDeleted, ct)
                ?? throw new EntityNotFoundException(nameof(Location), task.DestinationLocationId);

            if (!destLoc.IsActive || destLoc.Status != LocationStatus.Active || destLoc.IsLocked || destLoc.IsDamaged || !destLoc.IsStorable || !destLoc.IsPickable)
            {
                throw new InvalidDomainStateException($"Destination location '{destLoc.LocationCode}' is not eligible for forward-pick replenishment.");
            }

            if (destLoc.Zone != null && (!destLoc.Zone.IsActive || destLoc.Zone.IsDeleted ||
                (destLoc.Zone.DedicatedClientId.HasValue && destLoc.Zone.DedicatedClientId.Value != task.ClientId)))
            {
                throw new InvalidDomainStateException($"Destination zone '{destLoc.Zone.ZoneCode}' is inactive or dedicated to another client.");
            }

            if (destLoc.StorageProfile != null && (!destLoc.StorageProfile.IsPutawayAllowed ||
                (destLoc.StorageProfile.DedicatedClientId.HasValue && destLoc.StorageProfile.DedicatedClientId.Value != task.ClientId)))
            {
                throw new InvalidDomainStateException($"Destination storage profile does not permit replenishment for client '{task.ClientId}'.");
            }

            // Pre-identify source & destination StockOnHand IDs (AsNoTracking), lock in sorted order, then reload tracked rows!
            Guid? sourceStockId = task.SourceStockOnHandId;
            if (!sourceStockId.HasValue)
            {
                sourceStockId = await _context.StockOnHand
                    .AsNoTracking()
                    .Where(s => s.ClientId == task.ClientId &&
                                s.FacilityId == task.FacilityId &&
                                s.LocationId == task.SourceLocationId &&
                                s.ItemId == task.ItemId &&
                                s.LotId == task.LotId &&
                                s.HandlingUnitId == null)
                    .Select(s => (Guid?)s.Id)
                    .FirstOrDefaultAsync(ct);
            }

            if (!sourceStockId.HasValue)
            {
                throw new InvalidDomainStateException("Authoritative source reserve stock record not found for replenishment.");
            }

            var destStockId = await _context.StockOnHand
                .AsNoTracking()
                .Where(s => s.ClientId == task.ClientId &&
                            s.FacilityId == task.FacilityId &&
                            s.LocationId == task.DestinationLocationId &&
                            s.ItemId == task.ItemId &&
                            s.LotId == task.LotId &&
                            s.HandlingUnitId == null)
                .Select(s => (Guid?)s.Id)
                .FirstOrDefaultAsync(ct);

            var stockIdsToLock = destStockId.HasValue
                ? new[] { sourceStockId.Value, destStockId.Value }.Distinct().OrderBy(x => x).ToList()
                : new List<Guid> { sourceStockId.Value };

            await using var stockLock = await _context.AcquireStockAllocationLocksAsync(stockIdsToLock, ct);

            // Revalidate policy effective window, scope, zone references, and remaining destination requirement AFTER locks
            var nowUtc = DateTime.UtcNow;
            if (task.ReplenishmentPolicyId.HasValue)
            {
                var policy = await _context.ReplenishmentPolicies
                    .AsNoTracking()
                    .FirstOrDefaultAsync(p =>
                        p.Id == task.ReplenishmentPolicyId.Value &&
                        p.FacilityId == task.FacilityId &&
                        (p.ClientId == task.ClientId || p.ClientId == null) &&
                        !p.IsDeleted &&
                        p.IsActive &&
                        p.EffectiveFromUtc <= nowUtc &&
                        (!p.EffectiveToUtc.HasValue || p.EffectiveToUtc.Value >= nowUtc), ct)
                    ?? throw new InvalidDomainStateException("Referenced replenishment policy is inactive, expired, or out of scope.");

                if (policy.SourceZoneId.HasValue && sourceLoc.ZoneId != policy.SourceZoneId.Value)
                {
                    throw new InvalidDomainStateException($"Source location '{sourceLoc.LocationCode}' no longer matches policy '{policy.Name}' SourceZoneId.");
                }

                if (policy.DestinationZoneId.HasValue && destLoc.ZoneId != policy.DestinationZoneId.Value)
                {
                    throw new InvalidDomainStateException($"Destination location '{destLoc.LocationCode}' no longer matches policy '{policy.Name}' DestinationZoneId.");
                }

                // C02: Validate that governing policy remains applicable to task's item and active category inside execution locks
                if (policy.ItemId.HasValue && policy.ItemId.Value != task.ItemId)
                {
                    throw new InvalidDomainStateException(
                        $"Replenishment policy '{policy.Name}' ItemId restriction ('{policy.ItemId.Value}') no longer matches task item '{item.Sku}'.");
                }

                if (policy.ItemCategoryId.HasValue)
                {
                    var matchesActiveCategory = await _context.ItemCategoryMappings
                        .AsNoTracking()
                        .AnyAsync(m => m.ItemId == task.ItemId &&
                                       m.CategoryId == policy.ItemCategoryId.Value &&
                                       m.Category.IsActive, ct);

                    if (!matchesActiveCategory)
                    {
                        throw new InvalidDomainStateException(
                            $"Replenishment policy '{policy.Name}' ItemCategoryId restriction ({policy.ItemCategoryId.Value}) no longer matches task item '{item.Sku}'.");
                    }
                }

                var currentDestQty = await _context.StockOnHand
                    .AsNoTracking()
                    .Where(s => s.ClientId == task.ClientId &&
                                s.FacilityId == task.FacilityId &&
                                s.LocationId == task.DestinationLocationId &&
                                s.ItemId == task.ItemId)
                    .SumAsync(s => s.QtyAvailable, ct);

                if (currentDestQty + task.RequestedQty > policy.MaxForwardPickQty)
                {
                    throw new InvalidDomainStateException(
                        $"Completing replenishment of {task.RequestedQty} units would exceed policy '{policy.Name}' MaxForwardPickQty ({policy.MaxForwardPickQty}) given current destination balance ({currentDestQty}).");
                }
            }

            // Authoritatively load tracked sourceStock and destStock AFTER acquiring stock locks
            var sourceStock = await _context.StockOnHand
                .Include(s => s.Lot)
                .FirstOrDefaultAsync(s =>
                    s.Id == sourceStockId.Value &&
                    s.ClientId == task.ClientId &&
                    s.FacilityId == task.FacilityId &&
                    s.LocationId == task.SourceLocationId &&
                    s.ItemId == task.ItemId &&
                    s.LotId == task.LotId, ct)
                ?? throw new InvalidDomainStateException("Authoritative source reserve stock record not found or identity mismatch.");

            if (sourceStock.HandlingUnitId.HasValue)
            {
                throw new InvalidDomainStateException("Handling-unit-bound stock cannot be replenished via loose aggregate movement.");
            }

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

            var destLockKey = StockOnHand.BuildIdentityLockKey(
                task.ClientId, task.FacilityId, task.ItemId, task.DestinationLocationId, task.LotId, null);
            var destStock = await _context.ExecuteWithNamedAdvisoryLockAsync(destLockKey, async () =>
            {
                var existing = destStockId.HasValue
                    ? await _context.StockOnHand.FirstOrDefaultAsync(s => s.Id == destStockId.Value && s.HandlingUnitId == null, ct)
                    : await _context.StockOnHand.FirstOrDefaultAsync(s =>
                        s.ClientId == task.ClientId &&
                        s.FacilityId == task.FacilityId &&
                        s.ItemId == task.ItemId &&
                        s.LocationId == task.DestinationLocationId &&
                        s.LotId == task.LotId &&
                        s.HandlingUnitId == null, ct);

                if (existing == null)
                {
                    existing = new StockOnHand
                    {
                        ClientId = task.ClientId,
                        FacilityId = task.FacilityId,
                        ItemId = task.ItemId,
                        LocationId = task.DestinationLocationId,
                        LotId = task.LotId,
                        HandlingUnitId = null,
                        QtyAvailable = task.RequestedQty,
                        ReceivedAtUtc = sourceStock.ReceivedAtUtc ?? nowUtc
                    };
                    _context.StockOnHand.Add(existing);
                }
                else
                {
                    existing.QtyAvailable += task.RequestedQty;
                    existing.Version++;
                }
                return existing;
            }, ct);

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
                Notes = $"Forward-pick replenishment completed ({sourceLoc.LocationCode} -> {destLoc.LocationCode})."
            });

            task.ExecutedQty = task.RequestedQty;
            task.Status = ReplenishmentTaskStatus.Completed;
            task.CompletedByUserId = _currentUser.UserId;
            task.CompletedAtUtc = nowUtc;
            task.Version++;

            await _context.SaveChangesAsync(ct);
            return MapDto(task, item.Sku, sourceLoc.LocationCode, destLoc.LocationCode);
        }, ct);
    }

    public async Task<ReplenishmentTaskDto> CancelTaskAsync(Guid id, string? reason, CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(id, nameof(id));
        if (_currentUser.UserType != UserType.Staff)
        {
            throw new ForbiddenException("Replenishment operational mutations are restricted to authorized warehouse staff.");
        }
        var preRead = await _context.ReplenishmentTasks
            .AsNoTracking()
            .Where(t => t.Id == id && !t.IsDeleted)
            .Select(t => new { t.ClientId, t.FacilityId })
            .FirstOrDefaultAsync(ct)
            ?? throw new EntityNotFoundException(nameof(ReplenishmentTask), id);

        await AuthorizeStaffReplenishmentMutationAsync(preRead.ClientId, preRead.FacilityId, ct);

        return await _context.ExecuteWithOperationalCommitmentLockAsync(preRead.ClientId, [preRead.FacilityId], async () =>
        {
            await using var coordLock = await _context.AcquireScopedIdempotencyLockAsync(
                ReplenishCoordLockScope,
                preRead.FacilityId,
                preRead.ClientId.ToString("N"),
                ct);

            await AuthorizeStaffReplenishmentMutationAsync(preRead.ClientId, preRead.FacilityId, ct);
            await WarehouseInventoryDependencyGuard.EnsureFacilityIsActiveAsync(_context, preRead.FacilityId, ct);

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
