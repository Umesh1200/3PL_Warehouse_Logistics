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
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Application.Common.Services;
using Warehouse3PL.Application.Features.CycleCounts;
using Warehouse3PL.Application.Features.CycleCounts.Commands.CreateCycleCount;
using Warehouse3PL.Application.Features.CycleCounts.Commands.ReconcileCycleCount;
using Warehouse3PL.Application.Features.CycleCounts.Commands.RecordCycleCountItems;
using Warehouse3PL.Application.Features.CycleCounts.Queries;
using Warehouse3PL.Application.Features.Items;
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

public sealed class Mdm25WaveReplenishmentCycleCountTests
{
    private const string JwtSecret = "Nexus3PL-Mdm25-Unit-Security-Verification-Key-2026!";
    private const string JwtIssuer = "nexus3pl-mdm25-test";
    private const string JwtAudience = "nexus3pl-mdm25-api";

    private sealed record SeedState(
        ApplicationDbContext Db,
        TestCurrentUserContext StaffUser,
        Guid FacilityId,
        Guid ClientAId,
        Guid ClientBId,
        Guid StaffUserId,
        Guid SupervisorUserId,
        Guid ClientUserId,
        Guid DriverUserId,
        Guid ItemId,
        int CategoryId,
        Guid ForwardZoneId,
        Guid ReserveZoneId,
        Guid FreezerZoneId,
        Guid ForwardLocId,
        Guid ReserveLocId,
        Guid FreezerLocId);

    private static async Task<SeedState> CreateSeededAsync(string? dbName = null)
    {
        dbName ??= $"mdm25_{Guid.NewGuid():N}";
        var facId = Guid.NewGuid();
        var clientAId = Guid.NewGuid();
        var clientBId = Guid.NewGuid();
        var staffId = Guid.NewGuid();
        var supervisorId = Guid.NewGuid();
        var clientUserId = Guid.NewGuid();
        var driverUserId = Guid.NewGuid();
        var itemId = Guid.NewGuid();

        var tenant = new TestTenantProvider { BypassTenantFilter = true };
        var staffCtx = new TestCurrentUserContext
        {
            UserId = staffId,
            FacilityId = facId,
            UserType = UserType.Staff,
            RolesList = [SystemRoles.SuperAdmin],
            PermissionsList = Permissions.GetAllPermissions().ToList()
        };

        var db = TestDbContextFactory.Create(tenant, staffCtx, dbName);

        db.Facilities.Add(new Facility
        {
            Id = facId,
            FacilityCode = "FAC-25",
            Name = "MDM 2.5 Hub",
            IsActive = true
        });

        db.Clients.AddRange(
            new Client { Id = clientAId, AccountCode = "CLI-25A", NormalizedAccountCode = "CLI-25A", CompanyName = "Client 25 Alpha", Currency = "USD", Status = ClientStatus.Active },
            new Client { Id = clientBId, AccountCode = "CLI-25B", NormalizedAccountCode = "CLI-25B", CompanyName = "Client 25 Beta", Currency = "USD", Status = ClientStatus.Active });

        db.ClientFacilityAccesses.AddRange(
            new ClientFacilityAccess { ClientId = clientAId, FacilityId = facId, Status = FacilityAccessStatus.Active },
            new ClientFacilityAccess { ClientId = clientBId, FacilityId = facId, Status = FacilityAccessStatus.Active });

        db.Users.AddRange(
            new User { Id = staffId, Email = "staff25@nexus.local", FirstName = "Staff", LastName = "User", PasswordHash = "h", UserType = UserType.Staff, AssignedFacilityId = facId, Status = UserStatus.Active },
            new User { Id = supervisorId, Email = "sup25@nexus.local", FirstName = "Sup", LastName = "User", PasswordHash = "h", UserType = UserType.Staff, AssignedFacilityId = facId, Status = UserStatus.Active },
            new User { Id = clientUserId, Email = "client25@alpha.local", FirstName = "Client", LastName = "User", PasswordHash = "h", UserType = UserType.Client, ClientId = clientAId, Status = UserStatus.Active },
            new User { Id = driverUserId, Email = "driver25@nexus.local", FirstName = "Driver", LastName = "User", PasswordHash = "h", UserType = UserType.Driver, Status = UserStatus.Active });

        var superRole = new Role { RoleName = SystemRoles.SuperAdmin, IsSystemRole = true };
        var counterRole = new Role { RoleName = "Counter", IsSystemRole = true };
        var supervisorRole = new Role { RoleName = "Supervisor", IsSystemRole = true };
        db.Roles.AddRange(superRole, counterRole, supervisorRole);
        await db.SaveChangesAsync();
        foreach (var perm in Permissions.GetAllPermissions())
        {
            db.RolePermissions.Add(new RolePermission { RoleId = superRole.Id, PermissionKey = perm, AccessLevel = AccessLevel.Admin });
        }
        db.RolePermissions.AddRange(
            new RolePermission { RoleId = counterRole.Id, PermissionKey = Permissions.Inventory.View, AccessLevel = AccessLevel.Read },
            new RolePermission { RoleId = counterRole.Id, PermissionKey = Permissions.Inventory.Count, AccessLevel = AccessLevel.Write },
            new RolePermission { RoleId = supervisorRole.Id, PermissionKey = Permissions.Inventory.View, AccessLevel = AccessLevel.Read },
            new RolePermission { RoleId = supervisorRole.Id, PermissionKey = Permissions.Inventory.Count, AccessLevel = AccessLevel.Write },
            new RolePermission { RoleId = supervisorRole.Id, PermissionKey = Permissions.Inventory.Adjust, AccessLevel = AccessLevel.Write });
        db.UserRoles.AddRange(
            new UserRole { UserId = staffId, RoleId = superRole.Id },
            new UserRole { UserId = supervisorId, RoleId = supervisorRole.Id });

        var fwdZoneId = Guid.NewGuid();
        var resZoneId = Guid.NewGuid();
        var frzZoneId = Guid.NewGuid();
        db.WarehouseZones.AddRange(
            new WarehouseZone { Id = fwdZoneId, FacilityId = facId, ZoneCode = "FWD-A", Name = "Forward Pick", ZoneType = WarehouseZoneType.PickFace, IsActive = true },
            new WarehouseZone { Id = resZoneId, FacilityId = facId, ZoneCode = "RES-A", Name = "Reserve Bulk", ZoneType = WarehouseZoneType.BulkStorage, IsActive = true },
            new WarehouseZone { Id = frzZoneId, FacilityId = facId, ZoneCode = "FRZ-A", Name = "Freezer", ZoneType = WarehouseZoneType.ColdStorage, TempMinC = -25m, TempMaxC = -18m, IsActive = true });

        var fwdLocId = Guid.NewGuid();
        var resLocId = Guid.NewGuid();
        var frzLocId = Guid.NewGuid();
        db.Locations.AddRange(
            new Location { Id = fwdLocId, FacilityId = facId, ZoneId = fwdZoneId, LocationCode = "FWD-01-01", Barcode = "FWD-01-01", LocationType = LocationType.Bin, IsPickable = true, IsStorable = true, IsActive = true, Status = LocationStatus.Active, MaxWeightKg = 5000m, MaxVolumeCm3 = 5_000_000m },
            new Location { Id = resLocId, FacilityId = facId, ZoneId = resZoneId, LocationCode = "RES-01-01", Barcode = "RES-01-01", LocationType = LocationType.BulkFloor, IsPickable = false, IsStorable = true, IsActive = true, Status = LocationStatus.Active, MaxWeightKg = 5000m, MaxVolumeCm3 = 5_000_000m },
            new Location { Id = frzLocId, FacilityId = facId, ZoneId = frzZoneId, LocationCode = "FRZ-01-01", Barcode = "FRZ-01-01", LocationType = LocationType.Bin, IsPickable = true, IsStorable = true, IsActive = true, Status = LocationStatus.Active, MaxWeightKg = 5000m, MaxVolumeCm3 = 5_000_000m });

        var cat = new ItemCategory { CategoryCode = "DRY25", CategoryName = "Dry Goods 25", IsActive = true };
        db.ItemCategories.Add(cat);
        await db.SaveChangesAsync();

        db.Items.Add(new Item
        {
            Id = itemId,
            ClientId = clientAId,
            Sku = "SKU-25-001",
            NormalizedSku = "SKU-25-001",
            Description = "MDM 2.5 Test Item",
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

        return new SeedState(
            db,
            staffCtx,
            facId,
            clientAId,
            clientBId,
            staffId,
            supervisorId,
            clientUserId,
            driverUserId,
            itemId,
            cat.Id,
            fwdZoneId,
            resZoneId,
            frzZoneId,
            fwdLocId,
            resLocId,
            frzLocId);
    }

    private static Mdm25PolicyMasterService CreatePolicyService(SeedState s, ICurrentUserContext? userOverride = null)
    {
        var user = userOverride ?? s.StaffUser;
        var auth = new PolicyMasterAuthorization(s.Db, user);
        return new Mdm25PolicyMasterService(s.Db, auth);
    }

    [Fact]
    public async Task WavePolicy_Rejects_NonDiscrete_PickingMethod_And_Duplicate_Scope()
    {
        var s = await CreateSeededAsync();
        var svc = CreatePolicyService(s);

        await Assert.ThrowsAsync<ValidationException>(() =>
            svc.CreateWavePolicyAsync(new CreateWavePolicyRequest(
                ClientId: null,
                FacilityId: s.FacilityId,
                Name: "Invalid Batch Wave",
                PickingMethod: PickingMethod.Batch), CancellationToken.None));

        var created = await svc.CreateWavePolicyAsync(new CreateWavePolicyRequest(
            ClientId: null,
            FacilityId: s.FacilityId,
            Name: "Default Discrete Wave",
            MaxOrdersPerWave: 5), CancellationToken.None);

        Assert.Equal(PolicyScope.FacilityDefault, created.PolicyScope);

        await Assert.ThrowsAsync<InvalidDomainStateException>(() =>
            svc.CreateWavePolicyAsync(new CreateWavePolicyRequest(
                ClientId: null,
                FacilityId: s.FacilityId,
                Name: "Duplicate Facility Default"), CancellationToken.None));
    }

    [Fact]
    public async Task WaveGenerator_Enforces_Policy_OrderCap_AllowedType_And_AutoRelease()
    {
        var s = await CreateSeededAsync();
        var svc = CreatePolicyService(s);

        await svc.CreateWavePolicyAsync(new CreateWavePolicyRequest(
            ClientId: s.ClientAId,
            FacilityId: s.FacilityId,
            Name: "Client Alpha Strict Wave",
            DefaultWaveType: PickWaveType.BatchPick,
            AllowedWaveType: PickWaveType.BatchPick,
            MaxOrdersPerWave: 1,
            AllowPartialAllocatedOrders: false,
            AutoReleaseOnCreate: true,
            ShippingCutoffTimeUtc: new TimeSpan(23, 59, 59)), CancellationToken.None);

        for (var i = 1; i <= 2; i++)
        {
            var orderId = Guid.NewGuid();
            var lineId = Guid.NewGuid();
            var stockId = Guid.NewGuid();

            s.Db.StockOnHand.Add(new StockOnHand
            {
                Id = stockId,
                ClientId = s.ClientAId,
                FacilityId = s.FacilityId,
                LocationId = s.ForwardLocId,
                ItemId = s.ItemId,
                QtyAvailable = 0m,
                QtyAllocated = 5m
            });

            var order = new OutboundOrder
            {
                Id = orderId,
                ClientId = s.ClientAId,
                FacilityId = s.FacilityId,
                OrderNumber = $"ORD-25-{i:00}",
                CustomerName = "Cust",
                Status = OutboundOrderStatus.Allocated,
                Priority = i
            };
            var line = new OutboundOrderLine
            {
                Id = lineId,
                OutboundOrderId = orderId,
                ItemId = s.ItemId,
                LineNumber = 1,
                QuantityOrdered = 5m,
                QuantityAllocated = 5m,
                Status = OutboundOrderLineStatus.Allocated
            };
            order.Lines.Add(line);
            order.Allocations.Add(new InventoryAllocation
            {
                ClientId = s.ClientAId,
                FacilityId = s.FacilityId,
                OutboundOrderId = orderId,
                OutboundOrderLineId = lineId,
                StockOnHandId = stockId,
                LocationId = s.ForwardLocId,
                ItemId = s.ItemId,
                QuantityRequested = 5m,
                QuantityAllocated = 5m,
                Status = AllocationStatus.Allocated
            });
            s.Db.OutboundOrders.Add(order);
        }
        await s.Db.SaveChangesAsync();

        var generator = new PickWaveGenerator(
            s.Db,
            new PickTaskGenerator(s.Db, NullLogger<PickTaskGenerator>.Instance),
            new SerpentineRouteOptimizer(NullLogger<SerpentineRouteOptimizer>.Instance),
            NullLogger<PickWaveGenerator>.Instance);
        var handler = new GeneratePickWaveCommandHandler(
            generator,
            s.Db,
            s.StaffUser,
            new OutboundOperationalAuthorization(s.Db, s.StaffUser, new TestTenantProvider { BypassTenantFilter = true }));

        await Assert.ThrowsAsync<ValidationException>(() =>
            handler.Handle(new GeneratePickWaveCommand(new PickWaveGenerationRequest
            {
                ClientId = s.ClientAId,
                FacilityId = s.FacilityId,
                WaveType = PickWaveType.ZonePick
            }), CancellationToken.None));

        var waveDto = await handler.Handle(new GeneratePickWaveCommand(new PickWaveGenerationRequest
        {
            ClientId = s.ClientAId,
            FacilityId = s.FacilityId,
            WaveType = PickWaveType.BatchPick,
            MaxOrders = 10
        }), CancellationToken.None);

        Assert.Equal(1, waveDto.OrdersCount);
        Assert.Equal(PickWaveStatus.Released, waveDto.Status);
        Assert.NotNull(waveDto.ReleasedAtUtc);
    }

    [Fact]
    public async Task Replenishment_Evaluates_Rounds_ValidatesSafety_PreventsDuplicates_And_ExecutesMove()
    {
        var s = await CreateSeededAsync();
        var svc = CreatePolicyService(s);

        await svc.CreateReplenishmentPolicyAsync(new CreateReplenishmentPolicyRequest(
            ClientId: s.ClientAId,
            FacilityId: s.FacilityId,
            ItemCategoryId: null,
            ItemId: s.ItemId,
            SourceZoneId: s.ReserveZoneId,
            DestinationZoneId: s.ForwardZoneId,
            Name: "SKU-25-001 Min/Max",
            MinForwardPickQty: 5m,
            MaxForwardPickQty: 25m,
            TriggerThresholdQty: 10m,
            ReplenishmentQty: 5m,
            RoundingStrategy: ReplenishmentRoundingStrategy.RoundUpToMultiple,
            ExecutionMode: ReplenishmentExecutionMode.ManualApproval), CancellationToken.None);

        s.Db.StockOnHand.AddRange(
            new StockOnHand
            {
                ClientId = s.ClientAId,
                FacilityId = s.FacilityId,
                LocationId = s.ForwardLocId,
                ItemId = s.ItemId,
                QtyAvailable = 4m
            },
            new StockOnHand
            {
                ClientId = s.ClientAId,
                FacilityId = s.FacilityId,
                LocationId = s.ReserveLocId,
                ItemId = s.ItemId,
                QtyAvailable = 50m
            });
        await s.Db.SaveChangesAsync();

        var replSvc = new ReplenishmentService(s.Db, s.StaffUser, new PolicyMasterAuthorization(s.Db, s.StaffUser));

        var created = await replSvc.EvaluateAndCreateTasksAsync(
            new EvaluateReplenishmentRequest(s.ClientAId, s.FacilityId, s.ItemId), CancellationToken.None);

        var task = Assert.Single(created);
        Assert.Equal(ReplenishmentTaskStatus.PendingApproval, task.Status);
        Assert.Equal(20m, task.RequestedQty);

        var duplicateCheck = await replSvc.EvaluateAndCreateTasksAsync(
            new EvaluateReplenishmentRequest(s.ClientAId, s.FacilityId, s.ItemId), CancellationToken.None);
        Assert.Empty(duplicateCheck);

        var approved = await replSvc.ApproveTaskAsync(task.Id, CancellationToken.None);
        Assert.Equal(ReplenishmentTaskStatus.Approved, approved.Status);

        var completed = await replSvc.CompleteTaskAsync(task.Id, CancellationToken.None);
        Assert.Equal(ReplenishmentTaskStatus.Completed, completed.Status);

        var fwdStock = await s.Db.StockOnHand.FirstAsync(st => st.LocationId == s.ForwardLocId);
        var resStock = await s.Db.StockOnHand.FirstAsync(st => st.LocationId == s.ReserveLocId);
        Assert.Equal(24m, fwdStock.QtyAvailable);
        Assert.Equal(30m, resStock.QtyAvailable);
        Assert.True(await s.Db.InventoryTransactions.AnyAsync(tx => tx.ReferenceType == "REPLENISHMENT_TASK" && tx.ReferenceId == task.Id));
    }

    [Fact]
    public async Task CycleCountPolicy_Enforces_BlindRedaction_ZeroExpectedTolerance_Recount_And_SupervisorSeparation()
    {
        var s = await CreateSeededAsync();
        var svc = CreatePolicyService(s);

        var policy = await svc.CreateCycleCountPolicyAsync(new CreateCycleCountPolicyRequest(
            ClientId: s.ClientAId,
            FacilityId: s.FacilityId,
            ZoneId: s.ForwardZoneId,
            ItemCategoryId: null,
            ItemId: s.ItemId,
            Name: "Blind & Recount Policy",
            RequireBlindCount: true,
            AbsoluteQtyTolerance: 1m,
            PercentageTolerance: 10m,
            ToleranceCombinationMode: CycleCountToleranceMode.BothWithinTolerance,
            RecountThresholdQty: 3m,
            MaxRecountAttempts: 1,
            RequireSupervisorApproval: true,
            AllowAutoReconcileWithinTolerance: false), CancellationToken.None);

        var domainPolicy = await s.Db.CycleCountPolicies.FindAsync(policy.Id);
        Assert.False(CycleCountPolicyEvaluator.IsWithinTolerance(0m, 1m, domainPolicy));
        domainPolicy!.ToleranceCombinationMode = CycleCountToleranceMode.EitherWithinTolerance;
        Assert.True(CycleCountPolicyEvaluator.IsWithinTolerance(0m, 1m, domainPolicy));

        s.Db.StockOnHand.Add(new StockOnHand
        {
            ClientId = s.ClientAId,
            FacilityId = s.FacilityId,
            LocationId = s.ForwardLocId,
            ItemId = s.ItemId,
            QtyAvailable = 10m
        });
        await s.Db.SaveChangesAsync();

        var counterCtx = new TestCurrentUserContext
        {
            UserId = s.StaffUserId,
            FacilityId = s.FacilityId,
            UserType = UserType.Staff,
            RolesList = ["Counter"],
            PermissionsList = [Permissions.Inventory.View, Permissions.Inventory.Count]
        };

        var createHandler = new CreateCycleCountCommandHandler(s.Db, svc, counterCtx);
        var created = await createHandler.Handle(new CreateCycleCountCommand
        {
            FacilityId = s.FacilityId,
            ZoneId = s.ForwardZoneId,
            CountType = CycleCountType.Blind
        }, CancellationToken.None);

        Assert.True(created.IsBlindCount);
        var countItemDto = Assert.Single(created.Items);
        Assert.Null(countItemDto.ExpectedQty);

        var recordHandler = new RecordCycleCountItemsCommandHandler(s.Db, counterCtx);
        await recordHandler.Handle(new RecordCycleCountItemsCommand(
            created.Id,
            [new CountObservationDto(countItemDto.Id, 6m)]), CancellationToken.None);

        var getByIdForCounter = new GetCycleCountByIdQueryHandler(s.Db, counterCtx);
        var afterFirstCount = await getByIdForCounter.Handle(new GetCycleCountByIdQuery(created.Id), CancellationToken.None);
        Assert.True(afterFirstCount.Items[0].RequiresRecount);
        Assert.Null(afterFirstCount.Items[0].ExpectedQty);

        var supervisorCtx = new TestCurrentUserContext
        {
            UserId = s.SupervisorUserId,
            FacilityId = s.FacilityId,
            UserType = UserType.Staff,
            RolesList = ["Supervisor"],
            PermissionsList = [Permissions.Inventory.View, Permissions.Inventory.Count, Permissions.Inventory.Adjust]
        };
        var reconcileHandlerSup = new ReconcileCycleCountCommandHandler(s.Db, supervisorCtx);
        await Assert.ThrowsAsync<InvalidDomainStateException>(() =>
            reconcileHandlerSup.Handle(new ReconcileCycleCountCommand(created.Id), CancellationToken.None));

        await recordHandler.Handle(new RecordCycleCountItemsCommand(
            created.Id,
            [new CountObservationDto(countItemDto.Id, 7m)]), CancellationToken.None);

        var counterAdjustCtx = new TestCurrentUserContext
        {
            UserId = s.StaffUserId,
            FacilityId = s.FacilityId,
            UserType = UserType.Staff,
            RolesList = ["Adjuster"],
            PermissionsList = [Permissions.Inventory.View, Permissions.Inventory.Adjust]
        };
        var selfApproveHandler = new ReconcileCycleCountCommandHandler(s.Db, counterAdjustCtx);
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            selfApproveHandler.Handle(new ReconcileCycleCountCommand(created.Id), CancellationToken.None));

        var reconciled = await reconcileHandlerSup.Handle(new ReconcileCycleCountCommand(created.Id), CancellationToken.None);
        Assert.Equal(CycleCountStatus.Completed, reconciled.Status);
        Assert.Equal(10m, reconciled.Items[0].ExpectedQty);
        Assert.Equal(-3m, reconciled.Items[0].VarianceQty);

        await Assert.ThrowsAsync<InvalidDomainStateException>(() =>
            reconcileHandlerSup.Handle(new ReconcileCycleCountCommand(created.Id), CancellationToken.None));
    }

    [Fact]
    public async Task DependencyGuards_Block_Deactivation_When_Active_Mdm25_Policies_Exist()
    {
        var s = await CreateSeededAsync();
        var svc = CreatePolicyService(s);

        await svc.CreateCycleCountPolicyAsync(new CreateCycleCountPolicyRequest(
            ClientId: s.ClientAId,
            FacilityId: s.FacilityId,
            ZoneId: s.ForwardZoneId,
            ItemCategoryId: null,
            ItemId: s.ItemId,
            Name: "Guard Policy"), CancellationToken.None);

        await Assert.ThrowsAsync<DomainException>(() =>
            ItemMasterDependencyGuard.EnsureItemCanBeDeactivatedOrDeletedAsync(s.Db, s.ClientAId, s.ItemId, "SKU-25-001", CancellationToken.None));

        await Assert.ThrowsAsync<DomainException>(() =>
            WarehouseInventoryDependencyGuard.EnsureZoneCanBeDeactivatedAsync(s.Db, s.FacilityId, s.ForwardZoneId, "FWD-A", CancellationToken.None));
    }

    [Fact]
    public async Task HttpEndpoints_Enforce_Jwt_Permissions_And_Tenant_Isolation()
    {
        var dbName = $"mdm25_http_{Guid.NewGuid():N}";
        var s = await CreateSeededAsync(dbName);

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Services.AddScoped<PolicyMasterAuthorization>();
        builder.Services.AddScoped<IMdm25PolicyMasterService, Mdm25PolicyMasterService>();
        builder.Services.AddScoped<IReplenishmentService, ReplenishmentService>();
        builder.Services.AddScoped<ITenantProvider>(_ => new TestTenantProvider { BypassTenantFilter = true });
        builder.Services.AddSingleton<IDateTimeProvider, DateTimeProvider>();
        builder.Services.AddScoped<Warehouse3PL.Infrastructure.Persistence.Interceptors.AuditableEntityInterceptor>();
        builder.Services.AddDbContext<ApplicationDbContext>(o => o
            .UseInMemoryDatabase(dbName)
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning)));
        builder.Services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<ApplicationDbContext>());
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddScoped<ICurrentUserContext, CurrentUserContext>();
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
        builder.Services.AddControllers().AddApplicationPart(typeof(WavePoliciesController).Assembly);

        var app = builder.Build();
        app.UseMiddleware<ExceptionHandlingMiddleware>();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();

        try
        {
            using (var scope = app.Services.CreateScope())
            {
                var appDb = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                appDb.Facilities.Add(new Facility { Id = s.FacilityId, FacilityCode = "FAC-25", Name = "MDM 2.5 Hub", IsActive = true });
                appDb.Clients.AddRange(
                    new Client { Id = s.ClientAId, AccountCode = "CLI-25A", NormalizedAccountCode = "CLI-25A", CompanyName = "Alpha", Currency = "USD", Status = ClientStatus.Active },
                    new Client { Id = s.ClientBId, AccountCode = "CLI-25B", NormalizedAccountCode = "CLI-25B", CompanyName = "Beta", Currency = "USD", Status = ClientStatus.Active });
                appDb.ClientFacilityAccesses.AddRange(
                    new ClientFacilityAccess { ClientId = s.ClientAId, FacilityId = s.FacilityId, Status = FacilityAccessStatus.Active },
                    new ClientFacilityAccess { ClientId = s.ClientBId, FacilityId = s.FacilityId, Status = FacilityAccessStatus.Active });
                appDb.Users.AddRange(
                    new User { Id = s.StaffUserId, Email = "staff25@nexus.local", FirstName = "Staff", LastName = "User", PasswordHash = "h", UserType = UserType.Staff, AssignedFacilityId = s.FacilityId, Status = UserStatus.Active },
                    new User { Id = s.ClientUserId, Email = "client25@alpha.local", FirstName = "Client", LastName = "User", PasswordHash = "h", UserType = UserType.Client, ClientId = s.ClientAId, Status = UserStatus.Active },
                    new User { Id = s.DriverUserId, Email = "driver25@nexus.local", FirstName = "Driver", LastName = "User", PasswordHash = "h", UserType = UserType.Driver, Status = UserStatus.Active });
                var staffRole = new Role { RoleName = "WarehouseManager", IsSystemRole = true };
                appDb.Roles.Add(staffRole);
                await appDb.SaveChangesAsync();
                foreach (var perm in Permissions.GetAllPermissions())
                {
                    appDb.RolePermissions.Add(new RolePermission { RoleId = staffRole.Id, PermissionKey = perm, AccessLevel = AccessLevel.Admin });
                }
                appDb.UserRoles.Add(new UserRole { UserId = s.StaffUserId, RoleId = staffRole.Id });
                await appDb.SaveChangesAsync();
            }

            var client = app.GetTestClient();

            var unauth = await client.GetAsync("/api/v1/outbound/wave-policies");
            Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);

            var driverToken = IssueJwt(s.DriverUserId, UserType.Driver, null, null, [Permissions.Inventory.View]);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", driverToken);
            var driverResp = await client.GetAsync($"/api/v1/inventory/replenishment-policies?facilityId={s.FacilityId}");
            Assert.Equal(HttpStatusCode.Forbidden, driverResp.StatusCode);

            var clientToken = IssueJwt(s.ClientUserId, UserType.Client, s.ClientAId, null, [Permissions.Outbound.WavesView, Permissions.Inventory.View]);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", clientToken);
            var crossTenant = await client.GetAsync($"/api/v1/outbound/wave-policies?facilityId={s.FacilityId}&clientId={s.ClientBId}");
            Assert.Equal(HttpStatusCode.Forbidden, crossTenant.StatusCode);

            var staffToken = IssueJwt(s.StaffUserId, UserType.Staff, null, s.FacilityId, [Permissions.Outbound.WavesView, Permissions.Outbound.WavesManage, Permissions.Inventory.View, Permissions.Inventory.Transfer]);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", staffToken);
            var createWave = await client.PostAsJsonAsync("/api/v1/outbound/wave-policies", new CreateWavePolicyRequest(
                ClientId: s.ClientAId,
                FacilityId: s.FacilityId,
                Name: "HTTP Wave Policy"));
            Assert.Equal(HttpStatusCode.Created, createWave.StatusCode);

            var createRepl = await client.PostAsJsonAsync("/api/v1/inventory/replenishment-policies", new CreateReplenishmentPolicyRequest(
                ClientId: s.ClientAId,
                FacilityId: s.FacilityId,
                ItemCategoryId: null,
                ItemId: null,
                SourceZoneId: null,
                DestinationZoneId: null,
                Name: "HTTP Replenishment Policy",
                MinForwardPickQty: 2m,
                MaxForwardPickQty: 20m,
                TriggerThresholdQty: 5m));
            Assert.Equal(HttpStatusCode.Created, createRepl.StatusCode);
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
