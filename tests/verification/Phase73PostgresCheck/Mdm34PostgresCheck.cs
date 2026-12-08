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
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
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
using Warehouse3PL.Infrastructure.Services.Billing;
using Warehouse3PL.WebApi.Middleware;

public static class Mdm34PostgresCheck
{
    private const string JwtSecret = "PgCheckSecretKeyForMdm34InvoicingAndPayments_1234567890!";
    private const string JwtIssuer = "Warehouse3PL.PgCheck";
    private const string JwtAudience = "Warehouse3PL.PgCheck";

    private sealed class Pg34Clock : IDateTimeProvider
    {
        public DateTime UtcNow => new(2026, 7, 20, 12, 0, 0, DateTimeKind.Utc);
    }

    public static async Task RunAsync(string baseConnectionString)
    {
        Console.WriteLine("\n[MDM-3.4] Running Invoicing, Payment & Locked Sequencing Verification (PG-126)...");
        var adminBuilder = new NpgsqlConnectionStringBuilder(baseConnectionString);
        var testDbName = $"mdm34_pg_{Guid.NewGuid():N}"[..24];
        await CreateDbAsync(adminBuilder.ConnectionString, testDbName);
        var targetBuilder = new NpgsqlConnectionStringBuilder(baseConnectionString) { Database = testDbName };

        try
        {
            await RunCoreAsync(targetBuilder.ConnectionString, baseConnectionString);
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await DropDbAsync(adminBuilder.ConnectionString, testDbName);
        }
    }

    private static async Task RunCoreAsync(string targetConn, string baseConnectionString)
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
            ["ObjectStorage:LocalRootPath"] = Path.Combine(Path.GetTempPath(), "mdm34-obj-storage"),
            ["CredentialVault:Provider"] = "HashiCorpVault",
            ["CredentialVault:ExternalVaultEndpoint"] = "https://vault.test.internal:8200",
            ["CredentialVault:KmsKeyIdentifier"] = "kms-prod-test-key-01",
            ["CredentialVault:VaultAuthMode"] = "TokenEnvVar"
        });

        builder.Services.AddApplicationServices();
        builder.Services.AddInfrastructureServices(builder.Configuration);
        builder.Services.AddSingleton<IDateTimeProvider, Pg34Clock>();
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

        // PG-126E: Idempotency key with conflicting payload rejected (409 Conflict) and original payment untouched
        var conflictPayResp = await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/payments", adminJwt, new
        {
            clientId,
            paymentReference = "PG34-WIRE-1",
            totalAmount = 999.00m,
            paymentMethod = PaymentMethod.WireTransfer,
            currency = "USD",
            idempotencyKey = "PG34-PAY-IDEM"
        }));
        if (conflictPayResp.StatusCode != HttpStatusCode.Conflict)
            throw new Exception($"PG-126E expected 409 Conflict on idempotency payload mismatch, got {conflictPayResp.StatusCode}");

        // Helper to seed issued US invoices directly for controlled PG-126F..L concurrency scenarios
        async Task<Guid> CreateIssuedUsInvoiceAsync(string invNumber, decimal amount)
        {
            using var sc = app.Services.CreateScope();
            sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
            var db = sc.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var inv = Invoice.Create(clientId, pUs.Id, invNumber, new DateTime(2026, 6, 15, 0, 0, 0, DateTimeKind.Utc), 30, "USD", facUsId);
            inv.LegalEntityId = leUsId;
            inv.SellerCountryCode = "US";
            inv.AddLine(InvoiceLine.Create(1, InvoiceChargeCategory.Storage, "Item", 1m, "UNIT", amount, amount));
            inv.Approve(superAdminId);
            inv.Issue(superAdminId);
            db.Invoices.Add(inv);
            await db.SaveChangesAsync();
            return inv.Id;
        }

        async Task<Guid> CreateIssuedCnAsync(Guid origInvId, string cnNumber, decimal amount)
        {
            using var sc = app.Services.CreateScope();
            sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
            var db = sc.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var cn = CreditNote.Create(clientId, origInvId, cnNumber, new DateTime(2026, 6, 15, 0, 0, 0, DateTimeKind.Utc), "USD", "PG34 Adj", legalEntityId: leUsId);
            cn.AddLine(CreditNoteLine.Create(1, "Adj", 1m, amount, amount));
            cn.Issue();
            db.CreditNotes.Add(cn);
            await db.SaveChangesAsync();
            return cn.Id;
        }

        // PG-126F: Automatic payment allocation vs credit-note application
        var invF = await CreateIssuedUsInvoiceAsync("INV-PG34-F", 100m);
        var cnF = await CreateIssuedCnAsync(invF, "CRN-PG34-F", 100m);
        var gateF = new Barrier(2);
        var taskF1 = Task.Run(async () =>
        {
            gateF.SignalAndWait();
            using var sc = app.Services.CreateScope();
            sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
            await sc.ServiceProvider.GetRequiredService<IAccountsReceivableService>().RecordPaymentAsync(
                new RecordCustomerPaymentRequest(clientId, "PG34-AUTO-F", 100m, PaymentMethod.Ach, Currency: "USD", AutoAllocate: true));
        });
        var taskF2 = Task.Run(async () =>
        {
            gateF.SignalAndWait();
            try
            {
                using var sc = app.Services.CreateScope();
                sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
                await sc.ServiceProvider.GetRequiredService<IInvoiceService>().ApplyCreditNoteToInvoiceAsync(cnF, invF, 100m);
            }
            catch (InvalidDomainStateException) { }
        });
        await Task.WhenAll(taskF1, taskF2);
        using (var scV = app.Services.CreateScope())
        {
            scV.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
            var db = scV.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var invCheck = await db.Invoices.AsNoTracking().SingleAsync(i => i.Id == invF);
            if (invCheck.PaidAmount + invCheck.CreditedAmount != 100m || invCheck.OutstandingBalance != 0m || invCheck.SubtotalAmount != 100m)
                throw new Exception($"PG-126F corrupted invoice state: paid={invCheck.PaidAmount}, cred={invCheck.CreditedAmount}, out={invCheck.OutstandingBalance}, sub={invCheck.SubtotalAmount}");
        }

        // PG-126G: Payment allocation vs concurrent reversal
        var invG1 = await CreateIssuedUsInvoiceAsync("INV-PG34-G1", 100m);
        var invG2 = await CreateIssuedUsInvoiceAsync("INV-PG34-G2", 100m);
        Guid payGId;
        using (var sc = app.Services.CreateScope())
        {
            sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
            var ar = sc.ServiceProvider.GetRequiredService<IAccountsReceivableService>();
            var p = await ar.RecordPaymentAsync(new RecordCustomerPaymentRequest(clientId, "PG34-G", 200m, PaymentMethod.Ach, Currency: "USD"));
            payGId = p.Id;
            await ar.AllocatePaymentAsync(payGId, invG1, 100m);
        }
        var gateG = new Barrier(2);
        var taskG1 = Task.Run(async () =>
        {
            gateG.SignalAndWait();
            try
            {
                using var sc = app.Services.CreateScope();
                sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
                await sc.ServiceProvider.GetRequiredService<IAccountsReceivableService>().AllocatePaymentAsync(payGId, invG2, 100m);
            }
            catch (InvalidDomainStateException) { }
        });
        var taskG2 = Task.Run(async () =>
        {
            gateG.SignalAndWait();
            using var sc = app.Services.CreateScope();
            sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
            await sc.ServiceProvider.GetRequiredService<IAccountsReceivableService>().ReversePaymentAsync(payGId, "Concurrent reversal");
        });
        await Task.WhenAll(taskG1, taskG2);
        using (var scV = app.Services.CreateScope())
        {
            scV.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
            var db = scV.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var pCheck = await db.CustomerPayments.AsNoTracking().Include(p => p.Allocations).SingleAsync(p => p.Id == payGId);
            var iG1 = await db.Invoices.AsNoTracking().SingleAsync(i => i.Id == invG1);
            var iG2 = await db.Invoices.AsNoTracking().SingleAsync(i => i.Id == invG2);
            if (!pCheck.IsReversed || iG1.PaidAmount != 0m || iG2.PaidAmount != 0m || pCheck.Allocations.Any(a => !a.IsReversed))
                throw new Exception($"PG-126G inconsistent reversal state: isRev={pCheck.IsReversed}, iG1={iG1.PaidAmount}, iG2={iG2.PaidAmount}");
        }

        // PG-126H: Payment allocation to different invoices using the same payment
        var invH1 = await CreateIssuedUsInvoiceAsync("INV-PG34-H1", 100m);
        var invH2 = await CreateIssuedUsInvoiceAsync("INV-PG34-H2", 100m);
        Guid payHId;
        using (var sc = app.Services.CreateScope())
        {
            sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
            payHId = (await sc.ServiceProvider.GetRequiredService<IAccountsReceivableService>()
                .RecordPaymentAsync(new RecordCustomerPaymentRequest(clientId, "PG34-H", 100m, PaymentMethod.Ach, Currency: "USD"))).Id;
        }
        var gateH = new Barrier(2);
        int winH = 0, failH = 0;
        var taskH1 = Task.Run(async () =>
        {
            gateH.SignalAndWait();
            try
            {
                using var sc = app.Services.CreateScope();
                sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
                await sc.ServiceProvider.GetRequiredService<IAccountsReceivableService>().AllocatePaymentAsync(payHId, invH1, 100m);
                Interlocked.Increment(ref winH);
            }
            catch (InvalidDomainStateException) { Interlocked.Increment(ref failH); }
        });
        var taskH2 = Task.Run(async () =>
        {
            gateH.SignalAndWait();
            try
            {
                using var sc = app.Services.CreateScope();
                sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
                await sc.ServiceProvider.GetRequiredService<IAccountsReceivableService>().AllocatePaymentAsync(payHId, invH2, 100m);
                Interlocked.Increment(ref winH);
            }
            catch (InvalidDomainStateException) { Interlocked.Increment(ref failH); }
        });
        await Task.WhenAll(taskH1, taskH2);
        if (winH != 1 || failH != 1) throw new Exception($"PG-126H expected 1 winner/1 loser, got win={winH}, fail={failH}");

        // PG-126I: Concurrent credit-note application to different invoices
        var invI1 = await CreateIssuedUsInvoiceAsync("INV-PG34-I1", 100m);
        var invI2 = await CreateIssuedUsInvoiceAsync("INV-PG34-I2", 100m);
        var cnI = await CreateIssuedCnAsync(invI1, "CRN-PG34-I", 100m);
        var gateI = new Barrier(2);
        int winI = 0, failI = 0;
        var taskI1 = Task.Run(async () =>
        {
            gateI.SignalAndWait();
            try
            {
                using var sc = app.Services.CreateScope();
                sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
                await sc.ServiceProvider.GetRequiredService<IInvoiceService>().ApplyCreditNoteToInvoiceAsync(cnI, invI1, 100m);
                Interlocked.Increment(ref winI);
            }
            catch (InvalidDomainStateException) { Interlocked.Increment(ref failI); }
        });
        var taskI2 = Task.Run(async () =>
        {
            gateI.SignalAndWait();
            try
            {
                using var sc = app.Services.CreateScope();
                sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
                await sc.ServiceProvider.GetRequiredService<IInvoiceService>().ApplyCreditNoteToInvoiceAsync(cnI, invI2, 100m);
                Interlocked.Increment(ref winI);
            }
            catch (InvalidDomainStateException) { Interlocked.Increment(ref failI); }
        });
        await Task.WhenAll(taskI1, taskI2);
        if (winI != 1 || failI != 1) throw new Exception($"PG-126I expected 1 winner/1 loser, got win={winI}, fail={failI}");
        using (var scV = app.Services.CreateScope())
        {
            scV.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
            var db = scV.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var cnCheck = await db.CreditNotes.AsNoTracking().SingleAsync(c => c.Id == cnI);
            var i1Check = await db.Invoices.AsNoTracking().SingleAsync(i => i.Id == invI1);
            var i2Check = await db.Invoices.AsNoTracking().SingleAsync(i => i.Id == invI2);
            if (cnCheck.AllocatedAmount != 100m || cnCheck.Status != CreditNoteStatus.Applied || i1Check.CreditedAmount + i2Check.CreditedAmount != 100m)
                throw new Exception($"PG-126I persisted state mismatch: cnAlloc={cnCheck.AllocatedAmount}, i1={i1Check.CreditedAmount}, i2={i2Check.CreditedAmount}");
        }

        // PG-126J: Credit-note application vs credit-note void
        var invJ = await CreateIssuedUsInvoiceAsync("INV-PG34-J", 100m);
        var cnJ = await CreateIssuedCnAsync(invJ, "CRN-PG34-J", 100m);
        var gateJ = new Barrier(2);
        int winJ = 0, failJ = 0;
        var taskJ1 = Task.Run(async () =>
        {
            gateJ.SignalAndWait();
            try
            {
                using var sc = app.Services.CreateScope();
                sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
                await sc.ServiceProvider.GetRequiredService<IInvoiceService>().ApplyCreditNoteToInvoiceAsync(cnJ, invJ, 100m);
                Interlocked.Increment(ref winJ);
            }
            catch (InvalidDomainStateException) { Interlocked.Increment(ref failJ); }
        });
        var taskJ2 = Task.Run(async () =>
        {
            gateJ.SignalAndWait();
            try
            {
                using var sc = app.Services.CreateScope();
                sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
                await sc.ServiceProvider.GetRequiredService<IInvoiceService>().VoidCreditNoteAsync(cnJ, "Concurrent void");
                Interlocked.Increment(ref winJ);
            }
            catch (InvalidDomainStateException) { Interlocked.Increment(ref failJ); }
        });
        await Task.WhenAll(taskJ1, taskJ2);
        if (winJ != 1 || failJ != 1) throw new Exception($"PG-126J expected 1 winner/1 loser, got win={winJ}, fail={failJ}");
        using (var scV = app.Services.CreateScope())
        {
            scV.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
            var db = scV.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var cnCheck = await db.CreditNotes.AsNoTracking().SingleAsync(c => c.Id == cnJ);
            var invCheck = await db.Invoices.AsNoTracking().SingleAsync(i => i.Id == invJ);
            var validApplied = cnCheck.Status == CreditNoteStatus.Applied && invCheck.CreditedAmount == 100m;
            var validVoided = cnCheck.Status == CreditNoteStatus.Voided && invCheck.CreditedAmount == 0m;
            if (!validApplied && !validVoided)
                throw new Exception($"PG-126J inconsistent persisted state: cnStatus={cnCheck.Status}, credited={invCheck.CreditedAmount}");
        }

        // PG-126K: Invoice void vs payment allocation
        var invK = await CreateIssuedUsInvoiceAsync("INV-PG34-K", 100m);
        Guid payKId;
        using (var sc = app.Services.CreateScope())
        {
            sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
            payKId = (await sc.ServiceProvider.GetRequiredService<IAccountsReceivableService>()
                .RecordPaymentAsync(new RecordCustomerPaymentRequest(clientId, "PG34-K", 100m, PaymentMethod.Ach, Currency: "USD"))).Id;
        }
        var gateK = new Barrier(2);
        int winK = 0, failK = 0;
        var taskK1 = Task.Run(async () =>
        {
            gateK.SignalAndWait();
            try
            {
                using var sc = app.Services.CreateScope();
                sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
                await sc.ServiceProvider.GetRequiredService<IInvoiceService>().VoidInvoiceAsync(invK, superAdminId, "Concurrent void");
                Interlocked.Increment(ref winK);
            }
            catch (InvalidDomainStateException) { Interlocked.Increment(ref failK); }
        });
        var taskK2 = Task.Run(async () =>
        {
            gateK.SignalAndWait();
            try
            {
                using var sc = app.Services.CreateScope();
                sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
                await sc.ServiceProvider.GetRequiredService<IAccountsReceivableService>().AllocatePaymentAsync(payKId, invK, 100m);
                Interlocked.Increment(ref winK);
            }
            catch (InvalidDomainStateException) { Interlocked.Increment(ref failK); }
        });
        await Task.WhenAll(taskK1, taskK2);
        if (winK != 1 || failK != 1) throw new Exception($"PG-126K expected 1 winner/1 loser, got win={winK}, fail={failK}");
        using (var scV = app.Services.CreateScope())
        {
            scV.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
            var db = scV.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var invCheck = await db.Invoices.AsNoTracking().SingleAsync(i => i.Id == invK);
            var validVoided = invCheck.Status == InvoiceStatus.Voided && invCheck.PaidAmount == 0m;
            var validPaid = invCheck.Status == InvoiceStatus.Paid && invCheck.PaidAmount == 100m;
            if (!validVoided && !validPaid)
                throw new Exception($"PG-126K inconsistent persisted state: status={invCheck.Status}, paid={invCheck.PaidAmount}");
        }

        // PG-126L: Multi-LE sequence isolation for same client on PostgreSQL + full rollback on failure
        var invL = await CreateIssuedUsInvoiceAsync("INV-PG34-L", 100m);
        Guid payLId;
        using (var sc = app.Services.CreateScope())
        {
            sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
            payLId = (await sc.ServiceProvider.GetRequiredService<IAccountsReceivableService>()
                .RecordPaymentAsync(new RecordCustomerPaymentRequest(clientId, "PG34-L", 100m, PaymentMethod.Ach, Currency: "USD"))).Id;
        }

        using (var scL = app.Services.CreateScope())
        {
            var db = scL.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var leUs2 = LegalEntity.Create("LE-US34-2", "US 3PL Second LLC", null, "US", TaxIdentifierType.EIN, "12-7654321", "200 Oak St", null, "Dallas", "TX", "75201", false, null, "USD");
            db.LegalEntities.Add(leUs2);
            var facUs2 = new Facility { FacilityCode = $"US2-{Guid.NewGuid():N}"[..12], Name = "US Hub 2", CountryCode = "US", Timezone = "America/Chicago", DefaultLegalEntityId = leUs2.Id, DefaultCurrencyCode = "USD", IsActive = true };
            db.Facilities.Add(facUs2);
            db.TaxRateRules.Add(TaxRateRule.Create(jurUsId, leUs2.Id, $"RUS34B-{Guid.NewGuid():N}"[..12], "US Sales Tax 2", TaxType.SalesTax, TaxExemptionStatus.Taxable, TaxCalculationBasis.NetAmount, 8.25m, null, t0, null, "Ref"));
            var pUs3 = BillingPeriod.Create(clientId, "2026-07-PG34-LE2", "US July LE2", tUsStart.AddMonths(2), tUsEnd.AddMonths(2), facilityId: facUs2.Id);
            db.BillingPeriods.Add(pUs3);
            var actLe2 = BillableActivity.Create(clientId, facUs2.Id, BillableActivityType.InboundReceiving, "Rec", Guid.NewGuid(), "REC-LE2", 1m, "PALLET", tUsStart.AddMonths(2).AddDays(1), "PG34-LE2-1", "S", pUs3.Id);
            actLe2.Rate(100m, 100m, "USD");
            db.BillableActivities.Add(actLe2);
            await db.SaveChangesAsync();

            scL.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
            var runLe2 = await scL.ServiceProvider.GetRequiredService<IBillingRunService>().ExecuteBillingRunAsync(
                new BillingRunRequest(clientId, pUs3.Id, superAdminId, facUs2.Id, LegalEntityId: leUs2.Id, TaxJurisdictionId: jurUsId));
            if (runLe2.InvoiceSummaries.Count != 1 || !runLe2.InvoiceSummaries[0].InvoiceNumber.StartsWith("INV-2026-PG34CLI-000001", StringComparison.Ordinal))
                throw new Exception($"PG-126L expected independent LE sequence INV-2026-PG34CLI-000001, got {runLe2.InvoiceSummaries.FirstOrDefault()?.InvoiceNumber}");

            // Caller-owned transaction rollback test (via ExecutionStrategy for NpgsqlRetryingExecutionStrategy)
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await db.BeginTransactionAsync();
                try
                {
                    await scL.ServiceProvider.GetRequiredService<IAccountsReceivableService>().AllocatePaymentAsync(payLId, invL, 100m);
                    throw new InvalidOperationException("Simulated mid-transaction failure");
                }
                catch (InvalidOperationException)
                {
                    await db.RollbackTransactionAsync();
                }
            });
        }
        using (var scV = app.Services.CreateScope())
        {
            scV.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
            var db = scV.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var pCheck = await db.CustomerPayments.AsNoTracking().SingleAsync(p => p.Id == payLId);
            var iCheck = await db.Invoices.AsNoTracking().SingleAsync(i => i.Id == invL);
            if (pCheck.AllocatedAmount != 0m || iCheck.PaidAmount != 0m)
                throw new Exception($"PG-126L rollback failed: payAlloc={pCheck.AllocatedAmount}, invPaid={iCheck.PaidAmount}");
        }

        // PG-126M (F02): Caller-owned reversal membership change, void after partial credit, and conflicting AutoAllocate
        var invM1 = await CreateIssuedUsInvoiceAsync("INV-PG34-M1", 100m);
        var invM2 = await CreateIssuedUsInvoiceAsync("INV-PG34-M2", 100m);
        var cnM = await CreateIssuedCnAsync(invM1, "CRN-PG34-M", 25m);
        Guid payMId;
        using (var sc = app.Services.CreateScope())
        {
            sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
            var invSvc = sc.ServiceProvider.GetRequiredService<IInvoiceService>();
            await invSvc.ApplyCreditNoteToInvoiceAsync(cnM, invM1, 25m);
            try
            {
                await invSvc.VoidInvoiceAsync(invM1, superAdminId, "Void after partial credit");
                throw new Exception("PG-126M expected InvalidDomainStateException when voiding invoice with active credit.");
            }
            catch (InvalidDomainStateException) { }

            var ar = sc.ServiceProvider.GetRequiredService<IAccountsReceivableService>();
            var payM = await ar.RecordPaymentAsync(new RecordCustomerPaymentRequest(
                clientId, "PG34-M-AUTO", 150m, PaymentMethod.Ach, Currency: "USD", AutoAllocate: false, IdempotencyKey: "PG34-M-IDEM"));
            payMId = payM.Id;
            await ar.AllocatePaymentAsync(payMId, invM1, 75m);

            var conflictAutoResp = await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/payments", adminJwt, new
            {
                clientId,
                paymentReference = "PG34-M-AUTO",
                totalAmount = 150m,
                paymentMethod = PaymentMethod.Ach,
                currency = "USD",
                autoAllocate = true,
                idempotencyKey = "PG34-M-IDEM"
            }));
            if (conflictAutoResp.StatusCode != HttpStatusCode.Conflict)
                throw new Exception($"PG-126M expected 409 Conflict on conflicting AutoAllocate instruction, got {conflictAutoResp.StatusCode}");
        }

        // Controlled caller-owned transaction reversal membership change:
        // scHold locks invM1 FOR UPDATE; scCaller (in caller-owned tx) starts ReversePaymentAsync(payMId) and blocks on invM1;
        // scAlloc allocates payMId -> invM2 and commits; scHold releases invM1; scCaller unblocks, detects membership change, and throws ConcurrencyException without acquiring invM2 lock.
        var holdInv1Started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var callerRevStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allocM2Committed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var holdTask = Task.Run(async () =>
        {
            using var scHold = app.Services.CreateScope();
            var dbHold = scHold.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await dbHold.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await dbHold.BeginTransactionAsync();
                try
                {
                    await dbHold.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM invoices WHERE invoice_id = {invM1} FOR UPDATE");
                    holdInv1Started.SetResult();
                    await allocM2Committed.Task;
                    await Task.Delay(150);
                }
                finally
                {
                    await dbHold.RollbackTransactionAsync();
                }
            });
        });

        await holdInv1Started.Task;
        var callerRevTask = Task.Run(async () =>
        {
            using var scCaller = app.Services.CreateScope();
            scCaller.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
            var dbCaller = scCaller.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var arCaller = scCaller.ServiceProvider.GetRequiredService<IAccountsReceivableService>();
            await dbCaller.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await dbCaller.BeginTransactionAsync();
                try
                {
                    callerRevStarted.TrySetResult();
                    await arCaller.ReversePaymentAsync(payMId, "Caller-owned race");
                    throw new Exception("PG-126M expected ConcurrencyException on caller-owned reversal membership change.");
                }
                catch (ConcurrencyException ex) when (ex.Code == "PAYMENT_ALLOCATION_MEMBERSHIP_CHANGED")
                {
                    // Expected
                }
                finally
                {
                    await dbCaller.RollbackTransactionAsync();
                }
            });
        });

        await callerRevStarted.Task;
        // Wait deterministically until callerRevTask has read preInvoiceIds and is blocked on invM1's FOR UPDATE lock
        using (var scWait = app.Services.CreateScope())
        {
            var dbWait = scWait.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (DateTime.UtcNow < deadline)
            {
                var blocked = await dbWait.Database
                    .SqlQueryRaw<int>("SELECT COUNT(*)::int AS \"Value\" FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock' AND state = 'active'")
                    .FirstAsync();
                if (blocked > 0)
                {
                    break;
                }
                await Task.Delay(25);
            }
        }
        using (var scAlloc = app.Services.CreateScope())
        {
            scAlloc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
            await scAlloc.ServiceProvider.GetRequiredService<IAccountsReceivableService>().AllocatePaymentAsync(payMId, invM2, 50m);
        }
        allocM2Committed.SetResult();
        await Task.WhenAll(holdTask, callerRevTask);

        // PG-126N (F03): Populated pre-MDM-3.4 PostgreSQL upgrade verification
        await VerifyPreUpgradeSequenceContinuityAsync(baseConnectionString, targetConn);

        Console.WriteLine("  [PASS] PG-126: MDM-3.4 NP (2083/84, 13% VAT, CBMS) & US (2026, 8.25%) sequencing, Invoices/Payments APIs, idempotency conflict, R02/F02 concurrency matrix & F03 upgrade continuity passed.");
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

    private static async Task VerifyPreUpgradeSequenceContinuityAsync(string baseConnectionString, string _)
    {
        var adminBuilder = new NpgsqlConnectionStringBuilder(baseConnectionString);
        var upgDbName = $"mdm34_upg_{Guid.NewGuid():N}"[..24];
        await CreateDbAsync(adminBuilder.ConnectionString, upgDbName);
        var upgBuilder = new NpgsqlConnectionStringBuilder(baseConnectionString) { Database = upgDbName };

        try
        {
            var upgCfg = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:DefaultConnection"] = upgBuilder.ConnectionString,
                    ["Cache:EnableDistributedCache"] = "false",
                    ["Redis:EnableRedis"] = "false"
                })
                .Build();
            var upgServices = new ServiceCollection();
            upgServices.AddLogging();
            upgServices.AddApplicationServices();
            upgServices.AddInfrastructureServices(upgCfg);
            await using var upgSp = upgServices.BuildServiceProvider();

            ApplicationDbContext CreateUpgDb(IServiceScope sc)
            {
                return sc.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            }

            Guid upgClientId, leOldId, leNewId, periodId, facOldId, facNewId;
            var t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

            // 1. Migrate ONLY to pre-MDM-3.4 baseline (20261203151537_Mdm32C01SnapshotProvenance) and populate historical data
            using (var preSc = upgSp.CreateScope())
            {
                var preDb = CreateUpgDb(preSc);
                await preDb.GetService<IMigrator>().MigrateAsync("20261203151537_Mdm32C01SnapshotProvenance");

                preDb.CountryProfiles.Add(CountryProfile.Create("US", "USA", "840", "United States", "USD", "America/New_York", AddressSchemaType.UsStateZip, @"^\d{5}$", null, PrimaryCalendarSystem.Gregorian, FiscalCalendarSystem.Gregorian, 1));
                preDb.Currencies.Add(new CurrencyMaster { CurrencyCode = "USD", NumericCode = "840", Name = "US Dollar", Symbol = "$", MinorUnits = 2, IsActive = true });

                var leOld = LegalEntity.Create("LE-OLD", "Historical US LLC", null, "US", TaxIdentifierType.EIN, "12-1111111", "1 Old St", null, "Chicago", "IL", "60601", false, null, "USD");
                var leNew = LegalEntity.Create("LE-NEW", "New US LLC", null, "US", TaxIdentifierType.EIN, "12-2222222", "2 New St", null, "Dallas", "TX", "75201", false, null, "USD");
                preDb.LegalEntities.AddRange(leOld, leNew);
                leOldId = leOld.Id;
                leNewId = leNew.Id;

                var facOld = new Facility { FacilityCode = "UPG-OLD", Name = "Old Hub", CountryCode = "US", Timezone = "America/Chicago", DefaultLegalEntityId = leOld.Id, DefaultCurrencyCode = "USD", IsActive = true };
                var facNew = new Facility { FacilityCode = "UPG-NEW", Name = "New Hub", CountryCode = "US", Timezone = "America/Chicago", DefaultLegalEntityId = leNew.Id, DefaultCurrencyCode = "USD", IsActive = true };
                preDb.Facilities.AddRange(facOld, facNew);
                facOldId = facOld.Id;
                facNewId = facNew.Id;

                var cli = new Client { AccountCode = "UPGCLI", NormalizedAccountCode = "UPGCLI", CompanyName = "Upgrade Client", Currency = "USD", Status = ClientStatus.Active };
                preDb.Clients.Add(cli);
                upgClientId = cli.Id;

                var period = BillingPeriod.Create(cli.Id, "2026-01-UPG", "Jan 2026", t0, t0.AddMonths(1));
                preDb.BillingPeriods.Add(period);
                periodId = period.Id;

                await preDb.SaveChangesAsync();

                // Insert legacy pre-MDM-3.4 invoice_sequences (without legal_entity_id/country_code columns) + 5 historical invoices + 2 credit notes
                await preDb.Database.ExecuteSqlInterpolatedAsync(
                    $@"INSERT INTO invoice_sequences (sequence_id, client_id, fiscal_year, prefix, last_sequence_number, created_at)
                       VALUES ({Guid.NewGuid()}, {upgClientId}, 2026, 'INV', 5, {t0}),
                              ({Guid.NewGuid()}, {upgClientId}, 2026, 'CRN', 2, {t0})");

                Guid? firstInvId = null;
                for (int n = 1; n <= 5; n++)
                {
                    var inv = Invoice.Create(upgClientId, periodId, $"INV-2026-UPGCLI-{n:D6}", t0.AddDays(n), 30, "USD", facOldId);
                    inv.LegalEntityId = leOldId;
                    inv.SellerCountryCode = "US";
                    inv.AddLine(InvoiceLine.Create(1, InvoiceChargeCategory.Storage, "Hist", 1m, "UNIT", 100m, 100m));
                    preDb.Invoices.Add(inv);
                    firstInvId ??= inv.Id;
                }

                await preDb.SaveChangesAsync();

                for (int n = 1; n <= 2; n++)
                {
                    await preDb.Database.ExecuteSqlInterpolatedAsync(
                        $@"INSERT INTO credit_notes (credit_note_id, client_id, original_invoice_id, credit_note_number, status, issue_date, currency, total_amount, allocated_amount, unallocated_amount, reason, created_at)
                           VALUES ({Guid.NewGuid()}, {upgClientId}, {firstInvId!.Value}, {$"CRN-2026-UPGCLI-{n:D6}"}, 'Issued', {t0.AddDays(10 + n)}, 'USD', 10.0, 0.0, 10.0, 'Hist CN', {t0})");
                }
            }

            // 2. Apply all MDM-3.4 migrations (Mdm34LockedInvoiceSequencing -> Mdm34R03SequenceOwnershipScope -> Mdm34F02F03AutoAllocateAndSequenceReconciliation)
            using (var upgSc = upgSp.CreateScope())
            {
                var upgDb = CreateUpgDb(upgSc);
                await upgDb.Database.MigrateAsync();

                // Historical documents must remain untouched
                var histInvs = await upgDb.Invoices.IgnoreQueryFilters().AsNoTracking()
                    .Where(i => i.ClientId == upgClientId)
                    .Select(i => i.InvoiceNumber)
                    .OrderBy(x => x)
                    .ToListAsync();
                if (!histInvs.SequenceEqual(["INV-2026-UPGCLI-000001", "INV-2026-UPGCLI-000002", "INV-2026-UPGCLI-000003", "INV-2026-UPGCLI-000004", "INV-2026-UPGCLI-000005"]))
                    throw new Exception($"PG-126N historical invoices altered during upgrade: {string.Join(", ", histInvs)}");

                // DryRun preview for leOld must be INV-2026-UPGCLI-000006, and leNew must be INV-2026-UPGCLI-000001
                var prevOld = await InvoiceSequenceAllocator.PreviewNumbersAsync(upgDb, upgClientId, 2026, "INV", "UPGCLI", 1, CancellationToken.None, "2026", "US", leOldId);
                var prevCrnOld = await InvoiceSequenceAllocator.PreviewNumbersAsync(upgDb, upgClientId, 2026, "CRN", "UPGCLI", 1, CancellationToken.None, "2026", "US", leOldId);
                var prevNew = await InvoiceSequenceAllocator.PreviewNumbersAsync(upgDb, upgClientId, 2026, "INV", "UPGCLI", 1, CancellationToken.None, "2026", "US", leNewId);

                if (prevOld[0] != "INV-2026-UPGCLI-000006" || prevCrnOld[0] != "CRN-2026-UPGCLI-000003" || prevNew[0] != "INV-2026-UPGCLI-000001")
                    throw new Exception($"PG-126N post-upgrade preview mismatch: oldInv={prevOld[0]}, oldCrn={prevCrnOld[0]}, newInv={prevNew[0]}");

                // Rollback check: allocate inside ExecutionStrategy tx and roll back -> sequence must remain at 5
                await upgDb.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
                {
                    await upgDb.BeginTransactionAsync();
                    try
                    {
                        var rolledBack = await InvoiceSequenceAllocator.AllocateNumbersAsync(upgDb, upgClientId, 2026, "INV", "UPGCLI", 1, CancellationToken.None, "2026", "US", leOldId);
                        if (rolledBack[0] != "INV-2026-UPGCLI-000006")
                            throw new Exception($"PG-126N expected 000006 before rollback, got {rolledBack[0]}");
                        await upgDb.SaveChangesAsync();
                        throw new InvalidOperationException("Simulated upgrade allocation rollback");
                    }
                    catch (InvalidOperationException)
                    {
                        await upgDb.RollbackTransactionAsync();
                    }
                });
            }

            // 3. Concurrent allocation against migrated sequence state for leOld (2 parallel workers -> 000006, 000007) and leNew (000001)
            var concGate = new Barrier(3);
            var allocTasks = new[]
            {
                Task.Run(async () =>
                {
                    concGate.SignalAndWait();
                    using var sc = upgSp.CreateScope();
                    var db = CreateUpgDb(sc);
                    return await db.ExecuteWithFinancialLocksAsync(
                        sequenceScopes: new[] { new SequenceLockScope(upgClientId, leOldId, "US", 2026, "INV") },
                        action: async () =>
                        {
                            var nums = await InvoiceSequenceAllocator.AllocateNumbersAsync(db, upgClientId, 2026, "INV", "UPGCLI", 1, CancellationToken.None, "2026", "US", leOldId);
                            await db.SaveChangesAsync();
                            return nums[0];
                        });
                }),
                Task.Run(async () =>
                {
                    concGate.SignalAndWait();
                    using var sc = upgSp.CreateScope();
                    var db = CreateUpgDb(sc);
                    return await db.ExecuteWithFinancialLocksAsync(
                        sequenceScopes: new[] { new SequenceLockScope(upgClientId, leOldId, "US", 2026, "INV") },
                        action: async () =>
                        {
                            var nums = await InvoiceSequenceAllocator.AllocateNumbersAsync(db, upgClientId, 2026, "INV", "UPGCLI", 1, CancellationToken.None, "2026", "US", leOldId);
                            await db.SaveChangesAsync();
                            return nums[0];
                        });
                }),
                Task.Run(async () =>
                {
                    concGate.SignalAndWait();
                    using var sc = upgSp.CreateScope();
                    var db = CreateUpgDb(sc);
                    return await db.ExecuteWithFinancialLocksAsync(
                        sequenceScopes: new[] { new SequenceLockScope(upgClientId, leNewId, "US", 2026, "INV") },
                        action: async () =>
                        {
                            var nums = await InvoiceSequenceAllocator.AllocateNumbersAsync(db, upgClientId, 2026, "INV", "UPGCLI", 1, CancellationToken.None, "2026", "US", leNewId);
                            await db.SaveChangesAsync();
                            return nums[0];
                        });
                })
            };

            var allocResults = await Task.WhenAll(allocTasks);
            var oldResults = allocResults.Take(2).OrderBy(x => x).ToArray();
            if (!oldResults.SequenceEqual(["INV-2026-UPGCLI-000006", "INV-2026-UPGCLI-000007"]) || allocResults[2] != "INV-2026-UPGCLI-000001")
                throw new Exception($"PG-126N concurrent post-upgrade allocation mismatch: {string.Join(", ", allocResults)}");
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await DropDbAsync(adminBuilder.ConnectionString, upgDbName);
        }
    }
}
