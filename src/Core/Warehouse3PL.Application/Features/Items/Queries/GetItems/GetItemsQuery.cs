using MediatR;
using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Application.Features.Items.Queries.GetItems;

public record GetItemsQuery : PagedQuery, IRequest<PagedResult<ItemDto>>
{
    public Guid? ClientId { get; init; }
    public ItemStatus? Status { get; init; }
    public int? CategoryId { get; init; }
}

public class GetItemsQueryHandler : IRequestHandler<GetItemsQuery, PagedResult<ItemDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly PartnerMasterAuthorization _auth;

    public GetItemsQueryHandler(
        IApplicationDbContext context,
        ITenantProvider tenantProvider,
        ICurrentUserContext currentUser,
        PartnerMasterAuthorization? auth = null)
    {
        _context = context;
        _auth = auth ?? new PartnerMasterAuthorization(context, currentUser);
    }

    public async Task<PagedResult<ItemDto>> Handle(GetItemsQuery request, CancellationToken cancellationToken)
    {
        if (request.PageNumber < 1)
        {
            throw new ValidationException(nameof(request.PageNumber), "PageNumber must be at least 1.");
        }
        var pageSize = Math.Clamp(request.PageSize, 1, 100);
        if (request.SearchTerm?.Length > 100)
        {
            throw new ValidationException(nameof(request.SearchTerm), "SearchTerm cannot exceed 100 characters.");
        }

        var caller = await _auth.VerifyAuthenticatedCallerAsync(cancellationToken);
        if (caller.UserType == UserType.Driver)
        {
            throw new ForbiddenException("Driver accounts cannot access Item Master catalog APIs.");
        }

        var query = _context.Items
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Include(i => i.Barcodes.Where(b => b.IsActive))
            .Include(i => i.PackagingUnits.Where(p => p.IsActive))
            .Include(i => i.CategoryMappings)
            .Where(i => !i.IsDeleted);

        if (caller.UserType == UserType.Client)
        {
            var (_, authorizedClientId) = await _auth.ResolveAuthorizedClientScopeAsync(
                request.ClientId,
                allowClientSelf: true,
                cancellationToken,
                allowedStaffPermissions: [Permissions.Items.View],
                allowedClientPermissions: [Permissions.Items.View],
                accessMode: PartnerAccessMode.Read);
            query = query.Where(i => i.ClientId == authorizedClientId);
        }
        else
        {
            if (!caller.Permissions.Contains(Permissions.Items.View))
            {
                throw new ForbiddenException($"Missing required permission '{Permissions.Items.View}'.");
            }

            if (request.ClientId.HasValue)
            {
                var (_, authorizedClientId) = await _auth.ResolveAuthorizedClientScopeAsync(
                    request.ClientId.Value,
                    allowClientSelf: false,
                    cancellationToken,
                    allowedStaffPermissions: [Permissions.Items.View],
                    accessMode: PartnerAccessMode.Read);
                query = query.Where(i => i.ClientId == authorizedClientId);
            }
            else if (!caller.IsSuperAdmin)
            {
                if (!caller.AssignedFacilityId.HasValue || caller.AssignedFacilityId.Value == Guid.Empty)
                {
                    throw new ForbiddenException("Staff user without an assigned facility cannot list multi-tenant items.");
                }
                var facId = caller.AssignedFacilityId.Value;
                var accessibleClientIds = _context.ClientFacilityAccesses
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .Where(a => a.FacilityId == facId)
                    .Select(a => a.ClientId);
                query = query.Where(i => accessibleClientIds.Contains(i.ClientId));
            }
        }

        if (request.Status.HasValue)
        {
            query = query.Where(i => i.Status == request.Status.Value);
        }

        if (request.CategoryId.HasValue)
        {
            query = query.Where(i => i.CategoryMappings.Any(m => m.CategoryId == request.CategoryId.Value));
        }

        if (!string.IsNullOrWhiteSpace(request.SearchTerm))
        {
            var search = request.SearchTerm.Trim().ToUpperInvariant();
            query = query.Where(i =>
                i.NormalizedSku.Contains(search) ||
                i.Sku.ToUpper().Contains(search) ||
                i.Description.ToUpper().Contains(search) ||
                i.Barcodes.Any(b => b.IsActive && b.NormalizedBarcodeValue.Contains(search)));
        }

        var totalCount = await query.CountAsync(cancellationToken);

        var items = await query
            .OrderBy(i => i.Sku)
            .Skip((request.PageNumber - 1) * pageSize)
            .Take(pageSize)
            .Select(i => MapToDto(i))
            .ToListAsync(cancellationToken);

        return new PagedResult<ItemDto>(items, totalCount, request.PageNumber, pageSize);
    }

    internal static ItemDto MapToDto(Domain.Entities.Catalog.Item i) => new()
    {
        Id = i.Id,
        ClientId = i.ClientId,
        Sku = i.Sku,
        NormalizedSku = i.NormalizedSku,
        Description = i.Description,
        ShortName = i.ShortName,
        UnitPrice = i.UnitPrice,
        UnitPriceCurrencyCode = i.UnitPriceCurrencyCode,
        BaseUomCode = i.BaseUomCode,
        CountryOfOrigin = i.CountryOfOrigin,
        HsTariffCode = i.HsTariffCode,
        WeightKg = i.WeightKg,
        LengthCm = i.LengthCm,
        WidthCm = i.WidthCm,
        HeightCm = i.HeightCm,
        VolumeCm3 = i.VolumeCm3,
        AbcVelocity = i.AbcVelocity,
        StorageTempClass = i.StorageTempClass,
        HazardClass = i.HazardClass,
        HazardClassification = i.HazardClassification,
        StackabilityFactor = i.StackabilityFactor,
        AllowPlanarRotation = i.AllowPlanarRotation,
        IsLotTracked = i.IsLotTracked,
        IsSerialized = i.IsSerialized,
        RequiresExpiryDate = i.RequiresExpiryDate,
        ShelfLifeDays = i.ShelfLifeDays,
        MinReceivingShelfLifeDays = i.MinReceivingShelfLifeDays,
        MinShippingShelfLifeDays = i.MinShippingShelfLifeDays,
        Status = i.Status,
        ConfigRevision = i.ConfigRevision,
        Barcodes = i.Barcodes.Where(b => b.IsActive).Select(b => b.BarcodeValue).ToList(),
        PackagingUnits = i.PackagingUnits.Where(p => p.IsActive).Select(p => new PackagingUnitDto
        {
            Id = p.Id,
            UnitLevel = p.UnitLevel,
            UnitName = p.UnitName,
            UomCode = p.UomCode,
            ConversionQty = p.ConversionQty,
            WeightKg = p.WeightKg,
            LengthCm = p.LengthCm,
            WidthCm = p.WidthCm,
            HeightCm = p.HeightCm,
            VolumeCm3 = p.VolumeCm3,
            Barcode = p.Barcode,
            IsActive = p.IsActive,
            ConfigRevision = p.ConfigRevision
        }).ToList(),
        CategoryIds = i.CategoryMappings.Select(m => m.CategoryId).ToList()
    };
}
