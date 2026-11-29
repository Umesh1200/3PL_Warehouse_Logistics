using MediatR;
using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using ValidationException = Warehouse3PL.Domain.Exceptions.ValidationException;

namespace Warehouse3PL.Application.Features.Items;

public record GetPackagingUnitsQuery(Guid ItemId, Guid? ClientId = null) : IRequest<List<PackagingUnitDto>>;

public record ConvertPackagingQuantityQuery(
    Guid ItemId,
    Guid? FromPackagingUnitId,
    string? FromUomCode,
    decimal Quantity,
    Guid? ClientId = null) : IRequest<PackagingConversionResultDto>;

public record PackagingConversionResultDto(
    Guid ItemId,
    string BaseUomCode,
    decimal InputQuantity,
    decimal BaseQuantity,
    string ConversionSource);

public record UpsertPackagingUnitCommand : IRequest<PackagingUnitDto>
{
    public Guid? Id { get; init; }
    public Guid ItemId { get; init; }
    public Guid? ClientId { get; init; }
    public PackagingUnitLevel UnitLevel { get; init; }
    public string UnitName { get; init; } = string.Empty;
    public string UomCode { get; init; } = "EA";
    public decimal ConversionQty { get; init; }
    public decimal WeightKg { get; init; }
    public decimal LengthCm { get; init; }
    public decimal WidthCm { get; init; }
    public decimal HeightCm { get; init; }
    public string? Barcode { get; init; }
    public int? ExpectedConfigRevision { get; init; }
}

public record DeletePackagingUnitCommand(Guid ItemId, Guid UnitId, Guid? ClientId = null) : IRequest<Unit>;

public class GetPackagingUnitsQueryHandler : IRequestHandler<GetPackagingUnitsQuery, List<PackagingUnitDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly PartnerMasterAuthorization _auth;

    public GetPackagingUnitsQueryHandler(IApplicationDbContext context, PartnerMasterAuthorization auth)
    {
        _context = context;
        _auth = auth;
    }

    public async Task<List<PackagingUnitDto>> Handle(GetPackagingUnitsQuery request, CancellationToken cancellationToken)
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

        return await _context.PackagingUnits
            .AsNoTracking()
            .Where(p => p.ItemId == request.ItemId && p.IsActive)
            .OrderBy(p => p.ConversionQty)
            .Select(p => new PackagingUnitDto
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
            })
            .ToListAsync(cancellationToken);
    }
}

public class ConvertPackagingQuantityQueryHandler : IRequestHandler<ConvertPackagingQuantityQuery, PackagingConversionResultDto>
{
    private readonly IApplicationDbContext _context;
    private readonly PartnerMasterAuthorization _auth;

    public ConvertPackagingQuantityQueryHandler(IApplicationDbContext context, PartnerMasterAuthorization auth)
    {
        _context = context;
        _auth = auth;
    }

    public async Task<PackagingConversionResultDto> Handle(ConvertPackagingQuantityQuery request, CancellationToken cancellationToken)
    {
        if (request.Quantity < 0)
        {
            throw new ValidationException(nameof(request.Quantity), "Quantity cannot be negative.");
        }

        var item = await _context.Items
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(i => i.Id == request.ItemId && !i.IsDeleted, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(Item), request.ItemId);

        PartnerMasterAuthorization.EnsureNoConflictingIdentifiers("CLIENT_ID_CONFLICT", request.ClientId, item.ClientId, "Requested ClientId does not match Item ClientId.");

        await _auth.ResolveAuthorizedClientScopeAsync(
            item.ClientId,
            allowClientSelf: true,
            cancellationToken,
            allowedStaffPermissions: [Permissions.Items.View],
            allowedClientPermissions: [Permissions.Items.View],
            accessMode: PartnerAccessMode.Read);

        if (request.FromPackagingUnitId.HasValue)
        {
            var pkg = await _context.PackagingUnits
                .AsNoTracking()
                .FirstOrDefaultAsync(p => p.Id == request.FromPackagingUnitId.Value && p.ItemId == item.Id && p.IsActive, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(PackagingUnit), request.FromPackagingUnitId.Value);

            return new PackagingConversionResultDto(
                item.Id,
                item.BaseUomCode,
                request.Quantity,
                Math.Round(request.Quantity * pkg.ConversionQty, 4, MidpointRounding.AwayFromZero),
                $"SKU_PACKAGING:{pkg.UnitLevel}");
        }

        var fromUom = string.IsNullOrWhiteSpace(request.FromUomCode)
            ? item.BaseUomCode
            : request.FromUomCode.Trim().ToUpperInvariant();

        if (string.Equals(fromUom, item.BaseUomCode, StringComparison.OrdinalIgnoreCase))
        {
            return new PackagingConversionResultDto(item.Id, item.BaseUomCode, request.Quantity, request.Quantity, "IDENTITY");
        }

        var skuPkgByUom = await _context.PackagingUnits
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.ItemId == item.Id && p.IsActive && p.UomCode == fromUom, cancellationToken);
        if (skuPkgByUom != null)
        {
            return new PackagingConversionResultDto(
                item.Id,
                item.BaseUomCode,
                request.Quantity,
                Math.Round(request.Quantity * skuPkgByUom.ConversionQty, 4, MidpointRounding.AwayFromZero),
                $"SKU_PACKAGING_UOM:{fromUom}");
        }

        var physicalConv = await _context.UomConversions
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.FromUomCode == fromUom && c.ToUomCode == item.BaseUomCode && c.IsActive, cancellationToken);
        if (physicalConv != null)
        {
            return new PackagingConversionResultDto(
                item.Id,
                item.BaseUomCode,
                request.Quantity,
                Math.Round(request.Quantity * physicalConv.ConversionFactor, 4, MidpointRounding.AwayFromZero),
                $"GLOBAL_UOM_CONVERSION:{fromUom}->{item.BaseUomCode}");
        }

        throw new DomainException(
            $"No SKU-specific PackagingUnit or global physical UomConversion exists from '{fromUom}' to '{item.BaseUomCode}' for item '{item.Sku}'.",
            "UOM_CONVERSION_NOT_FOUND");
    }
}

public class UpsertPackagingUnitCommandHandler : IRequestHandler<UpsertPackagingUnitCommand, PackagingUnitDto>
{
    private readonly IApplicationDbContext _context;
    private readonly PartnerMasterAuthorization _auth;

    public UpsertPackagingUnitCommandHandler(IApplicationDbContext context, PartnerMasterAuthorization auth)
    {
        _context = context;
        _auth = auth;
    }

    public async Task<PackagingUnitDto> Handle(UpsertPackagingUnitCommand request, CancellationToken cancellationToken)
    {
        if (!Enum.IsDefined(typeof(PackagingUnitLevel), request.UnitLevel))
        {
            throw new ValidationException(nameof(request.UnitLevel), $"Unsupported UnitLevel '{request.UnitLevel}'.");
        }
        if (string.IsNullOrWhiteSpace(request.UnitName) || request.UnitName.Trim().Length > 50)
        {
            throw new ValidationException(nameof(request.UnitName), "UnitName must be 1 to 50 characters.");
        }
        if (request.ConversionQty <= 0)
        {
            throw new ValidationException(nameof(request.ConversionQty), "ConversionQty must be strictly positive.");
        }
        if (request.WeightKg < 0 || request.LengthCm < 0 || request.WidthCm < 0 || request.HeightCm < 0)
        {
            throw new ValidationException(nameof(request.WeightKg), "Packaging dimensions and weight cannot be negative.");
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

        var uomCode = await ItemMasterDependencyGuard.ValidateActiveUomCodeAsync(
            _context, request.UomCode, nameof(request.UomCode), cancellationToken);

        return await _context.ExecuteWithItemLifecycleLockAsync(itemClientId, request.ItemId, async () =>
        {
            var trimmedBarcode = string.IsNullOrWhiteSpace(request.Barcode) ? null : request.Barcode.Trim();
            var normBarcode = PackagingUnit.NormalizeBarcodeValue(trimmedBarcode);

            if (normBarcode != null)
            {
                var dupBarcode = await _context.PackagingUnits
                    .AsNoTracking()
                    .AnyAsync(p => p.ItemId == request.ItemId && p.IsActive && p.NormalizedBarcode == normBarcode && p.Id != request.Id, cancellationToken);
                if (dupBarcode)
                {
                    throw new DomainException($"Barcode '{trimmedBarcode}' is already used by another active packaging unit on this item.", "PACKAGING_BARCODE_DUPLICATE");
                }
            }

            PackagingUnit entity;
            if (request.Id.HasValue)
            {
                entity = await _context.PackagingUnits
                    .FirstOrDefaultAsync(p => p.Id == request.Id.Value && p.ItemId == request.ItemId && p.IsActive, cancellationToken)
                    ?? throw new EntityNotFoundException(nameof(PackagingUnit), request.Id.Value);

                if (request.ExpectedConfigRevision.HasValue && request.ExpectedConfigRevision.Value != entity.ConfigRevision)
                {
                    throw new ConcurrencyException("PACKAGING_CONCURRENCY_CONFLICT", $"PackagingUnit '{entity.UnitName}' was modified concurrently.");
                }

                if (entity.ConversionQty != request.ConversionQty || !string.Equals(entity.UomCode, uomCode, StringComparison.OrdinalIgnoreCase))
                {
                    await ItemMasterDependencyGuard.EnsurePackagingUnitCanChangeOrDeleteAsync(
                        _context, itemClientId, request.ItemId, entity.Id, entity.UnitName, cancellationToken);
                }

                entity.UnitLevel = request.UnitLevel;
                entity.UnitName = request.UnitName.Trim();
                entity.UomCode = uomCode;
                entity.ConversionQty = request.ConversionQty;
                entity.WeightKg = request.WeightKg;
                entity.LengthCm = request.LengthCm;
                entity.WidthCm = request.WidthCm;
                entity.HeightCm = request.HeightCm;
                entity.VolumeCm3 = request.LengthCm * request.WidthCm * request.HeightCm;
                entity.Barcode = trimmedBarcode;
                entity.NormalizedBarcode = normBarcode;
                entity.ConfigRevision++;
            }
            else
            {
                var levelExists = await _context.PackagingUnits
                    .AsNoTracking()
                    .AnyAsync(p => p.ItemId == request.ItemId && p.IsActive && p.UnitLevel == request.UnitLevel, cancellationToken);
                if (levelExists)
                {
                    throw new DomainException($"An active packaging unit at level '{request.UnitLevel}' already exists for this item.", "PACKAGING_LEVEL_DUPLICATE");
                }

                entity = new PackagingUnit
                {
                    ItemId = request.ItemId,
                    UnitLevel = request.UnitLevel,
                    UnitName = request.UnitName.Trim(),
                    UomCode = uomCode,
                    ConversionQty = request.ConversionQty,
                    WeightKg = request.WeightKg,
                    LengthCm = request.LengthCm,
                    WidthCm = request.WidthCm,
                    HeightCm = request.HeightCm,
                    VolumeCm3 = request.LengthCm * request.WidthCm * request.HeightCm,
                    Barcode = trimmedBarcode,
                    NormalizedBarcode = normBarcode,
                    IsActive = true,
                    ConfigRevision = 1
                };
                _context.PackagingUnits.Add(entity);
            }

            await _context.SaveChangesAsync(cancellationToken);

            return new PackagingUnitDto
            {
                Id = entity.Id,
                UnitLevel = entity.UnitLevel,
                UnitName = entity.UnitName,
                UomCode = entity.UomCode,
                ConversionQty = entity.ConversionQty,
                WeightKg = entity.WeightKg,
                LengthCm = entity.LengthCm,
                WidthCm = entity.WidthCm,
                HeightCm = entity.HeightCm,
                VolumeCm3 = entity.VolumeCm3,
                Barcode = entity.Barcode,
                IsActive = entity.IsActive,
                ConfigRevision = entity.ConfigRevision
            };
        }, cancellationToken);
    }
}

public class DeletePackagingUnitCommandHandler : IRequestHandler<DeletePackagingUnitCommand, Unit>
{
    private readonly IApplicationDbContext _context;
    private readonly PartnerMasterAuthorization _auth;

    public DeletePackagingUnitCommandHandler(IApplicationDbContext context, PartnerMasterAuthorization auth)
    {
        _context = context;
        _auth = auth;
    }

    public async Task<Unit> Handle(DeletePackagingUnitCommand request, CancellationToken cancellationToken)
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
            var unit = await _context.PackagingUnits
                .FirstOrDefaultAsync(p => p.Id == request.UnitId && p.ItemId == request.ItemId && p.IsActive, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(PackagingUnit), request.UnitId);

            if (unit.UnitLevel == PackagingUnitLevel.Each)
            {
                throw new DomainException("Cannot delete the base 'Each' packaging unit.", "PACKAGING_BASE_UNIT_REQUIRED");
            }

            await ItemMasterDependencyGuard.EnsurePackagingUnitCanChangeOrDeleteAsync(
                _context, itemClientId, request.ItemId, unit.Id, unit.UnitName, cancellationToken);

            unit.IsActive = false;
            unit.ConfigRevision++;
            await _context.SaveChangesAsync(cancellationToken);
            return Unit.Value;
        }, cancellationToken);
    }
}
