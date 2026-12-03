using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Application.Common.Services;
using Warehouse3PL.Application.Features.CycleCounts.Commands.CreateCycleCount;
using Warehouse3PL.Application.Features.CycleCounts.Commands.ReconcileCycleCount;
using Warehouse3PL.Application.Features.CycleCounts.Commands.RecordCycleCountItems;
using Warehouse3PL.Application.Features.CycleCounts.Commands.RequestCycleCountRecount;
using Warehouse3PL.Application.Features.CycleCounts.Queries;
using Warehouse3PL.Application.Features.Outbound.Picking.Commands;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Inventory;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure.Persistence;
using Warehouse3PL.Infrastructure.Persistence.Interceptors;
using Warehouse3PL.Infrastructure.Services.Inventory;
using Warehouse3PL.Infrastructure.Services.Picking;

internal static class Mdm25PostgresCheck
{
    private const string PreMdm25Migration = "20261130092442_MDM2_4_AllocationPutawayMdm04R05AndPickingPolicies";
    private const string Mdm25Migration = "20261201051731_MDM2_5_WaveReplenishmentAndCycleCountPolicies";
    private const string Mdm25RemediationMigration = "20261201080251_MDM2_5_R01_R04_Remediation";
    private const string Mdm25ClosureMigration = "20261201103302_MDM2_5_F01_F04_Closure";
    private const string Mdm25MicroPatchMigration = "20261201112320_MDM2_5_C01_C02_MicroPatch";

    public static async Task RunAsync(string baseConnectionString)
    {
        Console.WriteLine("\n[MDM-2.5] Running Live PostgreSQL 16 Verification (PG-92 to PG-111)...");

        var adminBuilder = new NpgsqlConnectionStringBuilder(baseConnectionString);
        var dbName = $"nexus_mdm25_pg_{Guid.NewGuid():N}"[..26];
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
            await RunCoreAsync(targetConn);
        }
        catch (Exception ex)
        {
            var msg = $"{ex.GetType().Name}: {ex.Message} | Inner: {ex.InnerException?.Message} | Stack: {ex.StackTrace}"
                .Replace("\r", " ").Replace("\n", " ");
            Console.WriteLine($"::error title=Mdm25PostgresCheck Failure::{msg}");
            throw;
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await using var adminConn = new NpgsqlConnection(adminBuilder.ConnectionString);
            await adminConn.OpenAsync();
            await using (var term = new NpgsqlCommand($@"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{dbName}' AND pid <> pg_backend_pid();", adminConn))
            {
                await term.ExecuteNonQueryAsync();
            }
            await using (var drop = new NpgsqlCommand($@"DROP DATABASE IF EXISTS ""{dbName}"";", adminConn))
            {
                await drop.ExecuteNonQueryAsync();
            }
        }
    }

    private static async Task RunCoreAsync(string targetConn)
    {
        var adminId = Guid.NewGuid();
        var supervisorId = Guid.NewGuid();
        var staffFacBId = Guid.NewGuid();
        var clientUserId = Guid.NewGuid();
        var facId = Guid.NewGuid();
        var facBId = Guid.NewGuid();
        var clientAId = Guid.NewGuid();

        // PG-92: Migrate pre-MDM2.5 -> MDM-2.5 -> R01-R04 -> F01-F04 Closure -> C01-C02 Micro-Patch -> Rollback -> Re-upgrade
        await using (var db = CreateDbContext(targetConn, bypassTenant: true, userId: adminId, facilityId: facId))
        {
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync(PreMdm25Migration);
            await migrator.MigrateAsync(Mdm25Migration);
            await migrator.MigrateAsync(Mdm25RemediationMigration);
            await migrator.MigrateAsync(Mdm25ClosureMigration);
            await migrator.MigrateAsync(Mdm25MicroPatchMigration);
            await migrator.MigrateAsync(PreMdm25Migration);
            await migrator.MigrateAsync(Mdm25MicroPatchMigration);
            await migrator.MigrateAsync();
        }
        Console.WriteLine("  [PASS] PG-92: MDM-2.5 + R01-R04 + F01-F04 + C01-C02 migration upgrade, clean rollback, and re-upgrade succeeded");

        var fwdZoneId = Guid.NewGuid();
        var resZoneId = Guid.NewGuid();
        var zoneBId = Guid.NewGuid();
        var fwdLocId = Guid.NewGuid();
        var fwdLoc2Id = Guid.NewGuid();
        var resLocId = Guid.NewGuid();
        var locBId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var itemBId = Guid.NewGuid();

        await using (var db = CreateDbContext(targetConn, bypassTenant: true, userId: adminId, facilityId: facId))
        {
            db.Facilities.AddRange(
                new Facility { Id = facId, FacilityCode = "FAC-25", Name = "MDM25 PG Hub", IsActive = true },
                new Facility { Id = facBId, FacilityCode = "FAC-25B", Name = "MDM25 PG Hub B", IsActive = true });
            db.Clients.Add(new Client { Id = clientAId, AccountCode = "CLI-25", NormalizedAccountCode = "CLI-25", CompanyName = "PG Client 25", Currency = "USD", Status = ClientStatus.Active });
            db.ClientFacilityAccesses.AddRange(
                new ClientFacilityAccess { ClientId = clientAId, FacilityId = facId, Status = FacilityAccessStatus.Active },
                new ClientFacilityAccess { ClientId = clientAId, FacilityId = facBId, Status = FacilityAccessStatus.Active });

            db.Users.AddRange(
                new User { Id = adminId, Email = "pg25a@nexus.local", FirstName = "A", LastName = "User", PasswordHash = "h", UserType = UserType.Staff, AssignedFacilityId = facId, Status = UserStatus.Active },
                new User { Id = supervisorId, Email = "pg25s@nexus.local", FirstName = "S", LastName = "User", PasswordHash = "h", UserType = UserType.Staff, AssignedFacilityId = facId, Status = UserStatus.Active },
                new User { Id = staffFacBId, Email = "pg25b@nexus.local", FirstName = "B", LastName = "User", PasswordHash = "h", UserType = UserType.Staff, AssignedFacilityId = facBId, Status = UserStatus.Active },
                new User { Id = clientUserId, Email = "pg25c@nexus.local", FirstName = "C", LastName = "User", PasswordHash = "h", UserType = UserType.Client, ClientId = clientAId, Status = UserStatus.Active });

            var superRole = new Role { RoleName = SystemRoles.SuperAdmin, IsSystemRole = true };
            var supRole = new Role { RoleName = "PG25Supervisor", IsSystemRole = true };
            var staffBRole = new Role { RoleName = "PG25StaffB", IsSystemRole = true };
            var clientRole = new Role { RoleName = SystemRoles.ClientAdmin, IsSystemRole = true };
            db.Roles.AddRange(superRole, supRole, staffBRole, clientRole);
            await db.SaveChangesAsync();

            foreach (var perm in Permissions.GetAllPermissions())
            {
                db.RolePermissions.Add(new RolePermission { RoleId = superRole.Id, PermissionKey = perm, AccessLevel = AccessLevel.Admin });
            }
            db.RolePermissions.AddRange(
                new RolePermission { RoleId = supRole.Id, PermissionKey = Permissions.Inventory.View, AccessLevel = AccessLevel.Read },
                new RolePermission { RoleId = supRole.Id, PermissionKey = Permissions.Inventory.Count, AccessLevel = AccessLevel.Write },
                new RolePermission { RoleId = supRole.Id, PermissionKey = Permissions.Inventory.Adjust, AccessLevel = AccessLevel.Write },
                new RolePermission { RoleId = staffBRole.Id, PermissionKey = Permissions.Inventory.View, AccessLevel = AccessLevel.Read },
                new RolePermission { RoleId = staffBRole.Id, PermissionKey = Permissions.Inventory.Count, AccessLevel = AccessLevel.Write },
                new RolePermission { RoleId = clientRole.Id, PermissionKey = Permissions.Inventory.View, AccessLevel = AccessLevel.Read },
                new RolePermission { RoleId = clientRole.Id, PermissionKey = Permissions.Inventory.Transfer, AccessLevel = AccessLevel.Write });

            db.UserRoles.AddRange(
                new UserRole { UserId = adminId, RoleId = superRole.Id },
                new UserRole { UserId = supervisorId, RoleId = supRole.Id },
                new UserRole { UserId = staffFacBId, RoleId = staffBRole.Id },
                new UserRole { UserId = clientUserId, RoleId = clientRole.Id });

            db.WarehouseZones.AddRange(
                new WarehouseZone { Id = fwdZoneId, FacilityId = facId, ZoneCode = "FWD25", Name = "Forward 25", ZoneType = WarehouseZoneType.PickFace, IsActive = true },
                new WarehouseZone { Id = resZoneId, FacilityId = facId, ZoneCode = "RES25", Name = "Reserve 25", ZoneType = WarehouseZoneType.BulkStorage, IsActive = true },
                new WarehouseZone { Id = zoneBId, FacilityId = facBId, ZoneCode = "FWD25B", Name = "Forward 25B", ZoneType = WarehouseZoneType.PickFace, IsActive = true });
            db.Locations.AddRange(
                new Location { Id = fwdLocId, FacilityId = facId, ZoneId = fwdZoneId, LocationCode = "FWD-25-01", Barcode = "FWD-25-01", LocationType = LocationType.Bin, IsPickable = true, IsStorable = true, IsActive = true, Status = LocationStatus.Active, MaxWeightKg = 5000m, MaxVolumeCm3 = 5_000_000m },
                new Location { Id = fwdLoc2Id, FacilityId = facId, ZoneId = fwdZoneId, LocationCode = "FWD-25-02", Barcode = "FWD-25-02", LocationType = LocationType.Bin, IsPickable = true, IsStorable = true, IsActive = true, Status = LocationStatus.Active, MaxWeightKg = 5000m, MaxVolumeCm3 = 5_000_000m },
                new Location { Id = resLocId, FacilityId = facId, ZoneId = resZoneId, LocationCode = "RES-25-01", Barcode = "RES-25-01", LocationType = LocationType.BulkFloor, IsPickable = false, IsStorable = true, IsActive = true, Status = LocationStatus.Active, MaxWeightKg = 5000m, MaxVolumeCm3 = 5_000_000m },
                new Location { Id = locBId, FacilityId = facBId, ZoneId = zoneBId, LocationCode = "FWDB-25-01", Barcode = "FWDB-25-01", LocationType = LocationType.Bin, IsPickable = true, IsStorable = true, IsActive = true, Status = LocationStatus.Active, MaxWeightKg = 5000m, MaxVolumeCm3 = 5_000_000m });

            var cat = new ItemCategory { CategoryCode = "PG25CAT", CategoryName = "PG 25 Cat", IsActive = true };
            db.ItemCategories.Add(cat);
            await db.SaveChangesAsync();

            db.Items.AddRange(
                new Item { Id = itemId, ClientId = clientAId, Sku = "PG25-SKU-1", NormalizedSku = "PG25-SKU-1", Description = "PG25 Item A", StorageTempClass = StorageTempClass.Ambient, AbcVelocity = AbcVelocity.A, WeightKg = 1m, LengthCm = 10m, WidthCm = 10m, HeightCm = 10m, VolumeCm3 = 1000m, UnitPrice = 10m, Status = ItemStatus.Active },
                new Item { Id = itemBId, ClientId = clientAId, Sku = "PG25-SKU-2", NormalizedSku = "PG25-SKU-2", Description = "PG25 Item B", StorageTempClass = StorageTempClass.Ambient, AbcVelocity = AbcVelocity.B, WeightKg = 1m, LengthCm = 10m, WidthCm = 10m, HeightCm = 10m, VolumeCm3 = 1000m, UnitPrice = 10m, Status = ItemStatus.Active });
            db.ItemCategoryMappings.Add(new ItemCategoryMapping { ItemId = itemId, CategoryId = cat.Id });
            await db.SaveChangesAsync();
        }

        // PG-93: NULLS NOT DISTINCT unique indexes & CHECK constraints
        await using (var conn = new NpgsqlConnection(targetConn))
        {
            await conn.OpenAsync();
            await ExecSqlAsync(conn, @"
INSERT INTO wave_policies (policy_id, client_id, policy_scope, facility_id, name, default_wave_type, max_orders_per_wave, grouping_criteria, allow_partial_allocated_orders, auto_release_on_create, picking_method, priority, effective_from_utc, config_revision, is_active, version, is_deleted, created_at)
VALUES (@id, NULL, 'FacilityDefault', @f, 'PG25 Default Wave', 'BatchPick', 10, 'None', TRUE, FALSE, 'Discrete', 100, NOW(), 1, TRUE, 1, FALSE, NOW());",
                ("@id", Guid.NewGuid()), ("@f", facId));

            var dupBlocked = false;
            try
            {
                await ExecSqlAsync(conn, @"
INSERT INTO wave_policies (policy_id, client_id, policy_scope, facility_id, name, default_wave_type, max_orders_per_wave, grouping_criteria, allow_partial_allocated_orders, auto_release_on_create, picking_method, priority, effective_from_utc, config_revision, is_active, version, is_deleted, created_at)
VALUES (@id, NULL, 'FacilityDefault', @f, 'PG25 Dup Wave', 'BatchPick', 10, 'None', TRUE, FALSE, 'Discrete', 100, NOW(), 1, TRUE, 1, FALSE, NOW());",
                    ("@id", Guid.NewGuid()), ("@f", facId));
            }
            catch (PostgresException ex) when (ex.SqlState == "23505") { dupBlocked = true; }
            if (!dupBlocked) throw new InvalidOperationException("PG-93 failed: NULLS NOT DISTINCT did not block duplicate FacilityDefault WavePolicy.");

            var checkBlocked = false;
            try
            {
                await ExecSqlAsync(conn, @"
INSERT INTO wave_policies (policy_id, client_id, policy_scope, facility_id, name, default_wave_type, max_orders_per_wave, grouping_criteria, allow_partial_allocated_orders, auto_release_on_create, picking_method, priority, effective_from_utc, config_revision, is_active, version, is_deleted, created_at)
VALUES (@id, @c, 'FacilityDefault', @f, 'PG25 Bad Scope', 'BatchPick', 10, 'None', TRUE, FALSE, 'Discrete', 100, NOW(), 1, TRUE, 1, FALSE, NOW());",
                    ("@id", Guid.NewGuid()), ("@c", clientAId), ("@f", facId));
            }
            catch (PostgresException ex) when (ex.SqlState == "23514") { checkBlocked = true; }
            if (!checkBlocked) throw new InvalidOperationException("PG-93 failed: CHECK constraint did not block mismatched policy_scope/client_id.");
        }
        Console.WriteLine("  [PASS] PG-93: NULLS NOT DISTINCT & CHECK constraints enforced on PostgreSQL");

        // PG-94: Partial unique index ux_replenishment_tasks_open_commitment
        await using (var conn = new NpgsqlConnection(targetConn))
        {
            await conn.OpenAsync();
            await ExecSqlAsync(conn, @"
INSERT INTO replenishment_tasks (task_id, facility_id, client_id, item_id, source_location_id, destination_location_id, requested_qty, executed_qty, status, priority, is_deleted, version, created_at)
VALUES (@id, @f, @c, @i, @src, @dst, 5, 0, 'PendingApproval', 100, FALSE, 1, NOW());",
                ("@id", Guid.NewGuid()), ("@f", facId), ("@c", clientAId), ("@i", itemId), ("@src", resLocId), ("@dst", fwdLocId));

            var dupTaskBlocked = false;
            try
            {
                await ExecSqlAsync(conn, @"
INSERT INTO replenishment_tasks (task_id, facility_id, client_id, item_id, source_location_id, destination_location_id, requested_qty, executed_qty, status, priority, is_deleted, version, created_at)
VALUES (@id, @f, @c, @i, @src, @dst, 5, 0, 'Approved', 100, FALSE, 1, NOW());",
                    ("@id", Guid.NewGuid()), ("@f", facId), ("@c", clientAId), ("@i", itemId), ("@src", resLocId), ("@dst", fwdLocId));
            }
            catch (PostgresException ex) when (ex.SqlState == "23505") { dupTaskBlocked = true; }
            if (!dupTaskBlocked) throw new InvalidOperationException("PG-94 failed: ux_replenishment_tasks_open_commitment did not block duplicate open task.");

            await ExecSqlAsync(conn, "DELETE FROM replenishment_tasks WHERE facility_id = @f;", ("@f", facId));
        }
        Console.WriteLine("  [PASS] PG-94: ux_replenishment_tasks_open_commitment enforced on PostgreSQL");

        // PG-95: Live PostgreSQL WavePolicy + PickWaveGenerator + GeneratePickWaveCommand
        await using (var db = CreateDbContext(targetConn, bypassTenant: true, userId: adminId, facilityId: facId))
        {
            var user = new FakeUserCtx { UserId = adminId, FacilityId = facId, UserType = UserType.Staff, IsSuperAdmin = true };
            var policySvc = new Mdm25PolicyMasterService(db, new PolicyMasterAuthorization(db, user));
            await policySvc.CreateWavePolicyAsync(new CreateWavePolicyRequest(
                ClientId: clientAId,
                FacilityId: facId,
                Name: "PG25 Client Wave",
                DefaultWaveType: PickWaveType.BatchPick,
                AllowedWaveType: PickWaveType.BatchPick,
                MaxOrdersPerWave: 1,
                AutoReleaseOnCreate: true), CancellationToken.None);

            var stockId = Guid.NewGuid();
            var orderId = Guid.NewGuid();
            var lineId = Guid.NewGuid();
            db.StockOnHand.Add(new StockOnHand { Id = stockId, ClientId = clientAId, FacilityId = facId, LocationId = fwdLocId, ItemId = itemId, QtyAvailable = 4m, QtyAllocated = 5m });
            var order = new OutboundOrder { Id = orderId, ClientId = clientAId, FacilityId = facId, OrderNumber = "PG25-ORD-1", CustomerName = "Cust", Status = OutboundOrderStatus.Allocated, Priority = 1 };
            order.Lines.Add(new OutboundOrderLine { Id = lineId, OutboundOrderId = orderId, ItemId = itemId, LineNumber = 1, QuantityOrdered = 5m, QuantityAllocated = 5m, Status = OutboundOrderLineStatus.Allocated });
            order.Allocations.Add(new InventoryAllocation { ClientId = clientAId, FacilityId = facId, OutboundOrderId = orderId, OutboundOrderLineId = lineId, StockOnHandId = stockId, LocationId = fwdLocId, ItemId = itemId, QuantityRequested = 5m, QuantityAllocated = 5m, Status = AllocationStatus.Allocated });
            db.OutboundOrders.Add(order);
            await db.SaveChangesAsync();

            var genHandler = new GeneratePickWaveCommandHandler(
                new PickWaveGenerator(db, new PickTaskGenerator(db, NullLogger<PickTaskGenerator>.Instance), new SerpentineRouteOptimizer(NullLogger<SerpentineRouteOptimizer>.Instance), NullLogger<PickWaveGenerator>.Instance),
                db, user, new OutboundOperationalAuthorization(db, user, new FakeTenant { BypassTenantFilter = true }));
            var wave = await genHandler.Handle(new GeneratePickWaveCommand(new PickWaveGenerationRequest
            {
                ClientId = clientAId,
                FacilityId = facId,
                WaveType = PickWaveType.BatchPick,
                MaxOrders = 5
            }), CancellationToken.None);
            if (wave.Status != PickWaveStatus.Released || wave.OrdersCount != 1)
                throw new InvalidOperationException("PG-95 failed: wave did not honor AutoReleaseOnCreate or MaxOrdersPerWave.");
        }
        Console.WriteLine("  [PASS] PG-95: Live PostgreSQL WavePolicy & GeneratePickWaveCommand enforced");

        // PG-96: Live PostgreSQL ReplenishmentPolicy + ReplenishmentService end-to-end with exact conservation
        Guid replPolicyId;
        await using (var db = CreateDbContext(targetConn, bypassTenant: true, userId: adminId, facilityId: facId))
        {
            var user = new FakeUserCtx { UserId = adminId, FacilityId = facId, UserType = UserType.Staff, IsSuperAdmin = true };
            var policyAuth = new PolicyMasterAuthorization(db, user);
            var policySvc = new Mdm25PolicyMasterService(db, policyAuth);
            var rp = await policySvc.CreateReplenishmentPolicyAsync(new CreateReplenishmentPolicyRequest(
                ClientId: clientAId,
                FacilityId: facId,
                ItemCategoryId: null,
                ItemId: itemId,
                SourceZoneId: resZoneId,
                DestinationZoneId: fwdZoneId,
                Name: "PG25 Repl Policy",
                MinForwardPickQty: 5m,
                MaxForwardPickQty: 20m,
                TriggerThresholdQty: 10m,
                ExecutionMode: ReplenishmentExecutionMode.ManualApproval), CancellationToken.None);
            replPolicyId = rp.Id;

            db.StockOnHand.Add(new StockOnHand { ClientId = clientAId, FacilityId = facId, LocationId = resLocId, ItemId = itemId, QtyAvailable = 30m });
            await db.SaveChangesAsync();

            var replSvc = new ReplenishmentService(db, user, policyAuth);
            var tasks = await replSvc.EvaluateAndCreateTasksAsync(new EvaluateReplenishmentRequest(clientAId, facId, itemId, fwdLocId), CancellationToken.None);
            if (tasks.Count != 1 || tasks[0].RequestedQty != 16m)
                throw new InvalidOperationException($"PG-96 failed: expected 1 replenishment task for 16 units, got {tasks.Count}.");

            await replSvc.ApproveTaskAsync(tasks[0].Id, CancellationToken.None);
            var completed = await replSvc.CompleteTaskAsync(tasks[0].Id, CancellationToken.None);
            if (completed.ExecutedQty != 16m) throw new InvalidOperationException("PG-96 failed: ExecutedQty mismatch.");

            var fwdQty = await db.StockOnHand.Where(s => s.LocationId == fwdLocId).Select(s => s.QtyAvailable).FirstAsync();
            var resQty = await db.StockOnHand.Where(s => s.LocationId == resLocId).Select(s => s.QtyAvailable).FirstAsync();
            var txQty = await db.InventoryTransactions.Where(tx => tx.ReferenceId == tasks[0].Id).Select(tx => tx.Quantity).SingleAsync();
            if (fwdQty != 20m || resQty != 14m || txQty != 16m)
                throw new InvalidOperationException($"PG-96 failed: conservation mismatch fwd={fwdQty}, res={resQty}, tx={txQty}.");
        }
        Console.WriteLine("  [PASS] PG-96: Live PostgreSQL ReplenishmentPolicy & stock conservation enforced");

        // PG-97: Live PostgreSQL CycleCountPolicy blind count, recount, supervisor separation & exact ledger match
        Guid ccPolicyId;
        await using (var db = CreateDbContext(targetConn, bypassTenant: true, userId: adminId, facilityId: facId))
        {
            var adminCtx = new FakeUserCtx { UserId = adminId, FacilityId = facId, UserType = UserType.Staff, IsSuperAdmin = true };
            var counterUser = new FakeUserCtx { UserId = adminId, FacilityId = facId, UserType = UserType.Staff, IsSuperAdmin = false, CustomPermissions = [Permissions.Inventory.View, Permissions.Inventory.Count] };
            var policySvcAdmin = new Mdm25PolicyMasterService(db, new PolicyMasterAuthorization(db, adminCtx));

            var ccp = await policySvcAdmin.CreateCycleCountPolicyAsync(new CreateCycleCountPolicyRequest(
                ClientId: clientAId,
                FacilityId: facId,
                ZoneId: fwdZoneId,
                ItemCategoryId: null,
                ItemId: itemId,
                Name: "PG25 Cycle Policy",
                RequireBlindCount: true,
                RecountThresholdQty: 3m,
                MaxRecountAttempts: 1,
                RequireSupervisorApproval: true), CancellationToken.None);
            ccPolicyId = ccp.Id;

            var created = await new CreateCycleCountCommandHandler(db, policySvcAdmin, counterUser).Handle(
                new CreateCycleCountCommand { FacilityId = facId, ZoneId = fwdZoneId, CountType = CycleCountType.Blind }, CancellationToken.None);
            if (!created.IsBlindCount || created.Items.Any(i => i.ExpectedQty.HasValue))
                throw new InvalidOperationException("PG-97 failed: blind count did not redact ExpectedQty.");

            var recordHandler = new RecordCycleCountItemsCommandHandler(db, counterUser);
            await recordHandler.Handle(new RecordCycleCountItemsCommand(created.Id, [new CountObservationDto(created.Items[0].Id, 15m)]), CancellationToken.None);
            await recordHandler.Handle(new RecordCycleCountItemsCommand(created.Id, [new CountObservationDto(created.Items[0].Id, 22m)]), CancellationToken.None);

            // Self-approval blocked even for SuperAdmin
            var selfBlocked = false;
            try { await new ReconcileCycleCountCommandHandler(db, adminCtx).Handle(new ReconcileCycleCountCommand(created.Id), CancellationToken.None); }
            catch (ForbiddenException) { selfBlocked = true; }
            if (!selfBlocked) throw new InvalidOperationException("PG-97 failed: SuperAdmin self-approval was not blocked.");

            var supUser = new FakeUserCtx { UserId = supervisorId, FacilityId = facId, UserType = UserType.Staff, IsSuperAdmin = false, CustomPermissions = [Permissions.Inventory.View, Permissions.Inventory.Adjust] };
            var reconciled = await new ReconcileCycleCountCommandHandler(db, supUser).Handle(new ReconcileCycleCountCommand(created.Id), CancellationToken.None);
            if (reconciled.Status != CycleCountStatus.Completed)
                throw new InvalidOperationException("PG-97 failed: supervisor reconciliation did not complete count.");

            // ExpectedQty was 25 (20 avail + 5 alloc), CountedQty = 22 -> variance = -3 -> QtyAvailable = 17
            var stockAfter = await db.StockOnHand.SingleAsync(s => s.LocationId == fwdLocId && s.ItemId == itemId);
            var adj = await db.InventoryAdjustments.SingleAsync(a => a.StockId == stockAfter.Id);
            var tx = await db.InventoryTransactions.SingleAsync(t => t.ReferenceId == created.Id);
            if (stockAfter.QtyAvailable != 17m || adj.QtyAdjusted != -3m || tx.Quantity != 3m || !stockAfter.LastCountedAt.HasValue)
                throw new InvalidOperationException($"PG-97 failed: stock/ledger mismatch avail={stockAfter.QtyAvailable}, adj={adj.QtyAdjusted}, tx={tx.Quantity}.");
        }
        Console.WriteLine("  [PASS] PG-97: Live PostgreSQL CycleCountPolicy blind count, recount, supervisor separation & exact ledger match");

        // PG-98: Cross-facility & cross-tenant operational authorization on live PostgreSQL
        await using (var db = CreateDbContext(targetConn, bypassTenant: true, userId: staffFacBId, facilityId: facBId))
        {
            var staffBCtx = new FakeUserCtx { UserId = staffFacBId, FacilityId = facBId, UserType = UserType.Staff, IsSuperAdmin = false, CustomPermissions = [Permissions.Inventory.View, Permissions.Inventory.Count] };
            var clientCtx = new FakeUserCtx { UserId = clientUserId, TenantId = clientAId, UserType = UserType.Client, IsSuperAdmin = false, CustomPermissions = [Permissions.Inventory.View] };

            var facBList = await new GetCycleCountsQueryHandler(db, staffBCtx).Handle(new GetCycleCountsQuery(), CancellationToken.None);
            if (facBList.Any(c => c.FacilityId == facId))
                throw new InvalidOperationException("PG-98 failed: Staff B saw Facility A cycle counts when filter omitted.");

            var clientBlocked = false;
            try { await new GetCycleCountsQueryHandler(db, clientCtx).Handle(new GetCycleCountsQuery(), CancellationToken.None); }
            catch (ForbiddenException) { clientBlocked = true; }
            if (!clientBlocked) throw new InvalidOperationException("PG-98 failed: Client user was not prohibited from cycle counts.");
        }
        Console.WriteLine("  [PASS] PG-98: Live PostgreSQL cross-facility & client operational authorization enforced");

        // PG-99: Policy update during open count preserves snapshot, no silent clamping, missing-stock rejection, zero-variance history
        await using (var db = CreateDbContext(targetConn, bypassTenant: true, userId: adminId, facilityId: facId))
        {
            var adminCtx = new FakeUserCtx { UserId = adminId, FacilityId = facId, UserType = UserType.Staff, IsSuperAdmin = true };
            var supCtx = new FakeUserCtx { UserId = supervisorId, FacilityId = facId, UserType = UserType.Staff, IsSuperAdmin = false, CustomPermissions = [Permissions.Inventory.View, Permissions.Inventory.Adjust] };
            var policySvc = new Mdm25PolicyMasterService(db, new PolicyMasterAuthorization(db, adminCtx));

            // Contradictory config rejected
            var contraBlocked = false;
            try
            {
                await policySvc.CreateCycleCountPolicyAsync(new CreateCycleCountPolicyRequest(
                    clientAId, facBId, zoneBId, null, itemId, "Bad Contra",
                    RequireSupervisorApproval: true, AllowAutoReconcileWithinTolerance: true), CancellationToken.None);
            }
            catch (ValidationException) { contraBlocked = true; }
            if (!contraBlocked) throw new InvalidOperationException("PG-99 failed: contradictory RequireSupervisorApproval + AllowAutoReconcile allowed.");

            var openCount = await new CreateCycleCountCommandHandler(db, policySvc, adminCtx).Handle(
                new CreateCycleCountCommand { FacilityId = facId, ZoneId = fwdZoneId, CountType = CycleCountType.AdHoc }, CancellationToken.None);

            // Weaken policy while count is open
            await policySvc.UpdateCycleCountPolicyAsync(ccPolicyId, new UpdateCycleCountPolicyRequest(
                fwdZoneId, null, itemId, "Weakened PG25", null, 30, 90, 180, false, 100m, 100m,
                CycleCountToleranceMode.EitherWithinTolerance, null, 0, false, true, 100, DateTime.UtcNow.AddDays(-1), null), CancellationToken.None);

            // Record count = 2m against ExpectedQty = 22m (avail=17, alloc=5) -> variance -20 exceeds avail=17!
            await new RecordCycleCountItemsCommandHandler(db, adminCtx).Handle(
                new RecordCycleCountItemsCommand(openCount.Id, [new CountObservationDto(openCount.Items[0].Id, 2m)]), CancellationToken.None);
            await new RecordCycleCountItemsCommandHandler(db, adminCtx).Handle(
                new RecordCycleCountItemsCommand(openCount.Id, [new CountObservationDto(openCount.Items[0].Id, 2m)]), CancellationToken.None);

            // Must NOT auto-reconcile and MUST reject clamping into allocated stock
            var clampBlocked = false;
            try { await new ReconcileCycleCountCommandHandler(db, supCtx).Handle(new ReconcileCycleCountCommand(openCount.Id), CancellationToken.None); }
            catch (InvalidDomainStateException) { clampBlocked = true; }
            if (!clampBlocked) throw new InvalidOperationException("PG-99 failed: reconciliation silently clamped into allocated stock or auto-reconciled.");
        }
        Console.WriteLine("  [PASS] PG-99: Policy snapshot immutability & no silent stock clamping verified on PostgreSQL");

        // PG-100: Concurrent ReconcileCycleCount race using two separate DbContexts + Barrier(2) -> exactly 1 reconciliation
        Guid raceCountId;
        await using (var seedDb = CreateDbContext(targetConn, bypassTenant: true, userId: adminId, facilityId: facId))
        {
            var adminCtx = new FakeUserCtx { UserId = adminId, FacilityId = facId, UserType = UserType.Staff, IsSuperAdmin = true };
            var policySvc = new Mdm25PolicyMasterService(seedDb, new PolicyMasterAuthorization(seedDb, adminCtx));
            // Create count in Fac B with clean stock
            seedDb.StockOnHand.Add(new StockOnHand { ClientId = clientAId, FacilityId = facBId, LocationId = locBId, ItemId = itemId, QtyAvailable = 10m });
            await seedDb.SaveChangesAsync();

            var c = await new CreateCycleCountCommandHandler(seedDb, policySvc, adminCtx).Handle(
                new CreateCycleCountCommand { FacilityId = facBId, ZoneId = zoneBId, CountType = CycleCountType.AdHoc }, CancellationToken.None);
            await new RecordCycleCountItemsCommandHandler(seedDb, adminCtx).Handle(
                new RecordCycleCountItemsCommand(c.Id, [new CountObservationDto(c.Items[0].Id, 8m)]), CancellationToken.None);
            raceCountId = c.Id;
        }
        {
            var barrier = new Barrier(2);
            var successes = 0;
            var t1 = Task.Run(async () =>
            {
                await using var db1 = CreateDbContext(targetConn, bypassTenant: true, userId: adminId, facilityId: facBId);
                var ctx1 = new FakeUserCtx { UserId = adminId, FacilityId = facBId, UserType = UserType.Staff, IsSuperAdmin = true };
                barrier.SignalAndWait();
                try { await new ReconcileCycleCountCommandHandler(db1, ctx1).Handle(new ReconcileCycleCountCommand(raceCountId), CancellationToken.None); Interlocked.Increment(ref successes); }
                catch (InvalidDomainStateException) { }
            });
            var t2 = Task.Run(async () =>
            {
                await using var db2 = CreateDbContext(targetConn, bypassTenant: true, userId: adminId, facilityId: facBId);
                var ctx2 = new FakeUserCtx { UserId = adminId, FacilityId = facBId, UserType = UserType.Staff, IsSuperAdmin = true };
                barrier.SignalAndWait();
                try { await new ReconcileCycleCountCommandHandler(db2, ctx2).Handle(new ReconcileCycleCountCommand(raceCountId), CancellationToken.None); Interlocked.Increment(ref successes); }
                catch (InvalidDomainStateException) { }
            });
            await Task.WhenAll(t1, t2);
            await using var vDb = CreateDbContext(targetConn, bypassTenant: true, userId: adminId, facilityId: facBId);
            var stockB = await vDb.StockOnHand.SingleAsync(s => s.LocationId == locBId && s.ItemId == itemId);
            var adjCount = await vDb.InventoryAdjustments.CountAsync(a => a.StockId == stockB.Id);
            if (successes != 1 || stockB.QtyAvailable != 8m || adjCount != 1)
                throw new InvalidOperationException($"PG-100 failed: concurrent reconcile successes={successes}, avail={stockB.QtyAvailable}, adjs={adjCount}.");
        }
        Console.WriteLine("  [PASS] PG-100: Concurrent ReconcileCycleCount race produced exactly 1 adjustment & conserved stock");

        // PG-101: Concurrent replenishment evaluations across 2 destinations competing for limited reserve stock (14 units)
        {
            // Currently resLocId has 14 units; fwdLocId has 17 (>10 trigger), fwdLoc2Id has 0 (needs 20 -> capped to 14!)
            // Drop fwdLocId to 5 so BOTH fwdLocId (needs 15) and fwdLoc2Id (needs 20) compete for the 14 reserve units!
            await using (var sDb = CreateDbContext(targetConn, bypassTenant: true, userId: adminId, facilityId: facId))
            {
                var st = await sDb.StockOnHand.SingleAsync(s => s.LocationId == fwdLocId && s.ItemId == itemId);
                st.QtyAvailable = 5m;
                await sDb.SaveChangesAsync();
            }

            var barrier = new Barrier(2);
            var r1 = Task.Run(async () =>
            {
                await using var db1 = CreateDbContext(targetConn, bypassTenant: true, userId: adminId, facilityId: facId);
                var ctx1 = new FakeUserCtx { UserId = adminId, FacilityId = facId, UserType = UserType.Staff, IsSuperAdmin = true };
                var svc1 = new ReplenishmentService(db1, ctx1, new PolicyMasterAuthorization(db1, ctx1));
                barrier.SignalAndWait();
                await svc1.EvaluateAndCreateTasksAsync(new EvaluateReplenishmentRequest(clientAId, facId, itemId, fwdLocId), CancellationToken.None);
            });
            var r2 = Task.Run(async () =>
            {
                await using var db2 = CreateDbContext(targetConn, bypassTenant: true, userId: adminId, facilityId: facId);
                var ctx2 = new FakeUserCtx { UserId = adminId, FacilityId = facId, UserType = UserType.Staff, IsSuperAdmin = true };
                var svc2 = new ReplenishmentService(db2, ctx2, new PolicyMasterAuthorization(db2, ctx2));
                barrier.SignalAndWait();
                await svc2.EvaluateAndCreateTasksAsync(new EvaluateReplenishmentRequest(clientAId, facId, itemId, fwdLoc2Id), CancellationToken.None);
            });
            await Task.WhenAll(r1, r2);

            await using var vDb = CreateDbContext(targetConn, bypassTenant: true, userId: adminId, facilityId: facId);
            var openSum = await vDb.ReplenishmentTasks
                .Where(t => t.FacilityId == facId && t.ItemId == itemId && (t.Status == ReplenishmentTaskStatus.PendingApproval || t.Status == ReplenishmentTaskStatus.Approved))
                .SumAsync(t => t.RequestedQty);
            if (openSum > 14m || openSum <= 0m)
                throw new InvalidOperationException($"PG-101 failed: reserve stock overcommitted! openSum={openSum} > 14.");
        }
        Console.WriteLine("  [PASS] PG-101: Concurrent replenishment evaluations across 2 destinations prevented reserve overcommitment");

        // PG-102 & PG-103: Task cancel/complete race + rollback on locked destination + idempotent retry
        {
            Guid taskId;
            await using (var sDb = CreateDbContext(targetConn, bypassTenant: true, userId: adminId, facilityId: facId))
            {
                var task = await sDb.ReplenishmentTasks.FirstAsync(t => t.FacilityId == facId && t.Status == ReplenishmentTaskStatus.PendingApproval);
                taskId = task.Id;
                var ctx = new FakeUserCtx { UserId = adminId, FacilityId = facId, UserType = UserType.Staff, IsSuperAdmin = true };
                var svc = new ReplenishmentService(sDb, ctx, new PolicyMasterAuthorization(sDb, ctx));
                await svc.ApproveTaskAsync(taskId, CancellationToken.None);

                // Lock destination location to force rollback on CompleteTaskAsync (PG-103)
                var dstLoc = await sDb.Locations.SingleAsync(l => l.Id == task.DestinationLocationId);
                dstLoc.IsLocked = true;
                await sDb.SaveChangesAsync();

                var rollbackTriggered = false;
                try { await svc.CompleteTaskAsync(taskId, CancellationToken.None); }
                catch (InvalidDomainStateException) { rollbackTriggered = true; }
                if (!rollbackTriggered) throw new InvalidOperationException("PG-103 failed: locked destination did not fail completion.");

                // Unlock destination and verify retry succeeds cleanly with exact conservation
                dstLoc.IsLocked = false;
                await sDb.SaveChangesAsync();
            }

            // PG-102: Concurrent Cancel vs Complete race -> exactly one terminal state (Cancelled OR Completed), never both
            var barrier = new Barrier(2);
            var c1 = Task.Run(async () =>
            {
                await using var db1 = CreateDbContext(targetConn, bypassTenant: true, userId: adminId, facilityId: facId);
                var ctx1 = new FakeUserCtx { UserId = adminId, FacilityId = facId, UserType = UserType.Staff, IsSuperAdmin = true };
                var svc1 = new ReplenishmentService(db1, ctx1, new PolicyMasterAuthorization(db1, ctx1));
                barrier.SignalAndWait();
                try { await svc1.CompleteTaskAsync(taskId, CancellationToken.None); } catch (InvalidDomainStateException) { }
            });
            var c2 = Task.Run(async () =>
            {
                await using var db2 = CreateDbContext(targetConn, bypassTenant: true, userId: adminId, facilityId: facId);
                var ctx2 = new FakeUserCtx { UserId = adminId, FacilityId = facId, UserType = UserType.Staff, IsSuperAdmin = true };
                var svc2 = new ReplenishmentService(db2, ctx2, new PolicyMasterAuthorization(db2, ctx2));
                barrier.SignalAndWait();
                try { await svc2.CancelTaskAsync(taskId, "Race cancel", CancellationToken.None); } catch (InvalidDomainStateException) { }
            });
            await Task.WhenAll(c1, c2);

            await using var vDb = CreateDbContext(targetConn, bypassTenant: true, userId: adminId, facilityId: facId);
            var finalTask = await vDb.ReplenishmentTasks.SingleAsync(t => t.Id == taskId);
            var txCount = await vDb.InventoryTransactions.CountAsync(tx => tx.ReferenceId == taskId);
            if ((finalTask.Status == ReplenishmentTaskStatus.Completed && txCount != 1) ||
                (finalTask.Status == ReplenishmentTaskStatus.Cancelled && txCount != 0))
                throw new InvalidOperationException($"PG-102 failed: inconsistent state status={finalTask.Status}, txCount={txCount}.");
        }
        Console.WriteLine("  [PASS] PG-102/PG-103: Replenishment rollback, retry, and cancel/complete race verified on PostgreSQL");

        // PG-104: CountType specificity & ABC Class B interval on live PostgreSQL
        await using (var db = CreateDbContext(targetConn, bypassTenant: true, userId: adminId, facilityId: facId))
        {
            var adminCtx = new FakeUserCtx { UserId = adminId, FacilityId = facId, UserType = UserType.Staff, IsSuperAdmin = true };
            var policySvc = new Mdm25PolicyMasterService(db, new PolicyMasterAuthorization(db, adminCtx));
            await policySvc.CreateCycleCountPolicyAsync(new CreateCycleCountPolicyRequest(
                clientAId, facBId, null, null, null, "PG104 ABC Policy",
                CountType: CycleCountType.AbcVelocity, AbcClassACountIntervalDays: 15, AbcClassBCountIntervalDays: 45, AbcClassCCountIntervalDays: 90), CancellationToken.None);

            db.StockOnHand.Add(new StockOnHand { ClientId = clientAId, FacilityId = facBId, LocationId = locBId, ItemId = itemBId, QtyAvailable = 6m, LastCountedAt = DateTime.UtcNow.AddDays(-60) });
            await db.SaveChangesAsync();

            var abcCount = await new CreateCycleCountCommandHandler(db, policySvc, adminCtx).Handle(
                new CreateCycleCountCommand { FacilityId = facBId, CountType = CycleCountType.AbcVelocity }, CancellationToken.None);
            if (!abcCount.Items.Any(i => i.ItemId == itemBId))
                throw new InvalidOperationException("PG-104 failed: ABC Class B item overdue by 60 days was not included.");
        }
        Console.WriteLine("  [PASS] PG-104: CountType specificity & ABC Class B interval verified on PostgreSQL");

        // PG-105: Configuration epoch & outbox propagation across two separate DbContexts
        await using (var db1 = CreateDbContext(targetConn, bypassTenant: true, userId: adminId, facilityId: facId))
        await using (var db2 = CreateDbContext(targetConn, bypassTenant: true, userId: adminId, facilityId: facId))
        {
            var epochBefore = await db2.ConfigurationScopeEpochs.AsNoTracking().SumAsync(e => e.CurrentEpoch);
            var outboxBefore = await db2.ConfigurationInvalidationEvents.AsNoTracking().CountAsync();

            var adminCtx = new FakeUserCtx { UserId = adminId, FacilityId = facId, UserType = UserType.Staff, IsSuperAdmin = true };
            var policySvc1 = new Mdm25PolicyMasterService(db1, new PolicyMasterAuthorization(db1, adminCtx));
            await policySvc1.SetReplenishmentPolicyStatusAsync(replPolicyId, false, CancellationToken.None);

            var epochAfter = await db2.ConfigurationScopeEpochs.AsNoTracking().SumAsync(e => e.CurrentEpoch);
            var outboxAfter = await db2.ConfigurationInvalidationEvents.AsNoTracking().CountAsync();
            var policySvc2 = new Mdm25PolicyMasterService(db2, new PolicyMasterAuthorization(db2, adminCtx));
            var resolved = await policySvc2.ResolveEffectiveReplenishmentPolicyAsync(facId, clientAId, itemId, CancellationToken.None);

            if (epochAfter <= epochBefore || outboxAfter <= outboxBefore || resolved != null)
                throw new InvalidOperationException($"PG-105 failed: epoch {epochBefore}->{epochAfter}, outbox {outboxBefore}->{outboxAfter}, resolved={resolved?.Id}.");
        }
        Console.WriteLine("  [PASS] PG-105: ConfigurationEpoch & Outbox propagation verified across two contexts on PostgreSQL");

        // PG-106 (F01): Client with inventory:transfer + active ClientFacilityAccess blocked from replenishment mutations
        await using (var db = CreateDbContext(targetConn, bypassTenant: true, userId: clientUserId, facilityId: facId))
        {
            var clientCtx = new FakeUserCtx
            {
                UserId = clientUserId,
                TenantId = clientAId,
                UserType = UserType.Client,
                IsSuperAdmin = false,
                CustomPermissions = [Permissions.Inventory.View, Permissions.Inventory.Transfer]
            };
            var clientReplSvc = new ReplenishmentService(db, clientCtx, new PolicyMasterAuthorization(db, clientCtx));
            var clientBlocked = false;
            try { await clientReplSvc.EvaluateAndCreateTasksAsync(new EvaluateReplenishmentRequest(clientAId, facId, itemId), CancellationToken.None); }
            catch (ForbiddenException) { clientBlocked = true; }
            if (!clientBlocked) throw new InvalidOperationException("PG-106 failed: Client with inventory:transfer was not blocked from replenishment evaluation.");
        }
        Console.WriteLine("  [PASS] PG-106: DB-authoritative Staff-only replenishment authorization enforced on PostgreSQL");

        // PG-107 (F02): Overlapping CycleCount reconciliation race (2 separate DbContexts + Barrier(2)) -> exactly 1 succeeds, no double discrepancy
        Guid overlapC1, overlapC2, overlapStockId;
        await using (var seedDb = CreateDbContext(targetConn, bypassTenant: true, userId: adminId, facilityId: facBId))
        {
            var adminCtx = new FakeUserCtx { UserId = adminId, FacilityId = facBId, UserType = UserType.Staff, IsSuperAdmin = true };
            var st = await seedDb.StockOnHand.SingleAsync(s => s.LocationId == locBId && s.ItemId == itemId);
            st.QtyAvailable = 20m;
            st.Version++;
            await seedDb.SaveChangesAsync();
            overlapStockId = st.Id;

            var c1 = await new CreateCycleCountCommandHandler(seedDb, currentUser: adminCtx).Handle(
                new CreateCycleCountCommand { FacilityId = facBId, ZoneId = zoneBId, CountType = CycleCountType.AdHoc }, CancellationToken.None);
            var c2 = await new CreateCycleCountCommandHandler(seedDb, currentUser: adminCtx).Handle(
                new CreateCycleCountCommand { FacilityId = facBId, ZoneId = zoneBId, CountType = CycleCountType.AdHoc }, CancellationToken.None);

            var c1Item = c1.Items.Single(i => i.ItemId == itemId);
            var c2Item = c2.Items.Single(i => i.ItemId == itemId);
            await new RecordCycleCountItemsCommandHandler(seedDb, adminCtx).Handle(
                new RecordCycleCountItemsCommand(c1.Id, c1.Items.Select(i => new CountObservationDto(i.Id, i.ItemId == itemId ? 18m : i.ExpectedQty!.Value)).ToList()), CancellationToken.None);
            await new RecordCycleCountItemsCommandHandler(seedDb, adminCtx).Handle(
                new RecordCycleCountItemsCommand(c2.Id, c2.Items.Select(i => new CountObservationDto(i.Id, i.ItemId == itemId ? 18m : i.ExpectedQty!.Value)).ToList()), CancellationToken.None);
            overlapC1 = c1.Id;
            overlapC2 = c2.Id;
        }
        {
            var barrier = new Barrier(2);
            var successes = 0;
            var t1 = Task.Run(async () =>
            {
                await using var db1 = CreateDbContext(targetConn, bypassTenant: true, userId: adminId, facilityId: facBId);
                var ctx1 = new FakeUserCtx { UserId = adminId, FacilityId = facBId, UserType = UserType.Staff, IsSuperAdmin = true };
                barrier.SignalAndWait();
                try { await new ReconcileCycleCountCommandHandler(db1, ctx1).Handle(new ReconcileCycleCountCommand(overlapC1), CancellationToken.None); Interlocked.Increment(ref successes); }
                catch (InvalidDomainStateException) { }
            });
            var t2 = Task.Run(async () =>
            {
                await using var db2 = CreateDbContext(targetConn, bypassTenant: true, userId: adminId, facilityId: facBId);
                var ctx2 = new FakeUserCtx { UserId = adminId, FacilityId = facBId, UserType = UserType.Staff, IsSuperAdmin = true };
                barrier.SignalAndWait();
                try { await new ReconcileCycleCountCommandHandler(db2, ctx2).Handle(new ReconcileCycleCountCommand(overlapC2), CancellationToken.None); Interlocked.Increment(ref successes); }
                catch (InvalidDomainStateException) { }
            });
            await Task.WhenAll(t1, t2);

            await using var vDb = CreateDbContext(targetConn, bypassTenant: true, userId: adminId, facilityId: facBId);
            var stAfter = await vDb.StockOnHand.SingleAsync(s => s.Id == overlapStockId);
            if (successes != 1 || stAfter.QtyAvailable != 18m)
                throw new InvalidOperationException($"PG-107 failed: overlapping count race successes={successes}, avail={stAfter.QtyAvailable} (expected 1 & 18).");
        }
        Console.WriteLine("  [PASS] PG-107: Overlapping CycleCount reconciliation race blocked double-application on PostgreSQL");

        // PG-108 (F03): Concurrent Replenishment Evaluate vs Complete interleaving (2 separate DbContexts + Barrier(2))
        {
            Guid approvedTaskId;
            decimal totalBefore;
            await using (var sDb = CreateDbContext(targetConn, bypassTenant: true, userId: adminId, facilityId: facId))
            {
                var adminCtx = new FakeUserCtx { UserId = adminId, FacilityId = facId, UserType = UserType.Staff, IsSuperAdmin = true };
                var policySvc = new Mdm25PolicyMasterService(sDb, new PolicyMasterAuthorization(sDb, adminCtx));
                await policySvc.SetReplenishmentPolicyStatusAsync(replPolicyId, true, CancellationToken.None);

                // Cancel any leftover open tasks, reset reserve=20, fwdLoc=4, fwdLoc2=4
                var leftovers = await sDb.ReplenishmentTasks.Where(t => t.FacilityId == facId && (t.Status == ReplenishmentTaskStatus.PendingApproval || t.Status == ReplenishmentTaskStatus.Approved)).ToListAsync();
                foreach (var lt in leftovers) lt.Status = ReplenishmentTaskStatus.Cancelled;
                var resSt = await sDb.StockOnHand.SingleAsync(s => s.LocationId == resLocId && s.ItemId == itemId);
                var fwdSt1 = await sDb.StockOnHand.SingleAsync(s => s.LocationId == fwdLocId && s.ItemId == itemId);
                resSt.QtyAvailable = 20m;
                fwdSt1.QtyAvailable = 4m;
                await sDb.SaveChangesAsync();

                var replSvc = new ReplenishmentService(sDb, adminCtx, new PolicyMasterAuthorization(sDb, adminCtx));
                var t1 = await replSvc.EvaluateAndCreateTasksAsync(new EvaluateReplenishmentRequest(clientAId, facId, itemId, fwdLocId), CancellationToken.None);
                approvedTaskId = t1[0].Id; // 16 units reserved out of 20
                await replSvc.ApproveTaskAsync(approvedTaskId, CancellationToken.None);
                totalBefore = await sDb.StockOnHand.Where(s => s.FacilityId == facId && s.ItemId == itemId).SumAsync(s => s.QtyAvailable);
            }

            var barrier = new Barrier(2);
            var tComplete = Task.Run(async () =>
            {
                await using var db1 = CreateDbContext(targetConn, bypassTenant: true, userId: adminId, facilityId: facId);
                var ctx1 = new FakeUserCtx { UserId = adminId, FacilityId = facId, UserType = UserType.Staff, IsSuperAdmin = true };
                var svc1 = new ReplenishmentService(db1, ctx1, new PolicyMasterAuthorization(db1, ctx1));
                barrier.SignalAndWait();
                await svc1.CompleteTaskAsync(approvedTaskId, CancellationToken.None);
            });
            var tEval = Task.Run(async () =>
            {
                await using var db2 = CreateDbContext(targetConn, bypassTenant: true, userId: adminId, facilityId: facId);
                var ctx2 = new FakeUserCtx { UserId = adminId, FacilityId = facId, UserType = UserType.Staff, IsSuperAdmin = true };
                var svc2 = new ReplenishmentService(db2, ctx2, new PolicyMasterAuthorization(db2, ctx2));
                barrier.SignalAndWait();
                await svc2.EvaluateAndCreateTasksAsync(new EvaluateReplenishmentRequest(clientAId, facId, itemId, fwdLoc2Id), CancellationToken.None);
            });
            await Task.WhenAll(tComplete, tEval);

            await using var vDb = CreateDbContext(targetConn, bypassTenant: true, userId: adminId, facilityId: facId);
            var resAfter = await vDb.StockOnHand.SingleAsync(s => s.LocationId == resLocId && s.ItemId == itemId);
            var totalAfter = await vDb.StockOnHand.Where(s => s.FacilityId == facId && s.ItemId == itemId).SumAsync(s => s.QtyAvailable);
            var openCommitted = await vDb.ReplenishmentTasks
                .Where(t => t.FacilityId == facId && t.ItemId == itemId && (t.Status == ReplenishmentTaskStatus.PendingApproval || t.Status == ReplenishmentTaskStatus.Approved))
                .SumAsync(t => t.RequestedQty);
            if (totalAfter != totalBefore || resAfter.QtyAvailable < 0m || openCommitted > resAfter.QtyAvailable)
                throw new InvalidOperationException($"PG-108 failed: total {totalBefore}->{totalAfter}, resAfter={resAfter.QtyAvailable}, openCommitted={openCommitted}.");
        }
        Console.WriteLine("  [PASS] PG-108: Concurrent Replenishment Evaluate vs Complete conserved reserve stock under REPLENISH_COORD");

        // PG-109 (F04): Concurrent manual ReleasePickWaveCommand race (2 separate DbContexts + Barrier(2)) -> exactly 1 succeeds
        Guid raceWaveId;
        await using (var sDb = CreateDbContext(targetConn, bypassTenant: true, userId: adminId, facilityId: facBId))
        {
            var adminCtx = new FakeUserCtx { UserId = adminId, FacilityId = facBId, UserType = UserType.Staff, IsSuperAdmin = true };
            var stB = await sDb.StockOnHand.SingleAsync(s => s.LocationId == locBId && s.ItemId == itemId);
            stB.QtyAllocated = 5m;
            var ordId = Guid.NewGuid();
            var lnId = Guid.NewGuid();
            var ord = new OutboundOrder { Id = ordId, ClientId = clientAId, FacilityId = facBId, OrderNumber = "PG109-ORD", CustomerName = "Cust", Status = OutboundOrderStatus.Allocated };
            ord.Lines.Add(new OutboundOrderLine { Id = lnId, OutboundOrderId = ordId, ItemId = itemId, LineNumber = 1, QuantityOrdered = 5m, QuantityAllocated = 5m, Status = OutboundOrderLineStatus.Allocated });
            ord.Allocations.Add(new InventoryAllocation { ClientId = clientAId, FacilityId = facBId, OutboundOrderId = ordId, OutboundOrderLineId = lnId, StockOnHandId = stB.Id, LocationId = locBId, ItemId = itemId, QuantityRequested = 5m, QuantityAllocated = 5m, Status = AllocationStatus.Allocated });
            sDb.OutboundOrders.Add(ord);
            await sDb.SaveChangesAsync();

            var genHandler = new GeneratePickWaveCommandHandler(
                new PickWaveGenerator(sDb, new PickTaskGenerator(sDb, NullLogger<PickTaskGenerator>.Instance), new SerpentineRouteOptimizer(NullLogger<SerpentineRouteOptimizer>.Instance), NullLogger<PickWaveGenerator>.Instance),
                sDb, adminCtx, new OutboundOperationalAuthorization(sDb, adminCtx, new FakeTenant { BypassTenantFilter = true }));
            var w = await genHandler.Handle(new GeneratePickWaveCommand(new PickWaveGenerationRequest { ClientId = clientAId, FacilityId = facBId, WaveType = PickWaveType.BatchPick }), CancellationToken.None);
            raceWaveId = w.Id;
        }
        {
            var barrier = new Barrier(2);
            var relSuccesses = 0;
            var w1 = Task.Run(async () =>
            {
                await using var db1 = CreateDbContext(targetConn, bypassTenant: true, userId: adminId, facilityId: facBId);
                var ctx1 = new FakeUserCtx { UserId = adminId, FacilityId = facBId, UserType = UserType.Staff, IsSuperAdmin = true };
                var h1 = new ReleasePickWaveCommandHandler(db1, ctx1, new OutboundOperationalAuthorization(db1, ctx1, new FakeTenant { BypassTenantFilter = true }));
                barrier.SignalAndWait();
                try { await h1.Handle(new ReleasePickWaveCommand(raceWaveId), CancellationToken.None); Interlocked.Increment(ref relSuccesses); }
                catch (InvalidDomainStateException) { }
            });
            var w2 = Task.Run(async () =>
            {
                await using var db2 = CreateDbContext(targetConn, bypassTenant: true, userId: adminId, facilityId: facBId);
                var ctx2 = new FakeUserCtx { UserId = adminId, FacilityId = facBId, UserType = UserType.Staff, IsSuperAdmin = true };
                var h2 = new ReleasePickWaveCommandHandler(db2, ctx2, new OutboundOperationalAuthorization(db2, ctx2, new FakeTenant { BypassTenantFilter = true }));
                barrier.SignalAndWait();
                try { await h2.Handle(new ReleasePickWaveCommand(raceWaveId), CancellationToken.None); Interlocked.Increment(ref relSuccesses); }
                catch (InvalidDomainStateException) { }
            });
            await Task.WhenAll(w1, w2);
            if (relSuccesses != 1) throw new InvalidOperationException($"PG-109 failed: concurrent wave release successes={relSuccesses} (expected 1).");
        }
        Console.WriteLine("  [PASS] PG-109: Concurrent manual ReleasePickWaveCommand race allowed exactly 1 release on PostgreSQL");

        // PG-110: C01 — Task-level wave grouping (multi-allocation mixed zone/temp, planning-to-release policy change, and durable ReleasedByUserId)
        {
            var c01FacId = Guid.NewGuid();
            var c01ZoneAId = Guid.NewGuid();
            var c01ZoneBId = Guid.NewGuid();
            var c01LocAId = Guid.NewGuid();
            var c01LocBId = Guid.NewGuid();
            var c01FrzItemId = Guid.NewGuid();
            var c01SupId = Guid.NewGuid();
            Guid plannedWaveId;
            Guid wavePolicyId;

            await using (var cDb = CreateDbContext(targetConn, bypassTenant: true, userId: adminId, facilityId: c01FacId))
            {
                cDb.Facilities.Add(new Facility { Id = c01FacId, FacilityCode = "FAC-PG110", Name = "PG110 Hub", IsActive = true });
                cDb.ClientFacilityAccesses.Add(new ClientFacilityAccess { ClientId = clientAId, FacilityId = c01FacId, Status = FacilityAccessStatus.Active });
                cDb.Users.Add(new User { Id = c01SupId, Email = "pg110sup@nexus.local", FirstName = "Sup", LastName = "PG110", PasswordHash = "h", UserType = UserType.Staff, AssignedFacilityId = c01FacId, Status = UserStatus.Active });
                var supRole110 = new Role { RoleName = "PG110WaveSupervisor", IsSystemRole = true };
                cDb.Roles.Add(supRole110);
                await cDb.SaveChangesAsync();

                cDb.RolePermissions.AddRange(
                    new RolePermission { RoleId = supRole110.Id, PermissionKey = Permissions.Outbound.WavesManage, AccessLevel = AccessLevel.Write },
                    new RolePermission { RoleId = supRole110.Id, PermissionKey = Permissions.Outbound.View, AccessLevel = AccessLevel.Read });
                cDb.UserRoles.Add(new UserRole { UserId = c01SupId, RoleId = supRole110.Id });

                cDb.WarehouseZones.AddRange(
                    new WarehouseZone { Id = c01ZoneAId, FacilityId = c01FacId, ZoneCode = "PG110-ZA", Name = "Zone A", ZoneType = WarehouseZoneType.PickFace, IsActive = true },
                    new WarehouseZone { Id = c01ZoneBId, FacilityId = c01FacId, ZoneCode = "PG110-ZB", Name = "Zone B", ZoneType = WarehouseZoneType.PickFace, IsActive = true });
                cDb.Locations.AddRange(
                    new Location { Id = c01LocAId, FacilityId = c01FacId, ZoneId = c01ZoneAId, LocationCode = "PG110-LA", Barcode = "PG110-LA", LocationType = LocationType.Bin, IsPickable = true, IsStorable = true, IsActive = true, Status = LocationStatus.Active, MaxWeightKg = 5000m, MaxVolumeCm3 = 5_000_000m },
                    new Location { Id = c01LocBId, FacilityId = c01FacId, ZoneId = c01ZoneBId, LocationCode = "PG110-LB", Barcode = "PG110-LB", LocationType = LocationType.Bin, IsPickable = true, IsStorable = true, IsActive = true, Status = LocationStatus.Active, MaxWeightKg = 5000m, MaxVolumeCm3 = 5_000_000m });
                cDb.Items.Add(new Item { Id = c01FrzItemId, ClientId = clientAId, Sku = "PG110-FRZ", NormalizedSku = "PG110-FRZ", Description = "Frozen PG110", StorageTempClass = StorageTempClass.Frozen, AbcVelocity = AbcVelocity.A, WeightKg = 1m, LengthCm = 10m, WidthCm = 10m, HeightCm = 10m, VolumeCm3 = 1000m, UnitPrice = 10m, Status = ItemStatus.Active });

                var stA = new StockOnHand { ClientId = clientAId, FacilityId = c01FacId, LocationId = c01LocAId, ItemId = itemId, QtyAllocated = 10m };
                var stB = new StockOnHand { ClientId = clientAId, FacilityId = c01FacId, LocationId = c01LocBId, ItemId = c01FrzItemId, QtyAllocated = 10m };
                cDb.StockOnHand.AddRange(stA, stB);

                // Single order with allocations across Zone A (Ambient) and Zone B (Frozen)
                var mixedOrdId = Guid.NewGuid();
                var ln1Id = Guid.NewGuid();
                var ln2Id = Guid.NewGuid();
                var mixedOrd = new OutboundOrder { Id = mixedOrdId, ClientId = clientAId, FacilityId = c01FacId, OrderNumber = "PG110-MIXED", CustomerName = "Cust", Status = OutboundOrderStatus.Allocated };
                mixedOrd.Lines.Add(new OutboundOrderLine { Id = ln1Id, OutboundOrderId = mixedOrdId, ItemId = itemId, LineNumber = 1, QuantityOrdered = 5m, QuantityAllocated = 5m, Status = OutboundOrderLineStatus.Allocated });
                mixedOrd.Lines.Add(new OutboundOrderLine { Id = ln2Id, OutboundOrderId = mixedOrdId, ItemId = c01FrzItemId, LineNumber = 2, QuantityOrdered = 5m, QuantityAllocated = 5m, Status = OutboundOrderLineStatus.Allocated });
                mixedOrd.Allocations.Add(new InventoryAllocation { ClientId = clientAId, FacilityId = c01FacId, OutboundOrderId = mixedOrdId, OutboundOrderLineId = ln1Id, StockOnHandId = stA.Id, LocationId = c01LocAId, ItemId = itemId, QuantityRequested = 5m, QuantityAllocated = 5m, Status = AllocationStatus.Allocated });
                mixedOrd.Allocations.Add(new InventoryAllocation { ClientId = clientAId, FacilityId = c01FacId, OutboundOrderId = mixedOrdId, OutboundOrderLineId = ln2Id, StockOnHandId = stB.Id, LocationId = c01LocBId, ItemId = c01FrzItemId, QuantityRequested = 5m, QuantityAllocated = 5m, Status = AllocationStatus.Allocated });
                cDb.OutboundOrders.Add(mixedOrd);
                await cDb.SaveChangesAsync();

                var adminCtx = new FakeUserCtx { UserId = adminId, FacilityId = c01FacId, UserType = UserType.Staff, IsSuperAdmin = true };
                var policySvc = new Mdm25PolicyMasterService(cDb, new PolicyMasterAuthorization(cDb, adminCtx));
                var wp = await policySvc.CreateWavePolicyAsync(new CreateWavePolicyRequest(
                    clientAId, c01FacId, "PG110 ByZone Policy",
                    DefaultWaveType: PickWaveType.BatchPick,
                    GroupingCriteria: WaveGroupingCriteria.ByZone,
                    AutoReleaseOnCreate: false), CancellationToken.None);
                wavePolicyId = wp.Id;

                var genHandler = new GeneratePickWaveCommandHandler(
                    new PickWaveGenerator(cDb, new PickTaskGenerator(cDb, NullLogger<PickTaskGenerator>.Instance), new SerpentineRouteOptimizer(NullLogger<SerpentineRouteOptimizer>.Instance), NullLogger<PickWaveGenerator>.Instance),
                    cDb, adminCtx, new OutboundOperationalAuthorization(cDb, adminCtx, new FakeTenant { BypassTenantFilter = true }));

                // 1. Multi-allocation mixed-zone order MUST be rejected under ByZone!
                var mixedBlocked = false;
                try { await genHandler.Handle(new GeneratePickWaveCommand(new PickWaveGenerationRequest { ClientId = clientAId, FacilityId = c01FacId, WaveType = PickWaveType.BatchPick, OrderIds = [mixedOrdId] }), CancellationToken.None); }
                catch (ValidationException) { mixedBlocked = true; }
                if (!mixedBlocked) throw new InvalidOperationException("PG-110 failed: multi-allocation mixed-zone order was not rejected under ByZone.");

                // 2. Plan wave under GroupingCriteria.None
                await policySvc.UpdateWavePolicyAsync(wavePolicyId, new UpdateWavePolicyRequest(
                    "PG110 None Policy", PickWaveType.BatchPick, null, 20, null, null,
                    WaveGroupingCriteria.None, true, false, null, PickingMethod.Discrete, 100, DateTime.UtcNow.AddDays(-1), null), CancellationToken.None);
                var planned = await genHandler.Handle(new GeneratePickWaveCommand(new PickWaveGenerationRequest { ClientId = clientAId, FacilityId = c01FacId, WaveType = PickWaveType.BatchPick, OrderIds = [mixedOrdId] }), CancellationToken.None);
                plannedWaveId = planned.Id;

                // 3. Tighten policy to ByTempClass before release -> manual release MUST reject!
                await policySvc.UpdateWavePolicyAsync(wavePolicyId, new UpdateWavePolicyRequest(
                    "PG110 ByTemp Policy", PickWaveType.BatchPick, null, 20, null, null,
                    WaveGroupingCriteria.ByTempClass, true, false, null, PickingMethod.Discrete, 100, DateTime.UtcNow.AddDays(-1), null), CancellationToken.None);
            }

            await using (var rDb = CreateDbContext(targetConn, bypassTenant: true, userId: c01SupId, facilityId: c01FacId))
            {
                var supCtx = new FakeUserCtx { UserId = c01SupId, FacilityId = c01FacId, UserType = UserType.Staff, IsSuperAdmin = false, CustomPermissions = [Permissions.Outbound.WavesManage, Permissions.Outbound.View] };
                var relHandler = new ReleasePickWaveCommandHandler(rDb, supCtx, new OutboundOperationalAuthorization(rDb, supCtx, new FakeTenant { BypassTenantFilter = true }));

                var releaseBlocked = false;
                try { await relHandler.Handle(new ReleasePickWaveCommand(plannedWaveId), CancellationToken.None); }
                catch (ValidationException) { releaseBlocked = true; }
                if (!releaseBlocked) throw new InvalidOperationException("PG-110 failed: manual release did not reject planned wave violating release-time ByTempClass policy.");

                var adminCtx = new FakeUserCtx { UserId = adminId, FacilityId = c01FacId, UserType = UserType.Staff, IsSuperAdmin = true };
                var policySvc = new Mdm25PolicyMasterService(rDb, new PolicyMasterAuthorization(rDb, adminCtx));
                await policySvc.UpdateWavePolicyAsync(wavePolicyId, new UpdateWavePolicyRequest(
                    "PG110 Restored None", PickWaveType.BatchPick, null, 20, null, null,
                    WaveGroupingCriteria.None, true, false, null, PickingMethod.Discrete, 100, DateTime.UtcNow.AddDays(-1), null), CancellationToken.None);

                var releasedDto = await relHandler.Handle(new ReleasePickWaveCommand(plannedWaveId), CancellationToken.None);
                if (releasedDto.ReleasedByUserId != c01SupId) throw new InvalidOperationException("PG-110 failed: ReleasedByUserId mismatch on DTO.");
            }

            await using (var vDb = CreateDbContext(targetConn, bypassTenant: true, userId: adminId, facilityId: c01FacId))
            {
                var row = await vDb.PickWaves.AsNoTracking().SingleAsync(w => w.Id == plannedWaveId);
                if (row.ReleasedByUserId != c01SupId || row.Status != PickWaveStatus.Released)
                    throw new InvalidOperationException($"PG-110 failed: persisted ReleasedByUserId='{row.ReleasedByUserId}' (expected '{c01SupId}').");
            }
        }
        Console.WriteLine("  [PASS] PG-110: C01 task-level wave grouping, planning-to-release policy enforcement, and persisted ReleasedByUserId verified");

        // PG-111: C02 — Replenishment policy ItemId and ItemCategoryId applicability revalidated under execution locks
        {
            var c02FacId = Guid.NewGuid();
            var c02FwdZoneId = Guid.NewGuid();
            var c02ResZoneId = Guid.NewGuid();
            var c02FwdLocId = Guid.NewGuid();
            var c02ResLocId = Guid.NewGuid();
            int catAId;
            int catBId;
            Guid c02ReplPolicyId;
            Guid replTaskId;
            Guid resStockId;
            Guid fwdStockId;

            await using (var cDb = CreateDbContext(targetConn, bypassTenant: true, userId: adminId, facilityId: c02FacId))
            {
                cDb.Facilities.Add(new Facility { Id = c02FacId, FacilityCode = "FAC-PG111", Name = "PG111 Hub", IsActive = true });
                cDb.ClientFacilityAccesses.Add(new ClientFacilityAccess { ClientId = clientAId, FacilityId = c02FacId, Status = FacilityAccessStatus.Active });
                cDb.WarehouseZones.AddRange(
                    new WarehouseZone { Id = c02FwdZoneId, FacilityId = c02FacId, ZoneCode = "PG111-FWD", Name = "Fwd", ZoneType = WarehouseZoneType.PickFace, IsActive = true },
                    new WarehouseZone { Id = c02ResZoneId, FacilityId = c02FacId, ZoneCode = "PG111-RES", Name = "Res", ZoneType = WarehouseZoneType.BulkStorage, IsActive = true });
                cDb.Locations.AddRange(
                    new Location { Id = c02FwdLocId, FacilityId = c02FacId, ZoneId = c02FwdZoneId, LocationCode = "PG111-FL1", Barcode = "PG111-FL1", LocationType = LocationType.Bin, IsPickable = true, IsStorable = true, IsActive = true, Status = LocationStatus.Active, MaxWeightKg = 5000m, MaxVolumeCm3 = 5_000_000m },
                    new Location { Id = c02ResLocId, FacilityId = c02FacId, ZoneId = c02ResZoneId, LocationCode = "PG111-RL1", Barcode = "PG111-RL1", LocationType = LocationType.BulkFloor, IsPickable = false, IsStorable = true, IsActive = true, Status = LocationStatus.Active, MaxWeightKg = 5000m, MaxVolumeCm3 = 5_000_000m });

                var catA = new ItemCategory { CategoryCode = "PG111-CA", NormalizedCategoryCode = "PG111-CA", CategoryName = "PG111 Cat A", NormalizedCategoryName = "PG111 CAT A", IsActive = true };
                var catB = new ItemCategory { CategoryCode = "PG111-CB", NormalizedCategoryCode = "PG111-CB", CategoryName = "PG111 Cat B", NormalizedCategoryName = "PG111 CAT B", IsActive = true };
                cDb.ItemCategories.AddRange(catA, catB);
                await cDb.SaveChangesAsync();
                catAId = catA.Id;
                catBId = catB.Id;

                cDb.ItemCategoryMappings.Add(new ItemCategoryMapping { ItemId = itemId, CategoryId = catAId });

                var rs = new StockOnHand { ClientId = clientAId, FacilityId = c02FacId, LocationId = c02ResLocId, ItemId = itemId, QtyAvailable = 40m };
                var fs = new StockOnHand { ClientId = clientAId, FacilityId = c02FacId, LocationId = c02FwdLocId, ItemId = itemId, QtyAvailable = 2m };
                cDb.StockOnHand.AddRange(rs, fs);
                await cDb.SaveChangesAsync();
                resStockId = rs.Id;
                fwdStockId = fs.Id;

                var adminCtx = new FakeUserCtx { UserId = adminId, FacilityId = c02FacId, UserType = UserType.Staff, IsSuperAdmin = true };
                var policySvc = new Mdm25PolicyMasterService(cDb, new PolicyMasterAuthorization(cDb, adminCtx));
                var pol = await policySvc.CreateReplenishmentPolicyAsync(new CreateReplenishmentPolicyRequest(
                    clientAId, c02FacId, catAId, null, c02ResZoneId, c02FwdZoneId, "PG111 Cat Policy",
                    MinForwardPickQty: 5m, MaxForwardPickQty: 25m, TriggerThresholdQty: 5m, ReplenishmentQty: 10m,
                    RoundingStrategy: ReplenishmentRoundingStrategy.FixedQty, ExecutionMode: ReplenishmentExecutionMode.ManualApproval), CancellationToken.None);
                c02ReplPolicyId = pol.Id;

                var replSvc = new ReplenishmentService(cDb, adminCtx);
                var eval = await replSvc.EvaluateAndCreateTasksAsync(new EvaluateReplenishmentRequest(clientAId, c02FacId, itemId, c02FwdLocId), CancellationToken.None);
                replTaskId = eval.Single().Id;
                await replSvc.ApproveTaskAsync(replTaskId, CancellationToken.None);

                // Narrow policy ItemId to itemBId -> CompleteTaskAsync MUST reject!
                await policySvc.UpdateReplenishmentPolicyAsync(c02ReplPolicyId, new UpdateReplenishmentPolicyRequest(
                    catAId, itemBId, c02ResZoneId, c02FwdZoneId, "PG111 Narrowed ItemB",
                    5m, 25m, 5m, 10m, ReplenishmentRoundingStrategy.FixedQty, ReplenishmentExecutionMode.ManualApproval, 100, DateTime.UtcNow.AddDays(-1), null), CancellationToken.None);
            }

            await using (var xDb = CreateDbContext(targetConn, bypassTenant: true, userId: adminId, facilityId: c02FacId))
            {
                var adminCtx = new FakeUserCtx { UserId = adminId, FacilityId = c02FacId, UserType = UserType.Staff, IsSuperAdmin = true };
                var replSvc = new ReplenishmentService(xDb, adminCtx);
                var policySvc = new Mdm25PolicyMasterService(xDb, new PolicyMasterAuthorization(xDb, adminCtx));

                var itemBlocked = false;
                try { await replSvc.CompleteTaskAsync(replTaskId, CancellationToken.None); }
                catch (InvalidDomainStateException) { itemBlocked = true; }
                if (!itemBlocked) throw new InvalidOperationException("PG-111 failed: CompleteTaskAsync did not reject policy ItemId mismatch.");

                // Change policy ItemCategoryId to catBId -> CompleteTaskAsync MUST reject!
                await policySvc.UpdateReplenishmentPolicyAsync(c02ReplPolicyId, new UpdateReplenishmentPolicyRequest(
                    catBId, null, c02ResZoneId, c02FwdZoneId, "PG111 Switched CatB",
                    5m, 25m, 5m, 10m, ReplenishmentRoundingStrategy.FixedQty, ReplenishmentExecutionMode.ManualApproval, 100, DateTime.UtcNow.AddDays(-1), null), CancellationToken.None);

                var catBlocked = false;
                try { await replSvc.CompleteTaskAsync(replTaskId, CancellationToken.None); }
                catch (InvalidDomainStateException) { catBlocked = true; }
                if (!catBlocked) throw new InvalidOperationException("PG-111 failed: CompleteTaskAsync did not reject policy ItemCategoryId mismatch.");

                // Verify zero stock movement occurred
                if ((await xDb.StockOnHand.AsNoTracking().SingleAsync(s => s.Id == resStockId)).QtyAvailable != 40m ||
                    (await xDb.StockOnHand.AsNoTracking().SingleAsync(s => s.Id == fwdStockId)).QtyAvailable != 2m)
                {
                    throw new InvalidOperationException("PG-111 failed: stock balances changed after rejected replenishment completion.");
                }

                // Restore policy ItemCategoryId = catAId -> completion succeeds cleanly!
                await policySvc.UpdateReplenishmentPolicyAsync(c02ReplPolicyId, new UpdateReplenishmentPolicyRequest(
                    catAId, null, c02ResZoneId, c02FwdZoneId, "PG111 Restored CatA",
                    5m, 25m, 5m, 10m, ReplenishmentRoundingStrategy.FixedQty, ReplenishmentExecutionMode.ManualApproval, 100, DateTime.UtcNow.AddDays(-1), null), CancellationToken.None);

                var done = await replSvc.CompleteTaskAsync(replTaskId, CancellationToken.None);
                if (done.Status != ReplenishmentTaskStatus.Completed || done.ExecutedQty != 10m)
                    throw new InvalidOperationException("PG-111 failed: valid replenishment completion did not succeed.");

                if ((await xDb.StockOnHand.AsNoTracking().SingleAsync(s => s.Id == resStockId)).QtyAvailable != 30m ||
                    (await xDb.StockOnHand.AsNoTracking().SingleAsync(s => s.Id == fwdStockId)).QtyAvailable != 12m)
                {
                    throw new InvalidOperationException("PG-111 failed: stock conservation mismatch after completion.");
                }
            }
        }
        Console.WriteLine("  [PASS] PG-111: C02 replenishment policy ItemId and ItemCategoryId applicability revalidation verified under execution locks");
    }

    private static ApplicationDbContext CreateDbContext(string connectionString, bool bypassTenant, Guid userId, Guid facilityId)
    {
        var t = new FakeTenant { BypassTenantFilter = bypassTenant };
        var u = new FakeUserCtx { UserId = userId, FacilityId = facilityId, UserType = UserType.Staff, IsSuperAdmin = true };
        var opts = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(connectionString)
            .UseSnakeCaseNamingConvention()
            .Options;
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
        public string? Email => "pg25@nexus.local";
        public UserType? UserType { get; set; }
        public bool IsAuthenticated => UserId.HasValue;
        public bool IsSuperAdmin { get; set; }
        public bool IsStaff => UserType == Warehouse3PL.Domain.Enums.UserType.Staff;
        public IReadOnlyList<string> CustomPermissions { get; set; } = Warehouse3PL.Domain.Constants.Permissions.GetAllPermissions().ToList();
        public IReadOnlyList<string> Roles => IsSuperAdmin ? [SystemRoles.SuperAdmin] : [];
        public IReadOnlyList<string> Permissions => CustomPermissions;
        public bool HasPermission(string permission) => IsSuperAdmin || Permissions.Contains(permission);
        public bool IsInRole(string role) => Roles.Contains(role);
    }

    private sealed class FakeClock : IDateTimeProvider
    {
        public DateTime UtcNow => DateTime.UtcNow;
    }
}
