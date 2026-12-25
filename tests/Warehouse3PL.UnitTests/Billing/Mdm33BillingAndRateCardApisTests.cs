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
using Microsoft.IdentityModel.Tokens;
using Warehouse3PL.Application;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Billing;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Reference;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Infrastructure.Authentication;
using Warehouse3PL.Infrastructure.Authorization;
using Warehouse3PL.Infrastructure.Caching;
using Warehouse3PL.Infrastructure.Persistence;
using Warehouse3PL.Infrastructure.Persistence.Interceptors;
using Warehouse3PL.Infrastructure.Services.Analytics;
using Warehouse3PL.Infrastructure.Services.Billing;
using Warehouse3PL.Infrastructure.Services.Reference;
using Warehouse3PL.WebApi.Controllers;
using Warehouse3PL.WebApi.Middleware;

namespace Warehouse3PL.UnitTests.Billing;

public class Mdm33BillingAndRateCardApisTests
{
    private const string JwtIssuer = "mdm33-test-issuer";
    private const string JwtSecret = "mdm33-super-secret-signing-key-at-least-32-chars!";

    private sealed class TestClock : IDateTimeProvider
    {
        public DateTime UtcNow { get; set; } = new(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc);
    }

    private sealed class NoopCache : ICacheService
    {
        public Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default) => Task.FromResult<T?>(default);
        public Task SetAsync<T>(string key, T value, TimeSpan? expiration = null, TimeSpan? localExpiration = null, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RemoveAsync(string key, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RemoveByPrefixAsync(string prefix, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RemoveLocalByPrefixAsync(string prefix, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class TestFixture
    {
        public required WebApplication App { get; init; }
        public required HttpClient Http { get; init; }
        public Guid ClientAId { get; init; }
        public Guid ClientBId { get; init; }
        public Guid FacAId { get; init; }
        public Guid FacBId { get; init; }
        public Guid LegalEntityId { get; init; }
        public Guid TaxJurId { get; init; }
        public Guid TaxRuleId { get; init; }
        public Guid SuperAdminId { get; init; }
        public Guid ViewOnlyStaffId { get; init; }
        public Guid RateAdminStaffId { get; init; }
        public Guid BillingExecStaffId { get; init; }
        public Guid UnassignedClientStaffId { get; init; }
        public Guid ClientAUserId { get; init; }
        public Guid DriverUserId { get; init; }
        public Guid SnapshotId { get; init; }
    }

    private static async Task<TestFixture> BuildHttpFixtureAsync(bool seedTaxConfig = true)
    {
        var dbName = $"mdm33-{Guid.NewGuid():N}";
        var clientAId = Guid.NewGuid();
        var clientBId = Guid.NewGuid();
        var facAId = Guid.NewGuid();
        var facBId = Guid.NewGuid();
        var leId = Guid.NewGuid();
        var jurId = Guid.NewGuid();
        var ruleId = Guid.NewGuid();
        var superAdminId = Guid.NewGuid();
        var viewStaffId = Guid.NewGuid();
        var rateStaffId = Guid.NewGuid();
        var execStaffId = Guid.NewGuid();
        var noAccessStaffId = Guid.NewGuid();
        var clientAUserId = Guid.NewGuid();
        var driverUserId = Guid.NewGuid();
        var snapshotId = Guid.NewGuid();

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
        builder.Services.AddScoped<IConfigurationConsistencyService, ConfigurationConsistencyService>();
        builder.Services.AddDbContext<ApplicationDbContext>(o =>
            o.UseInMemoryDatabase(dbName).ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning)));
        builder.Services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<ApplicationDbContext>());
        builder.Services.AddApplicationServices();

        builder.Services.AddScoped<IRateCardService, RateCardService>();
        builder.Services.AddScoped<IBillableActivityService, BillableActivityService>();
        builder.Services.AddScoped<IRatingEngineService, RatingEngineService>();
        builder.Services.AddScoped<IStorageBillingService, StorageBillingService>();
        builder.Services.AddScoped<IBillingRunService, BillingRunService>();
        builder.Services.AddScoped<IInvoiceService, InvoiceService>();
        builder.Services.AddScoped<IFinancialConfigurationResolver, FinancialConfigurationResolver>();
        builder.Services.AddScoped<IFxRateProvider, FxRateProvider>();
        builder.Services.AddScoped<IFxConversionService, FxConversionService>();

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
                    ClockSkew = TimeSpan.FromMinutes(1),
                };
            });

        builder.Services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
        builder.Services.AddScoped<IAuthorizationHandler, PermissionAuthorizationHandler>();
        builder.Services.AddAuthorization();
        builder.Services.AddControllers().AddApplicationPart(typeof(RateCardsController).Assembly);

        var app = builder.Build();
        app.UseMiddleware<ExceptionHandlingMiddleware>();
        app.UseAuthentication();
        app.UseAuthenticatedTenantResolution();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();

        var t1 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.CountryProfiles.Add(CountryProfile.Create("US", "USA", "840", "United States", "USD", "America/New_York", AddressSchemaType.UsStateZip, @"^\d{5}$", null, PrimaryCalendarSystem.Gregorian, FiscalCalendarSystem.Gregorian, 1));
            db.Currencies.Add(new CurrencyMaster { CurrencyCode = "USD", NumericCode = "840", Name = "US Dollar", Symbol = "$", MinorUnits = 2, IsActive = true });
            db.LegalEntities.Add(LegalEntity.Create("LE-US-33", "Nexus 3PL LLC", null, "US", TaxIdentifierType.EIN, "12-3456789", "100 Main St", null, "Chicago", "IL", "60601", false, null, "USD", leId));
            db.Facilities.AddRange(
                new Facility { Id = facAId, FacilityCode = "FAC-A", Name = "Chicago", CountryCode = "US", Timezone = "America/Chicago", DefaultLegalEntityId = leId, DefaultCurrencyCode = "USD", IsActive = true },
                new Facility { Id = facBId, FacilityCode = "FAC-B", Name = "Dallas", CountryCode = "US", Timezone = "America/Chicago", DefaultLegalEntityId = leId, DefaultCurrencyCode = "USD", IsActive = true });
            db.Clients.AddRange(
                new Client { Id = clientAId, AccountCode = "CLI-A", NormalizedAccountCode = "CLI-A", CompanyName = "Client Alpha", Currency = "USD", Status = ClientStatus.Active, BillingAddressLine1 = "1 Alpha Way", BillingCity = "Chicago", BillingCountryCode = "US" },
                new Client { Id = clientBId, AccountCode = "CLI-B", NormalizedAccountCode = "CLI-B", CompanyName = "Client Beta", Currency = "USD", Status = ClientStatus.Active, BillingAddressLine1 = "2 Beta Way", BillingCity = "Dallas", BillingCountryCode = "US" });
            db.ClientFacilityAccesses.Add(new ClientFacilityAccess { ClientId = clientAId, FacilityId = facAId, Status = FacilityAccessStatus.Active });

            if (seedTaxConfig)
            {
                var jur = TaxJurisdiction.Create("US-IL", "Illinois", "US", null, TaxJurisdictionLevel.StateOrProvince, "IDOR", "USD");
                jur.Id = jurId;
                db.TaxJurisdictions.Add(jur);
                var rule = TaxRateRule.Create(jurId, leId, "US-STD", "Standard Tax", TaxType.SalesTax, TaxExemptionStatus.Taxable, TaxCalculationBasis.NetAmount, 8.25m, null, t1, null, "IL-STAT");
                rule.Id = ruleId;
                db.TaxRateRules.Add(rule);
                db.ClientTaxProfiles.AddRange(
                    ClientTaxProfile.Create(clientAId, jurId, "US", TaxIdentifierType.EIN, "98-1111111", TaxExemptionStatus.Taxable, null, null, t1, null, true),
                    ClientTaxProfile.Create(clientBId, jurId, "US", TaxIdentifierType.EIN, "98-2222222", TaxExemptionStatus.Taxable, null, null, t1, null, true));
            }

            var snap = DailyInventorySnapshot.Create(clientAId, facAId, new DateOnly(2026, 6, 10), new DateTime(2026, 6, 10, 23, 59, 59, DateTimeKind.Utc));
            snap.Id = snapshotId;
            snap.AddRecord(new DailyInventorySnapshotRecord
            {
                ClientId = clientAId,
                DailyInventorySnapshotId = snapshotId,
                FacilityId = facAId,
                LocationId = Guid.NewGuid(),
                LocationCode = "A-01",
                ItemId = Guid.NewGuid(),
                Sku = "SKU-1",
                Quantity = 100m,
                PalletCount = 10m,
                CartonCount = 5m,
                Cbm = 12.5m,
                IsBillable = true
            });
            snap.FinalizeSnapshot(superAdminId);
            db.DailyInventorySnapshots.Add(snap);

            var rSuper = new Role { RoleName = SystemRoles.SuperAdmin };
            var rView = new Role { RoleName = "BillingViewer" };
            var rRates = new Role { RoleName = "RateManager" };
            var rExec = new Role { RoleName = "BillingExecutor" };
            var rClient = new Role { RoleName = "ClientBillingViewer" };
            db.Roles.AddRange(rSuper, rView, rRates, rExec, rClient);

            db.Users.AddRange(
                new User { Id = superAdminId, Email = "super@3pl.test", FirstName = "Super", LastName = "Admin", UserType = UserType.Staff, Status = UserStatus.Active },
                new User { Id = viewStaffId, Email = "view@3pl.test", FirstName = "View", LastName = "Staff", UserType = UserType.Staff, Status = UserStatus.Active, AssignedFacilityId = facAId },
                new User { Id = rateStaffId, Email = "rates@3pl.test", FirstName = "Rate", LastName = "Staff", UserType = UserType.Staff, Status = UserStatus.Active, AssignedFacilityId = facAId },
                new User { Id = execStaffId, Email = "exec@3pl.test", FirstName = "Exec", LastName = "Staff", UserType = UserType.Staff, Status = UserStatus.Active, AssignedFacilityId = facAId },
                new User { Id = noAccessStaffId, Email = "noacc@3pl.test", FirstName = "NoAcc", LastName = "Staff", UserType = UserType.Staff, Status = UserStatus.Active, AssignedFacilityId = facBId },
                new User { Id = clientAUserId, Email = "clienta@3pl.test", FirstName = "Client", LastName = "Alpha", UserType = UserType.Client, Status = UserStatus.Active, ClientId = clientAId },
                new User { Id = driverUserId, Email = "driver@3pl.test", FirstName = "Driver", LastName = "User", UserType = UserType.Driver, Status = UserStatus.Active });

            await db.SaveChangesAsync();

            db.UserRoles.AddRange(
                new UserRole { UserId = superAdminId, RoleId = rSuper.Id },
                new UserRole { UserId = viewStaffId, RoleId = rView.Id },
                new UserRole { UserId = rateStaffId, RoleId = rRates.Id },
                new UserRole { UserId = execStaffId, RoleId = rExec.Id },
                new UserRole { UserId = noAccessStaffId, RoleId = rRates.Id },
                new UserRole { UserId = noAccessStaffId, RoleId = rExec.Id },
                new UserRole { UserId = clientAUserId, RoleId = rClient.Id });

            db.RolePermissions.AddRange(
                new RolePermission { RoleId = rView.Id, PermissionKey = Permissions.Billing.View, AccessLevel = AccessLevel.Read },
                new RolePermission { RoleId = rRates.Id, PermissionKey = Permissions.Billing.View, AccessLevel = AccessLevel.Read },
                new RolePermission { RoleId = rRates.Id, PermissionKey = Permissions.Billing.ManageRates, AccessLevel = AccessLevel.Admin },
                new RolePermission { RoleId = rExec.Id, PermissionKey = Permissions.Billing.View, AccessLevel = AccessLevel.Read },
                new RolePermission { RoleId = rExec.Id, PermissionKey = Permissions.Billing.GenerateInvoices, AccessLevel = AccessLevel.Admin },
                new RolePermission { RoleId = rClient.Id, PermissionKey = Permissions.Billing.View, AccessLevel = AccessLevel.Read });

            await db.SaveChangesAsync();
        }

        return new TestFixture
        {
            App = app,
            Http = app.GetTestClient(),
            ClientAId = clientAId,
            ClientBId = clientBId,
            FacAId = facAId,
            FacBId = facBId,
            LegalEntityId = leId,
            TaxJurId = jurId,
            TaxRuleId = ruleId,
            SuperAdminId = superAdminId,
            ViewOnlyStaffId = viewStaffId,
            RateAdminStaffId = rateStaffId,
            BillingExecStaffId = execStaffId,
            UnassignedClientStaffId = noAccessStaffId,
            ClientAUserId = clientAUserId,
            DriverUserId = driverUserId,
            SnapshotId = snapshotId
        };
    }

    private static string MintJwt(Guid userId, UserType userType, Guid? clientId = null, Guid? facilityId = null, string[]? roles = null, string[]? permissions = null)
    {
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, userId.ToString()),
            new("user_type", userType.ToString())
        };
        if (clientId.HasValue) claims.Add(new Claim("client_id", clientId.Value.ToString()));
        if (facilityId.HasValue) claims.Add(new Claim("facility_id", facilityId.Value.ToString()));
        foreach (var r in roles ?? Array.Empty<string>()) claims.Add(new Claim(ClaimTypes.Role, r));
        foreach (var p in permissions ?? Array.Empty<string>()) claims.Add(new Claim("permission", p));

        var creds = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtSecret)), SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(JwtIssuer, null, claims, expires: DateTime.UtcNow.AddHours(1), signingCredentials: creds);
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private static HttpRequestMessage Authed(HttpMethod method, string url, string jwt, object? body = null, Guid? xTenantId = null, Guid? xFacilityId = null)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
        if (xTenantId.HasValue) req.Headers.Add("X-Tenant-Id", xTenantId.Value.ToString());
        if (xFacilityId.HasValue) req.Headers.Add("X-Facility-Id", xFacilityId.Value.ToString());
        if (body != null) req.Content = JsonContent.Create(body);
        return req;
    }

    [Fact]
    public async Task Authorization_Matrix_Enforces_Permissions_ClientSelfScoping_FacilityAccess_And_HeaderIntegrity()
    {
        var fix = await BuildHttpFixtureAsync();
        await using var _ = fix.App;

        // 1. Unauthenticated -> 401
        var unauth = await fix.Http.GetAsync("/api/v1/rate-cards");
        Assert.Equal(HttpStatusCode.Unauthorized, unauth.StatusCode);

        // 2. Driver -> 403
        var driverJwt = MintJwt(fix.DriverUserId, UserType.Driver, permissions: [Permissions.Billing.View]);
        var drvResp = await fix.Http.SendAsync(Authed(HttpMethod.Get, "/api/v1/rate-cards", driverJwt));
        Assert.Equal(HttpStatusCode.Forbidden, drvResp.StatusCode);

        // 3. ViewOnly Staff: can read, cannot ManageRates or ExecuteBilling
        var viewJwt = MintJwt(fix.ViewOnlyStaffId, UserType.Staff, facilityId: fix.FacAId, permissions: [Permissions.Billing.View]);
        Assert.Equal(HttpStatusCode.OK, (await fix.Http.SendAsync(Authed(HttpMethod.Get, $"/api/v1/rate-cards?clientId={fix.ClientAId}", viewJwt))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/rate-cards", viewJwt, new { clientId = fix.ClientAId, rateCardCode = "RC-V", name = "V", currency = "USD" }))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/periods", viewJwt, new { clientId = fix.ClientAId, periodCode = "P1", name = "P1", startDateUtc = DateTime.UtcNow, endDateUtc = DateTime.UtcNow.AddDays(30) }))).StatusCode);

        // 4. RateAdmin Staff: can create facility-scoped RateCard for ClientA in FacA, cannot create client-wide RateCard (null DefaultFacilityId), cannot ExecuteBilling, cannot mutate ClientB
        var rateJwt = MintJwt(fix.RateAdminStaffId, UserType.Staff, facilityId: fix.FacAId, permissions: [Permissions.Billing.View, Permissions.Billing.ManageRates]);
        var rcClientWide = await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/rate-cards", rateJwt, new { clientId = fix.ClientAId, rateCardCode = "RC-CW-NO", name = "CW", currency = "USD" }));
        Assert.Equal(HttpStatusCode.Forbidden, rcClientWide.StatusCode);
        var rcOk = await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/rate-cards", rateJwt, new { clientId = fix.ClientAId, rateCardCode = "RC-ALPHA", name = "Alpha", currency = "USD", defaultFacilityId = fix.FacAId }));
        Assert.Equal(HttpStatusCode.Created, rcOk.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/rate-cards", rateJwt, new { clientId = fix.ClientBId, rateCardCode = "RC-BETA", name = "Beta", currency = "USD" }))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/periods", rateJwt, new { clientId = fix.ClientAId, periodCode = "P1", name = "P1", startDateUtc = DateTime.UtcNow, endDateUtc = DateTime.UtcNow.AddDays(30) }))).StatusCode);

        // 5. Conflicting X-Tenant-Id / X-Facility-Id -> 400
        Assert.Equal(HttpStatusCode.BadRequest, (await fix.Http.SendAsync(Authed(HttpMethod.Get, $"/api/v1/rate-cards?clientId={fix.ClientAId}", rateJwt, xTenantId: fix.ClientBId))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await fix.Http.SendAsync(Authed(HttpMethod.Get, $"/api/v1/rate-cards?clientId={fix.ClientAId}", rateJwt, xFacilityId: fix.FacBId))).StatusCode);

        // 6. Staff at FacB (no ClientFacilityAccess for ClientA) -> 403
        var noAccJwt = MintJwt(fix.UnassignedClientStaffId, UserType.Staff, facilityId: fix.FacBId, permissions: [Permissions.Billing.View, Permissions.Billing.ManageRates, Permissions.Billing.GenerateInvoices]);
        Assert.Equal(HttpStatusCode.Forbidden, (await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/rate-cards", noAccJwt, new { clientId = fix.ClientAId, rateCardCode = "RC-X", name = "X", currency = "USD" }))).StatusCode);

        // 7. Client user: can read own, rejected on cross-client and all mutations
        var clientJwt = MintJwt(fix.ClientAUserId, UserType.Client, clientId: fix.ClientAId, permissions: [Permissions.Billing.View]);
        var cOwn = await fix.Http.SendAsync(Authed(HttpMethod.Get, "/api/v1/rate-cards", clientJwt));
        Assert.Equal(HttpStatusCode.OK, cOwn.StatusCode);
        var ownCards = await cOwn.Content.ReadFromJsonAsync<List<RateCardDto>>();
        Assert.Single(ownCards!);
        Assert.Equal(HttpStatusCode.Forbidden, (await fix.Http.SendAsync(Authed(HttpMethod.Get, $"/api/v1/rate-cards?clientId={fix.ClientBId}", clientJwt))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/rate-cards", clientJwt, new { clientId = fix.ClientAId, rateCardCode = "RC-C", name = "C", currency = "USD" }))).StatusCode);
    }

    [Fact]
    public async Task RateCard_Precedence_FacilitySpecificRequirement_Overlap_And_EndToEnd_Billing_Workflow()
    {
        var fix = await BuildHttpFixtureAsync();
        await using var _ = fix.App;

        var adminJwt = MintJwt(fix.SuperAdminId, UserType.Staff, roles: [SystemRoles.SuperAdmin]);
        var tFrom = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        var tTo = new DateTime(2026, 6, 30, 23, 59, 59, DateTimeKind.Utc);

        // 1. Create & activate client-wide RateCard + schedule + lines
        var rcResp = await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/rate-cards", adminJwt, new
        {
            clientId = fix.ClientAId,
            rateCardCode = "RC-2026",
            name = "2026 Commercial Agreement",
            currency = "USD"
        }));
        Assert.Equal(HttpStatusCode.Created, rcResp.StatusCode);
        var rc = (await rcResp.Content.ReadFromJsonAsync<RateCardDto>())!;

        var schedDefaultResp = await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc.Id}/schedules", adminJwt, new
        {
            facilityId = (Guid?)null,
            effectiveFromUtc = tFrom,
            effectiveToUtc = tTo,
            minimumMonthlySpend = 500m
        }));
        Assert.Equal(HttpStatusCode.Created, schedDefaultResp.StatusCode);
        var schedDefault = (await schedDefaultResp.Content.ReadFromJsonAsync<RateCardScheduleDto>())!;

        await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc.Id}/schedules/{schedDefault.Id}/lines", adminJwt, new
        {
            activityType = BillableActivityType.InboundReceiving,
            unitOfMeasure = "PALLET",
            rateModel = RateModelType.PerPallet,
            tierModel = PricingTierCalculationModel.FlatRate,
            baseRate = 12.00m
        }));
        await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc.Id}/schedules/{schedDefault.Id}/lines", adminJwt, new
        {
            activityType = BillableActivityType.StoragePalletDay,
            unitOfMeasure = "PALLET_DAY",
            rateModel = RateModelType.PerPallet,
            tierModel = PricingTierCalculationModel.FlatRate,
            baseRate = 1.00m
        }));
        await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc.Id}/schedules/{schedDefault.Id}/activate", adminJwt));

        // Facility-specific override for FacA (InboundReceiving = $9.50)
        var schedFacResp = await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc.Id}/schedules", adminJwt, new
        {
            facilityId = fix.FacAId,
            effectiveFromUtc = tFrom,
            effectiveToUtc = tTo,
            minimumMonthlySpend = 250m
        }));
        var schedFac = (await schedFacResp.Content.ReadFromJsonAsync<RateCardScheduleDto>())!;
        await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc.Id}/schedules/{schedFac.Id}/lines", adminJwt, new
        {
            activityType = BillableActivityType.InboundReceiving,
            unitOfMeasure = "PALLET",
            rateModel = RateModelType.PerPallet,
            tierModel = PricingTierCalculationModel.FlatRate,
            baseRate = 9.50m
        }));
        await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc.Id}/schedules/{schedFac.Id}/activate", adminJwt));
        await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc.Id}/activate", adminJwt));

        // 2. Overlapping active schedule rejected
        var overlapResp = await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc.Id}/schedules", adminJwt, new
        {
            facilityId = fix.FacAId,
            effectiveFromUtc = tFrom.AddDays(5),
            effectiveToUtc = tTo
        }));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, overlapResp.StatusCode);

        // 3. Precedence + requireFacilitySpecific enforcement
        var effFacA = await (await fix.Http.SendAsync(Authed(HttpMethod.Get,
            $"/api/v1/rate-cards/effective-rate?clientId={fix.ClientAId}&facilityId={fix.FacAId}&activityType={BillableActivityType.InboundReceiving}&occurredAtUtc=2026-06-15T12:00:00Z&requireFacilitySpecific=true",
            adminJwt))).Content.ReadFromJsonAsync<EffectiveRateLineDto>();
        Assert.Equal(9.50m, effFacA!.Line.BaseRate);
        Assert.Equal(schedFac.Id, effFacA.Schedule.Id);

        // FacB has no facility-specific schedule -> default allowed when requireFacilitySpecific=false, rejected when true
        var effFacBFallback = await (await fix.Http.SendAsync(Authed(HttpMethod.Get,
            $"/api/v1/rate-cards/effective-rate?clientId={fix.ClientAId}&facilityId={fix.FacBId}&activityType={BillableActivityType.InboundReceiving}&occurredAtUtc=2026-06-15T12:00:00Z",
            adminJwt))).Content.ReadFromJsonAsync<EffectiveRateLineDto>();
        Assert.Equal(12.00m, effFacBFallback!.Line.BaseRate);

        var effFacBStrict = await fix.Http.SendAsync(Authed(HttpMethod.Get,
            $"/api/v1/rate-cards/effective-rate?clientId={fix.ClientAId}&facilityId={fix.FacBId}&activityType={BillableActivityType.InboundReceiving}&occurredAtUtc=2026-06-15T12:00:00Z&requireFacilitySpecific=true",
            adminJwt));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, effFacBStrict.StatusCode);

        // 4. Billing period + activity recording + rating + storage billing + spend reconciliation
        var periodResp = await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/periods", adminJwt, new
        {
            clientId = fix.ClientAId,
            facilityId = fix.FacAId,
            periodCode = "2026-06",
            name = "June 2026",
            startDateUtc = tFrom,
            endDateUtc = tTo
        }));
        Assert.Equal(HttpStatusCode.Created, periodResp.StatusCode);
        var period = (await periodResp.Content.ReadFromJsonAsync<BillingPeriodDto>())!;

        var actReq = new
        {
            clientId = fix.ClientAId,
            facilityId = fix.FacAId,
            activityType = BillableActivityType.InboundReceiving,
            sourceType = "ReceivingSession",
            sourceId = Guid.NewGuid(),
            sourceReference = "REC-33-1",
            quantity = 10m,
            unitOfMeasure = "PALLET",
            occurredAtUtc = new DateTime(2026, 6, 10, 8, 0, 0, DateTimeKind.Utc),
            idempotencyKey = "IDEMP-33-1",
            billingPeriodId = period.Id
        };
        var rec1 = await (await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/activities", adminJwt, actReq))).Content.ReadFromJsonAsync<RecordBillableActivityResult>();
        var recDup = await (await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/activities", adminJwt, actReq))).Content.ReadFromJsonAsync<RecordBillableActivityResult>();
        Assert.False(rec1!.IsDuplicate);
        Assert.True(recDup!.IsDuplicate);

        var rateOne = await (await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/billing/activities/{rec1.BillableActivityId}/rate", adminJwt))).Content.ReadFromJsonAsync<BillableActivityDto>();
        Assert.Equal(95.00m, rateOne!.TotalAmount); // 10 * $9.50 FacA override

        // Historical schedule line mutation protection
        var mutateHist = await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc.Id}/schedules/{schedFac.Id}/lines", adminJwt, new
        {
            activityType = BillableActivityType.Putaway,
            unitOfMeasure = "PALLET",
            rateModel = RateModelType.PerPallet,
            tierModel = PricingTierCalculationModel.FlatRate,
            baseRate = 5.00m
        }));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, mutateHist.StatusCode);

        // Storage snapshot billing (10 pallet days * $1.00 = $10.00)
        var storageResp = await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/billing/storage/snapshots/{fix.SnapshotId}/rate", adminJwt));
        Assert.Equal(HttpStatusCode.OK, storageResp.StatusCode);
        var storageRes = await storageResp.Content.ReadFromJsonAsync<StorageBillingRunResultDto>();
        Assert.Equal(10.00m, storageRes!.TotalStorageAmount);

        // Minimum monthly spend reconciliation ($250 floor - $95 period-linked activity = $155 shortfall)
        var reconResp = await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/billing/periods/{period.Id}/reconcile-spend", adminJwt, new { clientId = fix.ClientAId, facilityId = fix.FacAId }));
        Assert.Equal(HttpStatusCode.OK, reconResp.StatusCode);
        var recon = await reconResp.Content.ReadFromJsonAsync<PeriodSpendReconciliationResult>();
        Assert.True(recon!.ShortfallCharged);
        Assert.Equal(155.00m, recon.ShortfallAmount);

        // 5. Dry-run preview vs committed billing run
        var previewResp = await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/runs/preview", adminJwt, new
        {
            clientId = fix.ClientAId,
            billingPeriodId = period.Id,
            facilityId = fix.FacAId
        }));
        Assert.Equal(HttpStatusCode.OK, previewResp.StatusCode);
        var preview = await previewResp.Content.ReadFromJsonAsync<BillingRunResult>();
        Assert.True(preview!.DryRun);
        Assert.Equal(1, preview.InvoicesCreatedCount);

        using (var checkScope = fix.App.Services.CreateScope())
        {
            var db = checkScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.Empty(await db.Invoices.IgnoreQueryFilters().ToListAsync());
            Assert.Empty(await db.InvoiceSequences.IgnoreQueryFilters().ToListAsync());
        }

        var commitResp = await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/runs", adminJwt, new
        {
            clientId = fix.ClientAId,
            billingPeriodId = period.Id,
            facilityId = fix.FacAId
        }));
        Assert.True(commitResp.IsSuccessStatusCode, await commitResp.Content.ReadAsStringAsync());
        var committed = await commitResp.Content.ReadFromJsonAsync<BillingRunResult>();
        Assert.False(committed!.DryRun);
        Assert.Equal(preview.TotalInvoicedAmount, committed.TotalInvoicedAmount);
        Assert.Equal(preview.TotalActivitiesInvoicedCount, committed.TotalActivitiesInvoicedCount);

        // Repeated run does not duplicate invoices or activities
        var repeatResp = await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/runs", adminJwt, new
        {
            clientId = fix.ClientAId,
            billingPeriodId = period.Id,
            facilityId = fix.FacAId
        }));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, repeatResp.StatusCode);

        using (var verifyScope = fix.App.Services.CreateScope())
        {
            var db = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var inv = Assert.Single(await db.Invoices.IgnoreQueryFilters().ToListAsync());
            Assert.NotNull(inv.SnapshotCapturedAtUtc);
            Assert.Equal(fix.TaxRuleId, inv.TaxRateRuleId);
            Assert.Equal("100 Main St, Chicago, IL, 60601, US", inv.SellerAddressSnapshot);
            Assert.Equal("Client Alpha", inv.BuyerLegalNameSnapshot);
        }
    }

    [Fact]
    public async Task BillingRun_FailsClosed_When_FinancialConfiguration_Missing()
    {
        var fix = await BuildHttpFixtureAsync(seedTaxConfig: false);
        await using var _ = fix.App;
        var adminJwt = MintJwt(fix.SuperAdminId, UserType.Staff, roles: [SystemRoles.SuperAdmin]);

        var tFrom = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        var tTo = new DateTime(2026, 6, 30, 23, 59, 59, DateTimeKind.Utc);

        var rc = await (await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/rate-cards", adminJwt, new { clientId = fix.ClientAId, rateCardCode = "RC-NOTAX", name = "NoTax", currency = "USD" }))).Content.ReadFromJsonAsync<RateCardDto>();
        var sched = await (await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc!.Id}/schedules", adminJwt, new { effectiveFromUtc = tFrom, effectiveToUtc = tTo }))).Content.ReadFromJsonAsync<RateCardScheduleDto>();
        await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc.Id}/schedules/{sched!.Id}/lines", adminJwt, new { activityType = BillableActivityType.InboundReceiving, unitOfMeasure = "PALLET", rateModel = RateModelType.PerPallet, tierModel = PricingTierCalculationModel.FlatRate, baseRate = 10m }));
        await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc.Id}/schedules/{sched.Id}/activate", adminJwt));
        await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc.Id}/activate", adminJwt));

        var period = await (await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/periods", adminJwt, new { clientId = fix.ClientAId, facilityId = fix.FacAId, periodCode = "2026-NOTAX", name = "NoTax", startDateUtc = tFrom, endDateUtc = tTo }))).Content.ReadFromJsonAsync<BillingPeriodDto>();
        var rec = await (await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/activities", adminJwt, new { clientId = fix.ClientAId, facilityId = fix.FacAId, activityType = BillableActivityType.InboundReceiving, sourceType = "Rec", sourceId = Guid.NewGuid(), sourceReference = "R1", quantity = 1m, unitOfMeasure = "PALLET", occurredAtUtc = tFrom.AddDays(1), idempotencyKey = "NOTAX-1", billingPeriodId = period!.Id }))).Content.ReadFromJsonAsync<RecordBillableActivityResult>();
        await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/billing/activities/{rec!.BillableActivityId}/rate", adminJwt));

        var runResp = await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/runs", adminJwt, new { clientId = fix.ClientAId, billingPeriodId = period.Id, facilityId = fix.FacAId }));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, runResp.StatusCode);
    }

    [Fact]
    public async Task R01_R02_R03_Remediation_Enforces_FacilityIsolation_PeriodIntegrity_And_InheritedScheduleScope()
    {
        var fix = await BuildHttpFixtureAsync();
        await using var _ = fix.App;

        var adminJwt = MintJwt(fix.SuperAdminId, UserType.Staff, roles: [SystemRoles.SuperAdmin]);
        var execFacAJwt = MintJwt(fix.BillingExecStaffId, UserType.Staff, facilityId: fix.FacAId, permissions: [Permissions.Billing.View, Permissions.Billing.GenerateInvoices]);
        var rateFacAJwt = MintJwt(fix.RateAdminStaffId, UserType.Staff, facilityId: fix.FacAId, permissions: [Permissions.Billing.View, Permissions.Billing.ManageRates]);

        var tFrom = new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc);
        var tTo = new DateTime(2026, 7, 31, 23, 59, 59, DateTimeKind.Utc);

        // R01: Facility-scoped Staff cannot mutate client-wide periods or client-wide schedules
        var cwPeriodResp = await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/periods", execFacAJwt, new { clientId = fix.ClientAId, periodCode = "2026-07-CW-NO", name = "CW", startDateUtc = tFrom, endDateUtc = tTo }));
        Assert.Equal(HttpStatusCode.Forbidden, cwPeriodResp.StatusCode);

        var cwPeriod = await (await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/periods", adminJwt, new { clientId = fix.ClientAId, periodCode = "2026-07-CW", name = "CW", startDateUtc = tFrom, endDateUtc = tTo }))).Content.ReadFromJsonAsync<BillingPeriodDto>();
        Assert.Equal(HttpStatusCode.Forbidden, (await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/billing/periods/{cwPeriod!.Id}/lock", execFacAJwt))).StatusCode);

        // Seed facility-bound RateCard for FacA (DefaultFacilityId = FacAId) and a schedule with Schedule.FacilityId = null (inherited FacA scope)
        var rcFacA = await (await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/rate-cards", adminJwt, new { clientId = fix.ClientAId, rateCardCode = "RC-FACA-BOUND", name = "FacA Bound", currency = "USD", defaultFacilityId = fix.FacAId }))).Content.ReadFromJsonAsync<RateCardDto>();
        await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rcFacA!.Id}/activate", adminJwt));
        var schedInherited = await (await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rcFacA.Id}/schedules", adminJwt, new { facilityId = (Guid?)null, effectiveFromUtc = tFrom, effectiveToUtc = tTo }))).Content.ReadFromJsonAsync<RateCardScheduleDto>();
        await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rcFacA.Id}/schedules/{schedInherited!.Id}/lines", adminJwt, new { activityType = BillableActivityType.InboundReceiving, unitOfMeasure = "PALLET", rateModel = RateModelType.PerPallet, tierModel = PricingTierCalculationModel.FlatRate, baseRate = 11.00m }));
        await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rcFacA.Id}/schedules/{schedInherited.Id}/activate", adminJwt));

        // R03: Facility-bound RateCard (DefaultFacilityId = FacA) must NOT apply to FacB during rating, AND overlapping explicit FacA schedule on another RateCard is rejected
        var rcOther = await (await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/rate-cards", adminJwt, new { clientId = fix.ClientAId, rateCardCode = "RC-OTHER", name = "Other", currency = "USD" }))).Content.ReadFromJsonAsync<RateCardDto>();
        await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rcOther!.Id}/activate", adminJwt));
        var overlapInherited = await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rcOther.Id}/schedules", rateFacAJwt, new { facilityId = fix.FacAId, effectiveFromUtc = tFrom.AddDays(5), effectiveToUtc = tTo }));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, overlapInherited.StatusCode);

        // R02: Activity at FacB must not auto-attach to FacA-only period, and explicit period rejects wrong facility / out-of-window / locked period
        var facAPeriod = await (await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/periods", adminJwt, new { clientId = fix.ClientAId, facilityId = fix.FacAId, periodCode = "2026-07-FA", name = "FacA", startDateUtc = tFrom, endDateUtc = tTo }))).Content.ReadFromJsonAsync<BillingPeriodDto>();
        var facBPeriod = await (await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/periods", adminJwt, new { clientId = fix.ClientAId, facilityId = fix.FacBId, periodCode = "2026-07-FB", name = "FacB", startDateUtc = tFrom, endDateUtc = tTo }))).Content.ReadFromJsonAsync<BillingPeriodDto>();

        var wrongFacAct = await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/activities", adminJwt, new { clientId = fix.ClientAId, facilityId = fix.FacBId, activityType = BillableActivityType.InboundReceiving, sourceType = "Rec", sourceId = Guid.NewGuid(), sourceReference = "R-BAD-FAC", quantity = 1m, unitOfMeasure = "PALLET", occurredAtUtc = tFrom.AddDays(2), idempotencyKey = "BAD-FAC-1", billingPeriodId = facAPeriod!.Id }));
        Assert.Equal(HttpStatusCode.BadRequest, wrongFacAct.StatusCode);

        var outOfWindowAct = await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/activities", adminJwt, new { clientId = fix.ClientAId, facilityId = fix.FacAId, activityType = BillableActivityType.InboundReceiving, sourceType = "Rec", sourceId = Guid.NewGuid(), sourceReference = "R-BAD-DATE", quantity = 1m, unitOfMeasure = "PALLET", occurredAtUtc = tTo.AddDays(2), idempotencyKey = "BAD-DATE-1", billingPeriodId = facAPeriod.Id }));
        Assert.Equal(HttpStatusCode.BadRequest, outOfWindowAct.StatusCode);

        // Record activity at FacB into facBPeriod, and another activity at FacA into facAPeriod
        var actA = await (await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/activities", adminJwt, new { clientId = fix.ClientAId, facilityId = fix.FacAId, activityType = BillableActivityType.InboundReceiving, sourceType = "Rec", sourceId = Guid.NewGuid(), sourceReference = "R-FA", quantity = 2m, unitOfMeasure = "PALLET", occurredAtUtc = tFrom.AddDays(3), idempotencyKey = "FA-1", billingPeriodId = facAPeriod.Id }))).Content.ReadFromJsonAsync<RecordBillableActivityResult>();
        var actB = await (await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/activities", adminJwt, new { clientId = fix.ClientAId, facilityId = fix.FacBId, activityType = BillableActivityType.InboundReceiving, sourceType = "Rec", sourceId = Guid.NewGuid(), sourceReference = "R-FB", quantity = 2m, unitOfMeasure = "PALLET", occurredAtUtc = tFrom.AddDays(3), idempotencyKey = "FB-1", billingPeriodId = facBPeriod!.Id }))).Content.ReadFromJsonAsync<RecordBillableActivityResult>();

        // R03: Rating actB fails closed (FacA-bound RateCard does not apply to FacB)
        var rateBResp = await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/billing/activities/{actB!.BillableActivityId}/rate", adminJwt));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rateBResp.StatusCode);

        // R01: FacA-scoped Staff omitting facilityId on GET activities / unrated / rate-batch cannot see or rate actB
        var listActsA = await (await fix.Http.SendAsync(Authed(HttpMethod.Get, $"/api/v1/billing/activities?clientId={fix.ClientAId}", execFacAJwt))).Content.ReadFromJsonAsync<List<BillableActivityDto>>();
        Assert.Single(listActsA!);
        Assert.Equal(actA!.BillableActivityId, listActsA![0].Id);

        var listUnratedA = await (await fix.Http.SendAsync(Authed(HttpMethod.Get, $"/api/v1/billing/activities/unrated?clientId={fix.ClientAId}", execFacAJwt))).Content.ReadFromJsonAsync<List<BillableActivityDto>>();
        Assert.Single(listUnratedA!);
        Assert.Equal(actA.BillableActivityId, listUnratedA![0].Id);

        var batchAResp = await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/activities/rate-batch", execFacAJwt, new { clientId = fix.ClientAId }));
        Assert.Equal(HttpStatusCode.OK, batchAResp.StatusCode);
        var batchA = await batchAResp.Content.ReadFromJsonAsync<RatingBatchResultDto>();
        Assert.Equal(1, batchA!.TotalActivitiesFound);
        Assert.True(batchA.SuccessfullyRatedCount == 1, $"Expected 1 rated, got {batchA.SuccessfullyRatedCount}. Missing: {string.Join("; ", batchA.MissingRateDetails.Select(d => d.Reason))}");

        // R02: Locked period rejects new activity attachment
        await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/billing/periods/{facAPeriod.Id}/lock", adminJwt));
        var lockedAttach = await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/activities", adminJwt, new { clientId = fix.ClientAId, facilityId = fix.FacAId, activityType = BillableActivityType.InboundReceiving, sourceType = "Rec", sourceId = Guid.NewGuid(), sourceReference = "R-LOCKED", quantity = 1m, unitOfMeasure = "PALLET", occurredAtUtc = tFrom.AddDays(4), idempotencyKey = "LOCKED-1", billingPeriodId = facAPeriod.Id }));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, lockedAttach.StatusCode);
        await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/billing/periods/{facAPeriod.Id}/reopen", adminJwt));

        // R02: Partial facility-filtered billing on a client-wide period with outstanding activities at FacB is rejected
        var cwActA = await (await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/activities", adminJwt, new { clientId = fix.ClientAId, facilityId = fix.FacAId, activityType = BillableActivityType.InboundReceiving, sourceType = "Rec", sourceId = Guid.NewGuid(), sourceReference = "CW-FA", quantity = 1m, unitOfMeasure = "PALLET", occurredAtUtc = tFrom.AddDays(5), idempotencyKey = "CW-FA-1", billingPeriodId = cwPeriod.Id }))).Content.ReadFromJsonAsync<RecordBillableActivityResult>();
        await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/billing/activities/{cwActA!.BillableActivityId}/rate", adminJwt));
        await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/activities", adminJwt, new { clientId = fix.ClientAId, facilityId = fix.FacBId, activityType = BillableActivityType.InboundReceiving, sourceType = "Rec", sourceId = Guid.NewGuid(), sourceReference = "CW-FB", quantity = 1m, unitOfMeasure = "PALLET", occurredAtUtc = tFrom.AddDays(5), idempotencyKey = "CW-FB-1", billingPeriodId = cwPeriod.Id }));

        var partialCwRun = await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/runs", adminJwt, new { clientId = fix.ClientAId, billingPeriodId = cwPeriod.Id, facilityId = fix.FacAId }));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, partialCwRun.StatusCode);

        // F01: Facility-scoped Staff cannot execute committed billing on a client-wide period even if only their facility has activities
        var cwOnlyFacAPeriod = await (await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/periods", adminJwt, new { clientId = fix.ClientAId, periodCode = "2026-07-CW-FAONLY", name = "CW-FAOnly", startDateUtc = tFrom, endDateUtc = tTo }))).Content.ReadFromJsonAsync<BillingPeriodDto>();
        var cwOnlyAct = await (await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/activities", adminJwt, new { clientId = fix.ClientAId, facilityId = fix.FacAId, activityType = BillableActivityType.InboundReceiving, sourceType = "Rec", sourceId = Guid.NewGuid(), sourceReference = "CW-FAONLY", quantity = 1m, unitOfMeasure = "PALLET", occurredAtUtc = tFrom.AddDays(6), idempotencyKey = "CW-FAONLY-1", billingPeriodId = cwOnlyFacAPeriod!.Id }))).Content.ReadFromJsonAsync<RecordBillableActivityResult>();
        await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/billing/activities/{cwOnlyAct!.BillableActivityId}/rate", adminJwt));
        Assert.Equal(HttpStatusCode.OK, (await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/runs/preview", execFacAJwt, new { clientId = fix.ClientAId, billingPeriodId = cwOnlyFacAPeriod.Id, facilityId = fix.FacAId }))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/runs", execFacAJwt, new { clientId = fix.ClientAId, billingPeriodId = cwOnlyFacAPeriod.Id, facilityId = fix.FacAId }))).StatusCode);

        // R02: facAPeriod billing run does NOT pull in cwActA/actB from overlapping periods, and succeeds cleanly
        var facARun = await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/runs", adminJwt, new { clientId = fix.ClientAId, billingPeriodId = facAPeriod.Id, facilityId = fix.FacAId }));
        Assert.Equal(HttpStatusCode.OK, facARun.StatusCode);
        var facARes = await facARun.Content.ReadFromJsonAsync<BillingRunResult>();
        Assert.Equal(1, facARes!.TotalActivitiesInvoicedCount);
    }

    [Fact]
    public async Task C01_RateCardService_ReloadsTrackedEntitiesPostLock_WithoutClearingPendingChanges()
    {
        var fix = await BuildHttpFixtureAsync();
        await using var _ = fix.App;

        var tFrom = new DateTime(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc);
        var tTo = new DateTime(2026, 8, 31, 23, 59, 59, DateTimeKind.Utc);

        using var scA = fix.App.Services.CreateScope();
        scA.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(fix.ClientAId);
        var dbA = scA.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var svcA = scA.ServiceProvider.GetRequiredService<IRateCardService>();

        var rc = await svcA.CreateRateCardAsync(fix.ClientAId, "RC-C01-STALE", "Stale Test", "USD");
        var sched = await svcA.AddScheduleAsync(rc.Id, fix.FacAId, tFrom, tTo);

        // Stage an unrelated Added entity in Context A to ensure post-lock reload never clears ChangeTracker
        var pendingRc = RateCard.Create(fix.ClientAId, "RC-C01-PENDING", "Pending", "USD");
        dbA.RateCards.Add(pendingRc);

        using (var scB = fix.App.Services.CreateScope())
        {
            scB.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(fix.ClientAId);
            await scB.ServiceProvider.GetRequiredService<IRateCardService>().ArchiveRateCardAsync(rc.Id);
        }

        await Assert.ThrowsAsync<Warehouse3PL.Domain.Exceptions.InvalidDomainStateException>(() => svcA.ActivateScheduleAsync(sched.Id));
        Assert.Equal(EntityState.Added, dbA.Entry(pendingRc).State);
    }

    [Fact]
    public async Task C01_StorageFallback_AttributesActualClientWideSchedule_AndProtectsHistoricalUse()
    {
        var fix = await BuildHttpFixtureAsync();
        await using var _ = fix.App;

        var tFrom = new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc);
        var tTo = new DateTime(2026, 9, 30, 23, 59, 59, DateTimeKind.Utc);

        using var sc = fix.App.Services.CreateScope();
        sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(fix.ClientAId);
        var db = sc.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var rcSvc = sc.ServiceProvider.GetRequiredService<IRateCardService>();
        var storageSvc = sc.ServiceProvider.GetRequiredService<IStorageBillingService>();

        // Facility-bound rate card (inherited DefaultFacilityId = FacAId) with no storage lines
        var rcFac = await rcSvc.CreateRateCardAsync(fix.ClientAId, "RC-C01-FAC", "Fac Only", "USD", defaultFacilityId: fix.FacAId);
        await rcSvc.ActivateRateCardAsync(rcFac.Id);
        var schedFac = await rcSvc.AddScheduleAsync(rcFac.Id, null, tFrom, tTo);
        await rcSvc.AddLineAsync(schedFac.Id, BillableActivityType.InboundReceiving, "PALLET", RateModelType.PerPallet, PricingTierCalculationModel.FlatRate, 10m);
        await rcSvc.ActivateScheduleAsync(schedFac.Id);

        // Client-wide fallback rate card with tiered storage line
        var rcCw = await rcSvc.CreateRateCardAsync(fix.ClientAId, "RC-C01-CW", "CW Storage", "USD");
        await rcSvc.ActivateRateCardAsync(rcCw.Id);
        var schedCw = await rcSvc.AddScheduleAsync(rcCw.Id, null, tFrom, tTo);
        await rcSvc.AddLineAsync(
            schedCw.Id,
            BillableActivityType.StoragePalletDay,
            "PALLET-DAY",
            RateModelType.PerPallet,
            PricingTierCalculationModel.AllUnits,
            3.00m,
            tiers: [(1, 1m, 50m, 2.50m), (2, 51m, null, 1.75m)]);
        await rcSvc.ActivateScheduleAsync(schedCw.Id);

        var snap = DailyInventorySnapshot.Create(fix.ClientAId, fix.FacAId, new DateOnly(2026, 9, 10), tFrom.AddDays(9));
        snap.TotalBillablePalletCount = 10m;
        snap.FinalizeSnapshot();
        db.DailyInventorySnapshots.Add(snap);
        await db.SaveChangesAsync();

        var runResult = await storageSvc.RateDailyStorageSnapshotAsync(snap.Id);
        Assert.Single(runResult.CreatedActivities);
        var act = runResult.CreatedActivities[0];
        Assert.Equal(rcCw.Id, act.RateCardId);
        Assert.Equal(schedCw.Id, act.RateCardScheduleId);
        Assert.Equal(schedCw.Version, act.RateCardVersion);
        Assert.Equal("USD", act.Currency);
        Assert.NotNull(act.RateCardTierId);
        Assert.Equal(2.50m, act.UnitPrice);
        Assert.Equal(25.00m, act.TotalAmount);

        // Historical reference must protect the actual fallback schedule used
        await Assert.ThrowsAsync<Warehouse3PL.Domain.Exceptions.InvalidDomainStateException>(() =>
            rcSvc.AddLineAsync(schedCw.Id, BillableActivityType.StorageCartonDay, "CARTON-DAY", RateModelType.PerCarton, PricingTierCalculationModel.FlatRate, 0.5m));
    }

    [Fact]
    public async Task C01_BatchRating_RollsBackAtomically_WhenFailureOccursAfterFirstRatingCalculation()
    {
        var fix = await BuildHttpFixtureAsync();
        await using var _ = fix.App;

        var tFrom = new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc);
        var tTo = new DateTime(2026, 10, 31, 23, 59, 59, DateTimeKind.Utc);

        using var sc = fix.App.Services.CreateScope();
        sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(fix.ClientAId);
        var db = sc.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var rcSvc = sc.ServiceProvider.GetRequiredService<IRateCardService>();
        var actSvc = sc.ServiceProvider.GetRequiredService<IBillableActivityService>();

        var rc = await rcSvc.CreateRateCardAsync(fix.ClientAId, "RC-C01-ATOMIC", "Atomic Batch", "USD");
        await rcSvc.ActivateRateCardAsync(rc.Id);
        var sched = await rcSvc.AddScheduleAsync(rc.Id, fix.FacAId, tFrom, tTo);
        await rcSvc.AddLineAsync(sched.Id, BillableActivityType.InboundReceiving, "PALLET", RateModelType.PerPallet, PricingTierCalculationModel.FlatRate, 15m);
        await rcSvc.AddLineAsync(sched.Id, BillableActivityType.Putaway, "PALLET", RateModelType.PerPallet, PricingTierCalculationModel.FlatRate, 10m);
        await rcSvc.ActivateScheduleAsync(sched.Id);

        var act1 = await actSvc.RecordActivityAsync(new RecordBillableActivityRequest
        {
            ClientId = fix.ClientAId,
            FacilityId = fix.FacAId,
            ActivityType = BillableActivityType.InboundReceiving,
            SourceType = "ReceivingSession",
            SourceId = Guid.NewGuid(),
            SourceReference = "ATOMIC-1",
            Quantity = 2m,
            UnitOfMeasure = "PALLET",
            OccurredAtUtc = tFrom.AddDays(1),
            IdempotencyKey = "ATOMIC-1"
        });
        var act2 = await actSvc.RecordActivityAsync(new RecordBillableActivityRequest
        {
            ClientId = fix.ClientAId,
            FacilityId = fix.FacAId,
            ActivityType = BillableActivityType.Putaway,
            SourceType = "PutawayTask",
            SourceId = Guid.NewGuid(),
            SourceReference = "ATOMIC-2",
            Quantity = 3m,
            UnitOfMeasure = "PALLET",
            OccurredAtUtc = tFrom.AddDays(2),
            IdempotencyKey = "ATOMIC-2"
        });

        var failingContext = FailOnSaveDbContextProxy.Wrap(db);
        var engine = new Warehouse3PL.Infrastructure.Services.Billing.RatingEngineService(
            failingContext,
            rcSvc,
            sc.ServiceProvider.GetRequiredService<ITenantProvider>(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Warehouse3PL.Infrastructure.Services.Billing.RatingEngineService>.Instance);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            engine.RateActivitiesBatchAsync(fix.ClientAId, fix.FacAId));

        using var verifyScope = fix.App.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var a1Db = await verifyDb.BillableActivities.IgnoreQueryFilters().AsNoTracking().FirstAsync(a => a.Id == act1.BillableActivityId);
        var a2Db = await verifyDb.BillableActivities.IgnoreQueryFilters().AsNoTracking().FirstAsync(a => a.Id == act2.BillableActivityId);
        Assert.Equal(BillableActivityStatus.PendingRating, a1Db.Status);
        Assert.Equal(BillableActivityStatus.PendingRating, a2Db.Status);
        Assert.Null(a1Db.UnitPrice);
        Assert.Null(a2Db.UnitPrice);
    }

    [Fact]
    public async Task C01_HandlingIngestionAndMinSpend_EnforcePeriodAttachmentAndLockIntegrity()
    {
        var fix = await BuildHttpFixtureAsync();
        await using var _ = fix.App;

        var tFrom = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
        var tTo = new DateTime(2026, 11, 30, 23, 59, 59, DateTimeKind.Utc);

        using var sc = fix.App.Services.CreateScope();
        sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(fix.ClientAId);
        var rcSvc = sc.ServiceProvider.GetRequiredService<IRateCardService>();
        var actSvc = sc.ServiceProvider.GetRequiredService<IBillableActivityService>();
        var ingestSvc = new Warehouse3PL.Infrastructure.Services.Billing.HandlingActivityIngestionService(
            sc.ServiceProvider.GetRequiredService<ApplicationDbContext>(),
            rcSvc,
            sc.ServiceProvider.GetRequiredService<ITenantProvider>(),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<Warehouse3PL.Infrastructure.Services.Billing.HandlingActivityIngestionService>.Instance);
        var storageSvc = sc.ServiceProvider.GetRequiredService<IStorageBillingService>();

        var rc = await rcSvc.CreateRateCardAsync(fix.ClientAId, "RC-C01-PERIOD", "Period Guard", "USD");
        await rcSvc.ActivateRateCardAsync(rc.Id);
        var sched = await rcSvc.AddScheduleAsync(rc.Id, fix.FacAId, tFrom, tTo, minimumMonthlySpend: 500m);
        await rcSvc.ActivateScheduleAsync(sched.Id);

        var period = await actSvc.CreateBillingPeriodAsync(new CreateBillingPeriodRequest
        {
            ClientId = fix.ClientAId,
            FacilityId = fix.FacAId,
            PeriodCode = "2026-11-C01",
            Name = "Nov C01",
            StartDateUtc = tFrom,
            EndDateUtc = tTo
        });

        // Wrong facility & out-of-window rejected for HandlingActivityIngestionService
        await Assert.ThrowsAsync<Warehouse3PL.Domain.Exceptions.ValidationException>(() =>
            ingestSvc.IngestActivityAsync(new IngestHandlingActivityRequest
            {
                ClientId = fix.ClientAId,
                FacilityId = fix.FacBId,
                ActivityType = BillableActivityType.InboundReceiving,
                SourceType = "ReceivingSession",
                SourceId = Guid.NewGuid(),
                SourceReference = "H-BAD-FAC",
                Quantity = 1m,
                UnitOfMeasure = "PALLET",
                OccurredAtUtc = tFrom.AddDays(2),
                IdempotencyKey = "H-BAD-FAC",
                BillingPeriodId = period.Id,
                AutoRate = false
            }));

        await Assert.ThrowsAsync<Warehouse3PL.Domain.Exceptions.ValidationException>(() =>
            ingestSvc.IngestActivityAsync(new IngestHandlingActivityRequest
            {
                ClientId = fix.ClientAId,
                FacilityId = fix.FacAId,
                ActivityType = BillableActivityType.InboundReceiving,
                SourceType = "ReceivingSession",
                SourceId = Guid.NewGuid(),
                SourceReference = "H-BAD-DATE",
                Quantity = 1m,
                UnitOfMeasure = "PALLET",
                OccurredAtUtc = tTo.AddDays(2),
                IdempotencyKey = "H-BAD-DATE",
                BillingPeriodId = period.Id,
                AutoRate = false
            }));

        // Lock period: HandlingActivityIngestionService must reject Locked period, whereas MinSpend reconciliation is permitted on Locked
        await actSvc.LockBillingPeriodAsync(period.Id);
        await Assert.ThrowsAsync<Warehouse3PL.Domain.Exceptions.InvalidDomainStateException>(() =>
            ingestSvc.IngestActivityAsync(new IngestHandlingActivityRequest
            {
                ClientId = fix.ClientAId,
                FacilityId = fix.FacAId,
                ActivityType = BillableActivityType.InboundReceiving,
                SourceType = "ReceivingSession",
                SourceId = Guid.NewGuid(),
                SourceReference = "H-LOCKED",
                Quantity = 1m,
                UnitOfMeasure = "PALLET",
                OccurredAtUtc = tFrom.AddDays(2),
                IdempotencyKey = "H-LOCKED",
                BillingPeriodId = period.Id,
                AutoRate = false
            }));

        var lockedRecon = await storageSvc.ReconcilePeriodSpendCommitmentAsync(fix.ClientAId, period.Id, fix.FacAId);
        Assert.True(lockedRecon.ShortfallCharged);
        Assert.Equal(500m, lockedRecon.ShortfallAmount);

        // Close period: MinSpend reconciliation must reject Closed periods
        var closedPeriod = await actSvc.CreateBillingPeriodAsync(new CreateBillingPeriodRequest
        {
            ClientId = fix.ClientAId,
            FacilityId = fix.FacAId,
            PeriodCode = "2026-12-C01",
            Name = "Dec C01",
            StartDateUtc = tFrom.AddMonths(1),
            EndDateUtc = tTo.AddMonths(1)
        });
        await actSvc.LockBillingPeriodAsync(closedPeriod.Id);
        await actSvc.CloseBillingPeriodAsync(closedPeriod.Id);
        await Assert.ThrowsAsync<Warehouse3PL.Domain.Exceptions.InvalidDomainStateException>(() =>
            storageSvc.ReconcilePeriodSpendCommitmentAsync(fix.ClientAId, closedPeriod.Id, fix.FacAId));
    }

    private class FailOnSaveDbContextProxy : System.Reflection.DispatchProxy
    {
        private IApplicationDbContext _inner = null!;

        public static IApplicationDbContext Wrap(IApplicationDbContext inner)
        {
            var proxy = Create<IApplicationDbContext, FailOnSaveDbContextProxy>();
            ((FailOnSaveDbContextProxy)(object)proxy)._inner = inner;
            return proxy;
        }

        protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IApplicationDbContext.SaveChangesAsync))
            {
                throw new InvalidOperationException("Simulated batch SaveChanges failure after rating calculations.");
            }

            return targetMethod!.Invoke(_inner, args);
        }
    }
}
