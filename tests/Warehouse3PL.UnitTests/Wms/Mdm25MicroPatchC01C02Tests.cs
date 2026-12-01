using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Application.Common.Services;
using Warehouse3PL.Application.Features.Outbound.Picking;
using Warehouse3PL.Application.Features.Outbound.Picking.Commands;
using Warehouse3PL.Application.Features.Outbound.Picking.Queries;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Inventory;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure.Persistence;
using Warehouse3PL.Infrastructure.Services.Inventory;
using Warehouse3PL.Infrastructure.Services.Picking;
using Warehouse3PL.UnitTests.Common;
using Xunit;

namespace Warehouse3PL.UnitTests.Wms;

public sealed class Mdm25MicroPatchC01C02Tests
{
    private sealed record Fixture(
        ApplicationDbContext Db,
        TestCurrentUserContext AdminCtx,
        Guid FacId,
        Guid ClientId,
        Guid AdminId,
        Guid SupervisorId,
        Guid AmbientItemId,
        Guid FrozenItemId,
        Guid OtherItemId,
        Guid FwdZoneAId,
        Guid FwdZoneBId,
        Guid ResZoneId,
        Guid FwdLocAId,
        Guid FwdLocBId,
        Guid ResLocId);

    private static async Task<Fixture> CreateFixtureAsync(string? dbName = null)
    {
        dbName ??= $"mdm25_c01c02_{Guid.NewGuid():N}";
        var facId = Guid.NewGuid();
        var clientId = Guid.NewGuid();
        var adminId = Guid.NewGuid();
        var supId = Guid.NewGuid();
        var ambientItemId = Guid.NewGuid();
        var frozenItemId = Guid.NewGuid();
        var otherItemId = Guid.NewGuid();

        var adminCtx = new TestCurrentUserContext
        {
            UserId = adminId,
            FacilityId = facId,
            UserType = UserType.Staff,
            RolesList = [SystemRoles.SuperAdmin],
            PermissionsList = Permissions.GetAllPermissions().ToList()
        };

        var db = TestDbContextFactory.Create(new TestTenantProvider { BypassTenantFilter = true }, adminCtx, dbName);

        db.Facilities.Add(new Facility { Id = facId, FacilityCode = "FAC-C01", Name = "C01 Hub", IsActive = true });
        db.Clients.Add(new Client
        {
            Id = clientId,
            AccountCode = "CLI-C01",
            NormalizedAccountCode = "CLI-C01",
            CompanyName = "C01 Client",
            Currency = "USD",
            Status = ClientStatus.Active
        });
        db.ClientFacilityAccesses.Add(new ClientFacilityAccess
        {
            ClientId = clientId,
            FacilityId = facId,
            Status = FacilityAccessStatus.Active
        });

        db.Users.AddRange(
            new User { Id = adminId, Email = "admin@c01.local", FirstName = "Admin", LastName = "C01", PasswordHash = "h", UserType = UserType.Staff, AssignedFacilityId = facId, Status = UserStatus.Active },
            new User { Id = supId, Email = "sup@c01.local", FirstName = "Sup", LastName = "C01", PasswordHash = "h", UserType = UserType.Staff, AssignedFacilityId = facId, Status = UserStatus.Active });

        var superRole = new Role { RoleName = SystemRoles.SuperAdmin, IsSystemRole = true };
        var supRole = new Role { RoleName = "C01Supervisor", IsSystemRole = true };
        db.Roles.AddRange(superRole, supRole);
        await db.SaveChangesAsync();

        foreach (var perm in Permissions.GetAllPermissions())
        {
            db.RolePermissions.Add(new RolePermission { RoleId = superRole.Id, PermissionKey = perm, AccessLevel = AccessLevel.Admin });
        }

        db.RolePermissions.AddRange(
            new RolePermission { RoleId = supRole.Id, PermissionKey = Permissions.Outbound.WavesManage, AccessLevel = AccessLevel.Write },
            new RolePermission { RoleId = supRole.Id, PermissionKey = Permissions.Outbound.View, AccessLevel = AccessLevel.Read },
            new RolePermission { RoleId = supRole.Id, PermissionKey = Permissions.Inventory.View, AccessLevel = AccessLevel.Read },
            new RolePermission { RoleId = supRole.Id, PermissionKey = Permissions.Inventory.Transfer, AccessLevel = AccessLevel.Write });

        db.UserRoles.AddRange(
            new UserRole { UserId = adminId, RoleId = superRole.Id },
            new UserRole { UserId = supId, RoleId = supRole.Id });

        var fwdZoneAId = Guid.NewGuid();
        var fwdZoneBId = Guid.NewGuid();
        var resZoneId = Guid.NewGuid();
        db.WarehouseZones.AddRange(
            new WarehouseZone { Id = fwdZoneAId, FacilityId = facId, ZoneCode = "C-ZA", Name = "Zone A", ZoneType = WarehouseZoneType.PickFace, IsActive = true },
            new WarehouseZone { Id = fwdZoneBId, FacilityId = facId, ZoneCode = "C-ZB", Name = "Zone B", ZoneType = WarehouseZoneType.PickFace, IsActive = true },
            new WarehouseZone { Id = resZoneId, FacilityId = facId, ZoneCode = "C-RES", Name = "Reserve", ZoneType = WarehouseZoneType.BulkStorage, IsActive = true });

        var fwdLocAId = Guid.NewGuid();
        var fwdLocBId = Guid.NewGuid();
        var resLocId = Guid.NewGuid();
        db.Locations.AddRange(
            new Location { Id = fwdLocAId, FacilityId = facId, ZoneId = fwdZoneAId, LocationCode = "C-ZA-01", Barcode = "C-ZA-01", LocationType = LocationType.Bin, IsPickable = true, IsStorable = true, IsActive = true, Status = LocationStatus.Active, MaxWeightKg = 5000m, MaxVolumeCm3 = 5_000_000m },
            new Location { Id = fwdLocBId, FacilityId = facId, ZoneId = fwdZoneBId, LocationCode = "C-ZB-01", Barcode = "C-ZB-01", LocationType = LocationType.Bin, IsPickable = true, IsStorable = true, IsActive = true, Status = LocationStatus.Active, MaxWeightKg = 5000m, MaxVolumeCm3 = 5_000_000m },
            new Location { Id = resLocId, FacilityId = facId, ZoneId = resZoneId, LocationCode = "C-RES-01", Barcode = "C-RES-01", LocationType = LocationType.BulkFloor, IsPickable = false, IsStorable = true, IsActive = true, Status = LocationStatus.Active, MaxWeightKg = 5000m, MaxVolumeCm3 = 5_000_000m });

        db.Items.AddRange(
            new Item
            {
                Id = ambientItemId,
                ClientId = clientId,
                Sku = "C01-AMB",
                NormalizedSku = "C01-AMB",
                Description = "Ambient SKU",
                StorageTempClass = StorageTempClass.Ambient,
                AbcVelocity = AbcVelocity.A,
                WeightKg = 1m,
                LengthCm = 10m,
                WidthCm = 10m,
                HeightCm = 10m,
                VolumeCm3 = 1000m,
                UnitPrice = 10m,
                Status = ItemStatus.Active
            },
            new Item
            {
                Id = frozenItemId,
                ClientId = clientId,
                Sku = "C01-FRZ",
                NormalizedSku = "C01-FRZ",
                Description = "Frozen SKU",
                StorageTempClass = StorageTempClass.Frozen,
                AbcVelocity = AbcVelocity.A,
                WeightKg = 1m,
                LengthCm = 10m,
                WidthCm = 10m,
                HeightCm = 10m,
                VolumeCm3 = 1000m,
                UnitPrice = 12m,
                Status = ItemStatus.Active
            },
            new Item
            {
                Id = otherItemId,
                ClientId = clientId,
                Sku = "C02-OTH",
                NormalizedSku = "C02-OTH",
                Description = "Other SKU",
                StorageTempClass = StorageTempClass.Ambient,
                AbcVelocity = AbcVelocity.B,
                WeightKg = 1m,
                LengthCm = 10m,
                WidthCm = 10m,
                HeightCm = 10m,
                VolumeCm3 = 1000m,
                UnitPrice = 8m,
                Status = ItemStatus.Active
            });

        await db.SaveChangesAsync();

        return new Fixture(
            db, adminCtx, facId, clientId, adminId, supId,
            ambientItemId, frozenItemId, otherItemId,
            fwdZoneAId, fwdZoneBId, resZoneId,
            fwdLocAId, fwdLocBId, resLocId);
    }

    [Fact]
    public async Task C01_MixedZone_MultiAllocationOrder_RejectedExplicit_SkippedAuto_And_AutoReleasePersistsActor()
    {
        var f = await CreateFixtureAsync();
        var policySvc = new Mdm25PolicyMasterService(f.Db, new PolicyMasterAuthorization(f.Db, f.AdminCtx));

        await policySvc.CreateWavePolicyAsync(new CreateWavePolicyRequest(
            f.ClientId,
            f.FacId,
            "Strict ByZone AutoRelease Policy",
            DefaultWaveType: PickWaveType.BatchPick,
            GroupingCriteria: WaveGroupingCriteria.ByZone,
            AutoReleaseOnCreate: true), CancellationToken.None);

        var stA = new StockOnHand { ClientId = f.ClientId, FacilityId = f.FacId, LocationId = f.FwdLocAId, ItemId = f.AmbientItemId, QtyAllocated = 10m };
        var stB = new StockOnHand { ClientId = f.ClientId, FacilityId = f.FacId, LocationId = f.FwdLocBId, ItemId = f.AmbientItemId, QtyAllocated = 15m };
        f.Db.StockOnHand.AddRange(stA, stB);

        // Single order whose FIRST allocation is in Zone A and SECOND allocation is in Zone B (higher priority = 3)
        var mixedOrdId = Guid.NewGuid();
        var mixedLnId = Guid.NewGuid();
        var mixedOrd = new OutboundOrder
        {
            Id = mixedOrdId,
            ClientId = f.ClientId,
            FacilityId = f.FacId,
            OrderNumber = "C01-MIXED-ZONE",
            CustomerName = "Cust Mixed",
            Priority = 3,
            Status = OutboundOrderStatus.Allocated
        };
        mixedOrd.Lines.Add(new OutboundOrderLine { Id = mixedLnId, OutboundOrderId = mixedOrdId, ItemId = f.AmbientItemId, LineNumber = 1, QuantityOrdered = 15m, QuantityAllocated = 15m, Status = OutboundOrderLineStatus.Allocated });
        mixedOrd.Allocations.Add(new InventoryAllocation { ClientId = f.ClientId, FacilityId = f.FacId, OutboundOrderId = mixedOrdId, OutboundOrderLineId = mixedLnId, StockOnHandId = stA.Id, LocationId = f.FwdLocAId, ItemId = f.AmbientItemId, QuantityRequested = 10m, QuantityAllocated = 10m, Status = AllocationStatus.Allocated });
        mixedOrd.Allocations.Add(new InventoryAllocation { ClientId = f.ClientId, FacilityId = f.FacId, OutboundOrderId = mixedOrdId, OutboundOrderLineId = mixedLnId, StockOnHandId = stB.Id, LocationId = f.FwdLocBId, ItemId = f.AmbientItemId, QuantityRequested = 5m, QuantityAllocated = 5m, Status = AllocationStatus.Allocated });

        // Second order strictly in Zone B (priority = 1)
        var singleZoneOrdId = Guid.NewGuid();
        var singleZoneLnId = Guid.NewGuid();
        var singleZoneOrd = new OutboundOrder
        {
            Id = singleZoneOrdId,
            ClientId = f.ClientId,
            FacilityId = f.FacId,
            OrderNumber = "C01-SINGLE-ZB",
            CustomerName = "Cust ZoneB",
            Priority = 1,
            Status = OutboundOrderStatus.Allocated
        };
        singleZoneOrd.Lines.Add(new OutboundOrderLine { Id = singleZoneLnId, OutboundOrderId = singleZoneOrdId, ItemId = f.AmbientItemId, LineNumber = 1, QuantityOrdered = 10m, QuantityAllocated = 10m, Status = OutboundOrderLineStatus.Allocated });
        singleZoneOrd.Allocations.Add(new InventoryAllocation { ClientId = f.ClientId, FacilityId = f.FacId, OutboundOrderId = singleZoneOrdId, OutboundOrderLineId = singleZoneLnId, StockOnHandId = stB.Id, LocationId = f.FwdLocBId, ItemId = f.AmbientItemId, QuantityRequested = 10m, QuantityAllocated = 10m, Status = AllocationStatus.Allocated });

        f.Db.OutboundOrders.AddRange(mixedOrd, singleZoneOrd);
        await f.Db.SaveChangesAsync();

        var outboundAuth = new OutboundOperationalAuthorization(f.Db, f.AdminCtx, new TestTenantProvider { BypassTenantFilter = true });
        var genHandler = new GeneratePickWaveCommandHandler(
            new PickWaveGenerator(f.Db, new PickTaskGenerator(f.Db, NullLogger<PickTaskGenerator>.Instance), new SerpentineRouteOptimizer(NullLogger<SerpentineRouteOptimizer>.Instance), NullLogger<PickWaveGenerator>.Instance),
            f.Db, f.AdminCtx, outboundAuth);

        // 1. Explicitly requesting the mixed-zone order MUST be rejected (cannot sneak in via first allocation!)
        await Assert.ThrowsAsync<ValidationException>(() =>
            genHandler.Handle(new GeneratePickWaveCommand(new PickWaveGenerationRequest
            {
                ClientId = f.ClientId,
                FacilityId = f.FacId,
                WaveType = PickWaveType.BatchPick,
                OrderIds = [mixedOrdId]
            }), CancellationToken.None));

        // 2. Automatic wave generation skips the internally mixed order, waves ONLY the single-zone order, and auto-releases with durable ReleasedByUserId
        var autoWave = await genHandler.Handle(new GeneratePickWaveCommand(new PickWaveGenerationRequest
        {
            ClientId = f.ClientId,
            FacilityId = f.FacId,
            WaveType = PickWaveType.BatchPick
        }), CancellationToken.None);

        Assert.Equal(PickWaveStatus.Released, autoWave.Status);
        Assert.Equal(f.AdminId, autoWave.ReleasedByUserId);
        Assert.NotNull(autoWave.ReleasedAtUtc);
        Assert.Single(autoWave.WaveOrders);
        Assert.Equal(singleZoneOrdId, autoWave.WaveOrders[0].OutboundOrderId);
        Assert.Single(autoWave.Tasks);
        Assert.Equal(f.FwdLocBId, autoWave.Tasks[0].SourceLocationId);

        var dbWave = await f.Db.PickWaves.AsNoTracking().SingleAsync(w => w.Id == autoWave.Id);
        Assert.Equal(f.AdminId, dbWave.ReleasedByUserId);
        Assert.Equal(f.AdminId, dbWave.UpdatedBy);
    }

    [Fact]
    public async Task C01_MixedTemperature_MultiAllocationOrder_And_DirectTaskGroupingValidator_FailClosed()
    {
        var f = await CreateFixtureAsync();
        var policySvc = new Mdm25PolicyMasterService(f.Db, new PolicyMasterAuthorization(f.Db, f.AdminCtx));

        var tempPolicyDto = await policySvc.CreateWavePolicyAsync(new CreateWavePolicyRequest(
            f.ClientId,
            f.FacId,
            "Strict ByTempClass Policy",
            DefaultWaveType: PickWaveType.BatchPick,
            GroupingCriteria: WaveGroupingCriteria.ByTempClass,
            AutoReleaseOnCreate: false), CancellationToken.None);

        var stAmb = new StockOnHand { ClientId = f.ClientId, FacilityId = f.FacId, LocationId = f.FwdLocAId, ItemId = f.AmbientItemId, QtyAllocated = 5m };
        var stFrz = new StockOnHand { ClientId = f.ClientId, FacilityId = f.FacId, LocationId = f.FwdLocAId, ItemId = f.FrozenItemId, QtyAllocated = 5m };
        f.Db.StockOnHand.AddRange(stAmb, stFrz);

        // Single order in a single zone (Zone A), but spanning Ambient + Frozen items!
        var mixedTempOrdId = Guid.NewGuid();
        var lnAmbId = Guid.NewGuid();
        var lnFrzId = Guid.NewGuid();
        var mixedTempOrd = new OutboundOrder
        {
            Id = mixedTempOrdId,
            ClientId = f.ClientId,
            FacilityId = f.FacId,
            OrderNumber = "C01-MIXED-TEMP",
            CustomerName = "Cust Mixed Temp",
            Status = OutboundOrderStatus.Allocated
        };
        mixedTempOrd.Lines.Add(new OutboundOrderLine { Id = lnAmbId, OutboundOrderId = mixedTempOrdId, ItemId = f.AmbientItemId, LineNumber = 1, QuantityOrdered = 5m, QuantityAllocated = 5m, Status = OutboundOrderLineStatus.Allocated });
        mixedTempOrd.Lines.Add(new OutboundOrderLine { Id = lnFrzId, OutboundOrderId = mixedTempOrdId, ItemId = f.FrozenItemId, LineNumber = 2, QuantityOrdered = 5m, QuantityAllocated = 5m, Status = OutboundOrderLineStatus.Allocated });
        mixedTempOrd.Allocations.Add(new InventoryAllocation { ClientId = f.ClientId, FacilityId = f.FacId, OutboundOrderId = mixedTempOrdId, OutboundOrderLineId = lnAmbId, StockOnHandId = stAmb.Id, LocationId = f.FwdLocAId, ItemId = f.AmbientItemId, QuantityRequested = 5m, QuantityAllocated = 5m, Status = AllocationStatus.Allocated });
        mixedTempOrd.Allocations.Add(new InventoryAllocation { ClientId = f.ClientId, FacilityId = f.FacId, OutboundOrderId = mixedTempOrdId, OutboundOrderLineId = lnFrzId, StockOnHandId = stFrz.Id, LocationId = f.FwdLocAId, ItemId = f.FrozenItemId, QuantityRequested = 5m, QuantityAllocated = 5m, Status = AllocationStatus.Allocated });
        f.Db.OutboundOrders.Add(mixedTempOrd);
        await f.Db.SaveChangesAsync();

        var outboundAuth = new OutboundOperationalAuthorization(f.Db, f.AdminCtx, new TestTenantProvider { BypassTenantFilter = true });
        var genHandler = new GeneratePickWaveCommandHandler(
            new PickWaveGenerator(f.Db, new PickTaskGenerator(f.Db, NullLogger<PickTaskGenerator>.Instance), new SerpentineRouteOptimizer(NullLogger<SerpentineRouteOptimizer>.Instance), NullLogger<PickWaveGenerator>.Instance),
            f.Db, f.AdminCtx, outboundAuth);

        // Both explicit and automatic generation MUST reject when the only candidate order has mixed temperatures
        await Assert.ThrowsAsync<ValidationException>(() =>
            genHandler.Handle(new GeneratePickWaveCommand(new PickWaveGenerationRequest
            {
                ClientId = f.ClientId,
                FacilityId = f.FacId,
                WaveType = PickWaveType.BatchPick,
                OrderIds = [mixedTempOrdId]
            }), CancellationToken.None));

        await Assert.ThrowsAsync<ValidationException>(() =>
            genHandler.Handle(new GeneratePickWaveCommand(new PickWaveGenerationRequest
            {
                ClientId = f.ClientId,
                FacilityId = f.FacId,
                WaveType = PickWaveType.BatchPick
            }), CancellationToken.None));

        // Direct shared WavePolicyValidator check against mixed-task aggregate (ByZoneAndTempClass)
        var policyEntity = await f.Db.WavePolicies.AsNoTracking().SingleAsync(p => p.Id == tempPolicyDto.Id);
        policyEntity.GroupingCriteria = WaveGroupingCriteria.ByZoneAndTempClass;

        var ambItem = await f.Db.Items.AsNoTracking().SingleAsync(i => i.Id == f.AmbientItemId);
        var frzItem = await f.Db.Items.AsNoTracking().SingleAsync(i => i.Id == f.FrozenItemId);
        var locA = await f.Db.Locations.AsNoTracking().SingleAsync(l => l.Id == f.FwdLocAId);

        var syntheticWave = new PickWave
        {
            ClientId = f.ClientId,
            FacilityId = f.FacId,
            WaveNumber = "WAVE-SYNTH-MIX",
            WaveType = PickWaveType.BatchPick
        };
        syntheticWave.WaveOrders.Add(new PickWaveOrder { PickWaveId = syntheticWave.Id, OutboundOrderId = mixedTempOrdId, SequenceNumber = 1, OutboundOrder = mixedTempOrd });
        syntheticWave.Tasks.Add(new PickTask { PickWaveId = syntheticWave.Id, OutboundOrderId = mixedTempOrdId, OutboundOrderLineId = lnAmbId, SourceLocationId = locA.Id, SourceLocation = locA, ItemId = ambItem.Id, Item = ambItem, QuantityToPick = 5m });
        syntheticWave.Tasks.Add(new PickTask { PickWaveId = syntheticWave.Id, OutboundOrderId = mixedTempOrdId, OutboundOrderLineId = lnFrzId, SourceLocationId = locA.Id, SourceLocation = locA, ItemId = frzItem.Id, Item = frzItem, QuantityToPick = 5m });

        Assert.Throws<ValidationException>(() => WavePolicyValidator.ValidateWaveForPolicy(syntheticWave, policyEntity, DateTime.UtcNow));
    }

    [Fact]
    public async Task C01_GroupingPolicyChangesBetweenPlanningAndManualRelease_RejectsMixedWave_And_PersistsSupervisorAttribution()
    {
        var f = await CreateFixtureAsync();
        var policySvc = new Mdm25PolicyMasterService(f.Db, new PolicyMasterAuthorization(f.Db, f.AdminCtx));

        // Plan wave while GroupingCriteria == None
        var wavePolicy = await policySvc.CreateWavePolicyAsync(new CreateWavePolicyRequest(
            f.ClientId,
            f.FacId,
            "Mutable Grouping Policy",
            DefaultWaveType: PickWaveType.BatchPick,
            GroupingCriteria: WaveGroupingCriteria.None,
            AutoReleaseOnCreate: false), CancellationToken.None);

        var stA = new StockOnHand { ClientId = f.ClientId, FacilityId = f.FacId, LocationId = f.FwdLocAId, ItemId = f.AmbientItemId, QtyAllocated = 4m };
        var stB = new StockOnHand { ClientId = f.ClientId, FacilityId = f.FacId, LocationId = f.FwdLocBId, ItemId = f.FrozenItemId, QtyAllocated = 6m };
        f.Db.StockOnHand.AddRange(stA, stB);

        var ord1Id = Guid.NewGuid();
        var ln1Id = Guid.NewGuid();
        var ord1 = new OutboundOrder { Id = ord1Id, ClientId = f.ClientId, FacilityId = f.FacId, OrderNumber = "C01-REL-1", CustomerName = "C1", Status = OutboundOrderStatus.Allocated };
        ord1.Lines.Add(new OutboundOrderLine { Id = ln1Id, OutboundOrderId = ord1Id, ItemId = f.AmbientItemId, LineNumber = 1, QuantityOrdered = 4m, QuantityAllocated = 4m, Status = OutboundOrderLineStatus.Allocated });
        ord1.Allocations.Add(new InventoryAllocation { ClientId = f.ClientId, FacilityId = f.FacId, OutboundOrderId = ord1Id, OutboundOrderLineId = ln1Id, StockOnHandId = stA.Id, LocationId = f.FwdLocAId, ItemId = f.AmbientItemId, QuantityRequested = 4m, QuantityAllocated = 4m, Status = AllocationStatus.Allocated });

        var ord2Id = Guid.NewGuid();
        var ln2Id = Guid.NewGuid();
        var ord2 = new OutboundOrder { Id = ord2Id, ClientId = f.ClientId, FacilityId = f.FacId, OrderNumber = "C01-REL-2", CustomerName = "C2", Status = OutboundOrderStatus.Allocated };
        ord2.Lines.Add(new OutboundOrderLine { Id = ln2Id, OutboundOrderId = ord2Id, ItemId = f.FrozenItemId, LineNumber = 1, QuantityOrdered = 6m, QuantityAllocated = 6m, Status = OutboundOrderLineStatus.Allocated });
        ord2.Allocations.Add(new InventoryAllocation { ClientId = f.ClientId, FacilityId = f.FacId, OutboundOrderId = ord2Id, OutboundOrderLineId = ln2Id, StockOnHandId = stB.Id, LocationId = f.FwdLocBId, ItemId = f.FrozenItemId, QuantityRequested = 6m, QuantityAllocated = 6m, Status = AllocationStatus.Allocated });

        f.Db.OutboundOrders.AddRange(ord1, ord2);
        await f.Db.SaveChangesAsync();

        var adminOutboundAuth = new OutboundOperationalAuthorization(f.Db, f.AdminCtx, new TestTenantProvider { BypassTenantFilter = true });
        var genHandler = new GeneratePickWaveCommandHandler(
            new PickWaveGenerator(f.Db, new PickTaskGenerator(f.Db, NullLogger<PickTaskGenerator>.Instance), new SerpentineRouteOptimizer(NullLogger<SerpentineRouteOptimizer>.Instance), NullLogger<PickWaveGenerator>.Instance),
            f.Db, f.AdminCtx, adminOutboundAuth);

        var planned = await genHandler.Handle(new GeneratePickWaveCommand(new PickWaveGenerationRequest
        {
            ClientId = f.ClientId,
            FacilityId = f.FacId,
            WaveType = PickWaveType.BatchPick
        }), CancellationToken.None);

        Assert.Equal(PickWaveStatus.Planning, planned.Status);
        Assert.Null(planned.ReleasedByUserId);
        Assert.Equal(2, planned.TasksCount);

        var supCtx = new TestCurrentUserContext
        {
            UserId = f.SupervisorId,
            FacilityId = f.FacId,
            UserType = UserType.Staff,
            PermissionsList = [Permissions.Outbound.WavesManage, Permissions.Outbound.View]
        };
        var supOutboundAuth = new OutboundOperationalAuthorization(f.Db, supCtx, new TestTenantProvider { BypassTenantFilter = true });
        var relHandler = new ReleasePickWaveCommandHandler(f.Db, supCtx, supOutboundAuth);

        // 1. Policy tightened to ByZone before release -> manual release MUST reject the mixed-zone wave!
        await policySvc.UpdateWavePolicyAsync(wavePolicy.Id, new UpdateWavePolicyRequest(
            "Tightened ByZone", PickWaveType.BatchPick, null, 20, null, null,
            WaveGroupingCriteria.ByZone, true, false, null, PickingMethod.Discrete, 100, DateTime.UtcNow.AddDays(-1), null), CancellationToken.None);
        await Assert.ThrowsAsync<ValidationException>(() => relHandler.Handle(new ReleasePickWaveCommand(planned.Id), CancellationToken.None));

        // 2. Policy tightened to ByTempClass before release -> manual release MUST reject the mixed-temp wave!
        await policySvc.UpdateWavePolicyAsync(wavePolicy.Id, new UpdateWavePolicyRequest(
            "Tightened ByTempClass", PickWaveType.BatchPick, null, 20, null, null,
            WaveGroupingCriteria.ByTempClass, true, false, null, PickingMethod.Discrete, 100, DateTime.UtcNow.AddDays(-1), null), CancellationToken.None);
        await Assert.ThrowsAsync<ValidationException>(() => relHandler.Handle(new ReleasePickWaveCommand(planned.Id), CancellationToken.None));

        // 3. Policy tightened to ByZoneAndTempClass before release -> manual release MUST reject!
        await policySvc.UpdateWavePolicyAsync(wavePolicy.Id, new UpdateWavePolicyRequest(
            "Tightened ByZoneAndTemp", PickWaveType.BatchPick, null, 20, null, null,
            WaveGroupingCriteria.ByZoneAndTempClass, true, false, null, PickingMethod.Discrete, 100, DateTime.UtcNow.AddDays(-1), null), CancellationToken.None);
        await Assert.ThrowsAsync<ValidationException>(() => relHandler.Handle(new ReleasePickWaveCommand(planned.Id), CancellationToken.None));

        // Verify wave remained in Planning with null ReleasedByUserId
        var stillPlanning = await f.Db.PickWaves.AsNoTracking().SingleAsync(w => w.Id == planned.Id);
        Assert.Equal(PickWaveStatus.Planning, stillPlanning.Status);
        Assert.Null(stillPlanning.ReleasedByUserId);

        // 4. Restore GroupingCriteria.None -> supervisor manual release succeeds and persists SupervisorId durably!
        await policySvc.UpdateWavePolicyAsync(wavePolicy.Id, new UpdateWavePolicyRequest(
            "Restored None", PickWaveType.BatchPick, null, 20, null, null,
            WaveGroupingCriteria.None, true, false, null, PickingMethod.Discrete, 100, DateTime.UtcNow.AddDays(-1), null), CancellationToken.None);

        var released = await relHandler.Handle(new ReleasePickWaveCommand(planned.Id), CancellationToken.None);
        Assert.Equal(PickWaveStatus.Released, released.Status);
        Assert.Equal(f.SupervisorId, released.ReleasedByUserId);
        Assert.NotNull(released.ReleasedAtUtc);

        var persistedWave = await f.Db.PickWaves.AsNoTracking().SingleAsync(w => w.Id == planned.Id);
        Assert.Equal(f.SupervisorId, persistedWave.ReleasedByUserId);
        Assert.Equal(f.SupervisorId, persistedWave.UpdatedBy);

        var queriedWave = await new GetPickWaveByIdQueryHandler(f.Db, supOutboundAuth).Handle(new GetPickWaveByIdQuery(planned.Id), CancellationToken.None);
        Assert.Equal(f.SupervisorId, queriedWave.ReleasedByUserId);
    }

    [Fact]
    public async Task C02_ReplenishmentCompletion_RejectsWhenPolicyItemOrCategoryApplicabilityChangesAfterTaskCreation()
    {
        var f = await CreateFixtureAsync();
        var policySvc = new Mdm25PolicyMasterService(f.Db, new PolicyMasterAuthorization(f.Db, f.AdminCtx));
        var replSvc = new ReplenishmentService(f.Db, f.AdminCtx);

        var catA = new ItemCategory { CategoryCode = "CAT-C02-A", NormalizedCategoryCode = "CAT-C02-A", CategoryName = "Category A", NormalizedCategoryName = "CATEGORY A", IsActive = true };
        var catB = new ItemCategory { CategoryCode = "CAT-C02-B", NormalizedCategoryCode = "CAT-C02-B", CategoryName = "Category B", NormalizedCategoryName = "CATEGORY B", IsActive = true };
        f.Db.ItemCategories.AddRange(catA, catB);
        await f.Db.SaveChangesAsync();

        var mapping = new ItemCategoryMapping { ItemId = f.AmbientItemId, CategoryId = catA.Id };
        f.Db.ItemCategoryMappings.Add(mapping);

        var reserveStock = new StockOnHand { ClientId = f.ClientId, FacilityId = f.FacId, LocationId = f.ResLocId, ItemId = f.AmbientItemId, QtyAvailable = 30m };
        var fwdStock = new StockOnHand { ClientId = f.ClientId, FacilityId = f.FacId, LocationId = f.FwdLocAId, ItemId = f.AmbientItemId, QtyAvailable = 2m };
        f.Db.StockOnHand.AddRange(reserveStock, fwdStock);
        await f.Db.SaveChangesAsync();

        // Create category-scoped replenishment policy for CatA
        var policy = await policySvc.CreateReplenishmentPolicyAsync(new CreateReplenishmentPolicyRequest(
            ClientId: f.ClientId,
            FacilityId: f.FacId,
            ItemCategoryId: catA.Id,
            ItemId: null,
            SourceZoneId: f.ResZoneId,
            DestinationZoneId: f.FwdZoneAId,
            Name: "C02 Category Replenishment Policy",
            MinForwardPickQty: 5m,
            MaxForwardPickQty: 20m,
            TriggerThresholdQty: 5m,
            ReplenishmentQty: 10m,
            RoundingStrategy: ReplenishmentRoundingStrategy.FixedQty,
            ExecutionMode: ReplenishmentExecutionMode.ManualApproval), CancellationToken.None);

        var tasks = await replSvc.EvaluateAndCreateTasksAsync(new EvaluateReplenishmentRequest(f.ClientId, f.FacId, f.AmbientItemId, f.FwdLocAId), CancellationToken.None);
        var task = Assert.Single(tasks, t => t.ItemId == f.AmbientItemId);
        await replSvc.ApproveTaskAsync(task.Id, CancellationToken.None);

        // 1. Policy ItemId updated to OtherItemId after task creation -> CompleteTaskAsync MUST reject!
        await policySvc.UpdateReplenishmentPolicyAsync(policy.Id, new UpdateReplenishmentPolicyRequest(
            ItemCategoryId: catA.Id,
            ItemId: f.OtherItemId,
            SourceZoneId: f.ResZoneId,
            DestinationZoneId: f.FwdZoneAId,
            Name: "C02 Narrowed To Other Item",
            MinForwardPickQty: 5m,
            MaxForwardPickQty: 20m,
            TriggerThresholdQty: 5m,
            ReplenishmentQty: 10m,
            RoundingStrategy: ReplenishmentRoundingStrategy.FixedQty,
            ExecutionMode: ReplenishmentExecutionMode.ManualApproval,
            Priority: 100,
            EffectiveFromUtc: DateTime.UtcNow.AddDays(-1),
            EffectiveToUtc: null), CancellationToken.None);

        await Assert.ThrowsAsync<InvalidDomainStateException>(() => replSvc.CompleteTaskAsync(task.Id, CancellationToken.None));
        Assert.Equal(30m, (await f.Db.StockOnHand.AsNoTracking().SingleAsync(s => s.Id == reserveStock.Id)).QtyAvailable);
        Assert.Equal(2m, (await f.Db.StockOnHand.AsNoTracking().SingleAsync(s => s.Id == fwdStock.Id)).QtyAvailable);

        // 2. Policy ItemCategoryId updated to CatB (which AmbientItem does NOT belong to) -> CompleteTaskAsync MUST reject!
        await policySvc.UpdateReplenishmentPolicyAsync(policy.Id, new UpdateReplenishmentPolicyRequest(
            ItemCategoryId: catB.Id,
            ItemId: null,
            SourceZoneId: f.ResZoneId,
            DestinationZoneId: f.FwdZoneAId,
            Name: "C02 Switched To CatB",
            MinForwardPickQty: 5m,
            MaxForwardPickQty: 20m,
            TriggerThresholdQty: 5m,
            ReplenishmentQty: 10m,
            RoundingStrategy: ReplenishmentRoundingStrategy.FixedQty,
            ExecutionMode: ReplenishmentExecutionMode.ManualApproval,
            Priority: 100,
            EffectiveFromUtc: DateTime.UtcNow.AddDays(-1),
            EffectiveToUtc: null), CancellationToken.None);

        await Assert.ThrowsAsync<InvalidDomainStateException>(() => replSvc.CompleteTaskAsync(task.Id, CancellationToken.None));

        // 3. Policy restored to CatA, but item unmapped from CatA -> CompleteTaskAsync MUST reject!
        await policySvc.UpdateReplenishmentPolicyAsync(policy.Id, new UpdateReplenishmentPolicyRequest(
            ItemCategoryId: catA.Id,
            ItemId: null,
            SourceZoneId: f.ResZoneId,
            DestinationZoneId: f.FwdZoneAId,
            Name: "C02 Restored CatA",
            MinForwardPickQty: 5m,
            MaxForwardPickQty: 20m,
            TriggerThresholdQty: 5m,
            ReplenishmentQty: 10m,
            RoundingStrategy: ReplenishmentRoundingStrategy.FixedQty,
            ExecutionMode: ReplenishmentExecutionMode.ManualApproval,
            Priority: 100,
            EffectiveFromUtc: DateTime.UtcNow.AddDays(-1),
            EffectiveToUtc: null), CancellationToken.None);

        f.Db.ItemCategoryMappings.Remove(mapping);
        await f.Db.SaveChangesAsync();

        await Assert.ThrowsAsync<InvalidDomainStateException>(() => replSvc.CompleteTaskAsync(task.Id, CancellationToken.None));
        Assert.Equal(30m, (await f.Db.StockOnHand.AsNoTracking().SingleAsync(s => s.Id == reserveStock.Id)).QtyAvailable);
        Assert.Equal(2m, (await f.Db.StockOnHand.AsNoTracking().SingleAsync(s => s.Id == fwdStock.Id)).QtyAvailable);

        // 4. Restore category mapping -> CompleteTaskAsync succeeds and conserves exact inventory!
        f.Db.ItemCategoryMappings.Add(new ItemCategoryMapping { ItemId = f.AmbientItemId, CategoryId = catA.Id });
        await f.Db.SaveChangesAsync();

        var completed = await replSvc.CompleteTaskAsync(task.Id, CancellationToken.None);
        Assert.Equal(ReplenishmentTaskStatus.Completed, completed.Status);
        Assert.Equal(10m, completed.ExecutedQty);
        Assert.Equal(20m, (await f.Db.StockOnHand.AsNoTracking().SingleAsync(s => s.Id == reserveStock.Id)).QtyAvailable);
        Assert.Equal(12m, (await f.Db.StockOnHand.AsNoTracking().SingleAsync(s => s.Id == fwdStock.Id)).QtyAvailable);
    }
}
