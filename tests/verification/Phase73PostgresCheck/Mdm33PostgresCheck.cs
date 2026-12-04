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
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Infrastructure;
using Warehouse3PL.Infrastructure.Persistence;
using Warehouse3PL.Infrastructure.Persistence.Seed;
using Warehouse3PL.WebApi.Controllers;
using Warehouse3PL.WebApi.Middleware;

public static class Mdm33PostgresCheck
{
    private const string JwtIssuer = "phase73-mdm33-check";
    private const string JwtAudience = "phase73-mdm33-audience";
    private const string JwtSecret = "Phase73PostgresCheck-Mdm33-Billing-Key-123456!";

    public static async Task RunAsync(string baseConnectionString)
    {
        Console.WriteLine("\n[MDM-3.3] Running Billing & Rate Card APIs Verification (PG-120)...");

        var adminCsb = new NpgsqlConnectionStringBuilder(baseConnectionString);
        var dbName = $"wh3pl_mdm33_{Guid.NewGuid():N}"[..32];
        var targetCsb = new NpgsqlConnectionStringBuilder(baseConnectionString) { Database = dbName };

        await CreateDbAsync(adminCsb.ConnectionString, dbName);
        try
        {
            await RunCoreAsync(targetCsb.ConnectionString);
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await DropDbAsync(adminCsb.ConnectionString, dbName);
        }
    }

    private static async Task RunCoreAsync(string targetConn)
    {
        var configDict = new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = targetConn,
            ["Cache:EnableDistributedCache"] = "false",
            ["Redis:EnableRedis"] = "false",
            ["ObjectStorage:SigningSecretKey"] = "Nexus3PL-Mdm33-ObjectStorage-Signing-Key-2026-Strong-32!",
            ["ObjectStorage:LocalRootPath"] = Path.Combine(Path.GetTempPath(), "mdm33-obj-storage"),
            ["Jwt:SecretKey"] = JwtSecret,
            ["Jwt:Issuer"] = JwtIssuer,
            ["Jwt:Audience"] = JwtAudience,
            ["Jwt:UseKeycloak"] = "false",
        };
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.Configuration.AddInMemoryCollection(configDict);
        builder.WebHost.UseDefaultServiceProvider(o => { o.ValidateScopes = false; o.ValidateOnBuild = false; });
        builder.WebHost.UseTestServer();

        builder.Services.AddHttpContextAccessor();
        builder.Services.AddApplicationServices();
        builder.Services.AddInfrastructureServices(builder.Configuration);
        builder.Services.AddControllers().AddApplicationPart(typeof(RateCardsController).Assembly);

        await using var app = builder.Build();
        app.UseMiddleware<ExceptionHandlingMiddleware>();
        app.UseAuthentication();
        app.UseAuthenticatedTenantResolution();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();

        var http = app.GetTestClient();
        var t1 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        Guid staffId, unauthStaffId, facId, leId, clientId, jurId, ruleId;

        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.MigrateAsync();
            await scope.ServiceProvider.GetRequiredService<DbInitializer>().SeedAsync();

            var superRole = await db.Roles.FirstOrDefaultAsync(r => r.RoleName == SystemRoles.SuperAdmin);
            if (superRole == null)
            {
                superRole = new Role { RoleName = SystemRoles.SuperAdmin };
                db.Roles.Add(superRole);
                await db.SaveChangesAsync();
            }

            staffId = Guid.NewGuid();
            db.Users.Add(new User { Id = staffId, Email = $"pg33-admin-{Guid.NewGuid():N}@3pl.test", FirstName = "PG33", LastName = "Admin", UserType = UserType.Staff, Status = UserStatus.Active, AssignedFacilityId = null });
            await db.SaveChangesAsync();
            db.UserRoles.Add(new UserRole { UserId = staffId, RoleId = superRole.Id });
            await db.SaveChangesAsync();

            var le = LegalEntity.Create($"LE-M33-{Guid.NewGuid():N}"[..16], "MDM33 Entity", null, "US", TaxIdentifierType.EIN, "12-3456789", "100 Main St", null, "Chicago", "IL", "60601", false, null, "USD");
            db.LegalEntities.Add(le);
            leId = le.Id;

            var fac = new Facility { FacilityCode = $"FAC33-{Guid.NewGuid():N}"[..12], Name = "PG33 Hub", CountryCode = "US", Timezone = "America/Chicago", DefaultLegalEntityId = le.Id, DefaultCurrencyCode = "USD", IsActive = true };
            db.Facilities.Add(fac);
            facId = fac.Id;

            var cli = new Client { AccountCode = $"CLI33-{Guid.NewGuid():N}"[..12], NormalizedAccountCode = $"CLI33-{Guid.NewGuid():N}"[..12], CompanyName = "PG33 Client", Currency = "USD", Status = ClientStatus.Active, BillingAddressLine1 = "1 Alpha Way", BillingCity = "Chicago", BillingCountryCode = "US" };
            db.Clients.Add(cli);
            clientId = cli.Id;

            var jur = TaxJurisdiction.Create($"US-33-{Guid.NewGuid():N}"[..14], "Illinois PG33", "US", null, TaxJurisdictionLevel.StateOrProvince, "IDOR", "USD");
            db.TaxJurisdictions.Add(jur);
            jurId = jur.Id;

            var rule = TaxRateRule.Create(jur.Id, le.Id, $"R33-{Guid.NewGuid():N}"[..12], "PG33 Sales Tax", TaxType.SalesTax, TaxExemptionStatus.Taxable, TaxCalculationBasis.NetAmount, 8.25m, null, t1, null, "Ref");
            db.TaxRateRules.Add(rule);
            ruleId = rule.Id;

            var taxProfile = ClientTaxProfile.Create(cli.Id, jur.Id, "US", TaxIdentifierType.EIN, "98-3333333", TaxExemptionStatus.Taxable, null, null, t1, null, true);
            db.ClientTaxProfiles.Add(taxProfile);

            unauthStaffId = Guid.NewGuid();
            db.Users.Add(new User { Id = unauthStaffId, Email = "pg33-noacc@3pl.test", FirstName = "No", LastName = "Access", UserType = UserType.Staff, Status = UserStatus.Active, AssignedFacilityId = facId });
            await db.SaveChangesAsync();
        }

        var adminJwt = MintJwt(staffId, [SystemRoles.SuperAdmin], [Permissions.Billing.View, Permissions.Billing.ManageRates, Permissions.Billing.GenerateInvoices], facilityId: null);
        var noPermJwt = MintJwt(unauthStaffId, Array.Empty<string>(), [Permissions.Billing.View], facilityId: facId);

        // 1. Unauthorized mutation rejected (403)
        var unauthResp = await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/rate-cards", noPermJwt, new { clientId, rateCardCode = "RC-NOPE", name = "Nope", currency = "USD" }));
        if (unauthResp.StatusCode != HttpStatusCode.Forbidden)
            throw new Exception($"Expected 403 for unauthorized staff rate card creation, got {unauthResp.StatusCode}");

        // 2. Create RateCard (facility-bound) + RateCard (client-wide) with overlapping inherited vs explicit facility schedules, then concurrently activate both via PostgreSQL advisory locks
        var rc = await (await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/rate-cards", adminJwt, new { clientId, rateCardCode = "RC-PG33", name = "PG33 Agreement", currency = "USD", defaultFacilityId = facId }))).Content.ReadFromJsonAsync<RateCardDto>();
        await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc!.Id}/activate", adminJwt));

        var rcExplicit = await (await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/rate-cards", adminJwt, new { clientId, rateCardCode = "RC-PG33-EXP", name = "PG33 Explicit", currency = "USD" }))).Content.ReadFromJsonAsync<RateCardDto>();
        await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rcExplicit!.Id}/activate", adminJwt));

        var s1 = await (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc.Id}/schedules", adminJwt, new { facilityId = (Guid?)null, effectiveFromUtc = t1, effectiveToUtc = t1.AddMonths(3) }))).Content.ReadFromJsonAsync<RateCardScheduleDto>();
        var s2 = await (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rcExplicit.Id}/schedules", adminJwt, new { facilityId = facId, effectiveFromUtc = t1.AddDays(10), effectiveToUtc = t1.AddMonths(3) }))).Content.ReadFromJsonAsync<RateCardScheduleDto>();

        await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc.Id}/schedules/{s1!.Id}/lines", adminJwt, new { activityType = BillableActivityType.InboundReceiving, unitOfMeasure = "PALLET", rateModel = RateModelType.PerPallet, tierModel = PricingTierCalculationModel.FlatRate, baseRate = 100m }));
        await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rcExplicit.Id}/schedules/{s2!.Id}/lines", adminJwt, new { activityType = BillableActivityType.InboundReceiving, unitOfMeasure = "PALLET", rateModel = RateModelType.PerPallet, tierModel = PricingTierCalculationModel.FlatRate, baseRate = 120m }));

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var actTask1 = Task.Run(async () => { await gate.Task; return await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc.Id}/schedules/{s1.Id}/activate", adminJwt)); });
        var actTask2 = Task.Run(async () => { await gate.Task; return await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rcExplicit.Id}/schedules/{s2.Id}/activate", adminJwt)); });
        gate.SetResult();
        var actResults = await Task.WhenAll(actTask1, actTask2);
        var actSuccessCount = actResults.Count(r => r.IsSuccessStatusCode);
        if (actSuccessCount != 1)
            throw new Exception($"Expected exactly 1 schedule activation to succeed under concurrent overlap race, got {actSuccessCount}");

        // 3. Create BillingPeriod, record & rate activity, verify DryRun preview leaves DB clean, then run concurrent committed billing runs
        var period = await (await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/periods", adminJwt, new { clientId, facilityId = facId, periodCode = "2026-PG33", name = "PG33", startDateUtc = t1, endDateUtc = t1.AddMonths(1) }))).Content.ReadFromJsonAsync<BillingPeriodDto>();
        var rec = await (await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/activities", adminJwt, new { clientId, facilityId = facId, activityType = BillableActivityType.InboundReceiving, sourceType = "ReceivingSession", sourceId = Guid.NewGuid(), sourceReference = "REC-PG33", quantity = 3m, unitOfMeasure = "PALLET", occurredAtUtc = t1.AddDays(15), idempotencyKey = "PG33-ACT-1", billingPeriodId = period!.Id }))).Content.ReadFromJsonAsync<RecordBillableActivityResult>();
        var rateResp = await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/billing/activities/{rec!.BillableActivityId}/rate", adminJwt));
        if (!rateResp.IsSuccessStatusCode)
            throw new Exception($"RateActivity failed: {rateResp.StatusCode} {await rateResp.Content.ReadAsStringAsync()}");

        var previewResp = await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/runs/preview", adminJwt, new { clientId, billingPeriodId = period.Id, facilityId = facId, legalEntityId = leId, taxJurisdictionId = jurId }));
        if (!previewResp.IsSuccessStatusCode)
            throw new Exception($"DryRun preview failed: {previewResp.StatusCode} {await previewResp.Content.ReadAsStringAsync()}");

        using (var checkScope = app.Services.CreateScope())
        {
            var db = checkScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            if (await db.Invoices.IgnoreQueryFilters().AnyAsync(i => i.ClientId == clientId))
                throw new Exception("DryRun preview persisted an Invoice in PostgreSQL!");
            if (await db.InvoiceSequences.IgnoreQueryFilters().AnyAsync(s => s.ClientId == clientId))
                throw new Exception("DryRun preview consumed an InvoiceSequence in PostgreSQL!");
        }

        var billGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var run1 = Task.Run(async () => { await billGate.Task; return await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/runs", adminJwt, new { clientId, billingPeriodId = period.Id, facilityId = facId, legalEntityId = leId, taxJurisdictionId = jurId })); });
        var run2 = Task.Run(async () => { await billGate.Task; return await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/runs", adminJwt, new { clientId, billingPeriodId = period.Id, facilityId = facId, legalEntityId = leId, taxJurisdictionId = jurId })); });
        billGate.SetResult();
        var runResults = await Task.WhenAll(run1, run2);
        var runSuccessCount = runResults.Count(r => r.IsSuccessStatusCode);
        if (runSuccessCount != 1)
            throw new Exception($"Expected exactly 1 concurrent committed billing run to succeed, got {runSuccessCount}");

        using (var verifyScope = app.Services.CreateScope())
        {
            var db = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var invoices = await db.Invoices.IgnoreQueryFilters().AsNoTracking().Where(i => i.ClientId == clientId).ToListAsync();
            if (invoices.Count != 1)
                throw new Exception($"Expected exactly 1 Invoice in PostgreSQL after concurrent billing runs, got {invoices.Count}");
            if (invoices[0].TaxRateRuleId != ruleId || !invoices[0].SnapshotCapturedAtUtc.HasValue)
                throw new Exception("Persisted Invoice missing MDM-3.2 immutable financial snapshot.");
        }

        Console.WriteLine("  [PASS] PG-120: MDM-3.3 RateCardsController & BillingController HTTP authorization, concurrent schedule overlap lock, dry-run isolation, and concurrent billing run idempotency passed.");
    }

    private static string MintJwt(Guid userId, string[] roles, string[] permissions, Guid? facilityId = null)
    {
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, userId.ToString()),
            new(ClaimTypes.NameIdentifier, userId.ToString()),
            new("user_type", UserType.Staff.ToString())
        };
        if (facilityId.HasValue) claims.Add(new Claim("facility_id", facilityId.Value.ToString()));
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
        await using var drop = conn.CreateCommand();
        drop.CommandText = $"DROP DATABASE IF EXISTS \"{dbName}\"";
        await drop.ExecuteNonQueryAsync();
    }
}
