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

        var superRole = new Role { RoleName = SystemRoles.SuperAdmin, IsSystemRole = true };
        var clientRole = new Role { RoleName = SystemRoles.ClientAdmin, IsSystemRole = true };
        var driverRole = new Role { RoleName = SystemRoles.Driver, IsSystemRole = true };
        db.Roles.AddRange(superRole, clientRole, driverRole);
        await db.SaveChangesAsync();
        foreach (var perm in Permissions.GetAllPermissions())
        {
            db.RolePermissions.Add(new RolePermission { RoleId = superRole.Id, PermissionKey = perm, AccessLevel = AccessLevel.Admin });
        }
        db.RolePermissions.AddRange(
            new RolePermission { RoleId = clientRole.Id, PermissionKey = Permissions.Outbound.OrdersView, AccessLevel = AccessLevel.Write },
            new RolePermission { RoleId = clientRole.Id, PermissionKey = Permissions.Outbound.OrdersManage, AccessLevel = AccessLevel.Write },
            new RolePermission { RoleId = clientRole.Id, PermissionKey = Permissions.Inbound.PutawayRules, AccessLevel = AccessLevel.Write },
            new RolePermission { RoleId = driverRole.Id, PermissionKey = Permissions.Outbound.OrdersView, AccessLevel = AccessLevel.Write },
            new RolePermission { RoleId = driverRole.Id, PermissionKey = Permissions.Outbound.OrdersManage, AccessLevel = AccessLevel.Write });
        db.UserRoles.AddRange(
            new UserRole { UserId = staffId, RoleId = superRole.Id },
            new UserRole { UserId = clientUserId, RoleId = clientRole.Id },
            new UserRole { UserId = driverUserId, RoleId = driverRole.Id });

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
            var httpSuperRole = new Role { RoleName = SystemRoles.SuperAdmin, IsSystemRole = true };
            var httpClientRole = new Role { RoleName = SystemRoles.ClientAdmin, IsSystemRole = true };
            var httpDriverRole = new Role { RoleName = SystemRoles.Driver, IsSystemRole = true };
            appDb.Roles.AddRange(httpSuperRole, httpClientRole, httpDriverRole);
            await appDb.SaveChangesAsync();
            foreach (var perm in Permissions.GetAllPermissions())
                appDb.RolePermissions.Add(new RolePermission { RoleId = httpSuperRole.Id, PermissionKey = perm, AccessLevel = AccessLevel.Admin });
            appDb.RolePermissions.AddRange(
                new RolePermission { RoleId = httpClientRole.Id, PermissionKey = Permissions.Outbound.OrdersView, AccessLevel = AccessLevel.Write },
                new RolePermission { RoleId = httpClientRole.Id, PermissionKey = Permissions.Outbound.OrdersManage, AccessLevel = AccessLevel.Write },
                new RolePermission { RoleId = httpDriverRole.Id, PermissionKey = Permissions.Outbound.OrdersView, AccessLevel = AccessLevel.Write },
                new RolePermission { RoleId = httpDriverRole.Id, PermissionKey = Permissions.Outbound.OrdersManage, AccessLevel = AccessLevel.Write });
            appDb.UserRoles.AddRange(
                new UserRole { UserId = s.StaffUserId, RoleId = httpSuperRole.Id },
                new UserRole { UserId = s.ClientUserId, RoleId = httpClientRole.Id },
                new UserRole { UserId = s.DriverUserId, RoleId = httpDriverRole.Id });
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

    [Fact]
    public async Task Mdm24R01_ForgedSuperAdminAndEmptyGuidAndGlobalPolicyScope_AreEnforced()
    {
        var s = await CreateSeededAsync();
        var forgedAdminId = Guid.NewGuid();
        var nonSuperStaffId = Guid.NewGuid();
        var staffRole = new Role { RoleName = "WarehouseManager" };
        s.Db.Roles.Add(staffRole);
        await s.Db.SaveChangesAsync();
        s.Db.RolePermissions.Add(new RolePermission { RoleId = staffRole.Id, PermissionKey = Permissions.Outbound.OrdersManage, AccessLevel = AccessLevel.Write });
        s.Db.Users.AddRange(
            new User
            {
                Id = forgedAdminId,
                Email = "forged@nexus.local",
                FirstName = "Forged",
                LastName = "Admin",
                PasswordHash = "h",
                UserType = UserType.Staff,
                AssignedFacilityId = s.FacilityId,
                Status = UserStatus.Active
            },
            new User
            {
                Id = nonSuperStaffId,
                Email = "mgr@nexus.local",
                FirstName = "Fac",
                LastName = "Mgr",
                PasswordHash = "h",
                UserType = UserType.Staff,
                AssignedFacilityId = s.FacilityId,
                Status = UserStatus.Active
            });
        s.Db.UserRoles.Add(new UserRole { UserId = nonSuperStaffId, RoleId = staffRole.Id });
        await s.Db.SaveChangesAsync();

        // 1. Forged SuperAdmin claim without DB SuperAdmin role -> ForbiddenException
        var forgedCtx = new TestCurrentUserContext
        {
            UserId = forgedAdminId,
            FacilityId = s.FacilityId,
            UserType = UserType.Staff,
            RolesList = [SystemRoles.SuperAdmin],
            PermissionsList = Permissions.GetAllPermissions().ToList()
        };
        var forgedSvc = new PolicyMasterService(s.Db, new PolicyMasterAuthorization(s.Db, forgedCtx), forgedCtx);
        await Assert.ThrowsAsync<Warehouse3PL.Domain.Exceptions.ForbiddenException>(() =>
            forgedSvc.CreateAllocationPolicyAsync(new CreateAllocationPolicyRequest(null, s.FacilityId, null), CancellationToken.None));

        // 2. Non-SuperAdmin staff cannot pass Guid.Empty for ClientId or FacilityId
        var mgrCtx = new TestCurrentUserContext
        {
            UserId = nonSuperStaffId,
            FacilityId = s.FacilityId,
            UserType = UserType.Staff,
            RolesList = ["WarehouseManager"],
            PermissionsList = [Permissions.Outbound.OrdersManage]
        };
        var mgrSvc = new PolicyMasterService(s.Db, new PolicyMasterAuthorization(s.Db, mgrCtx), mgrCtx);
        await Assert.ThrowsAsync<Warehouse3PL.Domain.Exceptions.ValidationException>(() =>
            mgrSvc.CreateAllocationPolicyAsync(new CreateAllocationPolicyRequest(null, Guid.Empty, null), CancellationToken.None));
        await Assert.ThrowsAsync<Warehouse3PL.Domain.Exceptions.ValidationException>(() =>
            mgrSvc.CreateAllocationPolicyAsync(new CreateAllocationPolicyRequest(Guid.Empty, s.FacilityId, null), CancellationToken.None));

        // 3. DB SuperAdmin CAN create FacilityDefault policy (ClientId = null)
        var adminSvc = new PolicyMasterService(s.Db, new PolicyMasterAuthorization(s.Db, s.StaffUser), s.StaffUser);
        var defaultPolicy = await adminSvc.CreateAllocationPolicyAsync(new CreateAllocationPolicyRequest(null, s.FacilityId, null), CancellationToken.None);
        Assert.Null(defaultPolicy.ClientId);
        Assert.Equal(s.FacilityId, defaultPolicy.FacilityId);
    }

    [Fact]
    public async Task Mdm24R02_MultiCategoryResolution_And_SlottingReadDoesNotPersist()
    {
        var s = await CreateSeededAsync();
        var secondCat = new ItemCategory { CategoryCode = "CAT-DRY-2", CategoryName = "Second Cat", IsActive = true };
        s.Db.ItemCategories.Add(secondCat);
        await s.Db.SaveChangesAsync();

        s.Db.Set<ItemCategoryMapping>().Add(new ItemCategoryMapping { ItemId = s.ItemId, CategoryId = secondCat.Id });
        await s.Db.SaveChangesAsync();

        var svc = new PolicyMasterService(s.Db, new PolicyMasterAuthorization(s.Db, s.StaffUser), s.StaffUser);
        // Create policy for secondCat only -> must still resolve even though item has multiple categories!
        await svc.CreateAllocationPolicyAsync(new CreateAllocationPolicyRequest(s.ClientAId, s.FacilityId, secondCat.Id, DefaultStrategy: AllocationStrategyType.FEFO, Priority: 5), CancellationToken.None);

        var resolved = await svc.ResolveEffectiveAllocationPolicyAsync(s.FacilityId, s.ClientAId, s.ItemId, CancellationToken.None);
        Assert.Equal(secondCat.Id, resolved.ItemCategoryId);
        Assert.Equal(AllocationStrategyType.FEFO, resolved.DefaultStrategy);

        // Unsupported PickRouteMode & PickingMethod rejected
        await Assert.ThrowsAsync<Warehouse3PL.Domain.Exceptions.ValidationException>(() =>
            svc.CreatePickingPolicyAsync(new CreatePickingPolicyRequest(s.ClientAId, s.FacilityId, null, "BadRoute", RouteMode: PickRouteMode.ShortestPath), CancellationToken.None));
        await Assert.ThrowsAsync<Warehouse3PL.Domain.Exceptions.ValidationException>(() =>
            svc.CreatePickingPolicyAsync(new CreatePickingPolicyRequest(s.ClientAId, s.FacilityId, null, "BadMethod", PickingMethod: PickingMethod.Wave), CancellationToken.None));

        // SlottingOptimizationService.GetActivePolicyForFacilityAsync must NOT persist default policy on read
        var slottingSvc = new Warehouse3PL.Infrastructure.Services.Analytics.SlottingOptimizationService(s.Db, s.StaffUser, NullLogger<Warehouse3PL.Infrastructure.Services.Analytics.SlottingOptimizationService>.Instance);
        var activePolicy = await slottingSvc.GetActivePolicyForFacilityAsync(s.FacilityId);
        Assert.Equal(0, await s.Db.SlottingPolicies.CountAsync());
        Assert.Equal(s.FacilityId, activePolicy.FacilityId);
    }

    [Fact]
    public async Task Mdm24R03_HazmatProfileCannotBypassUnapprovedZone_And_UnknownHazardRejected_And_ExpiredLotNotRestoredToAvailable()
    {
        var s = await CreateSeededAsync();
        var unapprovedZone = new WarehouseZone { ZoneCode = "Z-NOHAZ", IsHazmatApproved = false };
        var approvedProfile = new LocationStorageProfile { IsHazmatApproved = true };
        var hazItem = new Item { Sku = "SKU-HAZ-X", HazardClassification = HazardClassification.Flammable };

        // StorageProfile.IsHazmatApproved=true MUST NOT bypass unapproved zone
        var bypassRes = OperationalSafetyFloorValidator.Instance.EvaluateHazmatCompatibility(unapprovedZone, approvedProfile, hazItem, "LOC-NOHAZ");
        Assert.False(bypassRes.IsSafe);

        // Unknown / unsupported hazard classification rejected
        var unknownEnumItem = new Item { Sku = "SKU-UNK", HazardClassification = (HazardClassification)999 };
        var unkRes = OperationalSafetyFloorValidator.Instance.EvaluateHazmatCompatibility(
            new WarehouseZone { ZoneCode = "Z-OK", IsHazmatApproved = true }, null, unknownEnumItem, "LOC-OK");
        Assert.False(unkRes.IsSafe);

        // Expired lot restoration must quarantine instead of restoring to QtyAvailable
        var expiredLot = new InventoryLot
        {
            Id = Guid.NewGuid(),
            ClientId = s.ClientAId,
            ItemId = s.ItemId,
            LotNumber = "LOT-EXP",
            QaStatus = LotQaStatus.Released,
            ExpirationDate = DateTime.UtcNow.AddDays(-1)
        };
        var stock = new StockOnHand { Lot = expiredLot, QtyAvailable = 0m, QtyAllocated = 5m };
        stock.RestoreAllocatedQuantity(5m);
        Assert.Equal(0m, stock.QtyAllocated);
        Assert.Equal(0m, stock.QtyAvailable);
        Assert.Equal(5m, stock.QtyQuarantined);
    }

    [Fact]
    public async Task Mdm24F01_RevokedDbFacilityCannotUseTokenClaim_And_DeactivatedCategoryOrZoneRejectedOnActivation()
    {
        var s = await CreateSeededAsync();
        var revokedFacStaffId = Guid.NewGuid();
        var mgrRole = new Role { RoleName = "MgrF01" };
        s.Db.Roles.Add(mgrRole);
        await s.Db.SaveChangesAsync();
        s.Db.RolePermissions.AddRange(
            new RolePermission { RoleId = mgrRole.Id, PermissionKey = Permissions.Outbound.OrdersManage, AccessLevel = AccessLevel.Write },
            new RolePermission { RoleId = mgrRole.Id, PermissionKey = Permissions.Inbound.PutawayRules, AccessLevel = AccessLevel.Write });
        s.Db.Users.Add(new User
        {
            Id = revokedFacStaffId,
            Email = "revokedfac@nexus.local",
            FirstName = "Revoked",
            LastName = "Fac",
            PasswordHash = "h",
            UserType = UserType.Staff,
            AssignedFacilityId = null, // Revoked / missing in DB!
            Status = UserStatus.Active
        });
        s.Db.UserRoles.Add(new UserRole { UserId = revokedFacStaffId, RoleId = mgrRole.Id });
        await s.Db.SaveChangesAsync();

        // Token claims FacilityId = s.FacilityId, but DB AssignedFacilityId is null -> ForbiddenException
        var staleTokenCtx = new TestCurrentUserContext
        {
            UserId = revokedFacStaffId,
            FacilityId = s.FacilityId,
            UserType = UserType.Staff,
            RolesList = ["MgrF01"],
            PermissionsList = [Permissions.Outbound.OrdersManage, Permissions.Inbound.PutawayRules]
        };
        var staleSvc = new PolicyMasterService(s.Db, new PolicyMasterAuthorization(s.Db, staleTokenCtx), staleTokenCtx);
        await Assert.ThrowsAsync<Warehouse3PL.Domain.Exceptions.ForbiddenException>(() =>
            staleSvc.CreateAllocationPolicyAsync(new CreateAllocationPolicyRequest(s.ClientAId, s.FacilityId, null), CancellationToken.None));

        // Category/zone invalidation blocks reactivation of policy referencing deactivated category/zone
        var adminSvc = new PolicyMasterService(s.Db, new PolicyMasterAuthorization(s.Db, s.StaffUser), s.StaffUser);
        var tempCat = new ItemCategory { CategoryCode = "CAT-F01", CategoryName = "F01 Cat", IsActive = true };
        s.Db.ItemCategories.Add(tempCat);
        await s.Db.SaveChangesAsync();

        var createPutawayHandler = new Warehouse3PL.Application.Features.Putaway.Strategies.Commands.CreatePutawayStrategy.CreatePutawayStrategyCommandHandler(
            s.Db, s.StaffUser, new PolicyMasterAuthorization(s.Db, s.StaffUser));
        var rule = await createPutawayHandler.Handle(new Warehouse3PL.Application.Features.Putaway.Strategies.Commands.CreatePutawayStrategy.CreatePutawayStrategyCommand
        {
            ClientId = s.ClientAId,
            FacilityId = s.FacilityId,
            ItemCategoryId = tempCat.Id,
            PreferredZoneId = s.AmbientZoneId,
            Sequence = 1,
            RuleName = "F01-Rule"
        }, CancellationToken.None);
        await adminSvc.SetPutawayStrategyStatusAsync(rule.Id, false, CancellationToken.None);

        var zone = await s.Db.WarehouseZones.FirstAsync(z => z.Id == s.AmbientZoneId);
        zone.IsActive = false;
        await s.Db.SaveChangesAsync();

        await Assert.ThrowsAsync<Warehouse3PL.Domain.Exceptions.EntityNotFoundException>(() =>
            adminSvc.SetPutawayStrategyStatusAsync(rule.Id, true, CancellationToken.None));
    }

    [Fact]
    public async Task Mdm24F02_EmptyHazmatAllowlistAndFreeTextRejected_And_CompatibleAccepted()
    {
        var s = await CreateSeededAsync();

        // 1. Approved zone with empty AllowedHazardClassesCsv must fail closed
        var emptyCsvZone = new WarehouseZone { ZoneCode = "Z-EMPTY", IsHazmatApproved = true, AllowedHazardClassesCsv = null };
        var flamItem = new Item { Sku = "SKU-FLAM-F02", HazardClassification = HazardClassification.Flammable, HazardClass = "Flammable" };
        Assert.False(OperationalSafetyFloorValidator.Instance.EvaluateHazmatCompatibility(emptyCsvZone, null, flamItem, "LOC-E").IsSafe);

        // 2. Arbitrary unrecognized free-text hazard classification rejected
        var customItem = new Item { Sku = "SKU-CUSTOM-F02", HazardClassification = HazardClassification.None, HazardClass = "FOOBAR_CUSTOM_99" };
        var validZone = new WarehouseZone { ZoneCode = "Z-VALID", IsHazmatApproved = true, AllowedHazardClassesCsv = "Flammable,FOOBAR_CUSTOM_99" };
        Assert.False(OperationalSafetyFloorValidator.Instance.EvaluateHazmatCompatibility(validZone, null, customItem, "LOC-V").IsSafe);

        // 3. Known compatible hazardous stock accepted
        var compatZone = new WarehouseZone { ZoneCode = "Z-COMPAT", IsHazmatApproved = true, AllowedHazardClassesCsv = "Flammable,Class3" };
        Assert.True(OperationalSafetyFloorValidator.Instance.EvaluateHazmatCompatibility(compatZone, null, flamItem, "LOC-C").IsSafe);

        // 4. Zone creation handler rejects unrecognized hazard token or empty allowlist when IsHazmatApproved=true
        var zoneHandler = new Warehouse3PL.Application.Features.WarehouseMaster.CreateWarehouseZoneCommandHandler(
            s.Db, new WarehouseMasterAuthorization(s.Db, s.StaffUser));
        await Assert.ThrowsAsync<Warehouse3PL.Domain.Exceptions.ValidationException>(() =>
            zoneHandler.Handle(new Warehouse3PL.Application.Features.WarehouseMaster.CreateWarehouseZoneCommand
            {
                FacilityId = s.FacilityId,
                ZoneCode = "Z-BAD-1",
                Name = "Bad Hazmat 1",
                IsHazmatApproved = true,
                AllowedHazardClassesCsv = null
            }, CancellationToken.None));
        await Assert.ThrowsAsync<Warehouse3PL.Domain.Exceptions.ValidationException>(() =>
            zoneHandler.Handle(new Warehouse3PL.Application.Features.WarehouseMaster.CreateWarehouseZoneCommand
            {
                FacilityId = s.FacilityId,
                ZoneCode = "Z-BAD-2",
                Name = "Bad Hazmat 2",
                IsHazmatApproved = true,
                AllowedHazardClassesCsv = "UNRECOGNIZED_TOKEN"
            }, CancellationToken.None));
    }

    [Fact]
    public async Task Mdm24F03_ZeroShippedOrderBlockedUnderNoPartialShipments_And_UnscopedBlindReceivingEnforcesAsn()
    {
        var s = await CreateSeededAsync();

        // 1. ClientOperationalPreference: RequireAsnBeforeReceiving=true & AllowPartialShipments=false
        s.Db.ClientOperationalPreferences.Add(new ClientOperationalPreference
        {
            ClientId = s.ClientAId,
            FacilityId = s.FacilityId,
            RequireAsnBeforeReceiving = true,
            AllowPartialShipments = false,
            IsActive = true
        });

        // 2. Initially unscoped blind-receiving session (ClientId = null, AsnId = null)
        var blindSession = new Warehouse3PL.Domain.Entities.Inbound.ReceivingSession
        {
            Id = Guid.NewGuid(),
            FacilityId = s.FacilityId,
            ClientId = null,
            AsnId = null,
            SessionNumber = "RCV-BLIND-F03",
            Status = ReceivingStatus.Started,
            IsBlindReceiving = true,
            IsSupervisorApproved = true,
            StartedAtUtc = DateTime.UtcNow
        };
        s.Db.ReceivingSessions.Add(blindSession);
        await s.Db.SaveChangesAsync();

        var scanHandler = new Warehouse3PL.Application.Features.Inbound.Receiving.Commands.ScanReceiptLine.ScanReceiptLineCommandHandler(
            s.Db,
            new WarehouseOperationalAuthorization(s.Db, s.StaffUser));

        await Assert.ThrowsAsync<Warehouse3PL.Domain.Exceptions.ValidationException>(() =>
            scanHandler.Handle(new Warehouse3PL.Application.Features.Inbound.Receiving.Commands.ScanReceiptLine.ScanReceiptLineCommand
            {
                ReceivingSessionId = blindSession.Id,
                ItemId = s.ItemId,
                QuantityReceived = 5m,
                LotNumber = "LOT-BLIND-1",
                ExpirationDate = DateTime.UtcNow.AddDays(60)
            }, CancellationToken.None));

        // 3. Positive-demand order with zero shipped quantity cannot be dispatched under AllowPartialShipments=false
        var order = new OutboundOrder
        {
            Id = Guid.NewGuid(),
            ClientId = s.ClientAId,
            FacilityId = s.FacilityId,
            OrderNumber = "SO-F03-NOPARTIAL",
            Status = OutboundOrderStatus.Allocated
        };
        order.Lines.Add(new OutboundOrderLine
        {
            Id = Guid.NewGuid(),
            OutboundOrderId = order.Id,
            LineNumber = 1,
            ItemId = s.ItemId,
            QuantityOrdered = 10m,
            QuantityShipped = 0m,
            Status = OutboundOrderLineStatus.Allocated
        });
        var hu = new HandlingUnit
        {
            Id = Guid.NewGuid(),
            ClientId = s.ClientAId,
            FacilityId = s.FacilityId,
            LpnCode = "LPN-F03-1"
        };
        var shipment = new Shipment
        {
            Id = Guid.NewGuid(),
            ClientId = s.ClientAId,
            FacilityId = s.FacilityId,
            ShipmentNumber = "SHP-F03-1",
            CarrierCode = "SIM-FEDEX",
            Status = ShipmentStatus.ReadyForDispatch
        };
        var pkg = new Package
        {
            Id = Guid.NewGuid(),
            ClientId = s.ClientAId,
            FacilityId = s.FacilityId,
            OutboundOrderId = order.Id,
            ShipmentId = shipment.Id,
            HandlingUnitId = hu.Id,
            PackageNumber = "PKG-F03-1",
            Status = PackageStatus.Loaded
        };
        order.Packages.Add(pkg);
        shipment.Packages.Add(pkg);
        var bol = new BillOfLading
        {
            Id = Guid.NewGuid(),
            ClientId = s.ClientAId,
            FacilityId = s.FacilityId,
            ShipmentId = shipment.Id,
            BolNumber = "BOL-F03-1",
            TrailerNumber = "TRL1",
            SealNumber = "SL1",
            ShipperName = "Nexus",
            ConsigneeName = "Consignee",
            CarrierCode = "SIM-FEDEX",
            IssuedAtUtc = DateTime.UtcNow
        };
        s.Db.HandlingUnits.Add(hu);
        s.Db.OutboundOrders.Add(order);
        s.Db.Shipments.Add(shipment);
        s.Db.BillsOfLading.Add(bol);
        await s.Db.SaveChangesAsync();

        var shipSvc = new Warehouse3PL.Infrastructure.Services.Shipping.ShipmentConsolidationService(
            s.Db, NullLogger<Warehouse3PL.Infrastructure.Services.Shipping.ShipmentConsolidationService>.Instance);

        await Assert.ThrowsAsync<Warehouse3PL.Domain.Exceptions.ValidationException>(() =>
            shipSvc.ConfirmDispatchAsync(new ConfirmDispatchCustodyRequest
            {
                ShipmentId = shipment.Id,
                DriverName = "Dan",
                DriverLicenseNumber = "DL1",
                DriverSignature = "SIG1",
                TrailerNumber = "TRL1",
                SealNumber = "SL1",
                AuthorizedUserId = s.StaffUserId
            }));
    }

    [Fact]
    public async Task Mdm24Closure_CategoryGuardPickingPutaway_ExactHazardTokens_And_EffectivePreferenceZoneFiltering()
    {
        var s = await CreateSeededAsync();

        // 1. Active PickingPolicy & PutawayStrategyRule prevent category deactivation/deletion
        var catPick = new ItemCategory { CategoryCode = "CAT-PCK-G", CategoryName = "Pick Guard", IsActive = true };
        var catPut = new ItemCategory { CategoryCode = "CAT-PUT-G", CategoryName = "Put Guard", IsActive = true };
        s.Db.ItemCategories.AddRange(catPick, catPut);
        await s.Db.SaveChangesAsync();

        var policySvc = new PolicyMasterService(s.Db, new PolicyMasterAuthorization(s.Db, s.StaffUser), s.StaffUser);
        await policySvc.CreatePickingPolicyAsync(new CreatePickingPolicyRequest(s.ClientAId, s.FacilityId, catPick.Id, "GuardPick"), CancellationToken.None);
        var putHandler = new Warehouse3PL.Application.Features.Putaway.Strategies.Commands.CreatePutawayStrategy.CreatePutawayStrategyCommandHandler(
            s.Db, s.StaffUser, new PolicyMasterAuthorization(s.Db, s.StaffUser));
        await putHandler.Handle(new Warehouse3PL.Application.Features.Putaway.Strategies.Commands.CreatePutawayStrategy.CreatePutawayStrategyCommand
        {
            ClientId = s.ClientAId,
            FacilityId = s.FacilityId,
            ItemCategoryId = catPut.Id,
            Sequence = 9,
            RuleName = "GuardPut"
        }, CancellationToken.None);

        await Assert.ThrowsAsync<Warehouse3PL.Domain.Exceptions.DomainException>(() =>
            Warehouse3PL.Application.Features.Items.ItemMasterDependencyGuard.EnsureCategoryCanBeDeactivatedOrDeletedAsync(
                s.Db, catPick.Id, catPick.CategoryCode, CancellationToken.None));
        await Assert.ThrowsAsync<Warehouse3PL.Domain.Exceptions.DomainException>(() =>
            Warehouse3PL.Application.Features.Items.ItemMasterDependencyGuard.EnsureCategoryCanBeDeactivatedOrDeletedAsync(
                s.Db, catPut.Id, catPut.CategoryCode, CancellationToken.None));

        // 2. Substring/prefix hazard tokens rejected; exact tokens & valid aliases supported
        Assert.False(OperationalSafetyFloorValidator.IsRecognizedHazardToken("UNKNOWN_FLAMMABLE"));
        Assert.False(OperationalSafetyFloorValidator.IsRecognizedHazardToken("Class3 unknown custom text"));
        Assert.True(OperationalSafetyFloorValidator.IsRecognizedHazardToken("Class3"));
        Assert.True(OperationalSafetyFloorValidator.IsRecognizedHazardToken("Class-3-Flammable"));
        Assert.True(OperationalSafetyFloorValidator.IsRecognizedHazardToken("Flammable Liquid"));

        // 3. ClientOperationalPreferenceResolver filters invalid receiving/shipping zone refs without mutating DB
        var badReceivingZone = new WarehouseZone
        {
            Id = Guid.NewGuid(),
            FacilityId = s.FacilityId,
            ZoneCode = "Z-BAD-RCV",
            Name = "Wrong Type",
            ZoneType = WarehouseZoneType.BulkStorage,
            IsActive = true
        };
        var inactiveShippingZone = new WarehouseZone
        {
            Id = Guid.NewGuid(),
            FacilityId = s.FacilityId,
            ZoneCode = "Z-INACT-SHP",
            Name = "Inactive Ship",
            ZoneType = WarehouseZoneType.ShippingDock,
            IsActive = false
        };
        s.Db.WarehouseZones.AddRange(badReceivingZone, inactiveShippingZone);
        var pref = new ClientOperationalPreference
        {
            Id = Guid.NewGuid(),
            ClientId = s.ClientAId,
            FacilityId = s.FacilityId,
            DefaultReceivingZoneId = badReceivingZone.Id,
            DefaultShippingZoneId = inactiveShippingZone.Id,
            DefaultOrderPriority = 7,
            IsActive = true
        };
        s.Db.ClientOperationalPreferences.Add(pref);
        await s.Db.SaveChangesAsync();

        var resolvedPref = await ClientOperationalPreferenceResolver.ResolveAsync(s.Db, s.ClientAId, s.FacilityId, CancellationToken.None);
        Assert.NotNull(resolvedPref);
        Assert.Null(resolvedPref!.DefaultReceivingZoneId);
        Assert.Null(resolvedPref.DefaultShippingZoneId);
        Assert.Equal(7, resolvedPref.DefaultOrderPriority);

        // Persisted preference must remain untouched
        var persisted = await s.Db.ClientOperationalPreferences.AsNoTracking().SingleAsync(p => p.Id == pref.Id);
        Assert.Equal(badReceivingZone.Id, persisted.DefaultReceivingZoneId);
        Assert.Equal(inactiveShippingZone.Id, persisted.DefaultShippingZoneId);
    }

    [Fact]
    public void Mdm24C01_CanonicalHazardClassification_RejectsContradictoryAliases_And_SupportsCompatibleAliases()
    {
        var flamAndCorrosiveZone = new WarehouseZone
        {
            ZoneCode = "Z-BOTH",
            IsHazmatApproved = true,
            AllowedHazardClassesCsv = "Flammable,Class8"
        };
        var flamOnlyZone = new WarehouseZone
        {
            ZoneCode = "Z-FLM",
            IsHazmatApproved = true,
            AllowedHazardClassesCsv = "Flammable"
        };

        // 1. Contradictory structured + alias classification rejected even if allowlist contains both tokens!
        var contradictoryItem = new Item
        {
            Sku = "SKU-CONTRA-1",
            HazardClassification = HazardClassification.Flammable,
            HazardClass = "Class8"
        };
        Assert.False(OperationalSafetyFloorValidator.Instance
            .EvaluateHazmatCompatibility(flamAndCorrosiveZone, null, contradictoryItem, "LOC-1").IsSafe);

        // 2. Compatible alias (Flammable + Class3) accepted by zone allowing Flammable
        var compatStructuredAndAlias = new Item
        {
            Sku = "SKU-ALIAS-OK",
            HazardClassification = HazardClassification.Flammable,
            HazardClass = "Class3"
        };
        Assert.True(OperationalSafetyFloorValidator.Instance
            .EvaluateHazmatCompatibility(flamOnlyZone, null, compatStructuredAndAlias, "LOC-2").IsSafe);

        // 3. Legacy alias-only item (None + Class-3-Flammable) accepted by zone allowing Flammable
        var legacyAliasItem = new Item
        {
            Sku = "SKU-LEG-OK",
            HazardClassification = HazardClassification.None,
            HazardClass = "Class-3-Flammable"
        };
        Assert.True(OperationalSafetyFloorValidator.Instance
            .EvaluateHazmatCompatibility(flamOnlyZone, null, legacyAliasItem, "LOC-3").IsSafe);

        // 4. Unknown classification rejected
        var unknownItem = new Item
        {
            Sku = "SKU-UNK-C01",
            HazardClassification = HazardClassification.None,
            HazardClass = "UNKNOWN_FLAMMABLE"
        };
        Assert.False(OperationalSafetyFloorValidator.Instance
            .EvaluateHazmatCompatibility(flamOnlyZone, null, unknownItem, "LOC-4").IsSafe);

        // 5. Ambiguous legacy-only Class9 fails closed unless EVERY mapped classification is allowed
        var class9AmbiguousItem = new Item
        {
            Sku = "SKU-C9-AMB",
            HazardClassification = HazardClassification.None,
            HazardClass = "Class9"
        };
        var lithiumOnlyZone = new WarehouseZone { ZoneCode = "Z-LI", IsHazmatApproved = true, AllowedHazardClassesCsv = "LithiumBattery" };
        var class9FullZone = new WarehouseZone { ZoneCode = "Z-C9", IsHazmatApproved = true, AllowedHazardClassesCsv = "LithiumBattery,EnvironmentalHazard" };
        var envOnlyProfile = new LocationStorageProfile { IsHazmatApproved = true, AllowedHazardClassesCsv = "EnvironmentalHazard" };

        Assert.False(OperationalSafetyFloorValidator.Instance
            .EvaluateHazmatCompatibility(lithiumOnlyZone, null, class9AmbiguousItem, "LOC-5").IsSafe);
        Assert.True(OperationalSafetyFloorValidator.Instance
            .EvaluateHazmatCompatibility(class9FullZone, null, class9AmbiguousItem, "LOC-6").IsSafe);

        // 6. Contradictory zone/profile restrictions cannot approve Class9 via independent Any() matches
        Assert.False(OperationalSafetyFloorValidator.Instance
            .EvaluateHazmatCompatibility(lithiumOnlyZone, envOnlyProfile, class9AmbiguousItem, "LOC-7").IsSafe);
        Assert.False(OperationalSafetyFloorValidator.Instance
            .EvaluateHazmatCompatibility(class9FullZone, envOnlyProfile, class9AmbiguousItem, "LOC-8").IsSafe);

        // 7. Compatible explicit structured classification resolves Class9 ambiguity
        var resolvedLithiumItem = new Item
        {
            Sku = "SKU-C9-LI",
            HazardClassification = HazardClassification.LithiumBattery,
            HazardClass = "Class9"
        };
        Assert.True(OperationalSafetyFloorValidator.Instance
            .EvaluateHazmatCompatibility(lithiumOnlyZone, null, resolvedLithiumItem, "LOC-9").IsSafe);
        Assert.False(OperationalSafetyFloorValidator.Instance
            .EvaluateHazmatCompatibility(lithiumOnlyZone, envOnlyProfile, resolvedLithiumItem, "LOC-10").IsSafe);
    }

    private sealed class TestClock : IDateTimeProvider
    {
        public DateTime UtcNow => DateTime.UtcNow;
    }
}
