using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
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

public sealed class Mdm25ClosureF01ToF04Tests
{
    private const string JwtSecret = "Nexus3PL-Mdm25-F01F04-Closure-Verification-Key-2026!";
    private const string JwtIssuer = "nexus3pl-mdm25-f01f04";
    private const string JwtAudience = "nexus3pl-mdm25-f01f04-api";

    private sealed record Fixture(
        ApplicationDbContext Db,
        TestCurrentUserContext AdminCtx,
        Guid FacId,
        Guid FacBId,
        Guid ClientId,
        Guid ClientBId,
        Guid AdminId,
        Guid SupervisorId,
        Guid ClientTransferUserId,
        Guid ItemId,
        Guid FwdZoneId,
        Guid ResZoneId,
        Guid FwdLocId,
        Guid ResLocId);

    private static async Task<Fixture> CreateFixtureAsync(string? dbName = null)
    {
        dbName ??= $"mdm25_f01f04_{Guid.NewGuid():N}";
        var facId = Guid.NewGuid();
        var facBId = Guid.NewGuid();
        var clientId = Guid.NewGuid();
        var clientBId = Guid.NewGuid();
        var adminId = Guid.NewGuid();
        var supId = Guid.NewGuid();
        var clientTransferUserId = Guid.NewGuid();
        var itemId = Guid.NewGuid();

        var adminCtx = new TestCurrentUserContext
        {
            UserId = adminId,
            FacilityId = facId,
            UserType = UserType.Staff,
            RolesList = [SystemRoles.SuperAdmin],
            PermissionsList = Permissions.GetAllPermissions().ToList()
        };

        var db = TestDbContextFactory.Create(new TestTenantProvider { BypassTenantFilter = true }, adminCtx, dbName);

        db.Facilities.AddRange(
            new Facility { Id = facId, FacilityCode = "FAC-F01", Name = "F01 Hub", IsActive = true },
            new Facility { Id = facBId, FacilityCode = "FAC-F02", Name = "F02 Hub", IsActive = true });

        db.Clients.AddRange(
            new Client { Id = clientId, AccountCode = "CLI-F01", NormalizedAccountCode = "CLI-F01", CompanyName = "F01 Client", Currency = "USD", Status = ClientStatus.Active },
            new Client { Id = clientBId, AccountCode = "CLI-F02", NormalizedAccountCode = "CLI-F02", CompanyName = "F02 Client", Currency = "USD", Status = ClientStatus.Active });

        db.ClientFacilityAccesses.AddRange(
            new ClientFacilityAccess { ClientId = clientId, FacilityId = facId, Status = FacilityAccessStatus.Active },
            new ClientFacilityAccess { ClientId = clientBId, FacilityId = facId, Status = FacilityAccessStatus.Active });

        db.Users.AddRange(
            new User { Id = adminId, Email = "admin@f01.local", FirstName = "Admin", LastName = "F01", PasswordHash = "h", UserType = UserType.Staff, AssignedFacilityId = facId, Status = UserStatus.Active },
            new User { Id = supId, Email = "sup@f01.local", FirstName = "Sup", LastName = "F01", PasswordHash = "h", UserType = UserType.Staff, AssignedFacilityId = facId, Status = UserStatus.Active },
            new User { Id = clientTransferUserId, Email = "client-xfer@f01.local", FirstName = "Client", LastName = "Xfer", PasswordHash = "h", UserType = UserType.Client, ClientId = clientId, Status = UserStatus.Active });

        var superRole = new Role { RoleName = SystemRoles.SuperAdmin, IsSystemRole = true };
        var supRole = new Role { RoleName = "F01Supervisor", IsSystemRole = true };
        var clientTransferRole = new Role { RoleName = "ClientWithTransfer", IsSystemRole = true };
        db.Roles.AddRange(superRole, supRole, clientTransferRole);
        await db.SaveChangesAsync();

        foreach (var perm in Permissions.GetAllPermissions())
        {
            db.RolePermissions.Add(new RolePermission { RoleId = superRole.Id, PermissionKey = perm, AccessLevel = AccessLevel.Admin });
        }

        db.RolePermissions.AddRange(
            new RolePermission { RoleId = supRole.Id, PermissionKey = Permissions.Inventory.View, AccessLevel = AccessLevel.Read },
            new RolePermission { RoleId = supRole.Id, PermissionKey = Permissions.Inventory.Count, AccessLevel = AccessLevel.Write },
            new RolePermission { RoleId = supRole.Id, PermissionKey = Permissions.Inventory.Adjust, AccessLevel = AccessLevel.Write },
            new RolePermission { RoleId = supRole.Id, PermissionKey = Permissions.Outbound.WavesManage, AccessLevel = AccessLevel.Write },
            new RolePermission { RoleId = clientTransferRole.Id, PermissionKey = Permissions.Inventory.View, AccessLevel = AccessLevel.Read },
            new RolePermission { RoleId = clientTransferRole.Id, PermissionKey = Permissions.Inventory.Transfer, AccessLevel = AccessLevel.Write });

        db.UserRoles.AddRange(
            new UserRole { UserId = adminId, RoleId = superRole.Id },
            new UserRole { UserId = supId, RoleId = supRole.Id },
            new UserRole { UserId = clientTransferUserId, RoleId = clientTransferRole.Id });

        var fwdZoneId = Guid.NewGuid();
        var resZoneId = Guid.NewGuid();
        db.WarehouseZones.AddRange(
            new WarehouseZone { Id = fwdZoneId, FacilityId = facId, ZoneCode = "F-FWD", Name = "Fwd", ZoneType = WarehouseZoneType.PickFace, IsActive = true },
            new WarehouseZone { Id = resZoneId, FacilityId = facId, ZoneCode = "F-RES", Name = "Res", ZoneType = WarehouseZoneType.BulkStorage, IsActive = true });

        var fwdLocId = Guid.NewGuid();
        var resLocId = Guid.NewGuid();
        db.Locations.AddRange(
            new Location { Id = fwdLocId, FacilityId = facId, ZoneId = fwdZoneId, LocationCode = "F-FWD-01", Barcode = "F-FWD-01", LocationType = LocationType.Bin, IsPickable = true, IsStorable = true, IsActive = true, Status = LocationStatus.Active, MaxWeightKg = 5000m, MaxVolumeCm3 = 5_000_000m },
            new Location { Id = resLocId, FacilityId = facId, ZoneId = resZoneId, LocationCode = "F-RES-01", Barcode = "F-RES-01", LocationType = LocationType.BulkFloor, IsPickable = false, IsStorable = true, IsActive = true, Status = LocationStatus.Active, MaxWeightKg = 5000m, MaxVolumeCm3 = 5_000_000m });

        db.Items.Add(new Item
        {
            Id = itemId,
            ClientId = clientId,
            Sku = "F01-SKU",
            NormalizedSku = "F01-SKU",
            Description = "F01 Item",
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

        await db.SaveChangesAsync();

        return new Fixture(db, adminCtx, facId, facBId, clientId, clientBId, adminId, supId, clientTransferUserId, itemId, fwdZoneId, resZoneId, fwdLocId, resLocId);
    }

    [Fact]
    public async Task F01_ClientWithTransferPermission_BlockedFromReplenishmentMutations_DirectAndHttp()
    {
        var dbName = $"mdm25_f01_http_{Guid.NewGuid():N}";
        var f = await CreateFixtureAsync(dbName);

        var policySvc = new Mdm25PolicyMasterService(f.Db, new PolicyMasterAuthorization(f.Db, f.AdminCtx));
        await policySvc.CreateReplenishmentPolicyAsync(new CreateReplenishmentPolicyRequest(
            f.ClientId, f.FacId, null, f.ItemId, f.ResZoneId, f.FwdZoneId, "F01 Repl",
            MinForwardPickQty: 2m, MaxForwardPickQty: 20m, TriggerThresholdQty: 5m), CancellationToken.None);

        f.Db.StockOnHand.Add(new StockOnHand { ClientId = f.ClientId, FacilityId = f.FacId, LocationId = f.ResLocId, ItemId = f.ItemId, QtyAvailable = 30m });
        await f.Db.SaveChangesAsync();

        var staffReplSvc = new ReplenishmentService(f.Db, f.AdminCtx, new PolicyMasterAuthorization(f.Db, f.AdminCtx));
        var created = await staffReplSvc.EvaluateAndCreateTasksAsync(new EvaluateReplenishmentRequest(f.ClientId, f.FacId, f.ItemId), CancellationToken.None);
        var taskId = Assert.Single(created).Id;

        // Direct service: Client with inventory:transfer + active ClientFacilityAccess MUST be rejected
        var clientCtx = new TestCurrentUserContext
        {
            UserId = f.ClientTransferUserId,
            TenantId = f.ClientId,
            UserType = UserType.Client,
            PermissionsList = [Permissions.Inventory.View, Permissions.Inventory.Transfer]
        };
        var clientReplSvc = new ReplenishmentService(f.Db, clientCtx, new PolicyMasterAuthorization(f.Db, clientCtx));

        await Assert.ThrowsAsync<ForbiddenException>(() =>
            clientReplSvc.EvaluateAndCreateTasksAsync(new EvaluateReplenishmentRequest(f.ClientId, f.FacId, f.ItemId), CancellationToken.None));
        await Assert.ThrowsAsync<ForbiddenException>(() => clientReplSvc.ApproveTaskAsync(taskId, CancellationToken.None));
        await Assert.ThrowsAsync<ForbiddenException>(() => clientReplSvc.CompleteTaskAsync(taskId, CancellationToken.None));
        await Assert.ThrowsAsync<ForbiddenException>(() => clientReplSvc.CancelTaskAsync(taskId, "Client cancel", CancellationToken.None));

        // Real HTTP test against ReplenishmentController
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Services.AddScoped<PolicyMasterAuthorization>();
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
        builder.Services.AddControllers().AddApplicationPart(typeof(ReplenishmentController).Assembly);

        var app = builder.Build();
        app.UseMiddleware<ExceptionHandlingMiddleware>();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();

        try
        {
            var httpClient = app.GetTestClient();
            httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
                IssueJwt(f.ClientTransferUserId, UserType.Client, f.ClientId, null, [Permissions.Inventory.View, Permissions.Inventory.Transfer]));

            Assert.Equal(HttpStatusCode.Forbidden, (await httpClient.PostAsJsonAsync("/api/v1/inventory/replenishment/evaluate",
                new EvaluateReplenishmentRequest(f.ClientId, f.FacId, f.ItemId))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await httpClient.PostAsync($"/api/v1/inventory/replenishment/tasks/{taskId}/approve", null)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await httpClient.PostAsync($"/api/v1/inventory/replenishment/tasks/{taskId}/complete", null)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await httpClient.PostAsJsonAsync($"/api/v1/inventory/replenishment/tasks/{taskId}/cancel", new { reason = "nope" })).StatusCode);
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    [Fact]
    public async Task F01_WaveAuthorization_RejectsConflictingFacilityAndTenantHeaders()
    {
        var f = await CreateFixtureAsync();
        var waveGen = new PickWaveGenerator(
            f.Db,
            new PickTaskGenerator(f.Db, NullLogger<PickTaskGenerator>.Instance),
            new SerpentineRouteOptimizer(NullLogger<SerpentineRouteOptimizer>.Instance),
            NullLogger<PickWaveGenerator>.Instance);

        var badFacHeaderCtx = new HeaderOverrideUserContext(f.AdminCtx, requestedFacilityId: f.FacBId, requestedTenantId: null);
        var badFacHandler = new GeneratePickWaveCommandHandler(
            waveGen, f.Db, badFacHeaderCtx,
            new OutboundOperationalAuthorization(f.Db, badFacHeaderCtx, new TestTenantProvider { BypassTenantFilter = true }));
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            badFacHandler.Handle(new GeneratePickWaveCommand(new PickWaveGenerationRequest
            {
                ClientId = f.ClientId,
                FacilityId = f.FacId,
                WaveType = PickWaveType.BatchPick
            }), CancellationToken.None));

        var badTenantHeaderCtx = new HeaderOverrideUserContext(f.AdminCtx, requestedFacilityId: null, requestedTenantId: f.ClientBId);
        var badTenantHandler = new GeneratePickWaveCommandHandler(
            waveGen, f.Db, badTenantHeaderCtx,
            new OutboundOperationalAuthorization(f.Db, badTenantHeaderCtx, new TestTenantProvider { BypassTenantFilter = true }));
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            badTenantHandler.Handle(new GeneratePickWaveCommand(new PickWaveGenerationRequest
            {
                ClientId = f.ClientId,
                FacilityId = f.FacId,
                WaveType = PickWaveType.BatchPick
            }), CancellationToken.None));
    }

    [Fact]
    public async Task F02_OverlappingCounts_StockDrift_And_LegacySnapshotFailClosed()
    {
        var f = await CreateFixtureAsync();
        var stock = new StockOnHand
        {
            ClientId = f.ClientId,
            FacilityId = f.FacId,
            LocationId = f.FwdLocId,
            ItemId = f.ItemId,
            QtyAvailable = 10m,
            Version = 1
        };
        f.Db.StockOnHand.Add(stock);
        await f.Db.SaveChangesAsync();

        // Two overlapping open counts for the exact same stock record
        var c1 = await new CreateCycleCountCommandHandler(f.Db, currentUser: f.AdminCtx).Handle(
            new CreateCycleCountCommand { FacilityId = f.FacId, ZoneId = f.FwdZoneId, CountType = CycleCountType.AdHoc }, CancellationToken.None);
        var c2 = await new CreateCycleCountCommandHandler(f.Db, currentUser: f.AdminCtx).Handle(
            new CreateCycleCountCommand { FacilityId = f.FacId, ZoneId = f.FwdZoneId, CountType = CycleCountType.AdHoc }, CancellationToken.None);

        await new RecordCycleCountItemsCommandHandler(f.Db, f.AdminCtx).Handle(
            new RecordCycleCountItemsCommand(c1.Id, [new CountObservationDto(c1.Items[0].Id, 8m)]), CancellationToken.None);
        await new RecordCycleCountItemsCommandHandler(f.Db, f.AdminCtx).Handle(
            new RecordCycleCountItemsCommand(c2.Id, [new CountObservationDto(c2.Items[0].Id, 8m)]), CancellationToken.None);

        // Count 1 reconciles cleanly: QtyAvailable = 8, Version = 2
        var rec1 = await new ReconcileCycleCountCommandHandler(f.Db, f.AdminCtx).Handle(new ReconcileCycleCountCommand(c1.Id), CancellationToken.None);
        Assert.Equal(CycleCountStatus.Completed, rec1.Status);
        Assert.Equal(8m, (await f.Db.StockOnHand.SingleAsync(s => s.Id == stock.Id)).QtyAvailable);

        // Count 2 MUST fail closed (stale ExpectedStockVersion / balance) -> prevents double-applying -2 discrepancy!
        await Assert.ThrowsAsync<InvalidDomainStateException>(() =>
            new ReconcileCycleCountCommandHandler(f.Db, f.AdminCtx).Handle(new ReconcileCycleCountCommand(c2.Id), CancellationToken.None));
        Assert.Equal(8m, (await f.Db.StockOnHand.SingleAsync(s => s.Id == stock.Id)).QtyAvailable);

        // Legacy open count (HasPolicySnapshot = false, AppliedPolicyId != null) after policy allows auto-reconcile
        var policySvc = new Mdm25PolicyMasterService(f.Db, new PolicyMasterAuthorization(f.Db, f.AdminCtx));
        var lenientPolicy = await policySvc.CreateCycleCountPolicyAsync(new CreateCycleCountPolicyRequest(
            f.ClientId, f.FacId, f.FwdZoneId, null, f.ItemId, "Lenient Live Policy",
            AbsoluteQtyTolerance: 5m, RequireSupervisorApproval: false, AllowAutoReconcileWithinTolerance: true), CancellationToken.None);

        var legacyCount = new CycleCount
        {
            FacilityId = f.FacId,
            ZoneId = f.FwdZoneId,
            CountNumber = $"CC-LEGACY-{Guid.NewGuid():N}"[..20],
            CountType = CycleCountType.AdHoc,
            Status = CycleCountStatus.InProgress,
            AppliedPolicyId = lenientPolicy.Id,
            ScheduledDate = DateTime.UtcNow
        };
        var legacyItem = new CycleCountItem
        {
            LocationId = f.FwdLocId,
            ItemId = f.ItemId,
            StockOnHandId = stock.Id,
            ExpectedStockVersion = stock.Version,
            ExpectedQty = 8m,
            AppliedPolicyId = lenientPolicy.Id,
            HasPolicySnapshot = false // Legacy pre-snapshot row!
        };
        legacyCount.Items.Add(legacyItem);
        f.Db.CycleCounts.Add(legacyCount);
        await f.Db.SaveChangesAsync();

        // Recording 7m MUST NOT auto-reconcile (fail-closed legacy strategy ignores mutable lenientPolicy!)
        await new RecordCycleCountItemsCommandHandler(f.Db, f.AdminCtx).Handle(
            new RecordCycleCountItemsCommand(legacyCount.Id, [new CountObservationDto(legacyItem.Id, 7m)]), CancellationToken.None);
        var refreshedLegacy = await f.Db.CycleCounts.AsNoTracking().SingleAsync(c => c.Id == legacyCount.Id);
        Assert.Equal(CycleCountStatus.PendingApproval, refreshedLegacy.Status);

        // Self-approval MUST be blocked (fail-closed enforces RequireSupervisorApproval = true!)
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            new ReconcileCycleCountCommandHandler(f.Db, f.AdminCtx).Handle(new ReconcileCycleCountCommand(legacyCount.Id), CancellationToken.None));

        // Different supervisor can reconcile cleanly
        var supCtx = new TestCurrentUserContext { UserId = f.SupervisorId, FacilityId = f.FacId, UserType = UserType.Staff, PermissionsList = [Permissions.Inventory.View, Permissions.Inventory.Adjust] };
        var recLegacy = await new ReconcileCycleCountCommandHandler(f.Db, supCtx).Handle(new ReconcileCycleCountCommand(legacyCount.Id), CancellationToken.None);
        Assert.Equal(CycleCountStatus.Completed, recLegacy.Status);
    }

    [Fact]
    public async Task F04_ManualWaveRelease_EnforcesReleaseTimePolicyChanges_And_InvalidState()
    {
        var f = await CreateFixtureAsync();
        var policySvc = new Mdm25PolicyMasterService(f.Db, new PolicyMasterAuthorization(f.Db, f.AdminCtx));

        var wavePolicy = await policySvc.CreateWavePolicyAsync(new CreateWavePolicyRequest(
            f.ClientId, f.FacId, "Manual Release Policy",
            DefaultWaveType: PickWaveType.BatchPick,
            AllowedWaveType: PickWaveType.BatchPick,
            MaxOrdersPerWave: 5,
            AutoReleaseOnCreate: false), CancellationToken.None);

        var stockId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var lineId = Guid.NewGuid();
        f.Db.StockOnHand.Add(new StockOnHand { Id = stockId, ClientId = f.ClientId, FacilityId = f.FacId, LocationId = f.FwdLocId, ItemId = f.ItemId, QtyAllocated = 5m });
        var order = new OutboundOrder { Id = orderId, ClientId = f.ClientId, FacilityId = f.FacId, OrderNumber = "F04-ORD-1", CustomerName = "Cust", Status = OutboundOrderStatus.Allocated };
        order.Lines.Add(new OutboundOrderLine { Id = lineId, OutboundOrderId = orderId, ItemId = f.ItemId, LineNumber = 1, QuantityOrdered = 5m, QuantityAllocated = 5m, Status = OutboundOrderLineStatus.Allocated });
        order.Allocations.Add(new InventoryAllocation { ClientId = f.ClientId, FacilityId = f.FacId, OutboundOrderId = orderId, OutboundOrderLineId = lineId, StockOnHandId = stockId, LocationId = f.FwdLocId, ItemId = f.ItemId, QuantityRequested = 5m, QuantityAllocated = 5m, Status = AllocationStatus.Allocated });
        f.Db.OutboundOrders.Add(order);
        await f.Db.SaveChangesAsync();

        var outboundAuth = new OutboundOperationalAuthorization(f.Db, f.AdminCtx, new TestTenantProvider { BypassTenantFilter = true });
        var genHandler = new GeneratePickWaveCommandHandler(
            new PickWaveGenerator(f.Db, new PickTaskGenerator(f.Db, NullLogger<PickTaskGenerator>.Instance), new SerpentineRouteOptimizer(NullLogger<SerpentineRouteOptimizer>.Instance), NullLogger<PickWaveGenerator>.Instance),
            f.Db, f.AdminCtx, outboundAuth);

        var wave = await genHandler.Handle(new GeneratePickWaveCommand(new PickWaveGenerationRequest
        {
            ClientId = f.ClientId,
            FacilityId = f.FacId,
            WaveType = PickWaveType.BatchPick
        }), CancellationToken.None);
        Assert.Equal(PickWaveStatus.Planning, wave.Status);

        // Policy changes between planning and release: restrict to DiscreteOrder only!
        await policySvc.UpdateWavePolicyAsync(wavePolicy.Id, new UpdateWavePolicyRequest(
            "Tightened Policy", PickWaveType.DiscreteOrder, PickWaveType.DiscreteOrder, 5, null, null,
            WaveGroupingCriteria.None, true, false, null, PickingMethod.Discrete, 100, DateTime.UtcNow.AddDays(-1), null), CancellationToken.None);

        var relHandler = new ReleasePickWaveCommandHandler(f.Db, f.AdminCtx, outboundAuth);
        await Assert.ThrowsAsync<ValidationException>(() => relHandler.Handle(new ReleasePickWaveCommand(wave.Id), CancellationToken.None));

        // Restore BatchPick policy -> manual release succeeds with authenticated actor
        await policySvc.UpdateWavePolicyAsync(wavePolicy.Id, new UpdateWavePolicyRequest(
            "Batch Allowed Policy", PickWaveType.BatchPick, PickWaveType.BatchPick, 5, null, null,
            WaveGroupingCriteria.None, true, false, null, PickingMethod.Discrete, 100, DateTime.UtcNow.AddDays(-1), null), CancellationToken.None);

        var released = await relHandler.Handle(new ReleasePickWaveCommand(wave.Id), CancellationToken.None);
        Assert.Equal(PickWaveStatus.Released, released.Status);
        Assert.NotNull(released.ReleasedAtUtc);

        // Releasing an already-released wave fails closed
        await Assert.ThrowsAsync<InvalidDomainStateException>(() => relHandler.Handle(new ReleasePickWaveCommand(wave.Id), CancellationToken.None));
    }

    private sealed class HeaderOverrideUserContext(ICurrentUserContext inner, Guid? requestedFacilityId, Guid? requestedTenantId) : ICurrentUserContext
    {
        public Guid? UserId => inner.UserId;
        public string? Email => inner.Email;
        public Guid? TenantId => inner.TenantId;
        public Guid? RequestedTenantId => requestedTenantId;
        public Guid? FacilityId => inner.FacilityId;
        public Guid? RequestedFacilityId => requestedFacilityId;
        public UserType? UserType => inner.UserType;
        public IReadOnlyList<string> Roles => inner.Roles;
        public IReadOnlyList<string> Permissions => inner.Permissions;
        public bool IsAuthenticated => inner.IsAuthenticated;
        public bool IsStaff => inner.IsStaff;
        public bool IsSuperAdmin => inner.IsSuperAdmin;
        public bool HasPermission(string permission) => inner.HasPermission(permission);
        public bool IsInRole(string role) => inner.IsInRole(role);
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
