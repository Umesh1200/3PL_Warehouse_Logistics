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
using Warehouse3PL.Application.Features.Outbound.Picking.Commands;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Inventory;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Infrastructure.Persistence;
using Warehouse3PL.Infrastructure.Persistence.Interceptors;
using Warehouse3PL.Infrastructure.Services.Inventory;
using Warehouse3PL.Infrastructure.Services.Picking;

internal static class Mdm25PostgresCheck
{
    private const string PreMdm25Migration = "20261130092442_MDM2_4_AllocationPutawayMdm04R05AndPickingPolicies";
    private const string Mdm25Migration = "20261201051731_MDM2_5_WaveReplenishmentAndCycleCountPolicies";

    public static async Task RunAsync(string baseConnectionString)
    {
        Console.WriteLine("\n[MDM-2.5] Running Live PostgreSQL 16 Wave, Replenishment & Cycle-Count Policies Verification (PG-92 to PG-97)...");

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
            var facId = Guid.NewGuid();
            var clientAId = Guid.NewGuid();

            // PG-92: Migrate pre-MDM2.5 -> MDM-2.5 -> Rollback -> Re-upgrade
            await using (var db = CreateDbContext(targetConn, bypassTenant: true, userId: adminId, facilityId: facId))
            {
                var migrator = db.GetService<IMigrator>();
                await migrator.MigrateAsync(PreMdm25Migration);
                await migrator.MigrateAsync(Mdm25Migration);
                await migrator.MigrateAsync(PreMdm25Migration);
                await migrator.MigrateAsync(Mdm25Migration);
            }
            Console.WriteLine("  [PASS] PG-92: MDM-2.5 migration upgrade, clean rollback, and re-upgrade succeeded");

            var fwdZoneId = Guid.NewGuid();
            var resZoneId = Guid.NewGuid();
            var fwdLocId = Guid.NewGuid();
            var resLocId = Guid.NewGuid();
            var itemId = Guid.NewGuid();

            await using (var db = CreateDbContext(targetConn, bypassTenant: true, userId: adminId, facilityId: facId))
            {
                db.Facilities.Add(new Facility { Id = facId, FacilityCode = "FAC-25", Name = "MDM25 PG Hub", IsActive = true });
                db.Clients.Add(new Client { Id = clientAId, AccountCode = "CLI-25", NormalizedAccountCode = "CLI-25", CompanyName = "PG Client 25", Currency = "USD", Status = ClientStatus.Active });
                db.ClientFacilityAccesses.Add(new ClientFacilityAccess { ClientId = clientAId, FacilityId = facId, Status = FacilityAccessStatus.Active });
                db.Users.AddRange(
                    new User { Id = adminId, Email = "pg25a@nexus.local", FirstName = "A", LastName = "User", PasswordHash = "h", UserType = UserType.Staff, AssignedFacilityId = facId, Status = UserStatus.Active },
                    new User { Id = supervisorId, Email = "pg25s@nexus.local", FirstName = "S", LastName = "User", PasswordHash = "h", UserType = UserType.Staff, AssignedFacilityId = facId, Status = UserStatus.Active });
                var superRole = new Role { RoleName = SystemRoles.SuperAdmin, IsSystemRole = true };
                db.Roles.Add(superRole);
                await db.SaveChangesAsync();
                foreach (var perm in Permissions.GetAllPermissions())
                {
                    db.RolePermissions.Add(new RolePermission { RoleId = superRole.Id, PermissionKey = perm, AccessLevel = AccessLevel.Admin });
                }
                db.UserRoles.Add(new UserRole { UserId = adminId, RoleId = superRole.Id });

                db.WarehouseZones.AddRange(
                    new WarehouseZone { Id = fwdZoneId, FacilityId = facId, ZoneCode = "FWD25", Name = "Forward 25", ZoneType = WarehouseZoneType.PickFace, IsActive = true },
                    new WarehouseZone { Id = resZoneId, FacilityId = facId, ZoneCode = "RES25", Name = "Reserve 25", ZoneType = WarehouseZoneType.BulkStorage, IsActive = true });
                db.Locations.AddRange(
                    new Location { Id = fwdLocId, FacilityId = facId, ZoneId = fwdZoneId, LocationCode = "FWD-25-01", Barcode = "FWD-25-01", LocationType = LocationType.Bin, IsPickable = true, IsStorable = true, IsActive = true, Status = LocationStatus.Active, MaxWeightKg = 5000m, MaxVolumeCm3 = 5_000_000m },
                    new Location { Id = resLocId, FacilityId = facId, ZoneId = resZoneId, LocationCode = "RES-25-01", Barcode = "RES-25-01", LocationType = LocationType.BulkFloor, IsPickable = false, IsStorable = true, IsActive = true, Status = LocationStatus.Active, MaxWeightKg = 5000m, MaxVolumeCm3 = 5_000_000m });

                var cat = new ItemCategory { CategoryCode = "PG25CAT", CategoryName = "PG 25 Cat", IsActive = true };
                db.ItemCategories.Add(cat);
                await db.SaveChangesAsync();

                db.Items.Add(new Item
                {
                    Id = itemId,
                    ClientId = clientAId,
                    Sku = "PG25-SKU-1",
                    NormalizedSku = "PG25-SKU-1",
                    Description = "PG25 Item",
                    StorageTempClass = StorageTempClass.Ambient,
                    AbcVelocity = AbcVelocity.A,
                    WeightKg = 1m,
                    LengthCm = 10m,
                    WidthCm = 10m,
                    HeightCm = 10m,
                    VolumeCm3 = 1000m,
                    UnitPrice = 10m,
                    Status = ItemStatus.Active
                });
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
                catch (PostgresException ex) when (ex.SqlState == "23505")
                {
                    dupBlocked = true;
                }
                if (!dupBlocked) throw new InvalidOperationException("PG-93 failed: NULLS NOT DISTINCT did not block duplicate FacilityDefault WavePolicy.");

                var checkBlocked = false;
                try
                {
                    await ExecSqlAsync(conn, @"
INSERT INTO wave_policies (policy_id, client_id, policy_scope, facility_id, name, default_wave_type, max_orders_per_wave, grouping_criteria, allow_partial_allocated_orders, auto_release_on_create, picking_method, priority, effective_from_utc, config_revision, is_active, version, is_deleted, created_at)
VALUES (@id, @c, 'FacilityDefault', @f, 'PG25 Bad Scope', 'BatchPick', 10, 'None', TRUE, FALSE, 'Discrete', 100, NOW(), 1, TRUE, 1, FALSE, NOW());",
                        ("@id", Guid.NewGuid()), ("@c", clientAId), ("@f", facId));
                }
                catch (PostgresException ex) when (ex.SqlState == "23514")
                {
                    checkBlocked = true;
                }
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
                catch (PostgresException ex) when (ex.SqlState == "23505")
                {
                    dupTaskBlocked = true;
                }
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
                    db,
                    user,
                    new OutboundOperationalAuthorization(db, user, new FakeTenant { BypassTenantFilter = true }));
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

            // PG-96: Live PostgreSQL ReplenishmentPolicy + ReplenishmentService end-to-end
            await using (var db = CreateDbContext(targetConn, bypassTenant: true, userId: adminId, facilityId: facId))
            {
                var user = new FakeUserCtx { UserId = adminId, FacilityId = facId, UserType = UserType.Staff, IsSuperAdmin = true };
                var policyAuth = new PolicyMasterAuthorization(db, user);
                var policySvc = new Mdm25PolicyMasterService(db, policyAuth);
                await policySvc.CreateReplenishmentPolicyAsync(new CreateReplenishmentPolicyRequest(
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

                db.StockOnHand.Add(new StockOnHand { ClientId = clientAId, FacilityId = facId, LocationId = resLocId, ItemId = itemId, QtyAvailable = 30m });
                await db.SaveChangesAsync();

                var replSvc = new ReplenishmentService(db, user, policyAuth);
                var tasks = await replSvc.EvaluateAndCreateTasksAsync(new EvaluateReplenishmentRequest(clientAId, facId, itemId), CancellationToken.None);
                if (tasks.Count != 1 || tasks[0].RequestedQty != 16m)
                    throw new InvalidOperationException($"PG-96 failed: expected 1 replenishment task for 16 units, got {tasks.Count}.");

                await replSvc.ApproveTaskAsync(tasks[0].Id, CancellationToken.None);
                await replSvc.CompleteTaskAsync(tasks[0].Id, CancellationToken.None);

                var fwdQty = await db.StockOnHand.Where(s => s.LocationId == fwdLocId).Select(s => s.QtyAvailable).FirstAsync();
                if (fwdQty != 20m) throw new InvalidOperationException($"PG-96 failed: expected forward qty 20, got {fwdQty}.");
            }
            Console.WriteLine("  [PASS] PG-96: Live PostgreSQL ReplenishmentPolicy & stock movement enforced");

            // PG-97: Live PostgreSQL CycleCountPolicy blind count, recount, supervisor separation & reconciliation
            await using (var db = CreateDbContext(targetConn, bypassTenant: true, userId: adminId, facilityId: facId))
            {
                var counterUser = new FakeUserCtx { UserId = adminId, FacilityId = facId, UserType = UserType.Staff, IsSuperAdmin = false, CustomPermissions = [Permissions.Inventory.View, Permissions.Inventory.Count] };
                var policySvcAdmin = new Mdm25PolicyMasterService(db, new PolicyMasterAuthorization(db, new FakeUserCtx { UserId = adminId, FacilityId = facId, UserType = UserType.Staff, IsSuperAdmin = true }));

                await policySvcAdmin.CreateCycleCountPolicyAsync(new CreateCycleCountPolicyRequest(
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

                var created = await new CreateCycleCountCommandHandler(db, policySvcAdmin, counterUser).Handle(
                    new CreateCycleCountCommand { FacilityId = facId, ZoneId = fwdZoneId, CountType = CycleCountType.Blind }, CancellationToken.None);
                if (!created.IsBlindCount || created.Items.Any(i => i.ExpectedQty.HasValue))
                    throw new InvalidOperationException("PG-97 failed: blind count did not redact ExpectedQty.");

                var recordHandler = new RecordCycleCountItemsCommandHandler(db, counterUser);
                await recordHandler.Handle(new RecordCycleCountItemsCommand(created.Id, [new CountObservationDto(created.Items[0].Id, 15m)]), CancellationToken.None);
                await recordHandler.Handle(new RecordCycleCountItemsCommand(created.Id, [new CountObservationDto(created.Items[0].Id, 18m)]), CancellationToken.None);

                var supUser = new FakeUserCtx { UserId = supervisorId, FacilityId = facId, UserType = UserType.Staff, IsSuperAdmin = false, CustomPermissions = [Permissions.Inventory.View, Permissions.Inventory.Adjust] };
                var reconciled = await new ReconcileCycleCountCommandHandler(db, supUser).Handle(new ReconcileCycleCountCommand(created.Id), CancellationToken.None);
                if (reconciled.Status != CycleCountStatus.Completed)
                    throw new InvalidOperationException("PG-97 failed: supervisor reconciliation did not complete count.");
            }
            Console.WriteLine("  [PASS] PG-97: Live PostgreSQL CycleCountPolicy blind count, recount & supervisor reconciliation enforced");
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
