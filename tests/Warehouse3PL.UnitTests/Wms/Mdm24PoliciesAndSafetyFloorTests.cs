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
using Warehouse3PL.Application;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Application.Common.Services;
using Warehouse3PL.Application.Features.Outbound.OrderManagement.Commands.CancelOutboundOrder;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Inventory;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Infrastructure.Authentication;
using Warehouse3PL.Infrastructure.Authorization;
using Warehouse3PL.Infrastructure.Persistence;
using Warehouse3PL.Infrastructure.Services.Allocation;
using Warehouse3PL.Infrastructure.Services.Picking;
using Warehouse3PL.UnitTests.Common;
using Warehouse3PL.WebApi.Controllers;
using Warehouse3PL.WebApi.Middleware;
using Xunit;

namespace Warehouse3PL.UnitTests.Wms;

public sealed class Mdm24PoliciesAndSafetyFloorTests
{
    private const string JwtSecret = "Nexus3PL-Mdm24-Unit-Security-Verification-Key-2026!";
    private const string JwtIssuer = "nexus3pl-mdm24-test";
    private const string JwtAudience = "nexus3pl-mdm24-api";

    private sealed record SeedState(
        ApplicationDbContext Db,
        TestCurrentUserContext StaffUser,
        Guid FacilityId,
        Guid ClientAId,
        Guid ClientBId,
        Guid StaffUserId,
        Guid ClientUserId,
        Guid DriverUserId,
        Guid ItemId,
        int CategoryId,
        Guid FreezerZoneId,
        Guid ChilledMinus16ZoneId,
        Guid HazmatZoneId,
        Guid AmbientZoneId,
        Guid LocationAId,
        Guid LocationBId);

    private static async Task<SeedState> CreateSeededAsync(string? dbName = null)
    {
        dbName ??= $"mdm24_{Guid.NewGuid():N}";
        var facId = Guid.NewGuid();
        var clientAId = Guid.NewGuid();
        var clientBId = Guid.NewGuid();
        var staffId = Guid.NewGuid();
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
            FacilityCode = "FAC-24",
            Name = "MDM 2.4 Hub",
            IsActive = true
        });

        db.Clients.AddRange(
            new Client
            {
                Id = clientAId,
                AccountCode = "CLI-A",
                NormalizedAccountCode = "CLI-A",
                CompanyName = "Client Alpha",
                Currency = "USD",
                Status = ClientStatus.Active
            },
            new Client
            {
                Id = clientBId,
                AccountCode = "CLI-B",
                NormalizedAccountCode = "CLI-B",
                CompanyName = "Client Beta",
                Currency = "USD",
                Status = ClientStatus.Active
            });

        db.ClientFacilityAccesses.AddRange(
            new ClientFacilityAccess { ClientId = clientAId, FacilityId = facId, Status = FacilityAccessStatus.Active },
            new ClientFacilityAccess { ClientId = clientBId, FacilityId = facId, Status = FacilityAccessStatus.Active });

        db.Users.AddRange(
            new User
            {
                Id = staffId,
                Email = "staff24@nexus.local",
                FirstName = "Staff",
                LastName = "Admin",
                PasswordHash = "h",
                UserType = UserType.Staff,
                AssignedFacilityId = facId,
                Status = UserStatus.Active
            },
            new User
            {
                Id = clientUserId,
                Email = "clienta24@nexus.local",
                FirstName = "Client",
                LastName = "User",
                PasswordHash = "h",
                UserType = UserType.Client,
                ClientId = clientAId,
                Status = UserStatus.Active
            },
            new User
            {
                Id = driverUserId,
                Email = "driver24@nexus.local",
                FirstName = "Driver",
                LastName = "User",
                PasswordHash = "h",
                UserType = UserType.Driver,
                Status = UserStatus.Active
            });

        var cat = new ItemCategory
        {
            CategoryCode = "CAT-COLD",
            CategoryName = "Cold Chain",
            IsActive = true
        };
        db.ItemCategories.Add(cat);
        await db.SaveChangesAsync();

        var item = new Item
        {
            Id = itemId,
            ClientId = clientAId,
            Sku = "SKU-FROZ-01",
            NormalizedSku = "SKU-FROZ-01",
            Description = "Frozen Item",
            Status = ItemStatus.Active,
            StorageTempClass = StorageTempClass.Frozen,
            IsLotTracked = true,
            WeightKg = 2m,
            LengthCm = 20m,
            WidthCm = 20m,
            HeightCm = 20m,
            VolumeCm3 = 8000m
        };
        db.Items.Add(item);
        db.Set<ItemCategoryMapping>().Add(new ItemCategoryMapping { ItemId = itemId, CategoryId = cat.Id });

        var freezerZone = new WarehouseZone
        {
            Id = Guid.NewGuid(),
            FacilityId = facId,
            ZoneCode = "Z-FRZ",
            Name = "Deep Freeze",
            ZoneType = WarehouseZoneType.ColdStorage,
            TempMinC = -25m,
            TempMaxC = -18m,
            IsActive = true
        };
        var minus16Zone = new WarehouseZone
        {
            Id = Guid.NewGuid(),
            FacilityId = facId,
            ZoneCode = "Z-M16",
            Name = "SubZero -16",
            ZoneType = WarehouseZoneType.ColdStorage,
            TempMinC = -17m,
            TempMaxC = -16m,
            IsActive = true
        };
        var hazmatZone = new WarehouseZone
        {
            Id = Guid.NewGuid(),
            FacilityId = facId,
            ZoneCode = "Z-HAZ",
            Name = "Hazmat Flammable",
            ZoneType = WarehouseZoneType.BulkStorage,
            IsHazmatApproved = true,
            AllowedHazardClassesCsv = "Flammable,Class3",
            IsActive = true
        };
        var ambientZone = new WarehouseZone
        {
            Id = Guid.NewGuid(),
            FacilityId = facId,
            ZoneCode = "Z-AMB",
            Name = "Ambient Bulk",
            ZoneType = WarehouseZoneType.BulkStorage,
            IsHazmatApproved = false,
            IsActive = true
        };
        db.WarehouseZones.AddRange(freezerZone, minus16Zone, hazmatZone, ambientZone);

        var locA = new Location
        {
            Id = Guid.NewGuid(),
            FacilityId = facId,
            ZoneId = freezerZone.Id,
            LocationCode = "FRZ-A1",
            Barcode = "FRZ-A1",
            LocationType = LocationType.Bin,
            Status = LocationStatus.Active,
            IsActive = true,
            IsStorable = true,
            IsPickable = true
        };
        var locB = new Location
        {
            Id = Guid.NewGuid(),
            FacilityId = facId,
            ZoneId = minus16Zone.Id,
            LocationCode = "M16-B1",
            Barcode = "M16-B1",
            LocationType = LocationType.Bin,
            Status = LocationStatus.Active,
            IsActive = true,
            IsStorable = true,
            IsPickable = true
        };
        db.Locations.AddRange(locA, locB);

        await db.SaveChangesAsync();

        return new SeedState(
            db, staffCtx, facId, clientAId, clientBId, staffId, clientUserId, driverUserId,
            itemId, cat.Id, freezerZone.Id, minus16Zone.Id, hazmatZone.Id, ambientZone.Id, locA.Id, locB.Id);
    }

    [Fact]
    public async Task PolicyResolution_ClientOverrideAndCategoryPrecedence_WorksDeterministically()
    {
        var s = await CreateSeededAsync();
        var auth = new PolicyMasterAuthorization(s.Db, s.StaffUser);
        var svc = new PolicyMasterService(s.Db, auth, s.StaffUser);

        // 1. FacilityDefault (no category) -> FEFO
        var facDefault = await svc.CreateAllocationPolicyAsync(
            new CreateAllocationPolicyRequest(null, s.FacilityId, null, AllocationStrategyType.FEFO, true, true, 5, 100),
            CancellationToken.None);
        Assert.Equal(PolicyScope.FacilityDefault, facDefault.PolicyScope);
        Assert.Null(facDefault.ClientId);

        // 2. FacilityDefault + Category -> Manual
        await svc.CreateAllocationPolicyAsync(
            new CreateAllocationPolicyRequest(null, s.FacilityId, s.CategoryId, AllocationStrategyType.Manual, true, true, 10, 50),
            CancellationToken.None);

        // Client B (no override) resolves FacilityDefault + Category
        var effB = await svc.ResolveEffectiveAllocationPolicyAsync(s.FacilityId, s.ClientBId, s.ItemId, CancellationToken.None);
        Assert.Equal(PolicyScope.FacilityDefault, effB.PolicyScope);
        Assert.Equal(AllocationStrategyType.Manual, effB.DefaultStrategy);

        // 3. ClientA override (general) -> FIFO, AllowMixedLots = false
        var cliOverride = await svc.CreateAllocationPolicyAsync(
            new CreateAllocationPolicyRequest(s.ClientAId, s.FacilityId, null, AllocationStrategyType.FIFO, true, false, 15, 20),
            CancellationToken.None);
        Assert.Equal(PolicyScope.ClientOverride, cliOverride.PolicyScope);

        // ClientA override beats FacilityDefault + Category!
        var effA = await svc.ResolveEffectiveAllocationPolicyAsync(s.FacilityId, s.ClientAId, s.ItemId, CancellationToken.None);
        Assert.Equal(PolicyScope.ClientOverride, effA.PolicyScope);
        Assert.Equal(AllocationStrategyType.FIFO, effA.DefaultStrategy);
        Assert.False(effA.AllowMixedLots);

        // PickingPolicy FacilityDefault + ClientOverride
        var pickFac = await svc.CreatePickingPolicyAsync(
            new CreatePickingPolicyRequest(null, s.FacilityId, null, "FAC-PICK-DEF"),
            CancellationToken.None);
        Assert.Equal(PolicyScope.FacilityDefault, pickFac.PolicyScope);

        var pickCli = await svc.CreatePickingPolicyAsync(
            new CreatePickingPolicyRequest(s.ClientAId, s.FacilityId, s.CategoryId, "CLI-PICK-CAT", AllowShortPick: false),
            CancellationToken.None);
        Assert.Equal(PolicyScope.ClientOverride, pickCli.PolicyScope);

        var effPick = await svc.ResolveEffectivePickingPolicyAsync(s.FacilityId, s.ClientAId, s.ItemId, CancellationToken.None);
        Assert.Equal("CLI-PICK-CAT", effPick.Name);
        Assert.False(effPick.AllowShortPick);
    }

    [Fact]
    public async Task PolicyHttpEndpoints_EnforceStaffVsClientVsDriverAuthorization()
    {
        var dbName = $"mdm24_http_{Guid.NewGuid():N}";
        var s = await CreateSeededAsync(dbName);

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Services.AddScoped<PolicyMasterAuthorization>();
        builder.Services.AddScoped<IPolicyMasterService, PolicyMasterService>();
        builder.Services.AddSingleton<IOperationalSafetyFloorValidator, OperationalSafetyFloorValidator>();
        builder.Services.AddScoped<ITenantProvider>(_ => new TestTenantProvider { BypassTenantFilter = true });
        builder.Services.AddSingleton<IDateTimeProvider>(new TestClock());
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
        builder.Services.AddControllers().AddApplicationPart(typeof(AllocationPoliciesController).Assembly);

        var app = builder.Build();
        app.UseMiddleware<ExceptionHandlingMiddleware>();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();

        using (var seedScope = app.Services.CreateScope())
        {
            var appDb = seedScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            appDb.Facilities.Add(new Facility { Id = s.FacilityId, FacilityCode = "FAC-24", Name = "MDM 2.4 Hub", IsActive = true });
            appDb.Clients.AddRange(
                new Client { Id = s.ClientAId, AccountCode = "CLI-A", NormalizedAccountCode = "CLI-A", CompanyName = "Client Alpha", Currency = "USD", Status = ClientStatus.Active },
                new Client { Id = s.ClientBId, AccountCode = "CLI-B", NormalizedAccountCode = "CLI-B", CompanyName = "Client Beta", Currency = "USD", Status = ClientStatus.Active });
            appDb.ClientFacilityAccesses.AddRange(
                new ClientFacilityAccess { ClientId = s.ClientAId, FacilityId = s.FacilityId, Status = FacilityAccessStatus.Active },
                new ClientFacilityAccess { ClientId = s.ClientBId, FacilityId = s.FacilityId, Status = FacilityAccessStatus.Active });
            appDb.Users.AddRange(
                new User { Id = s.StaffUserId, Email = "staff24@nexus.local", FirstName = "Staff", LastName = "Admin", PasswordHash = "h", UserType = UserType.Staff, AssignedFacilityId = s.FacilityId, Status = UserStatus.Active },
                new User { Id = s.ClientUserId, Email = "clienta24@nexus.local", FirstName = "Client", LastName = "User", PasswordHash = "h", UserType = UserType.Client, ClientId = s.ClientAId, Status = UserStatus.Active },
                new User { Id = s.DriverUserId, Email = "driver24@nexus.local", FirstName = "Driver", LastName = "User", PasswordHash = "h", UserType = UserType.Driver, Status = UserStatus.Active });
            appDb.ItemCategories.Add(new ItemCategory { Id = s.CategoryId, CategoryCode = "CAT-COLD", CategoryName = "Cold Chain", IsActive = true });
            await appDb.SaveChangesAsync();
        }

        var client = app.GetTestClient();

        string MakeToken(Guid userId, UserType userType, Guid? facId, Guid? clientId, bool superAdmin, params string[] perms)
        {
            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, userId.ToString()),
                new(JwtRegisteredClaimNames.Sub, userId.ToString()),
                new("user_type", userType.ToString())
            };
            if (facId.HasValue) claims.Add(new("facility_id", facId.Value.ToString()));
            if (clientId.HasValue) claims.Add(new("client_id", clientId.Value.ToString()));
            if (superAdmin) claims.Add(new("is_super_admin", "true"));
            foreach (var p in perms) claims.Add(new("permission", p));

            var creds = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtSecret)), SecurityAlgorithms.HmacSha256);
            var jwt = new JwtSecurityToken(JwtIssuer, JwtAudience, claims, expires: DateTime.UtcNow.AddHours(1), signingCredentials: creds);
            return new JwtSecurityTokenHandler().WriteToken(jwt);
        }

        var staffToken = MakeToken(s.StaffUserId, UserType.Staff, s.FacilityId, null, true,
            Permissions.Outbound.OrdersView, Permissions.Outbound.OrdersManage);
        var clientToken = MakeToken(s.ClientUserId, UserType.Client, null, s.ClientAId, false,
            Permissions.Outbound.OrdersView, Permissions.Outbound.OrdersManage);
        var driverToken = MakeToken(s.DriverUserId, UserType.Driver, null, null, false,
            Permissions.Outbound.OrdersView, Permissions.Outbound.OrdersManage);

        // 1. Staff creates FacilityDefault -> 201 Created
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", staffToken);
        var staffRes = await client.PostAsJsonAsync("/api/v1/outbound/allocation-policies",
            new CreateAllocationPolicyRequest(null, s.FacilityId, null));
        Assert.True(staffRes.StatusCode == HttpStatusCode.Created, $"Expected Created, got {staffRes.StatusCode}: {await staffRes.Content.ReadAsStringAsync()}");

        // 2. Client tries to create FacilityDefault -> 403 Forbidden
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", clientToken);
        var clientFacRes = await client.PostAsJsonAsync("/api/v1/outbound/allocation-policies",
            new CreateAllocationPolicyRequest(null, s.FacilityId, s.CategoryId));
        Assert.Equal(HttpStatusCode.Forbidden, clientFacRes.StatusCode);

        // 3. Client tries to create override for ClientB -> 403 Forbidden
        var clientOtherRes = await client.PostAsJsonAsync("/api/v1/outbound/allocation-policies",
            new CreateAllocationPolicyRequest(s.ClientBId, s.FacilityId, null));
        Assert.Equal(HttpStatusCode.Forbidden, clientOtherRes.StatusCode);

        // 4. Client creates own ClientOverride -> 201 Created
        var clientOwnRes = await client.PostAsJsonAsync("/api/v1/outbound/allocation-policies",
            new CreateAllocationPolicyRequest(s.ClientAId, s.FacilityId, null));
        Assert.Equal(HttpStatusCode.Created, clientOwnRes.StatusCode);

        // 5. Driver rejected -> 403 Forbidden
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", driverToken);
        var driverRes = await client.GetAsync($"/api/v1/outbound/allocation-policies?facilityId={s.FacilityId}");
        Assert.Equal(HttpStatusCode.Forbidden, driverRes.StatusCode);

        await app.DisposeAsync();
    }

    [Fact]
    public void OperationalSafetyFloor_UnifiesFrozenMinus18AndHazmatAcrossConsumers()
    {
        var validator = OperationalSafetyFloorValidator.Instance;

        var frozenZone = new WarehouseZone { ZoneCode = "Z-FRZ", ZoneType = WarehouseZoneType.ColdStorage, TempMinC = -24m, TempMaxC = -18m };
        var minus16Zone = new WarehouseZone { ZoneCode = "Z-M16", ZoneType = WarehouseZoneType.ColdStorage, TempMinC = -17m, TempMaxC = -16m };
        var frozenItem = new Item { Sku = "FRZ-1", StorageTempClass = StorageTempClass.Frozen };

        Assert.True(validator.EvaluateThermalCompatibility(frozenZone, StorageTempClass.Frozen, "FRZ-1", "A1").IsSafe);
        Assert.False(validator.EvaluateThermalCompatibility(minus16Zone, StorageTempClass.Frozen, "FRZ-1", "B1").IsSafe);

        // AllocationCandidateFilter uses the same -18C floor (rejects -16C ColdStorage)
        var filter = new AllocationCandidateFilter();
        var stockMinus16 = new StockOnHand
        {
            ClientId = Guid.NewGuid(),
            FacilityId = Guid.NewGuid(),
            ItemId = Guid.NewGuid(),
            QtyAvailable = 10m,
            Item = frozenItem,
            Location = new Location
            {
                LocationCode = "B1",
                IsActive = true,
                Status = LocationStatus.Active,
                IsStorable = true,
                IsPickable = true,
                Zone = minus16Zone
            }
        };
        var res = filter.Evaluate(stockMinus16, new AllocationRequest
        {
            ClientId = stockMinus16.ClientId,
            FacilityId = stockMinus16.FacilityId,
            ItemId = stockMinus16.ItemId,
            QuantityRequested = 5m
        });
        Assert.False(res.IsEligible);
        Assert.Equal(ShortageReason.TempClassMismatch, res.IneligibilityReason);

        // Hazmat fail-closed
        var hazItem = new Item { Sku = "HAZ-FLAM", HazardClassification = HazardClassification.Flammable, HazardClass = "Flammable" };
        var unapprovedZone = new WarehouseZone { ZoneCode = "Z-AMB", IsHazmatApproved = false };
        var approvedCorrosiveOnly = new WarehouseZone { ZoneCode = "Z-COR", IsHazmatApproved = true, AllowedHazardClassesCsv = "Corrosive" };
        var approvedFlammable = new WarehouseZone { ZoneCode = "Z-FLM", IsHazmatApproved = true, AllowedHazardClassesCsv = "Flammable,Class3" };

        Assert.False(validator.EvaluateHazmatCompatibility(unapprovedZone, null, hazItem, "L1").IsSafe);
        Assert.False(validator.EvaluateHazmatCompatibility(approvedCorrosiveOnly, null, hazItem, "L2").IsSafe);
        Assert.True(validator.EvaluateHazmatCompatibility(approvedFlammable, null, hazItem, "L3").IsSafe);
    }

    [Fact]
    public async Task AllocationEngine_AllowMixedLotsFalse_NeverMixesLotsAcrossFallbackOrMultiBin()
    {
        var s = await CreateSeededAsync();
        s.Db.AllocationPolicies.Add(new AllocationPolicy
        {
            ClientId = s.ClientAId,
            PolicyScope = PolicyScope.ClientOverride,
            FacilityId = s.FacilityId,
            DefaultStrategy = AllocationStrategyType.FIFO,
            AllowPartialAllocation = true,
            AllowMixedLots = false,
            IsActive = true
        });

        var lot1 = new InventoryLot { Id = Guid.NewGuid(), ClientId = s.ClientAId, ItemId = s.ItemId, LotNumber = "LOT-1", QaStatus = LotQaStatus.Released, ExpirationDate = DateTime.UtcNow.AddDays(60) };
        var lot2 = new InventoryLot { Id = Guid.NewGuid(), ClientId = s.ClientAId, ItemId = s.ItemId, LotNumber = "LOT-2", QaStatus = LotQaStatus.Released, ExpirationDate = DateTime.UtcNow.AddDays(90) };
        s.Db.InventoryLots.AddRange(lot1, lot2);

        s.Db.StockOnHand.AddRange(
            new StockOnHand { Id = Guid.NewGuid(), ClientId = s.ClientAId, FacilityId = s.FacilityId, ItemId = s.ItemId, LocationId = s.LocationAId, LotId = lot1.Id, QtyAvailable = 4m, ReceivedAtUtc = DateTime.UtcNow.AddDays(-5) },
            new StockOnHand { Id = Guid.NewGuid(), ClientId = s.ClientAId, FacilityId = s.FacilityId, ItemId = s.ItemId, LocationId = s.LocationAId, LotId = lot2.Id, QtyAvailable = 10m, ReceivedAtUtc = DateTime.UtcNow.AddDays(-2) }
        );
        await s.Db.SaveChangesAsync();

        var filter = new AllocationCandidateFilter();
        var resolver = new AllocationStrategyResolver([new FifoAllocationStrategy(s.Db, filter), new FefoAllocationStrategy(s.Db, filter)]);
        var engine = new AllocationEngine(s.Db, resolver, filter);

        // Request 8 units: lot2 has 10 (satisfies full demand on a single lot), lot1 only has 4 -> must pick lot2 only, never mix!
        var plan = await engine.PlanLineAllocationAsync(new AllocationRequest
        {
            ClientId = s.ClientAId,
            FacilityId = s.FacilityId,
            OutboundOrderId = Guid.NewGuid(),
            OutboundOrderLineId = Guid.NewGuid(),
            ItemId = s.ItemId,
            QuantityRequested = 8m
        });

        Assert.Equal(8m, plan.QuantityPlanned);
        Assert.Single(plan.CandidateAllocations);
        Assert.Equal(lot2.Id, plan.CandidateAllocations[0].LotId);
    }

    [Fact]
    public async Task Mdm23N01_ShortPickAndCancelOrder_RestoreStockAndReleaseAllocations()
    {
        var s = await CreateSeededAsync();
        var lot = new InventoryLot { Id = Guid.NewGuid(), ClientId = s.ClientAId, ItemId = s.ItemId, LotNumber = "LOT-RES", QaStatus = LotQaStatus.Released };
        s.Db.InventoryLots.Add(lot);

        var stock = new StockOnHand
        {
            Id = Guid.NewGuid(),
            ClientId = s.ClientAId,
            FacilityId = s.FacilityId,
            ItemId = s.ItemId,
            LocationId = s.LocationAId,
            LotId = lot.Id,
            QtyAvailable = 5m,
            QtyAllocated = 5m
        };
        s.Db.StockOnHand.Add(stock);

        var order = new OutboundOrder
        {
            Id = Guid.NewGuid(),
            ClientId = s.ClientAId,
            FacilityId = s.FacilityId,
            OrderNumber = "SO-N01-1",
            Status = OutboundOrderStatus.Allocated
        };
        var line = new OutboundOrderLine
        {
            Id = Guid.NewGuid(),
            OutboundOrderId = order.Id,
            LineNumber = 1,
            ItemId = s.ItemId,
            QuantityOrdered = 5m,
            QuantityAllocated = 5m,
            Status = OutboundOrderLineStatus.Allocated
        };
        order.Lines.Add(line);

        var alloc = new InventoryAllocation
        {
            Id = Guid.NewGuid(),
            ClientId = s.ClientAId,
            FacilityId = s.FacilityId,
            OutboundOrderId = order.Id,
            OutboundOrderLineId = line.Id,
            StockOnHandId = stock.Id,
            ItemId = s.ItemId,
            LocationId = s.LocationAId,
            LotId = lot.Id,
            QuantityRequested = 5m,
            QuantityAllocated = 5m,
            Status = AllocationStatus.Allocated
        };
        order.Allocations.Add(alloc);
        line.Allocations.Add(alloc);

        var wave = new PickWave
        {
            Id = Guid.NewGuid(),
            FacilityId = s.FacilityId,
            WaveNumber = "WV-N01",
            Status = PickWaveStatus.Released
        };
        var pickTask = new PickTask
        {
            Id = Guid.NewGuid(),
            ClientId = s.ClientAId,
            FacilityId = s.FacilityId,
            PickWaveId = wave.Id,
            OutboundOrderId = order.Id,
            OutboundOrderLineId = line.Id,
            InventoryAllocationId = alloc.Id,
            StockOnHandId = stock.Id,
            ItemId = s.ItemId,
            SourceLocationId = s.LocationAId,
            LotId = lot.Id,
            QuantityToPick = 5m,
            Status = PickTaskStatus.Pending,
            AssignedUserId = s.StaffUserId
        };
        wave.Tasks.Add(pickTask);
        s.Db.OutboundOrders.Add(order);
        s.Db.PickWaves.Add(wave);
        await s.Db.SaveChangesAsync();

        // 1. Short pick with 0 picked -> restores QtyAllocated to QtyAvailable!
        var pickSvc = new PickExecutionService(s.Db, NullLogger<PickExecutionService>.Instance);
        await pickSvc.ReportShortPickAsync(new ReportShortPickRequest
        {
            PickTaskId = pickTask.Id,
            QuantityPicked = 0m,
            Reason = ShortPickReason.BinEmpty,
            UserId = s.StaffUserId
        });

        Assert.Equal(0m, stock.QtyAllocated);
        Assert.Equal(10m, stock.QtyAvailable);
        Assert.Equal(AllocationStatus.Released, alloc.Status);

        // 2. Now test CancelOutboundOrderCommand on an allocated order
        stock.QtyAvailable = 6m;
        stock.QtyAllocated = 4m;
        var order2 = new OutboundOrder
        {
            Id = Guid.NewGuid(),
            ClientId = s.ClientAId,
            FacilityId = s.FacilityId,
            OrderNumber = "SO-N01-CANCEL",
            Status = OutboundOrderStatus.Allocated
        };
        var line2 = new OutboundOrderLine
        {
            Id = Guid.NewGuid(),
            OutboundOrderId = order2.Id,
            LineNumber = 1,
            ItemId = s.ItemId,
            QuantityOrdered = 4m,
            QuantityAllocated = 4m,
            Status = OutboundOrderLineStatus.Allocated
        };
        order2.Lines.Add(line2);
        var alloc2 = new InventoryAllocation
        {
            Id = Guid.NewGuid(),
            ClientId = s.ClientAId,
            FacilityId = s.FacilityId,
            OutboundOrderId = order2.Id,
            OutboundOrderLineId = line2.Id,
            StockOnHandId = stock.Id,
            ItemId = s.ItemId,
            LocationId = s.LocationAId,
            LotId = lot.Id,
            QuantityRequested = 4m,
            QuantityAllocated = 4m,
            Status = AllocationStatus.Allocated
        };
        order2.Allocations.Add(alloc2);
        line2.Allocations.Add(alloc2);
        s.Db.OutboundOrders.Add(order2);
        await s.Db.SaveChangesAsync();

        var cancelHandler = new CancelOutboundOrderCommandHandler(
            s.Db,
            new TestTenantProvider { BypassTenantFilter = true },
            s.StaffUser);
        var cancelledDto = await cancelHandler.Handle(
            new CancelOutboundOrderCommand { OrderId = order2.Id, Reason = "Customer cancelled" },
            CancellationToken.None);

        Assert.Equal(OutboundOrderStatus.Cancelled, cancelledDto.Status);
        Assert.Equal(0m, stock.QtyAllocated);
        Assert.Equal(10m, stock.QtyAvailable);
        Assert.Equal(AllocationStatus.Released, alloc2.Status);
    }

    [Fact]
    public async Task ConfigurationScopeMapper_TracksPolicyEntitiesEpochs()
    {
        var s = await CreateSeededAsync();
        s.Db.AllocationPolicies.Add(new AllocationPolicy { ClientId = null, PolicyScope = PolicyScope.FacilityDefault, FacilityId = s.FacilityId });
        s.Db.PickingPolicies.Add(new PickingPolicy { ClientId = s.ClientAId, PolicyScope = PolicyScope.ClientOverride, FacilityId = s.FacilityId, Name = "P1" });
        await s.Db.SaveChangesAsync();

        var epochs = await s.Db.ConfigurationScopeEpochs.AsNoTracking().ToListAsync();
        Assert.Contains(epochs, x => x.ScopeType == ConfigurationScopeType.Facility && string.Equals(x.ScopeKey, s.FacilityId.ToString("D"), StringComparison.OrdinalIgnoreCase));
        Assert.Contains(epochs, x => x.ScopeType == ConfigurationScopeType.Client && string.Equals(x.ScopeKey, s.ClientAId.ToString("D"), StringComparison.OrdinalIgnoreCase));
        Assert.Contains(epochs, x => x.ScopeType == ConfigurationScopeType.Global);
    }

    private sealed class TestClock : IDateTimeProvider
    {
        public DateTime UtcNow => DateTime.UtcNow;
    }
}
