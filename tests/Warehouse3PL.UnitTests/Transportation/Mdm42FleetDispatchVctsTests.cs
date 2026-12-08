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
using Warehouse3PL.Domain.Entities.Billing;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Inventory;
using Warehouse3PL.Application.Features.Outbound.Dispatch.Commands;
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

public class Mdm42FleetDispatchVctsTests
{
    private const string JwtIssuer = "Warehouse3PL-Mdm42-Test";
    private const string JwtSecret = "SuperSecretTestSigningKeyForMdm42FleetDispatchVctsTests_2026!";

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

    private static ApplicationDbContext CreateDb()
        => TestDbContextFactory.Create(
            new TestTenantProvider { BypassTenantFilter = true },
            new TestCurrentUserContext { UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] },
            $"mdm42-tests-{Guid.NewGuid():N}");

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
    public async Task HttpAuthorization_EnforcesFleetPolicyIsolationAndPublicTrackingLifecycle()
    {
        var dbName = $"mdm42-http-{Guid.NewGuid():N}";
        var facAId = Guid.NewGuid();
        var facBId = Guid.NewGuid();
        var clientAId = Guid.NewGuid();
        var clientBId = Guid.NewGuid();
        var superAdminId = Guid.NewGuid();
        var staffAId = Guid.NewGuid();
        var clientAUserId = Guid.NewGuid();
        var driverUserId = Guid.NewGuid();
        var pkgId = Guid.NewGuid();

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
        builder.Services.AddScoped<FleetDispatchAuthorization>();
        builder.Services.AddScoped<IFleetDispatchService, FleetDispatchService>();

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
        builder.Services.AddControllers().AddApplicationPart(typeof(FleetController).Assembly);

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
                    new Facility { Id = facAId, FacilityCode = "FAC-A", Name = "Fac A", CountryCode = "US", Timezone = "America/Chicago", IsActive = true },
                    new Facility { Id = facBId, FacilityCode = "FAC-B", Name = "Fac B", CountryCode = "US", Timezone = "America/New_York", IsActive = true });
                db.Clients.AddRange(
                    new Client { Id = clientAId, AccountCode = "CLI-A", CompanyName = "Client A", Currency = "USD", Status = ClientStatus.Active },
                    new Client { Id = clientBId, AccountCode = "CLI-B", CompanyName = "Client B", Currency = "USD", Status = ClientStatus.Active });
                db.ClientFacilityAccesses.AddRange(
                    new ClientFacilityAccess { ClientId = clientAId, FacilityId = facAId, Status = FacilityAccessStatus.Active },
                    new ClientFacilityAccess { ClientId = clientBId, FacilityId = facBId, Status = FacilityAccessStatus.Active });

                var rSuper = new Role { RoleName = SystemRoles.SuperAdmin };
                var rStaff = new Role { RoleName = "DispatchManager" };
                var rClient = new Role { RoleName = "ClientDispatchView" };
                var rDriver = new Role { RoleName = SystemRoles.Driver };
                db.Roles.AddRange(rSuper, rStaff, rClient, rDriver);

                db.Users.AddRange(
                    new User { Id = superAdminId, Email = "super@test.local", PasswordHash = "x", FirstName = "Super", LastName = "Admin", UserType = UserType.Staff, Status = UserStatus.Active },
                    new User { Id = staffAId, Email = "staffa@test.local", PasswordHash = "x", FirstName = "Staff", LastName = "A", UserType = UserType.Staff, AssignedFacilityId = facAId, Status = UserStatus.Active },
                    new User { Id = clientAUserId, Email = "clienta@test.local", PasswordHash = "x", FirstName = "Client", LastName = "A", UserType = UserType.Client, ClientId = clientAId, Status = UserStatus.Active },
                    new User { Id = driverUserId, Email = "driver@test.local", PasswordHash = "x", FirstName = "Driver", LastName = "One", UserType = UserType.Driver, AssignedFacilityId = facAId, Status = UserStatus.Active });

                var orderId = Guid.NewGuid();
                db.OutboundOrders.Add(new OutboundOrder
                {
                    Id = orderId,
                    ClientId = clientAId,
                    FacilityId = facAId,
                    OrderNumber = "ORD-PUB-1",
                    Status = OutboundOrderStatus.InProgress,
                    ShippingAddress = new ShippingAddress
                    {
                        OutboundOrderId = orderId,
                        RecipientName = "Alice Smith",
                        AddressLine1 = "100 Main St",
                        City = "Chicago",
                        StateOrProvince = "IL",
                        PostalCode = "60601",
                        CountryCode = "US"
                    }
                });
                db.Packages.Add(new Package
                {
                    Id = pkgId,
                    ClientId = clientAId,
                    FacilityId = facAId,
                    OutboundOrderId = orderId,
                    PackageNumber = "PKG-PUB-1",
                    TrackingNumber = "SIM-TRK-PUB-001",
                    CarrierCode = "SIM-FEDEX",
                    Status = PackageStatus.LabelPrinted,
                    GrossWeightKg = 2m
                });

                await db.SaveChangesAsync();

                foreach (var perm in new[] { Permissions.Dispatch.View, Permissions.Dispatch.ManageRuns })
                    db.RolePermissions.Add(new RolePermission { RoleId = rStaff.Id, PermissionKey = perm });
                db.RolePermissions.Add(new RolePermission { RoleId = rClient.Id, PermissionKey = Permissions.Dispatch.View });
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
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/fleet/drivers")).StatusCode);

            var superToken = IssueJwt(superAdminId, UserType.Staff, null, null, [SystemRoles.SuperAdmin], []);
            var staffAToken = IssueJwt(staffAId, UserType.Staff, null, facAId, ["DispatchManager"], [Permissions.Dispatch.View, Permissions.Dispatch.ManageRuns]);
            var clientAToken = IssueJwt(clientAUserId, UserType.Client, clientAId, null, ["ClientDispatchView"], [Permissions.Dispatch.View]);
            var driverToken = IssueJwt(driverUserId, UserType.Driver, null, facAId, [SystemRoles.Driver], [Permissions.Dispatch.View]);

            // 2. SuperAdmin seeds Fac-B vehicle & policy
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", superToken);
            var facBVeh = await (await client.PostAsJsonAsync("/api/v1/fleet/vehicles", new CreateVehicleFleetRequest(
                "VEH-B", "IL-B-999", VehicleType.BoxTruck, 2000m, 10000000m, 100, FacilityId: facBId))).Content.ReadFromJsonAsync<VehicleFleetDto>();

            // 3. Driver -> 403 on fleet/policy endpoints
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", driverToken);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/fleet/drivers")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/dispatch-policies")).StatusCode);

            // 4. Client -> read allowed within scope, mutations & cross-scope forbidden
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", clientAToken);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/dispatch-policies")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/v1/fleet/drivers", new CreateDriverProfileRequest(
                "DRV-CLI", "No", "LIC-1", DateTime.UtcNow.AddYears(1), FacilityId: facAId))).StatusCode);

            // 5. Facility-scoped Staff (facA)
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", staffAToken);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/v1/fleet/drivers", new CreateDriverProfileRequest(
                "DRV-GLB", "Global", "LIC-G", DateTime.UtcNow.AddYears(1), FacilityId: null))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/v1/fleet/vehicles/{facBVeh!.Id}")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/v1/dispatch-policies", new CreateDispatchPolicyRequest(
                "POL-FB", "FacB", FacilityId: facBId))).StatusCode);

            // Permitted FacA Driver + Vehicle + Policy + PublicTrackingShare
            var drvResp = await client.PostAsJsonAsync("/api/v1/fleet/drivers", new CreateDriverProfileRequest(
                "DRV-A1", "Ram Thapa", "DL-NP-100", DateTime.UtcNow.AddYears(1), "NP", NationalIdNumber: "123456789", FacilityId: facAId, ClientId: clientAId));
            Assert.Equal(HttpStatusCode.Created, drvResp.StatusCode);
            var drv = await drvResp.Content.ReadFromJsonAsync<DriverProfileDto>();
            Assert.Equal("***6789", drv!.MaskedNationalId);

            var shareResp = await client.PostAsJsonAsync($"/api/v1/outbound/dispatch/packages/{pkgId}/tracking-shares", new CreatePublicTrackingShareRequest(24, 10));
            Assert.Equal(HttpStatusCode.Created, shareResp.StatusCode);
            var share = await shareResp.Content.ReadFromJsonAsync<PublicTrackingShareDto>();
            Assert.Equal("A*** S***", share!.MaskedRecipientName);
            Assert.Equal("***01", share.MaskedPostalCode);

            // 6. Anonymous Public Tracking endpoint returns masked view, then fails after revoke
            client.DefaultRequestHeaders.Authorization = null;
            var pubResp = await client.GetAsync($"/api/v1/public-tracking/{share.PublicToken}");
            Assert.Equal(HttpStatusCode.OK, pubResp.StatusCode);
            var pubView = await pubResp.Content.ReadFromJsonAsync<PublicTrackingViewDto>();
            Assert.Equal("SIM-TRK-PUB-001", pubView!.TrackingNumber);
            Assert.Equal("A*** S***", pubView.MaskedRecipientName);

            // Revoke as StaffA, then anonymous access fails closed
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", staffAToken);
            Assert.Equal(HttpStatusCode.OK, (await client.PostAsync($"/api/v1/outbound/dispatch/tracking-shares/{share.Id}/revoke", null)).StatusCode);
            client.DefaultRequestHeaders.Authorization = null;
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/public-tracking/{share.PublicToken}")).StatusCode);

            // R01: Client cannot read another client's or unscoped drivers, and own-client driver PII is redacted
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", clientAToken);
            var clientDrivers = await (await client.GetAsync("/api/v1/fleet/drivers")).Content.ReadFromJsonAsync<List<DriverProfileDto>>();
            Assert.NotNull(clientDrivers);
            Assert.All(clientDrivers!, d =>
            {
                Assert.Equal(clientAId, d.ClientId);
                Assert.Null(d.PhoneNumber);
                Assert.Null(d.Email);
                Assert.Null(d.MaskedNationalId);
            });

            // R01/R03: Client cannot mutate shipment VCTS snapshot (POST /evaluate-vcts -> 403)
            var shpVctsId = Guid.NewGuid();
            using (var scope2 = app.Services.CreateScope())
            {
                var db2 = scope2.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                db2.Shipments.Add(new Shipment
                {
                    Id = shpVctsId,
                    ClientId = clientAId,
                    FacilityId = facAId,
                    ShipmentNumber = "SHP-AUTH-VCTS",
                    CarrierCode = "SIM-FEDEX",
                    Status = ShipmentStatus.ReadyForDispatch,
                    OriginFacilityCountryCode = "US"
                });
                await db2.SaveChangesAsync();
            }
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/v1/outbound/dispatch/shipments/{shpVctsId}/vcts-readiness")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"/api/v1/outbound/dispatch/shipments/{shpVctsId}/evaluate-vcts", null)).StatusCode);
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    [Fact]
    public async Task OperationalDispatch_EnforcesCapacityDriverPolicyAndConditionalNepalVcts()
    {
        await using var db = CreateDb();
        await ReferenceCatalogSeeder.SeedAsync(db);

        var facNp = new Facility
        {
            Id = Guid.NewGuid(),
            FacilityCode = "FAC-NP-1",
            Name = "Kathmandu Hub",
            CountryCode = "NP",
            Timezone = "Asia/Kathmandu",
            IsActive = true
        };
        var clientNp = new Client { Id = Guid.NewGuid(), AccountCode = "CLI-NP", CompanyName = "Nepal Wholesale", Currency = "NPR", Status = ClientStatus.Active };
        var dockLoc = new Location { Id = Guid.NewGuid(), FacilityId = facNp.Id, LocationCode = "STAGE-1", Barcode = "STAGE-1", LocationType = LocationType.StagingLane, IsActive = true };
        var orderId = Guid.NewGuid();
        var pkgId = Guid.NewGuid();
        var shpId = Guid.NewGuid();

        db.Facilities.Add(facNp);
        db.Clients.Add(clientNp);
        db.Locations.Add(dockLoc);
        db.OutboundOrders.Add(new OutboundOrder
        {
            Id = orderId,
            ClientId = clientNp.Id,
            FacilityId = facNp.Id,
            OrderNumber = "ORD-NP-VCTS",
            Status = OutboundOrderStatus.InProgress,
            ShippingAddress = new ShippingAddress
            {
                OutboundOrderId = orderId,
                RecipientName = "Himalayan Trader",
                AddressLine1 = "New Road",
                City = "Kathmandu",
                StateOrProvince = "Bagmati",
                PostalCode = "44600",
                CountryCode = "NP"
            }
        });
        var pkg = new Package
        {
            Id = pkgId,
            ClientId = clientNp.Id,
            FacilityId = facNp.Id,
            OutboundOrderId = orderId,
            ShipmentId = shpId,
            PackageNumber = "PKG-NP-1",
            TrackingNumber = "SIM-NP-1",
            CarrierCode = "SIM-FEDEX",
            Status = PackageStatus.Loaded,
            GrossWeightKg = 500m,
            LengthCm = 100m,
            WidthCm = 100m,
            HeightCm = 100m
        };
        var shipment = new Shipment
        {
            Id = shpId,
            ClientId = clientNp.Id,
            FacilityId = facNp.Id,
            ShipmentNumber = "SHP-NP-VCTS-1",
            CarrierCode = "SIM-FEDEX",
            CarrierServiceLevel = CarrierServiceLevel.StandardGround,
            Status = ShipmentStatus.ReadyForDispatch,
            TotalPackagesCount = 1,
            TotalWeightKg = 500m,
            TotalVolumeCm3 = 1_000_000m,
            OriginFacilityCountryCode = "NP",
            BillOfLadingNumber = "BOL-NP-1",
            StagingLocationId = dockLoc.Id
        };
        db.Packages.Add(pkg);
        db.Shipments.Add(shipment);
        db.BillsOfLading.Add(new BillOfLading
        {
            Id = Guid.NewGuid(),
            ClientId = clientNp.Id,
            FacilityId = facNp.Id,
            ShipmentId = shpId,
            BolNumber = "BOL-NP-1",
            CarrierCode = "SIM-FEDEX",
            TotalPackageCount = 1,
            TotalGrossWeightKg = 500m,
            IssuedAtUtc = DateTime.UtcNow,
            PreparedByUserId = Guid.NewGuid(),
            AuthorizedByUserId = Guid.NewGuid()
        });
        await db.SaveChangesAsync();

        var currentUser = new TestCurrentUserContext { UserType = UserType.Staff, UserId = Guid.NewGuid(), RolesList = [SystemRoles.SuperAdmin] };
        var fleetSvc = new FleetDispatchService(db, currentUser);
        var consolidator = new ShipmentConsolidationService(db, NullLogger<ShipmentConsolidationService>.Instance, null, fleetSvc);

        // 1. Create DispatchPolicy requiring DriverProfile, VehicleFleet, Capacity, and Conditional VCTS (blocking)
        var pol = await fleetSvc.CreateDispatchPolicyAsync(new CreateDispatchPolicyRequest(
            "POL-NP-VCTS", "Nepal VCTS Policy", "NP", facNp.Id, clientNp.Id,
            RequireDriverProfile: true, RequireVehicleAssignment: true, EnforceVehicleCapacity: true,
            RequireBillOfLadingBeforeDispatch: true, RequireCustodyAcknowledgment: false,
            EnableConditionalVcts: true, BlockDispatchOnMissingVctsData: true));
        await fleetSvc.ActivateDispatchPolicyAsync(pol.Id);

        // 2. Small vehicle (max 100 kg) must reject 500 kg shipment
        var smallVeh = await fleetSvc.CreateVehicleAsync(new CreateVehicleFleetRequest(
            "VEH-SMALL", "BA-1-PA-1111", VehicleType.Motorcycle, 100m, 5_000_000m, 10, FacilityId: facNp.Id));
        await fleetSvc.ActivateVehicleAsync(smallVeh.Id);
        var capEx = await Assert.ThrowsAsync<DomainException>(() => fleetSvc.AssignFleetToShipmentAsync(
            shpId, new AssignShipmentFleetRequest(null, smallVeh.Id)));
        Assert.Equal("VEHICLE_WEIGHT_CAPACITY_EXCEEDED", capEx.Code);

        // 3. Assign eligible Driver + Large Vehicle, but LegalEntity PAN is still missing -> VCTS MissingRequiredData blocks dispatch
        var drv = await fleetSvc.CreateDriverAsync(new CreateDriverProfileRequest(
            "DRV-NP-1", "Sita Gurung", "NP-DL-8899", DateTime.UtcNow.AddYears(2), "NP", FacilityId: facNp.Id, ClientId: clientNp.Id));
        await fleetSvc.ActivateDriverAsync(drv.Id);
        var largeVeh = await fleetSvc.CreateVehicleAsync(new CreateVehicleFleetRequest(
            "VEH-TRK", "BA-2-KHA-2222", VehicleType.BoxTruck, 2000m, 10_000_000m, 50, FacilityId: facNp.Id));
        await fleetSvc.ActivateVehicleAsync(largeVeh.Id);

        await fleetSvc.AssignFleetToShipmentAsync(shpId, new AssignShipmentFleetRequest(drv.Id, largeVeh.Id));

        var vctsMissing = await fleetSvc.EvaluateVctsReadinessAsync(shpId);
        Assert.Equal(VctsReadinessStatus.MissingRequiredData, vctsMissing.Status);
        Assert.True(vctsMissing.BlocksDispatch);
        Assert.False(vctsMissing.ExternalSubmissionPerformed);

        var blockEx = await Assert.ThrowsAsync<DomainException>(() => consolidator.ConfirmDispatchAsync(new ConfirmDispatchCustodyRequest
        {
            ShipmentId = shpId,
            AuthorizedUserId = currentUser.UserId!.Value,
            DriverName = "Sita Gurung",
            DriverSignature = "SIG-SITA"
        }));
        Assert.Equal("VCTS_READINESS_MISSING_DATA", blockEx.Code);

        // 4. An unrelated NP LegalEntity must NOT satisfy facNp; only linking facNp.DefaultLegalEntityId satisfies VCTS!
        var unrelatedLe = LegalEntity.Create(
            "LE-OTHER", "Unrelated NP Ltd", null, "NP", TaxIdentifierType.PAN, "609999999",
            "Patan", null, "Lalitpur", "Bagmati", "44700", true, "IRO-OTHER", "NPR");
        db.LegalEntities.Add(unrelatedLe);
        await db.SaveChangesAsync();
        var vctsStillMissing = await fleetSvc.EvaluateVctsReadinessAsync(shpId);
        Assert.Equal(VctsReadinessStatus.MissingRequiredData, vctsStillMissing.Status);

        var leNp = LegalEntity.Create(
            "LE-NP", "Nepal 3PL Pvt Ltd", null, "NP", TaxIdentifierType.PAN, "601234567",
            "Durbar Marg", null, "Kathmandu", "Bagmati", "44600", true, "IRO-VCTS-1", "NPR");
        db.LegalEntities.Add(leNp);
        facNp.DefaultLegalEntityId = leNp.Id;
        await db.SaveChangesAsync();

        var vctsReady = await fleetSvc.EvaluateVctsReadinessAsync(shpId);
        Assert.Equal(VctsReadinessStatus.ReadyPendingConnector, vctsReady.Status);
        Assert.Equal("VCTS-READY-SHP-NP-VCTS-1", vctsReady.VctsReferenceCode);
        Assert.False(vctsReady.ExternalSubmissionPerformed);

        var dispatched = await consolidator.ConfirmDispatchAsync(new ConfirmDispatchCustodyRequest
        {
            ShipmentId = shpId,
            AuthorizedUserId = currentUser.UserId!.Value,
            DriverName = "Sita Gurung",
            DriverSignature = "SIG-SITA"
        });
        Assert.Equal(ShipmentStatus.Dispatched, dispatched.Status);

        // R03: Historical Dispatched VCTS snapshot must not be silently overwritten
        await Assert.ThrowsAsync<InvalidDomainStateException>(() => fleetSvc.EvaluateVctsReadinessAsync(shpId, persistSnapshot: true));
    }

    [Fact]
    public async Task F02_UnifiedDriverIdentity_And_AuthoritativeCarrierCompatibility_EnforcedAcrossLegacyAndFleetEntryPoints()
    {
        var dbName = $"Mdm42_F02_{Guid.NewGuid():N}";
        var tenant = new TestTenantProvider { BypassTenantFilter = true };
        var staffUserId = Guid.NewGuid();
        var currentUser = new TestCurrentUserContext
        {
            UserId = staffUserId,
            UserType = UserType.Staff,
            RolesList = [SystemRoles.SuperAdmin]
        };

        await using var db = TestDbContextFactory.Create(tenant, currentUser, dbName);
        await ReferenceCatalogSeeder.SeedAsync(db);

        var fac = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-F02", Name = "F02 Hub", CountryCode = "US", Timezone = "America/Chicago", IsActive = true };
        var facB = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-F02-B", Name = "F02 Other Hub", CountryCode = "US", Timezone = "America/Chicago", IsActive = true };
        db.Facilities.AddRange(fac, facB);
        var clientA = new Client { Id = Guid.NewGuid(), AccountCode = "F02A", CompanyName = "F02 Client A", Currency = "USD", Status = ClientStatus.Active };
        var clientB = new Client { Id = Guid.NewGuid(), AccountCode = "F02B", CompanyName = "F02 Client B", Currency = "USD", Status = ClientStatus.Active };
        db.Clients.AddRange(clientA, clientB);

        var driverRole = new Role { RoleName = SystemRoles.Driver, Description = "Driver Role" };
        db.Roles.Add(driverRole);

        var drvUser1 = new User { Email = "drv1@f02.test", PasswordHash = "hash", FirstName = "D1", LastName = "Driver", UserType = UserType.Driver, Status = UserStatus.Active, AssignedFacilityId = fac.Id };
        var drvUser2 = new User { Email = "drv2@f02.test", PasswordHash = "hash", FirstName = "D2", LastName = "Driver", UserType = UserType.Driver, Status = UserStatus.Active, AssignedFacilityId = fac.Id };
        db.Users.AddRange(drvUser1, drvUser2);
        db.UserRoles.AddRange(
            new UserRole { User = drvUser1, Role = driverRole },
            new UserRole { User = drvUser2, Role = driverRole });

        // Two CarrierMasters with the SAME CarrierCode ("UPS-F02"): scoped carrierA vs global carrierGlobal
        var carrierA = CarrierMaster.Create("UPS-F02", "UPS Fac A", CarrierMode.Parcel, CarrierIntegrationMode.Simulated, "USD", "US", fac.Id, null);
        carrierA.Activate();
        var carrierGlobal = CarrierMaster.Create("UPS-F02", "UPS Global", CarrierMode.Parcel, CarrierIntegrationMode.Simulated, "USD", "US", null, null);
        carrierGlobal.Activate();
        db.CarrierMasters.AddRange(carrierA, carrierGlobal);

        var ordId = Guid.NewGuid();
        var ord = new OutboundOrder
        {
            Id = ordId,
            ClientId = clientA.Id,
            FacilityId = fac.Id,
            OrderNumber = "ORD-F02-1",
            Status = OutboundOrderStatus.InProgress,
            ShippingAddress = new ShippingAddress
            {
                OutboundOrderId = ordId,
                RecipientName = "Jane Doe",
                AddressLine1 = "100 Elm St",
                City = "Chicago",
                StateOrProvince = "IL",
                PostalCode = "60601",
                CountryCode = "US"
            }
        };
        db.OutboundOrders.Add(ord);

        var shp = new Shipment
        {
            ClientId = clientA.Id, FacilityId = fac.Id, ShipmentNumber = "SHP-F02-1",
            CarrierCode = "UPS-F02", Status = ShipmentStatus.ReadyForDispatch,
            TotalPackagesCount = 1, TotalWeightKg = 10m, TotalVolumeCm3 = 1000m,
            TrailerNumber = "TRL-F02", SealNumber = "SEAL-F02", BillOfLadingNumber = "BOL-F02"
        };
        db.Shipments.Add(shp);
        var hu = new HandlingUnit { Id = Guid.NewGuid(), ClientId = clientA.Id, FacilityId = fac.Id, LpnCode = "LPN-F02-1" };
        db.HandlingUnits.Add(hu);
        var pkg = new Package
        {
            ClientId = clientA.Id, FacilityId = fac.Id, OutboundOrderId = ord.Id, HandlingUnitId = hu.Id,
            ShipmentId = shp.Id, PackageNumber = "PKG-F02-1", TrackingNumber = "TRK-F02-1",
            CarrierCode = "UPS-F02", GrossWeightKg = 10m, LengthCm = 10m, WidthCm = 10m, HeightCm = 10m,
            Status = PackageStatus.Loaded
        };
        db.Packages.Add(pkg);
        db.BillsOfLading.Add(new BillOfLading
        {
            ClientId = clientA.Id, FacilityId = fac.Id, ShipmentId = shp.Id, BolNumber = "BOL-F02",
            CarrierCode = "UPS-F02", TrailerNumber = "TRL-F02", SealNumber = "SEAL-F02",
            IssuedAtUtc = DateTime.UtcNow, PreparedByUserId = staffUserId, AuthorizedByUserId = staffUserId,
            TotalPackageCount = 1, TotalGrossWeightKg = 10m
        });
        await db.SaveChangesAsync();

        var fleetSvc = new FleetDispatchService(db, currentUser);
        var outboundAuth = new OutboundOperationalAuthorization(db, currentUser, tenant);
        var assignCmdHandler = new AssignShipmentDriverCommandHandler(db, currentUser, outboundAuth);
        var consolidator = new ShipmentConsolidationService(db, NullLogger<ShipmentConsolidationService>.Instance, null, fleetSvc, outboundAuth, currentUser);

        // 1. Legacy AssignShipmentDriverCommand works when no DriverProfile is bound
        var legacyRes = await assignCmdHandler.Handle(new AssignShipmentDriverCommand(shp.Id, drvUser1.Id), CancellationToken.None);
        Assert.True(legacyRes.IsSuccess);
        Assert.Equal(drvUser1.Id, legacyRes.AssignedDriverUserId);
        Assert.Null(shp.DriverProfileId);

        // 2. Cross-scope carrier-code spoofing rejected (carrierGlobal has same code "UPS-F02" but is not authoritative scoped carrierA)
        var spoofVeh = await fleetSvc.CreateVehicleAsync(new CreateVehicleFleetRequest(
            "VEH-SPOOF", "IL-SPOOF-1", VehicleType.Van, 1000m, 5_000_000m, 50, FacilityId: null, CarrierMasterId: carrierGlobal.Id));
        await fleetSvc.ActivateVehicleAsync(spoofVeh.Id);
        await Assert.ThrowsAsync<Warehouse3PL.Domain.Exceptions.ValidationException>(() =>
            fleetSvc.AssignFleetToShipmentAsync(shp.Id, new AssignShipmentFleetRequest(null, spoofVeh.Id)));

        // 3. Assign fleet with valid DriverProfile1 (bound to drvUser1) & Vehicle1 (carrierA)
        var drvProf1 = await fleetSvc.CreateDriverAsync(new CreateDriverProfileRequest(
            "DRV-F02-1", "D1 Driver", "DL-F02-1", DateTime.UtcNow.AddYears(2), "US",
            UserId: drvUser1.Id, FacilityId: fac.Id, ClientId: clientA.Id, CarrierMasterId: carrierA.Id));
        await fleetSvc.ActivateDriverAsync(drvProf1.Id);
        var veh1 = await fleetSvc.CreateVehicleAsync(new CreateVehicleFleetRequest(
            "VEH-F02-1", "IL-F02-1", VehicleType.Van, 1000m, 5_000_000m, 50, FacilityId: fac.Id, CarrierMasterId: carrierA.Id));
        await fleetSvc.ActivateVehicleAsync(veh1.Id);

        await fleetSvc.AssignFleetToShipmentAsync(shp.Id, new AssignShipmentFleetRequest(drvProf1.Id, veh1.Id));
        Assert.Equal(drvProf1.Id, shp.DriverProfileId);
        Assert.Equal(drvUser1.Id, shp.AssignedDriverUserId);

        // 4. Legacy AssignShipmentDriverCommand to drvUser2 without compatible DriverProfile MUST reject (no contradiction)
        await Assert.ThrowsAsync<InvalidDomainStateException>(() =>
            assignCmdHandler.Handle(new AssignShipmentDriverCommand(shp.Id, drvUser2.Id), CancellationToken.None));
        Assert.Equal(drvProf1.Id, shp.DriverProfileId);
        Assert.Equal(drvUser1.Id, shp.AssignedDriverUserId);

        // 5. Once drvUser2 has a compatible active DriverProfile, AssignShipmentDriverCommand updates BOTH DriverProfileId and AssignedDriverUserId
        var drvProf2 = await fleetSvc.CreateDriverAsync(new CreateDriverProfileRequest(
            "DRV-F02-2", "D2 Driver", "DL-F02-2", DateTime.UtcNow.AddYears(2), "US",
            UserId: drvUser2.Id, FacilityId: fac.Id, ClientId: clientA.Id, CarrierMasterId: carrierA.Id));
        await fleetSvc.ActivateDriverAsync(drvProf2.Id);

        var switched = await assignCmdHandler.Handle(new AssignShipmentDriverCommand(shp.Id, drvUser2.Id), CancellationToken.None);
        Assert.Equal(drvUser2.Id, switched.AssignedDriverUserId);
        Assert.Equal(drvProf2.Id, shp.DriverProfileId);

        // 6. Dispatch shipment, then test driver reassignment + AcknowledgeShipmentCustodyCommand + immutable handover records
        var dispatched = await consolidator.ConfirmDispatchAsync(new ConfirmDispatchCustodyRequest
        {
            ShipmentId = shp.Id, AuthorizedUserId = staffUserId, DriverName = "D2 Driver", DriverSignature = "SIG-D2"
        });
        Assert.Equal(ShipmentStatus.Dispatched, dispatched.Status);
        Assert.Equal(ShipmentCustodyStatus.Confirmed, shp.CustodyStatus);

        var reassigned = await assignCmdHandler.Handle(
            new AssignShipmentDriverCommand(shp.Id, drvUser1.Id, Reason: "Mid-route handover"), CancellationToken.None);
        Assert.Equal(ShipmentCustodyStatus.PendingHandover, reassigned.CustodyStatus);
        Assert.Equal(drvProf1.Id, shp.DriverProfileId);

        // Suspend drvProf1 -> AcknowledgeShipmentCustodyCommand MUST reject!
        await fleetSvc.SuspendDriverAsync(drvProf1.Id, "Safety hold");
        var driver1Ctx = new TestCurrentUserContext
        {
            UserId = drvUser1.Id,
            UserType = UserType.Driver,
            PermissionsList = [Permissions.Dispatch.ExecuteDelivery]
        };
        var ackHandler = new AcknowledgeShipmentCustodyCommandHandler(db, driver1Ctx);
        await Assert.ThrowsAsync<InvalidDomainStateException>(() =>
            ackHandler.Handle(new AcknowledgeShipmentCustodyCommand(shp.Id, "SIG-D1-ACK"), CancellationToken.None));

        // Reactivate drvProf1 -> AcknowledgeShipmentCustodyCommand succeeds and preserves prior custody transfer rows!
        await fleetSvc.ActivateDriverAsync(drvProf1.Id);
        var ackRes = await ackHandler.Handle(new AcknowledgeShipmentCustodyCommand(shp.Id, "SIG-D1-ACK"), CancellationToken.None);
        Assert.Equal(ShipmentCustodyStatus.Confirmed, ackRes.CustodyStatus);
        Assert.Equal(2, await db.ShipmentCustodyTransfers.CountAsync(c => c.ShipmentId == shp.Id));

        // Revoking via AssignShipmentDriverCommand(null) clears BOTH AssignedDriverUserId and DriverProfileId and sets CustodyStatus = Revoked
        var revoked = await assignCmdHandler.Handle(new AssignShipmentDriverCommand(shp.Id, null, Reason: "End of shift"), CancellationToken.None);
        Assert.Null(revoked.AssignedDriverUserId);
        Assert.Null(shp.DriverProfileId);
        Assert.Equal(ShipmentCustodyStatus.Revoked, revoked.CustodyStatus);
        Assert.Equal(2, await db.ShipmentCustodyTransfers.CountAsync(c => c.ShipmentId == shp.Id));
    }
}
