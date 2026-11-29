using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Application.Features.Items.Queries.GetItems;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using ValidationException = Warehouse3PL.Domain.Exceptions.ValidationException;

namespace Warehouse3PL.Application.Features.Items.Commands.CreateItem;

public record CreateItemCommand : IRequest<ItemDto>
{
    public Guid? ClientId { get; init; }
    public string Sku { get; init; } = string.Empty;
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

    public bool IsLotTracked { get; init; } = false;
    public bool IsSerialized { get; init; } = false;
    public bool RequiresExpiryDate { get; init; } = false;
    public int ShelfLifeDays { get; init; } = 0;
    public int MinReceivingShelfLifeDays { get; init; } = 0;
    public int MinShippingShelfLifeDays { get; init; } = 0;

    public string? PrimaryBarcode { get; init; }
    public BarcodeSymbology PrimaryBarcodeSymbology { get; init; } = BarcodeSymbology.EAN_13;
}

public class CreateItemCommandValidator : AbstractValidator<CreateItemCommand>
{
    public CreateItemCommandValidator()
    {
        RuleFor(x => x.Sku).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Description).NotEmpty().MaximumLength(500);
        RuleFor(x => x.ShortName).MaximumLength(100);
        RuleFor(x => x.HazardClass).MaximumLength(50);
        RuleFor(x => x.HsTariffCode).MaximumLength(20);
        RuleFor(x => x.CountryOfOrigin).Length(2).When(x => !string.IsNullOrWhiteSpace(x.CountryOfOrigin));
        RuleFor(x => x.UnitPriceCurrencyCode).NotEmpty().Length(3);
        RuleFor(x => x.BaseUomCode).NotEmpty().MaximumLength(16);
        RuleFor(x => x.PrimaryBarcode).MaximumLength(100);
        RuleFor(x => x.WeightKg).GreaterThanOrEqualTo(0);
        RuleFor(x => x.LengthCm).GreaterThanOrEqualTo(0);
        RuleFor(x => x.WidthCm).GreaterThanOrEqualTo(0);
        RuleFor(x => x.HeightCm).GreaterThanOrEqualTo(0);
        RuleFor(x => x.UnitPrice).GreaterThanOrEqualTo(0);
        RuleFor(x => x.StackabilityFactor).GreaterThanOrEqualTo(1);
        RuleFor(x => x.ShelfLifeDays).GreaterThanOrEqualTo(0);
        RuleFor(x => x.MinReceivingShelfLifeDays).GreaterThanOrEqualTo(0);
        RuleFor(x => x.MinShippingShelfLifeDays).GreaterThanOrEqualTo(0);
        RuleFor(x => x.AbcVelocity).IsInEnum();
        RuleFor(x => x.StorageTempClass).IsInEnum();
        RuleFor(x => x.HazardClassification).IsInEnum();
        RuleFor(x => x.PrimaryBarcodeSymbology).IsInEnum();
    }
}

public class CreateItemCommandHandler : IRequestHandler<CreateItemCommand, ItemDto>
{
    private readonly IApplicationDbContext _context;
    private readonly PartnerMasterAuthorization _auth;

    public CreateItemCommandHandler(
        IApplicationDbContext context,
        ITenantProvider tenantProvider,
        ICurrentUserContext currentUser,
        PartnerMasterAuthorization? auth = null)
    {
        _context = context;
        _auth = auth ?? new PartnerMasterAuthorization(context, currentUser);
    }

    public async Task<ItemDto> Handle(CreateItemCommand request, CancellationToken cancellationToken)
    {
        var (_, targetClientId) = await _auth.ResolveAuthorizedClientScopeAsync(
            request.ClientId,
            allowClientSelf: true,
            cancellationToken,
            allowedStaffPermissions: [Permissions.Items.Create],
            allowedClientPermissions: [Permissions.Items.Create],
            accessMode: PartnerAccessMode.Mutate);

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

        var normalizedSku = Item.NormalizeCode(request.Sku);
        if (string.IsNullOrWhiteSpace(normalizedSku))
        {
            throw new ValidationException(nameof(request.Sku), "SKU is required.");
        }

        var baseUomCode = await ItemMasterDependencyGuard.ValidateActiveUomCodeAsync(
            _context, request.BaseUomCode, nameof(request.BaseUomCode), cancellationToken);
        var currencyCode = await _auth.ValidateRequiredCurrencyAsync(request.UnitPriceCurrencyCode, cancellationToken);
        var countryOfOrigin = await ItemMasterDependencyGuard.ValidateOptionalCountryCodeAsync(
            _context, request.CountryOfOrigin, nameof(request.CountryOfOrigin), cancellationToken);

        return await _context.ExecuteWithClientLifecycleLockAsync(targetClientId, async () =>
        {
            var client = await _context.Clients
                .IgnoreQueryFilters()
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == targetClientId && !c.IsDeleted, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(Client), targetClientId);

            if (client.Status != ClientStatus.Active)
            {
                throw new DomainException($"Client '{client.AccountCode}' is '{client.Status}' and cannot create new items.", "CLIENT_INACTIVE");
            }

            // Permanent normalized SKU uniqueness across all rows including soft-deleted records
            var skuExists = await _context.Items
                .IgnoreQueryFilters()
                .AsNoTracking()
                .AnyAsync(i => i.ClientId == targetClientId &&
                               (i.NormalizedSku == normalizedSku || i.Sku.ToUpper() == normalizedSku),
                    cancellationToken);
            if (skuExists)
            {
                throw new ValidationException(nameof(request.Sku), $"An item with SKU '{normalizedSku}' already exists for this client.");
            }

            var trimmedBarcode = string.IsNullOrWhiteSpace(request.PrimaryBarcode) ? null : request.PrimaryBarcode.Trim();
            if (trimmedBarcode != null)
            {
                var normBarcode = ItemBarcode.NormalizeValue(trimmedBarcode);
                var barcodeConflict = await _context.ItemBarcodes
                    .AsNoTracking()
                    .AnyAsync(b => b.ClientId == targetClientId && b.IsActive && b.NormalizedBarcodeValue == normBarcode, cancellationToken);
                if (barcodeConflict)
                {
                    throw new ValidationException(nameof(request.PrimaryBarcode), $"Barcode '{trimmedBarcode}' is already assigned to an active item for this client.");
                }
            }

            var item = new Item
            {
                ClientId = targetClientId,
                Sku = normalizedSku,
                NormalizedSku = normalizedSku,
                Description = request.Description.Trim(),
                ShortName = request.ShortName?.Trim(),
                UnitPrice = request.UnitPrice,
                UnitPriceCurrencyCode = currencyCode,
                BaseUomCode = baseUomCode,
                CountryOfOrigin = countryOfOrigin,
                HsTariffCode = request.HsTariffCode?.Trim().ToUpperInvariant(),
                WeightKg = request.WeightKg,
                LengthCm = request.LengthCm,
                WidthCm = request.WidthCm,
                HeightCm = request.HeightCm,
                VolumeCm3 = request.LengthCm * request.WidthCm * request.HeightCm,
                AbcVelocity = request.AbcVelocity,
                StorageTempClass = request.StorageTempClass,
                HazardClass = request.HazardClass?.Trim(),
                HazardClassification = request.HazardClassification,
                StackabilityFactor = request.StackabilityFactor,
                AllowPlanarRotation = request.AllowPlanarRotation,
                IsLotTracked = request.IsLotTracked,
                IsSerialized = request.IsSerialized,
                RequiresExpiryDate = request.RequiresExpiryDate,
                ShelfLifeDays = request.ShelfLifeDays,
                MinReceivingShelfLifeDays = request.MinReceivingShelfLifeDays,
                MinShippingShelfLifeDays = request.MinShippingShelfLifeDays,
                Status = ItemStatus.Active,
                ConfigRevision = 1
            };

            if (trimmedBarcode != null)
            {
                item.Barcodes.Add(new ItemBarcode
                {
                    ClientId = targetClientId,
                    ItemId = item.Id,
                    BarcodeValue = trimmedBarcode,
                    NormalizedBarcodeValue = ItemBarcode.NormalizeValue(trimmedBarcode),
                    Symbology = request.PrimaryBarcodeSymbology,
                    IsPrimary = true,
                    IsActive = true
                });
            }

            item.PackagingUnits.Add(new PackagingUnit
            {
                ItemId = item.Id,
                UnitLevel = PackagingUnitLevel.Each,
                UnitName = "Each",
                UomCode = baseUomCode,
                ConversionQty = 1m,
                WeightKg = item.WeightKg,
                LengthCm = item.LengthCm,
                WidthCm = item.WidthCm,
                HeightCm = item.HeightCm,
                VolumeCm3 = item.VolumeCm3,
                Barcode = trimmedBarcode,
                NormalizedBarcode = PackagingUnit.NormalizeBarcodeValue(trimmedBarcode),
                IsActive = true,
                ConfigRevision = 1
            });

            _context.Items.Add(item);
            await _context.SaveChangesAsync(cancellationToken);

            return GetItemsQueryHandler.MapToDto(item);
        }, cancellationToken);
    }
}
