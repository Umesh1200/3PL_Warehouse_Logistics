using MediatR;
using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Application.Features.Items.Queries.GetItems;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using ValidationException = Warehouse3PL.Domain.Exceptions.ValidationException;

namespace Warehouse3PL.Application.Features.Items;

public record ItemBarcodeDto(
    Guid Id,
    Guid ClientId,
    Guid ItemId,
    string BarcodeValue,
    BarcodeSymbology Symbology,
    Guid? PackagingUnitId,
    bool IsPrimary,
    bool IsActive);

public record GetItemBarcodesQuery(Guid ItemId, Guid? ClientId = null) : IRequest<List<ItemBarcodeDto>>;
public record LookupItemByBarcodeQuery(string Barcode, Guid? ClientId = null) : IRequest<ItemDto>;

public record AddItemBarcodeCommand(
    Guid ItemId,
    string BarcodeValue,
    BarcodeSymbology Symbology = BarcodeSymbology.EAN_13,
    Guid? PackagingUnitId = null,
    bool IsPrimary = false,
    Guid? ClientId = null) : IRequest<ItemBarcodeDto>;

public record SetPrimaryItemBarcodeCommand(Guid ItemId, Guid BarcodeId, Guid? ClientId = null) : IRequest<ItemBarcodeDto>;
public record DeactivateItemBarcodeCommand(Guid ItemId, Guid BarcodeId, Guid? ClientId = null) : IRequest<Unit>;

public class GetItemBarcodesQueryHandler : IRequestHandler<GetItemBarcodesQuery, List<ItemBarcodeDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly PartnerMasterAuthorization _auth;

    public GetItemBarcodesQueryHandler(IApplicationDbContext context, PartnerMasterAuthorization auth)
    {
        _context = context;
        _auth = auth;
    }

    public async Task<List<ItemBarcodeDto>> Handle(GetItemBarcodesQuery request, CancellationToken cancellationToken)
    {
        var itemClientId = await _context.Items
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(i => i.Id == request.ItemId && !i.IsDeleted)
            .Select(i => (Guid?)i.ClientId)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(Item), request.ItemId);

        PartnerMasterAuthorization.EnsureNoConflictingIdentifiers("CLIENT_ID_CONFLICT", request.ClientId, itemClientId, "Requested ClientId does not match Item ClientId.");

        await _auth.ResolveAuthorizedClientScopeAsync(
            itemClientId,
            allowClientSelf: true,
            cancellationToken,
            allowedStaffPermissions: [Permissions.Items.View],
            allowedClientPermissions: [Permissions.Items.View],
            accessMode: PartnerAccessMode.Read);

        return await _context.ItemBarcodes
            .AsNoTracking()
            .Where(b => b.ItemId == request.ItemId && b.ClientId == itemClientId)
            .OrderByDescending(b => b.IsPrimary)
            .ThenBy(b => b.BarcodeValue)
            .Select(b => new ItemBarcodeDto(b.Id, b.ClientId, b.ItemId, b.BarcodeValue, b.Symbology, b.PackagingUnitId, b.IsPrimary, b.IsActive))
            .ToListAsync(cancellationToken);
    }
}

public class LookupItemByBarcodeQueryHandler : IRequestHandler<LookupItemByBarcodeQuery, ItemDto>
{
    private readonly IApplicationDbContext _context;
    private readonly PartnerMasterAuthorization _auth;

    public LookupItemByBarcodeQueryHandler(IApplicationDbContext context, PartnerMasterAuthorization auth)
    {
        _context = context;
        _auth = auth;
    }

    public async Task<ItemDto> Handle(LookupItemByBarcodeQuery request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Barcode))
        {
            throw new ValidationException(nameof(request.Barcode), "Barcode is required.");
        }

        var (_, clientId) = await _auth.ResolveAuthorizedClientScopeAsync(
            request.ClientId,
            allowClientSelf: true,
            cancellationToken,
            allowedStaffPermissions: [Permissions.Items.View, Permissions.Inbound.Receive, Permissions.Outbound.Pick],
            allowedClientPermissions: [Permissions.Items.View],
            accessMode: PartnerAccessMode.Read);

        var norm = ItemBarcode.NormalizeValue(request.Barcode);

        var barcodeItemIds = await _context.ItemBarcodes
            .AsNoTracking()
            .Where(b => b.ClientId == clientId && b.IsActive && b.NormalizedBarcodeValue == norm)
            .Select(b => b.ItemId)
            .Distinct()
            .ToListAsync(cancellationToken);

        var pkgItemIds = await _context.PackagingUnits
            .AsNoTracking()
            .Where(p => p.IsActive && p.NormalizedBarcode == norm && p.Item.ClientId == clientId && !p.Item.IsDeleted)
            .Select(p => p.ItemId)
            .Distinct()
            .ToListAsync(cancellationToken);

        var allItemIds = barcodeItemIds.Union(pkgItemIds).ToList();
        if (allItemIds.Count == 0)
        {
            throw new EntityNotFoundException("ItemBarcode", request.Barcode);
        }
        if (allItemIds.Count > 1)
        {
            throw new DomainException($"Ambiguous barcode '{request.Barcode}' matches multiple active items.", "BARCODE_AMBIGUOUS");
        }

        var item = await _context.Items
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Include(i => i.Barcodes.Where(b => b.IsActive))
            .Include(i => i.PackagingUnits.Where(p => p.IsActive))
            .Include(i => i.CategoryMappings)
            .FirstOrDefaultAsync(i => i.Id == allItemIds[0] && i.ClientId == clientId && !i.IsDeleted, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(Item), allItemIds[0]);

        return GetItemsQueryHandler.MapToDto(item);
    }
}

public class AddItemBarcodeCommandHandler : IRequestHandler<AddItemBarcodeCommand, ItemBarcodeDto>
{
    private readonly IApplicationDbContext _context;
    private readonly PartnerMasterAuthorization _auth;

    public AddItemBarcodeCommandHandler(IApplicationDbContext context, PartnerMasterAuthorization auth)
    {
        _context = context;
        _auth = auth;
    }

    public async Task<ItemBarcodeDto> Handle(AddItemBarcodeCommand request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.BarcodeValue) || request.BarcodeValue.Trim().Length > 100)
        {
            throw new ValidationException(nameof(request.BarcodeValue), "BarcodeValue must be between 1 and 100 characters.");
        }
        if (!Enum.IsDefined(typeof(BarcodeSymbology), request.Symbology))
        {
            throw new ValidationException(nameof(request.Symbology), $"Unsupported symbology '{request.Symbology}'.");
        }

        var itemClientId = await _context.Items
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(i => i.Id == request.ItemId && !i.IsDeleted)
            .Select(i => (Guid?)i.ClientId)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(Item), request.ItemId);

        PartnerMasterAuthorization.EnsureNoConflictingIdentifiers("CLIENT_ID_CONFLICT", request.ClientId, itemClientId, "Requested ClientId does not match Item ClientId.");

        await _auth.ResolveAuthorizedClientScopeAsync(
            itemClientId,
            allowClientSelf: true,
            cancellationToken,
            allowedStaffPermissions: [Permissions.Items.Edit],
            allowedClientPermissions: [Permissions.Items.Edit],
            accessMode: PartnerAccessMode.Mutate);

        return await _context.ExecuteWithItemLifecycleLockAsync(itemClientId, request.ItemId, async () =>
        {
            var trimmed = request.BarcodeValue.Trim();
            var norm = ItemBarcode.NormalizeValue(trimmed);

            var conflict = await _context.ItemBarcodes
                .AsNoTracking()
                .AnyAsync(b => b.ClientId == itemClientId && b.NormalizedBarcodeValue == norm, cancellationToken);
            if (conflict)
            {
                throw new DomainException(
                    $"Barcode '{trimmed}' is already registered (active or historical) for this client and cannot be silently reassigned.",
                    "BARCODE_ALREADY_EXISTS");
            }

            if (request.PackagingUnitId.HasValue)
            {
                var pkgValid = await _context.PackagingUnits
                    .AsNoTracking()
                    .AnyAsync(p => p.Id == request.PackagingUnitId.Value && p.ItemId == request.ItemId && p.IsActive, cancellationToken);
                if (!pkgValid)
                {
                    throw new ValidationException(nameof(request.PackagingUnitId), "PackagingUnitId does not belong to this item or is inactive.");
                }
            }

            if (request.IsPrimary)
            {
                var currentPrimaries = await _context.ItemBarcodes
                    .Where(b => b.ItemId == request.ItemId && b.ClientId == itemClientId && b.IsPrimary && b.IsActive)
                    .ToListAsync(cancellationToken);
                foreach (var p in currentPrimaries)
                {
                    p.IsPrimary = false;
                }
            }

            var entity = new ItemBarcode
            {
                ClientId = itemClientId,
                ItemId = request.ItemId,
                BarcodeValue = trimmed,
                NormalizedBarcodeValue = norm,
                Symbology = request.Symbology,
                PackagingUnitId = request.PackagingUnitId,
                IsPrimary = request.IsPrimary,
                IsActive = true
            };

            _context.ItemBarcodes.Add(entity);
            await _context.SaveChangesAsync(cancellationToken);

            return new ItemBarcodeDto(entity.Id, entity.ClientId, entity.ItemId, entity.BarcodeValue, entity.Symbology, entity.PackagingUnitId, entity.IsPrimary, entity.IsActive);
        }, cancellationToken);
    }
}

public class SetPrimaryItemBarcodeCommandHandler : IRequestHandler<SetPrimaryItemBarcodeCommand, ItemBarcodeDto>
{
    private readonly IApplicationDbContext _context;
    private readonly PartnerMasterAuthorization _auth;

    public SetPrimaryItemBarcodeCommandHandler(IApplicationDbContext context, PartnerMasterAuthorization auth)
    {
        _context = context;
        _auth = auth;
    }

    public async Task<ItemBarcodeDto> Handle(SetPrimaryItemBarcodeCommand request, CancellationToken cancellationToken)
    {
        var itemClientId = await _context.Items
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(i => i.Id == request.ItemId && !i.IsDeleted)
            .Select(i => (Guid?)i.ClientId)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(Item), request.ItemId);

        PartnerMasterAuthorization.EnsureNoConflictingIdentifiers("CLIENT_ID_CONFLICT", request.ClientId, itemClientId, "Requested ClientId does not match Item ClientId.");

        await _auth.ResolveAuthorizedClientScopeAsync(
            itemClientId,
            allowClientSelf: true,
            cancellationToken,
            allowedStaffPermissions: [Permissions.Items.Edit],
            allowedClientPermissions: [Permissions.Items.Edit],
            accessMode: PartnerAccessMode.Mutate);

        return await _context.ExecuteWithItemLifecycleLockAsync(itemClientId, request.ItemId, async () =>
        {
            var barcodes = await _context.ItemBarcodes
                .Where(b => b.ItemId == request.ItemId && b.ClientId == itemClientId && b.IsActive)
                .ToListAsync(cancellationToken);

            var target = barcodes.FirstOrDefault(b => b.Id == request.BarcodeId)
                ?? throw new EntityNotFoundException(nameof(ItemBarcode), request.BarcodeId);

            foreach (var b in barcodes)
            {
                b.IsPrimary = b.Id == target.Id;
            }

            await _context.SaveChangesAsync(cancellationToken);
            return new ItemBarcodeDto(target.Id, target.ClientId, target.ItemId, target.BarcodeValue, target.Symbology, target.PackagingUnitId, target.IsPrimary, target.IsActive);
        }, cancellationToken);
    }
}

public class DeactivateItemBarcodeCommandHandler : IRequestHandler<DeactivateItemBarcodeCommand, Unit>
{
    private readonly IApplicationDbContext _context;
    private readonly PartnerMasterAuthorization _auth;

    public DeactivateItemBarcodeCommandHandler(IApplicationDbContext context, PartnerMasterAuthorization auth)
    {
        _context = context;
        _auth = auth;
    }

    public async Task<Unit> Handle(DeactivateItemBarcodeCommand request, CancellationToken cancellationToken)
    {
        var itemClientId = await _context.Items
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(i => i.Id == request.ItemId && !i.IsDeleted)
            .Select(i => (Guid?)i.ClientId)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(Item), request.ItemId);

        PartnerMasterAuthorization.EnsureNoConflictingIdentifiers("CLIENT_ID_CONFLICT", request.ClientId, itemClientId, "Requested ClientId does not match Item ClientId.");

        await _auth.ResolveAuthorizedClientScopeAsync(
            itemClientId,
            allowClientSelf: true,
            cancellationToken,
            allowedStaffPermissions: [Permissions.Items.Edit, Permissions.Items.Delete],
            allowedClientPermissions: [Permissions.Items.Edit, Permissions.Items.Delete],
            accessMode: PartnerAccessMode.Mutate);

        return await _context.ExecuteWithItemLifecycleLockAsync(itemClientId, request.ItemId, async () =>
        {
            var target = await _context.ItemBarcodes
                .FirstOrDefaultAsync(b => b.Id == request.BarcodeId && b.ItemId == request.ItemId && b.ClientId == itemClientId, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(ItemBarcode), request.BarcodeId);

            target.IsActive = false;
            target.IsPrimary = false;
            await _context.SaveChangesAsync(cancellationToken);
            return Unit.Value;
        }, cancellationToken);
    }
}
