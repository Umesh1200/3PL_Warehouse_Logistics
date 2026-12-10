using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Application.Features.Inventory.Commands.TransferInventory;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Inventory;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.UnitTests.Common;

namespace Warehouse3PL.UnitTests.Inventory;

/// <summary>
/// TD-01: Handling-Unit-Aware StockOnHand Identity &amp; Concurrency Safeguards regression tests.
/// </summary>
public sealed class Td01HandlingUnitStockIntegrityTests
{
    [Fact]
    public void BuildIdentityLockKey_DistinguishesHandlingUnitLotClientAndFacilityBoundaries()
    {
        var c1 = Guid.NewGuid();
        var c2 = Guid.NewGuid();
        var f1 = Guid.NewGuid();
        var item = Guid.NewGuid();
        var loc = Guid.NewGuid();
        var lot = Guid.NewGuid();
        var huA = Guid.NewGuid();
        var huB = Guid.NewGuid();

        var kNullHu = StockOnHand.BuildIdentityLockKey(c1, f1, item, loc, null, null);
        var kHuA = StockOnHand.BuildIdentityLockKey(c1, f1, item, loc, null, huA);
        var kHuB = StockOnHand.BuildIdentityLockKey(c1, f1, item, loc, null, huB);
        var kLot = StockOnHand.BuildIdentityLockKey(c1, f1, item, loc, lot, huA);
        var kOtherClient = StockOnHand.BuildIdentityLockKey(c2, f1, item, loc, null, null);

        Assert.Equal(5, new[] { kNullHu, kHuA, kHuB, kLot, kOtherClient }.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task TransferInventory_LooseStockTransfer_DoesNotMergeIntoHandlingUnitStockAtSameLocation()
    {
        var tenant = new TestTenantProvider { BypassTenantFilter = true };
        var user = new TestCurrentUserContext { UserId = Guid.NewGuid(), UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] };
        await using var db = TestDbContextFactory.Create(tenant, user, $"Td01_Transfer_{Guid.NewGuid():N}");

        var fac = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-TD01", Name = "TD01 Hub", CountryCode = "US", Timezone = "America/Chicago", IsActive = true };
        var cli = new Client { Id = Guid.NewGuid(), AccountCode = "CLITD01", CompanyName = "TD01 Client", Currency = "USD", Status = ClientStatus.Active };
        var zone = new WarehouseZone { Id = Guid.NewGuid(), FacilityId = fac.Id, ZoneCode = "Z-STD", Name = "Standard", ZoneType = WarehouseZoneType.BulkStorage, IsActive = true };
        var locFrom = new Location { Id = Guid.NewGuid(), FacilityId = fac.Id, ZoneId = zone.Id, LocationCode = "A-01-01", LocationType = LocationType.Bin, IsStorable = true, Status = LocationStatus.Active };
        var locTo = new Location { Id = Guid.NewGuid(), FacilityId = fac.Id, ZoneId = zone.Id, LocationCode = "A-01-02", LocationType = LocationType.Bin, IsStorable = true, Status = LocationStatus.Active };
        var item = new Item { Id = Guid.NewGuid(), ClientId = cli.Id, Sku = "SKU-TD01", Description = "Widget", Status = ItemStatus.Active, WeightKg = 1m };
        var huTote = new HandlingUnit { Id = Guid.NewGuid(), ClientId = cli.Id, FacilityId = fac.Id, LpnCode = "LPN-TOTE-1", UnitType = HandlingUnitType.Tote, Status = HandlingUnitStatus.InUse, CurrentLocationId = locTo.Id };

        db.Facilities.Add(fac);
        db.Clients.Add(cli);
        db.WarehouseZones.Add(zone);
        db.Locations.AddRange(locFrom, locTo);
        db.Items.Add(item);
        db.HandlingUnits.Add(huTote);

        // Source loose stock at locFrom
        db.StockOnHand.Add(new StockOnHand
        {
            ClientId = cli.Id, FacilityId = fac.Id, ItemId = item.Id, LocationId = locFrom.Id,
            LotId = null, HandlingUnitId = null, QtyAvailable = 50m, Version = 1
        });
        // Existing HandlingUnit-bound stock at locTo (must remain untouched by loose transfer!)
        db.StockOnHand.Add(new StockOnHand
        {
            ClientId = cli.Id, FacilityId = fac.Id, ItemId = item.Id, LocationId = locTo.Id,
            LotId = null, HandlingUnitId = huTote.Id, LpnCode = huTote.LpnCode, QtyAvailable = 0m, QtyAllocated = 7m, Version = 1
        });
        await db.SaveChangesAsync();

        var handler = new TransferInventoryCommandHandler(db, user, new WarehouseOperationalAuthorization(db, user));
        var txId = await handler.Handle(new TransferInventoryCommand
        {
            ClientId = cli.Id,
            FacilityId = fac.Id,
            ItemId = item.Id,
            FromLocationId = locFrom.Id,
            ToLocationId = locTo.Id,
            Quantity = 10m,
            LotId = null,
            Reason = "TD01_TEST"
        }, default);

        Assert.True(txId > 0);

        var destStocks = await db.StockOnHand.AsNoTracking()
            .Where(s => s.LocationId == locTo.Id && s.ItemId == item.Id)
            .ToListAsync();

        // Must have TWO distinct rows at locTo: the untouched HU tote (QtyAllocated=7) and new loose stock (QtyAvailable=10)!
        Assert.Equal(2, destStocks.Count);
        var huRow = Assert.Single(destStocks, s => s.HandlingUnitId == huTote.Id);
        Assert.Equal(7m, huRow.QtyAllocated);
        Assert.Equal(0m, huRow.QtyAvailable);

        var looseRow = Assert.Single(destStocks, s => s.HandlingUnitId == null);
        Assert.Equal(10m, looseRow.QtyAvailable);
    }
}
