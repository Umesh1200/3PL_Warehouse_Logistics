using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using MediatR;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.Tokens;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Application.Common.Services;
using Warehouse3PL.Application.Features.CycleCounts.Commands.CreateCycleCount;
using Warehouse3PL.Application.Features.CycleCounts.Commands.ReconcileCycleCount;
using Warehouse3PL.Application.Features.CycleCounts.Commands.RecordCycleCountItems;
using Warehouse3PL.Application.Features.CycleCounts.Commands.RequestCycleCountRecount;
using Warehouse3PL.Application.Features.CycleCounts.Queries;
using Warehouse3PL.Application.Features.Outbound.Picking.Commands;
using Warehouse3PL.Application.Features.WarehouseMaster;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Inventory;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure.Authentication;
using Warehouse3PL.Infrastructure.Authorization;
using Warehouse3PL.Infrastructure.Persistence;
using Warehouse3PL.Infrastructure.Services;
using Warehouse3PL.Infrastructure.Services.Inventory;
using Warehouse3PL.Infrastructure.Services.Picking;
using Warehouse3PL.UnitTests.Common;
using Warehouse3PL.WebApi.Controllers;
using Warehouse3PL.WebApi.Middleware;
using Xunit;

namespace Warehouse3PL.UnitTests.Wms;

public sealed class Mdm25RemediationR01ToR04Tests
{
    private const string JwtSecret = "Nexus3PL-Mdm25-R01R04-Verification-Key-2026-Strong!";
    private const string JwtIssuer = "nexus3pl-mdm25-r01r04";
    private const string JwtAudience = "nexus3pl-mdm25-r01r04-api";

    private sealed record Fixture(
        ApplicationDbContext Db,
        TestCurrentUserContext AdminCtx,
        Guid FacAId,
        Guid FacBId,
        Guid ClientAId,
        Guid ClientBId,
        Guid AdminId,
        Guid StaffFacAId,
        Guid StaffFacBId,
        Guid SupervisorFacAId,
        Guid ClientUserId,
        Guid ItemAId,
        Guid ItemBId,
        Guid FwdZoneAId,
        Guid ResZoneAId,
        Guid FwdLocA1Id,
        Guid FwdLocA2Id,
        Guid ResLocAId,
        Guid ZoneBId,
        Guid LocBId);

    private static async Task<Fixture> CreateFixtureAsync(string? dbName = null)
    {
        dbName ??= $"mdm25_r01r04_{Guid.NewGuid():N}";
        var facAId = Guid.NewGuid();
        var facBId = Guid.NewGuid();
        var clientAId = Guid.NewGuid();
        var clientBId = Guid.NewGuid();
        var adminId = Guid.NewGuid();
        var staffFacAId = Guid.NewGuid();
        var staffFacBId = Guid.NewGuid();
        var supervisorFacAId = Guid.NewGuid();
        var clientUserId = Guid.NewGuid();
        var itemAId = Guid.NewGuid();
        var itemBId = Guid.NewGuid();

        var adminCtx = new TestCurrentUserContext
        {
            UserId = adminId,
            FacilityId = facAId,
            UserType = UserType.Staff,
            RolesList = [SystemRoles.SuperAdmin],
            PermissionsList = Permissions.GetAllPermissions().ToList()
        };

        var db = TestDbContextFactory.Create(new TestTenantProvider { BypassTenantFilter = true }, adminCtx, dbName);

        db.Facilities.AddRange(
            new Facility { Id = facAId, FacilityCode = "FAC-A", Name = "Facility A", IsActive = true },
            new Facility { Id = facBId, FacilityCode = "FAC-B", Name = "Facility B", IsActive = true });

        db.Clients.AddRange(
            new Client { Id = clientAId, AccountCode = "CL-A", NormalizedAccountCode = "CL-A", CompanyName = "Client A", Currency = "USD", Status = ClientStatus.Active },
            new Client { Id = clientBId, AccountCode = "CL-B", NormalizedAccountCode = "CL-B", CompanyName = "Client B", Currency = "USD", Status = ClientStatus.Active });

        db.ClientFacilityAccesses.AddRange(
            new ClientFacilityAccess { ClientId = clientAId, FacilityId = facAId, Status = FacilityAccessStatus.Active },
            new ClientFacilityAccess { ClientId = clientBId, FacilityId = facAId, Status = FacilityAccessStatus.Active },
            new ClientFacilityAccess { ClientId = clientAId, FacilityId = facBId, Status = FacilityAccessStatus.Active });

        db.Users.AddRange(
            new User { Id = adminId, Email = "admin@r01.local", FirstName = "Admin", LastName = "User", PasswordHash = "h", UserType = UserType.Staff, AssignedFacilityId = facAId, Status = UserStatus.Active },
            new User { Id = staffFacAId, Email = "staffa@r01.local", FirstName = "Staff", LastName = "A", PasswordHash = "h", UserType = UserType.Staff, AssignedFacilityId = facAId, Status = UserStatus.Active },
            new User { Id = staffFacBId, Email = "staffb@r01.local", FirstName = "Staff", LastName = "B", PasswordHash = "h", UserType = UserType.Staff, AssignedFacilityId = facBId, Status = UserStatus.Active },
            new User { Id = supervisorFacAId, Email = "supa@r01.local", FirstName = "Sup", LastName = "A", PasswordHash = "h", UserType = UserType.Staff, AssignedFacilityId = facAId, Status = UserStatus.Active },
            new User { Id = clientUserId, Email = "client@r01.local", FirstName = "Client", LastName = "A", PasswordHash = "h", UserType = UserType.Client, ClientId = clientAId, Status = UserStatus.Active });

        var superRole = new Role { RoleName = SystemRoles.SuperAdmin, IsSystemRole = true };
        var opsRole = new Role { RoleName = "OpsStaff", IsSystemRole = true };
        var supRole = new Role { RoleName = "OpsSupervisor", IsSystemRole = true };
        var clientRole = new Role { RoleName = SystemRoles.ClientAdmin, IsSystemRole = true };
        db.Roles.AddRange(superRole, opsRole, supRole, clientRole);
        await db.SaveChangesAsync();

        foreach (var perm in Permissions.GetAllPermissions())
        {
            db.RolePermissions.Add(new RolePermission { RoleId = superRole.Id, PermissionKey = perm, AccessLevel = AccessLevel.Admin });
        }

        db.RolePermissions.AddRange(
            new RolePermission { RoleId = opsRole.Id, PermissionKey = Permissions.Inventory.View, AccessLevel = AccessLevel.Read },
            new RolePermission { RoleId = opsRole.Id, PermissionKey = Permissions.Inventory.Count, AccessLevel = AccessLevel.Write },
            new RolePermission { RoleId = opsRole.Id, PermissionKey = Permissions.Inventory.Transfer, AccessLevel = AccessLevel.Write },
            new RolePermission { RoleId = supRole.Id, PermissionKey = Permissions.Inventory.View, AccessLevel = AccessLevel.Read },
            new RolePermission { RoleId = supRole.Id, PermissionKey = Permissions.Inventory.Count, AccessLevel = AccessLevel.Write },
            new RolePermission { RoleId = supRole.Id, PermissionKey = Permissions.Inventory.Adjust, AccessLevel = AccessLevel.Write },
            new RolePermission { RoleId = supRole.Id, PermissionKey = Permissions.Outbound.WavesManage, AccessLevel = AccessLevel.Write },
            new RolePermission { RoleId = clientRole.Id, PermissionKey = Permissions.Inventory.View, AccessLevel = AccessLevel.Read });

        db.UserRoles.AddRange(
            new UserRole { UserId = adminId, RoleId = superRole.Id },
            new UserRole { UserId = staffFacAId, RoleId = opsRole.Id },
            new UserRole { UserId = staffFacBId, RoleId = opsRole.Id },
            new UserRole { UserId = supervisorFacAId, RoleId = supRole.Id },
            new UserRole { UserId = clientUserId, RoleId = clientRole.Id });

        var fwdZoneAId = Guid.NewGuid();
        var resZoneAId = Guid.NewGuid();
        var zoneBId = Guid.NewGuid();
        db.WarehouseZones.AddRange(
            new WarehouseZone { Id = fwdZoneAId, FacilityId = facAId, ZoneCode = "FWD-A", Name = "Forward A", ZoneType = WarehouseZoneType.PickFace, IsActive = true },
            new WarehouseZone { Id = resZoneAId, FacilityId = facAId, ZoneCode = "RES-A", Name = "Reserve A", ZoneType = WarehouseZoneType.BulkStorage, IsActive = true },
            new WarehouseZone { Id = zoneBId, FacilityId = facBId, ZoneCode = "FWD-B", Name = "Forward B", ZoneType = WarehouseZoneType.PickFace, IsActive = true });

        var fwdLocA1Id = Guid.NewGuid();
        var fwdLocA2Id = Guid.NewGuid();
        var resLocAId = Guid.NewGuid();
        var locBId = Guid.NewGuid();
        db.Locations.AddRange(
            new Location { Id = fwdLocA1Id, FacilityId = facAId, ZoneId = fwdZoneAId, LocationCode = "FA-01", Barcode = "FA-01", LocationType = LocationType.Bin, IsPickable = true, IsStorable = true, IsActive = true, Status = LocationStatus.Active, MaxWeightKg = 5000m, MaxVolumeCm3 = 5_000_000m },
            new Location { Id = fwdLocA2Id, FacilityId = facAId, ZoneId = fwdZoneAId, LocationCode = "FA-02", Barcode = "FA-02", LocationType = LocationType.Bin, IsPickable = true, IsStorable = true, IsActive = true, Status = LocationStatus.Active, MaxWeightKg = 5000m, MaxVolumeCm3 = 5_000_000m },
            new Location { Id = resLocAId, FacilityId = facAId, ZoneId = resZoneAId, LocationCode = "RA-01", Barcode = "RA-01", LocationType = LocationType.BulkFloor, IsPickable = false, IsStorable = true, IsActive = true, Status = LocationStatus.Active, MaxWeightKg = 5000m, MaxVolumeCm3 = 5_000_000m },
            new Location { Id = locBId, FacilityId = facBId, ZoneId = zoneBId, LocationCode = "FB-01", Barcode = "FB-01", LocationType = LocationType.Bin, IsPickable = true, IsStorable = true, IsActive = true, Status = LocationStatus.Active, MaxWeightKg = 5000m, MaxVolumeCm3 = 5_000_000m });

        db.Items.AddRange(
            new Item { Id = itemAId, ClientId = clientAId, Sku = "SKU-A", NormalizedSku = "SKU-A", Description = "Item A", StorageTempClass = StorageTempClass.Ambient, AbcVelocity = AbcVelocity.A, WeightKg = 1m, LengthCm = 10m, WidthCm = 10m, HeightCm = 10m, VolumeCm3 = 1000m, UnitPrice = 10m, Status = ItemStatus.Active },
            new Item { Id = itemBId, ClientId = clientAId, Sku = "SKU-B", NormalizedSku = "SKU-B", Description = "Item B", StorageTempClass = StorageTempClass.Ambient, AbcVelocity = AbcVelocity.B, WeightKg = 1m, LengthCm = 10m, WidthCm = 10m, HeightCm = 10m, VolumeCm3 = 1000m, UnitPrice = 10m, Status = ItemStatus.Active });

        await db.SaveChangesAsync();

        return new Fixture(
            db, adminCtx, facAId, facBId, clientAId, clientBId,
            adminId, staffFacAId, staffFacBId, supervisorFacAId, clientUserId,
            itemAId, itemBId, fwdZoneAId, resZoneAId, fwdLocA1Id, fwdLocA2Id, resLocAId, zoneBId, locBId);
    }

    [Fact]
    public async Task R01_CycleCount_Enforces_StaffFacilityScope_ClientProhibition_And_CrossFacilityRejection()
    {
        var f = await CreateFixtureAsync();
        f.Db.StockOnHand.AddRange(
            new StockOnHand { ClientId = f.ClientAId, FacilityId = f.FacAId, LocationId = f.FwdLocA1Id, ItemId = f.ItemAId, QtyAvailable = 10m },
            new StockOnHand { ClientId = f.ClientAId, FacilityId = f.FacBId, LocationId = f.LocBId, ItemId = f.ItemAId, QtyAvailable = 10m });
        await f.Db.SaveChangesAsync();

        var staffACtx = new TestCurrentUserContext { UserId = f.StaffFacAId, FacilityId = f.FacAId, UserType = UserType.Staff, PermissionsList = [Permissions.Inventory.View, Permissions.Inventory.Count] };
        var staffBCtx = new TestCurrentUserContext { UserId = f.StaffFacBId, FacilityId = f.FacBId, UserType = UserType.Staff, PermissionsList = [Permissions.Inventory.View, Permissions.Inventory.Count] };
        var clientCtx = new TestCurrentUserContext { UserId = f.ClientUserId, TenantId = f.ClientAId, UserType = UserType.Client, PermissionsList = [Permissions.Inventory.View] };

        var countA = await new CreateCycleCountCommandHandler(f.Db, currentUser: staffACtx).Handle(
            new CreateCycleCountCommand { FacilityId = f.FacAId, CountType = CycleCountType.AdHoc }, CancellationToken.None);
        var countB = await new CreateCycleCountCommandHandler(f.Db, currentUser: staffBCtx).Handle(
            new CreateCycleCountCommand { FacilityId = f.FacBId, CountType = CycleCountType.AdHoc }, CancellationToken.None);

        // Staff A omitting facilityId filter only sees Facility A counts (never Facility B)
        var listForStaffA = await new GetCycleCountsQueryHandler(f.Db, staffACtx).Handle(new GetCycleCountsQuery(), CancellationToken.None);
        Assert.Single(listForStaffA, c => c.Id == countA.Id);
        Assert.DoesNotContain(listForStaffA, c => c.Id == countB.Id);

        // Staff A cannot read or mutate Facility B count
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            new GetCycleCountByIdQueryHandler(f.Db, staffACtx).Handle(new GetCycleCountByIdQuery(countB.Id), CancellationToken.None));
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            new CreateCycleCountCommandHandler(f.Db, currentUser: staffACtx).Handle(new CreateCycleCountCommand { FacilityId = f.FacBId }, CancellationToken.None));

        // ClientUser is explicitly prohibited from facility-wide cycle counts
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            new GetCycleCountsQueryHandler(f.Db, clientCtx).Handle(new GetCycleCountsQuery(), CancellationToken.None));
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            new GetCycleCountByIdQueryHandler(f.Db, clientCtx).Handle(new GetCycleCountByIdQuery(countA.Id), CancellationToken.None));
    }

    [Fact]
    public async Task R02_CycleCount_RejectsContradictoryConfig_ProtectsSnapshot_BlocksSelfApprovalAndClamping()
    {
        var f = await CreateFixtureAsync();
        var policySvc = new Mdm25PolicyMasterService(f.Db, new PolicyMasterAuthorization(f.Db, f.AdminCtx));

        // Contradictory RequireSupervisorApproval + AllowAutoReconcileWithinTolerance rejected
        await Assert.ThrowsAsync<ValidationException>(() =>
            policySvc.CreateCycleCountPolicyAsync(new CreateCycleCountPolicyRequest(
                ClientId: f.ClientAId,
                FacilityId: f.FacAId,
                ZoneId: f.FwdZoneAId,
                ItemCategoryId: null,
                ItemId: f.ItemAId,
                Name: "Contradictory Policy",
                RequireSupervisorApproval: true,
                AllowAutoReconcileWithinTolerance: true), CancellationToken.None));

        // Create strict policy with RequireSupervisorApproval = true, RecountThresholdQty = 2
        var strictPolicy = await policySvc.CreateCycleCountPolicyAsync(new CreateCycleCountPolicyRequest(
            ClientId: f.ClientAId,
            FacilityId: f.FacAId,
            ZoneId: f.FwdZoneAId,
            ItemCategoryId: null,
            ItemId: f.ItemAId,
            Name: "Strict Policy",
            RecountThresholdQty: 2m,
            MaxRecountAttempts: 1,
            RequireSupervisorApproval: true,
            AllowAutoReconcileWithinTolerance: false), CancellationToken.None);

        var stock = new StockOnHand
        {
            ClientId = f.ClientAId,
            FacilityId = f.FacAId,
            LocationId = f.FwdLocA1Id,
            ItemId = f.ItemAId,
            QtyAvailable = 4m,
            QtyAllocated = 6m // TotalQuantity = 10m; only 4m is available!
        };
        f.Db.StockOnHand.Add(stock);
        await f.Db.SaveChangesAsync();

        var created = await new CreateCycleCountCommandHandler(f.Db, policySvc, f.AdminCtx).Handle(
            new CreateCycleCountCommand { FacilityId = f.FacAId, ZoneId = f.FwdZoneAId, CountType = CycleCountType.AdHoc }, CancellationToken.None);

        // Mutate the policy AFTER count is open to weaken it (RequireSupervisorApproval = false, AllowAutoReconcileWithinTolerance = true)
        await policySvc.UpdateCycleCountPolicyAsync(strictPolicy.Id, new UpdateCycleCountPolicyRequest(
            ZoneId: f.FwdZoneAId,
            ItemCategoryId: null,
            ItemId: f.ItemAId,
            Name: "Weakened Policy",
            CountType: null,
            AbcClassACountIntervalDays: 30,
            AbcClassBCountIntervalDays: 90,
            AbcClassCCountIntervalDays: 180,
            RequireBlindCount: false,
            AbsoluteQtyTolerance: 10m,
            PercentageTolerance: 100m,
            ToleranceCombinationMode: CycleCountToleranceMode.EitherWithinTolerance,
            RecountThresholdQty: null,
            MaxRecountAttempts: 0,
            RequireSupervisorApproval: false,
            AllowAutoReconcileWithinTolerance: true,
            Priority: 100,
            EffectiveFromUtc: DateTime.UtcNow.AddDays(-1),
            EffectiveToUtc: null), CancellationToken.None);

        var itemId = created.Items[0].Id;

        // Duplicate observation IDs in same request rejected
        await Assert.ThrowsAsync<ValidationException>(() =>
            new RecordCycleCountItemsCommandHandler(f.Db, f.AdminCtx).Handle(
                new RecordCycleCountItemsCommand(created.Id, [new CountObservationDto(itemId, 10m), new CountObservationDto(itemId, 10m)]),
                CancellationToken.None));

        // Record count = 5 (variance = -5, exceeds snapshot RecountThresholdQty = 2 AND would consume allocated stock!)
        // Must NOT auto-reconcile because open count kept immutable snapshot!
        await new RecordCycleCountItemsCommandHandler(f.Db, f.AdminCtx).Handle(
            new RecordCycleCountItemsCommand(created.Id, [new CountObservationDto(itemId, 5m)]), CancellationToken.None);

        var midState = await new GetCycleCountByIdQueryHandler(f.Db, f.AdminCtx).Handle(new GetCycleCountByIdQuery(created.Id), CancellationToken.None);
        Assert.NotEqual(CycleCountStatus.Completed, midState.Status);
        Assert.True(midState.Items[0].RequiresRecount);

        // Recount with 5m (recount exhausted)
        await new RecordCycleCountItemsCommandHandler(f.Db, f.AdminCtx).Handle(
            new RecordCycleCountItemsCommand(created.Id, [new CountObservationDto(itemId, 5m)]), CancellationToken.None);

        // Even SuperAdmin CANNOT self-approve their own count when snapshot RequireSupervisorApproval == true!
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            new ReconcileCycleCountCommandHandler(f.Db, f.AdminCtx).Handle(new ReconcileCycleCountCommand(created.Id), CancellationToken.None));

        // Different supervisor tries to reconcile variance -5 against QtyAvailable = 4 (QtyAllocated = 6) -> MUST throw (no silent clamping!)
        var supCtx = new TestCurrentUserContext { UserId = f.SupervisorFacAId, FacilityId = f.FacAId, UserType = UserType.Staff, PermissionsList = [Permissions.Inventory.View, Permissions.Inventory.Adjust] };
        await Assert.ThrowsAsync<InvalidDomainStateException>(() =>
            new ReconcileCycleCountCommandHandler(f.Db, supCtx).Handle(new ReconcileCycleCountCommand(created.Id), CancellationToken.None));
    }

    [Fact]
    public async Task R03_Replenishment_PreventsReserveOvercommitment_BoundsMaxQty_And_GuardsLocation()
    {
        var f = await CreateFixtureAsync();
        var policySvc = new Mdm25PolicyMasterService(f.Db, new PolicyMasterAuthorization(f.Db, f.AdminCtx));

        // Invalid FixedQty > MaxForwardPickQty rejected
        await Assert.ThrowsAsync<ValidationException>(() =>
            policySvc.CreateReplenishmentPolicyAsync(new CreateReplenishmentPolicyRequest(
                ClientId: f.ClientAId,
                FacilityId: f.FacAId,
                ItemCategoryId: null,
                ItemId: f.ItemAId,
                SourceZoneId: f.ResZoneAId,
                DestinationZoneId: f.FwdZoneAId,
                Name: "Invalid Fixed",
                MinForwardPickQty: 2m,
                MaxForwardPickQty: 10m,
                TriggerThresholdQty: 5m,
                ReplenishmentQty: 15m,
                RoundingStrategy: ReplenishmentRoundingStrategy.FixedQty), CancellationToken.None));

        await policySvc.CreateReplenishmentPolicyAsync(new CreateReplenishmentPolicyRequest(
            ClientId: f.ClientAId,
            FacilityId: f.FacAId,
            ItemCategoryId: null,
            ItemId: f.ItemAId,
            SourceZoneId: f.ResZoneAId,
            DestinationZoneId: f.FwdZoneAId,
            Name: "Multi-Dest Repl",
            MinForwardPickQty: 2m,
            MaxForwardPickQty: 10m,
            TriggerThresholdQty: 5m,
            RoundingStrategy: ReplenishmentRoundingStrategy.ExactToMax,
            ExecutionMode: ReplenishmentExecutionMode.ManualApproval), CancellationToken.None);

        // Single reserve location has 15 units; two forward-pick locations (FA-01, FA-02) each have 0 units (each needs 10)
        f.Db.StockOnHand.Add(new StockOnHand
        {
            ClientId = f.ClientAId,
            FacilityId = f.FacAId,
            LocationId = f.ResLocAId,
            ItemId = f.ItemAId,
            QtyAvailable = 15m
        });
        await f.Db.SaveChangesAsync();

        var replSvc = new ReplenishmentService(f.Db, f.AdminCtx, new PolicyMasterAuthorization(f.Db, f.AdminCtx));
        var tasks = await replSvc.EvaluateAndCreateTasksAsync(new EvaluateReplenishmentRequest(f.ClientAId, f.FacAId, f.ItemAId), CancellationToken.None);

        Assert.Equal(2, tasks.Count);
        Assert.Equal(15m, tasks.Sum(t => t.RequestedQty)); // 10 + 5, NEVER overcommitted to 20!

        // Location deactivation guard blocks source & destination locations while open replenishment task exists
        await Assert.ThrowsAsync<DomainException>(() =>
            WarehouseInventoryDependencyGuard.EnsureLocationCanBeDeactivatedAsync(f.Db, f.FacAId, f.ResLocAId, "RA-01", LocationStatus.Inactive, CancellationToken.None));
        await Assert.ThrowsAsync<DomainException>(() =>
            WarehouseInventoryDependencyGuard.EnsureLocationCanBeDeactivatedAsync(f.Db, f.FacAId, f.FwdLocA1Id, "FA-01", LocationStatus.Inactive, CancellationToken.None));

        // Cancelled task cannot be completed
        await replSvc.CancelTaskAsync(tasks[1].Id, "Not needed", CancellationToken.None);
        await Assert.ThrowsAsync<InvalidDomainStateException>(() =>
            replSvc.CompleteTaskAsync(tasks[1].Id, CancellationToken.None));
    }

    [Fact]
    public async Task R04_WaveCutoffExplicitOrder_ZoneSegregation_And_CycleCountTypeAbcIntervals()
    {
        var f = await CreateFixtureAsync();
        var policySvc = new Mdm25PolicyMasterService(f.Db, new PolicyMasterAuthorization(f.Db, f.AdminCtx));

        // WavePolicy with ShippingCutoffTimeUtc and ByZone segregation
        await policySvc.CreateWavePolicyAsync(new CreateWavePolicyRequest(
            ClientId: f.ClientAId,
            FacilityId: f.FacAId,
            Name: "Cutoff & Zone Segregated Wave",
            DefaultWaveType: PickWaveType.BatchPick,
            GroupingCriteria: WaveGroupingCriteria.ByZone,
            ShippingCutoffTimeUtc: TimeSpan.FromHours(1)), CancellationToken.None);

        var stockId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var lineId = Guid.NewGuid();
        f.Db.StockOnHand.Add(new StockOnHand { Id = stockId, ClientId = f.ClientAId, FacilityId = f.FacAId, LocationId = f.FwdLocA1Id, ItemId = f.ItemAId, QtyAllocated = 5m });
        var lateOrder = new OutboundOrder
        {
            Id = orderId,
            ClientId = f.ClientAId,
            FacilityId = f.FacAId,
            OrderNumber = "LATE-ORD-1",
            CustomerName = "Cust",
            Status = OutboundOrderStatus.Allocated,
            RequiredShipDateUtc = DateTime.UtcNow.AddDays(5) // Past cutoff!
        };
        lateOrder.Lines.Add(new OutboundOrderLine { Id = lineId, OutboundOrderId = orderId, ItemId = f.ItemAId, LineNumber = 1, QuantityOrdered = 5m, QuantityAllocated = 5m, Status = OutboundOrderLineStatus.Allocated });
        lateOrder.Allocations.Add(new InventoryAllocation { ClientId = f.ClientAId, FacilityId = f.FacAId, OutboundOrderId = orderId, OutboundOrderLineId = lineId, StockOnHandId = stockId, LocationId = f.FwdLocA1Id, ItemId = f.ItemAId, QuantityRequested = 5m, QuantityAllocated = 5m, Status = AllocationStatus.Allocated });
        f.Db.OutboundOrders.Add(lateOrder);
        await f.Db.SaveChangesAsync();

        var genHandler = new GeneratePickWaveCommandHandler(
            new PickWaveGenerator(f.Db, new PickTaskGenerator(f.Db, NullLogger<PickTaskGenerator>.Instance), new SerpentineRouteOptimizer(NullLogger<SerpentineRouteOptimizer>.Instance), NullLogger<PickWaveGenerator>.Instance),
            f.Db,
            f.AdminCtx,
            new OutboundOperationalAuthorization(f.Db, f.AdminCtx, new TestTenantProvider { BypassTenantFilter = true }));

        // Explicit order past shipping cutoff MUST be rejected!
        await Assert.ThrowsAsync<ValidationException>(() =>
            genHandler.Handle(new GeneratePickWaveCommand(new PickWaveGenerationRequest
            {
                ClientId = f.ClientAId,
                FacilityId = f.FacAId,
                WaveType = PickWaveType.BatchPick,
                OrderIds = [orderId]
            }), CancellationToken.None));

        // CycleCountPolicy CountType specificity & ABC Class B interval
        await policySvc.CreateCycleCountPolicyAsync(new CreateCycleCountPolicyRequest(
            ClientId: f.ClientAId,
            FacilityId: f.FacAId,
            ZoneId: null,
            ItemCategoryId: null,
            ItemId: null,
            Name: "ABC Velocity Policy",
            CountType: CycleCountType.AbcVelocity,
            AbcClassACountIntervalDays: 30,
            AbcClassBCountIntervalDays: 60,
            AbcClassCCountIntervalDays: 120), CancellationToken.None);

        var resolvedAbc = await policySvc.ResolveEffectiveCycleCountPolicyAsync(f.FacAId, f.ClientAId, null, null, CancellationToken.None, CycleCountType.AbcVelocity);
        var resolvedAdHoc = await policySvc.ResolveEffectiveCycleCountPolicyAsync(f.FacAId, f.ClientAId, null, null, CancellationToken.None, CycleCountType.AdHoc);
        Assert.NotNull(resolvedAbc);
        Assert.Null(resolvedAdHoc);

        // Class B item counted 70 days ago (> 60-day B interval) IS included in AbcVelocity count!
        f.Db.StockOnHand.Add(new StockOnHand
        {
            ClientId = f.ClientAId,
            FacilityId = f.FacAId,
            LocationId = f.FwdLocA2Id,
            ItemId = f.ItemBId,
            QtyAvailable = 8m,
            LastCountedAt = DateTime.UtcNow.AddDays(-70)
        });
        await f.Db.SaveChangesAsync();

        var abcCount = await new CreateCycleCountCommandHandler(f.Db, policySvc, f.AdminCtx).Handle(
            new CreateCycleCountCommand { FacilityId = f.FacAId, CountType = CycleCountType.AbcVelocity }, CancellationToken.None);
        Assert.Contains(abcCount.Items, i => i.ItemId == f.ItemBId);
    }

    [Fact]
    public async Task R01_HttpCycleCounts_BlocksClient_BlocksCrossFacility_And_RejectsConflictingRouteBody()
    {
        var dbName = $"mdm25_r01_http_{Guid.NewGuid():N}";
        var f = await CreateFixtureAsync(dbName);

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Services.AddScoped<PolicyMasterAuthorization>();
        builder.Services.AddScoped<IMdm25PolicyMasterService, Mdm25PolicyMasterService>();
        builder.Services.AddScoped<ITenantProvider>(_ => new TestTenantProvider { BypassTenantFilter = true });
        builder.Services.AddSingleton<IDateTimeProvider, DateTimeProvider>();
        builder.Services.AddScoped<Warehouse3PL.Infrastructure.Persistence.Interceptors.AuditableEntityInterceptor>();
        builder.Services.AddDbContext<ApplicationDbContext>(o => o
            .UseInMemoryDatabase(dbName)
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning)));
        builder.Services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<ApplicationDbContext>());
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<ICurrentUserContext, CurrentUserContext>();
        builder.Services.AddScoped<IRequestHandler<GetCycleCountsQuery, IReadOnlyList<CycleCountDto>>, GetCycleCountsQueryHandler>();
        builder.Services.AddScoped<IRequestHandler<GetCycleCountByIdQuery, CycleCountDto>, GetCycleCountByIdQueryHandler>();
        builder.Services.AddScoped<IRequestHandler<CreateCycleCountCommand, CycleCountDto>, CreateCycleCountCommandHandler>();
        builder.Services.AddScoped<IRequestHandler<ReconcileCycleCountCommand, CycleCountDto>, ReconcileCycleCountCommandHandler>();
        builder.Services.AddMediatR(cfg => cfg.RegisterServicesFromAssembly(typeof(Mdm25RemediationR01ToR04Tests).Assembly));
        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(o =>
            {
                o.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = JwtIssuer,
                    ValidateAudience = true,
                    ValidAudience = JwtAudience,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtSecret)),
                    ValidateLifetime = true
                };
            });
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton<Microsoft.AspNetCore.Authorization.IAuthorizationPolicyProvider, PermissionPolicyProvider>();
        builder.Services.AddScoped<Microsoft.AspNetCore.Authorization.IAuthorizationHandler, PermissionAuthorizationHandler>();
        builder.Services.AddControllers().AddApplicationPart(typeof(CycleCountsController).Assembly);

        var app = builder.Build();
        app.UseMiddleware<ExceptionHandlingMiddleware>();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();

        try
        {
            var client = app.GetTestClient();

            // ClientUser -> 403 on GET /api/v1/cyclecounts
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
                IssueJwt(f.ClientUserId, UserType.Client, f.ClientAId, null, [Permissions.Inventory.View]));
            var clientResp = await client.GetAsync("/api/v1/cyclecounts");
            Assert.Equal(HttpStatusCode.Forbidden, clientResp.StatusCode);

            // Staff A trying to create count in Facility B -> 403
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
                IssueJwt(f.StaffFacAId, UserType.Staff, null, f.FacAId, [Permissions.Inventory.View, Permissions.Inventory.Count]));
            var crossFacResp = await client.PostAsJsonAsync("/api/v1/cyclecounts", new CreateCycleCountCommand { FacilityId = f.FacBId });
            Assert.Equal(HttpStatusCode.Forbidden, crossFacResp.StatusCode);

            // Staff A with conflicting X-Facility-Id header -> 403
            var reqMsg = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/cyclecounts?facilityId={f.FacAId}");
            reqMsg.Headers.Add("X-Facility-Id", f.FacBId.ToString());
            var headerConflictResp = await client.SendAsync(reqMsg);
            Assert.Equal(HttpStatusCode.Forbidden, headerConflictResp.StatusCode);

            // Supervisor with conflicting route vs body CycleCountId on /reconcile -> 400
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
                IssueJwt(f.SupervisorFacAId, UserType.Staff, null, f.FacAId, [Permissions.Inventory.Adjust]));
            var mismatchResp = await client.PostAsJsonAsync(
                $"/api/v1/cyclecounts/{Guid.NewGuid()}/reconcile",
                new ReconcileCycleCountCommand(Guid.NewGuid()));
            Assert.Equal(HttpStatusCode.BadRequest, mismatchResp.StatusCode);
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    private static string IssueJwt(Guid userId, UserType userType, Guid? clientId, Guid? facilityId, IEnumerable<string> permissions)
    {
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, userId.ToString()),
            new("user_type", userType.ToString())
        };
        if (clientId.HasValue) claims.Add(new("client_id", clientId.Value.ToString()));
        if (facilityId.HasValue) claims.Add(new("facility_id", facilityId.Value.ToString()));
        foreach (var p in permissions) claims.Add(new("permission", p));

        var creds = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtSecret)), SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(JwtIssuer, JwtAudience, claims, expires: DateTime.UtcNow.AddMinutes(15), signingCredentials: creds);
        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
