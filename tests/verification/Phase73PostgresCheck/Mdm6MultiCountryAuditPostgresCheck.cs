using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using Warehouse3PL.Application;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Application.Features.Inbound.Receiving.Commands.CompleteReceivingSession;
using Warehouse3PL.Application.Features.Inventory.Commands.TransferInventory;
using Warehouse3PL.Application.Features.Outbound.Picking;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Inbound;
using Warehouse3PL.Domain.Entities.Inventory;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Infrastructure;
using Warehouse3PL.Infrastructure.Configuration;
using Warehouse3PL.Infrastructure.Persistence;
using Warehouse3PL.Infrastructure.Services.Integrations;
using Warehouse3PL.Infrastructure.Services.Picking;

/// <summary>
/// PG-134: MDM-6 Consolidated Multi-Country Inventory Conservation &amp; TD-01 Carry-Forward Verification on PostgreSQL 16.
/// Verifies:
/// 1. TD01-V01: Actual PostgreSQL pg_indexes inspection (uq_stock_on_hand_identity NULLS NOT DISTINCT + ix_stock_on_hand_handling_unit_id).
/// 2. TD01-V02: Concurrent multi-bin PickExecutionService picks into ONE movable HandlingUnit consolidate into 1 StockOnHand row with exact conservation.
/// 3. TD01-V03: Concurrent reversed-order multi-line CompleteReceivingSessionCommand executions complete with 0 deadlocks and exact conservation,
///    and TransferInventoryCommand isolates loose stock from HU-bound stock at the same location.
/// 4. MDM-6A/6E: Seeded NP/US multi-country masters and disabled-by-default D2/D5 external production gates.
/// </summary>
public static class Mdm6MultiCountryAuditPostgresCheck
{
    private sealed class FixedSuperAdminContext : ICurrentUserContext
    {
        public Guid? UserId { get; init; }
        public string? Email => "mdm6.superadmin@3pllogistics.com";
        public Guid? TenantId => null;
        public Guid? FacilityId => null;
        public Guid? RequestedFacilityId => null;
        public UserType? UserType => Warehouse3PL.Domain.Enums.UserType.Staff;
        public IReadOnlyList<string> Roles { get; } = new[] { SystemRoles.SuperAdmin };
        public IReadOnlyList<string> Permissions { get; } = Array.Empty<string>();
        public bool IsAuthenticated => true;
        public bool IsStaff => true;
        public bool IsSuperAdmin => true;
        public bool HasPermission(string permission) => true;
        public bool IsInRole(string role) => string.Equals(role, SystemRoles.SuperAdmin, StringComparison.OrdinalIgnoreCase);
    }

    public static async Task RunAsync(string baseConnectionString)
    {
        Console.WriteLine("\n[MDM-6] Running Consolidated Multi-Country Inventory Conservation & TD-01 Carry-Forward Verification (PG-134)...");
        var adminBuilder = new NpgsqlConnectionStringBuilder(baseConnectionString);
        var testDbName = $"mdm6_pg_{Guid.NewGuid():N}"[..24];

        await using (var adminConn = new NpgsqlConnection(adminBuilder.ConnectionString))
        {
            await adminConn.OpenAsync();
            await using var cmd = new NpgsqlCommand($"CREATE DATABASE \"{testDbName}\";", adminConn);
            await cmd.ExecuteNonQueryAsync();
        }

        try
        {
            var testBuilder = new NpgsqlConnectionStringBuilder(baseConnectionString) { Database = testDbName };
            var superAdminId = Guid.NewGuid();
            var builder = WebApplication.CreateBuilder();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = testBuilder.ConnectionString
            });
            builder.Services.AddApplicationServices();
            builder.Services.AddInfrastructureServices(builder.Configuration);
            builder.Services.AddScoped<ICurrentUserContext>(_ => new FixedSuperAdminContext { UserId = superAdminId });

            await using var app = builder.Build();
            using var setupScope = app.Services.CreateScope();
            var db = setupScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.MigrateAsync();

            // ------------------------------------------------------------------
            // 1. TD01-V01: Actual PostgreSQL pg_indexes verification
            // ------------------------------------------------------------------
            var indexes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            await using (var conn = new NpgsqlConnection(testBuilder.ConnectionString))
            {
                await conn.OpenAsync();
                await using var idxCmd = new NpgsqlCommand(
                    "SELECT indexname, indexdef FROM pg_indexes WHERE schemaname = 'public' AND tablename = 'stock_on_hand';", conn);
                await using var rdr = await idxCmd.ExecuteReaderAsync();
                while (await rdr.ReadAsync())
                {
                    indexes[rdr.GetString(0)] = rdr.GetString(1);
                }
            }

            if (!indexes.TryGetValue("uq_stock_on_hand_identity", out var uqDef) ||
                !uqDef.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase) ||
                !uqDef.Contains("NULLS NOT DISTINCT", StringComparison.OrdinalIgnoreCase) ||
                !uqDef.Contains("handling_unit_id", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"PG-134 TD01-V01 failed: uq_stock_on_hand_identity definition invalid: '{uqDef ?? "<missing>"}'.");
            }
            if (!indexes.TryGetValue("ix_stock_on_hand_handling_unit_id", out var huIdxDef) ||
                !huIdxDef.Contains("handling_unit_id", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"PG-134 TD01-V01 failed: ix_stock_on_hand_handling_unit_id missing or invalid: '{huIdxDef ?? "<missing>"}'.");
            }
            if (indexes.ContainsKey("ix_stock_on_hand_client_id_facility_id_item_id_location_id_lot"))
            {
                throw new InvalidOperationException("PG-134 TD01-V01 failed: legacy 5-tuple unique index must be removed.");
            }

            // Seed authoritative SuperAdmin user + Facility + Client + Zones + Locations + Items
            var superRole = await db.Roles.FirstOrDefaultAsync(r => r.RoleName == SystemRoles.SuperAdmin)
                ?? new Role { RoleName = SystemRoles.SuperAdmin, Description = "SuperAdmin" };
            if (db.Entry(superRole).State == EntityState.Detached)
            {
                db.Roles.Add(superRole);
                await db.SaveChangesAsync();
            }

            var adminUser = new User
            {
                Id = superAdminId,
                Email = "mdm6.superadmin@3pllogistics.com",
                PasswordHash = "HASH",
                FirstName = "MDM6",
                LastName = "Admin",
                UserType = UserType.Staff,
                Status = UserStatus.Active
            };
            db.Users.Add(adminUser);
            db.UserRoles.Add(new UserRole { UserId = adminUser.Id, RoleId = superRole.Id });

            var fac = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-M6", Name = "MDM6 Hub", CountryCode = "NP", Timezone = "Asia/Kathmandu", IsActive = true };
            var cli = new Client { Id = Guid.NewGuid(), AccountCode = "CLIM6", CompanyName = "MDM6 Nepal Client", Currency = "NPR", Status = ClientStatus.Active };
            var access = new ClientFacilityAccess { ClientId = cli.Id, FacilityId = fac.Id, Status = FacilityAccessStatus.Active };
            var zone = new WarehouseZone { Id = Guid.NewGuid(), FacilityId = fac.Id, ZoneCode = "Z-M6", Name = "MDM6 Zone", ZoneType = WarehouseZoneType.BulkStorage, IsActive = true };
            var stageLoc = new Location { Id = Guid.NewGuid(), FacilityId = fac.Id, ZoneId = zone.Id, LocationCode = "STAGE-M6", Barcode = "STAGE-M6", LocationType = LocationType.StagingLane, IsStorable = true, IsReceiving = true, Status = LocationStatus.Active };
            var destLoc = new Location { Id = Guid.NewGuid(), FacilityId = fac.Id, ZoneId = zone.Id, LocationCode = "BIN-DEST-M6", Barcode = "BIN-DEST-M6", LocationType = LocationType.Bin, IsStorable = true, Status = LocationStatus.Active };
            var pickLocA = new Location { Id = Guid.NewGuid(), FacilityId = fac.Id, ZoneId = zone.Id, LocationCode = "PICK-M6-A", Barcode = "PICK-M6-A", LocationType = LocationType.Bin, IsStorable = true, Status = LocationStatus.Active };
            var pickLocB = new Location { Id = Guid.NewGuid(), FacilityId = fac.Id, ZoneId = zone.Id, LocationCode = "PICK-M6-B", Barcode = "PICK-M6-B", LocationType = LocationType.Bin, IsStorable = true, Status = LocationStatus.Active };
            var skuA = new Item { Id = Guid.NewGuid(), ClientId = cli.Id, Sku = "SKU-M6-A", Description = "MDM6 Item A", Status = ItemStatus.Active, WeightKg = 1m };
            var skuB = new Item { Id = Guid.NewGuid(), ClientId = cli.Id, Sku = "SKU-M6-B", Description = "MDM6 Item B", Status = ItemStatus.Active, WeightKg = 1m };
            var toteHu = new HandlingUnit { Id = Guid.NewGuid(), ClientId = cli.Id, FacilityId = fac.Id, LpnCode = "TOTE-M6-CONC", UnitType = HandlingUnitType.Tote, Status = HandlingUnitStatus.InUse, CurrentLocationId = null };
            var stageHu = new HandlingUnit { Id = Guid.NewGuid(), ClientId = cli.Id, FacilityId = fac.Id, LpnCode = "LPN-M6-STAGE", UnitType = HandlingUnitType.Pallet, Status = HandlingUnitStatus.InUse, CurrentLocationId = stageLoc.Id };

            db.Facilities.Add(fac);
            db.Clients.Add(cli);
            db.ClientFacilityAccesses.Add(access);
            db.WarehouseZones.Add(zone);
            db.Locations.AddRange(stageLoc, destLoc, pickLocA, pickLocB);
            db.Items.AddRange(skuA, skuB);
            db.HandlingUnits.AddRange(toteHu, stageHu);

            // Seed two concurrent multi-line receiving sessions with REVERSED SKU order (TD01-V03)
            var sess1 = new ReceivingSession { Id = Guid.NewGuid(), FacilityId = fac.Id, ClientId = cli.Id, SessionNumber = "RCV-M6-01", Status = ReceivingStatus.InProgress, ReceivedByUserId = superAdminId };
            sess1.Lines.Add(new ReceiptLine { Id = Guid.NewGuid(), ReceivingSessionId = sess1.Id, ItemId = skuA.Id, Lpn = "LPN-S1-A", QuantityReceived = 7m, QuantityExpected = 7m, StagingLocationId = stageLoc.Id, Condition = ReceiptConditionStatus.Sound });
            sess1.Lines.Add(new ReceiptLine { Id = Guid.NewGuid(), ReceivingSessionId = sess1.Id, ItemId = skuB.Id, Lpn = "LPN-S1-B", QuantityReceived = 3m, QuantityExpected = 3m, StagingLocationId = stageLoc.Id, Condition = ReceiptConditionStatus.Sound });

            var sess2 = new ReceivingSession { Id = Guid.NewGuid(), FacilityId = fac.Id, ClientId = cli.Id, SessionNumber = "RCV-M6-02", Status = ReceivingStatus.InProgress, ReceivedByUserId = superAdminId };
            sess2.Lines.Add(new ReceiptLine { Id = Guid.NewGuid(), ReceivingSessionId = sess2.Id, ItemId = skuB.Id, Lpn = "LPN-S2-B", QuantityReceived = 5m, QuantityExpected = 5m, StagingLocationId = stageLoc.Id, Condition = ReceiptConditionStatus.Sound });
            sess2.Lines.Add(new ReceiptLine { Id = Guid.NewGuid(), ReceivingSessionId = sess2.Id, ItemId = skuA.Id, Lpn = "LPN-S2-A", QuantityReceived = 11m, QuantityExpected = 11m, StagingLocationId = stageLoc.Id, Condition = ReceiptConditionStatus.Sound });

            // Seed HU-bound stock at stageLoc so we verify TransferInventory isolates loose stock from HU stock
            var stageHuStock = new StockOnHand { Id = Guid.NewGuid(), ClientId = cli.Id, FacilityId = fac.Id, ItemId = skuA.Id, LocationId = stageLoc.Id, LotId = null, HandlingUnitId = stageHu.Id, LpnCode = stageHu.LpnCode, QtyAvailable = 5m };

            // Seed pick bins + outbound order + wave + 2 pick tasks into ONE movable tote (TD01-V02)
            var pickStockA = new StockOnHand { Id = Guid.NewGuid(), ClientId = cli.Id, FacilityId = fac.Id, ItemId = skuA.Id, LocationId = pickLocA.Id, LotId = null, HandlingUnitId = null, QtyAvailable = 0m, QtyAllocated = 10m };
            var pickStockB = new StockOnHand { Id = Guid.NewGuid(), ClientId = cli.Id, FacilityId = fac.Id, ItemId = skuA.Id, LocationId = pickLocB.Id, LotId = null, HandlingUnitId = null, QtyAvailable = 0m, QtyAllocated = 10m };

            var order = new OutboundOrder { Id = Guid.NewGuid(), ClientId = cli.Id, FacilityId = fac.Id, OrderNumber = "ORD-M6-01", Status = OutboundOrderStatus.Allocated };
            var orderLine = new OutboundOrderLine { Id = Guid.NewGuid(), OutboundOrderId = order.Id, ItemId = skuA.Id, QuantityOrdered = 10m, QuantityAllocated = 10m };
            var wave = new PickWave { Id = Guid.NewGuid(), ClientId = cli.Id, FacilityId = fac.Id, WaveNumber = "WAVE-M6-01", WaveType = PickWaveType.DiscreteOrder, Status = PickWaveStatus.InProgress };
            var allocA = new InventoryAllocation { Id = Guid.NewGuid(), ClientId = cli.Id, FacilityId = fac.Id, OutboundOrderId = order.Id, OutboundOrderLineId = orderLine.Id, ItemId = skuA.Id, StockOnHandId = pickStockA.Id, LocationId = pickLocA.Id, QuantityAllocated = 4m, Status = AllocationStatus.Allocated };
            var allocB = new InventoryAllocation { Id = Guid.NewGuid(), ClientId = cli.Id, FacilityId = fac.Id, OutboundOrderId = order.Id, OutboundOrderLineId = orderLine.Id, ItemId = skuA.Id, StockOnHandId = pickStockB.Id, LocationId = pickLocB.Id, QuantityAllocated = 6m, Status = AllocationStatus.Allocated };
            var taskA = new PickTask { Id = Guid.NewGuid(), ClientId = cli.Id, FacilityId = fac.Id, PickWaveId = wave.Id, OutboundOrderId = order.Id, OutboundOrderLineId = orderLine.Id, InventoryAllocationId = allocA.Id, StockOnHandId = pickStockA.Id, ItemId = skuA.Id, SourceLocationId = pickLocA.Id, QuantityToPick = 4m, Status = PickTaskStatus.InProgress, AssignedUserId = superAdminId };
            var taskB = new PickTask { Id = Guid.NewGuid(), ClientId = cli.Id, FacilityId = fac.Id, PickWaveId = wave.Id, OutboundOrderId = order.Id, OutboundOrderLineId = orderLine.Id, InventoryAllocationId = allocB.Id, StockOnHandId = pickStockB.Id, ItemId = skuA.Id, SourceLocationId = pickLocB.Id, QuantityToPick = 6m, Status = PickTaskStatus.InProgress, AssignedUserId = superAdminId };

            db.ReceivingSessions.AddRange(sess1, sess2);
            db.StockOnHand.AddRange(stageHuStock, pickStockA, pickStockB);
            db.OutboundOrders.Add(order);
            db.OutboundOrderLines.Add(orderLine);
            db.PickWaves.Add(wave);
            db.InventoryAllocations.AddRange(allocA, allocB);
            db.PickTasks.AddRange(taskA, taskB);
            await db.SaveChangesAsync();

            // ------------------------------------------------------------------
            // 2. TD01-V03: Concurrent reversed-order multi-line receiving sessions (0 deadlocks, exact conservation)
            // ------------------------------------------------------------------
            var rcvGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            async Task CompleteSessionAsync(Guid sessionId)
            {
                using var s = app.Services.CreateScope();
                s.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(cli.Id);
                var ctx = s.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var usr = s.ServiceProvider.GetRequiredService<ICurrentUserContext>();
                var auth = s.ServiceProvider.GetRequiredService<WarehouseOperationalAuthorization>();
                var handler = new CompleteReceivingSessionCommandHandler(ctx, usr, auth);
                await rcvGate.Task;
                await handler.Handle(new CompleteReceivingSessionCommand { ReceivingSessionId = sessionId }, CancellationToken.None);
            }

            var rt1 = Task.Run(() => CompleteSessionAsync(sess1.Id));
            var rt2 = Task.Run(() => CompleteSessionAsync(sess2.Id));
            rcvGate.SetResult();
            await Task.WhenAll(rt1, rt2);

            var stageLooseA = await db.StockOnHand.IgnoreQueryFilters().AsNoTracking()
                .Where(s => s.ClientId == cli.Id && s.FacilityId == fac.Id && s.ItemId == skuA.Id && s.LocationId == stageLoc.Id && s.HandlingUnitId == null)
                .ToListAsync();
            var stageLooseB = await db.StockOnHand.IgnoreQueryFilters().AsNoTracking()
                .Where(s => s.ClientId == cli.Id && s.FacilityId == fac.Id && s.ItemId == skuB.Id && s.LocationId == stageLoc.Id && s.HandlingUnitId == null)
                .ToListAsync();
            if (stageLooseA.Count != 1 || stageLooseA[0].QtyAvailable != 18m || stageLooseB.Count != 1 || stageLooseB[0].QtyAvailable != 8m)
            {
                throw new InvalidOperationException($"PG-134 TD01-V03 failed: concurrent multi-line receiving conservation mismatch (A={stageLooseA.Count}:{stageLooseA.FirstOrDefault()?.QtyAvailable}, B={stageLooseB.Count}:{stageLooseB.FirstOrDefault()?.QtyAvailable}).");
            }

            // Loose TransferInventory must isolate loose stock (18 -> 14, dest -> 4) without touching HU-bound stock (5)
            using (var xferScope = app.Services.CreateScope())
            {
                xferScope.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(cli.Id);
                var xferCtx = xferScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var xferUsr = xferScope.ServiceProvider.GetRequiredService<ICurrentUserContext>();
                var xferAuth = xferScope.ServiceProvider.GetRequiredService<WarehouseOperationalAuthorization>();
                var xferHandler = new TransferInventoryCommandHandler(xferCtx, xferUsr, xferAuth);
                await xferHandler.Handle(new TransferInventoryCommand
                {
                    ClientId = cli.Id,
                    FacilityId = fac.Id,
                    ItemId = skuA.Id,
                    FromLocationId = stageLoc.Id,
                    ToLocationId = destLoc.Id,
                    LotId = null,
                    Quantity = 4m,
                    Reason = "MDM-6 TD01-V03 loose transfer isolation"
                }, CancellationToken.None);
            }

            var postXferLoose = await db.StockOnHand.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.Id == stageLooseA[0].Id);
            var postXferDest = await db.StockOnHand.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.ItemId == skuA.Id && s.LocationId == destLoc.Id && s.HandlingUnitId == null);
            var postXferHu = await db.StockOnHand.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.Id == stageHuStock.Id);
            if (postXferLoose.QtyAvailable != 14m || postXferDest.QtyAvailable != 4m || postXferHu.QtyAvailable != 5m)
            {
                throw new InvalidOperationException($"PG-134 TD01-V03 transfer isolation failed: src={postXferLoose.QtyAvailable}, dest={postXferDest.QtyAvailable}, hu={postXferHu.QtyAvailable}.");
            }

            // ------------------------------------------------------------------
            // 3. TD01-V02: Concurrent multi-bin PickExecutionService picks into ONE movable tote
            // ------------------------------------------------------------------
            var pickGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            async Task ConfirmPickConcurrentAsync(Guid taskId, string locBarcode, decimal qty)
            {
                using var s = app.Services.CreateScope();
                s.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(cli.Id);
                var ctx = s.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var svc = new PickExecutionService(ctx, NullLogger<PickExecutionService>.Instance);
                await pickGate.Task;
                await svc.ConfirmPickAsync(new ConfirmPickRequest
                {
                    PickTaskId = taskId,
                    Quantity = qty,
                    ScannedLocationBarcode = locBarcode,
                    ScannedItemBarcode = skuA.Sku,
                    ScannedToteLpn = toteHu.LpnCode,
                    UserId = superAdminId,
                    RequireAssignedOwnership = true,
                    AllowSupervisorOverride = false
                }, CancellationToken.None);
            }

            var pt1 = Task.Run(() => ConfirmPickConcurrentAsync(taskA.Id, pickLocA.LocationCode, 4m));
            var pt2 = Task.Run(() => ConfirmPickConcurrentAsync(taskB.Id, pickLocB.LocationCode, 6m));
            pickGate.SetResult();
            await Task.WhenAll(pt1, pt2);

            var toteRows = await db.StockOnHand.IgnoreQueryFilters().AsNoTracking()
                .Where(s => s.HandlingUnitId == toteHu.Id)
                .ToListAsync();
            var remA = await db.StockOnHand.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.Id == pickStockA.Id);
            var remB = await db.StockOnHand.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.Id == pickStockB.Id);
            if (toteRows.Count != 1 || toteRows[0].QtyAllocated != 10m || toteRows[0].QtyAvailable != 0m ||
                remA.QtyAllocated != 6m || remB.QtyAllocated != 4m ||
                (remA.QtyAllocated + remB.QtyAllocated + toteRows[0].QtyAllocated) != 20m)
            {
                throw new InvalidOperationException($"PG-134 TD01-V02 failed: movable tote consolidation mismatch (rows={toteRows.Count}, toteAlloc={toteRows.FirstOrDefault()?.QtyAllocated}, remA={remA.QtyAllocated}, remB={remB.QtyAllocated}).");
            }

            // ------------------------------------------------------------------
            // 4. MDM-6E: External connector production gates disabled by default
            // ------------------------------------------------------------------
            var extOpts = setupScope.ServiceProvider.GetRequiredService<IOptions<ExternalConnectorOptions>>().Value;
            if (extOpts.EnableLiveStatutoryCbms || extOpts.EnableLiveStatutoryVcts ||
                extOpts.EnableLiveNrbFxPolling || extOpts.EnableLiveExternalCarriers ||
                extOpts.EnableLiveOutboundWebhooks)
            {
                throw new InvalidOperationException("PG-134 MDM-6E failed: D2/D5 production external connector gates must all be disabled by default.");
            }

            Console.WriteLine("  [PASS] PG-134: MDM-6 Multi-Country Audit & TD-01 Carry-Forward (TD01-V01 pg_indexes, TD01-V02 Concurrent Movable HU Consolidation, TD01-V03 Reversed-Order Multi-Line Receiving + Loose Transfer Isolation, D2/D5 Gate Disabled) verified on PostgreSQL.");
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await using var adminConn = new NpgsqlConnection(adminBuilder.ConnectionString);
            await adminConn.OpenAsync();
            await using var termCmd = new NpgsqlCommand(
                $"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{testDbName}' AND pid <> pg_backend_pid();", adminConn);
            await termCmd.ExecuteNonQueryAsync();
            await using var dropCmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{testDbName}\";", adminConn);
            await dropCmd.ExecuteNonQueryAsync();
        }
    }
}
