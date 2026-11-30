using FluentValidation;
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

public record GetItemByIdQuery(Guid Id, Guid? ClientId = null) : IRequest<ItemDto>;

public record UpdateItemCommand : IRequest<ItemDto>
{
    public Guid Id { get; init; }
    public Guid? ClientId { get; init; }
    public string? Sku { get; init; }
    public string Description { get; init; } = string.Empty;
    public string? ShortName { get; init; }
    public decimal UnitPrice { get; init; }
    public string UnitPriceCurrencyCode { get; init; } = "USD";
    public string BaseUomCode { get; init; } = "EA";
    public string? CountryOfOrigin { get; init; }
    public string? HsTariffCode { get; init; }
    public decimal WeightKg { get; init; }
    public decimal LengthCm { get; init; }
    public decimal WidthCm { get; init; }
    public decimal HeightCm { get; init; }
    public AbcVelocity AbcVelocity { get; init; } = AbcVelocity.B;
    public StorageTempClass StorageTempClass { get; init; } = StorageTempClass.Ambient;
    public string? HazardClass { get; init; }
    public HazardClassification HazardClassification { get; init; } = HazardClassification.None;
    public int StackabilityFactor { get; init; } = 3;
    public bool AllowPlanarRotation { get; init; } = true;
    public bool IsLotTracked { get; init; }
    public bool IsSerialized { get; init; }
    public bool RequiresExpiryDate { get; init; }
    public int ShelfLifeDays { get; init; }
    public int MinReceivingShelfLifeDays { get; init; }
    public int MinShippingShelfLifeDays { get; init; }
    public int? ExpectedConfigRevision { get; init; }
}

public record SetItemStatusCommand(Guid Id, ItemStatus Status, Guid? ClientId = null, int? ExpectedConfigRevision = null) : IRequest<ItemDto>;
public record DeleteItemCommand(Guid Id, Guid? ClientId = null) : IRequest<Unit>;

public class UpdateItemCommandValidator : AbstractValidator<UpdateItemCommand>
{
    public UpdateItemCommandValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Description).NotEmpty().MaximumLength(500);
        RuleFor(x => x.ShortName).MaximumLength(100);
        RuleFor(x => x.HazardClass).MaximumLength(50);
        RuleFor(x => x.HsTariffCode).MaximumLength(20);
        RuleFor(x => x.CountryOfOrigin).Length(2).When(x => !string.IsNullOrWhiteSpace(x.CountryOfOrigin));
        RuleFor(x => x.UnitPriceCurrencyCode).NotEmpty().Length(3);
        RuleFor(x => x.BaseUomCode).NotEmpty().MaximumLength(16);
        RuleFor(x => x.UnitPrice).GreaterThanOrEqualTo(0);
        RuleFor(x => x.WeightKg).GreaterThanOrEqualTo(0);
        RuleFor(x => x.LengthCm).GreaterThanOrEqualTo(0);
        RuleFor(x => x.WidthCm).GreaterThanOrEqualTo(0);
        RuleFor(x => x.HeightCm).GreaterThanOrEqualTo(0);
        RuleFor(x => x.StackabilityFactor).GreaterThanOrEqualTo(1);
        RuleFor(x => x.ShelfLifeDays).GreaterThanOrEqualTo(0);
        RuleFor(x => x.MinReceivingShelfLifeDays).GreaterThanOrEqualTo(0);
        RuleFor(x => x.MinShippingShelfLifeDays).GreaterThanOrEqualTo(0);
        RuleFor(x => x.AbcVelocity).IsInEnum();
        RuleFor(x => x.StorageTempClass).IsInEnum();
        RuleFor(x => x.HazardClassification).IsInEnum();
    }
}

public class GetItemByIdQueryHandler : IRequestHandler<GetItemByIdQuery, ItemDto>
{
    private readonly IApplicationDbContext _context;
    private readonly PartnerMasterAuthorization _auth;

    public GetItemByIdQueryHandler(IApplicationDbContext context, PartnerMasterAuthorization auth)
    {
        _context = context;
        _auth = auth;
    }

    public async Task<ItemDto> Handle(GetItemByIdQuery request, CancellationToken cancellationToken)
    {
        var itemClientId = await ItemMasterDependencyGuard.ResolveAuthorizedItemClientIdAsync(
            _context,
            _auth,
            request.Id,
            request.ClientId,
            PartnerAccessMode.Read,
            [Permissions.Items.View],
            [Permissions.Items.View],
            cancellationToken);

        var item = await _context.Items
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Include(i => i.Barcodes.Where(b => b.IsActive))
            .Include(i => i.PackagingUnits.Where(p => p.IsActive))
            .Include(i => i.CategoryMappings)
            .FirstOrDefaultAsync(i => i.Id == request.Id && i.ClientId == itemClientId && !i.IsDeleted, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(Item), request.Id);

        return GetItemsQueryHandler.MapToDto(item);
    }
}

public class UpdateItemCommandHandler : IRequestHandler<UpdateItemCommand, ItemDto>
{
    private readonly IApplicationDbContext _context;
    private readonly PartnerMasterAuthorization _auth;

    public UpdateItemCommandHandler(IApplicationDbContext context, PartnerMasterAuthorization auth)
    {
        _context = context;
        _auth = auth;
    }

    public async Task<ItemDto> Handle(UpdateItemCommand request, CancellationToken cancellationToken)
    {
        var itemClientId = await ItemMasterDependencyGuard.ResolveAuthorizedItemClientIdAsync(
            _context,
            _auth,
            request.Id,
            request.ClientId,
            PartnerAccessMode.Mutate,
            [Permissions.Items.Edit],
            [Permissions.Items.Edit],
            cancellationToken);

        if (request.RequiresExpiryDate && !request.IsLotTracked)
        {
            throw new ValidationException(nameof(request.RequiresExpiryDate), "Items requiring expiry date tracking must also enable IsLotTracked.");
        }
        if (request.StackabilityFactor < 1)
        {
            throw new ValidationException(nameof(request.StackabilityFactor), "StackabilityFactor must be at least 1.");
        }
        if (request.ShelfLifeDays < 0 || request.MinReceivingShelfLifeDays < 0 || request.MinShippingShelfLifeDays < 0)
        {
            throw new ValidationException(nameof(request.ShelfLifeDays), "Shelf-life values cannot be negative.");
        }

        var baseUomCode = await ItemMasterDependencyGuard.ValidateActiveUomCodeAsync(
            _context, request.BaseUomCode, nameof(request.BaseUomCode), cancellationToken);
        var currencyCode = await _auth.ValidateRequiredCurrencyAsync(request.UnitPriceCurrencyCode, cancellationToken);
        var countryOfOrigin = await ItemMasterDependencyGuard.ValidateOptionalCountryCodeAsync(
            _context, request.CountryOfOrigin, nameof(request.CountryOfOrigin), cancellationToken);

        return await _context.ExecuteWithItemLifecycleLockAsync(itemClientId, request.Id, async () =>
        {
            await _auth.ResolveAuthorizedClientScopeAsync(
                itemClientId,
                allowClientSelf: true,
                cancellationToken,
                allowedStaffPermissions: [Permissions.Items.Edit],
                allowedClientPermissions: [Permissions.Items.Edit],
                accessMode: PartnerAccessMode.Mutate);

            var item = await _context.Items
                .IgnoreQueryFilters()
                .Include(i => i.Barcodes)
                .Include(i => i.PackagingUnits)
                .Include(i => i.CategoryMappings)
                .FirstOrDefaultAsync(i => i.Id == request.Id && i.ClientId == itemClientId && !i.IsDeleted, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(Item), request.Id);

            if (!string.IsNullOrWhiteSpace(request.Sku) &&
                !string.Equals(Item.NormalizeCode(request.Sku), item.NormalizedSku, StringComparison.Ordinal))
            {
                throw new DomainException($"Item SKU '{item.Sku}' is immutable after creation.", "ITEM_SKU_IMMUTABLE");
            }

            if (request.ExpectedConfigRevision.HasValue && request.ExpectedConfigRevision.Value != item.ConfigRevision)
            {
                throw new ConcurrencyException("ITEM_CONCURRENCY_CONFLICT", $"Item '{item.Sku}' was modified concurrently.");
            }

            if (request.IsSerialized && !item.IsSerialized)
            {
                throw new DomainException(
                    "Mandatory serial-tracked item activation (IsSerialized = true) is not operationally enabled in MDM-2.3.",
                    "SERIAL_TRACKING_NOT_ENABLED");
            }

            await ItemMasterDependencyGuard.EnsureTrackingOrUomCanChangeAsync(
                _context,
                item,
                request.IsLotTracked,
                request.IsSerialized,
                request.RequiresExpiryDate,
                baseUomCode,
                cancellationToken);

            var baseUomChanged = !string.Equals(item.BaseUomCode, baseUomCode, StringComparison.OrdinalIgnoreCase);

            item.Description = request.Description.Trim();
            item.ShortName = request.ShortName?.Trim();
            item.UnitPrice = request.UnitPrice;
            item.UnitPriceCurrencyCode = currencyCode;
            item.BaseUomCode = baseUomCode;
            if (baseUomChanged)
            {
                var baseUnit = item.PackagingUnits.FirstOrDefault(p => p.IsActive && p.UnitLevel == PackagingUnitLevel.Each);
                if (baseUnit != null)
                {
                    baseUnit.UomCode = baseUomCode;
                    baseUnit.ConfigRevision++;
                }
            }
            item.CountryOfOrigin = countryOfOrigin;
            item.HsTariffCode = request.HsTariffCode?.Trim().ToUpperInvariant();
            item.WeightKg = request.WeightKg;
            item.LengthCm = request.LengthCm;
            item.WidthCm = request.WidthCm;
            item.HeightCm = request.HeightCm;
            item.RecalculateVolume();
            item.AbcVelocity = request.AbcVelocity;
            item.StorageTempClass = request.StorageTempClass;
            item.HazardClass = request.HazardClass?.Trim();
            item.HazardClassification = request.HazardClassification;
            item.StackabilityFactor = request.StackabilityFactor;
            item.AllowPlanarRotation = request.AllowPlanarRotation;
            item.IsLotTracked = request.IsLotTracked;
            item.IsSerialized = request.IsSerialized;
            item.RequiresExpiryDate = request.RequiresExpiryDate;
            item.ShelfLifeDays = request.ShelfLifeDays;
            item.MinReceivingShelfLifeDays = request.MinReceivingShelfLifeDays;
            item.MinShippingShelfLifeDays = request.MinShippingShelfLifeDays;
            item.ConfigRevision++;

            await _context.SaveChangesAsync(cancellationToken);
            return GetItemsQueryHandler.MapToDto(item);
        }, cancellationToken);
    }
}

public class SetItemStatusCommandHandler : IRequestHandler<SetItemStatusCommand, ItemDto>
{
    private readonly IApplicationDbContext _context;
    private readonly PartnerMasterAuthorization _auth;

    public SetItemStatusCommandHandler(IApplicationDbContext context, PartnerMasterAuthorization auth)
    {
        _context = context;
        _auth = auth;
    }

    public async Task<ItemDto> Handle(SetItemStatusCommand request, CancellationToken cancellationToken)
    {
        var itemClientId = await ItemMasterDependencyGuard.ResolveAuthorizedItemClientIdAsync(
            _context,
            _auth,
            request.Id,
            request.ClientId,
            PartnerAccessMode.Mutate,
            [Permissions.Items.Edit, Permissions.Items.Delete],
            [Permissions.Items.Edit, Permissions.Items.Delete],
            cancellationToken);

        if (!Enum.IsDefined(typeof(ItemStatus), request.Status))
        {
            throw new ValidationException(nameof(request.Status), $"Unsupported item status '{request.Status}'.");
        }

        return await _context.ExecuteWithItemLifecycleLockAsync(itemClientId, request.Id, async () =>
        {
            await _auth.ResolveAuthorizedClientScopeAsync(
                itemClientId,
                allowClientSelf: true,
                cancellationToken,
                allowedStaffPermissions: [Permissions.Items.Edit, Permissions.Items.Delete],
                allowedClientPermissions: [Permissions.Items.Edit, Permissions.Items.Delete],
                accessMode: PartnerAccessMode.Mutate);

            var item = await _context.Items
                .IgnoreQueryFilters()
                .Include(i => i.Barcodes)
                .Include(i => i.PackagingUnits)
                .Include(i => i.CategoryMappings)
                .FirstOrDefaultAsync(i => i.Id == request.Id && i.ClientId == itemClientId && !i.IsDeleted, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(Item), request.Id);

            if (request.ExpectedConfigRevision.HasValue && request.ExpectedConfigRevision.Value != item.ConfigRevision)
            {
                throw new ConcurrencyException("ITEM_CONCURRENCY_CONFLICT", $"Item '{item.Sku}' was modified concurrently.");
            }

            if (request.Status != ItemStatus.Active && item.Status == ItemStatus.Active)
            {
                await ItemMasterDependencyGuard.EnsureItemCanBeDeactivatedOrDeletedAsync(
                    _context, itemClientId, item.Id, item.Sku, cancellationToken);
            }

            item.Status = request.Status;
            item.ConfigRevision++;
            await _context.SaveChangesAsync(cancellationToken);
            return GetItemsQueryHandler.MapToDto(item);
        }, cancellationToken);
    }
}

public class DeleteItemCommandHandler : IRequestHandler<DeleteItemCommand, Unit>
{
    private readonly IApplicationDbContext _context;
    private readonly PartnerMasterAuthorization _auth;

    public DeleteItemCommandHandler(IApplicationDbContext context, PartnerMasterAuthorization auth)
    {
        _context = context;
        _auth = auth;
    }

    public async Task<Unit> Handle(DeleteItemCommand request, CancellationToken cancellationToken)
    {
        var itemClientId = await ItemMasterDependencyGuard.ResolveAuthorizedItemClientIdAsync(
            _context,
            _auth,
            request.Id,
            request.ClientId,
            PartnerAccessMode.Mutate,
            [Permissions.Items.Delete],
            [Permissions.Items.Delete],
            cancellationToken);

        return await _context.ExecuteWithItemLifecycleLockAsync(itemClientId, request.Id, async () =>
        {
            await _auth.ResolveAuthorizedClientScopeAsync(
                itemClientId,
                allowClientSelf: true,
                cancellationToken,
                allowedStaffPermissions: [Permissions.Items.Delete],
                allowedClientPermissions: [Permissions.Items.Delete],
                accessMode: PartnerAccessMode.Mutate);

            var item = await _context.Items
                .IgnoreQueryFilters()
                .FirstOrDefaultAsync(i => i.Id == request.Id && i.ClientId == itemClientId && !i.IsDeleted, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(Item), request.Id);

            await ItemMasterDependencyGuard.EnsureItemCanBeDeactivatedOrDeletedAsync(
                _context, itemClientId, item.Id, item.Sku, cancellationToken);

            item.Status = ItemStatus.Discontinued;
            item.IsDeleted = true;
            item.DeletedAt = DateTime.UtcNow;
            item.ConfigRevision++;
            await _context.SaveChangesAsync(cancellationToken);
            return Unit.Value;
        }, cancellationToken);
    }
}
