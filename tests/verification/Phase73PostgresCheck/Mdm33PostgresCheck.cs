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
using Warehouse3PL.Domain.Exceptions;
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
        Guid staffId, unauthStaffId, facStaffId, facId, fac2Id, leId, clientId, jurId, ruleId;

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

            var fac2 = new Facility { FacilityCode = $"FAC3B-{Guid.NewGuid():N}"[..12], Name = "PG33 Hub B", CountryCode = "US", Timezone = "America/Chicago", DefaultLegalEntityId = le.Id, DefaultCurrencyCode = "USD", IsActive = true };
            db.Facilities.Add(fac2);
            fac2Id = fac2.Id;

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

            var facExecRole = new Role { RoleName = $"Pg33FacExec-{Guid.NewGuid():N}"[..24] };
            db.Roles.Add(facExecRole);
            facStaffId = Guid.NewGuid();
            db.Users.Add(new User { Id = facStaffId, Email = $"pg33-facexec-{Guid.NewGuid():N}@3pl.test", FirstName = "Fac", LastName = "Exec", UserType = UserType.Staff, Status = UserStatus.Active, AssignedFacilityId = facId });
            db.ClientFacilityAccesses.Add(new ClientFacilityAccess { ClientId = cli.Id, FacilityId = facId, Status = FacilityAccessStatus.Active });
            await db.SaveChangesAsync();

            db.UserRoles.Add(new UserRole { UserId = facStaffId, RoleId = facExecRole.Id });
            db.RolePermissions.AddRange(
                new RolePermission { RoleId = facExecRole.Id, PermissionKey = Permissions.Billing.View, AccessLevel = AccessLevel.Read },
                new RolePermission { RoleId = facExecRole.Id, PermissionKey = Permissions.Billing.ManageRates, AccessLevel = AccessLevel.Admin },
                new RolePermission { RoleId = facExecRole.Id, PermissionKey = Permissions.Billing.GenerateInvoices, AccessLevel = AccessLevel.Admin });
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

        var facStaffJwt = MintJwt(facStaffId, Array.Empty<string>(), [Permissions.Billing.View, Permissions.Billing.ManageRates, Permissions.Billing.GenerateInvoices], facilityId: facId);

        // PG-121: Facility-scoped Staff attempts committed billing against a client-wide period containing only activities at their assigned facility -> rejected (403) & state preserved
        var tCwStart = t1.AddMonths(1);
        var tCwEnd = t1.AddMonths(2);
        var cwPeriod = await (await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/periods", adminJwt, new { clientId, facilityId = (Guid?)null, periodCode = "2026-PG121-CW", name = "CW121", startDateUtc = tCwStart, endDateUtc = tCwEnd }))).Content.ReadFromJsonAsync<BillingPeriodDto>();
        var cwAct = await (await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/activities", adminJwt, new { clientId, facilityId = facId, activityType = BillableActivityType.InboundReceiving, sourceType = "ReceivingSession", sourceId = Guid.NewGuid(), sourceReference = "REC-PG121", quantity = 2m, unitOfMeasure = "PALLET", occurredAtUtc = tCwStart.AddDays(5), idempotencyKey = "PG121-ACT-1", billingPeriodId = cwPeriod!.Id }))).Content.ReadFromJsonAsync<RecordBillableActivityResult>();
        await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/billing/activities/{cwAct!.BillableActivityId}/rate", adminJwt));

        List<(Guid Id, int NextSequence)> seqBefore121;
        using (var s121Pre = app.Services.CreateScope())
        {
            var dbPre = s121Pre.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            seqBefore121 = (await dbPre.InvoiceSequences.IgnoreQueryFilters().AsNoTracking()
                .Where(s => s.ClientId == clientId)
                .OrderBy(s => s.Id)
                .Select(s => new { s.Id, s.LastSequenceNumber })
                .ToListAsync())
                .Select(x => (x.Id, x.LastSequenceNumber))
                .ToList();
        }

        // Scoped preview is allowed (read-only), committed run is rejected (403)
        var cwPreview = await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/runs/preview", facStaffJwt, new { clientId, billingPeriodId = cwPeriod.Id, facilityId = facId, legalEntityId = leId, taxJurisdictionId = jurId }));
        if (!cwPreview.IsSuccessStatusCode)
            throw new Exception($"PG-121 expected scoped preview to succeed, got {cwPreview.StatusCode}");

        var cwCommitByFacStaff = await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/runs", facStaffJwt, new { clientId, billingPeriodId = cwPeriod.Id, facilityId = facId, legalEntityId = leId, taxJurisdictionId = jurId }));
        if (cwCommitByFacStaff.StatusCode != HttpStatusCode.Forbidden)
            throw new Exception($"PG-121 expected 403 for facility-scoped Staff committed billing on client-wide period, got {cwCommitByFacStaff.StatusCode}");

        var cwCommitOmittedFac = await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/runs", facStaffJwt, new { clientId, billingPeriodId = cwPeriod.Id, legalEntityId = leId, taxJurisdictionId = jurId }));
        if (cwCommitOmittedFac.StatusCode != HttpStatusCode.Forbidden)
            throw new Exception($"PG-121 expected 403 for facility-scoped Staff committed billing with omitted facilityId, got {cwCommitOmittedFac.StatusCode}");

        using (var s121 = app.Services.CreateScope())
        {
            var db = s121.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var p121 = await db.BillingPeriods.IgnoreQueryFilters().AsNoTracking().FirstAsync(p => p.Id == cwPeriod.Id);
            var a121 = await db.BillableActivities.IgnoreQueryFilters().AsNoTracking().FirstAsync(a => a.Id == cwAct.BillableActivityId);
            var invCount121 = await db.Invoices.IgnoreQueryFilters().CountAsync(i => i.ClientId == clientId);
            var seqAfter121 = (await db.InvoiceSequences.IgnoreQueryFilters().AsNoTracking()
                .Where(s => s.ClientId == clientId)
                .OrderBy(s => s.Id)
                .Select(s => new { s.Id, s.LastSequenceNumber })
                .ToListAsync())
                .Select(x => (x.Id, x.LastSequenceNumber))
                .ToList();
            if (p121.Status != BillingPeriodStatus.Open || a121.Status != BillableActivityStatus.Rated || a121.InvoiceId.HasValue || invCount121 != 1)
                throw new Exception("PG-121 state mutated after rejected committed billing run.");
            if (!seqBefore121.SequenceEqual(seqAfter121))
                throw new Exception("PG-121 invoice sequence mutated after rejected committed billing run.");
        }
        Console.WriteLine("  [PASS] PG-121: Facility-scoped Staff rejected from sealing client-wide period; preview allowed, invoice sequence & state preserved.");

        // PG-122: Activity attachment races against forced period-lock winner & committed billing execution across independent scopes
        var t122Start = t1.AddMonths(2);
        var t122End = t1.AddMonths(3);
        var p122 = await (await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/periods", adminJwt, new { clientId, facilityId = facId, periodCode = "2026-PG122", name = "PG122", startDateUtc = t122Start, endDateUtc = t122End }))).Content.ReadFromJsonAsync<BillingPeriodDto>();
        var lockAcquired122 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Exception? attachEx122 = null;
        Exception? lockEx122 = null;
        var lockTask122 = Task.Run(async () =>
        {
            try
            {
                using var sc = app.Services.CreateScope();
                sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
                var db = sc.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var svc = sc.ServiceProvider.GetRequiredService<IBillableActivityService>();
                await db.ExecuteWithInvoiceSequenceLockAsync(clientId, t122End.Year, "INV", async () =>
                {
                    lockAcquired122.SetResult();
                    await Task.Delay(250);
                    return await svc.LockBillingPeriodAsync(p122!.Id);
                }, billingPeriodId: p122!.Id);
            }
            catch (Exception ex)
            {
                lockAcquired122.TrySetResult();
                lockEx122 = ex;
            }
        });
        await lockAcquired122.Task;
        var attachTask122 = Task.Run(async () =>
        {
            try
            {
                using var sc = app.Services.CreateScope();
                sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
                var svc = sc.ServiceProvider.GetRequiredService<IBillableActivityService>();
                await svc.RecordActivityAsync(new RecordBillableActivityRequest
                {
                    ClientId = clientId,
                    FacilityId = facId,
                    ActivityType = BillableActivityType.InboundReceiving,
                    SourceType = "ReceivingSession",
                    SourceId = Guid.NewGuid(),
                    SourceReference = "REC-PG122",
                    Quantity = 1m,
                    UnitOfMeasure = "PALLET",
                    OccurredAtUtc = t122Start.AddDays(5),
                    IdempotencyKey = "PG122-RACE-ACT",
                    BillingPeriodId = p122!.Id
                });
            }
            catch (Exception ex) { attachEx122 = ex; }
        });
        await Task.WhenAll(attachTask122, lockTask122);
        if (lockEx122 != null)
            throw new Exception($"PG-122 forced period-lock winner failed unexpectedly: {lockEx122}");
        if (attachEx122 == null)
            throw new Exception("PG-122 waiting attachment was expected to fail after forced period-lock winner committed!");

        var postLockResp = await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/activities", adminJwt, new { clientId, facilityId = facId, activityType = BillableActivityType.InboundReceiving, sourceType = "ReceivingSession", sourceId = Guid.NewGuid(), sourceReference = "REC-PG122-POST", quantity = 1m, unitOfMeasure = "PALLET", occurredAtUtc = t122Start.AddDays(6), idempotencyKey = "PG122-POST-LOCK", billingPeriodId = p122!.Id }));
        if (postLockResp.IsSuccessStatusCode)
            throw new Exception("PG-122 allowed activity attachment to locked period!");

        using (var s122 = app.Services.CreateScope())
        {
            var db = s122.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var persistedP122 = await db.BillingPeriods.IgnoreQueryFilters().AsNoTracking().FirstAsync(p => p.Id == p122.Id);
            var attachedCount122 = await db.BillableActivities.IgnoreQueryFilters().CountAsync(a => a.BillingPeriodId == p122.Id);
            if (persistedP122.Status != BillingPeriodStatus.Locked || attachedCount122 != 0)
                throw new Exception($"PG-122 expected Locked period with 0 activities, got {persistedP122.Status} and {attachedCount122}");
        }

        // PG-122b: Attachment vs forced committed billing execution winner
        var t122bStart = t1.AddMonths(3).AddDays(1);
        var t122bEnd = t1.AddMonths(4);
        var rc122bResp = await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/rate-cards", adminJwt, new { clientId, rateCardCode = "RC-PG122B", name = "PG122B", currency = "USD" }));
        rc122bResp.EnsureSuccessStatusCode();
        var rc122b = await rc122bResp.Content.ReadFromJsonAsync<RateCardDto>();
        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc122b!.Id}/activate", adminJwt))).EnsureSuccessStatusCode();
        var sched122bResp = await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc122b.Id}/schedules", adminJwt, new { facilityId = facId, effectiveFromUtc = t122bStart, effectiveToUtc = t122bEnd }));
        sched122bResp.EnsureSuccessStatusCode();
        var sched122b = await sched122bResp.Content.ReadFromJsonAsync<RateCardScheduleDto>();
        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc122b.Id}/schedules/{sched122b!.Id}/lines", adminJwt, new { activityType = BillableActivityType.InboundReceiving, unitOfMeasure = "PALLET", rateModel = RateModelType.PerPallet, tierModel = PricingTierCalculationModel.FlatRate, baseRate = 10m }))).EnsureSuccessStatusCode();
        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc122b.Id}/schedules/{sched122b.Id}/activate", adminJwt))).EnsureSuccessStatusCode();

        var p122b = await (await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/periods", adminJwt, new { clientId, facilityId = facId, periodCode = "2026-PG122B", name = "PG122B", startDateUtc = t122bStart, endDateUtc = t122bEnd }))).Content.ReadFromJsonAsync<BillingPeriodDto>();
        var act122b = await (await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/activities", adminJwt, new { clientId, facilityId = facId, activityType = BillableActivityType.InboundReceiving, sourceType = "ReceivingSession", sourceId = Guid.NewGuid(), sourceReference = "REC-PG122B-SEED", quantity = 1m, unitOfMeasure = "PALLET", occurredAtUtc = t122bStart.AddDays(2), idempotencyKey = "PG122B-SEED", billingPeriodId = p122b!.Id }))).Content.ReadFromJsonAsync<RecordBillableActivityResult>();
        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/billing/activities/{act122b!.BillableActivityId}/rate", adminJwt))).EnsureSuccessStatusCode();
        var lockAcquired122b = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Exception? attachEx122b = null;
        Exception? billEx122b = null;
        var billTask122b = Task.Run(async () =>
        {
            try
            {
                using var sc = app.Services.CreateScope();
                sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
                var db = sc.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var runSvc = sc.ServiceProvider.GetRequiredService<IBillingRunService>();
                await db.ExecuteWithInvoiceSequenceLockAsync(clientId, t122bEnd.Year, "INV", async () =>
                {
                    lockAcquired122b.SetResult();
                    await Task.Delay(250);
                    return await runSvc.ExecuteBillingRunAsync(new BillingRunRequest(
                        clientId,
                        p122b.Id,
                        Guid.NewGuid(),
                        FacilityId: facId,
                        LegalEntityId: leId,
                        TaxJurisdictionId: jurId));
                }, billingPeriodId: p122b.Id);
            }
            catch (Exception ex)
            {
                lockAcquired122b.TrySetResult();
                billEx122b = ex;
            }
        });
        await lockAcquired122b.Task;
        var attachTask122b = Task.Run(async () =>
        {
            try
            {
                using var sc = app.Services.CreateScope();
                sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
                var svc = sc.ServiceProvider.GetRequiredService<IBillableActivityService>();
                await svc.RecordActivityAsync(new RecordBillableActivityRequest
                {
                    ClientId = clientId,
                    FacilityId = facId,
                    ActivityType = BillableActivityType.InboundReceiving,
                    SourceType = "ReceivingSession",
                    SourceId = Guid.NewGuid(),
                    SourceReference = "REC-PG122B-RACE",
                    Quantity = 1m,
                    UnitOfMeasure = "PALLET",
                    OccurredAtUtc = t122bStart.AddDays(5),
                    IdempotencyKey = "PG122B-RACE-ACT",
                    BillingPeriodId = p122b.Id
                });
            }
            catch (Exception ex) { attachEx122b = ex; }
        });
        await Task.WhenAll(attachTask122b, billTask122b);
        if (billEx122b != null)
            throw new Exception($"PG-122b forced billing winner failed unexpectedly: {billEx122b}");
        if (attachEx122b == null)
            throw new Exception("PG-122b waiting attachment was expected to fail after committed billing execution sealed period!");
        using (var s122b = app.Services.CreateScope())
        {
            var db = s122b.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var count122b = await db.BillableActivities.IgnoreQueryFilters().CountAsync(a => a.BillingPeriodId == p122b.Id);
            if (count122b != 1)
                throw new Exception($"PG-122b expected 1 seeded activity in sealed period, got {count122b}");
        }
        Console.WriteLine("  [PASS] PG-122: Concurrent activity attachment vs forced period-lock and billing execution serialized cleanly.");

        // PG-123: Parent rate-card archival races against explicit facility schedule creation & activation
        var rc123 = await (await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/rate-cards", adminJwt, new { clientId, rateCardCode = "RC-PG123", name = "PG123", currency = "USD" }))).Content.ReadFromJsonAsync<RateCardDto>();
        var gate123 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Exception? archiveEx123 = null;
        Exception? schedEx123 = null;
        var archiveTask123 = Task.Run(async () =>
        {
            await gate123.Task;
            try
            {
                using var sc = app.Services.CreateScope();
                sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
                await sc.ServiceProvider.GetRequiredService<IRateCardService>().ArchiveRateCardAsync(rc123!.Id);
            }
            catch (Exception ex) { archiveEx123 = ex; }
        });
        var schedTask123 = Task.Run(async () =>
        {
            await gate123.Task;
            try
            {
                using var sc = app.Services.CreateScope();
                sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
                var svc = sc.ServiceProvider.GetRequiredService<IRateCardService>();
                var s = await svc.AddScheduleAsync(rc123!.Id, fac2Id, t1.AddMonths(3), t1.AddMonths(4));
                await svc.ActivateScheduleAsync(s.Id);
            }
            catch (Exception ex) { schedEx123 = ex; }
        });
        gate123.SetResult();
        await Task.WhenAll(archiveTask123, schedTask123);
        if (archiveEx123 != null)
            throw new Exception($"PG-123 archive failed unexpectedly: {archiveEx123}");
        var postArchResp = await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc123!.Id}/schedules", adminJwt, new { facilityId = fac2Id, effectiveFromUtc = t1.AddMonths(5), effectiveToUtc = t1.AddMonths(6) }));
        if (postArchResp.IsSuccessStatusCode)
            throw new Exception("PG-123 allowed schedule creation on archived RateCard!");

        // Stale-tracked-context verification: Context A creates schedule (retaining tracked RateCard & Schedule), Context B archives parent, Context A attempts activation -> rejected
        var rc123b = await (await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/rate-cards", adminJwt, new { clientId, rateCardCode = "RC-PG123B", name = "PG123B", currency = "USD" }))).Content.ReadFromJsonAsync<RateCardDto>();
        Guid sched123bId;
        using (var scA = app.Services.CreateScope())
        {
            scA.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
            var svcA = scA.ServiceProvider.GetRequiredService<IRateCardService>();
            var schedA = await svcA.AddScheduleAsync(rc123b!.Id, fac2Id, t1.AddMonths(4), t1.AddMonths(5));
            sched123bId = schedA.Id;

            using (var scB = app.Services.CreateScope())
            {
                scB.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
                await scB.ServiceProvider.GetRequiredService<IRateCardService>().ArchiveRateCardAsync(rc123b.Id);
            }

            bool rejected123b = false;
            try { await svcA.ActivateScheduleAsync(schedA.Id); }
            catch (InvalidDomainStateException) { rejected123b = true; }
            if (!rejected123b)
                throw new Exception("PG-123 stale Context A activated schedule after Context B archived parent RateCard!");
        }
        using (var s123v = app.Services.CreateScope())
        {
            var db = s123v.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var persistedRc = await db.RateCards.IgnoreQueryFilters().AsNoTracking().FirstAsync(r => r.Id == rc123b!.Id);
            var persistedSched = await db.RateCardSchedules.IgnoreQueryFilters().AsNoTracking().FirstAsync(s => s.Id == sched123bId);
            if (persistedRc.Status != RateCardStatus.Archived || persistedSched.Status != RateCardStatus.Draft)
                throw new Exception($"PG-123 persisted state invalid: RateCard={persistedRc.Status}, Schedule={persistedSched.Status}");
        }
        Console.WriteLine("  [PASS] PG-123: Parent RateCard archival vs schedule creation/activation serialized & stale-tracker activation rejected.");

        // PG-124: Concurrent schedule additions across different facilities under the same parent allocate distinct versions without lost writes
        var rc124 = await (await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/rate-cards", adminJwt, new { clientId, rateCardCode = "RC-PG124", name = "PG124", currency = "USD" }))).Content.ReadFromJsonAsync<RateCardDto>();
        await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc124!.Id}/activate", adminJwt));
        var gate124 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var addA124 = Task.Run(async () =>
        {
            await gate124.Task;
            using var sc = app.Services.CreateScope();
            sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
            return await sc.ServiceProvider.GetRequiredService<IRateCardService>().AddScheduleAsync(rc124.Id, facId, t1.AddMonths(6), t1.AddMonths(7));
        });
        var addB124 = Task.Run(async () =>
        {
            await gate124.Task;
            using var sc = app.Services.CreateScope();
            sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
            return await sc.ServiceProvider.GetRequiredService<IRateCardService>().AddScheduleAsync(rc124.Id, fac2Id, t1.AddMonths(6), t1.AddMonths(7));
        });
        gate124.SetResult();
        var res124 = await Task.WhenAll(addA124, addB124);
        var versions124 = res124.Select(s => s.Version).OrderBy(v => v).ToArray();
        if (versions124.Length != 2 || versions124[0] != 1 || versions124[1] != 2)
            throw new Exception($"PG-124 expected distinct sequential versions [1, 2], got [{string.Join(",", versions124)}]");
        using (var s124 = app.Services.CreateScope())
        {
            var db = s124.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var persisted124 = await db.RateCardSchedules.IgnoreQueryFilters().AsNoTracking()
                .Where(s => s.RateCardId == rc124.Id)
                .OrderBy(s => s.Version)
                .ToListAsync();
            if (persisted124.Count != 2 || persisted124[0].Version != 1 || persisted124[1].Version != 2)
                throw new Exception($"PG-124 DB persisted schedule verification failed: count={persisted124.Count}");
        }
        Console.WriteLine("  [PASS] PG-124: Concurrent schedule additions across different facilities allocated & persisted distinct versions [1, 2].");

        // PG-125: Pricing-line mutation races against schedule archival/supersession
        var sched125 = res124[0];
        var gate125 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Exception? lineEx125 = null;
        Exception? archSchedEx125 = null;
        var lineTask125 = Task.Run(async () =>
        {
            await gate125.Task;
            try
            {
                using var sc = app.Services.CreateScope();
                sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
                await sc.ServiceProvider.GetRequiredService<IRateCardService>().AddLineAsync(
                    sched125.Id, BillableActivityType.Putaway, "PALLET", RateModelType.PerPallet, PricingTierCalculationModel.FlatRate, 25m);
            }
            catch (Exception ex) { lineEx125 = ex; }
        });
        var archSchedTask125 = Task.Run(async () =>
        {
            await gate125.Task;
            try
            {
                using var sc = app.Services.CreateScope();
                sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
                await sc.ServiceProvider.GetRequiredService<IRateCardService>().ArchiveScheduleAsync(sched125.Id);
            }
            catch (Exception ex) { archSchedEx125 = ex; }
        });
        gate125.SetResult();
        await Task.WhenAll(lineTask125, archSchedTask125);
        if (archSchedEx125 != null)
            throw new Exception($"PG-125 archive schedule failed unexpectedly: {archSchedEx125}");
        var postArchLine = await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc124.Id}/schedules/{sched125.Id}/lines", adminJwt, new { activityType = BillableActivityType.PickUnit, unitOfMeasure = "UNIT", rateModel = RateModelType.PerUnit, tierModel = PricingTierCalculationModel.FlatRate, baseRate = 1m }));
        if (postArchLine.IsSuccessStatusCode)
            throw new Exception("PG-125 allowed adding pricing line to archived schedule!");

        // PG-125b: Historical pricing-line integrity against concurrent RateActivityAsync
        var rc125b = await (await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/rate-cards", adminJwt, new { clientId, rateCardCode = "RC-PG125B", name = "PG125B", currency = "USD" }))).Content.ReadFromJsonAsync<RateCardDto>();
        await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc125b!.Id}/activate", adminJwt));
        var sched125b = await (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc125b.Id}/schedules", adminJwt, new { facilityId = facId, effectiveFromUtc = t1.AddMonths(7), effectiveToUtc = t1.AddMonths(8) }))).Content.ReadFromJsonAsync<RateCardScheduleDto>();
        await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc125b.Id}/schedules/{sched125b!.Id}/lines", adminJwt, new { activityType = BillableActivityType.InboundReceiving, unitOfMeasure = "PALLET", rateModel = RateModelType.PerPallet, tierModel = PricingTierCalculationModel.FlatRate, baseRate = 12m }));
        await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc125b.Id}/schedules/{sched125b.Id}/activate", adminJwt));

        Guid act125bId;
        using (var s125Seed = app.Services.CreateScope())
        {
            s125Seed.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
            var actSvc = s125Seed.ServiceProvider.GetRequiredService<IBillableActivityService>();
            var act125b = await actSvc.RecordActivityAsync(new RecordBillableActivityRequest
            {
                ClientId = clientId,
                FacilityId = facId,
                ActivityType = BillableActivityType.InboundReceiving,
                SourceType = "ReceivingSession",
                SourceId = Guid.NewGuid(),
                SourceReference = "REC-PG125B",
                Quantity = 2m,
                UnitOfMeasure = "PALLET",
                OccurredAtUtc = t1.AddMonths(7).AddDays(2),
                IdempotencyKey = "PG125B-UNRATED"
            });
            act125bId = act125b.BillableActivityId;
        }

        var gate125b = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Exception? rateEx125b = null;
        Exception? addLineEx125b = null;
        var rateTask125b = Task.Run(async () =>
        {
            await gate125b.Task;
            try
            {
                using var sc = app.Services.CreateScope();
                sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
                await sc.ServiceProvider.GetRequiredService<IRatingEngineService>().RateActivityAsync(act125bId, sched125b.Id);
            }
            catch (Exception ex) { rateEx125b = ex; }
        });
        var addLineTask125b = Task.Run(async () =>
        {
            await gate125b.Task;
            try
            {
                using var sc = app.Services.CreateScope();
                sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
                await sc.ServiceProvider.GetRequiredService<IRateCardService>().AddLineAsync(
                    sched125b.Id, BillableActivityType.Putaway, "PALLET", RateModelType.PerPallet, PricingTierCalculationModel.FlatRate, 99m);
            }
            catch (Exception ex) { addLineEx125b = ex; }
        });
        gate125b.SetResult();
        await Task.WhenAll(rateTask125b, addLineTask125b);
        if (rateEx125b != null)
            throw new Exception($"PG-125b rating failed unexpectedly: {rateEx125b}");

        var postRateLineResp = await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc125b.Id}/schedules/{sched125b.Id}/lines", adminJwt, new { activityType = BillableActivityType.PickUnit, unitOfMeasure = "UNIT", rateModel = RateModelType.PerUnit, tierModel = PricingTierCalculationModel.FlatRate, baseRate = 1m }));
        if (postRateLineResp.IsSuccessStatusCode)
            throw new Exception("PG-125b allowed adding pricing line to active schedule already referenced by rated activity!");

        using (var s125Check = app.Services.CreateScope())
        {
            var db = s125Check.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var ratedAct = await db.BillableActivities.IgnoreQueryFilters().AsNoTracking().FirstAsync(a => a.Id == act125bId);
            if (ratedAct.Status != BillableActivityStatus.Rated || ratedAct.RateCardScheduleId != sched125b.Id || ratedAct.UnitPrice != 12m)
                throw new Exception($"PG-125b rated activity state mismatch: status={ratedAct.Status}, sched={ratedAct.RateCardScheduleId}, unitPrice={ratedAct.UnitPrice}");
        }
        Console.WriteLine("  [PASS] PG-125: Pricing-line mutation vs schedule lifecycle archival and concurrent RateActivityAsync serialized cleanly.");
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
