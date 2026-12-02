using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Warehouse3PL.Application;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Features.Schemas;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Reference;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure.Authentication;
using Warehouse3PL.Infrastructure.Authorization;
using Warehouse3PL.Infrastructure.Persistence;
using Warehouse3PL.UnitTests.Common;
using Warehouse3PL.WebApi.Controllers;
using Warehouse3PL.WebApi.Middleware;
using Xunit;

namespace Warehouse3PL.UnitTests.Schemas;

public sealed class Mdm26SchemaEngineV2Tests
{
    private const string JwtSecret = "Nexus3PL-Mdm26-SchemaEngine-V2-Verification-Key!";
    private const string JwtIssuer = "nexus3pl-mdm26";
    private const string JwtAudience = "nexus3pl-mdm26-api";

    private static ApplicationDbContext CreateTestDb(TestCurrentUserContext ctx)
    {
        var opts = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase($"Mdm26Unit_{Guid.NewGuid()}")
            .Options;
        return new ApplicationDbContext(
            opts,
            new TestTenantProvider { BypassTenantFilter = true },
            ctx,
            new Warehouse3PL.Infrastructure.Persistence.Interceptors.AuditableEntityInterceptor(ctx, new TestClock()));
    }

    [Fact]
    public void AllShippedSchemasAndOverlays_ValidateCleanly_WithZeroErrors()
    {
        var ctx = new TestCurrentUserContext();
        using var db = CreateTestDb(ctx);
        var engine = new SchemaEngineService(ctx, db);
        var schemas = engine.ValidateAllShippedSchemasAndOverlays();

        Assert.Equal(SchemaSecurityCatalog.CanonicalSchemaKeys.Count, schemas.Count);
        Assert.Contains(schemas, s => s.Name == "Facility");
        Assert.Contains(schemas, s => s.Name == "Location");
        Assert.Contains(schemas, s => s.Name == "AllocationPolicy");
        Assert.Contains(schemas, s => s.Name == "CycleCountPolicy");
    }

    [Theory]
    [InlineData("../appsettings")]
    [InlineData("..\\secret")]
    [InlineData("client.json")]
    [InlineData("client/../../etc")]
    [InlineData("%2e%2e")]
    public void PathTraversalSchemaNames_AreRejectedFailClosed(string badName)
    {
        Assert.Throws<ValidationException>(() => SchemaSecurityCatalog.ResolveCanonicalResourceStem(badName));
    }

    [Fact]
    public void InvalidSchemaDefinitions_UnknownOperators_UntrustedEndpoints_Rejected()
    {
        var baseValid = new EntitySchemaDto
        {
            Name = "TestSchema",
            Title = "Test",
            PluralTitle = "Tests",
            Icon = "Boxes",
            PrimaryKey = "id",
            Module = "Warehouse Master",
            Route = "/app/admin/test",
            Endpoints = new EntityEndpointsDto { List = "/api/v1/test" },
            Fields = [new FieldDefinitionDto { Name = "id", Label = "ID", Type = "string" }]
        };

        // 1. Unknown field type
        Assert.Throws<ValidationException>(() => SchemaSecurityCatalog.ValidateSchemaDefinition(baseValid with
        {
            Fields =
            [
                new FieldDefinitionDto { Name = "id", Label = "ID", Type = "string" },
                new FieldDefinitionDto { Name = "bad", Label = "Bad", Type = "scriptEval" }
            ]
        }));

        // 2. Unknown condition operator
        Assert.Throws<ValidationException>(() => SchemaSecurityCatalog.ValidateSchemaDefinition(baseValid with
        {
            Fields =
            [
                new FieldDefinitionDto { Name = "id", Label = "ID", Type = "string" },
                new FieldDefinitionDto
                {
                    Name = "cond",
                    Label = "Cond",
                    Type = "string",
                    VisibleWhen = new SchemaConditionDto { Field = "id", Operator = "evalJs", Value = "1" }
                }
            ]
        }));

        // 3. Untrusted external endpoint
        Assert.Throws<ValidationException>(() => SchemaSecurityCatalog.ValidateSchemaDefinition(baseValid with
        {
            Endpoints = new EntityEndpointsDto { List = "https://evil.example/steal" }
        }));

        // 4. Non-allowlisted CustomWidget
        Assert.Throws<ValidationException>(() => SchemaSecurityCatalog.ValidateSchemaDefinition(baseValid with
        {
            Fields =
            [
                new FieldDefinitionDto { Name = "id", Label = "ID", Type = "string", CustomWidget = "ArbitraryRemoteWidget" }
            ]
        }));
    }

    [Fact]
    public void OverlayPrecedence_AppliesCountryFacilityTenant_And_RejectsWeakening()
    {
        var baseFacility = new EntitySchemaDto
        {
            Name = "Facility",
            Title = "Facility",
            PluralTitle = "Facilities",
            Icon = "Warehouse",
            PrimaryKey = "id",
            Module = "Warehouse Master",
            Route = "/app/admin/facilities",
            Endpoints = new EntityEndpointsDto { List = "/api/v1/facilities" },
            Fields =
            [
                new FieldDefinitionDto { Name = "id", Label = "ID", Type = "string" },
                new FieldDefinitionDto { Name = "stateOrProvince", Label = "State", Type = "string", Required = true, Validation = new FieldValidationDto { Min = 2, Max = 50 } },
                new FieldDefinitionDto { Name = "postalCode", Label = "Postal Code", Type = "string" },
                new FieldDefinitionDto { Name = "timezone", Label = "Time Zone", Type = "string", Required = true, DefaultValue = "UTC" },
                new FieldDefinitionDto { Name = "defaultCurrencyCode", Label = "Default Currency", Type = "string", DefaultValue = "USD" }
            ]
        };

        var (overlaid, chain) = EntitySchemaOverlayCatalog.ApplyOverlays(baseFacility, "facility", "NP", "FAC-KTM1", null);
        Assert.Contains("country-np-facility", chain);
        Assert.Equal("Province / District", overlaid.Fields.Single(f => f.Name == "stateOrProvince").Label);
        Assert.Equal("Asia/Kathmandu", overlaid.Fields.Single(f => f.Name == "timezone").DefaultValue);

        // Non-weakening: cannot relax Required=true to false
        var weakeningOverlay = new EntitySchemaOverlay(
            "bad-ov", "1", "facility", "NP", null, null, null, null,
            [new FieldOverlayPatch("stateOrProvince", Required: false)]);
        Assert.Throws<ValidationException>(() => EntitySchemaOverlayCatalog.ApplySingleOverlay(baseFacility, overlaid, weakeningOverlay));

        // Non-weakening: cannot widen Min below base Min
        var widenMinOverlay = new EntitySchemaOverlay(
            "bad-min", "1", "facility", "NP", null, null, null, null,
            [new FieldOverlayPatch("stateOrProvince", Min: 1)]);
        Assert.Throws<ValidationException>(() => EntitySchemaOverlayCatalog.ApplySingleOverlay(baseFacility, overlaid, widenMinOverlay));
    }

    [Fact]
    public async Task DeepPruning_StripsUnauthorizedFieldsFromAllSurfaces_And_NestedRepeaters()
    {
        var userId = Guid.NewGuid();
        var clientId = Guid.NewGuid();
        var facId = Guid.NewGuid();
        var ctx = new TestCurrentUserContext
        {
            UserId = userId,
            UserType = UserType.Client,
            TenantId = clientId,
            FacilityId = facId,
            Roles = ["ClientAdmin"],
            GrantedPermissions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                Permissions.Clients.View,
                Permissions.Clients.Edit
            }
        };

        using var db = CreateTestDb(ctx);
        var role = new Role { RoleName = SystemRoles.ClientAdmin, IsSystemRole = true };
        db.Facilities.Add(new Facility { Id = facId, FacilityCode = "FAC-KTM1", Name = "KTM", CountryCode = "NP", Timezone = "Asia/Kathmandu", IsActive = true });
        db.Clients.Add(new Client { Id = clientId, AccountCode = "APEX-001", NormalizedAccountCode = "APEX-001", CompanyName = "Apex", Currency = "USD", Status = ClientStatus.Active });
        db.ClientFacilityAccesses.Add(new ClientFacilityAccess { ClientId = clientId, FacilityId = facId, Status = FacilityAccessStatus.Active });
        db.Roles.Add(role);
        db.Users.Add(new User { Id = userId, Email = "cli@apex.local", FirstName = "Cli", LastName = "Admin", PasswordHash = "h", UserType = UserType.Client, ClientId = clientId, Status = UserStatus.Active });
        await db.SaveChangesAsync();
        db.UserRoles.Add(new UserRole { UserId = userId, RoleId = role.Id });
        db.RolePermissions.AddRange(
            new RolePermission { RoleId = role.Id, PermissionKey = Permissions.Clients.View, AccessLevel = AccessLevel.Read },
            new RolePermission { RoleId = role.Id, PermissionKey = Permissions.Clients.Edit, AccessLevel = AccessLevel.Write });
        await db.SaveChangesAsync();

        var engine = new SchemaEngineService(ctx, db);
        var env = await engine.ResolveEffectiveSchemaAsync("Client", null, null, CancellationToken.None);

        // Client user with clients:view + clients:edit CANNOT create or delete Client
        Assert.DoesNotContain(env.Schema.Actions, a => a.Id == "create");
        Assert.DoesNotContain(env.Schema.Actions, a => a.Id == "deactivate");
        Assert.Null(env.Schema.Endpoints.Create);
        Assert.Null(env.Schema.Endpoints.Delete);

        // SuperAdminOnlyWrite fields (slaTier, status, currency) must be readOnly for Client user
        Assert.True(env.Schema.Fields.Single(f => f.Name == "slaTier").ReadOnly);
        Assert.True(env.Schema.Fields.Single(f => f.Name == "status").ReadOnly);
        Assert.True(env.Schema.Fields.Single(f => f.Name == "currency").ReadOnly);
    }

    [Fact]
    public async Task RealHttp_SchemasController_EnforcesDbAuth_Isolation_ETag304_And_EpochInvalidation()
    {
        var dbName = $"mdm26_http_{Guid.NewGuid():N}";
        var facAId = Guid.NewGuid();
        var facBId = Guid.NewGuid();
        var clientId = Guid.NewGuid();
        var otherClientId = Guid.NewGuid();
        var superId = Guid.NewGuid();
        var staffAId = Guid.NewGuid();
        var clientUserId = Guid.NewGuid();
        var driverUserId = Guid.NewGuid();

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseDefaultServiceProvider(o => { o.ValidateScopes = false; o.ValidateOnBuild = false; });
        builder.WebHost.UseTestServer();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddMemoryCache();
        builder.Services.AddScoped<ITenantProvider>(_ => new TestTenantProvider { BypassTenantFilter = true });
        builder.Services.AddScoped<ICurrentUserContext, CurrentUserContext>();
        builder.Services.AddSingleton<IDateTimeProvider, TestClock>();
        builder.Services.AddSingleton<ICacheService, NoopCacheService>();
        builder.Services.AddScoped<Warehouse3PL.Infrastructure.Persistence.Interceptors.AuditableEntityInterceptor>();
        builder.Services.AddScoped<IConfigurationConsistencyService, Warehouse3PL.Infrastructure.Caching.ConfigurationConsistencyService>();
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
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtSecret))
                };
            });
        builder.Services.AddAuthorization();
        builder.Services.AddControllers().AddApplicationPart(typeof(SchemasController).Assembly);

        await using var app = builder.Build();
        app.UseMiddleware<ExceptionHandlingMiddleware>();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();

        int staffRoleId;
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Facilities.AddRange(
                new Facility { Id = facAId, FacilityCode = "FAC-KTM1", Name = "Kathmandu Hub", CountryCode = "NP", Timezone = "Asia/Kathmandu", IsActive = true },
                new Facility { Id = facBId, FacilityCode = "FAC-ORD1", Name = "Chicago Hub", CountryCode = "US", Timezone = "America/Chicago", IsActive = true });
            db.Clients.AddRange(
                new Client { Id = clientId, AccountCode = "APEX-001", NormalizedAccountCode = "APEX-001", CompanyName = "Apex", Currency = "USD", Status = ClientStatus.Active },
                new Client { Id = otherClientId, AccountCode = "BETA-001", NormalizedAccountCode = "BETA-001", CompanyName = "Beta", Currency = "USD", Status = ClientStatus.Active });
            db.ClientFacilityAccesses.Add(new ClientFacilityAccess { ClientId = clientId, FacilityId = facAId, Status = FacilityAccessStatus.Active });

            var superRole = new Role { RoleName = SystemRoles.SuperAdmin, IsSystemRole = true };
            var staffRole = new Role { RoleName = "FacilityStaffA", IsSystemRole = false };
            var clientRole = new Role { RoleName = SystemRoles.ClientAdmin, IsSystemRole = true };
            var driverRole = new Role { RoleName = SystemRoles.Driver, IsSystemRole = true };
            db.Roles.AddRange(superRole, staffRole, clientRole, driverRole);
            await db.SaveChangesAsync();
            staffRoleId = staffRole.Id;

            foreach (var p in Permissions.GetAllPermissions())
            {
                db.RolePermissions.Add(new RolePermission { RoleId = superRole.Id, PermissionKey = p, AccessLevel = AccessLevel.Admin });
            }
            db.RolePermissions.AddRange(
                new RolePermission { RoleId = staffRole.Id, PermissionKey = Permissions.Facilities.View, AccessLevel = AccessLevel.Read },
                new RolePermission { RoleId = staffRole.Id, PermissionKey = Permissions.Facilities.LocationsView, AccessLevel = AccessLevel.Read },
                new RolePermission { RoleId = clientRole.Id, PermissionKey = Permissions.Clients.View, AccessLevel = AccessLevel.Read },
                new RolePermission { RoleId = clientRole.Id, PermissionKey = Permissions.Items.View, AccessLevel = AccessLevel.Read },
                new RolePermission { RoleId = driverRole.Id, PermissionKey = Permissions.Dispatch.ExecuteDelivery, AccessLevel = AccessLevel.Execute });

            db.Users.AddRange(
                new User { Id = superId, Email = "super@n.local", FirstName = "S", LastName = "A", PasswordHash = "h", UserType = UserType.Staff, AssignedFacilityId = facAId, Status = UserStatus.Active },
                new User { Id = staffAId, Email = "staffa@n.local", FirstName = "St", LastName = "A", PasswordHash = "h", UserType = UserType.Staff, AssignedFacilityId = facAId, Status = UserStatus.Active },
                new User { Id = clientUserId, Email = "cli@n.local", FirstName = "Cl", LastName = "A", PasswordHash = "h", UserType = UserType.Client, ClientId = clientId, Status = UserStatus.Active },
                new User { Id = driverUserId, Email = "drv@n.local", FirstName = "Dr", LastName = "V", PasswordHash = "h", UserType = UserType.Driver, Status = UserStatus.Active });
            await db.SaveChangesAsync();

            db.UserRoles.AddRange(
                new UserRole { UserId = superId, RoleId = superRole.Id },
                new UserRole { UserId = staffAId, RoleId = staffRole.Id },
                new UserRole { UserId = clientUserId, RoleId = clientRole.Id },
                new UserRole { UserId = driverUserId, RoleId = driverRole.Id });
            await db.SaveChangesAsync();
        }

        var client = app.GetTestClient();

        // 1. Driver excluded from registry and direct schema access (403)
        var drvJwt = IssueJwt(driverUserId, UserType.Driver, null, null, [SystemRoles.Driver], [Permissions.Dispatch.ExecuteDelivery]);
        var drvReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/schemas");
        drvReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", drvJwt);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(drvReq)).StatusCode);

        // 2. Assigned-facility Staff A gets only permitted schemas, receives NP/FAC-KTM1 overlay, and is blocked on Fac B (403)
        var staffJwt = IssueJwt(staffAId, UserType.Staff, null, facAId, ["FacilityStaffA"], [Permissions.Facilities.View, Permissions.Facilities.LocationsView, Permissions.Facilities.LocationsManage]);
        var regReq = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/schemas?facilityId={facAId}");
        regReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", staffJwt);
        var regResp = await client.SendAsync(regReq);
        Assert.Equal(HttpStatusCode.OK, regResp.StatusCode);
        var regJson = await regResp.Content.ReadAsStringAsync();
        Assert.Contains("\"Location\"", regJson);
        Assert.DoesNotContain("\"FxRate\"", regJson);

        var foreignFacReq = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/schemas/Location?facilityId={facBId}");
        foreignFacReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", staffJwt);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(foreignFacReq)).StatusCode);

        // 3. Conflicting X-Facility-Id header rejected (400)
        var conflictHdrReq = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/schemas/Location?facilityId={facAId}");
        conflictHdrReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", staffJwt);
        conflictHdrReq.Headers.Add("X-Facility-Id", facBId.ToString());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(conflictHdrReq)).StatusCode);

        // 4. ETag stability & 304 Not Modified, then permission revocation -> 403 even with matching If-None-Match!
        var facSchemaReq = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/schemas/Facility?facilityId={facAId}");
        facSchemaReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", staffJwt);
        var facSchemaResp = await client.SendAsync(facSchemaReq);
        Assert.Equal(HttpStatusCode.OK, facSchemaResp.StatusCode);
        var etag1 = facSchemaResp.Headers.ETag?.Tag;
        Assert.False(string.IsNullOrWhiteSpace(etag1));
        var facBody = await facSchemaResp.Content.ReadAsStringAsync();
        Assert.Contains("Province / District", facBody); // NP country overlay applied!

        var condReq = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/schemas/Facility?facilityId={facAId}");
        condReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", staffJwt);
        condReq.Headers.IfNoneMatch.ParseAdd(etag1);
        Assert.Equal(HttpStatusCode.NotModified, (await client.SendAsync(condReq)).StatusCode);

        // Mutate MDM-1.5 Facility epoch -> ETag must change and return 200 OK instead of 304!
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var key = facAId.ToString("D").ToUpperInvariant();
            var existingEpoch = await db.ConfigurationScopeEpochs.FirstOrDefaultAsync(e => e.ScopeType == ConfigurationScopeType.Facility && e.ScopeKey == key);
            if (existingEpoch != null)
            {
                existingEpoch.CurrentEpoch += 5;
            }
            else
            {
                db.ConfigurationScopeEpochs.Add(new ConfigurationScopeEpoch
                {
                    ScopeType = ConfigurationScopeType.Facility,
                    ScopeKey = key,
                    CurrentEpoch = 5
                });
            }
            await db.SaveChangesAsync();
        }
        var postEpochReq = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/schemas/Facility?facilityId={facAId}");
        postEpochReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", staffJwt);
        postEpochReq.Headers.IfNoneMatch.ParseAdd(etag1);
        var postEpochResp = await client.SendAsync(postEpochReq);
        Assert.Equal(HttpStatusCode.OK, postEpochResp.StatusCode);
        var etag2 = postEpochResp.Headers.ETag?.Tag;
        Assert.NotEqual(etag1, etag2);

        // Revoke facilities:view in DB -> conditional 304 MUST fail closed with 403!
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var rp = await db.RolePermissions.FirstAsync(r => r.RoleId == staffRoleId && r.PermissionKey == Permissions.Facilities.View);
            db.RolePermissions.Remove(rp);
            await db.SaveChangesAsync();
        }
        var revokedReq = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/schemas/Facility?facilityId={facAId}");
        revokedReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", staffJwt);
        revokedReq.Headers.IfNoneMatch.ParseAdd(etag2);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(revokedReq)).StatusCode);

        // 5. Client isolation: Client user cannot request foreign tenant schema (403) or Staff-only FacilityDefault schemas
        var cliJwt = IssueJwt(clientUserId, UserType.Client, clientId, null, [SystemRoles.ClientAdmin], [Permissions.Clients.View, Permissions.Items.View]);
        var cliForeignReq = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/schemas/Item?clientId={otherClientId}");
        cliForeignReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cliJwt);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(cliForeignReq)).StatusCode);

        var cliZoneReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/schemas/WarehouseZone");
        cliZoneReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cliJwt);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(cliZoneReq)).StatusCode);
    }

    [Fact]
    public async Task RealHttp_SchemasController_R01_NegativeAuthScopeAndFailClosedPruning()
    {
        var dbName = $"mdm26_r01_{Guid.NewGuid():N}";
        var facAId = Guid.NewGuid();
        var facInactiveId = Guid.NewGuid();
        var activeClientId = Guid.NewGuid();
        var inactiveClientId = Guid.NewGuid();
        var revokedClientId = Guid.NewGuid();
        var unassignedStaffId = Guid.NewGuid();
        var assignedStaffId = Guid.NewGuid();
        var clientUserInactiveId = Guid.NewGuid();

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseTestServer();
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddMemoryCache();
        builder.Services.AddScoped<ITenantProvider>(_ => new TestTenantProvider { BypassTenantFilter = true });
        builder.Services.AddScoped<ICurrentUserContext, CurrentUserContext>();
        builder.Services.AddSingleton<IDateTimeProvider, TestClock>();
        builder.Services.AddSingleton<ICacheService, NoopCacheService>();
        builder.Services.AddScoped<Warehouse3PL.Infrastructure.Persistence.Interceptors.AuditableEntityInterceptor>();
        builder.Services.AddScoped<IConfigurationConsistencyService, Warehouse3PL.Infrastructure.Caching.ConfigurationConsistencyService>();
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
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtSecret))
                };
            });
        builder.Services.AddAuthorization();
        builder.Services.AddControllers().AddApplicationPart(typeof(SchemasController).Assembly);

        await using var app = builder.Build();
        app.UseMiddleware<ExceptionHandlingMiddleware>();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();

        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Facilities.AddRange(
                new Facility { Id = facAId, FacilityCode = "FAC-KTM1", Name = "Active KTM", CountryCode = "NP", Timezone = "Asia/Kathmandu", IsActive = true },
                new Facility { Id = facInactiveId, FacilityCode = "FAC-OLD", Name = "Inactive", CountryCode = "US", Timezone = "UTC", IsActive = false });
            db.Clients.AddRange(
                new Client { Id = activeClientId, AccountCode = "ACT-1", NormalizedAccountCode = "ACT-1", CompanyName = "Active Co", Currency = "USD", Status = ClientStatus.Active },
                new Client { Id = inactiveClientId, AccountCode = "SUSP-1", NormalizedAccountCode = "SUSP-1", CompanyName = "Suspended Co", Currency = "USD", Status = ClientStatus.Suspended },
                new Client { Id = revokedClientId, AccountCode = "REV-1", NormalizedAccountCode = "REV-1", CompanyName = "Revoked Co", Currency = "USD", Status = ClientStatus.Active });
            db.ClientFacilityAccesses.AddRange(
                new ClientFacilityAccess { ClientId = activeClientId, FacilityId = facAId, Status = FacilityAccessStatus.Active },
                new ClientFacilityAccess { ClientId = revokedClientId, FacilityId = facAId, Status = FacilityAccessStatus.Revoked });

            var staffRole = new Role { RoleName = "R01Staff", IsSystemRole = false };
            var cliRole = new Role { RoleName = SystemRoles.ClientAdmin, IsSystemRole = true };
            db.Roles.AddRange(staffRole, cliRole);
            await db.SaveChangesAsync();

            db.RolePermissions.AddRange(
                new RolePermission { RoleId = staffRole.Id, PermissionKey = Permissions.Global.ReferenceView, AccessLevel = AccessLevel.Read },
                new RolePermission { RoleId = staffRole.Id, PermissionKey = Permissions.Facilities.LocationsView, AccessLevel = AccessLevel.Read },
                new RolePermission { RoleId = staffRole.Id, PermissionKey = Permissions.Items.View, AccessLevel = AccessLevel.Read },
                new RolePermission { RoleId = cliRole.Id, PermissionKey = Permissions.Clients.View, AccessLevel = AccessLevel.Read });
            db.Users.AddRange(
                new User { Id = unassignedStaffId, Email = "unassigned@nexus.local", FirstName = "Un", LastName = "Assigned", PasswordHash = "h", UserType = UserType.Staff, AssignedFacilityId = null, Status = UserStatus.Active },
                new User { Id = assignedStaffId, Email = "assigned@nexus.local", FirstName = "As", LastName = "Signed", PasswordHash = "h", UserType = UserType.Staff, AssignedFacilityId = facAId, Status = UserStatus.Active },
                new User { Id = clientUserInactiveId, Email = "suspcli@nexus.local", FirstName = "Su", LastName = "Cli", PasswordHash = "h", UserType = UserType.Client, ClientId = inactiveClientId, Status = UserStatus.Active });
            await db.SaveChangesAsync();

            db.UserRoles.AddRange(
                new UserRole { UserId = unassignedStaffId, RoleId = staffRole.Id },
                new UserRole { UserId = assignedStaffId, RoleId = staffRole.Id },
                new UserRole { UserId = clientUserInactiveId, RoleId = cliRole.Id });
            await db.SaveChangesAsync();
        }

        var client = app.GetTestClient();

        // 1. Unassigned non-SuperAdmin Staff: allowed global reference, rejected for facility-scoped schema, rejected for token facility claim
        var unassignedJwtNoFac = IssueJwt(unassignedStaffId, UserType.Staff, null, null, ["R01Staff"], [Permissions.Global.ReferenceView, Permissions.Facilities.LocationsView]);
        var globalReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/schemas/CountryProfile");
        globalReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", unassignedJwtNoFac);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(globalReq)).StatusCode);

        var locReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/schemas/Location");
        locReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", unassignedJwtNoFac);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(locReq)).StatusCode);

        var unassignedJwtWithClaim = IssueJwt(unassignedStaffId, UserType.Staff, null, facAId, ["R01Staff"], [Permissions.Global.ReferenceView, Permissions.Facilities.LocationsView]);
        var spoofedClaimReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/schemas/Location");
        spoofedClaimReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", unassignedJwtWithClaim);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(spoofedClaimReq)).StatusCode);

        // 2. Assigned Staff with stale token facility claim != DB AssignedFacilityId -> 403
        var staleTokenJwt = IssueJwt(assignedStaffId, UserType.Staff, null, facInactiveId, ["R01Staff"], [Permissions.Facilities.LocationsView]);
        var staleReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/schemas/Location");
        staleReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", staleTokenJwt);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(staleReq)).StatusCode);

        // 3. Assigned Staff requesting inactive/revoked client -> 403
        var assignedJwt = IssueJwt(assignedStaffId, UserType.Staff, null, facAId, ["R01Staff"], [Permissions.Items.View]);
        var inactiveCliReq = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/schemas/Item?clientId={inactiveClientId}");
        inactiveCliReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", assignedJwt);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(inactiveCliReq)).StatusCode);

        var revokedCliReq = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/schemas/Item?clientId={revokedClientId}");
        revokedCliReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", assignedJwt);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(revokedCliReq)).StatusCode);

        // 4. Client user whose assigned Client is Suspended -> 403
        var suspCliJwt = IssueJwt(clientUserInactiveId, UserType.Client, inactiveClientId, null, [SystemRoles.ClientAdmin], [Permissions.Clients.View]);
        var suspCliReq = new HttpRequestMessage(HttpMethod.Get, "/api/v1/schemas/Client");
        suspCliReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", suspCliJwt);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(suspCliReq)).StatusCode);

        // 5. SuperAdmin requesting inactive Facility -> 404 Not Found
        var superAdminId = Guid.NewGuid();
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var saRole = new Role { RoleName = SystemRoles.SuperAdmin, IsSystemRole = true };
            db.Roles.Add(saRole);
            db.Users.Add(new User { Id = superAdminId, Email = "sa-r01@nexus.local", FirstName = "SA", LastName = "R01", PasswordHash = "h", UserType = UserType.Staff, Status = UserStatus.Active });
            await db.SaveChangesAsync();
            db.UserRoles.Add(new UserRole { UserId = superAdminId, RoleId = saRole.Id });
            await db.SaveChangesAsync();
        }
        var saJwt = IssueJwt(superAdminId, UserType.Staff, null, null, [SystemRoles.SuperAdmin], Permissions.GetAllPermissions());
        var inactiveFacReq = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/schemas/Location?facilityId={facInactiveId}");
        inactiveFacReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", saJwt);
        Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(inactiveFacReq)).StatusCode);
    }

    private static string IssueJwt(
        Guid userId,
        UserType userType,
        Guid? clientId,
        Guid? facilityId,
        IEnumerable<string> roles,
        IEnumerable<string> permissions)
    {
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, userId.ToString()),
            new("user_type", userType.ToString())
        };
        if (clientId.HasValue) claims.Add(new("client_id", clientId.Value.ToString()));
        if (facilityId.HasValue) claims.Add(new("facility_id", facilityId.Value.ToString()));
        foreach (var r in roles) claims.Add(new(ClaimTypes.Role, r));
        foreach (var p in permissions) claims.Add(new("permission", p));

        var creds = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtSecret)), SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(JwtIssuer, JwtAudience, claims, expires: DateTime.UtcNow.AddMinutes(15), signingCredentials: creds);
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private sealed class TestClock : IDateTimeProvider
    {
        public DateTime UtcNow => DateTime.UtcNow;
    }

    private sealed class NoopCacheService : ICacheService
    {
        public Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default) => Task.FromResult<T?>(default);
        public Task SetAsync<T>(string key, T value, TimeSpan? slidingExpiration = null, TimeSpan? absoluteExpiration = null, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RemoveAsync(string key, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RemoveByPrefixAsync(string prefixKey, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RemoveLocalByPrefixAsync(string prefixKey, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
