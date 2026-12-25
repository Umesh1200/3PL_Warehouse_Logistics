using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.Tokens;
using Warehouse3PL.Application;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Entities.Transportation;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure.Authentication;
using Warehouse3PL.Infrastructure.Authorization;
using Warehouse3PL.Infrastructure.Caching;
using Warehouse3PL.Infrastructure.Persistence;
using Warehouse3PL.Infrastructure.Persistence.Interceptors;
using Warehouse3PL.Infrastructure.Persistence.Seed;
using Warehouse3PL.Infrastructure.Services.Shipping;
using Warehouse3PL.UnitTests.Common;
using Warehouse3PL.WebApi.Controllers;
using Warehouse3PL.WebApi.Middleware;
using Xunit;

namespace Warehouse3PL.UnitTests.Transportation;

public class Mdm41RemediationR01R03Tests
{
    private const string JwtIssuer = "Warehouse3PL-Test";
    private const string JwtSecret = "SuperSecretTestSigningKeyForMdm41RemediationTests_2026!";

    private static ApplicationDbContext CreateDb()
        => TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            $"mdm41-remediation-{Guid.NewGuid():N}");

    private sealed class TestClock : IDateTimeProvider
    {
        public DateTime UtcNow => DateTime.UtcNow;
    }

    private sealed class NoopCache : ICacheService
    {
        public Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default) => Task.FromResult<T?>(default);
        public Task SetAsync<T>(string key, T value, TimeSpan? expiration = null, TimeSpan? localExpiration = null, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RemoveAsync(string key, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RemoveByPrefixAsync(string prefixKey, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RemoveLocalByPrefixAsync(string prefixKey, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private static string IssueJwt(
        Guid userId,
        UserType userType,
        Guid? tenantId,
        Guid? facilityId,
        IEnumerable<string> roles,
        IEnumerable<string> permissions)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, userId.ToString()),
            new("user_type", userType.ToString())
        };
        if (tenantId.HasValue) claims.Add(new Claim("tenant_id", tenantId.Value.ToString()));
        if (facilityId.HasValue) claims.Add(new Claim("facility_id", facilityId.Value.ToString()));
        foreach (var r in roles) claims.Add(new Claim(ClaimTypes.Role, r));
        foreach (var p in permissions) claims.Add(new Claim("permission", p));

        var creds = new SigningCredentials(
            new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtSecret)),
            SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(
            issuer: JwtIssuer,
            audience: "Warehouse3PL-Client",
            claims: claims,
            expires: DateTime.UtcNow.AddHours(1),
            signingCredentials: creds);
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    [Fact]
    public async Task R01_HttpAuthorization_EnforcesPrincipalScopeFacilityIsolationAndChildOwnership()
    {
        var dbName = $"mdm41-http-{Guid.NewGuid():N}";
        var facAId = Guid.NewGuid();
        var facBId = Guid.NewGuid();
        var clientAId = Guid.NewGuid();
        var clientBId = Guid.NewGuid();
        var superAdminId = Guid.NewGuid();
        var staffAId = Guid.NewGuid();
        var clientAUserId = Guid.NewGuid();
        var driverUserId = Guid.NewGuid();

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseDefaultServiceProvider(o => { o.ValidateScopes = false; o.ValidateOnBuild = false; });
        builder.WebHost.UseTestServer();

        builder.Services.AddHttpContextAccessor();
        builder.Services.AddMemoryCache();
        builder.Services.AddScoped<ITenantProvider, TenantProvider>();
        builder.Services.AddScoped<ICurrentUserContext, CurrentUserContext>();
        builder.Services.AddSingleton<IDateTimeProvider, TestClock>();
        builder.Services.AddSingleton<ICacheService, NoopCache>();
        builder.Services.AddScoped<AuditableEntityInterceptor>();
        builder.Services.AddDbContext<ApplicationDbContext>(o =>
            o.UseInMemoryDatabase(dbName).ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
        builder.Services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<ApplicationDbContext>());
        builder.Services.AddApplicationServices();
        builder.Services.AddScoped<CarrierMasterAuthorization>();
        builder.Services.AddScoped<ICarrierMasterService, CarrierMasterService>();
        builder.Services.AddScoped<ICarrierAdapterFactory, CarrierAdapterFactory>();
        builder.Services.AddScoped<IShippingCarrierService, SimulatedCarrierService>();

        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(opt =>
            {
                opt.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = JwtIssuer,
                    ValidateAudience = false,
                    ValidateLifetime = true,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtSecret)),
                    ClockSkew = TimeSpan.FromMinutes(1)
                };
            });

        builder.Services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
        builder.Services.AddScoped<IAuthorizationHandler, PermissionAuthorizationHandler>();
        builder.Services.AddAuthorization();
        builder.Services.AddControllers().AddApplicationPart(typeof(CarriersController).Assembly);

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
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                await ReferenceCatalogSeeder.SeedAsync(db);
                db.Facilities.AddRange(
                    new Facility { Id = facAId, FacilityCode = "FAC-A", Name = "Facility A", CountryCode = "US", Timezone = "America/Chicago", IsActive = true },
                    new Facility { Id = facBId, FacilityCode = "FAC-B", Name = "Facility B", CountryCode = "US", Timezone = "America/New_York", IsActive = true });
                db.Clients.AddRange(
                    new Client { Id = clientAId, AccountCode = "CLI-A", CompanyName = "Client A", Currency = "USD", Status = ClientStatus.Active },
                    new Client { Id = clientBId, AccountCode = "CLI-B", CompanyName = "Client B", Currency = "USD", Status = ClientStatus.Active });
                db.ClientFacilityAccesses.AddRange(
                    new ClientFacilityAccess { ClientId = clientAId, FacilityId = facAId, Status = FacilityAccessStatus.Active },
                    new ClientFacilityAccess { ClientId = clientBId, FacilityId = facBId, Status = FacilityAccessStatus.Active });

                var rSuper = new Role { RoleName = SystemRoles.SuperAdmin };
                var rStaff = new Role { RoleName = "FacilityDispatchBilling" };
                var rClient = new Role { RoleName = "ClientViewer" };
                var rDriver = new Role { RoleName = SystemRoles.Driver };
                db.Roles.AddRange(rSuper, rStaff, rClient, rDriver);

                db.Users.AddRange(
                    new User { Id = superAdminId, Email = "super@test.local", PasswordHash = "x", FirstName = "Super", LastName = "Admin", UserType = UserType.Staff, Status = UserStatus.Active },
                    new User { Id = staffAId, Email = "staffa@test.local", PasswordHash = "x", FirstName = "Staff", LastName = "A", UserType = UserType.Staff, AssignedFacilityId = facAId, Status = UserStatus.Active },
                    new User { Id = clientAUserId, Email = "clienta@test.local", PasswordHash = "x", FirstName = "Client", LastName = "A", UserType = UserType.Client, ClientId = clientAId, Status = UserStatus.Active },
                    new User { Id = driverUserId, Email = "driver@test.local", PasswordHash = "x", FirstName = "Driver", LastName = "User", UserType = UserType.Driver, Status = UserStatus.Active });

                await db.SaveChangesAsync();

                foreach (var perm in new[] { Permissions.Dispatch.View, Permissions.Dispatch.ManageRuns, Permissions.Billing.View, Permissions.Billing.ManageRates })
                {
                    db.RolePermissions.Add(new RolePermission { RoleId = rStaff.Id, PermissionKey = perm });
                }
                db.RolePermissions.Add(new RolePermission { RoleId = rClient.Id, PermissionKey = Permissions.Billing.View });
                db.RolePermissions.Add(new RolePermission { RoleId = rDriver.Id, PermissionKey = Permissions.Dispatch.View });

                db.UserRoles.AddRange(
                    new UserRole { UserId = superAdminId, RoleId = rSuper.Id },
                    new UserRole { UserId = staffAId, RoleId = rStaff.Id },
                    new UserRole { UserId = clientAUserId, RoleId = rClient.Id },
                    new UserRole { UserId = driverUserId, RoleId = rDriver.Id });

                await db.SaveChangesAsync();
            }

            var client = app.GetTestClient();

            // 1. Unauthenticated -> 401
            var unauth = await client.GetAsync("/api/v1/carriers");
            Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);

            var superToken = IssueJwt(superAdminId, UserType.Staff, null, null, [SystemRoles.SuperAdmin], []);
            var staffAToken = IssueJwt(staffAId, UserType.Staff, null, facAId, ["FacilityDispatchBilling"],
                [Permissions.Dispatch.View, Permissions.Dispatch.ManageRuns, Permissions.Billing.View, Permissions.Billing.ManageRates]);
            var clientAToken = IssueJwt(clientAUserId, UserType.Client, clientAId, null, ["ClientViewer"], [Permissions.Billing.View]);
            var driverToken = IssueJwt(driverUserId, UserType.Driver, null, null, [SystemRoles.Driver], [Permissions.Dispatch.View]);

            // 2. SuperAdmin creates Global carrier, Fac-B carrier, Fac-B zone, Fac-B agreement
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", superToken);
            var globalCarResp = await client.PostAsJsonAsync("/api/v1/carriers", new CreateCarrierMasterRequest(
                "GLB-CAR", "Global Carrier", CarrierMode.Parcel, CarrierIntegrationMode.Simulated, "USD"));
            Assert.Equal(HttpStatusCode.Created, globalCarResp.StatusCode);
            var globalCar = await globalCarResp.Content.ReadFromJsonAsync<CarrierMasterDto>();

            var facBCarResp = await client.PostAsJsonAsync("/api/v1/carriers", new CreateCarrierMasterRequest(
                "FACB-CAR", "FacB Carrier", CarrierMode.Parcel, CarrierIntegrationMode.Simulated, "USD", FacilityId: facBId));
            Assert.Equal(HttpStatusCode.Created, facBCarResp.StatusCode);
            var facBCar = await facBCarResp.Content.ReadFromJsonAsync<CarrierMasterDto>();

            var facBZoneResp = await client.PostAsJsonAsync("/api/v1/shipping-zones", new CreateShippingZoneRequest(
                "ZN-FACB", "FacB Zone", "US", ShippingZoneType.Domestic, OriginFacilityId: facBId));
            Assert.Equal(HttpStatusCode.Created, facBZoneResp.StatusCode);
            var facBZone = await facBZoneResp.Content.ReadFromJsonAsync<ShippingZoneDto>();

            var facBAgreeResp = await client.PostAsJsonAsync("/api/v1/carrier-rate-agreements", new CreateCarrierRateAgreementRequest(
                "FACB-CAR", "AGR-FACB", "FacB Agreement", 15m, CarrierMasterId: facBCar!.Id, FacilityId: facBId, ClientId: clientBId));
            Assert.Equal(HttpStatusCode.Created, facBAgreeResp.StatusCode);
            var facBAgree = await facBAgreeResp.Content.ReadFromJsonAsync<CarrierRateAgreementDto>();

            // 3. Driver -> 403 everywhere
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", driverToken);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/carriers")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/shipping-zones")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/carrier-rate-agreements")).StatusCode);

            // 4. Client -> read allowed within own scope, mutations & cross-scope forbidden
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", clientAToken);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/carriers")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/v1/carriers?clientId={clientBId}")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/v1/carriers?facilityId={facBId}")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/v1/carriers", new CreateCarrierMasterRequest(
                "CLI-CAR", "Client Attempt", CarrierMode.Parcel, CarrierIntegrationMode.Simulated, "USD", FacilityId: facAId, ClientId: clientAId))).StatusCode);

            // 5. Facility-scoped Staff (facA)
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", staffAToken);

            // Cannot create global (FacilityId == null) or cross-facility (facB) carrier/zone/agreement
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/v1/carriers", new CreateCarrierMasterRequest(
                "STAFF-GLB", "Staff Global", CarrierMode.Parcel, CarrierIntegrationMode.Simulated, "USD"))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/v1/carriers", new CreateCarrierMasterRequest(
                "STAFF-FB", "Staff FacB", CarrierMode.Parcel, CarrierIntegrationMode.Simulated, "USD", FacilityId: facBId))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/v1/shipping-zones", new CreateShippingZoneRequest(
                "ZN-GLB", "Staff Global Zone", "US", ShippingZoneType.Domestic))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/v1/carrier-rate-agreements", new CreateCarrierRateAgreementRequest(
                "GLB-CAR", "AGR-CW", "Client Wide", 10m, FacilityId: null, ClientId: clientAId))).StatusCode);

            // Cannot mutate global or Fac-B carrier/zone child operations
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"/api/v1/carriers/{globalCar!.Id}/activate", null)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync($"/api/v1/carriers/{globalCar.Id}/services",
                new UpsertCarrierServiceRequest("SVC1", "Svc", CarrierServiceLevel.StandardGround, 1, 3, false))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync($"/api/v1/shipping-zones/{facBZone!.Id}/rules",
                new CreateShippingZoneRuleRequest("US", PostalCodePrefix: "100"))).StatusCode);

            // Cannot read Fac-B resources or query Fac-B
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/v1/carriers/{facBCar.Id}")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/v1/shipping-zones/{facBZone.Id}")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/v1/carrier-rate-agreements/{facBAgree!.Id}")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/v1/carriers?facilityId={facBId}")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/v1/carriers?clientId={clientBId}")).StatusCode);

            // Can read global carrier & create within facA for clientA
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/v1/carriers/{globalCar.Id}")).StatusCode);
            var staffFacACar = await client.PostAsJsonAsync("/api/v1/carriers", new CreateCarrierMasterRequest(
                "FACA-CAR", "FacA Carrier", CarrierMode.Parcel, CarrierIntegrationMode.Simulated, "USD", FacilityId: facAId, ClientId: clientAId));
            Assert.Equal(HttpStatusCode.Created, staffFacACar.StatusCode);
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    [Fact]
    public async Task R02_DeterministicResolution_EnforcesMasterIdentityZoneScopeCompatibilityAndUomPricing()
    {
        await using var db = CreateDb();
        await ReferenceCatalogSeeder.SeedAsync(db);

        var facA = new Facility { Id = Guid.NewGuid(), FacilityCode = "FA", Name = "Fac A", CountryCode = "US", Timezone = "America/Chicago", IsActive = true };
        var facB = new Facility { Id = Guid.NewGuid(), FacilityCode = "FB", Name = "Fac B", CountryCode = "US", Timezone = "America/New_York", IsActive = true };
        db.Facilities.AddRange(facA, facB);
        await db.SaveChangesAsync();

        var service = new CarrierMasterService(db);
        var factory = new CarrierAdapterFactory(db, service, NullLogger<SimulatedCarrierService>.Instance);

        // 1. Global zone resolution must NOT select carrier-specific or facility-specific zones
        var facZone = await service.CreateZoneAsync(new CreateShippingZoneRequest("ZN-FA", "FacA Zone", "US", ShippingZoneType.Metro, OriginFacilityId: facA.Id, DefaultTransitDays: 1));
        await service.AddZoneRuleAsync(facZone.Id, new CreateShippingZoneRuleRequest("US", PostalCodePrefix: "606", Priority: 1));

        var carrierA = await service.CreateCarrierAsync(new CreateCarrierMasterRequest("DUAL", "Carrier A", CarrierMode.Parcel, CarrierIntegrationMode.Simulated, "USD", FacilityId: facA.Id));
        await service.ActivateCarrierAsync(carrierA.Id);
        await service.AddServiceAsync(carrierA.Id, new UpsertCarrierServiceRequest("GND", "Ground", CarrierServiceLevel.StandardGround, 2, 4, false));

        var carrierZone = await service.CreateZoneAsync(new CreateShippingZoneRequest("ZN-CAR-A", "CarrierA Zone", "US", ShippingZoneType.Metro, CarrierMasterId: carrierA.Id, OriginFacilityId: facA.Id, DefaultTransitDays: 1));
        await service.AddZoneRuleAsync(carrierZone.Id, new CreateShippingZoneRuleRequest("US", PostalCodePrefix: "606", Priority: 1));

        Assert.Null(await service.ResolveZoneAsync("US", postalCode: "60601", carrierMasterId: null, originFacilityId: null));
        var resolvedFacGlobal = await service.ResolveZoneAsync("US", postalCode: "60601", carrierMasterId: null, originFacilityId: facA.Id);
        Assert.Equal(facZone.Id, resolvedFacGlobal?.ZoneId);

        // 2. Exact CarrierMasterId matching: CarrierB with same CarrierCode must NOT match CarrierA's agreement
        var carrierB = await service.CreateCarrierAsync(new CreateCarrierMasterRequest("DUAL", "Carrier B", CarrierMode.Parcel, CarrierIntegrationMode.Simulated, "USD", FacilityId: facB.Id));
        await service.ActivateCarrierAsync(carrierB.Id);
        await service.AddServiceAsync(carrierB.Id, new UpsertCarrierServiceRequest("GND", "Ground", CarrierServiceLevel.StandardGround, 2, 4, false));

        await service.CreateRateAgreementAsync(new CreateCarrierRateAgreementRequest(
            "DUAL", "AGR-CA", "CarrierA Only", 50m, CarrierMasterId: carrierA.Id, FacilityId: facA.Id));

        var resB = await factory.ResolveCarrierAndRateAsync(new CarrierRateResolutionRequest(
            "DUAL", facB.Id, null, "US", null, "10001", null, 2m));
        var quoteB = Assert.Single(resB.Quotes);
        Assert.True(quoteB.IsSimulatedFallback);
        Assert.Null(quoteB.AgreementCode);

        // 3. Cross-scope compatibility rejections
        await Assert.ThrowsAsync<ValidationException>(() => service.CreateRateAgreementAsync(new CreateCarrierRateAgreementRequest(
            "DUAL", "AGR-BAD-FAC", "Bad Fac", 10m, CarrierMasterId: carrierA.Id, FacilityId: facB.Id)));
        await Assert.ThrowsAsync<ValidationException>(() => service.CreateRateAgreementAsync(new CreateCarrierRateAgreementRequest(
            "DUAL", "AGR-BAD-ZN", "Bad Zone", 10m, CarrierMasterId: carrierA.Id, FacilityId: facA.Id, ShippingZoneId: carrierZone.Id, DestinationCountryCode: "CA")));

        // 4. UOM pricing: LB, SHIPMENT, and UNIT/PIECE rejection vs explicit PieceCount
        var cLb = await service.CreateCarrierAsync(new CreateCarrierMasterRequest("LB-CAR", "LB Carrier", CarrierMode.Parcel, CarrierIntegrationMode.Simulated, "USD", FacilityId: facA.Id));
        await service.ActivateCarrierAsync(cLb.Id);
        await service.AddServiceAsync(cLb.Id, new UpsertCarrierServiceRequest("S1", "Svc", CarrierServiceLevel.StandardGround, 2, 4, false));
        await service.CreateRateAgreementAsync(new CreateCarrierRateAgreementRequest(
            "LB-CAR", "AGR-LB", "LB Rate", 10m, UnitOfMeasure: "LB", CarrierMasterId: cLb.Id, FacilityId: facA.Id));

        var lbRes = await factory.ResolveCarrierAndRateAsync(new CarrierRateResolutionRequest("LB-CAR", facA.Id, null, "US", null, "60601", null, 10m));
        // 10 kg = 22.0462262 lb * $10 = $220.46
        Assert.Equal(220.46m, Assert.Single(lbRes.Quotes).TotalAmount);

        var cPiece = await service.CreateCarrierAsync(new CreateCarrierMasterRequest("PC-CAR", "Piece Carrier", CarrierMode.Parcel, CarrierIntegrationMode.Simulated, "USD", FacilityId: facA.Id));
        await service.ActivateCarrierAsync(cPiece.Id);
        await service.AddServiceAsync(cPiece.Id, new UpsertCarrierServiceRequest("S1", "Svc", CarrierServiceLevel.StandardGround, 2, 4, false));
        await service.CreateRateAgreementAsync(new CreateCarrierRateAgreementRequest(
            "PC-CAR", "AGR-PC", "Piece Rate", 12m, UnitOfMeasure: "PIECE", CarrierMasterId: cPiece.Id, FacilityId: facA.Id));

        await Assert.ThrowsAsync<ValidationException>(() => factory.ResolveCarrierAndRateAsync(
            new CarrierRateResolutionRequest("PC-CAR", facA.Id, null, "US", null, "60601", null, 5m)));

        var pcRes = await factory.ResolveCarrierAndRateAsync(
            new CarrierRateResolutionRequest("PC-CAR", facA.Id, null, "US", null, "60601", null, 5m, PieceCount: 3));
        Assert.Equal(36m, Assert.Single(pcRes.Quotes).TotalAmount);
    }

    [Fact]
    public async Task R03_OperationalCarrierIntegration_EnforcesPersistedLifecycleGatingAndContractualPricing()
    {
        await using var db = CreateDb();
        await ReferenceCatalogSeeder.SeedAsync(db);

        var fac = new Facility
        {
            Id = Guid.NewGuid(),
            FacilityCode = "FAC-NP",
            Name = "Kathmandu Hub",
            CountryCode = "NP",
            Timezone = "Asia/Kathmandu",
            AddressLine1 = "Ring Road",
            City = "Kathmandu",
            StateOrProvince = "Bagmati",
            PostalCode = "44600",
            IsActive = true
        };
        var client = new Client { Id = Guid.NewGuid(), AccountCode = "CLI-NP", CompanyName = "Nepal Co", Currency = "NPR", Status = ClientStatus.Active };
        db.Facilities.Add(fac);
        db.Clients.Add(client);
        await db.SaveChangesAsync();

        var masterSvc = new CarrierMasterService(db);
        var factory = new CarrierAdapterFactory(db, masterSvc, NullLogger<SimulatedCarrierService>.Instance);
        var carrierSvc = new SimulatedCarrierService(NullLogger<SimulatedCarrierService>.Instance, factory);
        var labelSvc = new ShippingLabelService(db, carrierSvc, NullLogger<ShippingLabelService>.Instance);

        var carrier = await masterSvc.CreateCarrierAsync(new CreateCarrierMasterRequest(
            "NP-OPER", "Nepal Operational Carrier", CarrierMode.Courier, CarrierIntegrationMode.Simulated, "NPR", "NP", fac.Id, client.Id));
        await masterSvc.ActivateCarrierAsync(carrier.Id);
        var svc = await masterSvc.AddServiceAsync(carrier.Id, new UpsertCarrierServiceRequest(
            "EXP", "Express", CarrierServiceLevel.NextDayAir, 1, 1, true));
        await masterSvc.CreateRateAgreementAsync(new CreateCarrierRateAgreementRequest(
            "NP-OPER", "AGR-OPER", "Contract", 100m, "NPR", "KG", CarrierServiceLevel: CarrierServiceLevel.NextDayAir,
            CarrierMasterId: carrier.Id, CarrierServiceId: svc.Id, FacilityId: fac.Id, ClientId: client.Id));

        var order = new OutboundOrder
        {
            Id = Guid.NewGuid(),
            ClientId = client.Id,
            FacilityId = fac.Id,
            OrderNumber = "ORD-OP-1",
            Status = OutboundOrderStatus.InProgress,
            ShippingAddress = new ShippingAddress
            {
                RecipientName = "Test",
                AddressLine1 = "Durbar Marg",
                City = "Kathmandu",
                StateOrProvince = "Bagmati",
                PostalCode = "44600",
                CountryCode = "NP"
            }
        };
        var pkg = new Package
        {
            Id = Guid.NewGuid(),
            ClientId = client.Id,
            FacilityId = fac.Id,
            OutboundOrderId = order.Id,
            OutboundOrder = order,
            PackageNumber = "PKG-OP-1",
            Status = PackageStatus.Packed,
            GrossWeightKg = 3m,
            LengthCm = 20m,
            WidthCm = 20m,
            HeightCm = 10m
        };
        db.OutboundOrders.Add(order);
        db.Packages.Add(pkg);
        await db.SaveChangesAsync();

        // 1. Operational quote & label generation use persisted NPR agreement (3kg * 100 = 300 NPR)
        var labelRes = await labelSvc.GenerateLabelAsync(new GenerateShippingLabelRequest
        {
            PackageId = pkg.Id,
            CarrierCode = "NP-OPER",
            ServiceLevel = CarrierServiceLevel.NextDayAir,
            LabelFormat = "ZPL"
        });
        Assert.True(labelRes.IsSuccess);
        Assert.Equal(300m, labelRes.RateCharged);

        // 2. Suspending carrier blocks further operational GetRatesAsync & CreateShipmentAsync (no hardcoded fallback)
        await masterSvc.SuspendCarrierAsync(carrier.Id, "Suspended for audit");
        await Assert.ThrowsAsync<InvalidDomainStateException>(() => carrierSvc.GetRatesAsync(new CarrierRateRequest
        {
            ClientId = client.Id,
            FacilityId = fac.Id,
            PreferredCarrierCode = "NP-OPER",
            PreferredServiceLevel = CarrierServiceLevel.NextDayAir,
            OriginAddress = new CarrierAddress { CountryCode = "NP" },
            DestinationAddress = new CarrierAddress { CountryCode = "NP", PostalCode = "44600" },
            Parcel = new CarrierParcel { PackageNumber = "PKG-2", WeightKg = 2m }
        }));

        await Assert.ThrowsAsync<InvalidDomainStateException>(() => carrierSvc.CreateShipmentAsync(new CarrierShipmentRequest
        {
            ClientId = client.Id,
            FacilityId = fac.Id,
            PackageNumber = "PKG-2",
            CarrierCode = "NP-OPER",
            ServiceLevel = CarrierServiceLevel.NextDayAir,
            OriginAddress = new CarrierAddress { CountryCode = "NP" },
            DestinationAddress = new CarrierAddress { CountryCode = "NP", StateOrProvince = "Bagmati", PostalCode = "44600" },
            Parcel = new CarrierParcel { PackageNumber = "PKG-2", WeightKg = 2m }
        }));

        // 3. Historical label & tracking remain intact for already-generated shipment
        var persistedLabel = await db.ShippingLabels.AsNoTracking().FirstAsync(l => l.PackageId == pkg.Id);
        Assert.Equal("NP-OPER", persistedLabel.CarrierCode);
        var trackRes = await carrierSvc.TrackShipmentAsync(persistedLabel.TrackingNumber, persistedLabel.CarrierCode);
        Assert.True(trackRes.IsSuccess);
    }

    [Fact]
    public async Task F01_F03_HttpIsolation_EnforcesActiveAccessZoneParentOwnershipAndIndirectAgreementReferences()
    {
        var dbName = $"mdm41-f01f03-{Guid.NewGuid():N}";
        var facAId = Guid.NewGuid();
        var clientAId = Guid.NewGuid();
        var clientSuspendedAccessId = Guid.NewGuid();
        var clientRevokedId = Guid.NewGuid();
        var clientDeletedId = Guid.NewGuid();
        var superAdminId = Guid.NewGuid();
        var staffAId = Guid.NewGuid();
        var clientAUserId = Guid.NewGuid();

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseDefaultServiceProvider(o => { o.ValidateScopes = false; o.ValidateOnBuild = false; });
        builder.WebHost.UseTestServer();

        builder.Services.AddHttpContextAccessor();
        builder.Services.AddMemoryCache();
        builder.Services.AddScoped<ITenantProvider, TenantProvider>();
        builder.Services.AddScoped<ICurrentUserContext, CurrentUserContext>();
        builder.Services.AddSingleton<IDateTimeProvider, TestClock>();
        builder.Services.AddSingleton<ICacheService, NoopCache>();
        builder.Services.AddScoped<AuditableEntityInterceptor>();
        builder.Services.AddDbContext<ApplicationDbContext>(o =>
            o.UseInMemoryDatabase(dbName).ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
        builder.Services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<ApplicationDbContext>());
        builder.Services.AddApplicationServices();
        builder.Services.AddScoped<CarrierMasterAuthorization>();
        builder.Services.AddScoped<ICarrierMasterService, CarrierMasterService>();
        builder.Services.AddScoped<ICarrierAdapterFactory, CarrierAdapterFactory>();
        builder.Services.AddScoped<IShippingCarrierService, SimulatedCarrierService>();

        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(opt =>
            {
                opt.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = JwtIssuer,
                    ValidateAudience = false,
                    ValidateLifetime = true,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtSecret)),
                    ClockSkew = TimeSpan.FromMinutes(1)
                };
            });

        builder.Services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
        builder.Services.AddScoped<IAuthorizationHandler, PermissionAuthorizationHandler>();
        builder.Services.AddAuthorization();
        builder.Services.AddControllers().AddApplicationPart(typeof(CarriersController).Assembly);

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
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                await ReferenceCatalogSeeder.SeedAsync(db);
                db.Facilities.Add(new Facility
                {
                    Id = facAId,
                    FacilityCode = "FAC-A",
                    Name = "Facility A",
                    CountryCode = "US",
                    Timezone = "America/Chicago",
                    IsActive = true
                });
                db.Clients.AddRange(
                    new Client { Id = clientAId, AccountCode = "CLI-A", CompanyName = "Client A", Currency = "USD", Status = ClientStatus.Active },
                    new Client { Id = clientSuspendedAccessId, AccountCode = "CLI-SUSP", CompanyName = "Client Susp", Currency = "USD", Status = ClientStatus.Active },
                    new Client { Id = clientRevokedId, AccountCode = "CLI-REV", CompanyName = "Client Rev", Currency = "USD", Status = ClientStatus.Active },
                    new Client { Id = clientDeletedId, AccountCode = "CLI-DEL", CompanyName = "Client Del", Currency = "USD", Status = ClientStatus.Active, IsDeleted = true, DeletedAt = DateTime.UtcNow });

                db.ClientFacilityAccesses.AddRange(
                    new ClientFacilityAccess { ClientId = clientAId, FacilityId = facAId, Status = FacilityAccessStatus.Active },
                    // Inactive/Pending WITHOUT RevokedAtUtc
                    new ClientFacilityAccess { ClientId = clientSuspendedAccessId, FacilityId = facAId, Status = FacilityAccessStatus.Pending, RevokedAtUtc = null },
                    // Active Status WITH RevokedAtUtc
                    new ClientFacilityAccess { ClientId = clientRevokedId, FacilityId = facAId, Status = FacilityAccessStatus.Active, RevokedAtUtc = DateTime.UtcNow.AddDays(-1) },
                    // Active access to soft-deleted Client
                    new ClientFacilityAccess { ClientId = clientDeletedId, FacilityId = facAId, Status = FacilityAccessStatus.Active });

                var rSuper = new Role { RoleName = SystemRoles.SuperAdmin };
                var rStaff = new Role { RoleName = "FacilityDispatchBilling" };
                var rClient = new Role { RoleName = "ClientViewer" };
                db.Roles.AddRange(rSuper, rStaff, rClient);

                db.Users.AddRange(
                    new User { Id = superAdminId, Email = "super@test.local", PasswordHash = "x", FirstName = "Super", LastName = "Admin", UserType = UserType.Staff, Status = UserStatus.Active },
                    new User { Id = staffAId, Email = "staffa@test.local", PasswordHash = "x", FirstName = "Staff", LastName = "A", UserType = UserType.Staff, AssignedFacilityId = facAId, Status = UserStatus.Active },
                    new User { Id = clientAUserId, Email = "clienta@test.local", PasswordHash = "x", FirstName = "Client", LastName = "A", UserType = UserType.Client, ClientId = clientAId, Status = UserStatus.Active });

                await db.SaveChangesAsync();

                foreach (var perm in new[] { Permissions.Dispatch.View, Permissions.Dispatch.ManageRuns, Permissions.Billing.View, Permissions.Billing.ManageRates })
                {
                    db.RolePermissions.Add(new RolePermission { RoleId = rStaff.Id, PermissionKey = perm });
                }
                db.RolePermissions.Add(new RolePermission { RoleId = rClient.Id, PermissionKey = Permissions.Billing.View });

                db.UserRoles.AddRange(
                    new UserRole { UserId = superAdminId, RoleId = rSuper.Id },
                    new UserRole { UserId = staffAId, RoleId = rStaff.Id },
                    new UserRole { UserId = clientAUserId, RoleId = rClient.Id });

                await db.SaveChangesAsync();
            }

            var client = app.GetTestClient();
            var superToken = IssueJwt(superAdminId, UserType.Staff, null, null, [SystemRoles.SuperAdmin], []);
            var staffAToken = IssueJwt(staffAId, UserType.Staff, null, facAId, ["FacilityDispatchBilling"],
                [Permissions.Dispatch.View, Permissions.Dispatch.ManageRuns, Permissions.Billing.View, Permissions.Billing.ManageRates]);
            var clientAToken = IssueJwt(clientAUserId, UserType.Client, clientAId, null, ["ClientViewer"], [Permissions.Billing.View]);

            // SuperAdmin seeds:
            // 1. Global carrier + service + shared global zone
            // 2. Same-facility (facA) carrier for clientSuspendedAccessId + zone + service + agreement
            // 3. Same-facility (facA) carrier for clientAId
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", superToken);

            var glbCar = await (await client.PostAsJsonAsync("/api/v1/carriers", new CreateCarrierMasterRequest(
                "GLB-F", "Global", CarrierMode.Parcel, CarrierIntegrationMode.Simulated, "USD"))).Content.ReadFromJsonAsync<CarrierMasterDto>();
            var glbSvc = await (await client.PostAsJsonAsync($"/api/v1/carriers/{glbCar!.Id}/services", new UpsertCarrierServiceRequest(
                "GLB-S", "Global Svc", CarrierServiceLevel.StandardGround, 2, 4, false))).Content.ReadFromJsonAsync<CarrierServiceDto>();

            var glbZone = await (await client.PostAsJsonAsync("/api/v1/shipping-zones", new CreateShippingZoneRequest(
                "ZN-GLB-SHARED", "Shared Global Zone", "US", ShippingZoneType.Domestic))).Content.ReadFromJsonAsync<ShippingZoneDto>();
            await client.PostAsJsonAsync($"/api/v1/shipping-zones/{glbZone!.Id}/rules", new CreateShippingZoneRuleRequest("US", PostalCodePrefix: "606", Priority: 1));

            var suspCar = await (await client.PostAsJsonAsync("/api/v1/carriers", new CreateCarrierMasterRequest(
                "SUSP-CAR", "Suspended Client Carrier", CarrierMode.Parcel, CarrierIntegrationMode.Simulated, "USD", FacilityId: facAId, ClientId: clientSuspendedAccessId))).Content.ReadFromJsonAsync<CarrierMasterDto>();
            var suspSvc = await (await client.PostAsJsonAsync($"/api/v1/carriers/{suspCar!.Id}/services", new UpsertCarrierServiceRequest(
                "SUSP-S", "Susp Svc", CarrierServiceLevel.NextDayAir, 1, 1, true))).Content.ReadFromJsonAsync<CarrierServiceDto>();
            var suspZone = await (await client.PostAsJsonAsync("/api/v1/shipping-zones", new CreateShippingZoneRequest(
                "ZN-SUSP-FACA", "Susp Client Zone at FacA", "US", ShippingZoneType.Metro, CarrierMasterId: suspCar.Id, OriginFacilityId: facAId))).Content.ReadFromJsonAsync<ShippingZoneDto>();
            await client.PostAsJsonAsync($"/api/v1/shipping-zones/{suspZone!.Id}/rules", new CreateShippingZoneRuleRequest("US", PostalCodePrefix: "606", Priority: 1));

            var suspAgreeResp = await client.PostAsJsonAsync("/api/v1/carrier-rate-agreements", new CreateCarrierRateAgreementRequest(
                "SUSP-CAR", "AGR-SUSP-INDIRECT", "Indirectly Bound Agreement", 22m,
                CarrierMasterId: null, CarrierServiceId: suspSvc!.Id, ShippingZoneId: suspZone.Id, FacilityId: facAId, ClientId: clientSuspendedAccessId));
            Assert.Equal(HttpStatusCode.Created, suspAgreeResp.StatusCode);
            var suspAgree = await suspAgreeResp.Content.ReadFromJsonAsync<CarrierRateAgreementDto>();

            var facACar = await (await client.PostAsJsonAsync("/api/v1/carriers", new CreateCarrierMasterRequest(
                "FACA-OK", "FacA ClientA Carrier", CarrierMode.Parcel, CarrierIntegrationMode.Simulated, "USD", FacilityId: facAId, ClientId: clientAId))).Content.ReadFromJsonAsync<CarrierMasterDto>();

            // F01: StaffA cannot read/write for suspended (no RevokedAtUtc), revoked, or deleted client
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", staffAToken);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/v1/carriers?clientId={clientSuspendedAccessId}")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/v1/carriers?clientId={clientRevokedId}")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/v1/carriers?clientId={clientDeletedId}")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/v1/carriers", new CreateCarrierMasterRequest(
                "TRY-SUSP", "Try", CarrierMode.Parcel, CarrierIntegrationMode.Simulated, "USD", FacilityId: facAId, ClientId: clientSuspendedAccessId))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/v1/carriers", new CreateCarrierMasterRequest(
                "TRY-REV", "Try", CarrierMode.Parcel, CarrierIntegrationMode.Simulated, "USD", FacilityId: facAId, ClientId: clientRevokedId))).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/v1/carriers/{glbCar.Id}")).StatusCode);

            // F02: Same-facility, different/inaccessible-client ShippingZone isolation (without CarrierMasterId query filter!)
            var staffZones = await (await client.GetAsync("/api/v1/shipping-zones")).Content.ReadFromJsonAsync<List<ShippingZoneDto>>();
            Assert.Contains(staffZones!, z => z.Id == glbZone.Id);
            Assert.DoesNotContain(staffZones!, z => z.Id == suspZone.Id);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/v1/shipping-zones/{suspZone.Id}")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/v1/shipping-zones/resolve?destinationCountryCode=US&postalCode=60601&carrierMasterId={suspCar.Id}")).StatusCode);
            var resolvedShared = await client.GetAsync("/api/v1/shipping-zones/resolve?destinationCountryCode=US&postalCode=60601");
            Assert.Equal(HttpStatusCode.OK, resolvedShared.StatusCode);
            Assert.Equal(glbZone.Id, (await resolvedShared.Content.ReadFromJsonAsync<ResolvedShippingZoneResult>())!.ZoneId);

            // ClientA same-facility zone isolation
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", clientAToken);
            var clientZones = await (await client.GetAsync("/api/v1/shipping-zones")).Content.ReadFromJsonAsync<List<ShippingZoneDto>>();
            Assert.Contains(clientZones!, z => z.Id == glbZone.Id);
            Assert.DoesNotContain(clientZones!, z => z.Id == suspZone.Id);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/v1/shipping-zones/{suspZone.Id}")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/v1/shipping-zones/resolve?destinationCountryCode=US&postalCode=60601&carrierMasterId={suspCar.Id}")).StatusCode);

            // F03: Indirect agreement reference isolation (omitted CarrierMasterId cannot bypass parent authorization)
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", staffAToken);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/v1/carrier-rate-agreements", new CreateCarrierRateAgreementRequest(
                "GLB-F", "AGR-BYPASS-SVC", "Bypass Global Svc", 10m,
                CarrierMasterId: null, CarrierServiceId: glbSvc!.Id, FacilityId: facAId, ClientId: clientAId))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/v1/carrier-rate-agreements", new CreateCarrierRateAgreementRequest(
                "SUSP-CAR", "AGR-BYPASS-ZN", "Bypass Susp Zone", 10m,
                CarrierMasterId: null, ShippingZoneId: suspZone.Id, FacilityId: facAId, ClientId: clientAId))).StatusCode);

            // Contradictory CarrierMasterId vs CarrierServiceId -> 400 BadRequest
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", superToken);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/v1/carrier-rate-agreements", new CreateCarrierRateAgreementRequest(
                "FACA-OK", "AGR-CONTRADICT", "Contradict", 10m,
                CarrierMasterId: facACar!.Id, CarrierServiceId: glbSvc.Id, FacilityId: facAId, ClientId: clientAId))).StatusCode);

            // StaffA cannot read, list, or deactivate indirectly bound agreement
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", staffAToken);
            var staffAgrees = await (await client.GetAsync("/api/v1/carrier-rate-agreements")).Content.ReadFromJsonAsync<List<CarrierRateAgreementDto>>();
            Assert.DoesNotContain(staffAgrees!, a => a.Id == suspAgree!.Id);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/v1/carrier-rate-agreements/{suspAgree!.Id}")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"/api/v1/carrier-rate-agreements/{suspAgree.Id}/deactivate", null)).StatusCode);

            // Legitimate legacy carrier-code-only agreement succeeds for StaffA at facA + clientA
            var legacyOk = await client.PostAsJsonAsync("/api/v1/carrier-rate-agreements", new CreateCarrierRateAgreementRequest(
                "LEGACY-CODE", "AGR-LEGACY-OK", "Legacy OK", 14m,
                CarrierMasterId: null, CarrierServiceId: null, ShippingZoneId: null, FacilityId: facAId, ClientId: clientAId));
            Assert.Equal(HttpStatusCode.Created, legacyOk.StatusCode);
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    [Fact]
    public async Task F03_ZoneOnlyAgreement_RejectsIncompatibleParentCarrier_EvenWhenCallerAuthorizedForBothClients()
    {
        var dbName = $"mdm41-f03-zone-compat-{Guid.NewGuid():N}";
        var facAId = Guid.NewGuid();
        var clientAId = Guid.NewGuid();
        var clientBId = Guid.NewGuid();
        var staffAId = Guid.NewGuid();

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseDefaultServiceProvider(o => { o.ValidateScopes = false; o.ValidateOnBuild = false; });
        builder.WebHost.UseTestServer();

        builder.Services.AddHttpContextAccessor();
        builder.Services.AddMemoryCache();
        builder.Services.AddScoped<ITenantProvider, TenantProvider>();
        builder.Services.AddScoped<ICurrentUserContext, CurrentUserContext>();
        builder.Services.AddSingleton<IDateTimeProvider, TestClock>();
        builder.Services.AddSingleton<ICacheService, NoopCache>();
        builder.Services.AddScoped<AuditableEntityInterceptor>();
        builder.Services.AddDbContext<ApplicationDbContext>(o =>
            o.UseInMemoryDatabase(dbName).ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
        builder.Services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<ApplicationDbContext>());
        builder.Services.AddApplicationServices();
        builder.Services.AddScoped<CarrierMasterAuthorization>();
        builder.Services.AddScoped<ICarrierMasterService, CarrierMasterService>();
        builder.Services.AddScoped<ICarrierAdapterFactory, CarrierAdapterFactory>();
        builder.Services.AddScoped<IShippingCarrierService, SimulatedCarrierService>();

        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(opt =>
            {
                opt.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = JwtIssuer,
                    ValidateAudience = false,
                    ValidateLifetime = true,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtSecret)),
                    ClockSkew = TimeSpan.FromMinutes(1)
                };
            });

        builder.Services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
        builder.Services.AddScoped<IAuthorizationHandler, PermissionAuthorizationHandler>();
        builder.Services.AddAuthorization();
        builder.Services.AddControllers().AddApplicationPart(typeof(CarriersController).Assembly);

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
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                await ReferenceCatalogSeeder.SeedAsync(db);
                db.Facilities.Add(new Facility
                {
                    Id = facAId,
                    FacilityCode = "FAC-A",
                    Name = "Facility A",
                    CountryCode = "US",
                    Timezone = "America/Chicago",
                    IsActive = true
                });
                db.Clients.AddRange(
                    new Client { Id = clientAId, AccountCode = "CLI-A", CompanyName = "Client A", Currency = "USD", Status = ClientStatus.Active },
                    new Client { Id = clientBId, AccountCode = "CLI-B", CompanyName = "Client B", Currency = "USD", Status = ClientStatus.Active });
                db.ClientFacilityAccesses.AddRange(
                    new ClientFacilityAccess { ClientId = clientAId, FacilityId = facAId, Status = FacilityAccessStatus.Active },
                    new ClientFacilityAccess { ClientId = clientBId, FacilityId = facAId, Status = FacilityAccessStatus.Active });

                var rStaff = new Role { RoleName = "FacilityDispatchBilling" };
                db.Roles.Add(rStaff);
                db.Users.Add(new User
                {
                    Id = staffAId,
                    Email = "staffa@test.local",
                    PasswordHash = "x",
                    FirstName = "Staff",
                    LastName = "A",
                    UserType = UserType.Staff,
                    AssignedFacilityId = facAId,
                    Status = UserStatus.Active
                });
                await db.SaveChangesAsync();

                foreach (var perm in new[] { Permissions.Dispatch.View, Permissions.Dispatch.ManageRuns, Permissions.Billing.View, Permissions.Billing.ManageRates })
                {
                    db.RolePermissions.Add(new RolePermission { RoleId = rStaff.Id, PermissionKey = perm });
                }
                db.UserRoles.Add(new UserRole { UserId = staffAId, RoleId = rStaff.Id });
                await db.SaveChangesAsync();
            }

            var client = app.GetTestClient();
            var staffAToken = IssueJwt(staffAId, UserType.Staff, null, facAId, ["FacilityDispatchBilling"],
                [Permissions.Dispatch.View, Permissions.Dispatch.ManageRuns, Permissions.Billing.View, Permissions.Billing.ManageRates]);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", staffAToken);

            // StaffA creates ClientA's carrier and carrier-specific zone at FacA
            var carAResp = await client.PostAsJsonAsync("/api/v1/carriers", new CreateCarrierMasterRequest(
                "CAR-A", "Carrier A", CarrierMode.Parcel, CarrierIntegrationMode.Simulated, "USD", FacilityId: facAId, ClientId: clientAId));
            Assert.Equal(HttpStatusCode.Created, carAResp.StatusCode);
            var carA = await carAResp.Content.ReadFromJsonAsync<CarrierMasterDto>();

            var znAResp = await client.PostAsJsonAsync("/api/v1/shipping-zones", new CreateShippingZoneRequest(
                "ZN-CAR-A", "Zone A", "US", ShippingZoneType.Metro, CarrierMasterId: carA!.Id, OriginFacilityId: facAId));
            Assert.Equal(HttpStatusCode.Created, znAResp.StatusCode);
            var znA = await znAResp.Content.ReadFromJsonAsync<ShippingZoneDto>();

            // Incompatible zone-only references (CarrierMasterId & CarrierServiceId omitted) must be rejected
            // even though StaffA is authorized for both ClientA and ClientB at FacA:
            // 1. Mismatched ClientId (clientBId)
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/v1/carrier-rate-agreements", new CreateCarrierRateAgreementRequest(
                "CAR-A", "AGR-BAD-CLI", "Bad Client", 10m,
                CarrierMasterId: null, CarrierServiceId: null, ShippingZoneId: znA!.Id, FacilityId: facAId, ClientId: clientBId))).StatusCode);

            // 2. Mismatched CarrierCode ("OTHER-CAR")
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/v1/carrier-rate-agreements", new CreateCarrierRateAgreementRequest(
                "OTHER-CAR", "AGR-BAD-CODE", "Bad Code", 10m,
                CarrierMasterId: null, CarrierServiceId: null, ShippingZoneId: znA.Id, FacilityId: facAId, ClientId: clientAId))).StatusCode);

            // 3. Omitted ClientId when zone's parent carrier is scoped to ClientA
            Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/v1/carrier-rate-agreements", new CreateCarrierRateAgreementRequest(
                "CAR-A", "AGR-NULL-CLI", "Null Client", 10m,
                CarrierMasterId: null, CarrierServiceId: null, ShippingZoneId: znA.Id, FacilityId: facAId, ClientId: null))).StatusCode);

            // 4. Compatible zone-only reference succeeds
            Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/api/v1/carrier-rate-agreements", new CreateCarrierRateAgreementRequest(
                "CAR-A", "AGR-ZONE-OK", "Zone OK", 10m,
                CarrierMasterId: null, CarrierServiceId: null, ShippingZoneId: znA.Id, FacilityId: facAId, ClientId: clientAId))).StatusCode);

            // 5. Legitimate legacy carrier-code-only agreement succeeds for ClientB at FacA
            Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/api/v1/carrier-rate-agreements", new CreateCarrierRateAgreementRequest(
                "LEGACY-ONLY", "AGR-LEG-B", "Legacy B", 12m,
                CarrierMasterId: null, CarrierServiceId: null, ShippingZoneId: null, FacilityId: facAId, ClientId: clientBId))).StatusCode);
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }
}
