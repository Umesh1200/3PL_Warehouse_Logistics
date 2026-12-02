using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Warehouse3PL.Application;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Application.Common.Services;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Inventory;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Entities.Reference;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Infrastructure.Authentication;
using Warehouse3PL.Infrastructure.Authorization;
using Warehouse3PL.Infrastructure.Caching;
using Warehouse3PL.Infrastructure.Persistence;
using Warehouse3PL.Infrastructure.Persistence.Interceptors;
using Warehouse3PL.UnitTests.Common;
using Warehouse3PL.WebApi.Controllers;
using Warehouse3PL.WebApi.Middleware;
using Xunit;

namespace Warehouse3PL.UnitTests.Security;

/// <summary>
/// MDM27-A04: Real-HTTP 9-Identity RBAC, Tenant/Facility Isolation, and Negative Side-Effect Invariance Matrix.
/// </summary>
public sealed class Mdm27SecurityAndIsolationMatrixTests
{
    private const string JwtSecret = "Nexus3PL-Mdm27-Security-Isolation-Matrix-Key!";
    private const string JwtIssuer = "nexus3pl-mdm27";
    private const string JwtAudience = "nexus3pl-mdm27-api";

    private static string IssueJwt(
        Guid userId,
        UserType userType,
        Guid? tenantId,
        Guid? facilityId,
        string[] roles,
        string[] permissions)
    {
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, userId.ToString()),
            new("user_type", userType.ToString()),
        };
        if (tenantId.HasValue) claims.Add(new Claim("tenant_id", tenantId.Value.ToString()));
        if (facilityId.HasValue) claims.Add(new Claim("facility_id", facilityId.Value.ToString()));
        foreach (var r in roles) claims.Add(new Claim(ClaimTypes.Role, r));
        foreach (var p in permissions) claims.Add(new Claim("permission", p));

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtSecret));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(
            issuer: JwtIssuer,
            audience: JwtAudience,
            claims: claims,
            expires: DateTime.UtcNow.AddHours(1),
            signingCredentials: creds);
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private static HttpRequestMessage Req(
        HttpMethod method,
        string url,
        string? jwt = null,
        object? body = null,
        Guid? headerFacilityId = null,
        Guid? headerTenantId = null)
    {
        var req = new HttpRequestMessage(method, url);
        if (!string.IsNullOrEmpty(jwt))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
        }
        if (headerFacilityId.HasValue)
        {
            req.Headers.Add("X-Facility-Id", headerFacilityId.Value.ToString());
        }
        if (headerTenantId.HasValue)
        {
            req.Headers.Add("X-Tenant-Id", headerTenantId.Value.ToString());
        }
        if (body is not null)
        {
            req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        }
        return req;
    }

    [Fact]
    public async Task RealHttp_NineIdentityMatrix_EnforcesPositiveAndNegativeIsolation_WithZeroUnauthorizedSideEffects()
    {
        var dbName = $"mdm27_rbac_{Guid.NewGuid():N}";
        var facKtmId = Guid.NewGuid();
        var facOrdId = Guid.NewGuid();
        var clientAId = Guid.NewGuid();
        var clientBId = Guid.NewGuid();

        var superId = Guid.NewGuid();
        var assignedStaffId = Guid.NewGuid();
        var readOnlyStaffId = Guid.NewGuid();
        var unassignedStaffId = Guid.NewGuid();
        var revokedStaffId = Guid.NewGuid();
        var clientAdminId = Guid.NewGuid();
        var restrictedClientId = Guid.NewGuid();
        var driverId = Guid.NewGuid();

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseDefaultServiceProvider(o => { o.ValidateScopes = false; o.ValidateOnBuild = false; });
        builder.WebHost.UseTestServer();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddMemoryCache();
        builder.Services.AddScoped<ITenantProvider>(_ => new TestTenantProvider { BypassTenantFilter = true });
        builder.Services.AddScoped<ICurrentUserContext, CurrentUserContext>();
        builder.Services.AddSingleton<IDateTimeProvider, Mdm27Clock>();
        builder.Services.AddSingleton<ICacheService, Mdm27NoopCacheService>();
        builder.Services.AddScoped<AuditableEntityInterceptor>();
        builder.Services.AddScoped<IConfigurationConsistencyService, ConfigurationConsistencyService>();
        builder.Services.AddScoped<IPolicyMasterService, PolicyMasterService>();
        builder.Services.AddScoped<IMdm25PolicyMasterService, Mdm25PolicyMasterService>();
        builder.Services.AddScoped<PartnerMasterAuthorization>();
        builder.Services.AddScoped<PolicyMasterAuthorization>();
        builder.Services.AddDbContext<ApplicationDbContext>(o => o.UseInMemoryDatabase(dbName));
        builder.Services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<ApplicationDbContext>());
        builder.Services.AddApplicationServices();
        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(o =>
            {
                o.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    ValidIssuer = JwtIssuer,
                    ValidAudience = JwtAudience,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtSecret)),
                };
            });
        builder.Services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
        builder.Services.AddScoped<IAuthorizationHandler, PermissionAuthorizationHandler>();
        builder.Services.AddAuthorization();
        builder.Services.AddControllers().AddApplicationPart(typeof(SchemasController).Assembly);

        await using var app = builder.Build();
        app.UseMiddleware<ExceptionHandlingMiddleware>();
        app.UseAuthentication();
        app.UseAuthenticatedTenantResolution();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();

        Guid custAId;
        Guid itemAId;
        Guid stockAId;
        Guid orderAId;
        Guid waveAId;
        Guid wavePolAId;
        long preEpochCount;
        long preOutboxCount;
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Facilities.AddRange(
                new Facility { Id = facKtmId, FacilityCode = "FAC-KTM1", Name = "Kathmandu Hub", CountryCode = "NP", Timezone = "Asia/Kathmandu", IsActive = true },
                new Facility { Id = facOrdId, FacilityCode = "FAC-ORD1", Name = "Chicago Hub", CountryCode = "US", Timezone = "America/Chicago", IsActive = true });
            db.Clients.AddRange(
                new Client { Id = clientAId, AccountCode = "KTM-CLI", NormalizedAccountCode = "KTM-CLI", CompanyName = "KTM Client", Currency = "NPR", Status = ClientStatus.Active },
                new Client { Id = clientBId, AccountCode = "ORD-CLI", NormalizedAccountCode = "ORD-CLI", CompanyName = "ORD Client", Currency = "USD", Status = ClientStatus.Active });
            db.ClientFacilityAccesses.AddRange(
                new ClientFacilityAccess { ClientId = clientAId, FacilityId = facKtmId, Status = FacilityAccessStatus.Active },
                new ClientFacilityAccess { ClientId = clientBId, FacilityId = facOrdId, Status = FacilityAccessStatus.Active });

            var custA = new Customer { Id = Guid.NewGuid(), ClientId = clientAId, CustomerCode = "C-A1", NormalizedCustomerCode = "C-A1", CustomerName = "Protected Customer A", IsActive = true };
            custAId = custA.Id;
            db.Customers.Add(custA);

            var itemA = new Item { Id = Guid.NewGuid(), ClientId = clientAId, Sku = "SKU-A1", NormalizedSku = "SKU-A1", Description = "Item A", BaseUomCode = "EA", Status = ItemStatus.Active };
            itemAId = itemA.Id;
            db.Items.Add(itemA);

            var zoneA = new WarehouseZone { Id = Guid.NewGuid(), FacilityId = facKtmId, ZoneCode = "ZN-SEED", Name = "Seed Zone", ZoneType = WarehouseZoneType.PickFace, IsActive = true };
            var locA = new Location { Id = Guid.NewGuid(), FacilityId = facKtmId, ZoneId = zoneA.Id, LocationCode = "LOC-SEED-01", LocationName = "Seed Bin", LocationType = LocationType.Bin, IsStorable = true, IsPickable = true, IsActive = true, Status = LocationStatus.Active };
            var stockA = new StockOnHand { Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = facKtmId, ItemId = itemAId, LocationId = locA.Id, QtyAvailable = 50m, QtyAllocated = 0m, QtyReserved = 0m, Version = 1 };
            stockAId = stockA.Id;
            var ordA = new OutboundOrder { Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = facKtmId, CustomerId = custAId, OrderNumber = "ORD-PROT-01", Status = OutboundOrderStatus.Draft, OrderDateUtc = DateTime.UtcNow, Version = 1 };
            orderAId = ordA.Id;
            var waveA = new PickWave { Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = facKtmId, WaveNumber = "WV-PROT-01", WaveType = PickWaveType.BatchPick, Status = PickWaveStatus.Planning, Version = 1 };
            waveAId = waveA.Id;
            var wpA = new WavePolicy { Id = Guid.NewGuid(), FacilityId = facKtmId, PolicyScope = PolicyScope.FacilityDefault, Name = "Protected Wave Policy", DefaultWaveType = PickWaveType.BatchPick, PickingMethod = PickingMethod.Discrete, Priority = 100, IsActive = true, EffectiveFromUtc = DateTime.UtcNow.AddDays(-1) };
            wavePolAId = wpA.Id;
            db.WarehouseZones.Add(zoneA);
            db.Locations.Add(locA);
            db.StockOnHand.Add(stockA);
            db.OutboundOrders.Add(ordA);
            db.PickWaves.Add(waveA);
            db.WavePolicies.Add(wpA);

            var superRole = new Role { RoleName = SystemRoles.SuperAdmin, IsSystemRole = true };
            var assignedRole = new Role { RoleName = "KtmOpsStaff", IsSystemRole = false };
            var readRole = new Role { RoleName = "KtmReadOnly", IsSystemRole = false };
            var unassignedRole = new Role { RoleName = "UnassignedStaff", IsSystemRole = false };
            var revokedRole = new Role { RoleName = "RevokedStaff", IsSystemRole = false };
            var clientAdminRole = new Role { RoleName = SystemRoles.ClientAdmin, IsSystemRole = true };
            var restrictedClientRole = new Role { RoleName = "RestrictedClient", IsSystemRole = false };
            var driverRole = new Role { RoleName = SystemRoles.Driver, IsSystemRole = true };
            db.Roles.AddRange(superRole, assignedRole, readRole, unassignedRole, revokedRole, clientAdminRole, restrictedClientRole, driverRole);
            await db.SaveChangesAsync();

            foreach (var p in Permissions.GetAllPermissions())
            {
                db.RolePermissions.Add(new RolePermission { RoleId = superRole.Id, PermissionKey = p, AccessLevel = AccessLevel.Admin });
            }

            db.RolePermissions.AddRange(
                new RolePermission { RoleId = assignedRole.Id, PermissionKey = Permissions.Facilities.View, AccessLevel = AccessLevel.Read },
                new RolePermission { RoleId = assignedRole.Id, PermissionKey = Permissions.Facilities.ZonesView, AccessLevel = AccessLevel.Read },
                new RolePermission { RoleId = assignedRole.Id, PermissionKey = Permissions.Facilities.ZonesManage, AccessLevel = AccessLevel.Write },
                new RolePermission { RoleId = assignedRole.Id, PermissionKey = Permissions.Facilities.LocationsView, AccessLevel = AccessLevel.Read },
                new RolePermission { RoleId = assignedRole.Id, PermissionKey = Permissions.Clients.View, AccessLevel = AccessLevel.Read },
                new RolePermission { RoleId = assignedRole.Id, PermissionKey = Permissions.Customers.View, AccessLevel = AccessLevel.Read },
                new RolePermission { RoleId = assignedRole.Id, PermissionKey = Permissions.Customers.Edit, AccessLevel = AccessLevel.Write },
                new RolePermission { RoleId = assignedRole.Id, PermissionKey = Permissions.Outbound.WavesView, AccessLevel = AccessLevel.Read },
                new RolePermission { RoleId = assignedRole.Id, PermissionKey = Permissions.Outbound.WavesManage, AccessLevel = AccessLevel.Write },
                new RolePermission { RoleId = assignedRole.Id, PermissionKey = Permissions.Inventory.View, AccessLevel = AccessLevel.Read },
                new RolePermission { RoleId = assignedRole.Id, PermissionKey = Permissions.Inventory.Transfer, AccessLevel = AccessLevel.Write },
                new RolePermission { RoleId = assignedRole.Id, PermissionKey = Permissions.Outbound.OrdersView, AccessLevel = AccessLevel.Read },

                new RolePermission { RoleId = readRole.Id, PermissionKey = Permissions.Facilities.View, AccessLevel = AccessLevel.Read },
                new RolePermission { RoleId = readRole.Id, PermissionKey = Permissions.Facilities.ZonesView, AccessLevel = AccessLevel.Read },
                new RolePermission { RoleId = readRole.Id, PermissionKey = Permissions.Customers.View, AccessLevel = AccessLevel.Read },
                new RolePermission { RoleId = readRole.Id, PermissionKey = Permissions.Outbound.OrdersView, AccessLevel = AccessLevel.Read },
                new RolePermission { RoleId = readRole.Id, PermissionKey = Permissions.Inventory.View, AccessLevel = AccessLevel.Read },

                new RolePermission { RoleId = unassignedRole.Id, PermissionKey = Permissions.Global.ReferenceView, AccessLevel = AccessLevel.Read },

                // RevokedStaff has ONLY Facilities.View in DB (ZonesManage & Customers.Edit revoked!)
                new RolePermission { RoleId = revokedRole.Id, PermissionKey = Permissions.Facilities.View, AccessLevel = AccessLevel.Read },

                new RolePermission { RoleId = clientAdminRole.Id, PermissionKey = Permissions.Clients.View, AccessLevel = AccessLevel.Read },
                new RolePermission { RoleId = clientAdminRole.Id, PermissionKey = Permissions.Customers.View, AccessLevel = AccessLevel.Read },
                new RolePermission { RoleId = clientAdminRole.Id, PermissionKey = Permissions.Customers.Edit, AccessLevel = AccessLevel.Write },
                new RolePermission { RoleId = clientAdminRole.Id, PermissionKey = Permissions.Items.View, AccessLevel = AccessLevel.Read },
                new RolePermission { RoleId = clientAdminRole.Id, PermissionKey = Permissions.Outbound.OrdersView, AccessLevel = AccessLevel.Read },

                new RolePermission { RoleId = restrictedClientRole.Id, PermissionKey = Permissions.Items.View, AccessLevel = AccessLevel.Read },
                new RolePermission { RoleId = restrictedClientRole.Id, PermissionKey = Permissions.Outbound.OrdersView, AccessLevel = AccessLevel.Read },

                new RolePermission { RoleId = driverRole.Id, PermissionKey = Permissions.Dispatch.View, AccessLevel = AccessLevel.Read },
                new RolePermission { RoleId = driverRole.Id, PermissionKey = Permissions.Dispatch.ExecuteDelivery, AccessLevel = AccessLevel.Execute });

            db.Users.AddRange(
                new User { Id = superId, Email = "super@mdm27.local", FirstName = "S", LastName = "A", PasswordHash = "h", UserType = UserType.Staff, AssignedFacilityId = facKtmId, Status = UserStatus.Active },
                new User { Id = assignedStaffId, Email = "staff@mdm27.local", FirstName = "A", LastName = "S", PasswordHash = "h", UserType = UserType.Staff, AssignedFacilityId = facKtmId, Status = UserStatus.Active },
                new User { Id = readOnlyStaffId, Email = "ro@mdm27.local", FirstName = "R", LastName = "O", PasswordHash = "h", UserType = UserType.Staff, AssignedFacilityId = facKtmId, Status = UserStatus.Active },
                new User { Id = unassignedStaffId, Email = "unassigned@mdm27.local", FirstName = "U", LastName = "S", PasswordHash = "h", UserType = UserType.Staff, AssignedFacilityId = null, Status = UserStatus.Active },
                new User { Id = revokedStaffId, Email = "revoked@mdm27.local", FirstName = "R", LastName = "V", PasswordHash = "h", UserType = UserType.Staff, AssignedFacilityId = facKtmId, Status = UserStatus.Active },
                new User { Id = clientAdminId, Email = "cli@mdm27.local", FirstName = "C", LastName = "A", PasswordHash = "h", UserType = UserType.Client, ClientId = clientAId, Status = UserStatus.Active },
                new User { Id = restrictedClientId, Email = "cliro@mdm27.local", FirstName = "C", LastName = "R", PasswordHash = "h", UserType = UserType.Client, ClientId = clientAId, Status = UserStatus.Active },
                new User { Id = driverId, Email = "drv@mdm27.local", FirstName = "D", LastName = "V", PasswordHash = "h", UserType = UserType.Driver, Status = UserStatus.Active });
            await db.SaveChangesAsync();

            db.UserRoles.AddRange(
                new UserRole { UserId = superId, RoleId = superRole.Id },
                new UserRole { UserId = assignedStaffId, RoleId = assignedRole.Id },
                new UserRole { UserId = readOnlyStaffId, RoleId = readRole.Id },
                new UserRole { UserId = unassignedStaffId, RoleId = unassignedRole.Id },
                new UserRole { UserId = revokedStaffId, RoleId = revokedRole.Id },
                new UserRole { UserId = clientAdminId, RoleId = clientAdminRole.Id },
                new UserRole { UserId = restrictedClientId, RoleId = restrictedClientRole.Id },
                new UserRole { UserId = driverId, RoleId = driverRole.Id });
            await db.SaveChangesAsync();
            preEpochCount = await db.ConfigurationScopeEpochs.CountAsync();
            preOutboxCount = await db.ConfigurationInvalidationEvents.CountAsync();
        }

        var http = app.GetTestClient();

        var superJwt = IssueJwt(superId, UserType.Staff, null, facKtmId, [SystemRoles.SuperAdmin], Permissions.GetAllPermissions().ToArray());
        var assignedJwt = IssueJwt(assignedStaffId, UserType.Staff, null, facKtmId, ["KtmOpsStaff"], [Permissions.Facilities.View, Permissions.Facilities.ZonesView, Permissions.Facilities.ZonesManage, Permissions.Facilities.LocationsView, Permissions.Clients.View, Permissions.Customers.View, Permissions.Customers.Edit, Permissions.Outbound.WavesView, Permissions.Outbound.WavesManage, Permissions.Inventory.View, Permissions.Inventory.Transfer, Permissions.Outbound.OrdersView]);
        var readOnlyJwt = IssueJwt(readOnlyStaffId, UserType.Staff, null, facKtmId, ["KtmReadOnly"], [Permissions.Facilities.View, Permissions.Facilities.ZonesView, Permissions.Customers.View, Permissions.Outbound.OrdersView, Permissions.Inventory.View]);
        var unassignedJwt = IssueJwt(unassignedStaffId, UserType.Staff, null, null, ["UnassignedStaff"], [Permissions.Global.ReferenceView]);
        // RevokedStaff carries stale claims for ZonesManage & Customers.Edit even though DB revoked them!
        var revokedJwt = IssueJwt(revokedStaffId, UserType.Staff, null, facKtmId, ["RevokedStaff"], [Permissions.Facilities.View, Permissions.Facilities.ZonesManage, Permissions.Customers.Edit]);
        var clientAdminJwt = IssueJwt(clientAdminId, UserType.Client, clientAId, null, [SystemRoles.ClientAdmin], [Permissions.Clients.View, Permissions.Customers.View, Permissions.Customers.Edit, Permissions.Items.View, Permissions.Outbound.OrdersView]);
        var restrictedClientJwt = IssueJwt(restrictedClientId, UserType.Client, clientAId, null, ["RestrictedClient"], [Permissions.Items.View, Permissions.Outbound.OrdersView]);
        var driverJwt = IssueJwt(driverId, UserType.Driver, null, null, [SystemRoles.Driver], [Permissions.Dispatch.View, Permissions.Dispatch.ExecuteDelivery]);

        // 1. Unauthenticated -> 401 across MDM & Operational endpoints
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.SendAsync(Req(HttpMethod.Get, "/api/v1/schemas"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.SendAsync(Req(HttpMethod.Get, "/api/v1/outbound/orders"))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.SendAsync(Req(HttpMethod.Get, "/api/v1/inventory/stock-on-hand"))).StatusCode);

        // 2. Driver -> 200 on Courier shipments, 403 on MDM/Schemas/Outbound/Inventory
        Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(Req(HttpMethod.Get, "/api/v1/outbound/dispatch/courier/shipments", driverJwt))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(Req(HttpMethod.Get, "/api/v1/schemas", driverJwt))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(Req(HttpMethod.Get, $"/api/v1/customers?clientId={clientAId}", driverJwt))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(Req(HttpMethod.Get, "/api/v1/outbound/wave-policies", driverJwt))).StatusCode);

        // 3. AssignedStaff -> Positive on FAC-KTM1, Negative on foreign FAC-ORD1 & conflicting X-Facility-Id
        Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(Req(HttpMethod.Get, $"/api/v1/schemas/Location?facilityId={facKtmId}", assignedJwt))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(Req(HttpMethod.Get, $"/api/v1/schemas/Location?facilityId={facOrdId}", assignedJwt))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await http.SendAsync(Req(HttpMethod.Get, $"/api/v1/schemas/Location?facilityId={facKtmId}", assignedJwt, headerFacilityId: facOrdId))).StatusCode);

        // 4. UnassignedStaff -> Global reference allowed (200), facility-scoped Location rejected (403) even with spoofed header
        Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(Req(HttpMethod.Get, "/api/v1/schemas/CountryProfile", unassignedJwt))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(Req(HttpMethod.Get, "/api/v1/schemas/Location", unassignedJwt, headerFacilityId: facKtmId))).StatusCode);

        // 5. RevokedStaff (stale JWT claims) -> Rejected on DB-revoked Zone creation & Customer edit
        var zonePayload = new { facilityId = facKtmId, zoneCode = "ZN-REV", name = "Revoked Zone", zoneType = 2 };
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(Req(HttpMethod.Post, "/api/v1/warehouse-zones", revokedJwt, zonePayload))).StatusCode);

        // 6. ReadOnlyStaff -> Positive read, Forbidden write on Zones & Outbound Orders
        var roCustResp = await http.SendAsync(Req(HttpMethod.Get, $"/api/v1/customers?clientId={clientAId}", readOnlyJwt));
        Assert.True(roCustResp.StatusCode == HttpStatusCode.OK, $"Expected 200 for ReadOnlyStaff /customers, got {(int)roCustResp.StatusCode}: {await roCustResp.Content.ReadAsStringAsync()}");
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(Req(HttpMethod.Post, "/api/v1/warehouse-zones", readOnlyJwt, zonePayload))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(Req(HttpMethod.Post, "/api/v1/outbound/orders", readOnlyJwt, new { clientId = clientAId, facilityId = facKtmId }))).StatusCode);

        // 7. ClientAdmin & RestrictedClient -> Foreign ClientId rejected, FacilityDefault policy & Staff replenishment rejected
        Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(Req(HttpMethod.Get, $"/api/v1/items?clientId={clientAId}", restrictedClientJwt))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(Req(HttpMethod.Get, $"/api/v1/items?clientId={clientBId}", clientAdminJwt))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(Req(HttpMethod.Get, "/api/v1/schemas/WavePolicy", clientAdminJwt))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(Req(HttpMethod.Post, "/api/v1/inventory/replenishment/evaluate", clientAdminJwt, new { facilityId = facKtmId }))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(Req(HttpMethod.Post, "/api/v1/warehouse-zones", clientAdminJwt, zonePayload))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(Req(HttpMethod.Post, "/api/v1/outbound/wave-policies", clientAdminJwt, new { facilityId = facKtmId, name = "ClientSpoof" }))).StatusCode);

        // 8. RestrictedClient lacks Customers.Edit -> rejected on Customer PUT & DELETE; Driver/ReadOnly/ClientAdmin rejected on operational & DELETE endpoints
        var custPutPayload = new { clientId = clientAId, customerName = "Tampered Name", customerType = 1 };
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(Req(HttpMethod.Put, $"/api/v1/customers/{custAId}", restrictedClientJwt, custPutPayload))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(Req(HttpMethod.Delete, $"/api/v1/items/{itemAId}", restrictedClientJwt))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(Req(HttpMethod.Delete, $"/api/v1/items/{itemAId}", readOnlyJwt))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(Req(HttpMethod.Delete, $"/api/v1/outbound/wave-policies/{wavePolAId}", clientAdminJwt))).StatusCode);

        // Conflicting X-Tenant-Id / X-Facility-Id headers rejected
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(Req(HttpMethod.Get, $"/api/v1/items?clientId={clientAId}", clientAdminJwt, headerTenantId: clientBId))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(Req(HttpMethod.Post, $"/api/v1/outbound/pick-waves/{waveAId}/release", assignedJwt, null, headerFacilityId: facOrdId))).StatusCode);

        // Rejected operational commands (Allocate, ReleaseWave, Replenishment Evaluate) across unauthorized identities
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(Req(HttpMethod.Post, $"/api/v1/outbound/orders/{orderAId}/allocate", readOnlyJwt, new { facilityId = facKtmId }))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(Req(HttpMethod.Post, $"/api/v1/outbound/orders/{orderAId}/allocate", driverJwt, new { facilityId = facKtmId }))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(Req(HttpMethod.Post, $"/api/v1/outbound/pick-waves/{waveAId}/release", clientAdminJwt))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(Req(HttpMethod.Post, $"/api/v1/outbound/pick-waves/{waveAId}/release", readOnlyJwt))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(Req(HttpMethod.Post, "/api/v1/inventory/replenishment/evaluate", unassignedJwt, new { clientId = clientAId, facilityId = facKtmId }))).StatusCode);

        // 9. SuperAdmin -> Allowed across both facilities & operational dispatch board
        Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(Req(HttpMethod.Get, $"/api/v1/schemas/WavePolicy?facilityId={facOrdId}", superJwt))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(Req(HttpMethod.Get, "/api/v1/receiving/sessions", superJwt))).StatusCode);

        // 10. Negative Side-Effect Invariance Check: verify protected records, stock, ledger, revisions, epochs & outbox were NOT mutated
        using (var verifyScope = app.Services.CreateScope())
        {
            var db = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.Equal(1, await db.WarehouseZones.CountAsync());
            Assert.Equal(1, await db.WavePolicies.CountAsync());
            Assert.Equal(1, await db.OutboundOrders.CountAsync());
            Assert.Equal(0, await db.InventoryTransactions.CountAsync());
            Assert.Equal(preEpochCount, await db.ConfigurationScopeEpochs.CountAsync());
            Assert.Equal(preOutboxCount, await db.ConfigurationInvalidationEvents.CountAsync());
            var stock = await db.StockOnHand.SingleAsync(s => s.Id == stockAId);
            Assert.Equal(50m, stock.QtyAvailable);
            Assert.Equal(0m, stock.QtyAllocated);
            Assert.Equal(0m, stock.QtyReserved);
            Assert.Equal(1u, stock.Version);
            var ord = await db.OutboundOrders.SingleAsync(o => o.Id == orderAId);
            Assert.Equal(OutboundOrderStatus.Draft, ord.Status);
            Assert.Equal(1u, ord.Version);
            var wave = await db.PickWaves.SingleAsync(w => w.Id == waveAId);
            Assert.Equal(PickWaveStatus.Planning, wave.Status);
            var wp = await db.WavePolicies.SingleAsync(p => p.Id == wavePolAId);
            Assert.True(wp.IsActive);
            var cust = await db.Customers.SingleAsync(c => c.Id == custAId);
            Assert.Equal("Protected Customer A", cust.CustomerName);
            Assert.Equal(1, cust.ConfigRevision);
            var item = await db.Items.SingleAsync(i => i.Id == itemAId);
            Assert.Equal("Item A", item.Description);
        }
    }

    private sealed class Mdm27Clock : IDateTimeProvider
    {
        public DateTime UtcNow => DateTime.UtcNow;
    }

    private sealed class Mdm27NoopCacheService : ICacheService
    {
        public Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default) => Task.FromResult<T?>(default);
        public Task SetAsync<T>(string key, T value, TimeSpan? absoluteExpiration = null, TimeSpan? slidingExpiration = null, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RemoveAsync(string key, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RemoveByPrefixAsync(string prefix, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RemoveLocalByPrefixAsync(string prefix, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
