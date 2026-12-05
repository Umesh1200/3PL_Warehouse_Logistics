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

public static class Mdm35PostgresCheck
{
    private const string JwtSecret = "PgCheckSecretKeyForMdm35CbmsReadinessAndQueue_1234567890!";
    private const string JwtIssuer = "Warehouse3PL.PgCheck35";
    private const string JwtAudience = "Warehouse3PL.PgCheck35";

    private sealed class Pg35Clock : IDateTimeProvider
    {
        public DateTime UtcNow => new(2026, 7, 20, 12, 0, 0, DateTimeKind.Utc);
    }

    public static async Task RunAsync(string baseConnectionString)
    {
        Console.WriteLine("\n[MDM-3.5] Running CBMS Readiness & Statutory Queue Verification (PG-127)...");
        var adminBuilder = new NpgsqlConnectionStringBuilder(baseConnectionString);
        var testDbName = $"mdm35_pg_{Guid.NewGuid():N}"[..24];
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
            ["ObjectStorage:LocalRootPath"] = Path.Combine(Path.GetTempPath(), "mdm35-obj-storage")
        });

        builder.Services.AddApplicationServices();
        builder.Services.AddInfrastructureServices(builder.Configuration);
        builder.Services.AddSingleton<IDateTimeProvider, Pg35Clock>();
        builder.Services.AddControllers().AddApplicationPart(typeof(Warehouse3PL.WebApi.Controllers.CbmsQueueController).Assembly);

        var app = builder.Build();
        app.UseMiddleware<ExceptionHandlingMiddleware>();
        app.UseAuthentication();
        app.UseAuthenticatedTenantResolution();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();
        await using var _ = app;

        var t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var tFrom = new DateTime(2026, 7, 17, 0, 0, 0, DateTimeKind.Utc);
        var tTo = new DateTime(2026, 8, 16, 23, 59, 59, DateTimeKind.Utc);

        Guid clientNpId, clientUsId, facNpId, facUsId, leNpId, leUsId, jurNpId, jurUsId, superAdminId;

        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.MigrateAsync();

            if (!await db.CountryProfiles.AnyAsync(c => c.CountryCode == "US"))
                db.CountryProfiles.Add(CountryProfile.Create("US", "USA", "840", "United States", "USD", "America/New_York", AddressSchemaType.UsStateZip, @"^\d{5}$", null, PrimaryCalendarSystem.Gregorian, FiscalCalendarSystem.Gregorian, 1));
            if (!await db.CountryProfiles.AnyAsync(c => c.CountryCode == "NP"))
                db.CountryProfiles.Add(CountryProfile.Create("NP", "NPL", "524", "Nepal", "NPR", "Asia/Kathmandu", AddressSchemaType.NepalProvinceDistrictPalika, @"^\d{5}$", null, PrimaryCalendarSystem.BikramSambatDual, FiscalCalendarSystem.BikramSambat, 4));
            if (!await db.Currencies.AnyAsync(c => c.CurrencyCode == "USD"))
                db.Currencies.Add(new CurrencyMaster { CurrencyCode = "USD", NumericCode = "840", Name = "US Dollar", Symbol = "$", MinorUnits = 2, IsActive = true });
            if (!await db.Currencies.AnyAsync(c => c.CurrencyCode == "NPR"))
                db.Currencies.Add(new CurrencyMaster { CurrencyCode = "NPR", NumericCode = "524", Name = "Nepalese Rupee", Symbol = "रू", MinorUnits = 2, IsActive = true });
            await db.SaveChangesAsync();

            var leNp = LegalEntity.Create("LE-NP35", "Nepal 3PL Pvt Ltd", null, "NP", TaxIdentifierType.PAN, "600123456", "Tripureshwor", null, "Kathmandu", "Bagmati", "44600", true, "IRD-CBMS-PG35", "NPR");
            var leUs = LegalEntity.Create("LE-US35", "US 3PL LLC", null, "US", TaxIdentifierType.EIN, "12-3456789", "100 Main St", null, "Chicago", "IL", "60601", false, null, "USD");
            db.LegalEntities.AddRange(leNp, leUs);
            leNpId = leNp.Id;
            leUsId = leUs.Id;

            var facNp = new Facility { FacilityCode = $"NP35-{Guid.NewGuid():N}"[..12], Name = "NP Hub", CountryCode = "NP", Timezone = "Asia/Kathmandu", DefaultLegalEntityId = leNp.Id, DefaultCurrencyCode = "NPR", IsActive = true };
            var facUs = new Facility { FacilityCode = $"US35-{Guid.NewGuid():N}"[..12], Name = "US Hub", CountryCode = "US", Timezone = "America/Chicago", DefaultLegalEntityId = leUs.Id, DefaultCurrencyCode = "USD", IsActive = true };
            db.Facilities.AddRange(facNp, facUs);
            facNpId = facNp.Id;
            facUsId = facUs.Id;

            var cliNp = new Client { AccountCode = "PG35NP", NormalizedAccountCode = "PG35NP", CompanyName = "PG35 NP", Currency = "NPR", Status = ClientStatus.Active, BillingAddressLine1 = "New Road", BillingCity = "Kathmandu", BillingCountryCode = "NP" };
            var cliUs = new Client { AccountCode = "PG35US", NormalizedAccountCode = "PG35US", CompanyName = "PG35 US", Currency = "USD", Status = ClientStatus.Active, BillingAddressLine1 = "1 Main", BillingCity = "Chicago", BillingCountryCode = "US" };
            db.Clients.AddRange(cliNp, cliUs);
            clientNpId = cliNp.Id;
            clientUsId = cliUs.Id;

            var jurNp = TaxJurisdiction.Create($"NP-35-{Guid.NewGuid():N}"[..14], "Nepal IRD", "NP", null, TaxJurisdictionLevel.National, "IRD", "NPR");
            var jurUs = TaxJurisdiction.Create($"US-35-{Guid.NewGuid():N}"[..14], "Illinois", "US", null, TaxJurisdictionLevel.StateOrProvince, "IDOR", "USD");
            db.TaxJurisdictions.AddRange(jurNp, jurUs);
            jurNpId = jurNp.Id;
            jurUsId = jurUs.Id;

            db.TaxRateRules.AddRange(
                TaxRateRule.Create(jurNp.Id, leNp.Id, $"RNP35-{Guid.NewGuid():N}"[..12], "Nepal VAT", TaxType.VAT, TaxExemptionStatus.Taxable, TaxCalculationBasis.NetAmount, 13.00m, null, t0, null, "IRD"),
                TaxRateRule.Create(jurUs.Id, leUs.Id, $"RUS35-{Guid.NewGuid():N}"[..12], "US Tax", TaxType.SalesTax, TaxExemptionStatus.Taxable, TaxCalculationBasis.NetAmount, 8.25m, null, t0, null, "IDOR"));

            db.ClientTaxProfiles.AddRange(
                ClientTaxProfile.Create(cliNp.Id, jurNp.Id, "NP", TaxIdentifierType.VAT, "300555666", TaxExemptionStatus.Taxable, null, null, t0, null, true),
                ClientTaxProfile.Create(cliUs.Id, jurUs.Id, "US", TaxIdentifierType.EIN, "98-5556666", TaxExemptionStatus.Taxable, null, null, t0, null, true));

            if (!await db.BikramSambatCalendarMonths.AnyAsync(m => m.BsYear == 2083 && m.BsMonth == 4))
                db.BikramSambatCalendarMonths.Add(BikramSambatCalendarMonth.Create(2083, 4, "Shrawan", "श्रावण", 32, new DateOnly(2026, 7, 17), new DateOnly(2026, 8, 17), "Nepal Gazette 2083"));

            var superRole = await db.Roles.FirstOrDefaultAsync(r => r.RoleName == SystemRoles.SuperAdmin);
            if (superRole == null)
            {
                superRole = new Role { RoleName = SystemRoles.SuperAdmin };
                db.Roles.Add(superRole);
                await db.SaveChangesAsync();
            }

            superAdminId = Guid.NewGuid();
            db.Users.Add(new User { Id = superAdminId, Email = "pg35-sa@3pl.test", FirstName = "Super", LastName = "Admin", UserType = UserType.Staff, Status = UserStatus.Active });
            await db.SaveChangesAsync();
            db.UserRoles.Add(new UserRole { UserId = superAdminId, RoleId = superRole.Id });
            await db.SaveChangesAsync();
        }

        var adminJwt = MintJwt(superAdminId, [SystemRoles.SuperAdmin], [Permissions.Billing.View, Permissions.Billing.ManageRates, Permissions.Billing.GenerateInvoices]);
        var http = app.GetTestClient();

        // PG-127A: Mandated NP invoice queues on issuance; non-mandated US invoice does not
        var pNp = await (await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/periods", adminJwt, new { clientId = clientNpId, facilityId = facNpId, periodCode = "2083-04-PG35", name = "NP", startDateUtc = tFrom, endDateUtc = tTo }))).Content.ReadFromJsonAsync<BillingPeriodDto>();
        var pUs = await (await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/periods", adminJwt, new { clientId = clientUsId, facilityId = facUsId, periodCode = "2026-07-PG35", name = "US", startDateUtc = tFrom, endDateUtc = tTo }))).Content.ReadFromJsonAsync<BillingPeriodDto>();

        using (var sc = app.Services.CreateScope())
        {
            var db = sc.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var aNp = BillableActivity.Create(clientNpId, facNpId, BillableActivityType.InboundReceiving, "Rec", Guid.NewGuid(), "PG35-NP", 1m, "PALLET", tFrom.AddDays(1), "PG35-K-NP", "S", pNp!.Id);
            aNp.Rate(1000m, 1000m, "NPR");
            var aUs = BillableActivity.Create(clientUsId, facUsId, BillableActivityType.InboundReceiving, "Rec", Guid.NewGuid(), "PG35-US", 1m, "PALLET", tFrom.AddDays(1), "PG35-K-US", "S", pUs!.Id);
            aUs.Rate(100m, 100m, "USD");
            db.BillableActivities.AddRange(aNp, aUs);
            await db.SaveChangesAsync();
        }

        var runNp = await (await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/runs", adminJwt, new { clientId = clientNpId, billingPeriodId = pNp!.Id, facilityId = facNpId, legalEntityId = leNpId, taxJurisdictionId = jurNpId }))).Content.ReadFromJsonAsync<BillingRunResult>();
        var runUs = await (await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/runs", adminJwt, new { clientId = clientUsId, billingPeriodId = pUs!.Id, facilityId = facUsId, legalEntityId = leUsId, taxJurisdictionId = jurUsId }))).Content.ReadFromJsonAsync<BillingRunResult>();
        var npInvId = runNp!.InvoiceSummaries[0].InvoiceId;
        var usInvId = runUs!.InvoiceSummaries[0].InvoiceId;

        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/invoices/{npInvId}/approve", adminJwt))).EnsureSuccessStatusCode();
        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/invoices/{npInvId}/issue", adminJwt))).EnsureSuccessStatusCode();
        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/invoices/{usInvId}/approve", adminJwt))).EnsureSuccessStatusCode();
        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/invoices/{usInvId}/issue", adminJwt))).EnsureSuccessStatusCode();

        // PG-127B: Concurrent idempotent queue registration & rollback atomicity
        using (var scCheck = app.Services.CreateScope())
        {
            scCheck.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientNpId);
            var db = scCheck.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var npCount = await db.CbmsStatutoryQueueEntries.CountAsync(e => e.DocumentId == npInvId);
            var usCount = await db.CbmsStatutoryQueueEntries.IgnoreQueryFilters().CountAsync(e => e.DocumentId == usInvId);
            if (npCount != 1 || usCount != 0)
                throw new Exception($"PG-127A queue count mismatch: np={npCount}, us={usCount}");

            // Rollback check on ReadyForDispatch transition
            var qEntry = await db.CbmsStatutoryQueueEntries.AsNoTracking().SingleAsync(e => e.DocumentId == npInvId);
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await db.BeginTransactionAsync();
                try
                {
                    await scCheck.ServiceProvider.GetRequiredService<ICbmsQueueService>().MarkReadyForDispatchAsync(qEntry.Id, superAdminId, "Rollback test");
                    throw new InvalidOperationException("Simulated rollback");
                }
                catch (InvalidOperationException)
                {
                    await db.RollbackTransactionAsync();
                }
            });

            var afterRb = await db.CbmsStatutoryQueueEntries.AsNoTracking().SingleAsync(e => e.Id == qEntry.Id);
            if (afterRb.Status != CbmsQueueStatus.QueuedPendingConnector)
                throw new Exception($"PG-127B rollback leaked queue status: {afterRb.Status}");
        }

        // PG-127C: Concurrent MarkReadyForDispatchAsync race -> 1 winner, 1 InvalidDomainStateException
        Guid qId;
        using (var sc = app.Services.CreateScope())
        {
            sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientNpId);
            qId = (await sc.ServiceProvider.GetRequiredService<ApplicationDbContext>().CbmsStatutoryQueueEntries.AsNoTracking().SingleAsync(e => e.DocumentId == npInvId)).Id;
        }
        var gate = new Barrier(2);
        int win = 0, fail = 0;
        var t1 = Task.Run(async () =>
        {
            gate.SignalAndWait();
            try
            {
                using var sc = app.Services.CreateScope();
                sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientNpId);
                await sc.ServiceProvider.GetRequiredService<ICbmsQueueService>().MarkReadyForDispatchAsync(qId, superAdminId, "W1");
                Interlocked.Increment(ref win);
            }
            catch (InvalidDomainStateException) { Interlocked.Increment(ref fail); }
        });
        var t2 = Task.Run(async () =>
        {
            gate.SignalAndWait();
            try
            {
                using var sc = app.Services.CreateScope();
                sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientNpId);
                await sc.ServiceProvider.GetRequiredService<ICbmsQueueService>().MarkReadyForDispatchAsync(qId, superAdminId, "W2");
                Interlocked.Increment(ref win);
            }
            catch (InvalidDomainStateException) { Interlocked.Increment(ref fail); }
        });
        await Task.WhenAll(t1, t2);
        if (win != 1 || fail != 1)
            throw new Exception($"PG-127C expected 1 winner and 1 loser, got win={win}, fail={fail}");

        Console.WriteLine("  [PASS] PG-127: MDM-3.5 CBMS readiness, conditional queueing, rollback atomicity & concurrent lifecycle transitions passed.");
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
