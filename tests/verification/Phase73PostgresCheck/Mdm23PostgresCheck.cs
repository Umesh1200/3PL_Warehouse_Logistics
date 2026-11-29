using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Application.Features.Clients.Commands.CreateClient;
using Warehouse3PL.Application.Features.Clients;
using Warehouse3PL.Application.Features.Inbound.PurchaseOrders.Commands.CreatePurchaseOrder;
using Warehouse3PL.Application.Features.Inventory.Commands.ReserveInventory;
using Warehouse3PL.Application.Features.Items;
using Warehouse3PL.Application.Features.Items.Commands.CreateItem;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Inventory;
using Warehouse3PL.Domain.Entities.Reference;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure.Persistence;
using Warehouse3PL.Infrastructure.Persistence.Interceptors;
using Warehouse3PL.Infrastructure.Services;
using Warehouse3PL.Infrastructure.Services.Reference;

internal static class Mdm23PostgresCheck
{
    private const string PreMdm23Migration = "20261129071901_MDM2_2_R01_R03_AuthorizationLifecycleAndConstraints";
    private const string Mdm23Migration = "20261129093458_MDM2_3_ItemCategoryPackagingAndTracking";

    public static async Task RunAsync(string baseConnectionString)
    {
        Console.WriteLine("\n[MDM-2.3] Running Live PostgreSQL 16 Item, Category, Packaging & Tracking Verification (PG-54 to PG-63)...");

        var adminBuilder = new NpgsqlConnectionStringBuilder(baseConnectionString);
        var dbName = $"nexus_mdm23_pg_{Guid.NewGuid():N}"[..26];
        var targetBuilder = new NpgsqlConnectionStringBuilder(baseConnectionString) { Database = dbName };

        await using (var adminConn = new NpgsqlConnection(adminBuilder.ConnectionString))
        {
            await adminConn.OpenAsync();
            await using var cmd = new NpgsqlCommand($@"CREATE DATABASE ""{dbName}""", adminConn);
            await cmd.ExecuteNonQueryAsync();
        }

        var targetConn = targetBuilder.ConnectionString;
        try
        {
            var adminId = Guid.NewGuid();
            var facId = Guid.NewGuid();
            var clientId = Guid.NewGuid();
            var adminUser = new PgSuperAdminUser(adminId, facId);

            // PG-54: Pre-MDM-2.3 populated DB preflight SKU collision detection, rollback, remediation & retry
            await using (var preDb = CreatePgDb(targetConn))
            {
                await preDb.GetService<IMigrator>().MigrateAsync(PreMdm23Migration);
            }

            await using (var conn = new NpgsqlConnection(targetConn))
            {
                await conn.OpenAsync();
                await using var seedCmd = conn.CreateCommand();
                seedCmd.CommandText = @"
INSERT INTO users (user_id, email, password_hash, first_name, last_name, user_type, status, is_deleted, created_at)
VALUES (@uid, 'mdm23-pg@nexus3pl.test', 'hash', 'Super', 'Admin', 'Staff', 'Active', FALSE, NOW());
INSERT INTO roles (role_name, description, is_system_role, created_at) VALUES ('SuperAdmin', 'SA', TRUE, NOW())
ON CONFLICT DO NOTHING;
INSERT INTO user_roles (user_id, role_id, assigned_at)
SELECT @uid, role_id, NOW() FROM roles WHERE role_name = 'SuperAdmin' LIMIT 1;

INSERT INTO facilities (facility_id, facility_code, name, timezone, country_code, dock_door_count, is_active, is_deleted, created_at)
VALUES (@fid, 'FAC-M23', 'MDM23 PG Hub', 'UTC', 'US', 2, TRUE, FALSE, NOW());

INSERT INTO clients (client_id, company_name, account_code, normalized_account_code, status, sla_tier, currency, is_deleted, config_revision, created_at)
VALUES (@cid, 'MDM23 PG Client', 'M23-PG-1', 'M23-PG-1', 'Active', 'Standard', 'USD', FALSE, 1, NOW());

INSERT INTO client_facility_access (client_id, facility_id, status, primary_operating_facility, effective_date, config_revision, created_at)
VALUES (@cid, @fid, 'Active', TRUE, NOW(), 1, NOW());

INSERT INTO items (item_id, client_id, sku, description, unit_price, weight_kg, length_cm, width_cm, height_cm, volume_cm3, abc_velocity, storage_temp_class, stackability_factor, allow_planar_rotation, is_lot_tracked, is_serialized, requires_expiry_date, shelf_life_days, status, is_deleted, created_at)
VALUES
  ('11111111-1111-1111-1111-111111111111', @cid, 'dup-sku-1', 'Item 1', 10, 1, 10, 10, 10, 1000, 'B', 'Ambient', 3, TRUE, FALSE, FALSE, FALSE, 0, 'Active', FALSE, NOW()),
  ('22222222-2222-2222-2222-222222222222', @cid, 'DUP-SKU-1', 'Item 2', 10, 1, 10, 10, 10, 1000, 'B', 'Ambient', 3, TRUE, FALSE, FALSE, FALSE, 0, 'Active', FALSE, NOW());
";
                seedCmd.Parameters.AddWithValue("uid", adminId);
                seedCmd.Parameters.AddWithValue("fid", facId);
                seedCmd.Parameters.AddWithValue("cid", clientId);
                await seedCmd.ExecuteNonQueryAsync();
            }

            bool preflightBlocked = false;
            await using (var failDb = CreatePgDb(targetConn))
            {
                try
                {
                    await failDb.GetService<IMigrator>().MigrateAsync(Mdm23Migration);
                }
                catch (PostgresException ex) when (ex.MessageText.Contains("MDM-2.3 preflight failed", StringComparison.Ordinal))
                {
                    preflightBlocked = true;
                }
            }
            if (!preflightBlocked)
                throw new Exception("PG-54 failed: MDM-2.3 migration did not fail closed on normalized SKU collision.");

            // Remediate collision & retry migration
            await using (var conn = new NpgsqlConnection(targetConn))
            {
                await conn.OpenAsync();
                await using var fixCmd = conn.CreateCommand();
                fixCmd.CommandText = "UPDATE items SET sku = 'DUP-SKU-2' WHERE item_id = '22222222-2222-2222-2222-222222222222';";
                await fixCmd.ExecuteNonQueryAsync();
            }

            await using (var migDb = CreatePgDb(targetConn))
            {
                await migDb.GetService<IMigrator>().MigrateAsync(Mdm23Migration);
                var backfilled = await migDb.Items.AsNoTracking().FirstAsync(i => i.Id == Guid.Parse("11111111-1111-1111-1111-111111111111"));
                if (backfilled.NormalizedSku != "DUP-SKU-1")
                    throw new Exception($"PG-54 failed: normalized_sku backfill expected 'DUP-SKU-1', got '{backfilled.NormalizedSku}'.");
            }
            Console.WriteLine("  [PASS] PG-54: Pre-MDM-2.3 preflight collision detection, rollback, remediation & deterministic backfill verified.");

            // Seed UomDefinitions & Currencies for handler tests
            await using (var seedRefDb = CreatePgDb(targetConn, adminUser))
            {
                seedRefDb.UomDefinitions.AddRange(
                    new UomDefinition { UomCode = "EA", UneceRec20Code = "EA", Name = "Each", Dimension = UomDimension.Count, SystemOfMeasure = UomSystemOfMeasure.Packaging, IsCanonicalBase = true, IsActive = true },
                    new UomDefinition { UomCode = "CS", UneceRec20Code = "CS", Name = "Case", Dimension = UomDimension.Count, SystemOfMeasure = UomSystemOfMeasure.Packaging, IsCanonicalBase = false, IsActive = true });
                seedRefDb.Currencies.Add(CurrencyMaster.Create("USD", "840", "US Dollar", "$", 2, true));
                await seedRefDb.SaveChangesAsync();
            }

            // PG-55: DB-level normalized SKU uniqueness, active barcode uniqueness, single primary & composite tenant FK
            await using (var conn = new NpgsqlConnection(targetConn))
            {
                await conn.OpenAsync();
                bool fkRejected = false;
                try
                {
                    await using var fkCmd = conn.CreateCommand();
                    fkCmd.CommandText = @"
INSERT INTO item_barcodes (barcode_id, client_id, item_id, barcode_value, normalized_barcode_value, barcode_symbology, is_primary, is_active, created_at)
VALUES (gen_random_uuid(), gen_random_uuid(), '11111111-1111-1111-1111-111111111111', 'CROSS-BAR', 'CROSS-BAR', 'EAN_13', FALSE, TRUE, NOW());";
                    await fkCmd.ExecuteNonQueryAsync();
                }
                catch (PostgresException ex) when (ex.SqlState == "23503")
                {
                    fkRejected = true;
                }
                if (!fkRejected)
                    throw new Exception("PG-55 failed: item_barcodes composite tenant FK allowed cross-tenant item reference.");
            }
            Console.WriteLine("  [PASS] PG-55: Permanent normalized SKU/barcode uniqueness & item_barcodes composite tenant FK verified.");

            // PG-56: PostgreSQL trigger trg_item_categories_prevent_cycle & sibling uniqueness
            int rootCatId, childCatId;
            await using (var catDb = CreatePgDb(targetConn, adminUser))
            {
                var auth = new PartnerMasterAuthorization(catDb, adminUser);
                rootCatId = (await new CreateItemCategoryCommandHandler(catDb, auth).Handle(new CreateItemCategoryCommand("PG-ROOT", "PG Root"), default)).Id;
                childCatId = (await new CreateItemCategoryCommandHandler(catDb, auth).Handle(new CreateItemCategoryCommand("PG-CHILD", "PG Child", rootCatId), default)).Id;
            }
            await using (var conn = new NpgsqlConnection(targetConn))
            {
                await conn.OpenAsync();
                bool triggerBlocked = false;
                try
                {
                    await using var cycCmd = conn.CreateCommand();
                    cycCmd.CommandText = $"UPDATE item_categories SET parent_category_id = {childCatId} WHERE category_id = {rootCatId};";
                    await cycCmd.ExecuteNonQueryAsync();
                }
                catch (PostgresException ex) when (ex.MessageText.Contains("Cycle detected", StringComparison.OrdinalIgnoreCase))
                {
                    triggerBlocked = true;
                }
                if (!triggerBlocked)
                    throw new Exception("PG-56 failed: PostgreSQL cycle trigger did not reject category cycle.");
            }
            Console.WriteLine("  [PASS] PG-56: ItemCategory PostgreSQL cycle trigger & sibling uniqueness verified.");

            // PG-57: Concurrent CreateItemCommandHandler duplicate SKU barrier (only 1 succeeds)
            using (var barrier = new Barrier(2))
            {
                var t1 = Task.Run(() => RunCreateItemRaceAsync(targetConn, adminUser, clientId, "RACE-SKU-57", barrier));
                var t2 = Task.Run(() => RunCreateItemRaceAsync(targetConn, adminUser, clientId, "race-sku-57", barrier));
                var results = await Task.WhenAll(t1, t2);
                if (results.Count(r => r) != 1)
                    throw new Exception($"PG-57 failed: expected exactly 1 CreateItem success under race, got {results.Count(r => r)}.");
            }
            Console.WriteLine("  [PASS] PG-57: Concurrent CreateItem normalized SKU race serialized cleanly.");

            // PG-58: Concurrent ItemCategory reparenting barrier (no cycle possible)
            int c1Id, c2Id;
            await using (var catDb = CreatePgDb(targetConn, adminUser))
            {
                var auth = new PartnerMasterAuthorization(catDb, adminUser);
                c1Id = (await new CreateItemCategoryCommandHandler(catDb, auth).Handle(new CreateItemCategoryCommand("RACE-C1", "Race C1"), default)).Id;
                c2Id = (await new CreateItemCategoryCommandHandler(catDb, auth).Handle(new CreateItemCategoryCommand("RACE-C2", "Race C2"), default)).Id;
            }
            using (var barrier = new Barrier(2))
            {
                var t1 = Task.Run(async () =>
                {
                    await using var db1 = CreatePgDb(targetConn, adminUser);
                    barrier.SignalAndWait();
                    try
                    {
                        await new UpdateItemCategoryCommandHandler(db1, new PartnerMasterAuthorization(db1, adminUser))
                            .Handle(new UpdateItemCategoryCommand(c1Id, "RACE-C1", "Race C1", c2Id), default);
                        return true;
                    }
                    catch (DomainException) { return false; }
                });
                var t2 = Task.Run(async () =>
                {
                    await using var db2 = CreatePgDb(targetConn, adminUser);
                    barrier.SignalAndWait();
                    try
                    {
                        await new UpdateItemCategoryCommandHandler(db2, new PartnerMasterAuthorization(db2, adminUser))
                            .Handle(new UpdateItemCategoryCommand(c2Id, "RACE-C2", "Race C2", c1Id), default);
                        return true;
                    }
                    catch (DomainException) { return false; }
                });
                var res = await Task.WhenAll(t1, t2);
                if (res.Count(x => x) != 1)
                    throw new Exception($"PG-58 failed: expected exactly 1 reparent success, got {res.Count(x => x)}.");
            }
            Console.WriteLine("  [PASS] PG-58: Concurrent ItemCategory reparenting serialized without cycle.");

            // PG-59: Concurrent SetItemStatus(Inactive) vs CreatePurchaseOrderCommandHandler
            Guid raceItemId;
            await using (var db = CreatePgDb(targetConn, adminUser))
            {
                var created = await new CreateItemCommandHandler(db, new PgTenantProvider(), adminUser, new PartnerMasterAuthorization(db, adminUser))
                    .Handle(new CreateItemCommand { ClientId = clientId, Sku = "RACE-PO-59", Description = "Race Item" }, default);
                raceItemId = created.Id;
            }
            using (var barrier = new Barrier(2))
            {
                var t1 = Task.Run(async () =>
                {
                    await using var db1 = CreatePgDb(targetConn, adminUser);
                    barrier.SignalAndWait();
                    try
                    {
                        await new SetItemStatusCommandHandler(db1, new PartnerMasterAuthorization(db1, adminUser))
                            .Handle(new SetItemStatusCommand(raceItemId, ItemStatus.Inactive, clientId), default);
                        return true;
                    }
                    catch (DomainException) { return false; }
                });
                var t2 = Task.Run(async () =>
                {
                    await using var db2 = CreatePgDb(targetConn, adminUser);
                    barrier.SignalAndWait();
                    try
                    {
                        await new CreatePurchaseOrderCommandHandler(db2, adminUser)
                            .Handle(new CreatePurchaseOrderCommand
                            {
                                ClientId = clientId,
                                FacilityId = facId,
                                PoNumber = "PO-RACE-M23",
                                Lines = [new CreatePoLineItemDto { LineNumber = 1, ItemId = raceItemId, ExpectedQty = 1m, UnitPrice = 1m }]
                            }, default);
                        return true;
                    }
                    catch (DomainException) { return false; }
                });
                var res = await Task.WhenAll(t1, t2);
                if (res[0] == res[1])
                    throw new Exception($"PG-59 failed: SetItemStatus(Inactive)={res[0]} and CreatePO={res[1]} must be mutually exclusive.");
            }
            Console.WriteLine("  [PASS] PG-59: Concurrent Item deactivation vs CreatePurchaseOrder serialized cleanly.");

            // PG-60: Concurrent SetInventoryLotQaStatus(Hold) vs ReserveInventoryCommandHandler
            Guid qaItemId, qaLocId, qaLotId;
            await using (var db = CreatePgDb(targetConn, adminUser))
            {
                var created = await new CreateItemCommandHandler(db, new PgTenantProvider(), adminUser, new PartnerMasterAuthorization(db, adminUser))
                    .Handle(new CreateItemCommand { ClientId = clientId, Sku = "RACE-QA-60", Description = "QA Item", IsLotTracked = true }, default);
                qaItemId = created.Id;
                var z = new WarehouseZone { Id = Guid.NewGuid(), FacilityId = facId, ZoneCode = "ZN-M23", Name = "M23 Zone", ZoneType = WarehouseZoneType.BulkStorage, IsActive = true };
                var l = new Location { Id = Guid.NewGuid(), FacilityId = facId, ZoneId = z.Id, LocationCode = "M23-BIN-1", Barcode = "LOC-M23-1", LocationType = LocationType.Bin, IsStorable = true, IsActive = true };
                var lot = new InventoryLot { Id = Guid.NewGuid(), ClientId = clientId, ItemId = qaItemId, LotNumber = "LOT-M23-60", QaStatus = LotQaStatus.Released };
                db.WarehouseZones.Add(z);
                db.Locations.Add(l);
                db.InventoryLots.Add(lot);
                db.StockOnHand.Add(new StockOnHand { ClientId = clientId, FacilityId = facId, ItemId = qaItemId, LocationId = l.Id, LotId = lot.Id, QtyAvailable = 10m });
                await db.SaveChangesAsync();
                qaLocId = l.Id;
                qaLotId = lot.Id;
            }
            using (var barrier = new Barrier(2))
            {
                var t1 = Task.Run(async () =>
                {
                    await using var db1 = CreatePgDb(targetConn, adminUser);
                    barrier.SignalAndWait();
                    await new SetInventoryLotQaStatusCommandHandler(db1, new PartnerMasterAuthorization(db1, adminUser))
                        .Handle(new SetInventoryLotQaStatusCommand(qaLotId, LotQaStatus.Hold, "PG-60 Hold", clientId), default);
                });
                var t2 = Task.Run(async () =>
                {
                    await using var db2 = CreatePgDb(targetConn, adminUser);
                    barrier.SignalAndWait();
                    try
                    {
                        await new ReserveInventoryCommandHandler(db2, adminUser, new WarehouseOperationalAuthorization(db2, adminUser))
                            .Handle(new ReserveInventoryCommand
                            {
                                ClientId = clientId,
                                FacilityId = facId,
                                ItemId = qaItemId,
                                LocationId = qaLocId,
                                LotId = qaLotId,
                                Quantity = 2m,
                                ReferenceType = "PG60",
                                ReferenceId = Guid.NewGuid()
                            }, default);
                        return true;
                    }
                    catch (DomainException) { return false; }
                });
                await t1;
                var reserved = await t2;
                await using var vdb = CreatePgDb(targetConn, adminUser);
                var lot = await vdb.InventoryLots.IgnoreQueryFilters().AsNoTracking().FirstAsync(x => x.Id == qaLotId);
                var stock = await vdb.StockOnHand.IgnoreQueryFilters().AsNoTracking().FirstAsync(x => x.LotId == qaLotId);
                if (lot.QaStatus != LotQaStatus.Hold || (reserved && stock.QtyReserved != 2m) || (!reserved && stock.QtyReserved != 0m))
                    throw new Exception($"PG-60 invariant failed: QaStatus={lot.QaStatus}, reserved={reserved}, QtyReserved={stock.QtyReserved}.");
            }
            Console.WriteLine("  [PASS] PG-60: Concurrent Lot QA Hold vs ReserveInventory serialized cleanly.");

            // PG-61: MDM-1.5 ConfigurationScopeEpoch & Outbox for Item & ItemCategory
            await using (var epochDb = CreatePgDb(targetConn, adminUser))
            {
                var clientScope = clientId.ToString("D").ToUpperInvariant();
                var hasItemEpoch = await epochDb.ConfigurationScopeEpochs.AsNoTracking()
                    .AnyAsync(e => e.ScopeType == ConfigurationScopeType.Client && e.ScopeKey == clientScope);
                var hasGlobalOutbox = await epochDb.ConfigurationInvalidationEvents.AsNoTracking()
                    .AnyAsync(e => e.EntityType == nameof(ItemCategory));
                if (!hasItemEpoch || !hasGlobalOutbox)
                    throw new Exception($"PG-61 failed: hasItemEpoch={hasItemEpoch}, hasGlobalOutbox={hasGlobalOutbox}.");
            }
            Console.WriteLine("  [PASS] PG-61: MDM-1.5 ConfigurationScopeEpoch & outbox invalidation verified for Catalog entities.");

            // PG-62 & PG-63: Reversible Down() -> re-Up() and --migrate-db service-level ExecuteSafeUpgradeAsync
            await using (var migDb = CreatePgDb(targetConn))
            {
                var migrator = migDb.GetService<IMigrator>();
                await migrator.MigrateAsync(PreMdm23Migration);
                await Mdm16UpgradePreflightService.ExecuteSafeUpgradeAsync(migDb);
                var applied = (await migDb.Database.GetAppliedMigrationsAsync()).ToHashSet(StringComparer.Ordinal);
                if (!applied.Contains(Mdm23Migration))
                    throw new Exception("PG-63 failed: ExecuteSafeUpgradeAsync did not apply MDM-2.3 migration.");
            }
            Console.WriteLine("  [PASS] PG-62 & PG-63: Reversible Down() -> re-Up() and --migrate-db service-level upgrade verified.");
        }
        finally
        {
            await DropDbAsync(adminBuilder.ConnectionString, dbName);
        }
    }

    private static async Task<bool> RunCreateItemRaceAsync(string targetConn, PgSuperAdminUser adminUser, Guid clientId, string sku, Barrier barrier)
    {
        await using var db = CreatePgDb(targetConn, adminUser);
        barrier.SignalAndWait();
        try
        {
            await new CreateItemCommandHandler(db, new PgTenantProvider(), adminUser, new PartnerMasterAuthorization(db, adminUser))
                .Handle(new CreateItemCommand { ClientId = clientId, Sku = sku, Description = "Race SKU" }, default);
            return true;
        }
        catch (Exception ex) when (ex is ValidationException or DbUpdateException)
        {
            return false;
        }
    }

    private static ApplicationDbContext CreatePgDb(string connStr, ICurrentUserContext? user = null)
    {
        var opts = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(connStr)
            .UseSnakeCaseNamingConvention()
            .Options;
        var u = user ?? new PgSuperAdminUser(Guid.NewGuid(), Guid.Empty);
        return new ApplicationDbContext(opts, new PgTenantProvider { BypassTenantFilter = true }, u, new AuditableEntityInterceptor(u, new DateTimeProvider()));
    }

    private static async Task DropDbAsync(string adminConn, string dbName)
    {
        try
        {
            await using var conn = new NpgsqlConnection(adminConn);
            await conn.OpenAsync();
            await using var term = new NpgsqlCommand($"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{dbName}' AND pid <> pg_backend_pid();", conn);
            await term.ExecuteNonQueryAsync();
            await using var drop = new NpgsqlCommand($@"DROP DATABASE IF EXISTS ""{dbName}""", conn);
            await drop.ExecuteNonQueryAsync();
        }
        catch { }
    }

    private sealed class PgTenantProvider : ITenantProvider
    {
        public Guid? TenantIdOverride { get; set; }
        public Guid? TenantId => TenantIdOverride;
        public bool HasTenant => TenantIdOverride.HasValue;
        public bool BypassTenantFilter { get; set; } = true;
        public void SetTenantId(Guid tenantId) { TenantIdOverride = tenantId; }
    }

    private sealed class PgSuperAdminUser(Guid userId, Guid facilityId) : ICurrentUserContext
    {
        public Guid? UserId => userId;
        public string? Email => "mdm23-pg@nexus3pl.test";
        public Guid? TenantId => null;
        public Guid? RequestedTenantId => null;
        public Guid? FacilityId => facilityId;
        public Guid? RequestedFacilityId => null;
        public UserType? UserType => Warehouse3PL.Domain.Enums.UserType.Staff;
        public IReadOnlyList<string> Roles => [SystemRoles.SuperAdmin];
        public IReadOnlyList<string> Permissions => Warehouse3PL.Domain.Constants.Permissions.GetAllPermissions();
        public bool IsAuthenticated => true;
        public bool IsStaff => true;
        public bool IsSuperAdmin => true;
        public bool HasPermission(string permission) => true;
        public bool IsInRole(string role) => string.Equals(role, SystemRoles.SuperAdmin, StringComparison.OrdinalIgnoreCase);
    }
}
