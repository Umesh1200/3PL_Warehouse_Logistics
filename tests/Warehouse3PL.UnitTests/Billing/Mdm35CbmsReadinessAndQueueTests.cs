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
using Warehouse3PL.Domain.Exceptions;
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

public class Mdm35CbmsReadinessAndQueueTests
{
    private const string JwtSecret = "UnitTestSecretKeyForMdm35CbmsReadinessAndQueueTests_1234567890!";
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

    private sealed record Fixture(
        WebApplication App,
        HttpClient Http,
        Guid ClientNpId,
        Guid ClientUsId,
        Guid FacNpId,
        Guid FacUsId,
        Guid LeNpId,
        Guid LeUsId,
        Guid JurNpId,
        Guid JurUsId,
        Guid SuperAdminId,
        Guid FacNpStaffId,
        Guid FacUsStaffId,
        Guid ClientNpUserId);

    private static async Task<Fixture> BuildFixtureAsync(string? iroPermitRef = "IRD-CBMS-PERMIT-2083")
    {
        var dbName = $"mdm35-{Guid.NewGuid():N}";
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
        builder.Services.AddScoped<ICbmsQueueService, CbmsQueueService>();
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
        builder.Services.AddControllers().AddApplicationPart(typeof(Warehouse3PL.WebApi.Controllers.CbmsQueueController).Assembly);

        var app = builder.Build();
        app.UseMiddleware<ExceptionHandlingMiddleware>();
        app.UseAuthentication();
        app.UseAuthenticatedTenantResolution();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();

        var t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        Guid clientNpId, clientUsId, facNpId, facUsId, leNpId, leUsId, jurNpId, jurUsId, superAdminId, facNpStaffId, facUsStaffId, clientNpUserId;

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

            var leNp = LegalEntity.Create("LE-NP35", "Nepal 3PL Pvt Ltd", null, "NP", TaxIdentifierType.PAN, "600123456", "Tripureshwor", null, "Kathmandu", "Bagmati", "44600", true, iroPermitRef, "NPR");
            var leUs = LegalEntity.Create("LE-US35", "US 3PL LLC", null, "US", TaxIdentifierType.EIN, "12-3456789", "100 Main St", null, "Chicago", "IL", "60601", false, null, "USD");
            db.LegalEntities.AddRange(leNp, leUs);
            leNpId = leNp.Id;
            leUsId = leUs.Id;

            var facNp = new Facility { FacilityCode = "FAC-NP35", Name = "Kathmandu Hub", CountryCode = "NP", Timezone = "Asia/Kathmandu", DefaultLegalEntityId = leNp.Id, DefaultCurrencyCode = "NPR", IsActive = true };
            var facUs = new Facility { FacilityCode = "FAC-US35", Name = "Chicago Hub", CountryCode = "US", Timezone = "America/Chicago", DefaultLegalEntityId = leUs.Id, DefaultCurrencyCode = "USD", IsActive = true };
            db.Facilities.AddRange(facNp, facUs);
            facNpId = facNp.Id;
            facUsId = facUs.Id;

            var cliNp = new Client { AccountCode = "CLINP35", NormalizedAccountCode = "CLINP35", CompanyName = "Nepal Client", Currency = "NPR", Status = ClientStatus.Active, BillingAddressLine1 = "New Road", BillingCity = "Kathmandu", BillingCountryCode = "NP" };
            var cliUs = new Client { AccountCode = "CLIUS35", NormalizedAccountCode = "CLIUS35", CompanyName = "US Client", Currency = "USD", Status = ClientStatus.Active, BillingAddressLine1 = "100 Main", BillingCity = "Chicago", BillingCountryCode = "US" };
            db.Clients.AddRange(cliNp, cliUs);
            clientNpId = cliNp.Id;
            clientUsId = cliUs.Id;

            var jurNp = TaxJurisdiction.Create("NP-IRD35", "Nepal IRD", "NP", null, TaxJurisdictionLevel.National, "IRD", "NPR");
            var jurUs = TaxJurisdiction.Create("US-IL35", "Illinois", "US", null, TaxJurisdictionLevel.StateOrProvince, "IDOR", "USD");
            db.TaxJurisdictions.AddRange(jurNp, jurUs);
            jurNpId = jurNp.Id;
            jurUsId = jurUs.Id;

            db.TaxRateRules.AddRange(
                TaxRateRule.Create(jurNp.Id, leNp.Id, "NP-VAT35", "Nepal VAT", TaxType.VAT, TaxExemptionStatus.Taxable, TaxCalculationBasis.NetAmount, 13.00m, null, t0, null, "IRD"),
                TaxRateRule.Create(jurUs.Id, leUs.Id, "US-TAX35", "US Sales Tax", TaxType.SalesTax, TaxExemptionStatus.Taxable, TaxCalculationBasis.NetAmount, 8.25m, null, t0, null, "IDOR"));

            db.ClientTaxProfiles.AddRange(
                ClientTaxProfile.Create(cliNp.Id, jurNp.Id, "NP", TaxIdentifierType.VAT, "300555666", TaxExemptionStatus.Taxable, null, null, t0, null, true),
                ClientTaxProfile.Create(cliUs.Id, jurUs.Id, "US", TaxIdentifierType.EIN, "98-5556666", TaxExemptionStatus.Taxable, null, null, t0, null, true));

            db.BikramSambatCalendarMonths.Add(BikramSambatCalendarMonth.Create(
                2083, 4, "Shrawan", "श्रावण", 32, new DateOnly(2026, 7, 17), new DateOnly(2026, 8, 17), "Nepal Gazette 2083"));

            var saRole = new Role { RoleName = SystemRoles.SuperAdmin };
            var execRole = new Role { RoleName = "BillingExec35" };
            var clientRole = new Role { RoleName = "ClientViewer35" };
            db.Roles.AddRange(saRole, execRole, clientRole);

            superAdminId = Guid.NewGuid();
            facNpStaffId = Guid.NewGuid();
            facUsStaffId = Guid.NewGuid();
            clientNpUserId = Guid.NewGuid();
            db.Users.AddRange(
                new User { Id = superAdminId, Email = "sa35@3pl.test", FirstName = "Super", LastName = "Admin", UserType = UserType.Staff, Status = UserStatus.Active },
                new User { Id = facNpStaffId, Email = "np35@3pl.test", FirstName = "NP", LastName = "Staff", UserType = UserType.Staff, Status = UserStatus.Active, AssignedFacilityId = facNp.Id },
                new User { Id = facUsStaffId, Email = "us35@3pl.test", FirstName = "US", LastName = "Staff", UserType = UserType.Staff, Status = UserStatus.Active, AssignedFacilityId = facUs.Id },
                new User { Id = clientNpUserId, Email = "clinp35@3pl.test", FirstName = "Client", LastName = "NP", UserType = UserType.Client, ClientId = cliNp.Id, Status = UserStatus.Active });

            db.ClientFacilityAccesses.AddRange(
                new ClientFacilityAccess { ClientId = cliNp.Id, FacilityId = facNp.Id, Status = FacilityAccessStatus.Active },
                new ClientFacilityAccess { ClientId = cliUs.Id, FacilityId = facUs.Id, Status = FacilityAccessStatus.Active });
            await db.SaveChangesAsync();

            db.UserRoles.AddRange(
                new UserRole { UserId = superAdminId, RoleId = saRole.Id },
                new UserRole { UserId = facNpStaffId, RoleId = execRole.Id },
                new UserRole { UserId = facUsStaffId, RoleId = execRole.Id },
                new UserRole { UserId = clientNpUserId, RoleId = clientRole.Id });

            db.RolePermissions.AddRange(
                new RolePermission { RoleId = execRole.Id, PermissionKey = Permissions.Billing.View, AccessLevel = AccessLevel.Read },
                new RolePermission { RoleId = execRole.Id, PermissionKey = Permissions.Billing.GenerateInvoices, AccessLevel = AccessLevel.Admin },
                new RolePermission { RoleId = clientRole.Id, PermissionKey = Permissions.Billing.View, AccessLevel = AccessLevel.Read });

            await db.SaveChangesAsync();
        }

        return new Fixture(app, app.GetTestClient(), clientNpId, clientUsId, facNpId, facUsId, leNpId, leUsId, jurNpId, jurUsId, superAdminId, facNpStaffId, facUsStaffId, clientNpUserId);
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
    public async Task Mandated_Vs_NonMandated_Queueing_Lifecycle_Authorization_And_Immutability()
    {
        var fix = await BuildFixtureAsync();
        await using var _ = fix.App;

        var adminJwt = MintJwt(fix.SuperAdminId, UserType.Staff, roles: [SystemRoles.SuperAdmin]);
        var npStaffJwt = MintJwt(fix.FacNpStaffId, UserType.Staff, facilityId: fix.FacNpId, permissions: [Permissions.Billing.View, Permissions.Billing.GenerateInvoices]);
        var usStaffJwt = MintJwt(fix.FacUsStaffId, UserType.Staff, facilityId: fix.FacUsId, permissions: [Permissions.Billing.View, Permissions.Billing.GenerateInvoices]);
        var clientNpJwt = MintJwt(fix.ClientNpUserId, UserType.Client, clientId: fix.ClientNpId, permissions: [Permissions.Billing.View]);

        var tFrom = new DateTime(2026, 7, 17, 0, 0, 0, DateTimeKind.Utc);
        var tTo = new DateTime(2026, 8, 16, 23, 59, 59, DateTimeKind.Utc);

        // 1. Seed & bill NP (CBMS-mandated) and US (non-mandated) invoices
        var pNp = await (await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/periods", adminJwt, new { clientId = fix.ClientNpId, facilityId = fix.FacNpId, periodCode = "2083-04-CBMS", name = "NP", startDateUtc = tFrom, endDateUtc = tTo }))).Content.ReadFromJsonAsync<BillingPeriodDto>();
        var pUs = await (await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/periods", adminJwt, new { clientId = fix.ClientUsId, facilityId = fix.FacUsId, periodCode = "2026-07-US35", name = "US", startDateUtc = tFrom, endDateUtc = tTo }))).Content.ReadFromJsonAsync<BillingPeriodDto>();

        using (var sc = fix.App.Services.CreateScope())
        {
            var db = sc.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var aNp = BillableActivity.Create(fix.ClientNpId, fix.FacNpId, BillableActivityType.InboundReceiving, "Rec", Guid.NewGuid(), "R-NP", 1m, "PALLET", tFrom.AddDays(1), "K-NP35", "S", pNp!.Id);
            aNp.Rate(1000m, 1000m, "NPR");
            var aUs = BillableActivity.Create(fix.ClientUsId, fix.FacUsId, BillableActivityType.InboundReceiving, "Rec", Guid.NewGuid(), "R-US", 1m, "PALLET", tFrom.AddDays(1), "K-US35", "S", pUs!.Id);
            aUs.Rate(100m, 100m, "USD");
            db.BillableActivities.AddRange(aNp, aUs);
            await db.SaveChangesAsync();
        }

        var runNp = await (await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/runs", adminJwt, new { clientId = fix.ClientNpId, billingPeriodId = pNp!.Id, facilityId = fix.FacNpId, legalEntityId = fix.LeNpId, taxJurisdictionId = fix.JurNpId }))).Content.ReadFromJsonAsync<BillingRunResult>();
        var runUs = await (await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/runs", adminJwt, new { clientId = fix.ClientUsId, billingPeriodId = pUs!.Id, facilityId = fix.FacUsId, legalEntityId = fix.LeUsId, taxJurisdictionId = fix.JurUsId }))).Content.ReadFromJsonAsync<BillingRunResult>();

        var npInvId = runNp!.InvoiceSummaries[0].InvoiceId;
        var usInvId = runUs!.InvoiceSummaries[0].InvoiceId;

        // Readiness API: NP = Ready, US = NotApplicable
        var npReadyDto = await (await fix.Http.SendAsync(Authed(HttpMethod.Get, $"/api/v1/cbms/readiness/invoices/{npInvId}", npStaffJwt))).Content.ReadFromJsonAsync<CbmsReadinessEvaluationDto>();
        var usReadyDto = await (await fix.Http.SendAsync(Authed(HttpMethod.Get, $"/api/v1/cbms/readiness/invoices/{usInvId}", usStaffJwt))).Content.ReadFromJsonAsync<CbmsReadinessEvaluationDto>();
        Assert.True(npReadyDto!.IsCbmsMandated);
        Assert.Equal(CbmsReadinessStatus.Ready, npReadyDto.ReadinessStatus);
        Assert.False(usReadyDto!.IsCbmsMandated);
        Assert.Equal(CbmsReadinessStatus.NotApplicable, usReadyDto.ReadinessStatus);

        // Approve and Issue both
        (await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/invoices/{npInvId}/approve", npStaffJwt))).EnsureSuccessStatusCode();
        (await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/invoices/{npInvId}/issue", npStaffJwt))).EnsureSuccessStatusCode();
        (await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/invoices/{usInvId}/approve", usStaffJwt))).EnsureSuccessStatusCode();
        (await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/invoices/{usInvId}/issue", usStaffJwt))).EnsureSuccessStatusCode();

        // NP invoice queued, US invoice NOT queued
        var npQueue = await (await fix.Http.SendAsync(Authed(HttpMethod.Get, $"/api/v1/cbms/queue?clientId={fix.ClientNpId}", npStaffJwt))).Content.ReadFromJsonAsync<List<CbmsQueueEntryDto>>();
        var usQueue = await (await fix.Http.SendAsync(Authed(HttpMethod.Get, $"/api/v1/cbms/queue?clientId={fix.ClientUsId}", usStaffJwt))).Content.ReadFromJsonAsync<List<CbmsQueueEntryDto>>();
        Assert.Single(npQueue!);
        Assert.Empty(usQueue!);
        var qId = npQueue![0].Id;
        Assert.Equal(CbmsQueueStatus.QueuedPendingConnector, npQueue[0].Status);
        Assert.Equal("2083/84", npQueue[0].FiscalYearLabel);
        Assert.Equal("IRD-CBMS-PERMIT-2083", npQueue[0].IroSoftwarePermitRefSnapshot);

        // Idempotency: calling EnsureQueuedForIssuedInvoiceAsync again returns same entry without duplicate
        using (var scIdem = fix.App.Services.CreateScope())
        {
            scIdem.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(fix.ClientNpId);
            var db = scIdem.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var cbms = scIdem.ServiceProvider.GetRequiredService<ICbmsQueueService>();
            var inv = await db.Invoices.Include(i => i.Lines).SingleAsync(i => i.Id == npInvId);
            var dup = await cbms.EnsureQueuedForIssuedInvoiceAsync(inv, fix.SuperAdminId);
            Assert.Equal(qId, dup!.Id);
            Assert.Equal(1, await db.CbmsStatutoryQueueEntries.CountAsync(e => e.DocumentId == npInvId));
        }

        // Authorization checks: Client can read own queue, blocked from mutations & cross-tenant; US Staff blocked from NP queue
        Assert.Equal(HttpStatusCode.OK, (await fix.Http.SendAsync(Authed(HttpMethod.Get, $"/api/v1/cbms/queue/{qId}", clientNpJwt))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/cbms/queue/{qId}/ready", clientNpJwt, new { }))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await fix.Http.SendAsync(Authed(HttpMethod.Get, $"/api/v1/cbms/queue/{qId}", usStaffJwt))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/cbms/queue/{qId}/hold", usStaffJwt, new { reason = "No access" }))).StatusCode);

        // Lifecycle transitions & audit trail: Ready -> OnHold -> Ready; arbitrary Cancel on active mandated invoice is rejected (422)
        Assert.Equal(HttpStatusCode.OK, (await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/cbms/queue/{qId}/ready", npStaffJwt, new { notes = "Verified" }))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/cbms/queue/{qId}/hold", npStaffJwt, new { reason = "Audit check" }))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/cbms/queue/{qId}/cancel", npStaffJwt, new { reason = "Attempted suppression" }))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/cbms/queue/{qId}/ready", npStaffJwt, new { notes = "Resumed" }))).StatusCode);

        var detail = await (await fix.Http.SendAsync(Authed(HttpMethod.Get, $"/api/v1/cbms/queue/{qId}", npStaffJwt))).Content.ReadFromJsonAsync<CbmsQueueEntryDto>();
        Assert.Equal(CbmsQueueStatus.ReadyForDispatch, detail!.Status);
        Assert.Equal(4, detail.AuditLogs!.Count);
        Assert.NotNull(detail.CanonicalPayloadJson);
        Assert.All(detail.AuditLogs, l => Assert.NotEqual(fix.ClientNpId, l.ActorUserId));

        // Issued CBMS invoice remains immutable; issuing a CreditNote queues a CreditNote CBMS entry
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/invoices/{npInvId}/void", npStaffJwt, new { reason = "Blocked" }))).StatusCode);

        var cnResp = await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/invoices/{npInvId}/credit-notes", npStaffJwt, new
        {
            reason = "CBMS Credit",
            issueDate = tFrom.AddDays(3),
            lines = new[] { new { description = "Adj", quantity = 1m, unitPrice = 50m, totalAmount = 50m } }
        }));
        var cnDto = await cnResp.Content.ReadFromJsonAsync<CreditNoteDto>();
        (await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/invoices/credit-notes/{cnDto!.Id}/issue", npStaffJwt))).EnsureSuccessStatusCode();

        var npQueueAfterCn = await (await fix.Http.SendAsync(Authed(HttpMethod.Get, $"/api/v1/cbms/queue?clientId={fix.ClientNpId}&documentType={CbmsDocumentType.CreditNote}", npStaffJwt))).Content.ReadFromJsonAsync<List<CbmsQueueEntryDto>>();
        Assert.Single(npQueueAfterCn!);
        Assert.Equal(cnDto.Id, npQueueAfterCn![0].DocumentId);

        // Voiding unallocated non-ReadyForDispatch credit note atomically cancels its queue entry
        var cnQueueId = npQueueAfterCn![0].Id;
        Assert.Equal(HttpStatusCode.OK, (await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/invoices/credit-notes/{cnDto.Id}/void", npStaffJwt, new { reason = "Issued in error" }))).StatusCode);
        var cnQueueAfterVoid = await (await fix.Http.SendAsync(Authed(HttpMethod.Get, $"/api/v1/cbms/queue/{cnQueueId}", npStaffJwt))).Content.ReadFromJsonAsync<CbmsQueueEntryDto>();
        Assert.Equal(CbmsQueueStatus.Cancelled, cnQueueAfterVoid!.Status);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/cbms/queue/{cnQueueId}/ready", npStaffJwt, new { }))).StatusCode);
    }

    [Fact]
    public async Task Incomplete_Cbms_Readiness_Fails_Closed_And_Rolls_Back_Issuance()
    {
        var fix = await BuildFixtureAsync(iroPermitRef: null);
        await using var _ = fix.App;

        var adminJwt = MintJwt(fix.SuperAdminId, UserType.Staff, roles: [SystemRoles.SuperAdmin]);
        var tFrom = new DateTime(2026, 7, 17, 0, 0, 0, DateTimeKind.Utc);
        var tTo = new DateTime(2026, 8, 16, 23, 59, 59, DateTimeKind.Utc);

        var pNp = await (await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/periods", adminJwt, new { clientId = fix.ClientNpId, facilityId = fix.FacNpId, periodCode = "2083-04-INC", name = "NP", startDateUtc = tFrom, endDateUtc = tTo }))).Content.ReadFromJsonAsync<BillingPeriodDto>();
        using (var sc = fix.App.Services.CreateScope())
        {
            var db = sc.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var aNp = BillableActivity.Create(fix.ClientNpId, fix.FacNpId, BillableActivityType.InboundReceiving, "Rec", Guid.NewGuid(), "R-INC", 1m, "PALLET", tFrom.AddDays(1), "K-INC35", "S", pNp!.Id);
            aNp.Rate(500m, 500m, "NPR");
            db.BillableActivities.Add(aNp);
            await db.SaveChangesAsync();
        }

        var runNp = await (await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/runs", adminJwt, new { clientId = fix.ClientNpId, billingPeriodId = pNp!.Id, facilityId = fix.FacNpId, legalEntityId = fix.LeNpId, taxJurisdictionId = fix.JurNpId }))).Content.ReadFromJsonAsync<BillingRunResult>();
        var npInvId = runNp!.InvoiceSummaries[0].InvoiceId;

        var readyEval = await (await fix.Http.SendAsync(Authed(HttpMethod.Get, $"/api/v1/cbms/readiness/invoices/{npInvId}", adminJwt))).Content.ReadFromJsonAsync<CbmsReadinessEvaluationDto>();
        Assert.Equal(CbmsReadinessStatus.Incomplete, readyEval!.ReadinessStatus);
        Assert.NotEmpty(readyEval.MissingRequirements);

        (await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/invoices/{npInvId}/approve", adminJwt))).EnsureSuccessStatusCode();
        var issueResp = await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/invoices/{npInvId}/issue", adminJwt));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, issueResp.StatusCode);

        // Invoice must remain Approved (not Issued) and zero queue entries created
        using (var scCheck = fix.App.Services.CreateScope())
        {
            scCheck.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(fix.ClientNpId);
            var db = scCheck.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var inv = await db.Invoices.AsNoTracking().SingleAsync(i => i.Id == npInvId);
            Assert.Equal(InvoiceStatus.Approved, inv.Status);
            Assert.Empty(await db.CbmsStatutoryQueueEntries.ToListAsync());
        }
    }

    [Fact]
    public async Task Partial_CreditNote_On_Taxable_Invoice_Marks_Tax_Unresolved_And_Blocks_ReadyForDispatch()
    {
        var fix = await BuildFixtureAsync(iroPermitRef: "IRD-CBMS-PERMIT-2083");
        await using var _ = fix.App;

        var adminJwt = MintJwt(fix.SuperAdminId, UserType.Staff, roles: [SystemRoles.SuperAdmin]);
        var tFrom = new DateTime(2026, 7, 17, 0, 0, 0, DateTimeKind.Utc);
        var tTo = new DateTime(2026, 8, 16, 23, 59, 59, DateTimeKind.Utc);

        var pNp = await (await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/periods", adminJwt, new { clientId = fix.ClientNpId, facilityId = fix.FacNpId, periodCode = "2083-04-TAX", name = "NP Tax", startDateUtc = tFrom, endDateUtc = tTo }))).Content.ReadFromJsonAsync<BillingPeriodDto>();

        Guid taxInvId;
        using (var sc = fix.App.Services.CreateScope())
        {
            var db = sc.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var inv = Invoice.Create(
                fix.ClientNpId,
                pNp!.Id,
                "INV-2083/84-NP-0001",
                tFrom.AddDays(1),
                30,
                "NPR",
                fix.FacNpId,
                taxRate: 0.13m);
            inv.AddLine(InvoiceLine.Create(1, InvoiceChargeCategory.Handling, "Taxable Rec", 1m, "PALLET", 1000m, 1000m));
            inv.ApplyFinancialSnapshot(
                legalEntityId: fix.LeNpId,
                sellerLegalCode: "NP-LE",
                sellerLegalName: "Nepal 3PL Pvt Ltd",
                sellerTaxIdentifierType: TaxIdentifierType.PAN,
                sellerTaxRegistrationNumber: "601234567",
                sellerCountryCode: "NP",
                sellerAddressSnapshot: "Kathmandu, NP",
                isCbmsMandated: true,
                legalEntityConfigRevision: 1,
                buyerTaxProfileId: null,
                buyerTaxProfileConfigRevision: null,
                buyerLegalNameSnapshot: "Nepal Client",
                buyerAddressSnapshot: "Lalitpur, NP",
                buyerTaxIdentifierType: TaxIdentifierType.PAN,
                buyerTaxRegistrationNumber: "301112223",
                buyerExemptionStatus: TaxExemptionStatus.Taxable,
                buyerExemptionCertificateNumber: null,
                taxJurisdictionId: fix.JurNpId,
                taxJurisdictionCode: "NP-VAT",
                taxJurisdictionConfigRevision: 1,
                taxRateRuleId: null,
                taxRateRuleCode: "NP_VAT_13",
                taxRateRuleConfigRevision: 1,
                taxCalculationBasis: TaxCalculationBasis.NetAmount,
                resolvedTaxRatePercentage: 13m,
                configScopeEpochSnapshot: 1,
                reportingCurrencyCode: "NPR",
                exchangeRate: 1m,
                fxRateRecordId: null,
                fxSourceAuthority: null,
                fxEffectiveDateUtc: null,
                capturedAtUtc: tFrom);
            inv.Approve(fix.SuperAdminId);
            inv.Issue(fix.SuperAdminId);
            db.Invoices.Add(inv);
            await db.SaveChangesAsync();
            taxInvId = inv.Id;
        }

        // Partial credit note (200 out of 1130) -> unresolved tax breakdown, queued as OnHold, ReadyForDispatch blocked
        var partialCnResp = await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/invoices/{taxInvId}/credit-notes", adminJwt, new
        {
            reason = "Partial dispute",
            issueDate = tFrom.AddDays(2),
            lines = new[] { new { description = "Partial", quantity = 1m, unitPrice = 200m, totalAmount = 200m } }
        }));
        var partialCn = await partialCnResp.Content.ReadFromJsonAsync<CreditNoteDto>();
        (await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/invoices/credit-notes/{partialCn!.Id}/issue", adminJwt))).EnsureSuccessStatusCode();

        var eval = await (await fix.Http.SendAsync(Authed(HttpMethod.Get, $"/api/v1/cbms/readiness/credit-notes/{partialCn.Id}", adminJwt))).Content.ReadFromJsonAsync<CbmsReadinessEvaluationDto>();
        Assert.Equal(CbmsReadinessStatus.Incomplete, eval!.ReadinessStatus);
        Assert.False(eval.IsTaxBreakdownResolved);
        Assert.Equal("UNRESOLVED", eval.TaxBreakdownStatus);

        var queueList = await (await fix.Http.SendAsync(Authed(HttpMethod.Get, $"/api/v1/cbms/queue?clientId={fix.ClientNpId}&documentType={CbmsDocumentType.CreditNote}", adminJwt))).Content.ReadFromJsonAsync<List<CbmsQueueEntryDto>>();
        var partialQueue = Assert.Single(queueList!);
        Assert.Equal(CbmsQueueStatus.OnHold, partialQueue.Status);
        // C02: Unresolved amounts must be null (never 0m) in queue list & detail APIs
        Assert.Null(partialQueue.SubtotalAmount);
        Assert.Null(partialQueue.TaxAmount);
        Assert.False(partialQueue.IsTaxBreakdownResolved);
        Assert.Equal("UNRESOLVED", partialQueue.TaxBreakdownStatus);

        var partialDetail = await (await fix.Http.SendAsync(Authed(HttpMethod.Get, $"/api/v1/cbms/queue/{partialQueue.Id}", adminJwt))).Content.ReadFromJsonAsync<CbmsQueueEntryDto>();
        Assert.Null(partialDetail!.SubtotalAmount);
        Assert.Null(partialDetail.TaxAmount);
        Assert.False(partialDetail.IsTaxBreakdownResolved);
        Assert.Equal("UNRESOLVED", partialDetail.TaxBreakdownStatus);
        Assert.Contains("\"taxBreakdownStatus\":\"UNRESOLVED\"", partialDetail.CanonicalPayloadJson);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/cbms/queue/{partialQueue.Id}/ready", adminJwt, new { }))).StatusCode);

        // C03: Direct recovery and historical reconciliation of an unresolved credit note retain OnHold
        using (var scHold = fix.App.Services.CreateScope())
        {
            scHold.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(fix.ClientNpId);
            var db = scHold.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var entry = await db.CbmsStatutoryQueueEntries.Include(e => e.AuditLogs).SingleAsync(e => e.Id == partialQueue.Id);
            var log = entry.Cancel(fix.SuperAdminId, "Test cancel before recovery", tFrom.AddDays(4));
            await db.CbmsStatutoryQueueAuditLogs.AddAsync(log);
            await db.SaveChangesAsync();
        }

        var recUnresolved = await (await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/cbms/queue/{partialQueue.Id}/recover", adminJwt, new { reason = "Recover unresolved" }))).Content.ReadFromJsonAsync<CbmsQueueEntryDto>();
        Assert.Equal(CbmsQueueStatus.OnHold, recUnresolved!.Status);
        Assert.Null(recUnresolved.SubtotalAmount);
        Assert.Null(recUnresolved.TaxAmount);

        var reconUnresolved = await (await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/cbms/reconcile/credit-notes/{partialCn.Id}", adminJwt))).Content.ReadFromJsonAsync<CbmsQueueEntryDto>();
        Assert.Equal(partialQueue.Id, reconUnresolved!.Id);
        Assert.Equal(CbmsQueueStatus.OnHold, reconUnresolved.Status);
    }

    [Fact]
    public async Task Historical_Reconciliation_And_Recovery_Work_Without_Duplication()
    {
        var fix = await BuildFixtureAsync(iroPermitRef: "IRD-CBMS-PERMIT-2083");
        await using var _ = fix.App;

        var adminJwt = MintJwt(fix.SuperAdminId, UserType.Staff, roles: [SystemRoles.SuperAdmin]);
        var tFrom = new DateTime(2026, 7, 17, 0, 0, 0, DateTimeKind.Utc);
        var tTo = new DateTime(2026, 8, 16, 23, 59, 59, DateTimeKind.Utc);

        var pNp = await (await fix.Http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/periods", adminJwt, new { clientId = fix.ClientNpId, facilityId = fix.FacNpId, periodCode = "2083-04-HIST", name = "NP Hist", startDateUtc = tFrom, endDateUtc = tTo }))).Content.ReadFromJsonAsync<BillingPeriodDto>();

        Guid histInvId;
        using (var sc = fix.App.Services.CreateScope())
        {
            var db = sc.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var inv = Invoice.Create(
                fix.ClientNpId,
                pNp!.Id,
                "INV-2083/84-NP-0099",
                tFrom.AddDays(1),
                30,
                "NPR",
                fix.FacNpId,
                taxRate: 0m);
            inv.AddLine(InvoiceLine.Create(1, InvoiceChargeCategory.Handling, "Hist Rec", 1m, "PALLET", 400m, 400m));
            inv.ApplyFinancialSnapshot(
                legalEntityId: fix.LeNpId,
                sellerLegalCode: "NP-LE",
                sellerLegalName: "Nepal 3PL Pvt Ltd",
                sellerTaxIdentifierType: TaxIdentifierType.PAN,
                sellerTaxRegistrationNumber: "601234567",
                sellerCountryCode: "NP",
                sellerAddressSnapshot: "Kathmandu, NP",
                isCbmsMandated: true,
                legalEntityConfigRevision: 1,
                buyerTaxProfileId: null,
                buyerTaxProfileConfigRevision: null,
                buyerLegalNameSnapshot: "Nepal Client",
                buyerAddressSnapshot: "Lalitpur, NP",
                buyerTaxIdentifierType: TaxIdentifierType.PAN,
                buyerTaxRegistrationNumber: "301112223",
                buyerExemptionStatus: TaxExemptionStatus.ZeroRated,
                buyerExemptionCertificateNumber: null,
                taxJurisdictionId: fix.JurNpId,
                taxJurisdictionCode: "NP-VAT",
                taxJurisdictionConfigRevision: 1,
                taxRateRuleId: null,
                taxRateRuleCode: "NP_ZERO",
                taxRateRuleConfigRevision: 1,
                taxCalculationBasis: TaxCalculationBasis.NetAmount,
                resolvedTaxRatePercentage: 0m,
                configScopeEpochSnapshot: 1,
                reportingCurrencyCode: "NPR",
                exchangeRate: 1m,
                fxRateRecordId: null,
                fxSourceAuthority: null,
                fxEffectiveDateUtc: null,
                capturedAtUtc: tFrom);
            inv.Approve(fix.SuperAdminId);
            inv.Issue(fix.SuperAdminId);
            db.Invoices.Add(inv);
            await db.SaveChangesAsync();
            histInvId = inv.Id;
        }

        // Reconcile historical issued invoice -> creates 1 QueuedPendingConnector entry
        var recResp = await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/cbms/reconcile/invoices/{histInvId}", adminJwt));
        Assert.Equal(HttpStatusCode.OK, recResp.StatusCode);
        var recDto = await recResp.Content.ReadFromJsonAsync<CbmsQueueEntryDto>();
        Assert.Equal(CbmsQueueStatus.QueuedPendingConnector, recDto!.Status);

        // Simulate a historically cancelled queue entry on an active document and recover it without duplicating
        using (var sc2 = fix.App.Services.CreateScope())
        {
            sc2.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(fix.ClientNpId);
            var db = sc2.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var entry = await db.CbmsStatutoryQueueEntries.Include(e => e.AuditLogs).SingleAsync(e => e.Id == recDto.Id);
            var log = entry.Cancel(fix.SuperAdminId, "Legacy cleanup", tFrom.AddDays(5));
            await db.CbmsStatutoryQueueAuditLogs.AddAsync(log);
            await db.SaveChangesAsync();
        }

        var recoverResp = await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/cbms/queue/{recDto.Id}/recover", adminJwt, new { reason = "Re-open valid statutory obligation" }));
        Assert.Equal(HttpStatusCode.OK, recoverResp.StatusCode);
        var recovered = await recoverResp.Content.ReadFromJsonAsync<CbmsQueueEntryDto>();
        Assert.Equal(CbmsQueueStatus.QueuedPendingConnector, recovered!.Status);
        Assert.Equal(recDto.Id, recovered.Id);

        // C01: Mutable LegalEntity changes (disabling IsCbmsMandated / deactivating) must NOT enable cancellation of an immutable mandatory obligation
        using (var scLe = fix.App.Services.CreateScope())
        {
            var db = scLe.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var le = await db.LegalEntities.SingleAsync(l => l.Id == fix.LeNpId);
            le.IsCbmsMandated = false;
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/cbms/queue/{recDto.Id}/cancel", adminJwt, new { reason = "Attempt cancel after LE config change" }))).StatusCode);

        // C03: Direct recovery / reconciliation when LegalEntity prerequisite is missing retains OnHold rather than QueuedPendingConnector
        using (var scCancel = fix.App.Services.CreateScope())
        {
            scCancel.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(fix.ClientNpId);
            var db = scCancel.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var entry = await db.CbmsStatutoryQueueEntries.Include(e => e.AuditLogs).SingleAsync(e => e.Id == recDto.Id);
            var log = entry.Cancel(fix.SuperAdminId, "Pre-recovery test state", tFrom.AddDays(6));
            await db.CbmsStatutoryQueueAuditLogs.AddAsync(log);
            await db.SaveChangesAsync();
        }

        var recoverWithMissingLe = await (await fix.Http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/cbms/queue/{recDto.Id}/recover", adminJwt, new { reason = "Recover with disabled LE" }))).Content.ReadFromJsonAsync<CbmsQueueEntryDto>();
        Assert.Equal(CbmsQueueStatus.OnHold, recoverWithMissingLe!.Status);
    }
}
