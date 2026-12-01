using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Entities.Inventory;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Application.Features.Items;

/// <summary>
/// Centralized MDM-2.3 dependency, reference-master, and operational commitment guards for
/// Items, ItemCategories, PackagingUnits, and Tracking configuration.
/// </summary>
public static class ItemMasterDependencyGuard
{
    public static async Task<Guid> ResolveAuthorizedItemClientIdAsync(
        IApplicationDbContext db,
        PartnerMasterAuthorization auth,
        Guid itemId,
        Guid? requestedClientId,
        PartnerAccessMode accessMode,
        string[] allowedStaffPermissions,
        string[] allowedClientPermissions,
        CancellationToken ct)
    {
        var scope = await auth.AuthorizeRecordAccessAsync(
            requestedClientId,
            allowClientSelf: true,
            accessMode,
            allowedStaffPermissions,
            allowedClientPermissions,
            ct);

        var query = db.Items
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(i => i.Id == itemId && !i.IsDeleted);

        if (scope.ScopedClientId.HasValue)
            query = query.Where(i => i.ClientId == scope.ScopedClientId.Value);
        else if (scope.AllowedClientIdsQuery is not null)
            query = query.Where(i => scope.AllowedClientIdsQuery.Contains(i.ClientId));

        return await query
            .Select(i => (Guid?)i.ClientId)
            .FirstOrDefaultAsync(ct)
            ?? throw new EntityNotFoundException(nameof(Item), itemId);
    }

    public static async Task<Guid> ResolveAuthorizedLotClientIdAsync(
        IApplicationDbContext db,
        PartnerMasterAuthorization auth,
        Guid lotId,
        Guid? requestedClientId,
        bool allowClientSelf,
        PartnerAccessMode accessMode,
        string[] allowedStaffPermissions,
        string[] allowedClientPermissions,
        CancellationToken ct)
    {
        var scope = await auth.AuthorizeRecordAccessAsync(
            requestedClientId,
            allowClientSelf,
            accessMode,
            allowedStaffPermissions,
            allowedClientPermissions,
            ct);

        var query = db.InventoryLots
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(l => l.Id == lotId);

        if (scope.ScopedClientId.HasValue)
            query = query.Where(l => l.ClientId == scope.ScopedClientId.Value);
        else if (scope.AllowedClientIdsQuery is not null)
            query = query.Where(l => scope.AllowedClientIdsQuery.Contains(l.ClientId));

        return await query
            .Select(l => (Guid?)l.ClientId)
            .FirstOrDefaultAsync(ct)
            ?? throw new EntityNotFoundException(nameof(InventoryLot), lotId);
    }
    public static async Task<string> ValidateActiveUomCodeAsync(
        IApplicationDbContext db,
        string? uomCode,
        string fieldName,
        CancellationToken ct)
    {
        var normalized = string.IsNullOrWhiteSpace(uomCode) ? "EA" : uomCode.Trim().ToUpperInvariant();
        if (db.IsRelationalDatabase || await db.UomDefinitions.AsNoTracking().AnyAsync(ct))
        {
            var uom = await db.UomDefinitions
                .AsNoTracking()
                .FirstOrDefaultAsync(u => u.UomCode == normalized, ct);
            if (uom == null || !uom.IsActive)
            {
                throw new ValidationException(fieldName, $"UOM code '{normalized}' does not exist or is inactive in UomDefinition.");
            }
        }
        return normalized;
    }

    public static async Task<string?> ValidateOptionalCountryCodeAsync(
        IApplicationDbContext db,
        string? countryCode,
        string fieldName,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(countryCode))
        {
            return null;
        }
        var normalized = countryCode.Trim().ToUpperInvariant();
        if (db.IsRelationalDatabase || await db.CountryProfiles.AsNoTracking().AnyAsync(ct))
        {
            var country = await db.CountryProfiles
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.CountryCode == normalized, ct);
            if (country == null || !country.IsActive)
            {
                throw new ValidationException(fieldName, $"CountryOfOrigin '{normalized}' does not exist or is inactive in CountryProfile.");
            }
        }
        return normalized;
    }

    public static async Task EnsureBarcodeAvailableForItemAsync(
        IApplicationDbContext db,
        Guid clientId,
        Guid? targetItemId,
        string normalizedBarcode,
        Guid? excludeBarcodeId,
        Guid? excludePackagingUnitId,
        CancellationToken ct,
        bool allowSameItemEachAlias = false)
    {
        var skuConflict = await db.Items
            .IgnoreQueryFilters()
            .AsNoTracking()
            .AnyAsync(i => i.ClientId == clientId &&
                           i.NormalizedSku == normalizedBarcode &&
                           (!targetItemId.HasValue || i.Id != targetItemId.Value),
                ct);
        if (skuConflict)
        {
            throw new DomainException(
                $"Barcode '{normalizedBarcode}' conflicts with an existing SKU for this client.",
                "BARCODE_CONFLICTS_WITH_SKU");
        }

        var barcodeConflict = await db.ItemBarcodes
            .AsNoTracking()
            .AnyAsync(b => b.ClientId == clientId &&
                           b.NormalizedBarcodeValue == normalizedBarcode &&
                           (!excludeBarcodeId.HasValue || b.Id != excludeBarcodeId.Value) &&
                           (!allowSameItemEachAlias || !targetItemId.HasValue || b.ItemId != targetItemId.Value || !b.IsActive),
                ct);
        if (barcodeConflict)
        {
            throw new DomainException(
                $"Barcode '{normalizedBarcode}' is already registered (active or historical) for this client.",
                "ITEM_BARCODE_ALREADY_EXISTS");
        }

        var pkgConflict = await db.PackagingUnits
            .AsNoTracking()
            .AnyAsync(p => p.ClientId == clientId &&
                           p.NormalizedBarcode == normalizedBarcode &&
                           (!excludePackagingUnitId.HasValue || p.Id != excludePackagingUnitId.Value) &&
                           (!allowSameItemEachAlias || !targetItemId.HasValue || p.ItemId != targetItemId.Value || !p.IsActive || p.UnitLevel != PackagingUnitLevel.Each),
                ct);
        if (pkgConflict)
        {
            throw new DomainException(
                $"Barcode '{normalizedBarcode}' is already registered on a packaging unit (active or historical) for this client.",
                "PACKAGING_BARCODE_DUPLICATE");
        }
    }

    public static async Task EnsureSkuDoesNotCollideWithBarcodesAsync(
        IApplicationDbContext db,
        Guid clientId,
        Guid? targetItemId,
        string normalizedSku,
        CancellationToken ct)
    {
        var barcodeConflict = await db.ItemBarcodes
            .AsNoTracking()
            .AnyAsync(b => b.ClientId == clientId &&
                           b.NormalizedBarcodeValue == normalizedSku &&
                           (!targetItemId.HasValue || b.ItemId != targetItemId.Value),
                ct);
        if (barcodeConflict)
        {
            throw new DomainException(
                $"SKU '{normalizedSku}' conflicts with an existing item barcode for this client.",
                "SKU_CONFLICTS_WITH_BARCODE");
        }

        var pkgConflict = await db.PackagingUnits
            .AsNoTracking()
            .AnyAsync(p => p.ClientId == clientId &&
                           p.NormalizedBarcode == normalizedSku &&
                           (!targetItemId.HasValue || p.ItemId != targetItemId.Value),
                ct);
        if (pkgConflict)
        {
            throw new DomainException(
                $"SKU '{normalizedSku}' conflicts with an existing packaging unit barcode for this client.",
                "SKU_CONFLICTS_WITH_BARCODE");
        }
    }

    public static async Task EnsureItemIsActiveForCommitmentAsync(
        IApplicationDbContext db,
        Guid clientId,
        Guid itemId,
        CancellationToken ct)
    {
        var item = await db.Items
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(i => i.Id == itemId && i.ClientId == clientId && !i.IsDeleted)
            .Select(i => new { i.Sku, i.Status })
            .FirstOrDefaultAsync(ct);

        if (item == null)
        {
            throw new ForbiddenException($"Item '{itemId}' was not found or is deleted for client '{clientId}'.");
        }

        if (item.Status != ItemStatus.Active)
        {
            throw new DomainException(
                $"Item '{item.Sku}' is '{item.Status}' and cannot be used for new operational commitments.",
                "ITEM_INACTIVE");
        }
    }

    public static async Task<bool> HasStockOrOpenCommitmentsAsync(
        IApplicationDbContext db,
        Guid clientId,
        Guid itemId,
        CancellationToken ct)
    {
        if (await db.StockOnHand.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(s => s.ClientId == clientId && s.ItemId == itemId &&
                           (s.QtyAvailable + s.QtyAllocated + s.QtyReserved + s.QtyQuarantined + s.QtyDamaged + s.QtyOnHold) > 0, ct))
            return true;

        if (await db.PurchaseOrderLines.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(l => l.ItemId == itemId && l.PurchaseOrder.ClientId == clientId &&
                           l.PurchaseOrder.Status != PurchaseOrderStatus.Cancelled &&
                           l.PurchaseOrder.Status != PurchaseOrderStatus.Closed &&
                           l.PurchaseOrder.Status != PurchaseOrderStatus.Received, ct))
            return true;

        if (await db.AsnLineItems.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(l => l.ItemId == itemId && l.AdvanceShippingNotice.ClientId == clientId &&
                           l.AdvanceShippingNotice.Status != AsnStatus.Cancelled &&
                           l.AdvanceShippingNotice.Status != AsnStatus.Received, ct))
            return true;

        if (await db.OutboundOrderLines.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(l => l.ItemId == itemId && l.OutboundOrder.ClientId == clientId &&
                           !l.OutboundOrder.IsDeleted &&
                           l.OutboundOrder.Status != OutboundOrderStatus.Cancelled &&
                           l.OutboundOrder.Status != OutboundOrderStatus.Completed, ct))
            return true;

        if (await db.PutawayTasks.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(t => t.ClientId == clientId && t.ItemId == itemId &&
                           t.Status != PutawayTaskStatus.Completed &&
                           t.Status != PutawayTaskStatus.Cancelled, ct))
            return true;

        if (await db.PickTasks.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(t => t.ClientId == clientId && t.ItemId == itemId &&
                           t.Status != PickTaskStatus.Completed &&
                           t.Status != PickTaskStatus.Cancelled, ct))
            return true;

        if (await db.InventoryAllocations.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(a => a.ClientId == clientId && a.ItemId == itemId &&
                           !a.IsDeleted &&
                           a.Status != AllocationStatus.Picked &&
                           a.Status != AllocationStatus.Released &&
                           a.Status != AllocationStatus.Cancelled, ct))
            return true;

        if (await db.CycleCountItems.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(ci => ci.ItemId == itemId &&
                            !ci.IsReconciled &&
                            ci.CycleCount.Status != CycleCountStatus.Completed &&
                            ci.CycleCount.Status != CycleCountStatus.Cancelled, ct))
            return true;

        if (await db.ReceiptLines.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(rl => rl.ItemId == itemId &&
                            rl.ReceivingSession.Status != ReceivingStatus.Completed &&
                            rl.ReceivingSession.Status != ReceivingStatus.Cancelled, ct))
            return true;

        if (await db.ReturnReceivingLines.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(rl => rl.ClientId == clientId && rl.ItemId == itemId &&
                            rl.ReturnReceivingSession.Status != ReturnReceivingSessionStatus.Completed &&
                            rl.ReturnReceivingSession.Status != ReturnReceivingSessionStatus.Cancelled, ct))
            return true;

        if (await db.CrossDockPlanLines.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(cd => cd.ItemId == itemId && !cd.IsDeleted &&
                            cd.CrossDockPlan.ClientId == clientId &&
                            cd.CrossDockPlan.Status != CrossDockPlanStatus.Completed &&
                            cd.CrossDockPlan.Status != CrossDockPlanStatus.Cancelled, ct))
            return true;

        if (await db.PackageLines.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(pl => pl.ItemId == itemId &&
                            !pl.Package.IsDeleted &&
                            pl.Package.ClientId == clientId &&
                            pl.Package.Status != PackageStatus.Loaded &&
                            pl.Package.Status != PackageStatus.Cancelled, ct))
            return true;

        if (await db.ReplenishmentTasks.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(rt => rt.ItemId == itemId &&
                            rt.ClientId == clientId &&
                            !rt.IsDeleted &&
                            (rt.Status == ReplenishmentTaskStatus.PendingApproval || rt.Status == ReplenishmentTaskStatus.Approved), ct))
            return true;

        return false;
    }

    public static async Task EnsureItemCanBeDeactivatedOrDeletedAsync(
        IApplicationDbContext db,
        Guid clientId,
        Guid itemId,
        string sku,
        CancellationToken ct)
    {
        if (await HasStockOrOpenCommitmentsAsync(db, clientId, itemId, ct))
        {
            throw new DomainException(
                $"Cannot deactivate or delete item '{sku}' while physical stock or open inbound/outbound/task commitments exist.",
                "ITEM_HAS_ACTIVE_DEPENDENCIES");
        }

        if (await db.ReplenishmentPolicies.IgnoreQueryFilters().AsNoTracking()
                .AnyAsync(p => p.ItemId == itemId && !p.IsDeleted && p.IsActive, ct) ||
            await db.CycleCountPolicies.IgnoreQueryFilters().AsNoTracking()
                .AnyAsync(p => p.ItemId == itemId && !p.IsDeleted && p.IsActive, ct))
        {
            throw new DomainException(
                $"Cannot deactivate or delete item '{sku}' while active replenishment or cycle-count policies reference it.",
                "ITEM_USED_BY_POLICY");
        }
    }

    public static async Task EnsureTrackingOrUomCanChangeAsync(
        IApplicationDbContext db,
        Item existing,
        bool newLotTracked,
        bool newSerialized,
        bool newRequiresExpiry,
        string newBaseUomCode,
        CancellationToken ct)
    {
        bool trackingChanged =
            existing.IsLotTracked != newLotTracked ||
            existing.IsSerialized != newSerialized ||
            existing.RequiresExpiryDate != newRequiresExpiry ||
            !string.Equals(existing.BaseUomCode, newBaseUomCode, StringComparison.OrdinalIgnoreCase);

        if (!trackingChanged)
        {
            return;
        }

        if (await HasStockOrOpenCommitmentsAsync(db, existing.ClientId, existing.Id, ct) ||
            await db.InventoryLots.IgnoreQueryFilters().AsNoTracking().AnyAsync(l => l.ItemId == existing.Id, ct) ||
            await db.InventorySerials.IgnoreQueryFilters().AsNoTracking().AnyAsync(s => s.ItemId == existing.Id, ct))
        {
            throw new DomainException(
                $"Cannot modify tracking flags or BaseUomCode for item '{existing.Sku}' while stock, lots, serials, or open operational commitments exist.",
                "ITEM_TRACKING_CHANGE_BLOCKED");
        }
    }

    public static async Task EnsurePackagingUnitCanChangeOrDeleteAsync(
        IApplicationDbContext db,
        Guid clientId,
        Guid itemId,
        Guid unitId,
        string unitName,
        CancellationToken ct)
    {
        bool usedInOpenOrders = await db.OutboundOrderLines.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(l => l.PackagingUnitId == unitId && l.OutboundOrder.ClientId == clientId &&
                           !l.OutboundOrder.IsDeleted &&
                           l.OutboundOrder.Status != OutboundOrderStatus.Cancelled &&
                           l.OutboundOrder.Status != OutboundOrderStatus.Completed, ct);

        bool usedInOpenAsns = await db.AsnLineItems.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(l => l.PackagingUnitId == unitId && l.AdvanceShippingNotice.ClientId == clientId &&
                           l.AdvanceShippingNotice.Status != AsnStatus.Cancelled &&
                           l.AdvanceShippingNotice.Status != AsnStatus.Received, ct);

        bool hasStock = await db.StockOnHand.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(s => s.ClientId == clientId && s.ItemId == itemId &&
                           (s.QtyAvailable + s.QtyAllocated + s.QtyReserved + s.QtyQuarantined + s.QtyDamaged + s.QtyOnHold) > 0, ct);

        bool usedInOpenReceipts = await db.ReceiptLines.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(rl => rl.ItemId == itemId &&
                            rl.ReceivingSession.Status != ReceivingStatus.Completed &&
                            rl.ReceivingSession.Status != ReceivingStatus.Cancelled, ct);

        bool usedInOpenReturns = await db.ReturnReceivingLines.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(rl => rl.ClientId == clientId && rl.ItemId == itemId &&
                            rl.ReturnReceivingSession.Status != ReturnReceivingSessionStatus.Completed &&
                            rl.ReturnReceivingSession.Status != ReturnReceivingSessionStatus.Cancelled, ct);

        if (usedInOpenOrders || usedInOpenAsns || hasStock || usedInOpenReceipts || usedInOpenReturns)
        {
            throw new DomainException(
                $"Cannot modify conversion or delete packaging unit '{unitName}' while physical stock or open order/ASN lines reference it.",
                "PACKAGING_UNIT_IN_USE");
        }
    }

    public static async Task EnsureCategoryCanBeDeactivatedOrDeletedAsync(
        IApplicationDbContext db,
        int categoryId,
        string categoryCode,
        CancellationToken ct)
    {
        if (await db.ItemCategories.AsNoTracking().AnyAsync(c => c.ParentCategoryId == categoryId && c.IsActive, ct))
        {
            throw new DomainException(
                $"Cannot deactivate or delete category '{categoryCode}' while active child categories exist.",
                "CATEGORY_HAS_ACTIVE_CHILDREN");
        }

        if (await db.AllocationPolicies.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(p => p.ItemCategoryId == categoryId && p.IsActive, ct))
        {
            throw new DomainException(
                $"Cannot deactivate or delete category '{categoryCode}' while active AllocationPolicy rules reference it.",
                "CATEGORY_USED_BY_POLICY");
        }

        if (await db.PickingPolicies.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(p => p.ItemCategoryId == categoryId && !p.IsDeleted && p.IsActive, ct))
        {
            throw new DomainException(
                $"Cannot deactivate or delete category '{categoryCode}' while active PickingPolicy rules reference it.",
                "CATEGORY_USED_BY_POLICY");
        }

        if (await db.PutawayStrategyRules.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(r => r.ItemCategoryId == categoryId && !r.IsDeleted && r.IsActive, ct))
        {
            throw new DomainException(
                $"Cannot deactivate or delete category '{categoryCode}' while active PutawayStrategyRule rules reference it.",
                "CATEGORY_USED_BY_POLICY");
        }

        if (await db.ReplenishmentPolicies.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(p => p.ItemCategoryId == categoryId && !p.IsDeleted && p.IsActive, ct))
        {
            throw new DomainException(
                $"Cannot deactivate or delete category '{categoryCode}' while active ReplenishmentPolicy rules reference it.",
                "CATEGORY_USED_BY_POLICY");
        }

        if (await db.CycleCountPolicies.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(p => p.ItemCategoryId == categoryId && !p.IsDeleted && p.IsActive, ct))
        {
            throw new DomainException(
                $"Cannot deactivate or delete category '{categoryCode}' while active CycleCountPolicy rules reference it.",
                "CATEGORY_USED_BY_POLICY");
        }

        if (await db.ItemCategoryMappings.AsNoTracking().AnyAsync(m => m.CategoryId == categoryId, ct))
        {
            throw new DomainException(
                $"Cannot deactivate or delete category '{categoryCode}' while items are mapped to it.",
                "CATEGORY_HAS_MAPPED_ITEMS");
        }
    }
}
