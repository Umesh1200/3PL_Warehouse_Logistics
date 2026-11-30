using MediatR;
using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Inventory;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using ValidationException = Warehouse3PL.Domain.Exceptions.ValidationException;

namespace Warehouse3PL.Application.Features.Items;

public record InventoryLotDto(
    Guid Id,
    Guid ClientId,
    Guid ItemId,
    string LotNumber,
    DateTime? ManufactureDate,
    DateTime? ExpirationDate,
    LotQaStatus QaStatus,
    string? QaNotes,
    bool IsExpired,
    int ConfigRevision);

public record InventorySerialDto(
    Guid Id,
    Guid ClientId,
    Guid ItemId,
    Guid LocationId,
    Guid? LotId,
    string SerialNumber,
    SerialStatus Status);

public record GetInventoryLotsQuery : PagedQuery, IRequest<PagedResult<InventoryLotDto>>
{
    public Guid? ClientId { get; init; }
    public Guid? ItemId { get; init; }
    public LotQaStatus? QaStatus { get; init; }
}

public record GetInventoryLotByIdQuery(Guid Id, Guid? ClientId = null) : IRequest<InventoryLotDto>;

public record SetInventoryLotQaStatusCommand(
    Guid Id,
    LotQaStatus QaStatus,
    string? QaNotes = null,
    Guid? ClientId = null,
    int? ExpectedConfigRevision = null) : IRequest<InventoryLotDto>;

public record GetInventorySerialsQuery : PagedQuery, IRequest<PagedResult<InventorySerialDto>>
{
    public Guid? ClientId { get; init; }
    public Guid? ItemId { get; init; }
    public SerialStatus? Status { get; init; }
}

public class GetInventoryLotsQueryHandler : IRequestHandler<GetInventoryLotsQuery, PagedResult<InventoryLotDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly PartnerMasterAuthorization _auth;

    public GetInventoryLotsQueryHandler(IApplicationDbContext context, PartnerMasterAuthorization auth)
    {
        _context = context;
        _auth = auth;
    }

    public async Task<PagedResult<InventoryLotDto>> Handle(GetInventoryLotsQuery request, CancellationToken cancellationToken)
    {
        var scope = await _auth.AuthorizeRecordAccessAsync(
            request.ClientId,
            allowClientSelf: true,
            PartnerAccessMode.Read,
            [Permissions.Inventory.View, Permissions.Inbound.QualityInspect, Permissions.Items.View],
            [Permissions.Inventory.View, Permissions.Items.View],
            cancellationToken);

        var query = _context.InventoryLots.IgnoreQueryFilters().AsNoTracking();

        if (scope.ScopedClientId.HasValue)
        {
            query = query.Where(l => l.ClientId == scope.ScopedClientId.Value);
        }
        else if (scope.AllowedClientIdsQuery is not null)
        {
            query = query.Where(l => scope.AllowedClientIdsQuery.Contains(l.ClientId));
        }

        if (request.ItemId.HasValue) query = query.Where(l => l.ItemId == request.ItemId.Value);
        if (request.QaStatus.HasValue) query = query.Where(l => l.QaStatus == request.QaStatus.Value);
        if (!string.IsNullOrWhiteSpace(request.SearchTerm))
        {
            var term = request.SearchTerm.Trim().ToUpperInvariant();
            query = query.Where(l => l.NormalizedLotNumber.Contains(term) || l.LotNumber.ToUpper().Contains(term));
        }

        var pageSize = Math.Clamp(request.PageSize, 1, 100);
        var pageNumber = Math.Max(1, request.PageNumber);
        var total = await query.CountAsync(cancellationToken);

        var items = await query
            .OrderBy(l => l.ExpirationDate)
            .ThenBy(l => l.LotNumber)
            .Skip((pageNumber - 1) * pageSize)
            .Take(pageSize)
            .Select(l => new InventoryLotDto(
                l.Id, l.ClientId, l.ItemId, l.LotNumber, l.ManufactureDate, l.ExpirationDate,
                l.QaStatus, l.QaNotes, l.ExpirationDate.HasValue && l.ExpirationDate.Value <= DateTime.UtcNow, l.ConfigRevision))
            .ToListAsync(cancellationToken);

        return new PagedResult<InventoryLotDto>(items, total, pageNumber, pageSize);
    }
}

public class GetInventoryLotByIdQueryHandler : IRequestHandler<GetInventoryLotByIdQuery, InventoryLotDto>
{
    private readonly IApplicationDbContext _context;
    private readonly PartnerMasterAuthorization _auth;

    public GetInventoryLotByIdQueryHandler(IApplicationDbContext context, PartnerMasterAuthorization auth)
    {
        _context = context;
        _auth = auth;
    }

    public async Task<InventoryLotDto> Handle(GetInventoryLotByIdQuery request, CancellationToken cancellationToken)
    {
        var lotClientId = await ItemMasterDependencyGuard.ResolveAuthorizedLotClientIdAsync(
            _context,
            _auth,
            request.Id,
            request.ClientId,
            allowClientSelf: true,
            PartnerAccessMode.Read,
            [Permissions.Inventory.View, Permissions.Inbound.QualityInspect, Permissions.Items.View],
            [Permissions.Inventory.View, Permissions.Items.View],
            cancellationToken);

        var lot = await _context.InventoryLots
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(l => l.Id == request.Id && l.ClientId == lotClientId, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(InventoryLot), request.Id);

        return new InventoryLotDto(
            lot.Id, lot.ClientId, lot.ItemId, lot.LotNumber, lot.ManufactureDate, lot.ExpirationDate,
            lot.QaStatus, lot.QaNotes, lot.IsExpired, lot.ConfigRevision);
    }
}

public class SetInventoryLotQaStatusCommandHandler : IRequestHandler<SetInventoryLotQaStatusCommand, InventoryLotDto>
{
    private readonly IApplicationDbContext _context;
    private readonly PartnerMasterAuthorization _auth;

    public SetInventoryLotQaStatusCommandHandler(IApplicationDbContext context, PartnerMasterAuthorization auth)
    {
        _context = context;
        _auth = auth;
    }

    public async Task<InventoryLotDto> Handle(SetInventoryLotQaStatusCommand request, CancellationToken cancellationToken)
    {
        var lotClientId = await ItemMasterDependencyGuard.ResolveAuthorizedLotClientIdAsync(
            _context,
            _auth,
            request.Id,
            request.ClientId,
            allowClientSelf: false,
            PartnerAccessMode.Mutate,
            [Permissions.Inbound.QualityInspect, Permissions.Inventory.Adjust],
            [],
            cancellationToken);

        if (!Enum.IsDefined(typeof(LotQaStatus), request.QaStatus))
        {
            throw new ValidationException(nameof(request.QaStatus), $"Unsupported LotQaStatus '{request.QaStatus}'.");
        }

        var lotItemId = await _context.InventoryLots
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(l => l.Id == request.Id && l.ClientId == lotClientId)
            .Select(l => l.ItemId)
            .FirstOrDefaultAsync(cancellationToken);

        return await _context.ExecuteWithItemLifecycleLockAsync(lotClientId, lotItemId, async () =>
        {
            var (caller, _) = await _auth.ResolveAuthorizedClientScopeAsync(
                lotClientId,
                allowClientSelf: false,
                cancellationToken,
                allowedStaffPermissions: [Permissions.Inbound.QualityInspect, Permissions.Inventory.Adjust],
                accessMode: PartnerAccessMode.Mutate);

            var lot = await _context.InventoryLots
                .IgnoreQueryFilters()
                .FirstOrDefaultAsync(l => l.Id == request.Id && l.ClientId == lotClientId, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(InventoryLot), request.Id);

            if (request.ExpectedConfigRevision.HasValue && request.ExpectedConfigRevision.Value != lot.ConfigRevision)
            {
                throw new ConcurrencyException("LOT_CONCURRENCY_CONFLICT", $"Lot '{lot.LotNumber}' was modified concurrently.");
            }

            if (request.QaStatus == LotQaStatus.Released && lot.IsExpired)
            {
                throw new DomainException($"Expired lot '{lot.LotNumber}' cannot be released.", "LOT_EXPIRED_CANNOT_RELEASE");
            }

            var lotStocks = await _context.StockOnHand
                .Where(s => s.ClientId == lotClientId && s.LotId == lot.Id)
                .ToListAsync(cancellationToken);

            if (!caller.IsSuperAdmin)
            {
                if (!caller.AssignedFacilityId.HasValue || caller.AssignedFacilityId.Value == Guid.Empty)
                {
                    throw new ForbiddenException("Facility-scoped Staff user has no assigned facility for Lot QA mutation.");
                }
                if (lotStocks.Any(s => s.FacilityId != caller.AssignedFacilityId.Value))
                {
                    throw new ForbiddenException("Facility-scoped Staff cannot perform Lot QA stock mutations affecting other facilities.");
                }
            }

            if (request.QaStatus != LotQaStatus.Released)
            {
                // Reconcile active unpicked allocations using RemainingToPickQuantity (including partially picked allocations)
                var activeAllocs = await _context.InventoryAllocations
                    .Include(a => a.OutboundOrderLine)
                    .Include(a => a.OutboundOrder)
                        .ThenInclude(o => o.Lines)
                    .Where(a => a.ClientId == lotClientId &&
                                a.LotId == lot.Id &&
                                !a.IsDeleted &&
                                (a.Status == AllocationStatus.Allocated || a.Status == AllocationStatus.PartiallyPicked))
                    .ToListAsync(cancellationToken);

                if (activeAllocs.Count > 0)
                {
                    if (!caller.IsSuperAdmin &&
                        activeAllocs.Any(a => a.OutboundOrder.FacilityId != caller.AssignedFacilityId!.Value))
                    {
                        throw new ForbiddenException("Facility-scoped Staff cannot release allocations in other facilities during Lot QA transition.");
                    }

                    var allocIds = activeAllocs.Select(a => a.Id).ToList();
                    var pendingPicks = await _context.PickTasks
                        .Where(p => allocIds.Contains(p.InventoryAllocationId) &&
                                    p.Status != PickTaskStatus.Completed &&
                                    p.Status != PickTaskStatus.ShortPicked &&
                                    p.Status != PickTaskStatus.Cancelled)
                        .ToListAsync(cancellationToken);

                    var touchedWaveIds = new HashSet<Guid>();
                    foreach (var p in pendingPicks)
                    {
                        p.Status = PickTaskStatus.Cancelled;
                        if (p.PickWaveId != Guid.Empty)
                            touchedWaveIds.Add(p.PickWaveId);
                    }

                    if (touchedWaveIds.Count > 0)
                    {
                        var waves = await _context.PickWaves
                            .Include(w => w.Tasks)
                            .Where(w => touchedWaveIds.Contains(w.Id))
                            .ToListAsync(cancellationToken);
                        foreach (var w in waves)
                        {
                            if (w.Tasks.All(t => t.Status == PickTaskStatus.Cancelled))
                                w.Status = PickWaveStatus.Cancelled;
                            else if (w.Tasks.All(t => t.Status is PickTaskStatus.Completed or PickTaskStatus.ShortPicked or PickTaskStatus.Cancelled))
                                w.Status = PickWaveStatus.Completed;
                        }
                    }

                    var allocStocks = lotStocks.ToDictionary(s => s.Id);
                    var touchedOrders = new Dictionary<Guid, OutboundOrder>();

                    foreach (var alloc in activeAllocs)
                    {
                        var releaseQty = alloc.RemainingToPickQuantity;
                        if (releaseQty <= 0m) continue;

                        if (allocStocks.TryGetValue(alloc.StockOnHandId, out var allocStock))
                        {
                            var binRelease = Math.Min(releaseQty, allocStock.QtyAllocated);
                            allocStock.QtyAllocated = Math.Max(0m, allocStock.QtyAllocated - binRelease);
                            allocStock.QtyAvailable += binRelease;
                            allocStock.Version++;
                        }

                        var reason = $"Lot QA {request.QaStatus}";
                        alloc.Release(releaseQty, caller.UserId, reason);
                        alloc.OutboundOrderLine?.Deallocate(releaseQty);
                        touchedOrders[alloc.OutboundOrderId] = alloc.OutboundOrder;
                    }

                    foreach (var order in touchedOrders.Values)
                    {
                        order.RecalculateAllocationStatus(caller.UserId, $"Lot QA {request.QaStatus}");
                        order.Version++;
                    }
                }

                foreach (var stock in lotStocks)
                {
                    decimal moved = 0m;
                    if (request.QaStatus == LotQaStatus.Hold && stock.QtyAvailable > 0)
                    {
                        moved = stock.QtyAvailable;
                        stock.QtyAvailable = 0m;
                        stock.QtyOnHold += moved;
                        stock.QtyQaHeld += moved;
                    }
                    else if (request.QaStatus is LotQaStatus.Quarantine or LotQaStatus.Rejected)
                    {
                        var fromAvail = stock.QtyAvailable;
                        var fromQaHold = Math.Min(stock.QtyOnHold, stock.QtyQaHeld);
                        moved = fromAvail + fromQaHold;
                        if (moved > 0)
                        {
                            stock.QtyAvailable = 0m;
                            stock.QtyOnHold -= fromQaHold;
                            stock.QtyQaHeld -= fromQaHold;
                            stock.QtyQuarantined += moved;
                            stock.QtyQaQuarantined += moved;
                        }
                    }

                    if (moved > 0)
                    {
                        stock.Version++;
                        _context.InventoryTransactions.Add(new InventoryTransaction
                        {
                            ClientId = lotClientId,
                            FacilityId = stock.FacilityId,
                            ItemId = stock.ItemId,
                            LotId = lot.Id,
                            FromLocationId = stock.LocationId,
                            ToLocationId = stock.LocationId,
                            TxType = InventoryTxType.StatusChange,
                            Quantity = moved,
                            ReferenceType = "LotQaStatus",
                            ReferenceId = lot.Id,
                            Notes = $"Lot QA transition to {request.QaStatus}"
                        });
                    }
                }
            }
            else
            {
                foreach (var stock in lotStocks)
                {
                    var releaseHold = Math.Min(stock.QtyOnHold, stock.QtyQaHeld);
                    var releaseQuar = Math.Min(stock.QtyQuarantined, stock.QtyQaQuarantined);
                    var releasedQty = releaseHold + releaseQuar;
                    if (releasedQty <= 0) continue;

                    stock.QtyOnHold -= releaseHold;
                    stock.QtyQaHeld -= releaseHold;
                    stock.QtyQuarantined -= releaseQuar;
                    stock.QtyQaQuarantined -= releaseQuar;
                    stock.QtyAvailable += releasedQty;
                    stock.Version++;
                    _context.InventoryTransactions.Add(new InventoryTransaction
                    {
                        ClientId = lotClientId,
                        FacilityId = stock.FacilityId,
                        ItemId = stock.ItemId,
                        LotId = lot.Id,
                        FromLocationId = stock.LocationId,
                        ToLocationId = stock.LocationId,
                        TxType = InventoryTxType.StatusChange,
                        Quantity = releasedQty,
                        ReferenceType = "LotQaStatus",
                        ReferenceId = lot.Id,
                        Notes = "Lot QA Released"
                    });
                }
            }

            lot.QaStatus = request.QaStatus;
            lot.QaNotes = request.QaNotes?.Trim();
            lot.QaUpdatedAt = DateTime.UtcNow;
            lot.QaUpdatedBy = caller.UserId;
            lot.ConfigRevision++;

            await _context.SaveChangesAsync(cancellationToken);

            return new InventoryLotDto(
                lot.Id, lot.ClientId, lot.ItemId, lot.LotNumber, lot.ManufactureDate, lot.ExpirationDate,
                lot.QaStatus, lot.QaNotes, lot.IsExpired, lot.ConfigRevision);
        }, cancellationToken);
    }
}

public class GetInventorySerialsQueryHandler : IRequestHandler<GetInventorySerialsQuery, PagedResult<InventorySerialDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly PartnerMasterAuthorization _auth;

    public GetInventorySerialsQueryHandler(IApplicationDbContext context, PartnerMasterAuthorization auth)
    {
        _context = context;
        _auth = auth;
    }

    public async Task<PagedResult<InventorySerialDto>> Handle(GetInventorySerialsQuery request, CancellationToken cancellationToken)
    {
        var scope = await _auth.AuthorizeRecordAccessAsync(
            request.ClientId,
            allowClientSelf: true,
            PartnerAccessMode.Read,
            [Permissions.Inventory.View, Permissions.Items.View],
            [Permissions.Inventory.View, Permissions.Items.View],
            cancellationToken);

        var query = _context.InventorySerials.IgnoreQueryFilters().AsNoTracking();

        if (scope.ScopedClientId.HasValue)
        {
            query = query.Where(s => s.ClientId == scope.ScopedClientId.Value);
        }
        else if (scope.AllowedClientIdsQuery is not null)
        {
            query = query.Where(s => scope.AllowedClientIdsQuery.Contains(s.ClientId));
        }

        if (request.ItemId.HasValue) query = query.Where(s => s.ItemId == request.ItemId.Value);
        if (request.Status.HasValue) query = query.Where(s => s.Status == request.Status.Value);
        if (!string.IsNullOrWhiteSpace(request.SearchTerm))
        {
            var term = request.SearchTerm.Trim().ToUpperInvariant();
            query = query.Where(s => s.NormalizedSerialNumber.Contains(term) || s.SerialNumber.ToUpper().Contains(term));
        }

        var pageSize = Math.Clamp(request.PageSize, 1, 100);
        var pageNumber = Math.Max(1, request.PageNumber);
        var total = await query.CountAsync(cancellationToken);

        var items = await query
            .OrderBy(s => s.SerialNumber)
            .Skip((pageNumber - 1) * pageSize)
            .Take(pageSize)
            .Select(s => new InventorySerialDto(s.Id, s.ClientId, s.ItemId, s.LocationId, s.LotId, s.SerialNumber, s.Status))
            .ToListAsync(cancellationToken);

        return new PagedResult<InventorySerialDto>(items, total, pageNumber, pageSize);
    }
}
