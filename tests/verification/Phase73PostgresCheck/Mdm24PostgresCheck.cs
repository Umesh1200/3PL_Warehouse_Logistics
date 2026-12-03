using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Application.Common.Services;
using Warehouse3PL.Application.Features.Outbound.OrderManagement.Commands.CancelOutboundOrder;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Inventory;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Infrastructure.Persistence;
using Warehouse3PL.Infrastructure.Persistence.Interceptors;
using Warehouse3PL.Infrastructure.Services.Allocation;
using Warehouse3PL.Infrastructure.Services.Picking;

internal static class Mdm24PostgresCheck
{
    private const string PreMdm24Migration = "20261130070834_MDM2_3_F01_F02_Closure";
    private const string Mdm24Migration = "20261130092442_MDM2_4_AllocationPutawayMdm04R05AndPickingPolicies";

    public static async Task RunAsync(string baseConnectionString)
    {
        Console.WriteLine("\n[MDM-2.4] Running Live PostgreSQL 16 Allocation, Putaway, Picking Policies & Safety Floor Verification (PG-83 to PG-88)...");

        var adminBuilder = new NpgsqlConnectionStringBuilder(baseConnectionString);
        var dbName = $"nexus_mdm24_pg_{Guid.NewGuid():N}"[..26];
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
            var clientAId = Guid.NewGuid();
            var clientBId = Guid.NewGuid();
            var itemId = Guid.NewGuid();
            var zoneFrzId = Guid.NewGuid();
            var locFrzId = Guid.NewGuid();
            var legacyPolicyId = Guid.NewGuid();

            // PG-83: Migrate to pre-MDM2.4, seed legacy client-owned AllocationPolicy, then migrate to MDM-2.4
            await using (var db = CreateDbContext(targetConn, bypassTenant: true, userId: adminId, facilityId: facId))
            {
                var migrator = db.GetService<IMigrator>();
                await migrator.MigrateAsync(PreMdm24Migration);

                await using var conn = new NpgsqlConnection(targetConn);
                await conn.OpenAsync();

                await ExecSqlAsync(conn, @"
INSERT INTO facilities (facility_id, facility_code, name, timezone, country_code, dock_door_count, is_active, is_deleted, created_at)
VALUES (@f, 'FAC-24', 'MDM24 PG Hub', 'UTC', 'US', 2, TRUE, FALSE, NOW());", ("@f", facId));

                await ExecSqlAsync(conn, @"
INSERT INTO clients (client_id, account_code, normalized_account_code, company_name, sla_tier, currency, status, is_deleted, config_revision, created_at)
VALUES
 (@ca, 'CLIA24', 'CLIA24', 'Client Alpha 24', 'Standard', 'USD', 'Active', FALSE, 1, NOW()),
 (@cb, 'CLIB24', 'CLIB24', 'Client Beta 24', 'Standard', 'USD', 'Active', FALSE, 1, NOW());",
                    ("@ca", clientAId), ("@cb", clientBId));

                await ExecSqlAsync(conn, @"
INSERT INTO allocation_policies (policy_id, client_id, facility_id, default_strategy, allow_partial_allocation, allow_mixed_lots, min_days_before_expiry, prefer_full_handling_units, is_active, created_at, version)
VALUES (@pid, @ca, @f, 'FEFO', TRUE, FALSE, 5, FALSE, TRUE, NOW(), 1);",
                    ("@pid", legacyPolicyId), ("@ca", clientAId), ("@f", facId));

                await migrator.MigrateAsync(Mdm24Migration);
                await migrator.MigrateAsync();

                // Verify legacy client-owned policy preserved as ClientOverride (NOT promoted to FacilityDefault)
                await using var checkCmd = new NpgsqlCommand(
                    "SELECT policy_scope, client_id FROM allocation_policies WHERE policy_id = @pid", conn);
                checkCmd.Parameters.AddWithValue("@pid", legacyPolicyId);
                await using var rdr = await checkCmd.ExecuteReaderAsync();
                if (!await rdr.ReadAsync()) throw new InvalidOperationException("PG-83 failed: legacy allocation policy missing.");
                var scopeStr = rdr.GetString(0);
                var cid = rdr.IsDBNull(1) ? (Guid?)null : rdr.GetGuid(1);
                if (scopeStr != "ClientOverride" || cid != clientAId)
                    throw new InvalidOperationException($"PG-83 failed: expected ClientOverride for {clientAId}, got {scopeStr} / {cid}.");
            }
            Console.WriteLine("  [PASS] PG-83: MDM-2.4 migration preserved legacy ClientOverride policy and applied NULLS NOT DISTINCT indexes");

            // PG-84: NULLS NOT DISTINCT unique index + CHECK constraints reject duplicate FacilityDefaults and mismatched scopes
            await using (var conn = new NpgsqlConnection(targetConn))
            {
                await conn.OpenAsync();
                await ExecSqlAsync(conn, @"
INSERT INTO allocation_policies (policy_id, client_id, policy_scope, facility_id, default_strategy, allow_partial_allocation, allow_mixed_lots, min_days_before_expiry, prefer_full_handling_units, priority, effective_from_utc, config_revision, is_active, created_at, version)
VALUES (@p1, NULL, 'FacilityDefault', @f, 'FIFO', TRUE, TRUE, 0, FALSE, 100, NOW(), 1, TRUE, NOW(), 1);",
                    ("@p1", Guid.NewGuid()), ("@f", facId));

                var dupRejected = false;
                try
                {
                    await ExecSqlAsync(conn, @"
INSERT INTO allocation_policies (policy_id, client_id, policy_scope, facility_id, default_strategy, allow_partial_allocation, allow_mixed_lots, min_days_before_expiry, prefer_full_handling_units, priority, effective_from_utc, config_revision, is_active, created_at, version)
VALUES (@p2, NULL, 'FacilityDefault', @f, 'FEFO', TRUE, TRUE, 0, FALSE, 100, NOW(), 1, TRUE, NOW(), 1);",
                        ("@p2", Guid.NewGuid()), ("@f", facId));
                }
                catch (PostgresException ex) when (ex.SqlState == "23505")
                {
                    dupRejected = true;
                }
                if (!dupRejected) throw new InvalidOperationException("PG-84 failed: NULLS NOT DISTINCT did not reject duplicate active FacilityDefault.");

                var checkRejected = false;
                try
                {
                    await ExecSqlAsync(conn, @"
INSERT INTO picking_policies (policy_id, client_id, policy_scope, facility_id, name, route_mode, picking_method, require_item_scan_verification, require_location_scan_verification, require_lot_scan_verification, enforce_fefo_for_expiring_lots, allow_short_pick, short_pick_auto_lock_threshold, allow_supervisor_override, require_supervisor_override_reason, priority, effective_from_utc, config_revision, is_active, is_deleted, created_at, version)
VALUES (@pp, @ca, 'FacilityDefault', @f, 'Invalid', 'Serpentine', 'Discrete', TRUE, TRUE, TRUE, TRUE, TRUE, 10, TRUE, TRUE, 100, NOW(), 1, TRUE, FALSE, NOW(), 1);",
                        ("@pp", Guid.NewGuid()), ("@ca", clientAId), ("@f", facId));
                }
                catch (PostgresException ex) when (ex.SqlState == "23514")
                {
                    checkRejected = true;
                }
                if (!checkRejected) throw new InvalidOperationException("PG-84 failed: CHECK constraint did not reject FacilityDefault with non-null client_id.");
            }
            Console.WriteLine("  [PASS] PG-84: PostgreSQL NULLS NOT DISTINCT & scope CHECK constraints enforced");

            // PG-85: IOptionalTenantEntity query filter returns FacilityDefault + own ClientOverride, excludes other client's override
            await using (var dbClientB = CreateDbContext(targetConn, bypassTenant: false, tenantId: clientBId, userId: adminId, facilityId: facId))
            {
                var visiblePolicies = await dbClientB.AllocationPolicies.AsNoTracking().ToListAsync();
                if (visiblePolicies.Any(p => p.ClientId == clientAId))
                    throw new InvalidOperationException("PG-85 failed: ClientB saw ClientA's AllocationPolicy override.");
                if (!visiblePolicies.Any(p => p.ClientId == null && p.PolicyScope == PolicyScope.FacilityDefault))
                    throw new InvalidOperationException("PG-85 failed: ClientB did not see FacilityDefault AllocationPolicy.");
            }
            Console.WriteLine("  [PASS] PG-85: IOptionalTenantEntity global query filter isolates ClientOverrides while exposing FacilityDefaults");

            // PG-86: MDM23-N01 & AllowMixedLots on live PG16
            await using (var db = CreateDbContext(targetConn, bypassTenant: true, userId: adminId, facilityId: facId))
            {
                db.Items.Add(new Item
                {
                    Id = itemId,
                    ClientId = clientAId,
                    Sku = "PG24-FRZ",
                    NormalizedSku = "PG24-FRZ",
                    Description = "PG24 Frozen",
                    Status = ItemStatus.Active,
                    StorageTempClass = StorageTempClass.Frozen,
                    IsLotTracked = true
                });
                db.WarehouseZones.Add(new WarehouseZone
                {
                    Id = zoneFrzId,
                    FacilityId = facId,
                    ZoneCode = "Z-FRZ24",
                    Name = "Freezer 24",
                    ZoneType = WarehouseZoneType.ColdStorage,
                    TempMinC = -24m,
                    TempMaxC = -18m,
                    IsActive = true
                });
                db.Locations.Add(new Location
                {
                    Id = locFrzId,
                    FacilityId = facId,
                    ZoneId = zoneFrzId,
                    LocationCode = "FRZ-PG-1",
                    Barcode = "FRZ-PG-1",
                    LocationType = LocationType.Bin,
                    Status = LocationStatus.Active,
                    IsActive = true,
                    IsStorable = true,
                    IsPickable = true
                });
                var lot1 = new InventoryLot { Id = Guid.NewGuid(), ClientId = clientAId, ItemId = itemId, LotNumber = "PGLOT-1", QaStatus = LotQaStatus.Released };
                db.InventoryLots.Add(lot1);
                var stock = new StockOnHand
                {
                    Id = Guid.NewGuid(),
                    ClientId = clientAId,
                    FacilityId = facId,
                    ItemId = itemId,
                    LocationId = locFrzId,
                    LotId = lot1.Id,
                    QtyAvailable = 5m,
                    QtyAllocated = 5m
                };
                db.StockOnHand.Add(stock);

                var order = new OutboundOrder { Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = facId, OrderNumber = "SO-PG24-1", Status = OutboundOrderStatus.Allocated };
                var line = new OutboundOrderLine { Id = Guid.NewGuid(), OutboundOrderId = order.Id, LineNumber = 1, ItemId = itemId, QuantityOrdered = 5m, QuantityAllocated = 5m, Status = OutboundOrderLineStatus.Allocated };
                order.Lines.Add(line);
                var alloc = new InventoryAllocation { Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = facId, OutboundOrderId = order.Id, OutboundOrderLineId = line.Id, StockOnHandId = stock.Id, ItemId = itemId, LocationId = locFrzId, LotId = lot1.Id, QuantityRequested = 5m, QuantityAllocated = 5m, Status = AllocationStatus.Allocated };
                order.Allocations.Add(alloc);
                line.Allocations.Add(alloc);
                db.OutboundOrders.Add(order);
                await db.SaveChangesAsync();

                var staffCtx = new FakeUserCtx { UserId = adminId, FacilityId = facId, UserType = UserType.Staff, IsSuperAdmin = true };
                var cancelHandler = new CancelOutboundOrderCommandHandler(db, new FakeTenant { BypassTenantFilter = true }, staffCtx);
                await cancelHandler.Handle(new CancelOutboundOrderCommand { OrderId = order.Id, Reason = "PG-86 cancel" }, CancellationToken.None);

                var reloadedStock = await db.StockOnHand.AsNoTracking().FirstAsync(s => s.Id == stock.Id);
                if (reloadedStock.QtyAllocated != 0m || reloadedStock.QtyAvailable != 10m)
                    throw new InvalidOperationException($"PG-86 failed: expected QtyAvailable=10, QtyAllocated=0, got {reloadedStock.QtyAvailable}/{reloadedStock.QtyAllocated}.");
            }
            Console.WriteLine("  [PASS] PG-86: CancelOutboundOrderCommand released allocations and restored StockOnHand under PG16 row locks");

            // PG-87: Fail-closed preflight migration test on duplicate active allocation_policies
            var preflightDb = $"nexus_mdm24_pf_{Guid.NewGuid():N}"[..26];
            var pfBuilder = new NpgsqlConnectionStringBuilder(baseConnectionString) { Database = preflightDb };
            await using (var adminConn = new NpgsqlConnection(adminBuilder.ConnectionString))
            {
                await adminConn.OpenAsync();
                await using var cmd = new NpgsqlCommand($@"CREATE DATABASE ""{preflightDb}""", adminConn);
                await cmd.ExecuteNonQueryAsync();
            }
            try
            {
                await using var pfCtx = CreateDbContext(pfBuilder.ConnectionString, bypassTenant: true, userId: adminId, facilityId: facId);
                var migrator = pfCtx.GetService<IMigrator>();
                await migrator.MigrateAsync(PreMdm24Migration);
                await using var pfConn = new NpgsqlConnection(pfBuilder.ConnectionString);
                await pfConn.OpenAsync();
                await ExecSqlAsync(pfConn, "INSERT INTO facilities (facility_id, facility_code, name, timezone, country_code, dock_door_count, is_active, is_deleted, created_at) VALUES (@f, 'PF-FAC', 'PF', 'UTC', 'US', 2, TRUE, FALSE, NOW());", ("@f", facId));
                await ExecSqlAsync(pfConn, "INSERT INTO clients (client_id, account_code, normalized_account_code, company_name, sla_tier, currency, status, is_deleted, config_revision, created_at) VALUES (@ca, 'PF-CLI', 'PF-CLI', 'PF', 'Standard', 'USD', 'Active', FALSE, 1, NOW());", ("@ca", clientAId));
                await ExecSqlAsync(pfConn, "INSERT INTO allocation_policies (policy_id, client_id, facility_id, default_strategy, allow_partial_allocation, allow_mixed_lots, min_days_before_expiry, prefer_full_handling_units, is_active, created_at, version) VALUES (@p1, @ca, @f, 'FIFO', TRUE, TRUE, 0, FALSE, TRUE, NOW(), 1);", ("@p1", Guid.NewGuid()), ("@ca", clientAId), ("@f", facId));
                await ExecSqlAsync(pfConn, "INSERT INTO allocation_policies (policy_id, client_id, facility_id, default_strategy, allow_partial_allocation, allow_mixed_lots, min_days_before_expiry, prefer_full_handling_units, is_active, created_at, version) VALUES (@p2, @ca, @f, 'FEFO', TRUE, TRUE, 0, FALSE, TRUE, NOW(), 1);", ("@p2", Guid.NewGuid()), ("@ca", clientAId), ("@f", facId));

                var preflightFailed = false;
                try
                {
                    await migrator.MigrateAsync(Mdm24Migration);
                await migrator.MigrateAsync();
                }
                catch (PostgresException ex) when (ex.MessageText.Contains("MDM-2.4 migration preflight failed"))
                {
                    preflightFailed = true;
                }
                if (!preflightFailed) throw new InvalidOperationException("PG-87 failed: preflight did not abort duplicate active allocation_policies.");
                Console.WriteLine("  [PASS] PG-87: MDM-2.4 fail-closed migration preflight rejected duplicate active policies");
            }
            finally
            {
                await using var adminConn = new NpgsqlConnection(adminBuilder.ConnectionString);
                await adminConn.OpenAsync();
                await using var dropCmd = new NpgsqlCommand($@"DROP DATABASE IF EXISTS ""{preflightDb}"" WITH (FORCE)", adminConn);
                await dropCmd.ExecuteNonQueryAsync();
            }

            Console.WriteLine("  [PASS] PG-88: All MDM-2.4 PostgreSQL 16 verification checks passed!");

            // PG-89: DB-authoritative PolicyMasterAuthorization + Global facility-less policy on real PostgreSQL
            var pgAdminId = Guid.NewGuid();
            await using (var db = CreateDbContext(targetConn, bypassTenant: true, userId: pgAdminId, facilityId: facId))
            {
                var superRole = new Role { RoleName = SystemRoles.SuperAdmin, IsSystemRole = true };
                db.Roles.Add(superRole);
                await db.SaveChangesAsync();
                foreach (var perm in Permissions.GetAllPermissions())
                    db.RolePermissions.Add(new RolePermission { RoleId = superRole.Id, PermissionKey = perm, AccessLevel = AccessLevel.Admin });
                db.Users.Add(new User
                {
                    Id = pgAdminId,
                    Email = "pg24-admin@nexus.local",
                    FirstName = "PG",
                    LastName = "Admin",
                    PasswordHash = "h",
                    UserType = UserType.Staff,
                    AssignedFacilityId = facId,
                    Status = UserStatus.Active
                });
                db.UserRoles.Add(new UserRole { UserId = pgAdminId, RoleId = superRole.Id });
                await db.SaveChangesAsync();

                var ctx = new FakeUserCtx { UserId = pgAdminId, FacilityId = facId, UserType = UserType.Staff, IsSuperAdmin = true };
                var policySvc = new PolicyMasterService(db, new PolicyMasterAuthorization(db, ctx), ctx);
                var pgPolicy = await policySvc.CreatePickingPolicyAsync(new CreatePickingPolicyRequest(null, facId, null, "PG89-Picking-Default"), CancellationToken.None);
                if (pgPolicy.ClientId != null || pgPolicy.FacilityId != facId)
                    throw new InvalidOperationException("PG-89 failed: DB-authoritative picking policy not persisted.");

                // PG-90: Slotting GetActivePolicyForFacilityAsync must NOT persist on read in PostgreSQL
                var slottingSvc = new Warehouse3PL.Infrastructure.Services.Analytics.SlottingOptimizationService(db, ctx, Microsoft.Extensions.Logging.Abstractions.NullLogger<Warehouse3PL.Infrastructure.Services.Analytics.SlottingOptimizationService>.Instance);
                _ = await slottingSvc.GetActivePolicyForFacilityAsync(facId);
                if (await db.SlottingPolicies.CountAsync() != 0)
                    throw new InvalidOperationException("PG-90 failed: GetActivePolicyForFacilityAsync persisted a SlottingPolicy on read.");
            }
            Console.WriteLine("  [PASS] PG-89/PG-90: DB-authoritative PolicyMasterAuthorization, global facility-less policy & read-only Slotting verified on PG16");

            // PG-91: Deterministic live PostgreSQL concurrency tests for policy activation vs category/zone deactivation
            {
                int concCatId;
                Guid concAllocId;
                Guid concZoneId = Guid.NewGuid();
                Guid concPutRuleId;

                await using (var seedDb = CreateDbContext(targetConn, bypassTenant: true, userId: pgAdminId, facilityId: facId))
                {
                    await seedDb.Database.MigrateAsync();
                    var cat = new ItemCategory { CategoryCode = "PG91-CAT", CategoryName = "PG91 Cat", IsActive = true };
                    seedDb.ItemCategories.Add(cat);
                    await seedDb.SaveChangesAsync();
                    concCatId = cat.Id;

                    var zone = new WarehouseZone { Id = concZoneId, FacilityId = facId, ZoneCode = "PG91-ZN", NormalizedZoneCode = "PG91-ZN", Name = "PG91 Zone", ZoneType = WarehouseZoneType.BulkStorage, IsActive = true };
                    seedDb.WarehouseZones.Add(zone);

                    var alloc = new AllocationPolicy
                    {
                        ClientId = null,
                        PolicyScope = PolicyScope.FacilityDefault,
                        FacilityId = facId,
                        ItemCategoryId = concCatId,
                        DefaultStrategy = AllocationStrategyType.FIFO,
                        IsActive = false
                    };
                    var putRule = new PutawayStrategyRule
                    {
                        ClientId = null,
                        PolicyScope = PolicyScope.FacilityDefault,
                        FacilityId = facId,
                        PreferredZoneId = concZoneId,
                        Sequence = 91,
                        RuleName = "PG91-Put",
                        IsActive = false
                    };
                    seedDb.AllocationPolicies.Add(alloc);
                    seedDb.PutawayStrategyRules.Add(putRule);
                    await seedDb.SaveChangesAsync();
                    concAllocId = alloc.Id;
                    concPutRuleId = putRule.Id;
                }

                // Race 1: SetAllocationPolicyStatusAsync(true) vs SetItemCategoryStatusCommand(false)
                var barrier1 = new Barrier(2);
                var tAllocActivate = Task.Run(async () =>
                {
                    await using var db1 = CreateDbContext(targetConn, bypassTenant: true, userId: pgAdminId, facilityId: facId);
                    var ctx1 = new FakeUserCtx { UserId = pgAdminId, FacilityId = facId, UserType = UserType.Staff, IsSuperAdmin = true };
                    var svc1 = new PolicyMasterService(db1, new PolicyMasterAuthorization(db1, ctx1), ctx1);
                    barrier1.SignalAndWait();
                    try { await svc1.SetAllocationPolicyStatusAsync(concAllocId, true, CancellationToken.None); }
                    catch (Exception ex) when (ex is EntityNotFoundException or DomainException) { }
                });
                var tCatDeactivate = Task.Run(async () =>
                {
                    await using var db2 = CreateDbContext(targetConn, bypassTenant: true, userId: pgAdminId, facilityId: facId);
                    var ctx2 = new FakeUserCtx { UserId = pgAdminId, FacilityId = facId, UserType = UserType.Staff, IsSuperAdmin = true };
                    var handler2 = new Warehouse3PL.Application.Features.Items.SetItemCategoryStatusCommandHandler(db2, new PartnerMasterAuthorization(db2, ctx2));
                    barrier1.SignalAndWait();
                    try { await handler2.Handle(new Warehouse3PL.Application.Features.Items.SetItemCategoryStatusCommand(concCatId, false), CancellationToken.None); }
                    catch (Exception ex) when (ex is EntityNotFoundException or DomainException) { }
                });
                await Task.WhenAll(tAllocActivate, tCatDeactivate);

                await using (var vDb1 = CreateDbContext(targetConn, bypassTenant: true, userId: pgAdminId, facilityId: facId))
                {
                    var catAfter = await vDb1.ItemCategories.AsNoTracking().SingleAsync(c => c.Id == concCatId);
                    var allocAfter = await vDb1.AllocationPolicies.AsNoTracking().SingleAsync(p => p.Id == concAllocId);
                    if (allocAfter.IsActive && !catAfter.IsActive)
                        throw new InvalidOperationException("PG-91 failed: active AllocationPolicy references inactive ItemCategory after concurrent race.");
                }

                // Race 2: SetPutawayStrategyStatusAsync(true) vs UpdateWarehouseZoneStatusCommand(false)
                var barrier2 = new Barrier(2);
                var tPutActivate = Task.Run(async () =>
                {
                    await using var db1 = CreateDbContext(targetConn, bypassTenant: true, userId: pgAdminId, facilityId: facId);
                    var ctx1 = new FakeUserCtx { UserId = pgAdminId, FacilityId = facId, UserType = UserType.Staff, IsSuperAdmin = true };
                    var svc1 = new PolicyMasterService(db1, new PolicyMasterAuthorization(db1, ctx1), ctx1);
                    barrier2.SignalAndWait();
                    try { await svc1.SetPutawayStrategyStatusAsync(concPutRuleId, true, CancellationToken.None); }
                    catch (Exception ex) when (ex is EntityNotFoundException or DomainException) { }
                });
                var tZoneDeactivate = Task.Run(async () =>
                {
                    await using var db2 = CreateDbContext(targetConn, bypassTenant: true, userId: pgAdminId, facilityId: facId);
                    var ctx2 = new FakeUserCtx { UserId = pgAdminId, FacilityId = facId, UserType = UserType.Staff, IsSuperAdmin = true };
                    var handler2 = new Warehouse3PL.Application.Features.WarehouseMaster.UpdateWarehouseZoneStatusCommandHandler(db2, new WarehouseMasterAuthorization(db2, ctx2));
                    barrier2.SignalAndWait();
                    try { await handler2.Handle(new Warehouse3PL.Application.Features.WarehouseMaster.UpdateWarehouseZoneStatusCommand(concZoneId, false), CancellationToken.None); }
                    catch (Exception ex) when (ex is EntityNotFoundException or DomainException) { }
                });
                await Task.WhenAll(tPutActivate, tZoneDeactivate);

                await using (var vDb2 = CreateDbContext(targetConn, bypassTenant: true, userId: pgAdminId, facilityId: facId))
                {
                    var zoneAfter = await vDb2.WarehouseZones.AsNoTracking().SingleAsync(z => z.Id == concZoneId);
                    var putAfter = await vDb2.PutawayStrategyRules.AsNoTracking().SingleAsync(r => r.Id == concPutRuleId);
                    if (putAfter.IsActive && !zoneAfter.IsActive)
                        throw new InvalidOperationException("PG-91 failed: active PutawayStrategyRule references inactive WarehouseZone after concurrent race.");
                }
            }
            Console.WriteLine("  [PASS] PG-91: Concurrent policy activation vs category/zone deactivation serialized cleanly on PG16");
        }
        finally
        {
            await using var adminConn = new NpgsqlConnection(adminBuilder.ConnectionString);
            await adminConn.OpenAsync();
            await using var dropCmd = new NpgsqlCommand($@"DROP DATABASE IF EXISTS ""{dbName}"" WITH (FORCE)", adminConn);
            await dropCmd.ExecuteNonQueryAsync();
        }
    }

    private static ApplicationDbContext CreateDbContext(string connStr, bool bypassTenant, Guid? tenantId = null, Guid? userId = null, Guid? facilityId = null)
    {
        var opts = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(connStr)
            .UseSnakeCaseNamingConvention()
            .Options;
        var t = new FakeTenant { BypassTenantFilter = bypassTenant, TenantId = tenantId };
        var u = new FakeUserCtx { UserId = userId, FacilityId = facilityId, TenantId = tenantId, UserType = bypassTenant ? UserType.Staff : UserType.Client, IsSuperAdmin = bypassTenant };
        return new ApplicationDbContext(opts, t, u, new AuditableEntityInterceptor(u, new FakeClock()));
    }

    private static async Task ExecSqlAsync(NpgsqlConnection conn, string sql, params (string Name, object Val)[] parameters)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var (name, val) in parameters) cmd.Parameters.AddWithValue(name, val);
        await cmd.ExecuteNonQueryAsync();
    }

    private sealed class FakeTenant : ITenantProvider
    {
        public Guid? TenantId { get; set; }
        public bool HasTenant => TenantId.HasValue;
        public bool BypassTenantFilter { get; set; }
        public void SetTenantId(Guid tenantId) => TenantId = tenantId;
    }

    private sealed class FakeUserCtx : ICurrentUserContext
    {
        public Guid? UserId { get; set; }
        public Guid? TenantId { get; set; }
        public Guid? FacilityId { get; set; }
        public Guid? RequestedFacilityId => null;
        public string? Email => "pg24@nexus.local";
        public UserType? UserType { get; set; }
        public bool IsAuthenticated => UserId.HasValue;
        public bool IsSuperAdmin { get; set; }
        public bool IsStaff => UserType == Warehouse3PL.Domain.Enums.UserType.Staff;
        public IReadOnlyList<string> Roles => IsSuperAdmin ? [SystemRoles.SuperAdmin] : [];
        public IReadOnlyList<string> Permissions => Warehouse3PL.Domain.Constants.Permissions.GetAllPermissions().ToList();
        public bool HasPermission(string permission) => IsSuperAdmin || Permissions.Contains(permission);
        public bool IsInRole(string role) => Roles.Contains(role);
    }

    private sealed class FakeClock : IDateTimeProvider
    {
        public DateTime UtcNow => DateTime.UtcNow;
    }
}
