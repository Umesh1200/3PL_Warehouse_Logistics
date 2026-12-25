using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Warehouse3PL.Application;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Inventory;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Infrastructure;
using Warehouse3PL.Infrastructure.Persistence;

/// <summary>
/// PG-133: TD-01 Handling-Unit-Aware StockOnHand Uniqueness &amp; Concurrency Verification on real PostgreSQL 16.
/// Verifies:
/// 1. Distinct HandlingUnits (Tote-1, Tote-2) + loose bin stock (HandlingUnitId = NULL) coexist at the same Location+Lot.
/// 2. Duplicate HandlingUnit stock row fails with PostgreSQL 23505 (uq_stock_on_hand_identity).
/// 3. Duplicate NULL LotId + NULL HandlingUnitId stock row fails with PostgreSQL 23505 (NULLS NOT DISTINCT).
/// 4. Concurrent loose-bin stock creation across two independent DbContexts under StockOnHand.BuildIdentityLockKey
///    succeeds with 0 duplicates and exact conserved quantity (10 + 15 = 25).
/// 5. Tenant/Client isolation preserves separate stock identities across clients.
/// 6. Non-destructive TD-01 migration pre-flight aborts cleanly if pre-existing duplicate NULL stock rows exist.
/// </summary>
public static class Td01PostgresCheck
{
    public static async Task RunAsync(string baseConnectionString)
    {
        Console.WriteLine("\n[TD-01] Running Handling-Unit StockOnHand Uniqueness, Concurrency & Migration Safety Verification (PG-133)...");
        var adminBuilder = new NpgsqlConnectionStringBuilder(baseConnectionString);
        var testDbName = $"td01_pg_{Guid.NewGuid():N}"[..24];
        var migDbName = $"td01_mig_{Guid.NewGuid():N}"[..24];

        await using (var adminConn = new NpgsqlConnection(adminBuilder.ConnectionString))
        {
            await adminConn.OpenAsync();
            await using var c1 = new NpgsqlCommand($"CREATE DATABASE \"{testDbName}\";", adminConn);
            await c1.ExecuteNonQueryAsync();
            await using var c2 = new NpgsqlCommand($"CREATE DATABASE \"{migDbName}\";", adminConn);
            await c2.ExecuteNonQueryAsync();
        }

        try
        {
            var testBuilder = new NpgsqlConnectionStringBuilder(baseConnectionString) { Database = testDbName };
            var builder = WebApplication.CreateBuilder();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = testBuilder.ConnectionString
            });
            builder.Services.AddApplicationServices();
            builder.Services.AddInfrastructureServices(builder.Configuration);
            await using var app = builder.Build();
            using var scope = app.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.MigrateAsync();

            var fac = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-TD1", Name = "TD1 Hub", CountryCode = "US", Timezone = "America/Chicago", IsActive = true };
            var cli1 = new Client { Id = Guid.NewGuid(), AccountCode = "CLITD1", CompanyName = "Client 1", Currency = "USD", Status = ClientStatus.Active };
            var cli2 = new Client { Id = Guid.NewGuid(), AccountCode = "CLITD2", CompanyName = "Client 2", Currency = "USD", Status = ClientStatus.Active };
            var zone = new WarehouseZone { Id = Guid.NewGuid(), FacilityId = fac.Id, ZoneCode = "Z1", Name = "Zone 1", ZoneType = WarehouseZoneType.BulkStorage, IsActive = true };
            var loc = new Location { Id = Guid.NewGuid(), FacilityId = fac.Id, ZoneId = zone.Id, LocationCode = "PACK-01", LocationType = LocationType.Bin, IsStorable = true, Status = LocationStatus.Active };
            var item = new Item { Id = Guid.NewGuid(), ClientId = cli1.Id, Sku = "SKU-TD1", Description = "Item 1", Status = ItemStatus.Active };
            var item2 = new Item { Id = Guid.NewGuid(), ClientId = cli2.Id, Sku = "SKU-TD2", Description = "Item 2", Status = ItemStatus.Active };
            var lot = new InventoryLot { Id = Guid.NewGuid(), ClientId = cli1.Id, ItemId = item.Id, LotNumber = "LOT-TD1", QaStatus = LotQaStatus.Released };
            var hu1 = new HandlingUnit { Id = Guid.NewGuid(), ClientId = cli1.Id, FacilityId = fac.Id, LpnCode = "TOTE-TD1-A", UnitType = HandlingUnitType.Tote, Status = HandlingUnitStatus.InUse, CurrentLocationId = loc.Id };
            var hu2 = new HandlingUnit { Id = Guid.NewGuid(), ClientId = cli1.Id, FacilityId = fac.Id, LpnCode = "TOTE-TD1-B", UnitType = HandlingUnitType.Tote, Status = HandlingUnitStatus.InUse, CurrentLocationId = loc.Id };

            db.Facilities.Add(fac);
            db.Clients.AddRange(cli1, cli2);
            db.WarehouseZones.Add(zone);
            db.Locations.Add(loc);
            db.Items.AddRange(item, item2);
            db.InventoryLots.Add(lot);
            db.HandlingUnits.AddRange(hu1, hu2);
            await db.SaveChangesAsync();

            // 1. Distinct HandlingUnits (hu1, hu2) + loose stock (NULL) for SAME (Client, Facility, Item, Location, Lot) ALL coexist!
            db.StockOnHand.AddRange(
                new StockOnHand { ClientId = cli1.Id, FacilityId = fac.Id, ItemId = item.Id, LocationId = loc.Id, LotId = lot.Id, HandlingUnitId = hu1.Id, LpnCode = hu1.LpnCode, QtyAllocated = 5m },
                new StockOnHand { ClientId = cli1.Id, FacilityId = fac.Id, ItemId = item.Id, LocationId = loc.Id, LotId = lot.Id, HandlingUnitId = hu2.Id, LpnCode = hu2.LpnCode, QtyAllocated = 8m },
                new StockOnHand { ClientId = cli1.Id, FacilityId = fac.Id, ItemId = item.Id, LocationId = loc.Id, LotId = lot.Id, HandlingUnitId = null, QtyAvailable = 12m },
                // Tenant 2 separate stock record at same location
                new StockOnHand { ClientId = cli2.Id, FacilityId = fac.Id, ItemId = item2.Id, LocationId = loc.Id, LotId = null, HandlingUnitId = null, QtyAvailable = 20m }
            );
            await db.SaveChangesAsync();

            // 2. Duplicate HandlingUnit stock row rejected with PostgreSQL 23505 (uq_stock_on_hand_identity)!
            bool dupHuRejected = false;
            try
            {
                db.StockOnHand.Add(new StockOnHand { ClientId = cli1.Id, FacilityId = fac.Id, ItemId = item.Id, LocationId = loc.Id, LotId = lot.Id, HandlingUnitId = hu1.Id, QtyAllocated = 1m });
                await db.SaveChangesAsync();
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException pg && pg.SqlState == "23505")
            {
                dupHuRejected = true;
                db.ChangeTracker.Clear();
            }
            if (!dupHuRejected)
                throw new InvalidOperationException("PG-133 failed: duplicate HandlingUnit StockOnHand row must fail with 23505.");

            // 3. NULLS NOT DISTINCT: Duplicate (LotId = NULL, HandlingUnitId = NULL) row rejected with PostgreSQL 23505!
            bool dupNullRejected = false;
            try
            {
                db.StockOnHand.Add(new StockOnHand { ClientId = cli2.Id, FacilityId = fac.Id, ItemId = item2.Id, LocationId = loc.Id, LotId = null, HandlingUnitId = null, QtyAvailable = 1m });
                await db.SaveChangesAsync();
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException pg && pg.SqlState == "23505")
            {
                dupNullRejected = true;
                db.ChangeTracker.Clear();
            }
            if (!dupNullRejected)
                throw new InvalidOperationException("PG-133 failed: duplicate NULL LotId + NULL HandlingUnitId StockOnHand row must fail with 23505 (NULLS NOT DISTINCT).");

            // 4. Concurrent loose-bin stock creation across two independent PostgreSQL DbContexts under BuildIdentityLockKey!
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            async Task UpsertConcurrentAsync(decimal addQty)
            {
                using var s = app.Services.CreateScope();
                s.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(cli1.Id);
                var d = s.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var key = StockOnHand.BuildIdentityLockKey(cli1.Id, fac.Id, item.Id, loc.Id, null, null);
                await gate.Task;
                await d.ExecuteWithNamedAdvisoryLockAsync(key, async () =>
                {
                    var row = await d.StockOnHand.FirstOrDefaultAsync(x =>
                        x.ClientId == cli1.Id && x.FacilityId == fac.Id && x.ItemId == item.Id &&
                        x.LocationId == loc.Id && x.LotId == null && x.HandlingUnitId == null);
                    if (row == null)
                    {
                        d.StockOnHand.Add(new StockOnHand
                        {
                            ClientId = cli1.Id, FacilityId = fac.Id, ItemId = item.Id,
                            LocationId = loc.Id, LotId = null, HandlingUnitId = null, QtyAvailable = addQty
                        });
                    }
                    else
                    {
                        row.QtyAvailable += addQty;
                        row.Version++;
                    }
                    await d.SaveChangesAsync();
                    return true;
                });
            }

            var t1 = Task.Run(() => UpsertConcurrentAsync(10m));
            var t2 = Task.Run(() => UpsertConcurrentAsync(15m));
            gate.SetResult();
            await Task.WhenAll(t1, t2);

            var concRows = await db.StockOnHand.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.ClientId == cli1.Id && x.FacilityId == fac.Id && x.ItemId == item.Id &&
                            x.LocationId == loc.Id && x.LotId == null && x.HandlingUnitId == null)
                .ToListAsync();
            if (concRows.Count != 1 || concRows[0].QtyAvailable != 25m)
                throw new InvalidOperationException($"PG-133 failed: concurrent stock creation expected 1 row with QtyAvailable=25 (got count={concRows.Count}, qty={concRows.FirstOrDefault()?.QtyAvailable}).");

            // 5. Non-destructive TD-01 migration pre-flight check: pre-existing duplicate NULL stock rows abort migration safely!
            var migBuilder = new NpgsqlConnectionStringBuilder(baseConnectionString) { Database = migDbName };
            var migWeb = WebApplication.CreateBuilder();
            migWeb.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = migBuilder.ConnectionString
            });
            migWeb.Services.AddApplicationServices();
            migWeb.Services.AddInfrastructureServices(migWeb.Configuration);
            await using var migApp = migWeb.Build();
            using var migScope = migApp.Services.CreateScope();
            var migDb = migScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var migrator = migDb.Database.GetService<IMigrator>();
            var allMigs = migDb.Database.GetMigrations().ToList();
            var td01Idx = allMigs.FindIndex(m => m.Contains("TD01_StockOnHandHandlingUnitUniqueness", StringComparison.OrdinalIgnoreCase));
            if (td01Idx <= 0)
                throw new InvalidOperationException("PG-133 failed: could not locate TD01_StockOnHandHandlingUnitUniqueness in migration history.");
            var preTd01Mig = allMigs[td01Idx - 1];
            await migrator.MigrateAsync(preTd01Mig);

            // Seed two duplicate (LotId=NULL, HandlingUnitId=NULL) rows allowed by the old pre-TD01 index
            var mFac = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-M", Name = "Mig", CountryCode = "US", Timezone = "America/Chicago", IsActive = true };
            var mCli = new Client { Id = Guid.NewGuid(), AccountCode = "CLIM", CompanyName = "Mig Cli", Currency = "USD", Status = ClientStatus.Active };
            var mZone = new WarehouseZone { Id = Guid.NewGuid(), FacilityId = mFac.Id, ZoneCode = "ZM", Name = "ZM", ZoneType = WarehouseZoneType.BulkStorage, IsActive = true };
            var mLoc = new Location { Id = Guid.NewGuid(), FacilityId = mFac.Id, ZoneId = mZone.Id, LocationCode = "M-01", LocationType = LocationType.Bin, IsStorable = true, Status = LocationStatus.Active };
            var mItem = new Item { Id = Guid.NewGuid(), ClientId = mCli.Id, Sku = "SKU-M", Description = "Mig Item", Status = ItemStatus.Active };
            migDb.Facilities.Add(mFac);
            migDb.Clients.Add(mCli);
            migDb.WarehouseZones.Add(mZone);
            migDb.Locations.Add(mLoc);
            migDb.Items.Add(mItem);
            migDb.StockOnHand.AddRange(
                new StockOnHand { ClientId = mCli.Id, FacilityId = mFac.Id, ItemId = mItem.Id, LocationId = mLoc.Id, LotId = null, HandlingUnitId = null, QtyAvailable = 5m },
                new StockOnHand { ClientId = mCli.Id, FacilityId = mFac.Id, ItemId = mItem.Id, LocationId = mLoc.Id, LotId = null, HandlingUnitId = null, QtyAvailable = 7m }
            );
            await migDb.SaveChangesAsync();

            bool migAbortedSafely = false;
            try
            {
                await migDb.Database.MigrateAsync();
            }
            catch (PostgresException pgEx) when (pgEx.Message.Contains("TD-01 migration aborted", StringComparison.OrdinalIgnoreCase))
            {
                migAbortedSafely = true;
            }
            if (!migAbortedSafely)
                throw new InvalidOperationException("PG-133 failed: TD-01 migration must abort with actionable diagnostic when duplicate stock_on_hand rows exist.");

            // Verify zero inventory rows were silently deleted!
            var preservedCount = await migDb.StockOnHand.IgnoreQueryFilters().AsNoTracking().CountAsync();
            if (preservedCount != 2)
                throw new InvalidOperationException($"PG-133 failed: aborted TD-01 migration must preserve both duplicate rows untouched (found {preservedCount}).");

            Console.WriteLine("  [PASS] PG-133: TD-01 Handling-Unit StockOnHand Uniqueness (Coexistence, 23505 HU/NULLS NOT DISTINCT, Concurrent Upsert, Non-Destructive Migration Pre-Flight) verified on PostgreSQL.");
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await using var adminConn = new NpgsqlConnection(adminBuilder.ConnectionString);
            await adminConn.OpenAsync();
            foreach (var dbName in new[] { testDbName, migDbName })
            {
                await using var termCmd = new NpgsqlCommand(
                    $"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{dbName}' AND pid <> pg_backend_pid();", adminConn);
                await termCmd.ExecuteNonQueryAsync();
                await using var dropCmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{dbName}\";", adminConn);
                await dropCmd.ExecuteNonQueryAsync();
            }
        }
    }
}
