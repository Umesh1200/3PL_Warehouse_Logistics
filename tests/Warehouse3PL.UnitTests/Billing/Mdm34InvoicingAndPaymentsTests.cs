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
}
