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
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Warehouse3PL.Application;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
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
using Warehouse3PL.Infrastructure.Services;
using Warehouse3PL.Infrastructure.Services.Analytics;
using Warehouse3PL.Infrastructure.Services.Billing;
using Warehouse3PL.Infrastructure.Services.Reference;
using Warehouse3PL.WebApi.Middleware;

namespace Warehouse3PL.UnitTests.Billing;

public class Mdm34InvoicingAndPaymentsTests
{
    private const string JwtSecret = "UnitTestSecretKeyForMdm34InvoicingAndPaymentsTests_1234567890!";
    private const string JwtIssuer = "Warehouse3PL.Tests";
    private const string JwtAudience = "Warehouse3PL.Clients";

    private sealed class TestClock : IDateTimeProvider
    {
        public DateTime UtcNow { get; set; } = new(2026, 7, 20, 12, 0, 0, DateTimeKind.Utc);
    }

    private sealed class NoopCache : ICacheService
    {
        public Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default) => Task.FromResult<T?>(default);
        public Task SetAsync<T>(string key, T value, TimeSpan? expiration = null, TimeSpan? localExpiration = null, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RemoveAsync(string key, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RemoveByPrefixAsync(string prefix, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RemoveLocalByPrefixAsync(string prefix, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed record HttpFixture(
        WebApplication App,
        HttpClient Http,
        Guid ClientAId,
        Guid ClientBId,
        Guid FacAId,
        Guid FacBId,
        Guid LeUsId,
        Guid LeNpId,
        Guid JurUsId,
        Guid JurNpId,
        Guid SuperAdminId,
        Guid FacAStaffId,
        Guid ClientAUserId);

    private static async Task<HttpFixture> BuildHttpFixtureAsync()
    {
        var dbName = $"mdm34-{Guid.NewGuid():N}";

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = "Production"
        });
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
        builder.Services.AddScoped<IAccountsReceivableService, AccountsReceivableService>();
        builder.Services.AddScoped<IDisputeManagementService, DisputeManagementService>();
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
                    ValidateAudience = true,
                    ValidAudience = JwtAudience,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtSecret)),
                    ValidateLifetime = false
                };
            });
        builder.Services.AddSingleton<Microsoft.AspNetCore.Authorization.IAuthorizationPolicyProvider, PermissionPolicyProvider>();
        builder.Services.AddScoped<Microsoft.AspNetCore.Authorization.IAuthorizationHandler, PermissionAuthorizationHandler>();
        builder.Services.AddAuthorization();

        builder.Services.AddControllers().AddApplicationPart(typeof(Warehouse3PL.WebApi.Controllers.InvoicesController).Assembly);

        var app = builder.Build();
        app.UseMiddleware<ExceptionHandlingMiddleware>();
        app.UseAuthentication();
        app.UseAuthenticatedTenantResolution();
        app.UseAuthorization();
        app.MapControllers();

        await app.StartAsync();

        var t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        Guid clientAId, clientBId, clientNpId, facAId, facBId, leUsId, leNpId, jurUsId, jurNpId, superAdminId, facAStaffId, clientAUserId;

        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.EnsureCreatedAsync();

            db.CountryProfiles.AddRange(
                CountryProfile.Create("US", "USA", "840", "United States", "USD", "America/New_York", AddressSchemaType.UsStateZip, @"^\d{5}$", null, PrimaryCalendarSystem.Gregorian, FiscalCalendarSystem.Gregorian, 1),
                CountryProfile.Create("NP", "NPL", "524", "Nepal", "NPR", "Asia/Kathmandu", AddressSchemaType.NepalProvinceDistrictPalika, @"^\d{5}$", null, PrimaryCalendarSystem.BikramSambatDual, FiscalCalendarSystem.BikramSambat, 4));
            db.Currencies.AddRange(
                new CurrencyMaster { CurrencyCode = "USD", NumericCode = "840", Name = "US Dollar", Symbol = "$", MinorUnits = 2, IsActive = true },
                new CurrencyMaster { CurrencyCode = "NPR", NumericCode = "524", Name = "Nepalese Rupee", Symbol = "रू", MinorUnits = 2, IsActive = true });

            var leUs = LegalEntity.Create("LE-US34", "US 3PL LLC", null, "US", TaxIdentifierType.EIN, "12-3456789", "100 Main St", null, "Chicago", "IL", "60601", false, null, "USD");
            var leNp = LegalEntity.Create("LE-NP34", "Nepal 3PL Pvt Ltd", null, "NP", TaxIdentifierType.PAN, "600123456", "Tripureshwor", null, "Kathmandu", "Bagmati", "44600", true, "IRD-CBMS", "NPR");
            db.LegalEntities.AddRange(leUs, leNp);
            leUsId = leUs.Id;
            leNpId = leNp.Id;

            var facA = new Facility { FacilityCode = "FAC-A34", Name = "Hub A", CountryCode = "US", Timezone = "America/Chicago", DefaultLegalEntityId = leUs.Id, DefaultCurrencyCode = "USD", IsActive = true };
            var facB = new Facility { FacilityCode = "FAC-B34", Name = "Hub B", CountryCode = "NP", Timezone = "Asia/Kathmandu", DefaultLegalEntityId = leNp.Id, DefaultCurrencyCode = "NPR", IsActive = true };
            db.Facilities.AddRange(facA, facB);
            facAId = facA.Id;
            facBId = facB.Id;

            var cliA = new Client { AccountCode = "CLIA34", NormalizedAccountCode = "CLIA34", CompanyName = "Client A", Currency = "USD", Status = ClientStatus.Active, BillingAddressLine1 = "100 A St", BillingCity = "Chicago", BillingCountryCode = "US" };
            var cliB = new Client { AccountCode = "CLIB34", NormalizedAccountCode = "CLIB34", CompanyName = "Client B", Currency = "USD", Status = ClientStatus.Active, BillingAddressLine1 = "200 B St", BillingCity = "Dallas", BillingCountryCode = "US" };
            var cliNp = new Client { AccountCode = "CLINP34", NormalizedAccountCode = "CLINP34", CompanyName = "Client NP", Currency = "NPR", Status = ClientStatus.Active, BillingAddressLine1 = "New Road", BillingCity = "Kathmandu", BillingCountryCode = "NP" };
            db.Clients.AddRange(cliA, cliB, cliNp);
            clientAId = cliA.Id;
            clientBId = cliB.Id;
            clientNpId = cliNp.Id;

            var jurUs = TaxJurisdiction.Create("US-IL34", "Illinois", "US", null, TaxJurisdictionLevel.StateOrProvince, "IDOR", "USD");
            var jurNp = TaxJurisdiction.Create("NP-FED34", "Nepal IRD", "NP", null, TaxJurisdictionLevel.National, "IRD", "NPR");
            db.TaxJurisdictions.AddRange(jurUs, jurNp);
            jurUsId = jurUs.Id;
            jurNpId = jurNp.Id;

            db.TaxRateRules.AddRange(
                TaxRateRule.Create(jurUs.Id, leUs.Id, "US-STD34", "US Sales Tax", TaxType.SalesTax, TaxExemptionStatus.Taxable, TaxCalculationBasis.NetAmount, 8.25m, null, t0, null, "Ref"),
                TaxRateRule.Create(jurNp.Id, leNp.Id, "NP-VAT34", "Nepal Standard VAT", TaxType.VAT, TaxExemptionStatus.Taxable, TaxCalculationBasis.NetAmount, 13.00m, null, t0, null, "IRD-VAT"));

            db.ClientTaxProfiles.AddRange(
                ClientTaxProfile.Create(cliA.Id, jurUs.Id, "US", TaxIdentifierType.EIN, "98-1111111", TaxExemptionStatus.Taxable, null, null, t0, null, true),
                ClientTaxProfile.Create(cliNp.Id, jurNp.Id, "NP", TaxIdentifierType.VAT, "300999888", TaxExemptionStatus.Taxable, null, null, t0, null, true));

            db.BikramSambatCalendarMonths.Add(BikramSambatCalendarMonth.Create(
                2083, 4, "Shrawan", "श्रावण", 32, new DateOnly(2026, 7, 17), new DateOnly(2026, 8, 17), "Nepal Gazette 2083"));

            var saRole = new Role { RoleName = SystemRoles.SuperAdmin };
            var execRole = new Role { RoleName = "BillingExec34" };
            var clientRole = new Role { RoleName = "ClientViewer34" };
            db.Roles.AddRange(saRole, execRole, clientRole);

            superAdminId = Guid.NewGuid();
            facAStaffId = Guid.NewGuid();
            clientAUserId = Guid.NewGuid();
            db.Users.AddRange(
                new User { Id = superAdminId, Email = "sa34@3pl.test", FirstName = "Super", LastName = "Admin", UserType = UserType.Staff, Status = UserStatus.Active },
                new User { Id = facAStaffId, Email = "faca34@3pl.test", FirstName = "FacA", LastName = "Staff", UserType = UserType.Staff, Status = UserStatus.Active, AssignedFacilityId = facA.Id },
                new User { Id = clientAUserId, Email = "clia34@3pl.test", FirstName = "Client", LastName = "User", UserType = UserType.Client, ClientId = cliA.Id, Status = UserStatus.Active });

            db.ClientFacilityAccesses.Add(new ClientFacilityAccess { ClientId = cliA.Id, FacilityId = facA.Id, Status = FacilityAccessStatus.Active });
            await db.SaveChangesAsync();

            db.UserRoles.AddRange(
                new UserRole { UserId = superAdminId, RoleId = saRole.Id },
                new UserRole { UserId = facAStaffId, RoleId = execRole.Id },
                new UserRole { UserId = clientAUserId, RoleId = clientRole.Id });

            db.RolePermissions.AddRange(
                new RolePermission { RoleId = execRole.Id, PermissionKey = Permissions.Billing.View, AccessLevel = AccessLevel.Read },
                new RolePermission { RoleId = execRole.Id, PermissionKey = Permissions.Billing.GenerateInvoices, AccessLevel = AccessLevel.Admin },
                new RolePermission { RoleId = clientRole.Id, PermissionKey = Permissions.Billing.View, AccessLevel = AccessLevel.Read });

            await db.SaveChangesAsync();
        }

        return new HttpFixture(app, app.GetTestClient(), clientAId, clientBId, facAId, facBId, leUsId, leNpId, jurUsId, jurNpId, superAdminId, facAStaffId, clientAUserId);
    }

    private static string MintJwt(Guid userId, UserType userType, Guid? clientId = null, Guid? facilityId = null, string[]? roles = null, string[]? permissions = null)
    {
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, userId.ToString()),
            new(ClaimTypes.NameIdentifier, userId.ToString()),
            new("user_type", userType.ToString())
        };
        if (clientId.HasValue) claims.Add(new Claim("tenant_id", clientId.Value.ToString()));
        if (facilityId.HasValue) claims.Add(new Claim("facility_id", facilityId.Value.ToString()));
        if (roles != null) foreach (var r in roles) claims.Add(new Claim(ClaimTypes.Role, r));
        if (permissions != null) foreach (var p in permissions) claims.Add(new Claim("permission", p));
        var creds = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtSecret)), SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(JwtIssuer, JwtAudience, claims, expires: DateTime.UtcNow.AddHours(1), signingCredentials: creds);
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private static HttpRequestMessage Authed(HttpMethod method, string url, string jwt, object? body = null)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
        if (body != null) req.Content = JsonContent.Create(body);
        return req;
    }

    [Fact]
    public async Task InvoicesAndPayments_Enforce_Authorization_And_TenantIsolation()
    {
        var fix = await BuildHttpFixtureAsync();
        await using var _ = fix.App;

        var adminJwt = MintJwt(fix.SuperAdminId, UserType.Staff, roles: [SystemRoles.SuperAdmin]);
        var facAStaffJwt = MintJwt(fix.FacAStaffId, UserType.Staff, facilityId: fix.FacAId, permissions: [Permissions.Billing.View, Permissions.Billing.GenerateInvoices]);
        var clientAJwt = MintJwt(fix.ClientAUserId, UserType.Client, clientId: fix.ClientAId, permissions: [Permissions.Billing.View]);

        var tFrom = new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc);
        var tTo = new DateTime(2026, 5, 31, 23, 59, 59, DateTimeKind.Utc);

        // Seed invoice for ClientA at FacA via BillingController
        var rc = await (await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/rate-cards", adminJwt, new { clientId = fix.ClientAId, rateCardCode = "RC-34A", name = "RC34A", currency = "USD" }))).Content.ReadFromJsonAsync<RateCardDto>();
        await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc!.Id}/activate", adminJwt));
        var sched = await (await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc.Id}/schedules", adminJwt, new { facilityId = fix.FacAId, effectiveFromUtc = tFrom, effectiveToUtc = tTo }))).Content.ReadFromJsonAsync<RateCardScheduleDto>();
        await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc.Id}/schedules/{sched!.Id}/lines", adminJwt, new { activityType = BillableActivityType.InboundReceiving, unitOfMeasure = "PALLET", rateModel = RateModelType.PerPallet, tierModel = PricingTierCalculationModel.FlatRate, baseRate = 100m }));
        await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc.Id}/schedules/{sched.Id}/activate", adminJwt));

        var period = await (await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/periods", adminJwt, new { clientId = fix.ClientAId, facilityId = fix.FacAId, periodCode = "2026-05-34A", name = "May 34A", startDateUtc = tFrom, endDateUtc = tTo }))).Content.ReadFromJsonAsync<BillingPeriodDto>();
        var act = await (await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/activities", adminJwt, new { clientId = fix.ClientAId, facilityId = fix.FacAId, activityType = BillableActivityType.InboundReceiving, sourceType = "ReceivingSession", sourceId = Guid.NewGuid(), sourceReference = "R34-1", quantity = 2m, unitOfMeasure = "PALLET", occurredAtUtc = tFrom.AddDays(5), idempotencyKey = "R34-ACT-1", billingPeriodId = period!.Id }))).Content.ReadFromJsonAsync<RecordBillableActivityResult>();
        await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/billing/activities/{act!.BillableActivityId}/rate", adminJwt));

        var runHttpResp = await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/runs", adminJwt, new { clientId = fix.ClientAId, billingPeriodId = period.Id, facilityId = fix.FacAId, legalEntityId = fix.LeUsId, taxJurisdictionId = fix.JurUsId }));
        var runBody = await runHttpResp.Content.ReadAsStringAsync();
        Assert.True(runHttpResp.IsSuccessStatusCode, $"BillingRun failed: {runHttpResp.StatusCode} {runBody}");
        var runRes = System.Text.Json.JsonSerializer.Deserialize<BillingRunResult>(runBody, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        var invId = runRes!.InvoiceSummaries[0].InvoiceId;

        // Client user can read own invoices, blocked from cross-tenant & all mutations
        Assert.Equal(HttpStatusCode.OK, (await fix.Http.SendAsync(Authed(HttpMethod.Get, $"/api/v1/invoices?clientId={fix.ClientAId}", clientAJwt))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await fix.Http.SendAsync(Authed(HttpMethod.Get, $"/api/v1/invoices?clientId={fix.ClientBId}", clientAJwt))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/invoices/{invId}/approve", clientAJwt))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/payments", clientAJwt, new { clientId = fix.ClientAId, paymentReference = "PAY-NO", totalAmount = 100m, paymentMethod = PaymentMethod.Ach }))).StatusCode);

        // FacA Staff can approve & issue FacA invoice, but blocked from client-wide payment recording
        Assert.Equal(HttpStatusCode.OK, (await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/invoices/{invId}/approve", facAStaffJwt))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/invoices/{invId}/issue", facAStaffJwt))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/payments", facAStaffJwt, new { clientId = fix.ClientAId, paymentReference = "PAY-FAC-NO", totalAmount = 100m, paymentMethod = PaymentMethod.Ach }))).StatusCode);

        // SuperAdmin records idempotent payment, allocates, reads statement, and reverses
        var payResp = await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/payments", adminJwt, new { clientId = fix.ClientAId, paymentReference = "WIRE-34-01", totalAmount = 216.50m, paymentMethod = PaymentMethod.WireTransfer, currency = "USD", idempotencyKey = "PAY-IDEM-34" }));
        Assert.Equal(HttpStatusCode.Created, payResp.StatusCode);
        var payDto = await payResp.Content.ReadFromJsonAsync<CustomerPaymentDto>();

        var payDupResp = await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/payments", adminJwt, new { clientId = fix.ClientAId, paymentReference = "WIRE-34-01", totalAmount = 216.50m, paymentMethod = PaymentMethod.WireTransfer, currency = "USD", idempotencyKey = "PAY-IDEM-34" }));
        var payDupDto = await payDupResp.Content.ReadFromJsonAsync<CustomerPaymentDto>();
        Assert.Equal(payDto!.Id, payDupDto!.Id);

        var allocResp = await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/payments/{payDto.Id}/allocate", adminJwt, new { invoiceId = invId, amount = 216.50m, notes = "Full settlement" }));
        Assert.Equal(HttpStatusCode.OK, allocResp.StatusCode);

        var stmtResp = await fix.Http.SendAsync(Authed(HttpMethod.Get, $"/api/v1/payments/statements?clientId={fix.ClientAId}&currency=USD", clientAJwt));
        Assert.Equal(HttpStatusCode.OK, stmtResp.StatusCode);
        var stmt = await stmtResp.Content.ReadFromJsonAsync<CustomerStatementDto>();
        Assert.Equal(0m, stmt!.Aging.TotalOutstanding);

        var revResp = await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/payments/{payDto.Id}/reverse", adminJwt, new { reason = "NSF return" }));
        Assert.Equal(HttpStatusCode.OK, revResp.StatusCode);
        var invAfterRev = await (await fix.Http.SendAsync(Authed(HttpMethod.Get, $"/api/v1/invoices/{invId}", adminJwt))).Content.ReadFromJsonAsync<InvoiceDto>();
        Assert.Equal(216.50m, invAfterRev!.OutstandingBalance);
    }

    [Fact]
    public async Task Nepal_And_US_LockedSequencing_And_CbmsImmutability()
    {
        var fix = await BuildHttpFixtureAsync();
        await using var _ = fix.App;

        var adminJwt = MintJwt(fix.SuperAdminId, UserType.Staff, roles: [SystemRoles.SuperAdmin]);
        var tFrom = new DateTime(2026, 7, 17, 0, 0, 0, DateTimeKind.Utc);
        var tTo = new DateTime(2026, 8, 16, 23, 59, 59, DateTimeKind.Utc);
        Guid npClientId;
        using (var sc = fix.App.Services.CreateScope())
        {
            var db = sc.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            npClientId = (await db.Clients.AsNoTracking().FirstAsync(c => c.AccountCode == "CLINP34")).Id;
        }

        var rcNp = await (await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/rate-cards", adminJwt, new { clientId = npClientId, rateCardCode = "RC-NP34", name = "NP", currency = "NPR" }))).Content.ReadFromJsonAsync<RateCardDto>();
        await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rcNp!.Id}/activate", adminJwt));
        var schedNp = await (await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rcNp.Id}/schedules", adminJwt, new { facilityId = fix.FacBId, effectiveFromUtc = tFrom, effectiveToUtc = tTo }))).Content.ReadFromJsonAsync<RateCardScheduleDto>();
        await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rcNp.Id}/schedules/{schedNp!.Id}/lines", adminJwt, new { activityType = BillableActivityType.InboundReceiving, unitOfMeasure = "PALLET", rateModel = RateModelType.PerPallet, tierModel = PricingTierCalculationModel.FlatRate, baseRate = 1000m }));
        await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rcNp.Id}/schedules/{schedNp.Id}/activate", adminJwt));

        var periodNp = await (await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/periods", adminJwt, new { clientId = npClientId, facilityId = fix.FacBId, periodCode = "2083-04-NP", name = "Shrawan 2083", startDateUtc = tFrom, endDateUtc = tTo }))).Content.ReadFromJsonAsync<BillingPeriodDto>();
        var actNp = await (await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/activities", adminJwt, new { clientId = npClientId, facilityId = fix.FacBId, activityType = BillableActivityType.InboundReceiving, sourceType = "ReceivingSession", sourceId = Guid.NewGuid(), sourceReference = "RNP-1", quantity = 1m, unitOfMeasure = "PALLET", occurredAtUtc = tFrom.AddDays(2), idempotencyKey = "NP-ACT-34", billingPeriodId = periodNp!.Id }))).Content.ReadFromJsonAsync<RecordBillableActivityResult>();
        var rateNpResp = await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/billing/activities/{actNp!.BillableActivityId}/rate", adminJwt));
        Assert.True(rateNpResp.IsSuccessStatusCode, $"NP Rate failed: {rateNpResp.StatusCode} {await rateNpResp.Content.ReadAsStringAsync()}");

        var runNpHttp = await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/runs", adminJwt, new { clientId = npClientId, billingPeriodId = periodNp.Id, facilityId = fix.FacBId, legalEntityId = fix.LeNpId, taxJurisdictionId = fix.JurNpId }));
        var runNpBody = await runNpHttp.Content.ReadAsStringAsync();
        Assert.True(runNpHttp.IsSuccessStatusCode, $"NP BillingRun failed: {runNpHttp.StatusCode} {runNpBody}");
        var runNp = System.Text.Json.JsonSerializer.Deserialize<BillingRunResult>(runNpBody, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        var npInv = runNp!.InvoiceSummaries[0];
        Assert.StartsWith("INV-2083/84-CLINP34-", npInv.InvoiceNumber);
        Assert.Equal(130m, npInv.TaxAmount);
        Assert.Equal(1130m, npInv.TotalAmount);

        await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/invoices/{npInv.InvoiceId}/approve", adminJwt));
        await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/invoices/{npInv.InvoiceId}/issue", adminJwt));

        // Issued CBMS-mandated NP invoice cannot be voided -> must use CreditNote
        var voidResp = await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/invoices/{npInv.InvoiceId}/void", adminJwt, new { reason = "Attempted void" }));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, voidResp.StatusCode);

        var cnResp = await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/invoices/{npInv.InvoiceId}/credit-notes", adminJwt, new
        {
            reason = "Damaged goods credit",
            issueDate = tFrom.AddDays(5),
            lines = new[] { new { description = "Adjustment", quantity = 1m, unitPrice = 100m, totalAmount = 100m } }
        }));
        Assert.Equal(HttpStatusCode.Created, cnResp.StatusCode);
        var cnDto = await cnResp.Content.ReadFromJsonAsync<CreditNoteDto>();
        Assert.StartsWith("CRN-2083/84-CLINP34-", cnDto!.CreditNoteNumber);
    }

    [Fact]
    public async Task R01_FinancialAuthorization_CreditNoteListing_Application_Payments_And_ReplacementBoundaries()
    {
        var fix = await BuildHttpFixtureAsync();
        await using var _ = fix.App;

        var adminJwt = MintJwt(fix.SuperAdminId, UserType.Staff, roles: [SystemRoles.SuperAdmin]);
        var facAStaffJwt = MintJwt(fix.FacAStaffId, UserType.Staff, facilityId: fix.FacAId, permissions: [Permissions.Billing.View, Permissions.Billing.GenerateInvoices]);
        var clientAJwt = MintJwt(fix.ClientAUserId, UserType.Client, clientId: fix.ClientAId, permissions: [Permissions.Billing.View]);

        Guid invFacAId, invFacBId, invClientWideId, invClientBId, cnFacAId, cnFacBId, cnClientWideId, dspClientWideId, paymentId;
        using (var sc = fix.App.Services.CreateScope())
        {
            var db = sc.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            // Assign ClientA to FacB as well (ClientA now spans FacA and FacB)
            db.ClientFacilityAccesses.Add(new ClientFacilityAccess { ClientId = fix.ClientAId, FacilityId = fix.FacBId, Status = FacilityAccessStatus.Active });

            var invFacA = Invoice.Create(fix.ClientAId, Guid.NewGuid(), "INV-R01-A", new DateTime(2026, 7, 20), 30, "USD", fix.FacAId);
            invFacA.AddLine(InvoiceLine.Create(1, InvoiceChargeCategory.Storage, "FacA", 1, "UNIT", 100m, 100m));
            invFacA.Approve(fix.SuperAdminId);
            invFacA.Issue(fix.SuperAdminId);

            var invFacB = Invoice.Create(fix.ClientAId, Guid.NewGuid(), "INV-R01-B", new DateTime(2026, 7, 20), 30, "USD", fix.FacBId);
            invFacB.AddLine(InvoiceLine.Create(1, InvoiceChargeCategory.Storage, "FacB", 1, "UNIT", 100m, 100m));
            invFacB.Approve(fix.SuperAdminId);
            invFacB.Issue(fix.SuperAdminId);

            var invWide = Invoice.Create(fix.ClientAId, Guid.NewGuid(), "INV-R01-WIDE", new DateTime(2026, 7, 20), 30, "USD", facilityId: null);
            invWide.AddLine(InvoiceLine.Create(1, InvoiceChargeCategory.Storage, "Wide", 1, "UNIT", 100m, 100m));
            invWide.Approve(fix.SuperAdminId);
            invWide.Issue(fix.SuperAdminId);

            var invOtherClient = Invoice.Create(fix.ClientBId, Guid.NewGuid(), "INV-R01-CLIB", new DateTime(2026, 7, 20), 30, "USD", fix.FacAId);
            invOtherClient.AddLine(InvoiceLine.Create(1, InvoiceChargeCategory.Storage, "CliB", 1, "UNIT", 100m, 100m));
            invOtherClient.Approve(fix.SuperAdminId);
            invOtherClient.Issue(fix.SuperAdminId);

            var cnA = CreditNote.Create(fix.ClientAId, invFacA.Id, "CRN-R01-A", new DateTime(2026, 7, 20), "USD", "Adj A");
            cnA.AddLine(CreditNoteLine.Create(1, "A", 1, 25m, 25m));
            cnA.Issue();

            var cnB = CreditNote.Create(fix.ClientAId, invFacB.Id, "CRN-R01-B", new DateTime(2026, 7, 21), "USD", "Adj B");
            cnB.AddLine(CreditNoteLine.Create(1, "B", 1, 25m, 25m));
            cnB.Issue();

            var cnWide = CreditNote.Create(fix.ClientAId, invWide.Id, "CRN-R01-WIDE", new DateTime(2026, 7, 21), "USD", "Adj Wide");
            cnWide.AddLine(CreditNoteLine.Create(1, "Wide", 1, 20m, 20m));
            cnWide.Issue();

            var dspWide = InvoiceDispute.Create(fix.ClientAId, invWide.Id, "DSP-INV-R01-WIDE-01", 20m, DisputeReasonCode.PricingError, "Wide dispute", fix.SuperAdminId);

            var pay = CustomerPayment.Create(fix.ClientAId, "PAY-R01-1", 50m, PaymentMethod.Ach, new DateTime(2026, 7, 20), "USD");

            db.Invoices.AddRange(invFacA, invFacB, invWide, invOtherClient);
            db.CreditNotes.AddRange(cnA, cnB, cnWide);
            db.InvoiceDisputes.Add(dspWide);
            db.CustomerPayments.Add(pay);
            await db.SaveChangesAsync();

            invFacAId = invFacA.Id;
            invFacBId = invFacB.Id;
            invClientWideId = invWide.Id;
            invClientBId = invOtherClient.Id;
            cnFacAId = cnA.Id;
            cnFacBId = cnB.Id;
            cnClientWideId = cnWide.Id;
            dspClientWideId = dspWide.Id;
            paymentId = pay.Id;
        }

        // 1. Credit-note listing enforces ScopedFacilityId BEFORE pagination (pageSize=1, cnFacB is newer)
        var cnListResp = await fix.Http.SendAsync(Authed(HttpMethod.Get, $"/api/v1/invoices/credit-notes?clientId={fix.ClientAId}&page=1&pageSize=1", facAStaffJwt));
        Assert.Equal(HttpStatusCode.OK, cnListResp.StatusCode);
        var cnList = await cnListResp.Content.ReadFromJsonAsync<List<CreditNoteDto>>();
        Assert.Single(cnList!);
        Assert.Equal(cnFacAId, cnList![0].Id);

        // Foreign facility or client rejected
        Assert.Equal(HttpStatusCode.Forbidden, (await fix.Http.SendAsync(Authed(HttpMethod.Get, $"/api/v1/invoices/credit-notes?clientId={fix.ClientAId}&facilityId={fix.FacBId}", facAStaffJwt))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await fix.Http.SendAsync(Authed(HttpMethod.Get, $"/api/v1/invoices/credit-notes?clientId={fix.ClientBId}", facAStaffJwt))).StatusCode);

        // F01: Direct-ID and nested reads on client-wide (FacilityId == null) invoice, credit note, and dispute rejected for facility-scoped Staff, allowed for Client and SuperAdmin
        Assert.Equal(HttpStatusCode.Forbidden, (await fix.Http.SendAsync(Authed(HttpMethod.Get, $"/api/v1/invoices/{invClientWideId}", facAStaffJwt))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await fix.Http.SendAsync(Authed(HttpMethod.Get, $"/api/v1/invoices/credit-notes/{cnClientWideId}", facAStaffJwt))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await fix.Http.SendAsync(Authed(HttpMethod.Get, $"/api/v1/invoices/credit-notes?originalInvoiceId={invClientWideId}", facAStaffJwt))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await fix.Http.SendAsync(Authed(HttpMethod.Get, $"/api/v1/invoices/{invClientWideId}/disputes", facAStaffJwt))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await fix.Http.SendAsync(Authed(HttpMethod.Get, $"/api/v1/invoices/disputes/{dspClientWideId}", facAStaffJwt))).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await fix.Http.SendAsync(Authed(HttpMethod.Get, $"/api/v1/invoices/{invClientWideId}", clientAJwt))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await fix.Http.SendAsync(Authed(HttpMethod.Get, $"/api/v1/invoices/credit-notes/{cnClientWideId}", clientAJwt))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await fix.Http.SendAsync(Authed(HttpMethod.Get, $"/api/v1/invoices/disputes/{dspClientWideId}", clientAJwt))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await fix.Http.SendAsync(Authed(HttpMethod.Get, $"/api/v1/invoices/{invClientWideId}", adminJwt))).StatusCode);

        // 2. Credit-note application authorizes BOTH source and destination resources
        Assert.Equal(HttpStatusCode.Forbidden, (await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/invoices/credit-notes/{cnFacBId}/apply", facAStaffJwt, new { invoiceId = invFacAId, amount = 10m }))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/invoices/credit-notes/{cnFacAId}/apply", facAStaffJwt, new { invoiceId = invFacBId, amount = 10m }))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/invoices/credit-notes/{cnFacAId}/apply", facAStaffJwt, new { invoiceId = invClientWideId, amount = 10m }))).StatusCode);

        // 3. Facility-scoped Staff blocked from client-wide payment list, detail, statement, and allocation (even to FacA invoice)
        Assert.Equal(HttpStatusCode.Forbidden, (await fix.Http.SendAsync(Authed(HttpMethod.Get, $"/api/v1/payments?clientId={fix.ClientAId}", facAStaffJwt))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await fix.Http.SendAsync(Authed(HttpMethod.Get, $"/api/v1/payments/{paymentId}", facAStaffJwt))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await fix.Http.SendAsync(Authed(HttpMethod.Get, $"/api/v1/payments/statements?clientId={fix.ClientAId}&currency=USD", facAStaffJwt))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/payments/{paymentId}/allocate", facAStaffJwt, new { invoiceId = invFacAId, amount = 10m }))).StatusCode);

        // Client account can read own payments and statement, blocked from ClientB
        Assert.Equal(HttpStatusCode.OK, (await fix.Http.SendAsync(Authed(HttpMethod.Get, $"/api/v1/payments?clientId={fix.ClientAId}", clientAJwt))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await fix.Http.SendAsync(Authed(HttpMethod.Get, $"/api/v1/payments/{paymentId}", clientAJwt))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await fix.Http.SendAsync(Authed(HttpMethod.Get, $"/api/v1/payments?clientId={fix.ClientBId}", clientAJwt))).StatusCode);

        // 4. Replacement invoice boundaries (both HTTP and direct service layer)
        Assert.Equal(HttpStatusCode.Forbidden, (await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/invoices/{invFacAId}/void", facAStaffJwt, new { reason = "Cross fac", replacementInvoiceId = invFacBId }))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/invoices/{invFacAId}/void", adminJwt, new { reason = "Cross tenant", replacementInvoiceId = invClientBId }))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/invoices/{invFacAId}/void", adminJwt, new { reason = "Cross fac SA", replacementInvoiceId = invFacBId }))).StatusCode);

        using (var scVerify = fix.App.Services.CreateScope())
        {
            scVerify.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(fix.ClientAId);
            var invSvc = scVerify.ServiceProvider.GetRequiredService<IInvoiceService>();
            var exFac = await Assert.ThrowsAsync<Warehouse3PL.Domain.Exceptions.DomainException>(() =>
                invSvc.VoidInvoiceAsync(invFacAId, fix.SuperAdminId, "Direct svc cross-fac", invFacBId));
            Assert.Equal("REPLACEMENT_INVOICE_FACILITY_MISMATCH", exFac.Code);

            var db = scVerify.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var payCheck = await db.CustomerPayments.AsNoTracking().SingleAsync(p => p.Id == paymentId);
            Assert.Equal(0m, payCheck.AllocatedAmount);
            Assert.Equal(50m, payCheck.UnallocatedAmount);
        }
    }

    [Fact]
    public async Task R03_FiscalSequencing_Boundaries_CatalogFailures_MultiCountry_And_MultiLegalEntity()
    {
        var fix = await BuildHttpFixtureAsync();
        await using var _ = fix.App;

        var clock = (TestClock)fix.App.Services.GetRequiredService<IDateTimeProvider>();
        var adminJwt = MintJwt(fix.SuperAdminId, UserType.Staff, roles: [SystemRoles.SuperAdmin]);

        Guid clientMultiId, leUs2Id, facUs2Id;
        using (var sc = fix.App.Services.CreateScope())
        {
            var db = sc.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            // Add Ashadh 2083 (2026-06-15 .. 2026-07-16 -> BS 2082/83) so we can test Shrawan 1 boundary
            db.BikramSambatCalendarMonths.Add(BikramSambatCalendarMonth.Create(
                2083, 3, "Ashadh", "आषाढ", 32, new DateOnly(2026, 6, 15), new DateOnly(2026, 7, 16), "Nepal Gazette 2083"));

            var leUs2 = LegalEntity.Create("LE-US34-B", "US 3PL West LLC", null, "US", TaxIdentifierType.EIN, "12-9999999", "200 West St", null, "Seattle", "WA", "98101", false, null, "USD");
            db.LegalEntities.Add(leUs2);
            leUs2Id = leUs2.Id;

            var facUs2 = new Facility { FacilityCode = "FAC-US2", Name = "West Hub", CountryCode = "US", Timezone = "America/New_York", DefaultLegalEntityId = leUs2.Id, DefaultCurrencyCode = "USD", IsActive = true };
            db.Facilities.Add(facUs2);
            facUs2Id = facUs2.Id;

            var cliMulti = new Client { AccountCode = "CLIMUL", NormalizedAccountCode = "CLIMUL", CompanyName = "Multi Client", Currency = "USD", Status = ClientStatus.Active, BillingAddressLine1 = "1 Multi Way", BillingCity = "Chicago", BillingCountryCode = "US" };
            db.Clients.Add(cliMulti);
            clientMultiId = cliMulti.Id;

            var t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            db.TaxRateRules.Add(TaxRateRule.Create(fix.JurUsId, leUs2.Id, "US-STD34-B", "US Sales Tax B", TaxType.SalesTax, TaxExemptionStatus.Taxable, TaxCalculationBasis.NetAmount, 8.25m, null, t0, null, "Ref"));
            db.ClientTaxProfiles.AddRange(
                ClientTaxProfile.Create(cliMulti.Id, fix.JurUsId, "US", TaxIdentifierType.EIN, "98-2222222", TaxExemptionStatus.Taxable, null, null, t0, null, true),
                ClientTaxProfile.Create(cliMulti.Id, fix.JurNpId, "NP", TaxIdentifierType.VAT, "300222222", TaxExemptionStatus.Taxable, null, null, t0, null, true));

            await db.SaveChangesAsync();
        }

        // 1. Nepal Shrawan 1 UTC+05:45 boundary (2026-07-16T18:14Z -> 2082/83; 2026-07-16T18:15Z -> 2083/84)
        using (var sc = fix.App.Services.CreateScope())
        {
            var db = sc.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var beforeShrawan = await InvoiceSequenceFiscalResolver.ResolveAsync(db, "NP", fix.LeNpId, new DateTime(2026, 7, 16, 18, 14, 0, DateTimeKind.Utc));
            Assert.Equal(2082, beforeShrawan.FiscalYear);
            Assert.Equal("2082/83", beforeShrawan.FiscalYearLabel);
            Assert.Equal(new DateTime(2026, 7, 16), beforeShrawan.AuthoritativeDate);

            var atShrawan = await InvoiceSequenceFiscalResolver.ResolveAsync(db, "NP", fix.LeNpId, new DateTime(2026, 7, 16, 18, 15, 0, DateTimeKind.Utc));
            Assert.Equal(2083, atShrawan.FiscalYear);
            Assert.Equal("2083/84", atShrawan.FiscalYearLabel);
            Assert.Equal(new DateTime(2026, 7, 17), atShrawan.AuthoritativeDate);

            // Gregorian America/New_York boundary (2027-01-01T04:59Z -> 2026; 2027-01-01T05:00Z -> 2027)
            var beforeNy = await InvoiceSequenceFiscalResolver.ResolveAsync(db, "US", fix.LeUsId, new DateTime(2027, 1, 1, 4, 59, 0, DateTimeKind.Utc));
            Assert.Equal(2026, beforeNy.FiscalYear);
            var atNy = await InvoiceSequenceFiscalResolver.ResolveAsync(db, "US", fix.LeUsId, new DateTime(2027, 1, 1, 5, 0, 0, DateTimeKind.Utc));
            Assert.Equal(2027, atNy.FiscalYear);

            // Incomplete NP calendar fails closed (no silent Gregorian fallback)
            var exIncomplete = await Assert.ThrowsAsync<Warehouse3PL.Domain.Exceptions.DomainException>(() =>
                InvoiceSequenceFiscalResolver.ResolveAsync(db, "NP", fix.LeNpId, new DateTime(2026, 9, 1, 12, 0, 0, DateTimeKind.Utc)));
            Assert.Equal("BS_CALENDAR_MISSING", exIncomplete.Code);
        }

        // 2. Empty NP calendar also fails closed (no silent Gregorian fallback in production path)
        using (var scEmpty = fix.App.Services.CreateScope())
        {
            var db = scEmpty.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var allMonths = await db.BikramSambatCalendarMonths.ToListAsync();
            db.BikramSambatCalendarMonths.RemoveRange(allMonths);
            await db.SaveChangesAsync();

            var exEmpty = await Assert.ThrowsAsync<Warehouse3PL.Domain.Exceptions.DomainException>(() =>
                InvoiceSequenceFiscalResolver.ResolveAsync(db, "NP", fix.LeNpId, new DateTime(2026, 7, 20, 12, 0, 0, DateTimeKind.Utc)));
            Assert.Equal("BS_CALENDAR_MISSING", exEmpty.Code);

            // Restore months for remaining tests
            db.BikramSambatCalendarMonths.AddRange(
                BikramSambatCalendarMonth.Create(2083, 3, "Ashadh", "आषाढ", 32, new DateOnly(2026, 6, 15), new DateOnly(2026, 7, 16), "Nepal Gazette 2083"),
                BikramSambatCalendarMonth.Create(2083, 4, "Shrawan", "श्रावण", 32, new DateOnly(2026, 7, 17), new DateOnly(2026, 8, 17), "Nepal Gazette 2083"));
            await db.SaveChangesAsync();
        }

        // 3. Multi-facility, multi-country (FacA US + FacB NP) AND multi-legal-entity (FacUs2 LE_US2) for same client
        clock.UtcNow = new DateTime(2026, 7, 20, 12, 0, 0, DateTimeKind.Utc);
        var pFrom = new DateTime(2026, 7, 17, 0, 0, 0, DateTimeKind.Utc);
        var pTo = new DateTime(2026, 8, 16, 23, 59, 59, DateTimeKind.Utc);

        var periodMulti = await (await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/periods", adminJwt, new { clientId = clientMultiId, periodCode = "2026-MULTI", name = "Multi Country", startDateUtc = pFrom, endDateUtc = pTo }))).Content.ReadFromJsonAsync<BillingPeriodDto>();

        using (var sc = fix.App.Services.CreateScope())
        {
            var db = sc.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var actUs1 = BillableActivity.Create(clientMultiId, fix.FacAId, BillableActivityType.InboundReceiving, "Rec", Guid.NewGuid(), "R-US1", 1m, "PALLET", pFrom.AddDays(1), "K-MUL-US1", "S1", periodMulti!.Id);
            actUs1.Rate(100m, 100m, "USD");
            var actUs2 = BillableActivity.Create(clientMultiId, facUs2Id, BillableActivityType.InboundReceiving, "Rec", Guid.NewGuid(), "R-US2", 1m, "PALLET", pFrom.AddDays(1), "K-MUL-US2", "S2", periodMulti.Id);
            actUs2.Rate(200m, 200m, "USD");
            var actNp = BillableActivity.Create(clientMultiId, fix.FacBId, BillableActivityType.InboundReceiving, "Rec", Guid.NewGuid(), "R-NP1", 1m, "PALLET", pFrom.AddDays(1), "K-MUL-NP1", "S3", periodMulti.Id);
            actNp.Rate(300m, 300m, "NPR");
            db.BillableActivities.AddRange(actUs1, actUs2, actNp);
            await db.SaveChangesAsync();
        }

        // Preview (DryRun) matches committed invoice numbers and mutates zero sequences
        var dryRunHttp = await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/runs", adminJwt, new { clientId = clientMultiId, billingPeriodId = periodMulti!.Id, dryRun = true, consolidateByFacility = false }));
        var dryRunBody = await dryRunHttp.Content.ReadAsStringAsync();
        Assert.True(dryRunHttp.IsSuccessStatusCode, $"R03 DryRun failed: {dryRunHttp.StatusCode} {dryRunBody}");
        var dryRun = System.Text.Json.JsonSerializer.Deserialize<BillingRunResult>(dryRunBody, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        using (var scCheck = fix.App.Services.CreateScope())
        {
            var db = scCheck.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.Empty(await db.InvoiceSequences.IgnoreQueryFilters().Where(s => s.ClientId == clientMultiId).ToListAsync());
        }

        var commitRunHttp = await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/runs", adminJwt, new { clientId = clientMultiId, billingPeriodId = periodMulti.Id, dryRun = false, consolidateByFacility = false }));
        var commitRunBody = await commitRunHttp.Content.ReadAsStringAsync();
        Assert.True(commitRunHttp.IsSuccessStatusCode, $"R03 CommitRun failed: {commitRunHttp.StatusCode} {commitRunBody}");
        var commitRun = System.Text.Json.JsonSerializer.Deserialize<BillingRunResult>(commitRunBody, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Assert.Equal(3, commitRun!.InvoiceSummaries.Count);
        Assert.Equal(
            dryRun!.InvoiceSummaries.Select(s => s.InvoiceNumber).OrderBy(x => x),
            commitRun.InvoiceSummaries.Select(s => s.InvoiceNumber).OrderBy(x => x));
        Assert.Contains(commitRun.InvoiceSummaries, s => s.FacilityId == fix.FacBId && s.InvoiceNumber.StartsWith("INV-2083/84-CLIMUL-", StringComparison.Ordinal));
        Assert.Equal(2, commitRun.InvoiceSummaries.Count(s => (s.FacilityId == fix.FacAId || s.FacilityId == facUs2Id) && s.InvoiceNumber.StartsWith("INV-2026-CLIMUL-", StringComparison.Ordinal)));

        // Failed committed execution (mixed LE consolidated) leaves sequence counters untouched and zero partial invoices
        var periodFail = await (await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/periods", adminJwt, new { clientId = clientMultiId, periodCode = "2026-FAIL", name = "Fail Period", startDateUtc = pFrom.AddMonths(1), endDateUtc = pTo.AddMonths(1) }))).Content.ReadFromJsonAsync<BillingPeriodDto>();
        using (var scFailSeed = fix.App.Services.CreateScope())
        {
            var db = scFailSeed.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var f1 = BillableActivity.Create(clientMultiId, fix.FacAId, BillableActivityType.InboundReceiving, "Rec", Guid.NewGuid(), "R-F1", 1m, "PALLET", pFrom.AddMonths(1).AddDays(1), "K-FAIL-1", "S1", periodFail!.Id);
            f1.Rate(100m, 100m, "USD");
            var f2 = BillableActivity.Create(clientMultiId, facUs2Id, BillableActivityType.InboundReceiving, "Rec", Guid.NewGuid(), "R-F2", 1m, "PALLET", pFrom.AddMonths(1).AddDays(1), "K-FAIL-2", "S2", periodFail.Id);
            f2.Rate(100m, 100m, "USD");
            db.BillableActivities.AddRange(f1, f2);
            await db.SaveChangesAsync();
        }
        var failResp = await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/runs", adminJwt, new { clientId = clientMultiId, billingPeriodId = periodFail!.Id, dryRun = false, consolidateByFacility = true }));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, failResp.StatusCode);
        using (var scAfterFail = fix.App.Services.CreateScope())
        {
            var db = scAfterFail.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            Assert.Empty(await db.Invoices.IgnoreQueryFilters().Where(i => i.BillingPeriodId == periodFail.Id).ToListAsync());
            var seqs = await db.InvoiceSequences.IgnoreQueryFilters().Where(s => s.ClientId == clientMultiId).ToListAsync();
            Assert.Equal(3, seqs.Count);
            Assert.All(seqs, s => Assert.Equal(1, s.LastSequenceNumber));
        }
    }

    [Fact]
    public async Task F02_And_F03_CreditLegalEntityCompatibility_VoidCreditGuard_AutoAllocateIdempotency_And_LegacySequenceContinuity()
    {
        var fix = await BuildHttpFixtureAsync();
        await using var _ = fix.App;

        Guid le2Id, invLe1Id, invLe2Id, cnLe1Id;
        using (var sc = fix.App.Services.CreateScope())
        {
            sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(fix.ClientAId);
            var db = sc.ServiceProvider.GetRequiredService<ApplicationDbContext>();

            var le2 = LegalEntity.Create("LE-US34-F02", "US Second LE", null, "US", TaxIdentifierType.EIN, "12-8888888", "200 Oak", null, "Dallas", "TX", "75201", false, null, "USD");
            db.LegalEntities.Add(le2);
            le2Id = le2.Id;

            var inv1 = Invoice.Create(fix.ClientAId, Guid.NewGuid(), "INV-2026-CLIA34-000001", new DateTime(2026, 7, 20, 0, 0, 0, DateTimeKind.Utc), 30, "USD", fix.FacAId);
            inv1.LegalEntityId = fix.LeUsId;
            inv1.AddLine(InvoiceLine.Create(1, InvoiceChargeCategory.Storage, "S1", 1, "UNIT", 100m, 100m));
            inv1.Approve(fix.SuperAdminId);
            inv1.Issue(fix.SuperAdminId);

            var inv2 = Invoice.Create(fix.ClientAId, Guid.NewGuid(), "INV-2026-CLIA34-000001", new DateTime(2026, 7, 20, 0, 0, 0, DateTimeKind.Utc), 30, "USD", fix.FacAId);
            inv2.LegalEntityId = le2Id;
            inv2.AddLine(InvoiceLine.Create(1, InvoiceChargeCategory.Storage, "S2", 1, "UNIT", 100m, 100m));
            inv2.Approve(fix.SuperAdminId);
            inv2.Issue(fix.SuperAdminId);

            var cn1 = CreditNote.Create(fix.ClientAId, inv1.Id, "CRN-2026-CLIA34-000001", new DateTime(2026, 7, 20, 0, 0, 0, DateTimeKind.Utc), "USD", "LE1 CN", legalEntityId: fix.LeUsId);
            cn1.AddLine(CreditNoteLine.Create(1, "Adj", 1, 25m, 25m));
            cn1.Issue();

            // Seed legacy NULL-LE sequence at 5 for ClientA (simulating pre-MDM-3.4 sequence continuity)
            var legacySeq = InvoiceSequence.Create(fix.ClientAId, 2026, "INV", "2026", null, null);
            legacySeq.LastSequenceNumber = 5;

            db.Invoices.AddRange(inv1, inv2);
            db.CreditNotes.Add(cn1);
            db.InvoiceSequences.Add(legacySeq);
            await db.SaveChangesAsync();

            invLe1Id = inv1.Id;
            invLe2Id = inv2.Id;
            cnLe1Id = cn1.Id;
        }

        using (var sc = fix.App.Services.CreateScope())
        {
            sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(fix.ClientAId);
            var db = sc.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var invSvc = sc.ServiceProvider.GetRequiredService<IInvoiceService>();
            var arSvc = sc.ServiceProvider.GetRequiredService<IAccountsReceivableService>();

            // F02: Cross-LegalEntity CreditNote application rejected
            var exLe = await Assert.ThrowsAsync<Warehouse3PL.Domain.Exceptions.DomainException>(() =>
                invSvc.ApplyCreditNoteToInvoiceAsync(cnLe1Id, invLe2Id, 10m));
            Assert.Equal("CREDIT_NOTE_LEGAL_ENTITY_MISMATCH", exLe.Code);

            // F02: Same-LegalEntity CreditNote application succeeds, then VoidInvoiceAsync is blocked while CreditedAmount > 0
            await invSvc.ApplyCreditNoteToInvoiceAsync(cnLe1Id, invLe1Id, 10m);
            await Assert.ThrowsAsync<Warehouse3PL.Domain.Exceptions.InvalidDomainStateException>(() =>
                invSvc.VoidInvoiceAsync(invLe1Id, fix.SuperAdminId, "Attempt void after partial credit"));

            // F02: Conflicting AutoAllocate instructions with identical IdempotencyKey rejected (even when no open invoices match)
            await arSvc.RecordPaymentAsync(new RecordCustomerPaymentRequest(
                fix.ClientAId, "PAY-AUTO-1", 50m, PaymentMethod.Ach, Currency: "EUR", AutoAllocate: true, IdempotencyKey: "IDEM-AUTO-1"));
            var exAuto = await Assert.ThrowsAsync<Warehouse3PL.Domain.Exceptions.ConcurrencyException>(() =>
                arSvc.RecordPaymentAsync(new RecordCustomerPaymentRequest(
                    fix.ClientAId, "PAY-AUTO-1", 50m, PaymentMethod.Ach, Currency: "EUR", AutoAllocate: false, IdempotencyKey: "IDEM-AUTO-1")));
            Assert.Equal("PAYMENT_IDEMPOTENCY_CONFLICT", exAuto.Code);

            // F03: Historical sequence continuity — DryRun & Commit for LE1 continue at 000006 (not 000001!)
            var previewLe1 = await InvoiceSequenceAllocator.PreviewNumbersAsync(
                db, fix.ClientAId, 2026, "INV", "CLIA34", 1, CancellationToken.None, "2026", "US", fix.LeUsId);
            Assert.Equal("INV-2026-CLIA34-000006", previewLe1[0]);

            // Genuinely new LE3 (0 existing docs) starts independently at 000001
            var le3Id = Guid.NewGuid();
            var previewLe3 = await InvoiceSequenceAllocator.PreviewNumbersAsync(
                db, fix.ClientAId, 2026, "INV", "CLIA34", 1, CancellationToken.None, "2026", "US", le3Id);
            Assert.Equal("INV-2026-CLIA34-000001", previewLe3[0]);
        }
    }
}
