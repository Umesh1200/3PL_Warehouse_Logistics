using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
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
using Warehouse3PL.Infrastructure;
using Warehouse3PL.Infrastructure.Authentication;
using Warehouse3PL.Infrastructure.Persistence;
using Warehouse3PL.WebApi.Middleware;

public static class Mdm34PostgresCheck
{
    private const string JwtSecret = "PgCheckSecretKeyForMdm34InvoicingAndPayments_1234567890!";
    private const string JwtIssuer = "Warehouse3PL.PgCheck";
    private const string JwtAudience = "Warehouse3PL.PgCheck";

    public static async Task RunAsync(string baseConnectionString)
    {
        Console.WriteLine("\n[MDM-3.4] Running Invoicing, Payment & Locked Sequencing Verification (PG-126)...");
        var adminBuilder = new NpgsqlConnectionStringBuilder(baseConnectionString);
        var testDbName = $"mdm34_pg_{Guid.NewGuid():N}"[..24];
        await CreateDbAsync(adminBuilder.ConnectionString, testDbName);
        var targetBuilder = new NpgsqlConnectionStringBuilder(baseConnectionString) { Database = testDbName };

        try
        {
            await RunCoreAsync(targetBuilder.ConnectionString);
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await DropDbAsync(adminBuilder.ConnectionString, testDbName);
        }
    }

    private static async Task RunCoreAsync(string targetConn)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.WebHost.UseDefaultServiceProvider(o => { o.ValidateScopes = false; o.ValidateOnBuild = false; });
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = targetConn,
            ["Cache:EnableDistributedCache"] = "false",
            ["Redis:EnableRedis"] = "false",
            ["Jwt:SecretKey"] = JwtSecret,
            ["Jwt:Issuer"] = JwtIssuer,
            ["Jwt:Audience"] = JwtAudience,
            ["Jwt:UseKeycloak"] = "false",
            ["ObjectStorage:SigningSecretKey"] = "PgCheckObjectStorageSigningSecretKey_12345678901234567890!",
            ["ObjectStorage:LocalRootPath"] = Path.Combine(Path.GetTempPath(), "mdm34-obj-storage")
        });

        builder.Services.AddApplicationServices();
        builder.Services.AddInfrastructureServices(builder.Configuration);
        builder.Services.AddControllers().AddApplicationPart(typeof(Warehouse3PL.WebApi.Controllers.InvoicesController).Assembly);

        var app = builder.Build();
        app.UseMiddleware<ExceptionHandlingMiddleware>();
        app.UseAuthentication();
        app.UseAuthenticatedTenantResolution();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();
        await using var _ = app;

        var t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var tNpStart = new DateTime(2026, 7, 17, 0, 0, 0, DateTimeKind.Utc);
        var tNpEnd = new DateTime(2026, 8, 16, 23, 59, 59, DateTimeKind.Utc);
        var tUsStart = new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc);
        var tUsEnd = new DateTime(2026, 5, 31, 23, 59, 59, DateTimeKind.Utc);

        Guid clientId, clientNpId, facUsId, facNpId, leUsId, leNpId, jurUsId, jurNpId, ruleUsId, superAdminId;

        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.MigrateAsync();

            if (!await db.CountryProfiles.AnyAsync(c => c.CountryCode == "US"))
            {
                db.CountryProfiles.Add(CountryProfile.Create("US", "USA", "840", "United States", "USD", "America/New_York", AddressSchemaType.UsStateZip, @"^\d{5}$", null, PrimaryCalendarSystem.Gregorian, FiscalCalendarSystem.Gregorian, 1));
            }
            if (!await db.CountryProfiles.AnyAsync(c => c.CountryCode == "NP"))
            {
                db.CountryProfiles.Add(CountryProfile.Create("NP", "NPL", "524", "Nepal", "NPR", "Asia/Kathmandu", AddressSchemaType.NepalProvinceDistrictPalika, @"^\d{5}$", null, PrimaryCalendarSystem.BikramSambatDual, FiscalCalendarSystem.BikramSambat, 4));
            }
            if (!await db.Currencies.AnyAsync(c => c.CurrencyCode == "USD"))
            {
                db.Currencies.Add(new CurrencyMaster { CurrencyCode = "USD", NumericCode = "840", Name = "US Dollar", Symbol = "$", MinorUnits = 2, IsActive = true });
            }
            if (!await db.Currencies.AnyAsync(c => c.CurrencyCode == "NPR"))
            {
                db.Currencies.Add(new CurrencyMaster { CurrencyCode = "NPR", NumericCode = "524", Name = "Nepalese Rupee", Symbol = "रू", MinorUnits = 2, IsActive = true });
            }
            await db.SaveChangesAsync();

            var leUs = LegalEntity.Create("LE-US34", "US 3PL LLC", null, "US", TaxIdentifierType.EIN, "12-3456789", "100 Main St", null, "Chicago", "IL", "60601", false, null, "USD");
            var leNp = LegalEntity.Create("LE-NP34", "Nepal 3PL Pvt Ltd", null, "NP", TaxIdentifierType.PAN, "600123456", "Tripureshwor", null, "Kathmandu", "Bagmati", "44600", true, "IRD-CBMS", "NPR");
            db.LegalEntities.AddRange(leUs, leNp);
            leUsId = leUs.Id;
            leNpId = leNp.Id;

            var facUs = new Facility { FacilityCode = $"US34-{Guid.NewGuid():N}"[..12], Name = "US Hub", CountryCode = "US", Timezone = "America/Chicago", DefaultLegalEntityId = leUs.Id, DefaultCurrencyCode = "USD", IsActive = true };
            var facNp = new Facility { FacilityCode = $"NP34-{Guid.NewGuid():N}"[..12], Name = "NP Hub", CountryCode = "NP", Timezone = "Asia/Kathmandu", DefaultLegalEntityId = leNp.Id, DefaultCurrencyCode = "NPR", IsActive = true };
            db.Facilities.AddRange(facUs, facNp);
            facUsId = facUs.Id;
            facNpId = facNp.Id;

            var cli = new Client { AccountCode = "PG34CLI", NormalizedAccountCode = "PG34CLI", CompanyName = "PG34 Client", Currency = "USD", Status = ClientStatus.Active, BillingAddressLine1 = "1 Alpha Way", BillingCity = "Chicago", BillingCountryCode = "US" };
            var cliNp = new Client { AccountCode = "PG34NP", NormalizedAccountCode = "PG34NP", CompanyName = "PG34 NP Client", Currency = "NPR", Status = ClientStatus.Active, BillingAddressLine1 = "New Road", BillingCity = "Kathmandu", BillingCountryCode = "NP" };
            db.Clients.AddRange(cli, cliNp);
            clientId = cli.Id;
            clientNpId = cliNp.Id;

            var jurUs = TaxJurisdiction.Create($"US-34-{Guid.NewGuid():N}"[..14], "Illinois PG34", "US", null, TaxJurisdictionLevel.StateOrProvince, "IDOR", "USD");
            var jurNp = TaxJurisdiction.Create($"NP-34-{Guid.NewGuid():N}"[..14], "Nepal IRD PG34", "NP", null, TaxJurisdictionLevel.National, "IRD", "NPR");
            db.TaxJurisdictions.AddRange(jurUs, jurNp);
            jurUsId = jurUs.Id;
            jurNpId = jurNp.Id;

            var ruleUs = TaxRateRule.Create(jurUs.Id, leUs.Id, $"RUS34-{Guid.NewGuid():N}"[..12], "US Sales Tax", TaxType.SalesTax, TaxExemptionStatus.Taxable, TaxCalculationBasis.NetAmount, 8.25m, null, t0, null, "Ref");
            var ruleNp = TaxRateRule.Create(jurNp.Id, leNp.Id, $"RNP34-{Guid.NewGuid():N}"[..12], "Nepal VAT", TaxType.VAT, TaxExemptionStatus.Taxable, TaxCalculationBasis.NetAmount, 13.00m, null, t0, null, "IRD");
            db.TaxRateRules.AddRange(ruleUs, ruleNp);
            ruleUsId = ruleUs.Id;

            db.ClientTaxProfiles.AddRange(
                ClientTaxProfile.Create(cli.Id, jurUs.Id, "US", TaxIdentifierType.EIN, "98-3434343", TaxExemptionStatus.Taxable, null, null, t0, null, true),
                ClientTaxProfile.Create(cliNp.Id, jurNp.Id, "NP", TaxIdentifierType.VAT, "300343434", TaxExemptionStatus.Taxable, null, null, t0, null, true));

            if (!await db.BikramSambatCalendarMonths.AnyAsync(m => m.BsYear == 2083 && m.BsMonth == 4))
            {
                db.BikramSambatCalendarMonths.Add(BikramSambatCalendarMonth.Create(
                    2083, 4, "Shrawan", "श्रावण", 32, new DateOnly(2026, 7, 17), new DateOnly(2026, 8, 17), "Nepal Gazette 2083"));
            }

            var superRole = await db.Roles.FirstOrDefaultAsync(r => r.RoleName == SystemRoles.SuperAdmin);
            if (superRole == null)
            {
                superRole = new Role { RoleName = SystemRoles.SuperAdmin };
                db.Roles.Add(superRole);
                await db.SaveChangesAsync();
            }

            superAdminId = Guid.NewGuid();
            db.Users.Add(new User { Id = superAdminId, Email = "pg34-sa@3pl.test", FirstName = "Super", LastName = "Admin", UserType = UserType.Staff, Status = UserStatus.Active });
            await db.SaveChangesAsync();
            db.UserRoles.Add(new UserRole { UserId = superAdminId, RoleId = superRole.Id });
            await db.SaveChangesAsync();
        }

        var adminJwt = MintJwt(superAdminId, [SystemRoles.SuperAdmin], [Permissions.Billing.View, Permissions.Billing.ManageRates, Permissions.Billing.GenerateInvoices]);
        var http = app.GetTestClient();

        // PG-126A: Dual-country NP (13% VAT, 2083/84 locked sequence, CBMS immutability) and US (8.25% tax, 2026 locked sequence)
        var rcNp = await (await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/rate-cards", adminJwt, new { clientId = clientNpId, rateCardCode = "RC-PG34-NP", name = "NP", currency = "NPR" }))).Content.ReadFromJsonAsync<RateCardDto>();
        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rcNp!.Id}/activate", adminJwt))).EnsureSuccessStatusCode();
        var schedNp = await (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rcNp.Id}/schedules", adminJwt, new { facilityId = facNpId, effectiveFromUtc = tNpStart, effectiveToUtc = tNpEnd }))).Content.ReadFromJsonAsync<RateCardScheduleDto>();
        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rcNp.Id}/schedules/{schedNp!.Id}/lines", adminJwt, new { activityType = BillableActivityType.InboundReceiving, unitOfMeasure = "PALLET", rateModel = RateModelType.PerPallet, tierModel = PricingTierCalculationModel.FlatRate, baseRate = 1000m }))).EnsureSuccessStatusCode();
        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rcNp.Id}/schedules/{schedNp.Id}/activate", adminJwt))).EnsureSuccessStatusCode();

        var pNp = await (await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/periods", adminJwt, new { clientId = clientNpId, facilityId = facNpId, periodCode = "2083-04-PG34", name = "NP Shrawan", startDateUtc = tNpStart, endDateUtc = tNpEnd }))).Content.ReadFromJsonAsync<BillingPeriodDto>();
        var actNp = await (await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/activities", adminJwt, new { clientId = clientNpId, facilityId = facNpId, activityType = BillableActivityType.InboundReceiving, sourceType = "ReceivingSession", sourceId = Guid.NewGuid(), sourceReference = "REC-NP34", quantity = 1m, unitOfMeasure = "PALLET", occurredAtUtc = tNpStart.AddDays(2), idempotencyKey = "PG34-NP-1", billingPeriodId = pNp!.Id }))).Content.ReadFromJsonAsync<RecordBillableActivityResult>();
        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/billing/activities/{actNp!.BillableActivityId}/rate", adminJwt))).EnsureSuccessStatusCode();

        var runNp = await (await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/runs", adminJwt, new { clientId = clientNpId, billingPeriodId = pNp.Id, facilityId = facNpId, legalEntityId = leNpId, taxJurisdictionId = jurNpId }))).Content.ReadFromJsonAsync<BillingRunResult>();
        var npInv = runNp!.InvoiceSummaries[0];
        if (!npInv.InvoiceNumber.StartsWith("INV-2083/84-PG34NP-", StringComparison.Ordinal) || npInv.TaxAmount != 130m || npInv.TotalAmount != 1130m)
            throw new Exception($"PG-126A NP invoice mismatch: {npInv.InvoiceNumber}, tax={npInv.TaxAmount}, total={npInv.TotalAmount}");

        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/invoices/{npInv.InvoiceId}/approve", adminJwt))).EnsureSuccessStatusCode();
        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/invoices/{npInv.InvoiceId}/issue", adminJwt))).EnsureSuccessStatusCode();

        var voidNpResp = await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/invoices/{npInv.InvoiceId}/void", adminJwt, new { reason = "CBMS block test" }));
        if (voidNpResp.StatusCode != HttpStatusCode.UnprocessableEntity)
            throw new Exception($"PG-126A expected 422 when voiding issued CBMS-mandated NP invoice, got {voidNpResp.StatusCode}");

        var cnNpResp = await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/invoices/{npInv.InvoiceId}/credit-notes", adminJwt, new
        {
            reason = "NP CBMS credit adjustment",
            issueDate = tNpStart.AddDays(5),
            lines = new[] { new { description = "Credit", quantity = 1m, unitPrice = 100m, totalAmount = 100m } }
        }));
        cnNpResp.EnsureSuccessStatusCode();
        var cnNp = await cnNpResp.Content.ReadFromJsonAsync<CreditNoteDto>();
        if (!cnNp!.CreditNoteNumber.StartsWith("CRN-2083/84-PG34NP-", StringComparison.Ordinal))
            throw new Exception($"PG-126A NP credit note sequence mismatch: {cnNp.CreditNoteNumber}");
        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/invoices/credit-notes/{cnNp.Id}/issue", adminJwt))).EnsureSuccessStatusCode();
        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/invoices/credit-notes/{cnNp.Id}/apply", adminJwt, new { invoiceId = npInv.InvoiceId, amount = 100m }))).EnsureSuccessStatusCode();

        // US Billing Run
        var rcUs = await (await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/rate-cards", adminJwt, new { clientId, rateCardCode = "RC-PG34-US", name = "US", currency = "USD" }))).Content.ReadFromJsonAsync<RateCardDto>();
        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rcUs!.Id}/activate", adminJwt))).EnsureSuccessStatusCode();
        var schedUs = await (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rcUs.Id}/schedules", adminJwt, new { facilityId = facUsId, effectiveFromUtc = tUsStart, effectiveToUtc = tUsEnd.AddMonths(1) }))).Content.ReadFromJsonAsync<RateCardScheduleDto>();
        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rcUs.Id}/schedules/{schedUs!.Id}/lines", adminJwt, new { activityType = BillableActivityType.InboundReceiving, unitOfMeasure = "PALLET", rateModel = RateModelType.PerPallet, tierModel = PricingTierCalculationModel.FlatRate, baseRate = 100m }))).EnsureSuccessStatusCode();
        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rcUs.Id}/schedules/{schedUs.Id}/activate", adminJwt))).EnsureSuccessStatusCode();

        var pUs = await (await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/periods", adminJwt, new { clientId, facilityId = facUsId, periodCode = "2026-05-PG34", name = "US May", startDateUtc = tUsStart, endDateUtc = tUsEnd }))).Content.ReadFromJsonAsync<BillingPeriodDto>();
        var actUs = await (await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/activities", adminJwt, new { clientId, facilityId = facUsId, activityType = BillableActivityType.InboundReceiving, sourceType = "ReceivingSession", sourceId = Guid.NewGuid(), sourceReference = "REC-US34", quantity = 2m, unitOfMeasure = "PALLET", occurredAtUtc = tUsStart.AddDays(3), currency = "USD", idempotencyKey = "PG34-US-1", billingPeriodId = pUs!.Id }))).Content.ReadFromJsonAsync<RecordBillableActivityResult>();
        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/billing/activities/{actUs!.BillableActivityId}/rate", adminJwt))).EnsureSuccessStatusCode();

        var runUs = await (await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/runs", adminJwt, new { clientId, billingPeriodId = pUs.Id, facilityId = facUsId, legalEntityId = leUsId, taxJurisdictionId = jurUsId }))).Content.ReadFromJsonAsync<BillingRunResult>();
        var usInv = runUs!.InvoiceSummaries[0];
        if (!usInv.InvoiceNumber.StartsWith("INV-2026-PG34CLI-", StringComparison.Ordinal) || usInv.TotalAmount != 216.50m)
            throw new Exception($"PG-126A US invoice mismatch: {usInv.InvoiceNumber}, total={usInv.TotalAmount}");

        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/invoices/{usInv.InvoiceId}/approve", adminJwt))).EnsureSuccessStatusCode();
        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/invoices/{usInv.InvoiceId}/issue", adminJwt))).EnsureSuccessStatusCode();

        // PG-126B: Concurrent RecordPaymentAsync with identical IdempotencyKey
        var payGate = new Barrier(2);
        var payTask1 = Task.Run(async () =>
        {
            payGate.SignalAndWait();
            using var sc = app.Services.CreateScope();
            sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
            return await sc.ServiceProvider.GetRequiredService<IAccountsReceivableService>().RecordPaymentAsync(
                new RecordCustomerPaymentRequest(clientId, "PG34-WIRE-1", 216.50m, PaymentMethod.WireTransfer, Currency: "USD", IdempotencyKey: "PG34-PAY-IDEM"));
        });
        var payTask2 = Task.Run(async () =>
        {
            payGate.SignalAndWait();
            using var sc = app.Services.CreateScope();
            sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
            return await sc.ServiceProvider.GetRequiredService<IAccountsReceivableService>().RecordPaymentAsync(
                new RecordCustomerPaymentRequest(clientId, "PG34-WIRE-1", 216.50m, PaymentMethod.WireTransfer, Currency: "USD", IdempotencyKey: "PG34-PAY-IDEM"));
        });
        var payResults = await Task.WhenAll(payTask1, payTask2);
        if (payResults[0].Id != payResults[1].Id)
            throw new Exception($"PG-126B concurrent idempotent payment returned distinct IDs: {payResults[0].Id} vs {payResults[1].Id}");

        // PG-126C: Concurrent AllocatePaymentAsync race against same payment & invoice
        var allocGate = new Barrier(2);
        int allocSuccess = 0, allocFail = 0;
        var allocTask1 = Task.Run(async () =>
        {
            allocGate.SignalAndWait();
            try
            {
                using var sc = app.Services.CreateScope();
                sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
                await sc.ServiceProvider.GetRequiredService<IAccountsReceivableService>().AllocatePaymentAsync(payResults[0].Id, usInv.InvoiceId, 216.50m);
                Interlocked.Increment(ref allocSuccess);
            }
            catch (InvalidDomainStateException) { Interlocked.Increment(ref allocFail); }
        });
        var allocTask2 = Task.Run(async () =>
        {
            allocGate.SignalAndWait();
            try
            {
                using var sc = app.Services.CreateScope();
                sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
                await sc.ServiceProvider.GetRequiredService<IAccountsReceivableService>().AllocatePaymentAsync(payResults[0].Id, usInv.InvoiceId, 216.50m);
                Interlocked.Increment(ref allocSuccess);
            }
            catch (InvalidDomainStateException) { Interlocked.Increment(ref allocFail); }
        });
        await Task.WhenAll(allocTask1, allocTask2);
        if (allocSuccess != 1 || allocFail != 1)
            throw new Exception($"PG-126C expected 1 allocation winner and 1 loser, got success={allocSuccess}, fail={allocFail}");

        // PG-126D: Multi-context stale TaxRateRule ConfigRevision rejection on ApproveInvoiceAsync
        var pUs2 = await (await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/periods", adminJwt, new { clientId, facilityId = facUsId, periodCode = "2026-06-PG34", name = "US June", startDateUtc = tUsStart.AddMonths(1), endDateUtc = tUsEnd.AddMonths(1) }))).Content.ReadFromJsonAsync<BillingPeriodDto>();
        var actUs2 = await (await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/activities", adminJwt, new { clientId, facilityId = facUsId, activityType = BillableActivityType.InboundReceiving, sourceType = "ReceivingSession", sourceId = Guid.NewGuid(), sourceReference = "REC-US34-2", quantity = 1m, unitOfMeasure = "PALLET", occurredAtUtc = tUsStart.AddMonths(1).AddDays(3), currency = "USD", idempotencyKey = "PG34-US-2", billingPeriodId = pUs2!.Id }))).Content.ReadFromJsonAsync<RecordBillableActivityResult>();
        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/billing/activities/{actUs2!.BillableActivityId}/rate", adminJwt))).EnsureSuccessStatusCode();
        var runUs2 = await (await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/runs", adminJwt, new { clientId, billingPeriodId = pUs2.Id, facilityId = facUsId, legalEntityId = leUsId, taxJurisdictionId = jurUsId }))).Content.ReadFromJsonAsync<BillingRunResult>();
        var draftInv2Id = runUs2!.InvoiceSummaries[0].InvoiceId;

        using (var scMut = app.Services.CreateScope())
        {
            var db = scMut.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE tax_rate_rules SET config_revision = config_revision + 1 WHERE tax_rate_rule_id = {ruleUsId}");
        }

        var staleApproveResp = await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/invoices/{draftInv2Id}/approve", adminJwt));
        if (staleApproveResp.StatusCode != HttpStatusCode.Conflict)
            throw new Exception($"PG-126D expected 409 Conflict on stale TaxRateRule ConfigRevision during Approve, got {staleApproveResp.StatusCode}");

        Console.WriteLine("  [PASS] PG-126: MDM-3.4 NP (2083/84, 13% VAT, CBMS) & US (2026, 8.25%) sequencing, Invoices/Payments APIs, idempotency, allocation race & stale-revision guard passed.");
    }

    private static string MintJwt(Guid userId, string[] roles, string[] permissions)
    {
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, userId.ToString()),
            new(ClaimTypes.NameIdentifier, userId.ToString()),
            new("user_type", UserType.Staff.ToString())
        };
        foreach (var r in roles) claims.Add(new Claim(ClaimTypes.Role, r));
        foreach (var p in permissions) claims.Add(new Claim("permission", p));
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

    private static async Task CreateDbAsync(string adminConn, string dbName)
    {
        await using var conn = new NpgsqlConnection(adminConn);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"CREATE DATABASE \"{dbName}\"";
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task DropDbAsync(string adminConn, string dbName)
    {
        await using var conn = new NpgsqlConnection(adminConn);
        await conn.OpenAsync();
        await using var term = conn.CreateCommand();
        term.CommandText = $"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{dbName}' AND pid <> pg_backend_pid();";
        await term.ExecuteNonQueryAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"DROP DATABASE IF EXISTS \"{dbName}\"";
        await cmd.ExecuteNonQueryAsync();
    }
}
