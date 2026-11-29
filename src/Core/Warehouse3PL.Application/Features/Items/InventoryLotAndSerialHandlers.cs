using MediatR;
using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Inventory;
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
        var caller = await _auth.VerifyAuthenticatedCallerAsync(cancellationToken);
        if (caller.UserType == UserType.Driver)
        {
            throw new ForbiddenException("Driver accounts cannot access Inventory Lot records.");
        }

        var query = _context.InventoryLots.IgnoreQueryFilters().AsNoTracking();

        if (caller.UserType == UserType.Client)
        {
            var (_, authorizedClientId) = await _auth.ResolveAuthorizedClientScopeAsync(
                request.ClientId,
                allowClientSelf: true,
                cancellationToken,
                allowedStaffPermissions: [Permissions.Inventory.View, Permissions.Inbound.QualityInspect, Permissions.Items.View],
                allowedClientPermissions: [Permissions.Inventory.View, Permissions.Items.View],
                accessMode: PartnerAccessMode.Read);
            query = query.Where(l => l.ClientId == authorizedClientId);
        }
        else
        {
            if (!caller.Permissions.Contains(Permissions.Inventory.View) &&
                !caller.Permissions.Contains(Permissions.Inbound.QualityInspect) &&
                !caller.Permissions.Contains(Permissions.Items.View))
            {
                throw new ForbiddenException("Missing required lot view permission.");
            }

            if (request.ClientId.HasValue)
            {
                var (_, cid) = await _auth.ResolveAuthorizedClientScopeAsync(
                    request.ClientId.Value,
                    allowClientSelf: false,
                    cancellationToken,
                    allowedStaffPermissions: [Permissions.Inventory.View, Permissions.Inbound.QualityInspect, Permissions.Items.View],
                    accessMode: PartnerAccessMode.Read);
                query = query.Where(l => l.ClientId == cid);
            }
            else if (!caller.IsSuperAdmin)
            {
                if (!caller.AssignedFacilityId.HasValue)
                {
                    throw new ForbiddenException("Staff user without an assigned facility cannot list multi-tenant lots.");
                }
                var facId = caller.AssignedFacilityId.Value;
                var accessibleClients = _context.ClientFacilityAccesses
                    .IgnoreQueryFilters().AsNoTracking()
                    .Where(a => a.FacilityId == facId)
                    .Select(a => a.ClientId);
                query = query.Where(l => accessibleClients.Contains(l.ClientId));
            }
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
        var lot = await _context.InventoryLots
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(l => l.Id == request.Id, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(InventoryLot), request.Id);

        PartnerMasterAuthorization.EnsureNoConflictingIdentifiers("CLIENT_ID_CONFLICT", request.ClientId, lot.ClientId, "Requested ClientId does not match Lot ClientId.");

        await _auth.ResolveAuthorizedClientScopeAsync(
            lot.ClientId,
            allowClientSelf: true,
            cancellationToken,
            allowedStaffPermissions: [Permissions.Inventory.View, Permissions.Inbound.QualityInspect, Permissions.Items.View],
            allowedClientPermissions: [Permissions.Inventory.View, Permissions.Items.View],
            accessMode: PartnerAccessMode.Read);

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
        if (!Enum.IsDefined(typeof(LotQaStatus), request.QaStatus))
        {
            throw new ValidationException(nameof(request.QaStatus), $"Unsupported LotQaStatus '{request.QaStatus}'.");
        }

        var lotMeta = await _context.InventoryLots
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(l => l.Id == request.Id)
            .Select(l => new { l.ClientId, l.ItemId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(InventoryLot), request.Id);

        PartnerMasterAuthorization.EnsureNoConflictingIdentifiers("CLIENT_ID_CONFLICT", request.ClientId, lotMeta.ClientId, "Requested ClientId does not match Lot ClientId.");

        var (caller, _) = await _auth.ResolveAuthorizedClientScopeAsync(
            lotMeta.ClientId,
            allowClientSelf: false,
            cancellationToken,
            allowedStaffPermissions: [Permissions.Inbound.QualityInspect, Permissions.Inventory.Adjust],
            accessMode: PartnerAccessMode.Mutate);

        return await _context.ExecuteWithItemLifecycleLockAsync(lotMeta.ClientId, lotMeta.ItemId, async () =>
        {
            var lot = await _context.InventoryLots
                .IgnoreQueryFilters()
                .FirstOrDefaultAsync(l => l.Id == request.Id && l.ClientId == lotMeta.ClientId, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(InventoryLot), request.Id);

            if (request.ExpectedConfigRevision.HasValue && request.ExpectedConfigRevision.Value != lot.ConfigRevision)
            {
                throw new ConcurrencyException("LOT_CONCURRENCY_CONFLICT", $"Lot '{lot.LotNumber}' was modified concurrently.");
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
        var caller = await _auth.VerifyAuthenticatedCallerAsync(cancellationToken);
        if (caller.UserType == UserType.Driver)
        {
            throw new ForbiddenException("Driver accounts cannot access Inventory Serial records.");
        }

        var query = _context.InventorySerials.IgnoreQueryFilters().AsNoTracking();

        if (caller.UserType == UserType.Client)
        {
            var (_, authorizedClientId) = await _auth.ResolveAuthorizedClientScopeAsync(
                request.ClientId,
                allowClientSelf: true,
                cancellationToken,
                allowedStaffPermissions: [Permissions.Inventory.View, Permissions.Items.View],
                allowedClientPermissions: [Permissions.Inventory.View, Permissions.Items.View],
                accessMode: PartnerAccessMode.Read);
            query = query.Where(s => s.ClientId == authorizedClientId);
        }
        else
        {
            if (!caller.Permissions.Contains(Permissions.Inventory.View) && !caller.Permissions.Contains(Permissions.Items.View))
            {
                throw new ForbiddenException("Missing required serial view permission.");
            }

            if (request.ClientId.HasValue)
            {
                var (_, cid) = await _auth.ResolveAuthorizedClientScopeAsync(
                    request.ClientId.Value,
                    allowClientSelf: false,
                    cancellationToken,
                    allowedStaffPermissions: [Permissions.Inventory.View, Permissions.Items.View],
                    accessMode: PartnerAccessMode.Read);
                query = query.Where(s => s.ClientId == cid);
            }
            else if (!caller.IsSuperAdmin)
            {
                if (!caller.AssignedFacilityId.HasValue)
                {
                    throw new ForbiddenException("Staff user without an assigned facility cannot list multi-tenant serials.");
                }
                var facId = caller.AssignedFacilityId.Value;
                var accessibleClients = _context.ClientFacilityAccesses
                    .IgnoreQueryFilters().AsNoTracking()
                    .Where(a => a.FacilityId == facId)
                    .Select(a => a.ClientId);
                query = query.Where(s => accessibleClients.Contains(s.ClientId));
            }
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
