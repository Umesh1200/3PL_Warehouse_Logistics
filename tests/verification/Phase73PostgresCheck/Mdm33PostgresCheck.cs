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
            ["CredentialVault:Provider"] = "HashiCorpVault",
            ["CredentialVault:ExternalVaultEndpoint"] = "https://vault.test.internal:8200",
            ["CredentialVault:KmsKeyIdentifier"] = "kms-prod-test-key-01",
            ["CredentialVault:VaultAuthMode"] = "TokenEnvVar",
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

        // PG-122c: HandlingActivityIngestionService attachment vs forced period-lock winner
        var t122cStart = t1.AddMonths(14).AddDays(1);
        var t122cEnd = t1.AddMonths(15);
        var p122c = await (await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/periods", adminJwt, new { clientId, facilityId = facId, periodCode = "2026-PG122C", name = "PG122C", startDateUtc = t122cStart, endDateUtc = t122cEnd }))).Content.ReadFromJsonAsync<BillingPeriodDto>();
        var lockAcquired122c = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Exception? lockEx122c = null;
        Exception? ingestEx122c = null;
        var lockTask122c = Task.Run(async () =>
        {
            try
            {
                using var sc = app.Services.CreateScope();
                sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
                var db = sc.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var svc = sc.ServiceProvider.GetRequiredService<IBillableActivityService>();
                await db.ExecuteWithInvoiceSequenceLockAsync(clientId, t122cEnd.Year, "INV", async () =>
                {
                    lockAcquired122c.SetResult();
                    await Task.Delay(250);
                    return await svc.LockBillingPeriodAsync(p122c!.Id);
                }, billingPeriodId: p122c!.Id);
            }
            catch (Exception ex) { lockAcquired122c.TrySetResult(); lockEx122c = ex; }
        });
        await lockAcquired122c.Task;
        var ingestTask122c = Task.Run(async () =>
        {
            try
            {
                using var sc = app.Services.CreateScope();
                sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
                await sc.ServiceProvider.GetRequiredService<IHandlingActivityIngestionService>().IngestActivityAsync(new IngestHandlingActivityRequest
                {
                    ClientId = clientId,
                    FacilityId = facId,
                    ActivityType = BillableActivityType.InboundReceiving,
                    SourceType = "ReceivingSession",
                    SourceId = Guid.NewGuid(),
                    SourceReference = "REC-PG122C",
                    Quantity = 1m,
                    UnitOfMeasure = "PALLET",
                    OccurredAtUtc = t122cStart.AddDays(3),
                    IdempotencyKey = "PG122C-INGEST-RACE",
                    BillingPeriodId = p122c!.Id,
                    AutoRate = false
                });
            }
            catch (Exception ex) { ingestEx122c = ex; }
        });
        await Task.WhenAll(lockTask122c, ingestTask122c);
        if (lockEx122c != null)
            throw new Exception($"PG-122c forced lock failed unexpectedly: {lockEx122c}");
        if (ingestEx122c is not InvalidDomainStateException)
            throw new Exception($"PG-122c expected InvalidDomainStateException on handling ingestion into locked period, got {ingestEx122c?.GetType().Name ?? "null"}");
        using (var s122c = app.Services.CreateScope())
        {
            var db = s122c.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var count122c = await db.BillableActivities.IgnoreQueryFilters().CountAsync(a => a.BillingPeriodId == p122c!.Id);
            if (count122c != 0)
                throw new Exception($"PG-122c expected 0 activities in locked period, got {count122c}");
        }
        Console.WriteLine("  [PASS] PG-122: Concurrent activity & handling-ingestion attachment vs forced period-lock and billing execution serialized cleanly.");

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

        // PG-125c: Batch rating vs forced RateCard archival
        var t125cStart = t1.AddMonths(9).AddDays(1);
        var t125cEnd = t1.AddMonths(10);
        var rc125c = await (await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/rate-cards", adminJwt, new { clientId, rateCardCode = "RC-PG125C", name = "PG125C", currency = "USD" }))).Content.ReadFromJsonAsync<RateCardDto>();
        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc125c!.Id}/activate", adminJwt))).EnsureSuccessStatusCode();
        var sched125c = await (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc125c.Id}/schedules", adminJwt, new { facilityId = facId, effectiveFromUtc = t125cStart, effectiveToUtc = t125cEnd }))).Content.ReadFromJsonAsync<RateCardScheduleDto>();
        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc125c.Id}/schedules/{sched125c!.Id}/lines", adminJwt, new { activityType = BillableActivityType.InboundReceiving, unitOfMeasure = "PALLET", rateModel = RateModelType.PerPallet, tierModel = PricingTierCalculationModel.FlatRate, baseRate = 15m }))).EnsureSuccessStatusCode();
        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc125c.Id}/schedules/{sched125c.Id}/activate", adminJwt))).EnsureSuccessStatusCode();
        var p125c = await (await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/periods", adminJwt, new { clientId, facilityId = facId, periodCode = "2026-PG125C", name = "PG125C", startDateUtc = t125cStart, endDateUtc = t125cEnd }))).Content.ReadFromJsonAsync<BillingPeriodDto>();
        var act125c = await (await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/activities", adminJwt, new { clientId, facilityId = facId, activityType = BillableActivityType.InboundReceiving, sourceType = "ReceivingSession", sourceId = Guid.NewGuid(), sourceReference = "REC-PG125C", quantity = 2m, unitOfMeasure = "PALLET", occurredAtUtc = t125cStart.AddDays(2), idempotencyKey = "PG125C-BATCH-ARCH", billingPeriodId = p125c!.Id }))).Content.ReadFromJsonAsync<RecordBillableActivityResult>();

        var lock125cReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Exception? archEx125c = null;
        var archTask125c = Task.Run(async () =>
        {
            try
            {
                using var sc = app.Services.CreateScope();
                sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
                var db = sc.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var svc = sc.ServiceProvider.GetRequiredService<IRateCardService>();
                await db.ExecuteInTransactionAsync(async () =>
                {
                    await using var l = await db.AcquireScopedIdempotencyLockAsync("RATE_CARD_AGGREGATE", clientId, rc125c.Id.ToString("N"));
                    lock125cReady.SetResult();
                    await Task.Delay(250);
                    return await svc.ArchiveRateCardAsync(rc125c.Id);
                });
            }
            catch (Exception ex) { lock125cReady.TrySetResult(); archEx125c = ex; }
        });
        await lock125cReady.Task;
        var batchTask125c = Task.Run(async () =>
        {
            using var sc = app.Services.CreateScope();
            sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
            return await sc.ServiceProvider.GetRequiredService<IRatingEngineService>().RateActivitiesBatchAsync(clientId, facId, p125c.Id);
        });
        await Task.WhenAll(archTask125c, batchTask125c);
        if (archEx125c != null)
            throw new Exception($"PG-125c archive failed unexpectedly: {archEx125c}");
        var batchRes125c = await batchTask125c;
        if (batchRes125c.SuccessfullyRatedCount != 0 || batchRes125c.MissingRateCount != 1)
            throw new Exception($"PG-125c expected 0 rated / 1 missing after archival, got rated={batchRes125c.SuccessfullyRatedCount}, missing={batchRes125c.MissingRateCount}");
        using (var s125cCheck = app.Services.CreateScope())
        {
            var db = s125cCheck.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var a125cDb = await db.BillableActivities.IgnoreQueryFilters().AsNoTracking().FirstAsync(a => a.Id == act125c!.BillableActivityId);
            if (a125cDb.Status != BillableActivityStatus.PendingRating)
                throw new Exception($"PG-125c expected PendingRating after archival, got {a125cDb.Status}");
        }

        // PG-125d: Batch rating winner vs waiting pricing-line mutation
        var t125dStart = t1.AddMonths(10).AddDays(1);
        var t125dEnd = t1.AddMonths(11);
        var rc125d = await (await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/rate-cards", adminJwt, new { clientId, rateCardCode = "RC-PG125D", name = "PG125D", currency = "USD" }))).Content.ReadFromJsonAsync<RateCardDto>();
        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc125d!.Id}/activate", adminJwt))).EnsureSuccessStatusCode();
        var sched125d = await (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc125d.Id}/schedules", adminJwt, new { facilityId = facId, effectiveFromUtc = t125dStart, effectiveToUtc = t125dEnd }))).Content.ReadFromJsonAsync<RateCardScheduleDto>();
        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc125d.Id}/schedules/{sched125d!.Id}/lines", adminJwt, new { activityType = BillableActivityType.InboundReceiving, unitOfMeasure = "PALLET", rateModel = RateModelType.PerPallet, tierModel = PricingTierCalculationModel.FlatRate, baseRate = 18m }))).EnsureSuccessStatusCode();
        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc125d.Id}/schedules/{sched125d.Id}/activate", adminJwt))).EnsureSuccessStatusCode();
        var p125d = await (await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/periods", adminJwt, new { clientId, facilityId = facId, periodCode = "2026-PG125D", name = "PG125D", startDateUtc = t125dStart, endDateUtc = t125dEnd }))).Content.ReadFromJsonAsync<BillingPeriodDto>();
        var act125d = await (await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/activities", adminJwt, new { clientId, facilityId = facId, activityType = BillableActivityType.InboundReceiving, sourceType = "ReceivingSession", sourceId = Guid.NewGuid(), sourceReference = "REC-PG125D", quantity = 1m, unitOfMeasure = "PALLET", occurredAtUtc = t125dStart.AddDays(2), idempotencyKey = "PG125D-BATCH-LINE", billingPeriodId = p125d!.Id }))).Content.ReadFromJsonAsync<RecordBillableActivityResult>();

        var lock125dReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Exception? addLineEx125d = null;
        var batchTask125d = Task.Run(async () =>
        {
            using var sc = app.Services.CreateScope();
            sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
            var db = sc.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var eng = sc.ServiceProvider.GetRequiredService<IRatingEngineService>();
            return await db.ExecuteInTransactionAsync(async () =>
            {
                await using var l = await db.AcquireScopedIdempotencyLockAsync("RATE_CARD_AGGREGATE", clientId, rc125d.Id.ToString("N"));
                lock125dReady.SetResult();
                await Task.Delay(250);
                return await eng.RateActivitiesBatchAsync(clientId, facId, p125d.Id);
            });
        });
        await lock125dReady.Task;
        var addLineTask125d = Task.Run(async () =>
        {
            try
            {
                using var sc = app.Services.CreateScope();
                sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
                await sc.ServiceProvider.GetRequiredService<IRateCardService>().AddLineAsync(
                    sched125d.Id, BillableActivityType.Putaway, "PALLET", RateModelType.PerPallet, PricingTierCalculationModel.FlatRate, 77m);
            }
            catch (Exception ex) { addLineEx125d = ex; }
        });
        await Task.WhenAll(batchTask125d, addLineTask125d);
        var batchRes125d = await batchTask125d;
        if (batchRes125d.SuccessfullyRatedCount != 1)
            throw new Exception($"PG-125d expected 1 rated activity, got {batchRes125d.SuccessfullyRatedCount}");
        if (addLineEx125d is not InvalidDomainStateException)
            throw new Exception($"PG-125d expected InvalidDomainStateException on waiting AddLineAsync, got {addLineEx125d?.GetType().Name ?? "null"}");

        // PG-125e: Storage rating vs forced schedule archival
        var t125eStart = t1.AddMonths(11).AddDays(1);
        var t125eEnd = t1.AddMonths(12);
        var rc125e = await (await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/rate-cards", adminJwt, new { clientId, rateCardCode = "RC-PG125E", name = "PG125E", currency = "USD" }))).Content.ReadFromJsonAsync<RateCardDto>();
        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc125e!.Id}/activate", adminJwt))).EnsureSuccessStatusCode();
        var sched125e = await (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc125e.Id}/schedules", adminJwt, new { facilityId = facId, effectiveFromUtc = t125eStart, effectiveToUtc = t125eEnd }))).Content.ReadFromJsonAsync<RateCardScheduleDto>();
        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc125e.Id}/schedules/{sched125e!.Id}/lines", adminJwt, new { activityType = BillableActivityType.StoragePalletDay, unitOfMeasure = "PALLET-DAY", rateModel = RateModelType.PerPallet, tierModel = PricingTierCalculationModel.FlatRate, baseRate = 2.50m }))).EnsureSuccessStatusCode();
        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc125e.Id}/schedules/{sched125e.Id}/activate", adminJwt))).EnsureSuccessStatusCode();

        var snap125eDate = DateOnly.FromDateTime(t125eStart.AddDays(5));
        Guid snap125eId;
        using (var s125eSeed = app.Services.CreateScope())
        {
            s125eSeed.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
            var db = s125eSeed.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var snap = DailyInventorySnapshot.Create(clientId, facId, snap125eDate, t125eStart.AddDays(5));
            snap.TotalBillablePalletCount = 10m;
            snap.FinalizeSnapshot();
            db.DailyInventorySnapshots.Add(snap);
            await db.SaveChangesAsync();
            snap125eId = snap.Id;
        }

        var lock125eReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Exception? archEx125e = null;
        Exception? storageEx125e = null;
        var archTask125e = Task.Run(async () =>
        {
            try
            {
                using var sc = app.Services.CreateScope();
                sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
                var db = sc.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var svc = sc.ServiceProvider.GetRequiredService<IRateCardService>();
                await db.ExecuteInTransactionAsync(async () =>
                {
                    await using var l = await db.AcquireScopedIdempotencyLockAsync("RATE_CARD_AGGREGATE", clientId, rc125e.Id.ToString("N"));
                    lock125eReady.SetResult();
                    await Task.Delay(250);
                    return await svc.ArchiveScheduleAsync(sched125e.Id);
                });
            }
            catch (Exception ex) { lock125eReady.TrySetResult(); archEx125e = ex; }
        });
        await lock125eReady.Task;
        var storageTask125e = Task.Run(async () =>
        {
            try
            {
                using var sc = app.Services.CreateScope();
                sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
                await sc.ServiceProvider.GetRequiredService<IStorageBillingService>().RateDailyStorageSnapshotAsync(snap125eId);
            }
            catch (Exception ex) { storageEx125e = ex; }
        });
        await Task.WhenAll(archTask125e, storageTask125e);
        if (archEx125e != null)
            throw new Exception($"PG-125e archive schedule failed unexpectedly: {archEx125e}");
        if (storageEx125e is not InvalidDomainStateException)
            throw new Exception($"PG-125e expected InvalidDomainStateException on storage rating after schedule archival, got {storageEx125e?.GetType().Name ?? "null"}");
        using (var s125eCheck = app.Services.CreateScope())
        {
            var db = s125eCheck.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var snapDb = await db.DailyInventorySnapshots.IgnoreQueryFilters().AsNoTracking().FirstAsync(s => s.Id == snap125eId);
            var acts125e = await db.BillableActivities.IgnoreQueryFilters().CountAsync(a => a.SourceId == snap125eId);
            if (snapDb.Status != StorageSnapshotStatus.Finalized || acts125e != 0)
                throw new Exception($"PG-125e expected Finalized snapshot with 0 activities, got {snapDb.Status} and {acts125e}");
        }

        // PG-125f: Minimum-spend reconciliation vs forced RateCard archival
        var t125fStart = t1.AddMonths(12).AddDays(1);
        var t125fEnd = t1.AddMonths(13);
        var rc125f = await (await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/rate-cards", adminJwt, new { clientId, rateCardCode = "RC-PG125F", name = "PG125F", currency = "USD" }))).Content.ReadFromJsonAsync<RateCardDto>();
        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc125f!.Id}/activate", adminJwt))).EnsureSuccessStatusCode();
        var sched125f = await (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc125f.Id}/schedules", adminJwt, new { facilityId = facId, effectiveFromUtc = t125fStart, effectiveToUtc = t125fEnd, minimumMonthlySpend = 500m }))).Content.ReadFromJsonAsync<RateCardScheduleDto>();
        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc125f.Id}/schedules/{sched125f!.Id}/activate", adminJwt))).EnsureSuccessStatusCode();
        var p125f = await (await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/periods", adminJwt, new { clientId, facilityId = facId, periodCode = "2026-PG125F", name = "PG125F", startDateUtc = t125fStart, endDateUtc = t125fEnd }))).Content.ReadFromJsonAsync<BillingPeriodDto>();

        var lock125fReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Exception? archEx125f = null;
        var archTask125f = Task.Run(async () =>
        {
            try
            {
                using var sc = app.Services.CreateScope();
                sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
                var db = sc.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var svc = sc.ServiceProvider.GetRequiredService<IRateCardService>();
                await db.ExecuteInTransactionAsync(async () =>
                {
                    await using var l = await db.AcquireScopedIdempotencyLockAsync("RATE_CARD_AGGREGATE", clientId, rc125f.Id.ToString("N"));
                    lock125fReady.SetResult();
                    await Task.Delay(250);
                    return await svc.ArchiveRateCardAsync(rc125f.Id);
                });
            }
            catch (Exception ex) { lock125fReady.TrySetResult(); archEx125f = ex; }
        });
        await lock125fReady.Task;
        var reconTask125f = Task.Run(async () =>
        {
            using var sc = app.Services.CreateScope();
            sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
            return await sc.ServiceProvider.GetRequiredService<IStorageBillingService>().ReconcilePeriodSpendCommitmentAsync(clientId, p125f!.Id, facId);
        });
        await Task.WhenAll(archTask125f, reconTask125f);
        if (archEx125f != null)
            throw new Exception($"PG-125f archive failed unexpectedly: {archEx125f}");
        var reconRes125f = await reconTask125f;
        if (reconRes125f.ShortfallCharged)
            throw new Exception("PG-125f charged minimum spend shortfall against archived RateCard!");

        // PG-125g: Storage fallback pricing & actual schedule attribution (with inherited DefaultFacilityId + historical protection)
        var t125gStart = t1.AddMonths(13).AddDays(1);
        var t125gEnd = t1.AddMonths(14);
        var rc125gFac = await (await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/rate-cards", adminJwt, new { clientId, rateCardCode = "RC-PG125GF", name = "PG125G-Fac", currency = "USD", defaultFacilityId = facId }))).Content.ReadFromJsonAsync<RateCardDto>();
        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc125gFac!.Id}/activate", adminJwt))).EnsureSuccessStatusCode();
        var sched125gFac = await (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc125gFac.Id}/schedules", adminJwt, new { facilityId = (Guid?)null, effectiveFromUtc = t125gStart, effectiveToUtc = t125gEnd }))).Content.ReadFromJsonAsync<RateCardScheduleDto>();
        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc125gFac.Id}/schedules/{sched125gFac!.Id}/lines", adminJwt, new { activityType = BillableActivityType.InboundReceiving, unitOfMeasure = "PALLET", rateModel = RateModelType.PerPallet, tierModel = PricingTierCalculationModel.FlatRate, baseRate = 20m }))).EnsureSuccessStatusCode();
        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc125gFac.Id}/schedules/{sched125gFac.Id}/activate", adminJwt))).EnsureSuccessStatusCode();

        var rc125gCw = await (await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/rate-cards", adminJwt, new { clientId, rateCardCode = "RC-PG125GC", name = "PG125G-CW", currency = "USD" }))).Content.ReadFromJsonAsync<RateCardDto>();
        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc125gCw!.Id}/activate", adminJwt))).EnsureSuccessStatusCode();
        var sched125gCw = await (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc125gCw.Id}/schedules", adminJwt, new { facilityId = (Guid?)null, effectiveFromUtc = t125gStart, effectiveToUtc = t125gEnd }))).Content.ReadFromJsonAsync<RateCardScheduleDto>();
        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc125gCw.Id}/schedules/{sched125gCw!.Id}/lines", adminJwt, new
        {
            activityType = BillableActivityType.StoragePalletDay,
            unitOfMeasure = "PALLET-DAY",
            rateModel = RateModelType.PerPallet,
            tierModel = PricingTierCalculationModel.AllUnits,
            baseRate = 3m,
            tiers = new[]
            {
                new { tierIndex = 1, minQuantity = 1m, maxQuantity = (decimal?)100m, unitPrice = 2.75m },
                new { tierIndex = 2, minQuantity = 101m, maxQuantity = (decimal?)null, unitPrice = 2.00m }
            }
        }))).EnsureSuccessStatusCode();
        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc125gCw.Id}/schedules/{sched125gCw.Id}/activate", adminJwt))).EnsureSuccessStatusCode();

        var snap125gDate = DateOnly.FromDateTime(t125gStart.AddDays(5));
        Guid snap125gId;
        using (var s125gSeed = app.Services.CreateScope())
        {
            s125gSeed.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
            var db = s125gSeed.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var snap = DailyInventorySnapshot.Create(clientId, facId, snap125gDate, t125gStart.AddDays(5));
            snap.TotalBillablePalletCount = 12m;
            snap.FinalizeSnapshot();
            db.DailyInventorySnapshots.Add(snap);
            await db.SaveChangesAsync();
            snap125gId = snap.Id;
        }

        using (var s125gRun = app.Services.CreateScope())
        {
            s125gRun.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
            var res125g = await s125gRun.ServiceProvider.GetRequiredService<IStorageBillingService>().RateDailyStorageSnapshotAsync(snap125gId);
            if (res125g.TotalStorageAmount != 33.00m || res125g.CreatedActivities.Count != 1)
                throw new Exception($"PG-125g expected 33.00m storage charge, got {res125g.TotalStorageAmount} ({res125g.CreatedActivities.Count} activities)");
        }

        using (var s125gCheck = app.Services.CreateScope())
        {
            var db = s125gCheck.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var act125g = await db.BillableActivities.IgnoreQueryFilters().AsNoTracking().FirstAsync(a => a.SourceId == snap125gId);
            if (act125g.RateCardId != rc125gCw.Id ||
                act125g.RateCardScheduleId != sched125gCw.Id ||
                act125g.RateCardVersion != sched125gCw.Version ||
                act125g.Currency != "USD" ||
                !act125g.RateCardTierId.HasValue ||
                act125g.UnitPrice != 2.75m)
            {
                throw new Exception($"PG-125g fallback attribution mismatch: RC={act125g.RateCardId} (expected {rc125gCw.Id}), Sched={act125g.RateCardScheduleId} (expected {sched125gCw.Id}), Tier={act125g.RateCardTierId}");
            }
        }

        var postFallbackLineResp = await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc125gCw.Id}/schedules/{sched125gCw.Id}/lines", adminJwt, new { activityType = BillableActivityType.StorageCartonDay, unitOfMeasure = "CARTON-DAY", rateModel = RateModelType.PerCarton, tierModel = PricingTierCalculationModel.FlatRate, baseRate = 0.50m }));
        if (postFallbackLineResp.IsSuccessStatusCode)
            throw new Exception("PG-125g allowed mutating fallback client-wide schedule already referenced by historical storage activity!");

        // PG-125h: Minimum-spend reconciliation permitted on Locked period, rejected on Closed / concurrent billing-sealed period
        var t125hStart = t1.AddMonths(15).AddDays(1);
        var t125hEnd = t1.AddMonths(16);
        var rc125h = await (await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/rate-cards", adminJwt, new { clientId, rateCardCode = "RC-PG125H", name = "PG125H", currency = "USD" }))).Content.ReadFromJsonAsync<RateCardDto>();
        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc125h!.Id}/activate", adminJwt))).EnsureSuccessStatusCode();
        var sched125h = await (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc125h.Id}/schedules", adminJwt, new { facilityId = facId, effectiveFromUtc = t125hStart, effectiveToUtc = t125hEnd, minimumMonthlySpend = 400m }))).Content.ReadFromJsonAsync<RateCardScheduleDto>();
        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc125h.Id}/schedules/{sched125h!.Id}/lines", adminJwt, new { activityType = BillableActivityType.InboundReceiving, unitOfMeasure = "PALLET", rateModel = RateModelType.PerPallet, tierModel = PricingTierCalculationModel.FlatRate, baseRate = 25m }))).EnsureSuccessStatusCode();
        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/rate-cards/{rc125h.Id}/schedules/{sched125h.Id}/activate", adminJwt))).EnsureSuccessStatusCode();

        var p125hLocked = await (await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/periods", adminJwt, new { clientId, facilityId = facId, periodCode = "2026-PG125HL", name = "PG125H-L", startDateUtc = t125hStart, endDateUtc = t125hEnd }))).Content.ReadFromJsonAsync<BillingPeriodDto>();
        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/billing/periods/{p125hLocked!.Id}/lock", adminJwt))).EnsureSuccessStatusCode();
        using (var s125hL = app.Services.CreateScope())
        {
            s125hL.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
            var reconLocked = await s125hL.ServiceProvider.GetRequiredService<IStorageBillingService>().ReconcilePeriodSpendCommitmentAsync(clientId, p125hLocked.Id, facId);
            if (!reconLocked.ShortfallCharged || reconLocked.ShortfallAmount != 400m)
                throw new Exception($"PG-125h expected 400m shortfall on Locked period, got charged={reconLocked.ShortfallCharged}, amount={reconLocked.ShortfallAmount}");
        }

        // Concurrent ExecuteBillingRunAsync closes p125hClosed -> waiting ReconcilePeriodSpendCommitmentAsync must be rejected
        var t125hCStart = t1.AddMonths(16).AddDays(1);
        var t125hCEnd = t1.AddMonths(17);
        var p125hClosed = await (await http.SendAsync(Authed(HttpMethod.Post, "/api/v1/billing/periods", adminJwt, new { clientId, facilityId = facId, periodCode = "2026-PG125HC", name = "PG125H-C", startDateUtc = t125hCStart, endDateUtc = t125hCEnd }))).Content.ReadFromJsonAsync<BillingPeriodDto>();
        (await http.SendAsync(Authed(HttpMethod.Post, $"/api/v1/billing/periods/{p125hClosed!.Id}/lock", adminJwt))).EnsureSuccessStatusCode();
        var lock125hReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Exception? closeEx125h = null;
        Exception? reconEx125h = null;
        var closeTask125h = Task.Run(async () =>
        {
            try
            {
                using var sc = app.Services.CreateScope();
                sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
                var db = sc.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var actSvc = sc.ServiceProvider.GetRequiredService<IBillableActivityService>();
                await db.ExecuteWithInvoiceSequenceLockAsync(clientId, t125hCEnd.Year, "INV", async () =>
                {
                    lock125hReady.SetResult();
                    await Task.Delay(250);
                    return await actSvc.CloseBillingPeriodAsync(p125hClosed!.Id);
                }, billingPeriodId: p125hClosed!.Id);
            }
            catch (Exception ex) { lock125hReady.TrySetResult(); closeEx125h = ex; }
        });
        await lock125hReady.Task;
        var reconTask125h = Task.Run(async () =>
        {
            try
            {
                using var sc = app.Services.CreateScope();
                sc.ServiceProvider.GetRequiredService<ITenantProvider>().SetTenantId(clientId);
                await sc.ServiceProvider.GetRequiredService<IStorageBillingService>().ReconcilePeriodSpendCommitmentAsync(clientId, p125hClosed!.Id, facId);
            }
            catch (Exception ex) { reconEx125h = ex; }
        });
        await Task.WhenAll(closeTask125h, reconTask125h);
        if (closeEx125h != null)
            throw new Exception($"PG-125h close period failed unexpectedly: {closeEx125h}");
        if (reconEx125h is not InvalidDomainStateException)
            throw new Exception($"PG-125h expected InvalidDomainStateException on min-spend reconciliation of Closed period, got {reconEx125h?.GetType().Name ?? "null"}");

        Console.WriteLine("  [PASS] PG-125: Single/batch/storage/min-spend rating vs rate-card & period lifecycle & storage fallback attribution serialized cleanly.");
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
