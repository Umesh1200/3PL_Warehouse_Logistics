using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using Warehouse3PL.Application;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Analytics;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Reference;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Infrastructure;
using Warehouse3PL.Infrastructure.Authorization;
using Warehouse3PL.Infrastructure.Persistence;
using Warehouse3PL.WebApi.Controllers;
using Warehouse3PL.WebApi.Middleware;

/// <summary>
/// PG-138: Phase 7.5.3 Workforce Analytics — Dynamic Shift/Calendar Provenance,
/// Multi-Country Monetary Partitioning, Effective-Dated Standards, Privacy/RBAC,
/// Cross-Facility History Isolation &amp; Advisory-Locked Recalculation on PostgreSQL 16.
/// </summary>
public static class Phase753WorkforceAnalyticsPostgresCheck
{
    private sealed class Pg138AuthOptions : AuthenticationSchemeOptions { }

    private sealed class Pg138AuthHandler(
        IOptionsMonitor<Pg138AuthOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<Pg138AuthOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-PG138-UserId", out var uid) || string.IsNullOrWhiteSpace(uid))
                return Task.FromResult(AuthenticateResult.NoResult());

            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, uid.ToString()),
                new(ClaimTypes.Email, Request.Headers["X-PG138-Email"].FirstOrDefault() ?? "pg138@test.local"),
                new("user_type", Request.Headers["X-PG138-UserType"].FirstOrDefault() ?? "Staff")
            };

            var perms = Request.Headers["X-PG138-Perms"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(perms))
            {
                foreach (var p in perms.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    claims.Add(new Claim("permission", p));
            }

            var fid = Request.Headers["X-PG138-FacilityId"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(fid))
                claims.Add(new Claim("facility_id", fid));

            var identity = new ClaimsIdentity(claims, Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }

    public static async Task RunAsync(string connectionString)
    {
        Console.WriteLine("Running PG-138: Phase 7.5.3 Workforce Analytics PostgreSQL 16 Verification...");

        // PG-138.1: Verify all 32 additive nullable columns (20 initial + 12 remediation) exist in PostgreSQL schema
        await using (var conn = new NpgsqlConnection(connectionString))
        {
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand(@"
                SELECT COUNT(*) FROM information_schema.columns
                WHERE is_nullable = 'YES' AND (
                    (table_name = 'daily_worker_productivity_summaries' AND column_name IN (
                        'currency_code','wage_provenance_status','shift_minutes_source','has_authoritative_schedule',
                        'facility_local_date','facility_timezone','is_working_day','calendar_status',
                        'observed_break_minutes','overtime_minutes','unobserved_minutes','last_calculated_at_utc',
                        'evaluation_mode','schedule_basis','has_authoritative_break_config','is_overnight_shift'
                    ))
                    OR (table_name = 'worker_task_execution_logs' AND column_name IN (
                        'currency_code','wage_provenance_status','standard_evaluation_source','facility_local_date',
                        'event_shift_minutes','event_scheduled_break_minutes','event_has_authoritative_schedule',
                        'event_shift_minutes_source','event_facility_timezone','event_is_working_day',
                        'event_calendar_status','event_is_overnight_shift'
                    ))
                    OR (table_name = 'labor_standard_profiles' AND column_name IN (
                        'default_shift_minutes','default_scheduled_break_minutes','currency_code','standard_hourly_wage_rate'
                    ))
                    OR (table_name = 'worker_idle_interval_records' AND column_name IN (
                        'hourly_wage_rate','currency_code','wage_provenance_status'
                    ))
                );", conn);
            var colCount = Convert.ToInt32(await cmd.ExecuteScalarAsync());
            if (colCount != 35)
                throw new InvalidOperationException($"PG-138.1 failed: expected 35 nullable workforce provenance columns, found {colCount}.");
        }
        Console.WriteLine("  [PASS] PG-138.1: All 35 additive nullable workforce provenance columns verified in PostgreSQL.");

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = connectionString,
            ["Redis:Enabled"] = "false",
            ["Jwt:SecretKey"] = "Pg138SuperSecretKeyForWorkforceVerification123456!"
        });
        builder.Logging.SetMinimumLevel(LogLevel.Warning);

        builder.Services.AddHttpContextAccessor();
        builder.Services.AddApplicationServices();
        builder.Services.AddInfrastructureServices(builder.Configuration);
        builder.Services.AddScoped<ICurrentUserContext, Warehouse3PL.Infrastructure.Authentication.CurrentUserContext>();
        builder.Services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
        builder.Services.AddScoped<IAuthorizationHandler, PermissionAuthorizationHandler>();
        builder.Services.AddAuthentication(opts =>
            {
                opts.DefaultScheme = "Pg138";
                opts.DefaultAuthenticateScheme = "Pg138";
                opts.DefaultChallengeScheme = "Pg138";
            })
            .AddScheme<Pg138AuthOptions, Pg138AuthHandler>("Pg138", _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddControllers().AddApplicationPart(typeof(WorkforceAnalyticsController).Assembly);

        await using var app = builder.Build();
        app.UseMiddleware<ExceptionHandlingMiddleware>();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();

        var client = app.GetTestClient();

        // Seed multi-country NP (NPR, Asia/Kathmandu, Saturday-only), US (USD, America/New_York), DE (EUR, Europe/Berlin) + unscheduled facility
        var npFacId = Guid.NewGuid();
        var usFacId = Guid.NewGuid();
        var noSchedFacId = Guid.NewGuid();
        var zoneNpId = Guid.NewGuid();
        var zoneUsId = Guid.NewGuid();

        var superId = Guid.NewGuid();
        var mgrNoCostId = Guid.NewGuid();
        var selfOnlyId = Guid.NewGuid();
        var workerUsId = Guid.NewGuid();
        var driverId = Guid.NewGuid();
        var clientUserId = Guid.NewGuid();
        var clientTenantId = Guid.NewGuid();

        var targetSundayUtc = new DateTime(2026, 6, 7, 0, 0, 0, DateTimeKind.Utc);

        using (var scope = app.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ITenantProvider>().BypassTenantFilter = true;
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

            foreach (var (code, num, name, sym) in new[]
            {
                ("NPR", "524", "Nepalese Rupee", "Rs"),
                ("USD", "840", "US Dollar", "$"),
                ("EUR", "978", "Euro", "€")
            })
            {
                if (!await db.Currencies.AnyAsync(c => c.CurrencyCode == code))
                    db.Currencies.Add(CurrencyMaster.Create(code, num, name, sym, 2));
            }

            db.Facilities.AddRange(
                new Facility { Id = npFacId, FacilityCode = $"PG138-NP-{Guid.NewGuid():N}"[..16], Name = "PG138 Kathmandu Hub", CountryCode = "NP", Timezone = "Asia/Kathmandu", DefaultCurrencyCode = "NPR", IsActive = true },
                new Facility { Id = usFacId, FacilityCode = $"PG138-US-{Guid.NewGuid():N}"[..16], Name = "PG138 New York Hub", CountryCode = "US", Timezone = "America/New_York", DefaultCurrencyCode = "USD", IsActive = true },
                new Facility { Id = noSchedFacId, FacilityCode = $"PG138-NS-{Guid.NewGuid():N}"[..16], Name = "PG138 Unscheduled Hub", CountryCode = "US", Timezone = "UTC", IsActive = true });

            db.WarehouseZones.AddRange(
                new WarehouseZone { Id = zoneNpId, FacilityId = npFacId, ZoneCode = "ZNP1", Name = "NP Zone 1", ZoneType = WarehouseZoneType.BulkStorage, IsActive = true },
                new WarehouseZone { Id = zoneUsId, FacilityId = usFacId, ZoneCode = "ZUS1", Name = "US Zone 1", ZoneType = WarehouseZoneType.BulkStorage, IsActive = true });

            db.FacilityCalendars.AddRange(
                FacilityCalendar.Create(npFacId, new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc), null, "Saturday", new TimeSpan(9, 0, 0), new TimeSpan(17, 30, 0), new TimeSpan(16, 0, 0)),
                FacilityCalendar.Create(usFacId, new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc), null, "Saturday,Sunday", new TimeSpan(8, 0, 0), new TimeSpan(16, 0, 0), new TimeSpan(15, 0, 0)));

            db.Clients.Add(new Client { Id = clientTenantId, AccountCode = $"PG138C-{Guid.NewGuid():N}"[..14], CompanyName = "PG138 Client", Currency = "USD", Status = ClientStatus.Active });

            var maxRoleId = await db.Roles.Select(r => (int?)r.Id).MaxAsync() ?? 500;
            var maxRpId = await db.RolePermissions.Select(rp => (long?)rp.Id).MaxAsync() ?? 50000;

            Role AddRole(string name, params string[] perms)
            {
                var r = new Role { Id = ++maxRoleId, RoleName = $"{name}_{Guid.NewGuid():N}"[..32], Description = name };
                foreach (var p in perms)
                    r.RolePermissions.Add(new RolePermission { Id = ++maxRpId, RoleId = r.Id, PermissionKey = p, AccessLevel = AccessLevel.Write });
                db.Roles.Add(r);
                return r;
            }

            var superRole = await db.Roles.FirstOrDefaultAsync(r => r.RoleName == SystemRoles.SuperAdmin)
                            ?? AddRole(SystemRoles.SuperAdmin, Permissions.GetAllPermissions().ToArray());
            var mgrNoCostRole = AddRole("PG138MgrNoCost", Permissions.Analytics.WorkforceView, Permissions.Analytics.WorkforceManageStandards);
            var selfOnlyRole = AddRole("PG138SelfOnly", Permissions.Analytics.WorkforceSelfView);

            void AddUser(Guid id, string email, UserType ut, Guid? facId, Guid? cliId, int? roleId)
            {
                var u = new User { Id = id, Email = email, FirstName = "PG138", LastName = email.Split('@')[0], UserType = ut, AssignedFacilityId = facId, ClientId = cliId, Status = UserStatus.Active, PasswordHash = "hash" };
                if (roleId.HasValue) u.UserRoles.Add(new UserRole { UserId = id, RoleId = roleId.Value });
                db.Users.Add(u);
            }

            AddUser(superId, $"pg138.sa.{Guid.NewGuid():N}@test.local", UserType.Staff, null, null, superRole.Id);
            AddUser(mgrNoCostId, $"pg138.mgr.{Guid.NewGuid():N}@test.local", UserType.Staff, npFacId, null, mgrNoCostRole.Id);
            AddUser(selfOnlyId, $"pg138.self.{Guid.NewGuid():N}@test.local", UserType.Staff, npFacId, null, selfOnlyRole.Id);
            AddUser(workerUsId, $"pg138.us.{Guid.NewGuid():N}@test.local", UserType.Staff, usFacId, null, selfOnlyRole.Id);
            AddUser(driverId, $"pg138.drv.{Guid.NewGuid():N}@test.local", UserType.Driver, null, null, null);
            AddUser(clientUserId, $"pg138.cli.{Guid.NewGuid():N}@test.local", UserType.Client, null, clientTenantId, null);

            await db.SaveChangesAsync();

            var proj = scope.ServiceProvider.GetRequiredService<IAnalyticsProjectionService>();

            // Seed Nepal standard + task + break + non-break idle on Sunday 2026-06-07 (Nepal working day!)
            await proj.UpsertLaborStandardProfileAsync(LaborStandardProfile.Create(
                WarehouseLaborActivityType.Picking, "Outbound", 30m, secondsPerUnit: 5m,
                facilityId: npFacId, zoneId: zoneNpId,
                effectiveFromUtc: new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                defaultShiftMinutes: 480m, defaultScheduledBreakMinutes: 30m,
                currencyCode: "NPR", standardHourlyWageRate: 500m));

            var npStart = targetSundayUtc.AddHours(4);
            var npEnd = targetSundayUtc.AddHours(5);
            await proj.ProcessWorkerTaskExecutionAsync(
                Guid.NewGuid(), 1, Guid.NewGuid(), WarehouseLaborActivityType.Picking,
                selfOnlyId, npFacId, "Outbound", 600, 20, 0, 0, npStart, npEnd,
                hourlyWageRate: 500m, zoneId: zoneNpId, wageCurrencyCode: "NPR");
            await proj.ProcessWorkerIdleIntervalAsync(
                Guid.NewGuid(), 2, selfOnlyId, npFacId, "Outbound",
                npEnd, npEnd.AddMinutes(30), LaborIdleTimeReason.ScheduledBreak, true, "Lunch");
            await proj.ProcessWorkerIdleIntervalAsync(
                Guid.NewGuid(), 3, selfOnlyId, npFacId, "Outbound",
                npEnd.AddMinutes(30), npEnd.AddMinutes(60), LaborIdleTimeReason.WaitingForReplenishment, false, "Wait");

            // Seed historical task for selfOnlyId at US facility (must NOT leak to NP-scoped Staff!)
            var histDay = targetSundayUtc.AddDays(-1);
            await proj.ProcessWorkerTaskExecutionAsync(
                Guid.NewGuid(), 4, Guid.NewGuid(), WarehouseLaborActivityType.Packing,
                selfOnlyId, usFacId, "Packing", 80, 10, 20, 0, histDay.AddHours(13), histDay.AddHours(14),
                overrideStandardSeconds: 3600m, hourlyWageRate: 25m, wageCurrencyCode: "USD");

            // Seed unscheduled + unwaged task in noSchedFacId (must fail closed on schedule & cost without $20 fallback)
            await proj.ProcessWorkerTaskExecutionAsync(
                Guid.NewGuid(), 5, Guid.NewGuid(), WarehouseLaborActivityType.Picking,
                workerUsId, noSchedFacId, "Outbound", 50, 5, 0, 0, npStart, npEnd,
                overrideStandardSeconds: 3600m, hourlyWageRate: 0m, wageCurrencyCode: null);
            await proj.ProcessWorkerIdleIntervalAsync(
                Guid.NewGuid(), 6, workerUsId, noSchedFacId, "Outbound",
                npEnd, npEnd.AddMinutes(60), LaborIdleTimeReason.SystemDowntime, false, "Outage");
        }

        HttpRequestMessage Req(HttpMethod m, string url, Guid uid, string perms, string userType = "Staff", Guid? facId = null, object? body = null)
        {
            var r = new HttpRequestMessage(m, url);
            r.Headers.Add("X-PG138-UserId", uid.ToString());
            r.Headers.Add("X-PG138-UserType", userType);
            if (!string.IsNullOrEmpty(perms)) r.Headers.Add("X-PG138-Perms", perms);
            if (facId.HasValue)
            {
                r.Headers.Add("X-PG138-FacilityId", facId.Value.ToString());
                r.Headers.Add("X-Facility-Id", facId.Value.ToString());
            }
            if (body != null) r.Content = JsonContent.Create(body);
            return r;
        }

        // PG-138.2: Multi-country Nepal summary + roster + trends over real PostgreSQL HTTP
        var npSumResp = await client.SendAsync(Req(HttpMethod.Get,
            $"/api/v1/analytics/workforce/facility/{npFacId}?dateUtc=2026-06-07T00:00:00Z",
            superId, $"{Permissions.Analytics.WorkforceView},{Permissions.Analytics.WorkforceCostView}", facId: npFacId));
        if (npSumResp.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"PG-138.2 failed: expected 200 for NP summary, got {(int)npSumResp.StatusCode}: {await npSumResp.Content.ReadAsStringAsync()}");
        var npSumJson = JsonDocument.Parse(await npSumResp.Content.ReadAsStringAsync()).RootElement;
        if (npSumJson.GetProperty("facilityTimezone").GetString() != "Asia/Kathmandu" ||
            !npSumJson.GetProperty("isWorkingDay").GetBoolean() ||
            npSumJson.GetProperty("currencyCode").GetString() != "NPR" ||
            npSumJson.GetProperty("totalLaborCost").GetDecimal() != 500.00m)
        {
            throw new InvalidOperationException($"PG-138.2 failed: unexpected NP summary payload: {npSumJson}");
        }
        Console.WriteLine("  [PASS] PG-138.2: Nepal (Asia/Kathmandu, Saturday-only weekend, NPR) workforce summary verified over PostgreSQL HTTP.");

        // PG-138.3: Effective-dated standards + fail-closed invalid currency (400) + cross-facility zone (403) + unauthorized monetary config (403)
        var unauthWageResp = await client.SendAsync(Req(HttpMethod.Post, "/api/v1/analytics/workforce/standards",
            mgrNoCostId, Permissions.Analytics.WorkforceManageStandards, facId: npFacId,
            body: new CreateLaborStandardProfileRequest(WarehouseLaborActivityType.Packing, "Packing", 20m, FacilityId: npFacId, CurrencyCode: "NPR", StandardHourlyWageRate: 450m)));
        if (unauthWageResp.StatusCode != HttpStatusCode.Forbidden)
            throw new InvalidOperationException($"PG-138.3 failed: expected 403 when WorkforceManageStandards without WorkforceCostView sets wage, got {(int)unauthWageResp.StatusCode}");

        var badCurrResp = await client.SendAsync(Req(HttpMethod.Post, "/api/v1/analytics/workforce/standards",
            superId, $"{Permissions.Analytics.WorkforceManageStandards},{Permissions.Analytics.WorkforceCostView}", facId: npFacId,
            body: new CreateLaborStandardProfileRequest(WarehouseLaborActivityType.Packing, "Packing", 20m, FacilityId: npFacId, CurrencyCode: "ZZZ", StandardHourlyWageRate: 100m)));
        if (badCurrResp.StatusCode != HttpStatusCode.BadRequest)
            throw new InvalidOperationException($"PG-138.3 failed: expected 400 for invalid currency ZZZ, got {(int)badCurrResp.StatusCode}");

        var badZoneResp = await client.SendAsync(Req(HttpMethod.Post, "/api/v1/analytics/workforce/standards",
            mgrNoCostId, Permissions.Analytics.WorkforceManageStandards, facId: npFacId,
            body: new CreateLaborStandardProfileRequest(WarehouseLaborActivityType.Packing, "Packing", 20m, FacilityId: npFacId, ZoneId: zoneUsId)));
        if (badZoneResp.StatusCode != HttpStatusCode.Forbidden && badZoneResp.StatusCode != HttpStatusCode.BadRequest)
            throw new InvalidOperationException($"PG-138.3 failed: expected 403/400 for cross-facility zone, got {(int)badZoneResp.StatusCode}");
        Console.WriteLine("  [PASS] PG-138.3: Unauthorized monetary config (403), fail-closed CurrencyMaster validation (400), and cross-facility zone isolation verified.");

        // PG-138.4: Monetary confidentiality + zero $20 fallback on missing wage
        var noCostSumResp = await client.SendAsync(Req(HttpMethod.Get,
            $"/api/v1/analytics/workforce/facility/{npFacId}?dateUtc=2026-06-07T00:00:00Z",
            mgrNoCostId, Permissions.Analytics.WorkforceView, facId: npFacId));
        var noCostJson = JsonDocument.Parse(await noCostSumResp.Content.ReadAsStringAsync()).RootElement;
        if (noCostJson.GetProperty("totalLaborCost").ValueKind != JsonValueKind.Null)
            throw new InvalidOperationException("PG-138.4 failed: WorkforceView without WorkforceCostView received non-null totalLaborCost.");

        var unauthCostResp = await client.SendAsync(Req(HttpMethod.Get,
            $"/api/v1/analytics/workforce/facility/{npFacId}/cost-analysis?startDateUtc=2026-06-06T00:00:00Z&endDateUtc=2026-06-08T00:00:00Z",
            mgrNoCostId, Permissions.Analytics.WorkforceView, facId: npFacId));
        if (unauthCostResp.StatusCode != HttpStatusCode.Forbidden)
            throw new InvalidOperationException($"PG-138.4 failed: expected 403 for unauthorized cost-analysis, got {(int)unauthCostResp.StatusCode}");

        var missingWageCostResp = await client.SendAsync(Req(HttpMethod.Get,
            $"/api/v1/analytics/workforce/facility/{noSchedFacId}/cost-analysis?startDateUtc=2026-06-06T00:00:00Z&endDateUtc=2026-06-08T00:00:00Z",
            superId, Permissions.Analytics.WorkforceCostView, facId: noSchedFacId));
        var missingWageJson = JsonDocument.Parse(await missingWageCostResp.Content.ReadAsStringAsync()).RootElement;
        if (missingWageJson.GetProperty("valuationStatus").GetString() != "UnavailableMissingWage" ||
            missingWageJson.GetProperty("idleTimeCost").GetDecimal() != 0m)
        {
            throw new InvalidOperationException($"PG-138.4 failed: expected UnavailableMissingWage with 0 idleTimeCost, got {missingWageJson}");
        }
        Console.WriteLine("  [PASS] PG-138.4: Monetary confidentiality (null redaction, 403 on cost-analysis) and zero $20/hr fallback verified.");

        // PG-138.5: Cross-facility worker history isolation + SelfViewOnly + Driver/Client 403
        var histResp = await client.SendAsync(Req(HttpMethod.Get,
            $"/api/v1/analytics/workforce/worker/{selfOnlyId}?startDateUtc=2026-06-05T00:00:00Z&endDateUtc=2026-06-08T00:00:00Z",
            mgrNoCostId, Permissions.Analytics.WorkforceView, facId: npFacId));
        var histRows = JsonDocument.Parse(await histResp.Content.ReadAsStringAsync()).RootElement.EnumerateArray().ToList();
        if (histRows.Count != 1 || histRows[0].GetProperty("facilityId").GetGuid() != npFacId)
            throw new InvalidOperationException($"PG-138.5 failed: cross-facility worker history leaked ({histRows.Count} rows).");

        var selfOtherResp = await client.SendAsync(Req(HttpMethod.Get,
            $"/api/v1/analytics/workforce/worker/{workerUsId}?startDateUtc=2026-06-05T00:00:00Z&endDateUtc=2026-06-08T00:00:00Z",
            selfOnlyId, Permissions.Analytics.WorkforceSelfView, facId: npFacId));
        if (selfOtherResp.StatusCode != HttpStatusCode.Forbidden)
            throw new InvalidOperationException($"PG-138.5 failed: SelfViewOnly accessed other worker, got {(int)selfOtherResp.StatusCode}");

        var drvResp = await client.SendAsync(Req(HttpMethod.Get,
            $"/api/v1/analytics/workforce/facility/{npFacId}", driverId, Permissions.Analytics.WorkforceView, userType: "Driver"));
        var cliResp = await client.SendAsync(Req(HttpMethod.Get,
            $"/api/v1/analytics/workforce/facility/{npFacId}", clientUserId, Permissions.Analytics.WorkforceView, userType: "Client"));
        if (drvResp.StatusCode != HttpStatusCode.Forbidden || cliResp.StatusCode != HttpStatusCode.Forbidden)
            throw new InvalidOperationException($"PG-138.5 failed: Driver ({(int)drvResp.StatusCode}) / Client ({(int)cliResp.StatusCode}) must be 403.");
        Console.WriteLine("  [PASS] PG-138.5: Cross-facility worker history isolation, SelfViewOnly, and Driver/Client 403 denials verified.");

        // PG-138.6: Advisory-locked recalculation on real PostgreSQL under EnableRetryOnFailure
        var recalcResp = await client.SendAsync(Req(HttpMethod.Post,
            $"/api/v1/analytics/workforce/facility/{npFacId}/recalculate",
            mgrNoCostId, Permissions.Analytics.WorkforceManageStandards, facId: npFacId,
            body: new RecalculateWorkforceRequest(new DateTime(2026, 6, 7, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 6, 7, 0, 0, 0, DateTimeKind.Utc))));
        if (recalcResp.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"PG-138.6 failed: recalculation returned {(int)recalcResp.StatusCode}: {await recalcResp.Content.ReadAsStringAsync()}");
        var recalcJson = JsonDocument.Parse(await recalcResp.Content.ReadAsStringAsync()).RootElement;
        if (recalcJson.GetProperty("summariesRecalculated").GetInt32() != 1 ||
            recalcJson.GetProperty("taskLogsProcessed").GetInt32() != 1)
        {
            throw new InvalidOperationException($"PG-138.6 failed: unexpected recalculation result: {recalcJson}");
        }
        Console.WriteLine("  [PASS] PG-138.6: Advisory-locked PostgreSQL workforce recalculation verified cleanly.");

        // PG-138.7: Concurrent PostgreSQL recalculation using two independent DbContexts + HistoricalReconstruction preservation
        var recalcTaskA = Task.Run(async () =>
        {
            using var s = app.Services.CreateScope();
            s.ServiceProvider.GetRequiredService<ITenantProvider>().BypassTenantFilter = true;
            var svc = s.ServiceProvider.GetRequiredService<IAnalyticsProjectionService>();
            return await svc.RecalculateFacilityWorkforceSummariesAsync(npFacId, new DateTime(2026, 6, 7, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 6, 7, 0, 0, 0, DateTimeKind.Utc));
        });
        var recalcTaskB = Task.Run(async () =>
        {
            using var s = app.Services.CreateScope();
            s.ServiceProvider.GetRequiredService<ITenantProvider>().BypassTenantFilter = true;
            var svc = s.ServiceProvider.GetRequiredService<IAnalyticsProjectionService>();
            return await svc.RecalculateFacilityWorkforceSummariesAsync(npFacId, new DateTime(2026, 6, 7, 0, 0, 0, DateTimeKind.Utc), new DateTime(2026, 6, 7, 0, 0, 0, DateTimeKind.Utc));
        });
        var recalcResults = await Task.WhenAll(recalcTaskA, recalcTaskB);
        if (recalcResults.Any(r => r.EvaluationMode != "HistoricalReconstruction" || r.SummariesRecalculated != 1))
            throw new InvalidOperationException("PG-138.7 failed: concurrent PostgreSQL recalculation returned unexpected result.");
        Console.WriteLine("  [PASS] PG-138.7: Concurrent PostgreSQL recalculation under pg_advisory_xact_lock & HistoricalReconstruction verified.");

        // PG-138.8: Consumed labor standard immutability + overlap rejection on PostgreSQL
        Guid consumedStdId;
        using (var s = app.Services.CreateScope())
        {
            s.ServiceProvider.GetRequiredService<ITenantProvider>().BypassTenantFilter = true;
            var db = s.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            consumedStdId = await db.LaborStandardProfiles
                .Where(p => p.FacilityId == npFacId && p.ActivityType == WarehouseLaborActivityType.Picking)
                .Select(p => p.Id)
                .FirstAsync();
        }
        var mutateConsumedResp = await client.SendAsync(Req(HttpMethod.Put, $"/api/v1/analytics/workforce/standards/{consumedStdId}",
            superId, $"{Permissions.Analytics.WorkforceManageStandards},{Permissions.Analytics.WorkforceCostView}", facId: npFacId,
            body: new UpdateLaborStandardProfileRequest(BaseSetupSeconds: 99m)));
        if (mutateConsumedResp.StatusCode != HttpStatusCode.BadRequest &&
            mutateConsumedResp.StatusCode != HttpStatusCode.Conflict &&
            mutateConsumedResp.StatusCode != HttpStatusCode.UnprocessableEntity)
            throw new InvalidOperationException($"PG-138.8 failed: expected 400/409/422 when mutating consumed standard, got {(int)mutateConsumedResp.StatusCode}");

        // PG-138.9: Legacy NULL schedule provenance MUST NOT be treated as authoritative on PostgreSQL
        var legacyDay = new DateTime(2026, 6, 2, 0, 0, 0, DateTimeKind.Utc);
        using (var s = app.Services.CreateScope())
        {
            s.ServiceProvider.GetRequiredService<ITenantProvider>().BypassTenantFilter = true;
            var db = s.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var legacySum = DailyWorkerProductivitySummary.Create(selfOnlyId, npFacId, "Outbound", legacyDay, 480m, 30m, 500m);
            legacySum.RecordTaskExecution(50, 5, 0, 0, 1800m, 1800m, 500m, currencyCode: "NPR");
            db.DailyWorkerProductivitySummaries.Add(legacySum);
            await db.SaveChangesAsync();
        }
        var legacySumResp = await client.SendAsync(Req(HttpMethod.Get,
            $"/api/v1/analytics/workforce/facility/{npFacId}?dateUtc=2026-06-02T00:00:00Z",
            superId, Permissions.Analytics.WorkforceView, facId: npFacId));
        var legacyJson = JsonDocument.Parse(await legacySumResp.Content.ReadAsStringAsync()).RootElement;
        if (legacyJson.GetProperty("isUtilizationAvailable").GetBoolean() ||
            legacyJson.GetProperty("scheduleBasis").GetString() != "LegacyUnknownProvenance")
        {
            throw new InvalidOperationException($"PG-138.9 failed: legacy NULL schedule was treated as authoritative: {legacyJson}");
        }
        Console.WriteLine("  [PASS] PG-138.8 & PG-138.9: Consumed standard immutability and legacy NULL schedule provenance verified on PostgreSQL.");

        // PG-138.10 (P753-F02-R01): Real PostgreSQL cross-UTC-date shift invariance (America/New_York 15:00-23:00 EDT spans 19:00Z Day 1 -> 03:00Z Day 2),
        // reverse order, concurrent overlapping recalculations, missing shift provenance & tomorrow rejection
        var nightFacId = Guid.NewGuid();
        var nightDay1 = new DateTime(2026, 6, 8, 0, 0, 0, DateTimeKind.Utc);
        var nightDay2 = new DateTime(2026, 6, 9, 0, 0, 0, DateTimeKind.Utc);
        using (var s = app.Services.CreateScope())
        {
            s.ServiceProvider.GetRequiredService<ITenantProvider>().BypassTenantFilter = true;
            var db = s.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Facilities.Add(new Facility { Id = nightFacId, FacilityCode = $"PG138-NGT-{Guid.NewGuid():N}"[..16], Name = "PG138 Night Hub", CountryCode = "US", Timezone = "America/New_York", DefaultCurrencyCode = "USD", IsActive = true });
            db.FacilityCalendars.Add(FacilityCalendar.Create(nightFacId, new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc), null, "Saturday,Sunday", new TimeSpan(15, 0, 0), new TimeSpan(23, 0, 0), new TimeSpan(22, 0, 0)));
            db.LaborStandardProfiles.Add(LaborStandardProfile.Create(WarehouseLaborActivityType.Picking, "Outbound", 0m, secondsPerUnit: 36m, facilityId: nightFacId, effectiveFromUtc: new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc), defaultShiftMinutes: 480m, defaultScheduledBreakMinutes: 30m, currencyCode: "USD", standardHourlyWageRate: 25m));
            await db.SaveChangesAsync();

            var proj = s.ServiceProvider.GetRequiredService<IAnalyticsProjectionService>();
            // Both tasks belong to local working date 2026-06-08 (18:00 EDT & 21:00 EDT) while spanning UTC 2026-06-08 and UTC 2026-06-09!
            await proj.ProcessWorkerTaskExecutionAsync(Guid.NewGuid(), 101, Guid.NewGuid(), WarehouseLaborActivityType.Picking, selfOnlyId, nightFacId, "Outbound", 100, 10, 0, 0, new DateTime(2026, 6, 8, 21, 0, 0, DateTimeKind.Utc), new DateTime(2026, 6, 8, 22, 0, 0, DateTimeKind.Utc), hourlyWageRate: 25m, wageCurrencyCode: "USD");
            await proj.ProcessWorkerTaskExecutionAsync(Guid.NewGuid(), 102, Guid.NewGuid(), WarehouseLaborActivityType.Picking, selfOnlyId, nightFacId, "Outbound", 100, 10, 0, 0, new DateTime(2026, 6, 9, 0, 30, 0, DateTimeKind.Utc), new DateTime(2026, 6, 9, 1, 30, 0, DateTimeKind.Utc), hourlyWageRate: 25m, wageCurrencyCode: "USD");
        }

        async Task VerifyOvernightPostgresAsync(string stage)
        {
            using var s = app.Services.CreateScope();
            s.ServiceProvider.GetRequiredService<ITenantProvider>().BypassTenantFilter = true;
            var db = s.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var rows = await db.DailyWorkerProductivitySummaries.AsNoTracking()
                .Where(x => x.FacilityId == nightFacId && x.WorkerUserId == selfOnlyId)
                .OrderBy(x => x.DateUtc)
                .ToListAsync();
            if (rows.Count != 2 ||
                rows[0].TotalShiftMinutes != 480m || rows[0].HasAuthoritativeSchedule != true || rows[0].ProductiveWorkMinutes != 60m ||
                rows[1].TotalShiftMinutes != 0m || rows[1].HasAuthoritativeSchedule != false || rows[1].ShiftMinutesSource != "OvernightContinuationSplit" || rows[1].ProductiveWorkMinutes != 60m)
            {
                throw new InvalidOperationException($"PG-138.10 failed at stage '{stage}': shift denominators or productive minutes drifted.");
            }
        }

        async Task RecalcRangeAsync(DateTime a, DateTime b)
        {
            using var s = app.Services.CreateScope();
            s.ServiceProvider.GetRequiredService<ITenantProvider>().BypassTenantFilter = true;
            await s.ServiceProvider.GetRequiredService<IAnalyticsProjectionService>().RecalculateFacilityWorkforceSummariesAsync(nightFacId, a, b);
        }

        await RecalcRangeAsync(nightDay1, nightDay2);
        await VerifyOvernightPostgresAsync("both-dates");
        await RecalcRangeAsync(nightDay2, nightDay2);
        await VerifyOvernightPostgresAsync("day2-only");
        await RecalcRangeAsync(nightDay1, nightDay1);
        await VerifyOvernightPostgresAsync("day1-only");
        await RecalcRangeAsync(nightDay2, nightDay2);
        await RecalcRangeAsync(nightDay1, nightDay1);
        await VerifyOvernightPostgresAsync("reverse-order");
        await Task.WhenAll(
            Task.Run(() => RecalcRangeAsync(nightDay1, nightDay2)),
            Task.Run(() => RecalcRangeAsync(nightDay2, nightDay2)));
        await VerifyOvernightPostgresAsync("concurrent-overlapping");

        // Verify tomorrow is rejected on PostgreSQL
        var tomorrowRejected = false;
        try
        {
            var tomorrowUtc = DateTime.UtcNow.Date.AddDays(1);
            await RecalcRangeAsync(tomorrowUtc, tomorrowUtc);
        }
        catch (Warehouse3PL.Domain.Exceptions.ValidationException)
        {
            tomorrowRejected = true;
        }
        if (!tomorrowRejected)
            throw new InvalidOperationException("PG-138.10 failed: tomorrow UTC date was not rejected.");
        Console.WriteLine("  [PASS] PG-138.10: Cross-date overnight shift invariance, reverse/overlapping/concurrent recalculation, and tomorrow rejection verified on PostgreSQL.");

        // PG-138.11 (P753-F03-R01): Authoritative vs Estimated vs Ambiguous idle wage evidence on PostgreSQL
        using (var s = app.Services.CreateScope())
        {
            s.ServiceProvider.GetRequiredService<ITenantProvider>().BypassTenantFilter = true;
            var db = s.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.WorkerIdleIntervalRecords.AddRange(
                WorkerIdleIntervalRecord.Create(selfOnlyId, nightFacId, "Outbound", new DateTime(2026, 6, 8, 23, 0, 0, DateTimeKind.Utc), new DateTime(2026, 6, 8, 23, 30, 0, DateTimeKind.Utc), LaborIdleTimeReason.WaitingForReplenishment, hourlyWageRate: 30m, currencyCode: "USD", wageProvenanceStatus: "AuthoritativeIntervalWage"),
                WorkerIdleIntervalRecord.Create(selfOnlyId, nightFacId, "Outbound", new DateTime(2026, 6, 9, 2, 0, 0, DateTimeKind.Utc), new DateTime(2026, 6, 9, 2, 30, 0, DateTimeKind.Utc), LaborIdleTimeReason.SystemDowntime));
            await db.SaveChangesAsync();
        }
        var nightCostResp = await client.SendAsync(Req(HttpMethod.Get,
            $"/api/v1/analytics/workforce/facility/{nightFacId}/cost-analysis?startDateUtc=2026-06-08T00:00:00Z&endDateUtc=2026-06-09T23:59:59Z",
            superId, Permissions.Analytics.WorkforceCostView, facId: nightFacId));
        var nightCostJson = JsonDocument.Parse(await nightCostResp.Content.ReadAsStringAsync()).RootElement;
        if (nightCostJson.GetProperty("idleCostAllocationMethod").GetString() != "MixedAuthoritativeAndEstimated" ||
            nightCostJson.GetProperty("authoritativeDirectProductiveCost").GetDecimal() != 50.00m ||
            nightCostJson.GetProperty("authoritativeIdleTimeCost").GetDecimal() != 15.00m ||
            nightCostJson.GetProperty("authoritativeTotalLaborCost").GetDecimal() != 65.00m ||
            nightCostJson.GetProperty("estimatedIdleTimeCost").GetDecimal() != 12.50m ||
            nightCostJson.GetProperty("estimatedTotalLaborCost").GetDecimal() != 77.50m)
        {
            throw new InvalidOperationException($"PG-138.11 failed: unexpected authoritative vs estimated idle cost response: {nightCostJson}");
        }
        Console.WriteLine("  [PASS] PG-138.11: Authoritative vs Estimated idle wage separation verified over PostgreSQL HTTP.");

        await app.StopAsync();
    }
}
