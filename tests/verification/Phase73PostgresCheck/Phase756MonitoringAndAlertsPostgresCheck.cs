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
using Warehouse3PL.Application;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Analytics;
using Warehouse3PL.Domain.Entities.Billing;
using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Inventory;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Entities.Reference;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Infrastructure;
using Warehouse3PL.Infrastructure.Persistence;
using Warehouse3PL.Infrastructure.Services.Analytics;
using Warehouse3PL.WebApi.Controllers;
using Warehouse3PL.WebApi.Middleware;

/// <summary>
/// PG-141: Phase 7.5.6 Monitoring &amp; Alerts PostgreSQL 16 verification.
/// Verifies:
/// - PG-141.1: Multi-country (NP/NPR, US/USD, DE/EUR) native FreightVariancePercent, canonical ProfitabilityNetContributionAmount + VerifiedApproved FX, and StockAvailable evaluation.
/// - PG-141.2: Real PostgreSQL concurrent advisory-locked rule evaluation deduplication (unique constraint + pg_advisory_xact_lock + persisted monitoring_evaluation_runs).
/// - PG-141.3: Rule version increment (v1 -> v2) with immutable historical alert snapshot preservation.
/// - PG-141.4: Full alert lifecycle (Acknowledge, Dismiss, Reopen, Resolve), invalid transition 400 rejections, and overview/evaluation history parity.
/// - PG-141.5: Driver 403, read-only 403, domain confidentiality 403/filtering (TransportationFinancial &amp; Profitability), live DB permission revocation, and Facility B isolation.
/// - PG-141.9: Cross-date NPR freight variance matching (Day -5 quote vs Day 0 Reconciled actual = +30%, AuthoritativeMatchedFreight).
/// - PG-141.10: Stale analytical evidence lifecycle (StaleEvidenceOnly preserves active alert, ObservedValue, and LastSuccessfulEvaluationAtUtc).
/// - PG-141.11: Future-effective ClientFacilityAccess 403 rejection + deterministic revocation before publication -> 0 unauthorized alerts on PostgreSQL 16.
/// - PG-141.12: True 2-connection PostgreSQL 16 concurrent revocation vs publication fence (shared advisory + FOR SHARE locks) -> 0 unauthorized alerts.
/// - PG-141.13: Cross-granularity package cohort completeness (missing pkgB -> insufficient; complete pkgA+pkgB NPR 1,320 vs 1,000 -> +32%), mixed fresh/stale composite -> StaleProjection, and legacy 8-char EvidenceKey deduplication/auto-resolution on PostgreSQL 16.
/// </summary>
public static class Phase756MonitoringAndAlertsPostgresCheck
{
    private sealed class Pg141AuthOptions : AuthenticationSchemeOptions { }

    private sealed class Pg141AuthHandler : AuthenticationHandler<Pg141AuthOptions>
    {
        public Pg141AuthHandler(IOptionsMonitor<Pg141AuthOptions> options, ILoggerFactory logger, UrlEncoder encoder)
            : base(options, logger, encoder) { }

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var uid = Request.Headers["X-PG141-UserId"].FirstOrDefault();
            if (string.IsNullOrWhiteSpace(uid)) return Task.FromResult(AuthenticateResult.NoResult());

            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, uid),
                new("user_type", Request.Headers["X-PG141-UserType"].FirstOrDefault() ?? "Staff")
            };

            var perms = Request.Headers["X-PG141-Perms"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(perms))
                foreach (var p in perms.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    claims.Add(new Claim("permission", p));

            var roles = Request.Headers["X-PG141-Roles"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(roles))
                foreach (var r in roles.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    claims.Add(new Claim(ClaimTypes.Role, r));

            var tid = Request.Headers["X-PG141-TenantId"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(tid)) claims.Add(new Claim("tenant_id", tid));

            var fid = Request.Headers["X-PG141-FacilityId"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(fid)) claims.Add(new Claim("facility_id", fid));

            var identity = new ClaimsIdentity(claims, "PG141");
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), "PG141")));
        }
    }

    public static async Task RunAsync(string connectionString)
    {
        Console.WriteLine("Running PG-141: Phase 7.5.6 Monitoring & Alerts PostgreSQL verification...");

        var cfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = connectionString,
                ["Jwt:SecretKey"] = "PG141_SuperSecretSigningKey_AtLeast32Chars_Long!!",
                ["Jwt:Issuer"] = "Warehouse3PL.PG141",
                ["Jwt:Audience"] = "Warehouse3PL.PG141",
                ["Cache:EnableRedis"] = "false",
                ["CredentialVault:Provider"] = "LocalEncryptedDev"
            })
            .Build();

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.Configuration.AddConfiguration(cfg);
        builder.WebHost.UseTestServer();
        builder.Services.AddApplicationServices();
        builder.Services.AddInfrastructureServices(builder.Configuration);
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddAuthentication("PG141")
            .AddScheme<Pg141AuthOptions, Pg141AuthHandler>("PG141", _ => { });
        builder.Services.AddAuthorization(options =>
        {
            options.DefaultPolicy = new AuthorizationPolicyBuilder("PG141").RequireAuthenticatedUser().Build();
        });
        builder.Services.AddControllers()
            .AddApplicationPart(typeof(MonitoringController).Assembly)
            .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));

        await using var app = builder.Build();
        app.UseMiddleware<ExceptionHandlingMiddleware>();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();

        var client = app.GetTestClient();

        Guid npFacId, usFacId, deFacId, clientAId, clientBId;
        Guid staffFullId, staffBasicViewId, driverUserId, superAdminId;
        int basicRoleId;
        var day = DateTime.UtcNow.Date.AddDays(-1);

        using (var scope = app.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ITenantProvider>().BypassTenantFilter = true;
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

            foreach (var (code, num, name, sym) in new[] { ("NPR", "524", "Nepalese Rupee", "Rs"), ("USD", "840", "US Dollar", "$"), ("EUR", "978", "Euro", "€") })
            {
                if (!await db.Currencies.AnyAsync(c => c.CurrencyCode == code))
                    db.Currencies.Add(CurrencyMaster.Create(code, num, name, sym, 2));
            }

            var suffix = Guid.NewGuid().ToString("N")[..6];
            var npFac = new Facility { Id = Guid.NewGuid(), FacilityCode = $"PG141-NP-{suffix}", Name = "PG141 Kathmandu", CountryCode = "NP", Timezone = "Asia/Kathmandu", DefaultCurrencyCode = "NPR", IsActive = true };
            var usFac = new Facility { Id = Guid.NewGuid(), FacilityCode = $"PG141-US-{suffix}", Name = "PG141 New York", CountryCode = "US", Timezone = "America/New_York", DefaultCurrencyCode = "USD", IsActive = true };
            var deFac = new Facility { Id = Guid.NewGuid(), FacilityCode = $"PG141-DE-{suffix}", Name = "PG141 Berlin", CountryCode = "DE", Timezone = "Europe/Berlin", DefaultCurrencyCode = "EUR", IsActive = true };
            db.Facilities.AddRange(npFac, usFac, deFac);
            npFacId = npFac.Id;
            usFacId = usFac.Id;
            deFacId = deFac.Id;

            var cliA = new Client { Id = Guid.NewGuid(), AccountCode = $"PG141-A-{suffix}", CompanyName = "PG141 Everest Corp", Status = ClientStatus.Active };
            var cliB = new Client { Id = Guid.NewGuid(), AccountCode = $"PG141-B-{suffix}", CompanyName = "PG141 Atlantic LLC", Status = ClientStatus.Active };
            db.Clients.AddRange(cliA, cliB);
            clientAId = cliA.Id;
            clientBId = cliB.Id;

            db.ClientFacilityAccesses.AddRange(
                new ClientFacilityAccess { ClientId = clientAId, FacilityId = npFacId, EffectiveDate = day.AddDays(-30), Status = FacilityAccessStatus.Active },
                new ClientFacilityAccess { ClientId = clientAId, FacilityId = deFacId, EffectiveDate = day.AddDays(-30), Status = FacilityAccessStatus.Active },
                new ClientFacilityAccess { ClientId = clientBId, FacilityId = usFacId, EffectiveDate = day.AddDays(-30), Status = FacilityAccessStatus.Active });

            // Seed StockOnHand on NP facility (QtyAvailable = 3 -> triggers < 10)
            var loc = new Location { Id = Guid.NewGuid(), FacilityId = npFacId, LocationCode = $"L-{suffix}", Barcode = $"L-{suffix}", LocationType = LocationType.Bin, IsStorable = true, Status = LocationStatus.Active };
            var item = new Item { Id = Guid.NewGuid(), ClientId = clientAId, Sku = $"SKU-{suffix}", Description = "PG141 Item", Status = ItemStatus.Active, WeightKg = 1m };
            db.Locations.Add(loc);
            db.Items.Add(item);
            db.StockOnHand.Add(new StockOnHand { Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, ItemId = item.Id, LocationId = loc.Id, QtyAvailable = 3m });

            // Seed Native NPR FreightVariance (+20%) on NP facility
            db.CarrierFreightCostSummaries.Add(new CarrierFreightCostSummary
            {
                Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, CarrierCode = "NPL-EXP",
                DateUtc = day, TimeGrain = TimeGrain.Daily, Currency = "NPR",
                TotalQuotedAmountUsd = 50000m, TotalBilledAmountUsd = 60000m,
                TotalShipmentsQuotedCount = 4, TotalShipmentsBilledCount = 4
            });

            // Seed Canonical EUR Profitability (-200 EUR) on DE facility + VerifiedApproved EUR->USD FX (1.10 -> -220 USD)
            var dePart = DailyClientProfitabilityPartition.Create(clientAId, deFacId, day, "EUR", ProfitabilityAnalyticsService.CanonicalAllocationPolicyId, 2, DateTime.UtcNow);
            dePart.HasRevenueEvidence = true;
            dePart.HasAuthoritativeCostEvidence = true;
            dePart.NetOperatingRevenue = 1000m;
            dePart.TotalAuthoritativeCost = 1200m;
            dePart.AuthoritativeContribution = -200m;
            dePart.PartialContributionMarginPercent = -20m;
            dePart.ValuationCompletenessStatus = "PartialContribution";
            db.DailyClientProfitabilityPartitions.Add(dePart);

            db.FxRateRecords.Add(new FxRateRecord
            {
                Id = Guid.NewGuid(), BaseCurrencyCode = "EUR", QuoteCurrencyCode = "USD",
                EffectiveFromUtc = day.AddDays(-5), UnitMultiplier = 1,
                BuyRate = 1.09m, SellRate = 1.11m, MidRate = 1.10m,
                ApprovalStatus = FxRateApprovalStatus.VerifiedApproved, IsActive = true, PublishedAtUtc = day.AddDays(-5)
            });

            // Users & Roles
            var fullRoleId = Random.Shared.Next(900000, 924999);
            basicRoleId = fullRoleId + 1;
            var permBaseId = Random.Shared.Next(925000, 949999);

            var fullRole = new Role { Id = fullRoleId, RoleName = $"PG141_Full_{suffix}", Description = "PG141 Full", IsSystemRole = false };
            var basicRole = new Role { Id = basicRoleId, RoleName = $"PG141_Basic_{suffix}", Description = "PG141 Basic", IsSystemRole = false };
            var superRole = await db.Roles.FirstOrDefaultAsync(r => r.RoleName == SystemRoles.SuperAdmin);
            if (superRole == null)
            {
                superRole = new Role { Id = Random.Shared.Next(95000, 99999), RoleName = SystemRoles.SuperAdmin, Description = "SuperAdmin", IsSystemRole = true };
                db.Roles.Add(superRole);
            }
            db.Roles.AddRange(fullRole, basicRole);

            db.RolePermissions.AddRange(
                new RolePermission { Id = permBaseId, RoleId = fullRole.Id, PermissionKey = Permissions.Analytics.MonitoringView, AccessLevel = AccessLevel.Read },
                new RolePermission { Id = permBaseId + 1, RoleId = fullRole.Id, PermissionKey = Permissions.Analytics.MonitoringManage, AccessLevel = AccessLevel.Write },
                new RolePermission { Id = permBaseId + 2, RoleId = fullRole.Id, PermissionKey = Permissions.Analytics.MonitoringAlertsManage, AccessLevel = AccessLevel.Write },
                new RolePermission { Id = permBaseId + 3, RoleId = fullRole.Id, PermissionKey = Permissions.Analytics.MonitoringEvaluate, AccessLevel = AccessLevel.Write },
                new RolePermission { Id = permBaseId + 4, RoleId = fullRole.Id, PermissionKey = Permissions.Analytics.TransportationFinancialView, AccessLevel = AccessLevel.Read },
                new RolePermission { Id = permBaseId + 5, RoleId = fullRole.Id, PermissionKey = Permissions.Analytics.ProfitabilityView, AccessLevel = AccessLevel.Read },
                new RolePermission { Id = permBaseId + 6, RoleId = basicRole.Id, PermissionKey = Permissions.Analytics.MonitoringView, AccessLevel = AccessLevel.Read });

            var uFull = new User { Id = Guid.NewGuid(), Email = $"pg141.full.{suffix}@test.local", FirstName = "Full", LastName = "Mgr", PasswordHash = "x", UserType = UserType.Staff, AssignedFacilityId = npFacId, Status = UserStatus.Active };
            var uBasic = new User { Id = Guid.NewGuid(), Email = $"pg141.basic.{suffix}@test.local", FirstName = "Basic", LastName = "View", PasswordHash = "x", UserType = UserType.Staff, AssignedFacilityId = npFacId, Status = UserStatus.Active };
            var uDrv = new User { Id = Guid.NewGuid(), Email = $"pg141.drv.{suffix}@test.local", FirstName = "Drv", LastName = "User", PasswordHash = "x", UserType = UserType.Driver, Status = UserStatus.Active };
            var uSuper = new User { Id = Guid.NewGuid(), Email = $"pg141.super.{suffix}@test.local", FirstName = "Super", LastName = "Admin", PasswordHash = "x", UserType = UserType.Staff, Status = UserStatus.Active };
            db.Users.AddRange(uFull, uBasic, uDrv, uSuper);
            await db.SaveChangesAsync();

            db.UserRoles.AddRange(
                new UserRole { UserId = uFull.Id, RoleId = fullRole.Id },
                new UserRole { UserId = uBasic.Id, RoleId = basicRole.Id },
                new UserRole { UserId = uSuper.Id, RoleId = superRole.Id });

            staffFullId = uFull.Id;
            staffBasicViewId = uBasic.Id;
            driverUserId = uDrv.Id;
            superAdminId = uSuper.Id;

            await db.SaveChangesAsync();
        }

        HttpRequestMessage BuildReq(HttpMethod method, string url, Guid userId, string userType, string perms, string? roles = null, Guid? facId = null, object? body = null)
        {
            var req = new HttpRequestMessage(method, url);
            req.Headers.Add("X-PG141-UserId", userId.ToString());
            req.Headers.Add("X-PG141-UserType", userType);
            if (!string.IsNullOrWhiteSpace(perms)) req.Headers.Add("X-PG141-Perms", perms);
            if (!string.IsNullOrWhiteSpace(roles)) req.Headers.Add("X-PG141-Roles", roles);
            if (facId.HasValue) req.Headers.Add("X-PG141-FacilityId", facId.Value.ToString());
            if (body != null) req.Content = JsonContent.Create(body);
            return req;
        }

        var fullPerms = string.Join(",", Permissions.Analytics.MonitoringView, Permissions.Analytics.MonitoringManage, Permissions.Analytics.MonitoringAlertsManage, Permissions.Analytics.MonitoringEvaluate, Permissions.Analytics.TransportationFinancialView, Permissions.Analytics.ProfitabilityView);

        // PG-141.1: Create StockAvailable, Native NPR FreightVariancePercent, and DE EUR->USD ProfitabilityNetContributionAmount rules
        var createStockResp = await client.SendAsync(BuildReq(HttpMethod.Post, "/api/v1/analytics/monitoring/rules", staffFullId, "Staff", fullPerms, facId: npFacId, body: new
        {
            clientId = clientAId, facilityId = npFacId, name = "PG141 Low Stock", metric = "StockAvailable", comparison = "LessThan", threshold = 10, severity = "High", enabled = true
        }));
        if (createStockResp.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"PG-141.1 create stock rule failed: {createStockResp.StatusCode}: {await createStockResp.Content.ReadAsStringAsync()}");
        var stockRuleId = (await createStockResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var createFrResp = await client.SendAsync(BuildReq(HttpMethod.Post, "/api/v1/analytics/monitoring/rules", staffFullId, "Staff", fullPerms, facId: npFacId, body: new
        {
            clientId = clientAId, facilityId = npFacId, name = "PG141 NP Freight Variance", metric = "FreightVariancePercent", comparison = "GreaterThan", threshold = 15, severity = "Critical", enabled = true, thresholdCurrencyCode = "NPR"
        }));
        if (createFrResp.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"PG-141.1 create freight rule failed: {createFrResp.StatusCode}");
        var freightRuleId = (await createFrResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var createDeFxResp = await client.SendAsync(BuildReq(HttpMethod.Post, "/api/v1/analytics/monitoring/rules", superAdminId, "Staff", fullPerms, roles: SystemRoles.SuperAdmin, body: new
        {
            clientId = clientAId, facilityId = deFacId, name = "PG141 DE Loss USD", metric = "ProfitabilityNetContributionAmount", comparison = "LessThan", threshold = -100, severity = "Critical", enabled = true, thresholdCurrencyCode = "USD"
        }));
        if (createDeFxResp.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"PG-141.1 create DE FX rule failed: {createDeFxResp.StatusCode}");
        var deFxRuleId = (await createDeFxResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        // PG-141.2: Concurrent PostgreSQL advisory-locked evaluation on Stock rule -> exact 1 alert, 0 duplicates!
        var eval1 = client.SendAsync(BuildReq(HttpMethod.Post, $"/api/v1/analytics/monitoring/rules/{stockRuleId}/evaluate", staffFullId, "Staff", fullPerms, facId: npFacId));
        var eval2 = client.SendAsync(BuildReq(HttpMethod.Post, $"/api/v1/analytics/monitoring/rules/{stockRuleId}/evaluate", staffFullId, "Staff", fullPerms, facId: npFacId));
        var evalBoth = await Task.WhenAll(eval1, eval2);
        if (evalBoth.Any(r => r.StatusCode != HttpStatusCode.OK))
            throw new InvalidOperationException($"PG-141.2 concurrent evaluation failed: {string.Join(", ", evalBoth.Select(r => r.StatusCode))}");

        // Evaluate NPR freight rule & DE FX rule
        var evalFr = await client.SendAsync(BuildReq(HttpMethod.Post, $"/api/v1/analytics/monitoring/rules/{freightRuleId}/evaluate", staffFullId, "Staff", fullPerms, facId: npFacId));
        var evalDe = await client.SendAsync(BuildReq(HttpMethod.Post, $"/api/v1/analytics/monitoring/rules/{deFxRuleId}/evaluate", superAdminId, "Staff", fullPerms, roles: SystemRoles.SuperAdmin));
        if (evalFr.StatusCode != HttpStatusCode.OK || evalDe.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"PG-141.1 freight/DE evaluation failed: fr={evalFr.StatusCode}, de={evalDe.StatusCode}");

        Guid stockAlertId, freightAlertId;
        using (var scope = app.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ITenantProvider>().BypassTenantFilter = true;
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var stockAlerts = await db.MonitoringAlerts.Where(a => a.RuleId == stockRuleId).ToListAsync();
            if (stockAlerts.Count != 1 || stockAlerts[0].ObservedValue != 3m || stockAlerts[0].RuleVersionSnapshot != 1)
                throw new InvalidOperationException($"PG-141.2 dedup/snapshot mismatch: count={stockAlerts.Count}");
            stockAlertId = stockAlerts[0].Id;

            var frAlert = await db.MonitoringAlerts.SingleAsync(a => a.RuleId == freightRuleId);
            if (frAlert.CurrencyCodeSnapshot != "NPR" || frAlert.ObservedValue != 20m)
                throw new InvalidOperationException($"PG-141.1 NPR freight mismatch: curr={frAlert.CurrencyCodeSnapshot}, val={frAlert.ObservedValue}");
            freightAlertId = frAlert.Id;

            var deAlert = await db.MonitoringAlerts.SingleAsync(a => a.RuleId == deFxRuleId);
            if (deAlert.ObservedValue != -220m || deAlert.CurrencyCodeSnapshot != "USD" || !(deAlert.FxProvenanceSnapshot?.Contains("VerifiedApprovedFX:EUR->USD") ?? false))
                throw new InvalidOperationException($"PG-141.1 DE FX mismatch: val={deAlert.ObservedValue}, fx={deAlert.FxProvenanceSnapshot}");

            var runCount = await db.MonitoringEvaluationRuns.CountAsync(r => r.RuleId == stockRuleId);
            if (runCount != 2)
                throw new InvalidOperationException($"PG-141.2 expected 2 persisted evaluation runs, got {runCount}");
        }

        // PG-141.3: Update stock rule threshold 10 -> 25 increments RuleVersion (v1 -> v2) while historical alert retains v1 & threshold 10!
        var updateResp = await client.SendAsync(BuildReq(HttpMethod.Put, $"/api/v1/analytics/monitoring/rules/{stockRuleId}", staffFullId, "Staff", fullPerms, facId: npFacId, body: new
        {
            clientId = clientAId, facilityId = npFacId, name = "PG141 Low Stock v2", metric = "StockAvailable", comparison = "LessThan", threshold = 25, severity = "Critical", enabled = true
        }));
        if (updateResp.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"PG-141.3 update rule failed: {updateResp.StatusCode}");
        var updJson = await updateResp.Content.ReadFromJsonAsync<JsonElement>();
        if (updJson.GetProperty("ruleVersion").GetInt32() != 2)
            throw new InvalidOperationException("PG-141.3 expected ruleVersion == 2");

        var detailResp = await client.SendAsync(BuildReq(HttpMethod.Get, $"/api/v1/analytics/monitoring/alerts/{stockAlertId}", staffFullId, "Staff", fullPerms, facId: npFacId));
        if (detailResp.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"PG-141.3 alert detail failed: {detailResp.StatusCode}");
        var detailJson = await detailResp.Content.ReadFromJsonAsync<JsonElement>();
        if (detailJson.GetProperty("alert").GetProperty("ruleVersionSnapshot").GetInt32() != 1 ||
            detailJson.GetProperty("alert").GetProperty("thresholdSnapshot").GetDecimal() != 10m ||
            detailJson.GetProperty("currentRuleVersion").GetInt32() != 2)
            throw new InvalidOperationException("PG-141.3 historical alert snapshot was mutated by rule edit!");

        // PG-141.4: Full lifecycle (Acknowledge -> Dismiss -> invalid Resolve 400 -> Reopen -> Resolve -> invalid Resolve 400)
        var ackResp = await client.SendAsync(BuildReq(HttpMethod.Post, $"/api/v1/analytics/monitoring/alerts/{stockAlertId}/acknowledge", staffFullId, "Staff", fullPerms, facId: npFacId, body: new { notes = "Acking" }));
        var disResp = await client.SendAsync(BuildReq(HttpMethod.Post, $"/api/v1/analytics/monitoring/alerts/{stockAlertId}/dismiss", staffFullId, "Staff", fullPerms, facId: npFacId, body: new { reason = "Count window" }));
        var badResResp = await client.SendAsync(BuildReq(HttpMethod.Post, $"/api/v1/analytics/monitoring/alerts/{stockAlertId}/resolve", staffFullId, "Staff", fullPerms, facId: npFacId, body: new { notes = "Invalid on dismissed" }));
        var reopenResp = await client.SendAsync(BuildReq(HttpMethod.Post, $"/api/v1/analytics/monitoring/alerts/{stockAlertId}/reopen", staffFullId, "Staff", fullPerms, facId: npFacId, body: new { reason = "Re-check" }));
        var resResp = await client.SendAsync(BuildReq(HttpMethod.Post, $"/api/v1/analytics/monitoring/alerts/{stockAlertId}/resolve", staffFullId, "Staff", fullPerms, facId: npFacId, body: new { notes = "Replenished" }));
        var dupResResp = await client.SendAsync(BuildReq(HttpMethod.Post, $"/api/v1/analytics/monitoring/alerts/{stockAlertId}/resolve", staffFullId, "Staff", fullPerms, facId: npFacId, body: new { notes = "Duplicate" }));

        if (ackResp.StatusCode != HttpStatusCode.OK || disResp.StatusCode != HttpStatusCode.OK || badResResp.StatusCode != HttpStatusCode.BadRequest ||
            reopenResp.StatusCode != HttpStatusCode.OK || resResp.StatusCode != HttpStatusCode.OK || dupResResp.StatusCode != HttpStatusCode.BadRequest)
            throw new InvalidOperationException($"PG-141.4 lifecycle mismatch: ack={ackResp.StatusCode}, dis={disResp.StatusCode}, badRes={badResResp.StatusCode}, reopen={reopenResp.StatusCode}, res={resResp.StatusCode}, dupRes={dupResResp.StatusCode}");

        // PG-141.5: Driver 403, Read-Only 403, Domain Confidentiality 403/filtering, Live DB Revocation 403
        var drvResp = await client.SendAsync(BuildReq(HttpMethod.Get, $"/api/v1/analytics/monitoring/overview?facilityId={npFacId}", driverUserId, "Driver", Permissions.Analytics.MonitoringView));
        if (drvResp.StatusCode != HttpStatusCode.Forbidden)
            throw new InvalidOperationException($"PG-141.5 Driver expected 403, got {drvResp.StatusCode}");

        var basicMutResp = await client.SendAsync(BuildReq(HttpMethod.Post, $"/api/v1/analytics/monitoring/rules/{stockRuleId}/evaluate", staffBasicViewId, "Staff", Permissions.Analytics.MonitoringView, facId: npFacId));
        if (basicMutResp.StatusCode != HttpStatusCode.Forbidden)
            throw new InvalidOperationException($"PG-141.5 Read-only evaluate expected 403, got {basicMutResp.StatusCode}");

        var basicConfDetailResp = await client.SendAsync(BuildReq(HttpMethod.Get, $"/api/v1/analytics/monitoring/alerts/{freightAlertId}", staffBasicViewId, "Staff", Permissions.Analytics.MonitoringView, facId: npFacId));
        if (basicConfDetailResp.StatusCode != HttpStatusCode.Forbidden)
            throw new InvalidOperationException($"PG-141.5 Confidential freight alert detail expected 403, got {basicConfDetailResp.StatusCode}");

        // Revoke MonitoringView in DB for basicRole -> immediate 403 with same stale JWT claims!
        using (var scope = app.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ITenantProvider>().BypassTenantFilter = true;
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var perms = await db.RolePermissions.Where(rp => rp.RoleId == basicRoleId).ToListAsync();
            db.RolePermissions.RemoveRange(perms);
            await db.SaveChangesAsync();
        }
        var revokedResp = await client.SendAsync(BuildReq(HttpMethod.Get, $"/api/v1/analytics/monitoring/overview?facilityId={npFacId}", staffBasicViewId, "Staff", Permissions.Analytics.MonitoringView, facId: npFacId));
        if (revokedResp.StatusCode != HttpStatusCode.Forbidden)
            throw new InvalidOperationException($"PG-141.5 Live DB permission revocation expected 403, got {revokedResp.StatusCode}");

        // PG-141.6 (P756-F03): Immutable occurrence #1 (v1) preserved + append-only monitoring_alert_transitions when v2 recurs!
        var recurEvalResp = await client.SendAsync(BuildReq(HttpMethod.Post, $"/api/v1/analytics/monitoring/rules/{stockRuleId}/evaluate", staffFullId, "Staff", fullPerms, facId: npFacId));
        if (recurEvalResp.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"PG-141.6 recurrence evaluation failed: {recurEvalResp.StatusCode}");

        using (var scope = app.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ITenantProvider>().BypassTenantFilter = true;
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var occs = await db.MonitoringAlerts.Where(a => a.RuleId == stockRuleId).OrderBy(a => a.OccurrenceNumber).ToListAsync();
            if (occs.Count != 2 || occs[0].RuleVersionSnapshot != 1 || occs[0].ThresholdSnapshot != 10m || occs[0].IsActiveOccurrence ||
                occs[1].RuleVersionSnapshot != 2 || occs[1].ThresholdSnapshot != 25m || !occs[1].IsActiveOccurrence)
                throw new InvalidOperationException($"PG-141.6 immutable occurrence mismatch: count={occs.Count}");

            var transCount = await db.MonitoringAlertTransitions.CountAsync(t => t.AlertId == occs[0].Id);
            if (transCount < 4)
                throw new InvalidOperationException($"PG-141.6 expected >=4 append-only transitions on occurrence #1, got {transCount}");

            // PG-141.7 (P756-F06): Replacing DE profitability partition row with a new DB Id deduplicates via stable business key!
            var oldDePart = await db.DailyClientProfitabilityPartitions.SingleAsync(p => p.FacilityId == deFacId && p.ClientId == clientAId && p.DateUtc == day);
            db.DailyClientProfitabilityPartitions.Remove(oldDePart);
            var rebuiltDePart = DailyClientProfitabilityPartition.Create(clientAId, deFacId, day, "EUR", ProfitabilityAnalyticsService.CanonicalAllocationPolicyId, 2, DateTime.UtcNow);
            rebuiltDePart.HasRevenueEvidence = true;
            rebuiltDePart.HasAuthoritativeCostEvidence = true;
            rebuiltDePart.NetOperatingRevenue = 1000m;
            rebuiltDePart.TotalAuthoritativeCost = 1200m;
            rebuiltDePart.AuthoritativeContribution = -200m;
            rebuiltDePart.PartialContributionMarginPercent = -20m;
            rebuiltDePart.ValuationCompletenessStatus = "PartialContribution";
            db.DailyClientProfitabilityPartitions.Add(rebuiltDePart);
            await db.SaveChangesAsync();
        }

        var evalDeAfterReplace = await client.SendAsync(BuildReq(HttpMethod.Post, $"/api/v1/analytics/monitoring/rules/{deFxRuleId}/evaluate", superAdminId, "Staff", fullPerms, roles: SystemRoles.SuperAdmin));
        if (evalDeAfterReplace.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"PG-141.7 DE re-evaluation failed: {evalDeAfterReplace.StatusCode}");

        using (var scope = app.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ITenantProvider>().BypassTenantFilter = true;
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var activeDeCount = await db.MonitoringAlerts.CountAsync(a => a.RuleId == deFxRuleId && a.IsActiveOccurrence);
            if (activeDeCount != 1)
                throw new InvalidOperationException($"PG-141.7 stable key dedup failed after partition replacement: activeDeCount={activeDeCount}");

            // PG-141.8 (P756-F05): Revoking ClientFacilityAccess blocks evaluation fail-closed (403)!
            var access = await db.ClientFacilityAccesses.SingleAsync(a => a.ClientId == clientAId && a.FacilityId == npFacId);
            access.Status = FacilityAccessStatus.Revoked;
            access.RevokedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }

        var revokedAccessEval = await client.SendAsync(BuildReq(HttpMethod.Post, $"/api/v1/analytics/monitoring/rules/{stockRuleId}/evaluate", staffFullId, "Staff", fullPerms, facId: npFacId));
        if (revokedAccessEval.StatusCode != HttpStatusCode.Forbidden)
            throw new InvalidOperationException($"PG-141.8 revoked ClientFacilityAccess expected 403 on evaluation, got {revokedAccessEval.StatusCode}");

        // ─── PG-141.9: Cross-date NPR freight variance (Day -5 quote vs Day 0 Reconciled actual = +30%) ───
        var clientPg9Id = Guid.NewGuid();
        var crossDateShpId = Guid.NewGuid();
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var now = DateTime.UtcNow;
            db.Clients.Add(new Client { Id = clientPg9Id, CompanyName = "PG141 CrossDate Freight", AccountCode = "PG9F", Status = ClientStatus.Active });
            db.ClientFacilityAccesses.Add(new ClientFacilityAccess
            {
                ClientId = clientPg9Id, FacilityId = npFacId,
                Status = FacilityAccessStatus.Active, EffectiveDate = now.AddDays(-10)
            });
            db.Shipments.Add(new Shipment
            {
                Id = crossDateShpId, ClientId = clientPg9Id, FacilityId = npFacId,
                ShipmentNumber = $"PG141-SHP-{crossDateShpId.ToString("N")[..8]}",
                CarrierCode = "NPL-EXP", Status = ShipmentStatus.Dispatched, Version = 1
            });
            db.CarrierCostRecords.AddRange(
                new CarrierCostRecord
                {
                    Id = Guid.NewGuid(), ClientId = clientPg9Id, FacilityId = npFacId, ShipmentId = crossDateShpId,
                    CarrierCode = "NPL-EXP", Status = CarrierCostStatus.Estimated, TotalCarrierCost = 1000m,
                    Currency = "NPR", CostAssessedAtUtc = now.AddDays(-5),
                    IdempotencyKey = $"pg141-9-quote-{crossDateShpId:N}"
                },
                new CarrierCostRecord
                {
                    Id = Guid.NewGuid(), ClientId = clientPg9Id, FacilityId = npFacId, ShipmentId = crossDateShpId,
                    CarrierCode = "NPL-EXP", Status = CarrierCostStatus.Reconciled, TotalCarrierCost = 1300m,
                    Currency = "NPR", CostAssessedAtUtc = now.AddHours(-1),
                    IdempotencyKey = $"pg141-9-actual-{crossDateShpId:N}"
                }
            );
            await db.SaveChangesAsync();
        }

        var pg9RuleResp = await client.SendAsync(BuildReq(HttpMethod.Post, "/api/v1/analytics/monitoring/rules", staffFullId, "Staff", fullPerms, facId: npFacId, body: new
        {
            clientId = clientPg9Id, facilityId = npFacId, name = "PG141.9 CrossDate NPR Freight",
            metric = "FreightVariancePercent", comparison = "GreaterThan", threshold = 20, severity = "High",
            enabled = true, thresholdCurrencyCode = "NPR", evaluationWindowDays = 3
        }));
        pg9RuleResp.EnsureSuccessStatusCode();
        var pg9RuleId = (await pg9RuleResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var pg9EvalResp = await client.SendAsync(BuildReq(HttpMethod.Post, $"/api/v1/analytics/monitoring/rules/{pg9RuleId}/evaluate", staffFullId, "Staff", fullPerms, facId: npFacId));
        pg9EvalResp.EnsureSuccessStatusCode();
        var pg9Eval = await pg9EvalResp.Content.ReadFromJsonAsync<JsonElement>();
        if (pg9Eval.GetProperty("breaches").GetInt32() != 1 || pg9Eval.GetProperty("created").GetInt32() != 1)
            throw new InvalidOperationException($"PG-141.9 expected 1 cross-date freight breach & alert, got {pg9Eval}");

        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var pg9Alert = await db.MonitoringAlerts.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.RuleId == pg9RuleId);
            if (pg9Alert.ObservedValue != 30m || pg9Alert.EvidenceAvailabilityStatus != "AuthoritativeMatchedFreight")
                throw new InvalidOperationException($"PG-141.9 expected ObservedValue=30 & AuthoritativeMatchedFreight, got {pg9Alert.ObservedValue} / {pg9Alert.EvidenceAvailabilityStatus}");
        }

        // ─── PG-141.10: Stale analytical evidence lifecycle & LastSuccessfulEvaluationAtUtc preservation ───
        var freshSnapId = Guid.NewGuid();
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.DailyInventoryUtilizationSnapshots.Add(new DailyInventoryUtilizationSnapshot
            {
                Id = freshSnapId, ClientId = clientPg9Id, FacilityId = npFacId, DateUtc = DateTime.UtcNow.Date,
                TimeGrain = TimeGrain.Daily, TotalCapacityCubicMeters = 100m, VolumetricCubeFillPercent = 90m
            });
            await db.SaveChangesAsync();
        }

        var pg10RuleResp = await client.SendAsync(BuildReq(HttpMethod.Post, "/api/v1/analytics/monitoring/rules", staffFullId, "Staff", fullPerms, facId: npFacId, body: new
        {
            clientId = clientPg9Id, facilityId = npFacId, name = "PG141.10 Space Stale Guard",
            metric = "SpaceCubeUtilizationPercent", comparison = "GreaterThan", threshold = 80, severity = "High",
            enabled = true, evaluationWindowDays = 30
        }));
        pg10RuleResp.EnsureSuccessStatusCode();
        var pg10RuleId = (await pg10RuleResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var pg10Eval1 = await client.SendAsync(BuildReq(HttpMethod.Post, $"/api/v1/analytics/monitoring/rules/{pg10RuleId}/evaluate", staffFullId, "Staff", fullPerms, facId: npFacId));
        pg10Eval1.EnsureSuccessStatusCode();

        DateTime? savedLastSuccess;
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            savedLastSuccess = (await db.MonitoringRules.IgnoreQueryFilters().AsNoTracking().SingleAsync(r => r.Id == pg10RuleId)).LastSuccessfulEvaluationAtUtc;
            var snap = await db.DailyInventoryUtilizationSnapshots.IgnoreQueryFilters().SingleAsync(s => s.Id == freshSnapId);
            db.DailyInventoryUtilizationSnapshots.Remove(snap);
            db.DailyInventoryUtilizationSnapshots.Add(new DailyInventoryUtilizationSnapshot
            {
                Id = Guid.NewGuid(), ClientId = clientPg9Id, FacilityId = npFacId, DateUtc = DateTime.UtcNow.Date.AddDays(-10),
                TimeGrain = TimeGrain.Daily, TotalCapacityCubicMeters = 100m, VolumetricCubeFillPercent = 50m
            });
            await db.SaveChangesAsync();
        }

        var pg10Eval2 = await client.SendAsync(BuildReq(HttpMethod.Post, $"/api/v1/analytics/monitoring/rules/{pg10RuleId}/evaluate", staffFullId, "Staff", fullPerms, facId: npFacId));
        pg10Eval2.EnsureSuccessStatusCode();
        var pg10Res2 = await pg10Eval2.Content.ReadFromJsonAsync<JsonElement>();
        if (pg10Res2.GetProperty("outcome").GetString() != "StaleEvidenceOnly" || pg10Res2.GetProperty("autoResolved").GetInt32() != 0)
            throw new InvalidOperationException($"PG-141.10 expected StaleEvidenceOnly with 0 autoResolved, got {pg10Res2}");

        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var ruleAfter = await db.MonitoringRules.IgnoreQueryFilters().AsNoTracking().SingleAsync(r => r.Id == pg10RuleId);
            var alertAfter = await db.MonitoringAlerts.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.RuleId == pg10RuleId);
            if (ruleAfter.LastSuccessfulEvaluationAtUtc != savedLastSuccess || alertAfter.Status != MonitoringAlertStatus.Active || alertAfter.ObservedValue != 90m)
                throw new InvalidOperationException($"PG-141.10 stale evidence mutated alert or advanced LastSuccessfulEvaluationAtUtc!");
        }

        // ─── PG-141.11: Future-effective ClientFacilityAccess 403 + deterministic revocation before publication -> 0 alerts ───
        var clientPg11Id = Guid.NewGuid();
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Clients.Add(new Client { Id = clientPg11Id, CompanyName = "PG141 Future & Revoke", AccountCode = "PG11", Status = ClientStatus.Active });
            db.ClientFacilityAccesses.Add(new ClientFacilityAccess
            {
                ClientId = clientPg11Id, FacilityId = npFacId,
                Status = FacilityAccessStatus.Active, EffectiveDate = DateTime.UtcNow.AddDays(5)
            });
            var pg11Suffix = clientPg11Id.ToString("N")[..6];
            var pg11Loc = new Location { Id = Guid.NewGuid(), FacilityId = npFacId, LocationCode = $"L11-{pg11Suffix}", Barcode = $"L11-{pg11Suffix}", LocationType = LocationType.Bin, IsStorable = true, Status = LocationStatus.Active };
            var pg11Item = new Item { Id = Guid.NewGuid(), ClientId = clientPg11Id, Sku = $"SKU11-{pg11Suffix}", Description = "PG141.11 Item", Status = ItemStatus.Active, WeightKg = 1m };
            db.Locations.Add(pg11Loc);
            db.Items.Add(pg11Item);
            db.StockOnHand.Add(new StockOnHand
            {
                Id = Guid.NewGuid(), ClientId = clientPg11Id, FacilityId = npFacId,
                ItemId = pg11Item.Id, LocationId = pg11Loc.Id, QtyAvailable = 1m
            });
            await db.SaveChangesAsync();
        }

        var futureAccessCreate = await client.SendAsync(BuildReq(HttpMethod.Post, "/api/v1/analytics/monitoring/rules", staffFullId, "Staff", fullPerms, facId: npFacId, body: new
        {
            clientId = clientPg11Id, facilityId = npFacId, name = "PG141.11 Future Access Rule",
            metric = "StockAvailable", comparison = "LessThan", threshold = 10, severity = "High", enabled = true
        }));
        if (futureAccessCreate.StatusCode != HttpStatusCode.Forbidden)
            throw new InvalidOperationException($"PG-141.11 future-effective ClientFacilityAccess expected 403, got {futureAccessCreate.StatusCode}");

        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var acc = await db.ClientFacilityAccesses.IgnoreQueryFilters().SingleAsync(a => a.ClientId == clientPg11Id && a.FacilityId == npFacId);
            acc.EffectiveDate = DateTime.UtcNow.AddDays(-1);
            await db.SaveChangesAsync();
        }

        var pg11RuleResp = await client.SendAsync(BuildReq(HttpMethod.Post, "/api/v1/analytics/monitoring/rules", staffFullId, "Staff", fullPerms, facId: npFacId, body: new
        {
            clientId = clientPg11Id, facilityId = npFacId, name = "PG141.11 Revoke Before Publish",
            metric = "StockAvailable", comparison = "LessThan", threshold = 10, severity = "High", enabled = true
        }));
        pg11RuleResp.EnsureSuccessStatusCode();
        var pg11RuleId = (await pg11RuleResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        using (var scope = app.Services.CreateScope())
        {
            var monSvc = (MonitoringService)scope.ServiceProvider.GetRequiredService<IMonitoringService>();
            monSvc.BeforePublishHook = async ruleId =>
            {
                if (ruleId != pg11RuleId) return;
                using var revokeScope = app.Services.CreateScope();
                var revokeDb = revokeScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var acc = await revokeDb.ClientFacilityAccesses.IgnoreQueryFilters().SingleAsync(a => a.ClientId == clientPg11Id && a.FacilityId == npFacId);
                acc.Status = FacilityAccessStatus.Revoked;
                acc.RevokedAtUtc = DateTime.UtcNow;
                await revokeDb.SaveChangesAsync();
            };
            await monSvc.EvaluateScheduledAsync(CancellationToken.None);
            monSvc.BeforePublishHook = null;

            var verifyDb = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var pubAlerts = await verifyDb.MonitoringAlerts.IgnoreQueryFilters().AsNoTracking().CountAsync(a => a.RuleId == pg11RuleId);
            var pubTransitions = await verifyDb.MonitoringAlertTransitions.IgnoreQueryFilters().AsNoTracking().CountAsync(t => t.RuleId == pg11RuleId);
            var pg11Run = await verifyDb.MonitoringEvaluationRuns.IgnoreQueryFilters().AsNoTracking().Where(r => r.RuleId == pg11RuleId).OrderByDescending(r => r.StartedAtUtc).FirstOrDefaultAsync();
            if (pubAlerts != 0 || pubTransitions != 0 || pg11Run?.Outcome != "Failed")
                throw new InvalidOperationException($"PG-141.11 expected 0 alerts, 0 transitions, Failed run; got alerts={pubAlerts}, transitions={pubTransitions}, outcome={pg11Run?.Outcome}");
        }

        // ─── PG-141.12: True 2-connection PostgreSQL 16 concurrent revocation vs publication fence ───
        var clientPg12Id = Guid.NewGuid();
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Clients.Add(new Client { Id = clientPg12Id, CompanyName = "PG141 Concurrent Fence", AccountCode = "PG12", Status = ClientStatus.Active });
            db.ClientFacilityAccesses.Add(new ClientFacilityAccess
            {
                ClientId = clientPg12Id, FacilityId = npFacId,
                Status = FacilityAccessStatus.Active, EffectiveDate = DateTime.UtcNow.AddDays(-1)
            });
            var pg12Suffix = clientPg12Id.ToString("N")[..6];
            var pg12Loc = new Location { Id = Guid.NewGuid(), FacilityId = npFacId, LocationCode = $"L12-{pg12Suffix}", Barcode = $"L12-{pg12Suffix}", LocationType = LocationType.Bin, IsStorable = true, Status = LocationStatus.Active };
            var pg12Item = new Item { Id = Guid.NewGuid(), ClientId = clientPg12Id, Sku = $"SKU12-{pg12Suffix}", Description = "PG141.12 Item", Status = ItemStatus.Active, WeightKg = 1m };
            db.Locations.Add(pg12Loc);
            db.Items.Add(pg12Item);
            db.StockOnHand.Add(new StockOnHand
            {
                Id = Guid.NewGuid(), ClientId = clientPg12Id, FacilityId = npFacId,
                ItemId = pg12Item.Id, LocationId = pg12Loc.Id, QtyAvailable = 1m
            });
            await db.SaveChangesAsync();
        }

        var pg12RuleResp = await client.SendAsync(BuildReq(HttpMethod.Post, "/api/v1/analytics/monitoring/rules", staffFullId, "Staff", fullPerms, facId: npFacId, body: new
        {
            clientId = clientPg12Id, facilityId = npFacId, name = "PG141.12 Concurrent Publication Fence",
            metric = "StockAvailable", comparison = "LessThan", threshold = 10, severity = "High", enabled = true
        }));
        pg12RuleResp.EnsureSuccessStatusCode();
        var pg12RuleId = (await pg12RuleResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var tx1Revoking = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tx2ReachedFence = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowTx1Commit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var tx1Task = Task.Run(async () =>
        {
            using var s1 = app.Services.CreateScope();
            var db1 = s1.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db1.ExecuteWithClientFacilityAccessLockAsync(clientPg12Id, npFacId, async () =>
            {
                var acc = await db1.ClientFacilityAccesses.IgnoreQueryFilters()
                    .SingleAsync(a => a.ClientId == clientPg12Id && a.FacilityId == npFacId);
                acc.Status = FacilityAccessStatus.Revoked;
                acc.RevokedAtUtc = DateTime.UtcNow;
                await db1.SaveChangesAsync();
                tx1Revoking.TrySetResult();
                await allowTx1Commit.Task;
                return true;
            });
        });

        await tx1Revoking.Task;

        var tx2Task = Task.Run(async () =>
        {
            using var s2 = app.Services.CreateScope();
            var mon2 = (MonitoringService)s2.ServiceProvider.GetRequiredService<IMonitoringService>();
            mon2.BeforePublishHook = id =>
            {
                if (id == pg12RuleId) tx2ReachedFence.TrySetResult();
                return Task.CompletedTask;
            };
            await mon2.EvaluateScheduledAsync(CancellationToken.None);
        });

        await tx2ReachedFence.Task;
        await Task.Delay(150);
        if (tx2Task.IsCompleted)
            throw new InvalidOperationException("PG-141.12 expected Tx2 to block at PostgreSQL publication fence while Tx1 holds uncommitted revocation!");

        allowTx1Commit.TrySetResult();
        await Task.WhenAll(tx1Task, tx2Task);

        using (var scope = app.Services.CreateScope())
        {
            var verifyDb = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var pg12Alerts = await verifyDb.MonitoringAlerts.IgnoreQueryFilters().AsNoTracking().CountAsync(a => a.RuleId == pg12RuleId);
            var pg12Transitions = await verifyDb.MonitoringAlertTransitions.IgnoreQueryFilters().AsNoTracking().CountAsync(t => t.RuleId == pg12RuleId);
            var pg12Run = await verifyDb.MonitoringEvaluationRuns.IgnoreQueryFilters().AsNoTracking()
                .Where(r => r.RuleId == pg12RuleId).OrderByDescending(r => r.StartedAtUtc).FirstOrDefaultAsync();
            if (pg12Alerts != 0 || pg12Transitions != 0 || pg12Run?.Outcome != "Failed")
                throw new InvalidOperationException($"PG-141.12 expected 0 alerts, 0 transitions, Failed run after concurrent revocation; got alerts={pg12Alerts}, transitions={pg12Transitions}, outcome={pg12Run?.Outcome}");
        }

        // ─── PG-141.13: Cross-granularity cohort completeness, mixed fresh/stale composite, and legacy 8-char key compat ───
        var clientPg13Id = Guid.NewGuid();
        var pg13OrdId = Guid.NewGuid();
        var pg13ShpId = Guid.NewGuid();
        var pg13HuAId = Guid.NewGuid();
        var pg13HuBId = Guid.NewGuid();
        var pg13PkgAId = Guid.NewGuid();
        var pg13PkgBId = Guid.NewGuid();
        var pg13StaleShpId = Guid.NewGuid();
        var pg13StaleHuA = Guid.NewGuid();
        var pg13StaleHuB = Guid.NewGuid();
        var pg13StalePkgA = Guid.NewGuid();
        var pg13StalePkgB = Guid.NewGuid();
        var pg13LegShpId = Guid.NewGuid();
        var pg13LegHuId = Guid.NewGuid();
        var pg13LegPkgId = Guid.NewGuid();

        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var now = DateTime.UtcNow;
            var sfx = clientPg13Id.ToString("N")[..6];

            db.Clients.Add(new Client { Id = clientPg13Id, CompanyName = "PG141.13 Cohort Compat", AccountCode = $"P13-{sfx}", Status = ClientStatus.Active });
            db.ClientFacilityAccesses.Add(new ClientFacilityAccess
            {
                ClientId = clientPg13Id, FacilityId = npFacId,
                Status = FacilityAccessStatus.Active, EffectiveDate = now.AddDays(-20)
            });

            db.HandlingUnits.AddRange(
                new HandlingUnit { Id = pg13HuAId, ClientId = clientPg13Id, FacilityId = npFacId, LpnCode = $"HU13A-{sfx}", UnitType = HandlingUnitType.ShippingCarton, Status = HandlingUnitStatus.InUse },
                new HandlingUnit { Id = pg13HuBId, ClientId = clientPg13Id, FacilityId = npFacId, LpnCode = $"HU13B-{sfx}", UnitType = HandlingUnitType.ShippingCarton, Status = HandlingUnitStatus.InUse },
                new HandlingUnit { Id = pg13StaleHuA, ClientId = clientPg13Id, FacilityId = npFacId, LpnCode = $"HU13SA-{sfx}", UnitType = HandlingUnitType.ShippingCarton, Status = HandlingUnitStatus.InUse },
                new HandlingUnit { Id = pg13StaleHuB, ClientId = clientPg13Id, FacilityId = npFacId, LpnCode = $"HU13SB-{sfx}", UnitType = HandlingUnitType.ShippingCarton, Status = HandlingUnitStatus.InUse },
                new HandlingUnit { Id = pg13LegHuId, ClientId = clientPg13Id, FacilityId = npFacId, LpnCode = $"HU13L-{sfx}", UnitType = HandlingUnitType.ShippingCarton, Status = HandlingUnitStatus.InUse }
            );

            db.OutboundOrders.Add(new OutboundOrder
            {
                Id = pg13OrdId, ClientId = clientPg13Id, FacilityId = npFacId,
                OrderNumber = $"ORD13-{sfx}", CustomerName = "PG13 Buyer", Status = OutboundOrderStatus.InProgress,
                ShippingAddress = new ShippingAddress
                {
                    OutboundOrderId = pg13OrdId, RecipientName = "Buyer", AddressLine1 = "Ring Rd",
                    City = "Kathmandu", StateOrProvince = "Bagmati", PostalCode = "44600", CountryCode = "NPL"
                }
            });

            db.Shipments.AddRange(
                new Shipment { Id = pg13ShpId, ClientId = clientPg13Id, FacilityId = npFacId, ShipmentNumber = $"SHP13-{sfx}", CarrierCode = "NPL-EXP", Status = ShipmentStatus.Dispatched, Version = 1 },
                new Shipment { Id = pg13StaleShpId, ClientId = clientPg13Id, FacilityId = npFacId, ShipmentNumber = $"SHP13S-{sfx}", CarrierCode = "NPL-EXP", Status = ShipmentStatus.Dispatched, Version = 1 },
                new Shipment { Id = pg13LegShpId, ClientId = clientPg13Id, FacilityId = npFacId, ShipmentNumber = $"SHP13L-{sfx}", CarrierCode = "NPL-EXP", Status = ShipmentStatus.Dispatched, Version = 1 }
            );

            db.Packages.AddRange(
                new Package { Id = pg13PkgAId, ClientId = clientPg13Id, FacilityId = npFacId, OutboundOrderId = pg13OrdId, ShipmentId = pg13ShpId, HandlingUnitId = pg13HuAId, PackageNumber = $"P13A-{sfx}", GrossWeightKg = 1m },
                new Package { Id = pg13PkgBId, ClientId = clientPg13Id, FacilityId = npFacId, OutboundOrderId = pg13OrdId, ShipmentId = pg13ShpId, HandlingUnitId = pg13HuBId, PackageNumber = $"P13B-{sfx}", GrossWeightKg = 1m },
                new Package { Id = pg13StalePkgA, ClientId = clientPg13Id, FacilityId = npFacId, OutboundOrderId = pg13OrdId, ShipmentId = pg13StaleShpId, HandlingUnitId = pg13StaleHuA, PackageNumber = $"P13SA-{sfx}", GrossWeightKg = 1m },
                new Package { Id = pg13StalePkgB, ClientId = clientPg13Id, FacilityId = npFacId, OutboundOrderId = pg13OrdId, ShipmentId = pg13StaleShpId, HandlingUnitId = pg13StaleHuB, PackageNumber = $"P13SB-{sfx}", GrossWeightKg = 1m },
                new Package { Id = pg13LegPkgId, ClientId = clientPg13Id, FacilityId = npFacId, OutboundOrderId = pg13OrdId, ShipmentId = pg13LegShpId, HandlingUnitId = pg13LegHuId, PackageNumber = $"P13L-{sfx}", GrossWeightKg = 1m }
            );

            // Step 1: pg13ShpId has quote 1000 + only pg13PkgA actual 600 (pg13PkgB missing!), PLUS pg13StaleShpId has stale pkgA (Day -10) + fresh pkgB (Day 0),
            // PLUS pg13LegShpId/pg13LegPkgId has continuing breach (1000 -> 1400 = +40%) matching a seeded legacy 8-char alert!
            db.CarrierCostRecords.AddRange(
                new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = clientPg13Id, FacilityId = npFacId, ShipmentId = pg13ShpId, PackageId = null, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.Estimated, TotalCarrierCost = 1000m, Currency = "NPR", CostAssessedAtUtc = now.AddDays(-2), IdempotencyKey = $"p13-q-{pg13ShpId:N}" },
                new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = clientPg13Id, FacilityId = npFacId, ShipmentId = pg13ShpId, PackageId = pg13PkgAId, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.ActualConfirmed, TotalCarrierCost = 600m, Currency = "NPR", CostAssessedAtUtc = now.AddHours(-2), IdempotencyKey = $"p13-a1-{pg13PkgAId:N}" },
                new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = clientPg13Id, FacilityId = npFacId, ShipmentId = pg13StaleShpId, PackageId = null, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.Estimated, TotalCarrierCost = 1000m, Currency = "NPR", CostAssessedAtUtc = now.AddDays(-12), IdempotencyKey = $"p13-sq-{pg13StaleShpId:N}" },
                new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = clientPg13Id, FacilityId = npFacId, ShipmentId = pg13StaleShpId, PackageId = pg13StalePkgA, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.Reconciled, TotalCarrierCost = 600m, Currency = "NPR", CostAssessedAtUtc = now.AddDays(-10), IdempotencyKey = $"p13-sa1-{pg13StalePkgA:N}" },
                new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = clientPg13Id, FacilityId = npFacId, ShipmentId = pg13StaleShpId, PackageId = pg13StalePkgB, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.Reconciled, TotalCarrierCost = 720m, Currency = "NPR", CostAssessedAtUtc = now.AddHours(-1), IdempotencyKey = $"p13-sa2-{pg13StalePkgB:N}" },
                new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = clientPg13Id, FacilityId = npFacId, ShipmentId = pg13LegShpId, PackageId = pg13LegPkgId, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.Estimated, TotalCarrierCost = 1000m, Currency = "NPR", CostAssessedAtUtc = now.AddDays(-2), IdempotencyKey = $"p13-lq-{pg13LegPkgId:N}" },
                new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = clientPg13Id, FacilityId = npFacId, ShipmentId = pg13LegShpId, PackageId = pg13LegPkgId, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.ActualConfirmed, TotalCarrierCost = 1400m, Currency = "NPR", CostAssessedAtUtc = now.AddHours(-1), IdempotencyKey = $"p13-la-{pg13LegPkgId:N}" }
            );
            await db.SaveChangesAsync();
        }

        var pg13RuleResp = await client.SendAsync(BuildReq(HttpMethod.Post, "/api/v1/analytics/monitoring/rules", staffFullId, "Staff", fullPerms, facId: npFacId, body: new
        {
            clientId = clientPg13Id, facilityId = npFacId, name = "PG141.13 Cohort Completeness & Compat",
            metric = "FreightVariancePercent", comparison = "GreaterThan", threshold = 20, severity = "High",
            enabled = true, thresholdCurrencyCode = "NPR", evaluationWindowDays = 30
        }));
        pg13RuleResp.EnsureSuccessStatusCode();
        var pg13RuleId = (await pg13RuleResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        var legacyKey8 = $"freight:{pg13LegShpId:N}:{pg13LegPkgId.ToString("N")[..8]}:NPR";
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.MonitoringAlerts.Add(new MonitoringAlert
            {
                RuleId = pg13RuleId, ClientId = clientPg13Id, FacilityId = npFacId,
                EvidenceKey = legacyKey8,
                Status = MonitoringAlertStatus.Active, IsActiveOccurrence = true, OccurrenceNumber = 1, OccurrenceCount = 1,
                ObservedValue = 40m, ThresholdSnapshot = 20m, RuleVersionSnapshot = 1,
                FirstObservedAtUtc = DateTime.UtcNow.AddHours(-4), LastObservedAtUtc = DateTime.UtcNow.AddHours(-4),
                MetricSnapshot = "FreightVariancePercent", CategorySnapshot = "Transportation", ComparisonSnapshot = "GreaterThan", ThresholdUnitSnapshot = "Percent",
                Explanation = "PG13 Legacy 8-char alert"
            });
            await db.SaveChangesAsync();
        }

        var pg13Eval1 = await client.SendAsync(BuildReq(HttpMethod.Post, $"/api/v1/analytics/monitoring/rules/{pg13RuleId}/evaluate", staffFullId, "Staff", fullPerms, facId: npFacId));
        pg13Eval1.EnsureSuccessStatusCode();
        var pg13Res1 = await pg13Eval1.Content.ReadFromJsonAsync<JsonElement>();
        // Only pg13LegShpId (1 obs) should evaluate as fresh & deduplicate onto legacyKey8 (0 created, 1 updated)!
        // pg13ShpId (missing pkgB) + pg13StaleShpId (mixed Day -10 & Day 0) => InsufficientEvidence = 2!
        if (pg13Res1.GetProperty("observations").GetInt32() != 1 ||
            pg13Res1.GetProperty("created").GetInt32() != 0 ||
            pg13Res1.GetProperty("updated").GetInt32() != 1 ||
            pg13Res1.GetProperty("insufficientEvidence").GetInt32() != 2 ||
            pg13Res1.GetProperty("outcome").GetString() != "PartiallyEvaluatedAlertsActive")
        {
            throw new InvalidOperationException($"PG-141.13 step 1 unexpected result: {pg13Res1}");
        }

        // Step 2: Complete pg13ShpId by adding pg13PkgBId actual NPR 720 (NPR 1,320 vs NPR 1,000 => exactly +32%)
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.CarrierCostRecords.Add(new CarrierCostRecord
            {
                Id = Guid.NewGuid(), ClientId = clientPg13Id, FacilityId = npFacId, ShipmentId = pg13ShpId, PackageId = pg13PkgBId,
                CarrierCode = "NPL-EXP", Status = CarrierCostStatus.ActualConfirmed, TotalCarrierCost = 720m, Currency = "NPR",
                CostAssessedAtUtc = DateTime.UtcNow.AddMinutes(-15), IdempotencyKey = $"p13-a2-{pg13PkgBId:N}"
            });
            await db.SaveChangesAsync();
        }

        var pg13Eval2 = await client.SendAsync(BuildReq(HttpMethod.Post, $"/api/v1/analytics/monitoring/rules/{pg13RuleId}/evaluate", staffFullId, "Staff", fullPerms, facId: npFacId));
        pg13Eval2.EnsureSuccessStatusCode();
        var pg13Res2 = await pg13Eval2.Content.ReadFromJsonAsync<JsonElement>();
        if (pg13Res2.GetProperty("observations").GetInt32() != 2 ||
            pg13Res2.GetProperty("created").GetInt32() != 1 ||
            pg13Res2.GetProperty("insufficientEvidence").GetInt32() != 1)
        {
            throw new InvalidOperationException($"PG-141.13 step 2 expected complete cohort creation (+32%) + 1 stale insufficient, got {pg13Res2}");
        }

        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var pg13Alerts = await db.MonitoringAlerts.IgnoreQueryFilters().AsNoTracking()
                .Where(a => a.RuleId == pg13RuleId).ToListAsync();
            var completeAlert = pg13Alerts.Single(a => a.EvidenceKey == $"freight:{pg13ShpId:N}:shp:NPR");
            var legAlertRow = pg13Alerts.Single(a => a.EvidenceKey == legacyKey8);
            if (completeAlert.ObservedValue != 32m || completeAlert.EvidenceAvailabilityStatus != "AuthoritativeMatchedFreight" ||
                pg13Alerts.Any(a => a.EvidenceKey == $"freight:{pg13StaleShpId:N}:shp:NPR") ||
                pg13Alerts.Count != 2 || legAlertRow.OccurrenceCount != 3)
            {
                throw new InvalidOperationException($"PG-141.13 alert invariant failed: count={pg13Alerts.Count}, complete={completeAlert.ObservedValue}/{completeAlert.EvidenceAvailabilityStatus}, legOcc={legAlertRow.OccurrenceCount}");
            }
        }

        // Step 3 (Ambiguous legacy 8-char prefix): seed an isolated client + shipment where pg13AmbPkg1 (+40%) and pg13AmbPkg2 (+5%)
        // collide on 'feedbeef': pg13AmbPkg2 (+5%) MUST NEVER auto-resolve the ambiguous 'feedbeef' legacy alert on PostgreSQL 16!
        var pg13AmbClientId = Guid.NewGuid();
        var pg13AmbOrdId = Guid.NewGuid();
        var pg13AmbShpId = Guid.NewGuid();
        var pg13AmbHu1 = Guid.NewGuid();
        var pg13AmbHu2 = Guid.NewGuid();
        var pg13AmbPkg1 = Guid.Parse("feedbeef-0000-0000-0000-000000000001");
        var pg13AmbPkg2 = Guid.Parse("feedbeef-0000-0000-0000-000000000002");
        var ambLegacyKey = $"freight:{pg13AmbShpId:N}:feedbeef:NPR";
        Guid ambRuleId;
        Guid ambAlertId;
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var now = DateTime.UtcNow;
            var sfx = pg13AmbShpId.ToString("N")[..6];
            db.Clients.Add(new Client { Id = pg13AmbClientId, CompanyName = "PG141.13 Ambiguous Prefix", AccountCode = $"P13A-{sfx}", Status = ClientStatus.Active });
            db.ClientFacilityAccesses.Add(new ClientFacilityAccess
            {
                ClientId = pg13AmbClientId, FacilityId = npFacId,
                Status = FacilityAccessStatus.Active, EffectiveDate = now.AddDays(-20)
            });
            db.HandlingUnits.AddRange(
                new HandlingUnit { Id = pg13AmbHu1, ClientId = pg13AmbClientId, FacilityId = npFacId, LpnCode = $"HU13C1-{sfx}", UnitType = HandlingUnitType.ShippingCarton, Status = HandlingUnitStatus.InUse },
                new HandlingUnit { Id = pg13AmbHu2, ClientId = pg13AmbClientId, FacilityId = npFacId, LpnCode = $"HU13C2-{sfx}", UnitType = HandlingUnitType.ShippingCarton, Status = HandlingUnitStatus.InUse }
            );
            db.OutboundOrders.Add(new OutboundOrder
            {
                Id = pg13AmbOrdId, ClientId = pg13AmbClientId, FacilityId = npFacId,
                OrderNumber = $"ORD13A-{sfx}", CustomerName = "PG13 Amb Buyer", Status = OutboundOrderStatus.InProgress,
                ShippingAddress = new ShippingAddress
                {
                    OutboundOrderId = pg13AmbOrdId, RecipientName = "Buyer", AddressLine1 = "Ring Rd",
                    City = "Kathmandu", StateOrProvince = "Bagmati", PostalCode = "44600", CountryCode = "NPL"
                }
            });
            db.Shipments.Add(new Shipment { Id = pg13AmbShpId, ClientId = pg13AmbClientId, FacilityId = npFacId, ShipmentNumber = $"SHP13AMB-{sfx}", CarrierCode = "NPL-EXP", Status = ShipmentStatus.Dispatched, Version = 1 });
            db.Packages.AddRange(
                new Package { Id = pg13AmbPkg1, ClientId = pg13AmbClientId, FacilityId = npFacId, OutboundOrderId = pg13AmbOrdId, ShipmentId = pg13AmbShpId, HandlingUnitId = pg13AmbHu1, PackageNumber = $"P13C1-{sfx}", GrossWeightKg = 1m },
                new Package { Id = pg13AmbPkg2, ClientId = pg13AmbClientId, FacilityId = npFacId, OutboundOrderId = pg13AmbOrdId, ShipmentId = pg13AmbShpId, HandlingUnitId = pg13AmbHu2, PackageNumber = $"P13C2-{sfx}", GrossWeightKg = 1m }
            );
            db.CarrierCostRecords.AddRange(
                new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = pg13AmbClientId, FacilityId = npFacId, ShipmentId = pg13AmbShpId, PackageId = pg13AmbPkg2, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.Estimated, TotalCarrierCost = 1000m, Currency = "NPR", CostAssessedAtUtc = now.AddDays(-2), IdempotencyKey = $"p13-amb-q2-{sfx}" },
                new CarrierCostRecord { Id = Guid.NewGuid(), ClientId = pg13AmbClientId, FacilityId = npFacId, ShipmentId = pg13AmbShpId, PackageId = pg13AmbPkg2, CarrierCode = "NPL-EXP", Status = CarrierCostStatus.ActualConfirmed, TotalCarrierCost = 1050m, Currency = "NPR", CostAssessedAtUtc = now.AddHours(-1), IdempotencyKey = $"p13-amb-a2-{sfx}" }
            );
            await db.SaveChangesAsync();
        }

        var ambRuleResp = await client.SendAsync(BuildReq(HttpMethod.Post, "/api/v1/analytics/monitoring/rules", staffFullId, "Staff", fullPerms, facId: npFacId, body: new
        {
            clientId = pg13AmbClientId, facilityId = npFacId, name = "PG141.13 Ambiguous Prefix Guard",
            metric = "FreightVariancePercent", comparison = "GreaterThan", threshold = 20, severity = "High",
            enabled = true, thresholdCurrencyCode = "NPR", evaluationWindowDays = 5
        }));
        ambRuleResp.EnsureSuccessStatusCode();
        ambRuleId = (await ambRuleResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();

        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var ambAlert = new MonitoringAlert
            {
                RuleId = ambRuleId, ClientId = pg13AmbClientId, FacilityId = npFacId,
                EvidenceKey = ambLegacyKey,
                Status = MonitoringAlertStatus.Active, IsActiveOccurrence = true, OccurrenceNumber = 1, OccurrenceCount = 1,
                ObservedValue = 40m, ThresholdSnapshot = 20m, RuleVersionSnapshot = 1,
                FirstObservedAtUtc = DateTime.UtcNow.AddHours(-5), LastObservedAtUtc = DateTime.UtcNow.AddHours(-5),
                MetricSnapshot = "FreightVariancePercent", CategorySnapshot = "Transportation", ComparisonSnapshot = "GreaterThan", ThresholdUnitSnapshot = "Percent",
                Explanation = "Ambiguous historical 8-char alert"
            };
            db.MonitoringAlerts.Add(ambAlert);
            await db.SaveChangesAsync();
            ambAlertId = ambAlert.Id;
        }

        var ambEval = await client.SendAsync(BuildReq(HttpMethod.Post, $"/api/v1/analytics/monitoring/rules/{ambRuleId}/evaluate", staffFullId, "Staff", fullPerms, facId: npFacId));
        ambEval.EnsureSuccessStatusCode();
        var ambRes = await ambEval.Content.ReadFromJsonAsync<JsonElement>();
        if (ambRes.GetProperty("observations").GetInt32() != 1 ||
            ambRes.GetProperty("autoResolved").GetInt32() != 0 ||
            ambRes.GetProperty("insufficientEvidence").GetInt32() != 1 ||
            ambRes.GetProperty("outcome").GetString() != "PartiallyEvaluatedNoAlerts")
            throw new InvalidOperationException($"PG-141.13 step 3 ambiguous legacy key must NOT auto-resolve; got {ambRes}");

        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var preserved = await db.MonitoringAlerts.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.Id == ambAlertId);
            if (preserved.Status != MonitoringAlertStatus.Active || preserved.OccurrenceCount != 1 || preserved.ObservedValue != 40m)
                throw new InvalidOperationException($"PG-141.13 step 3 expected preserved ambiguous alert Active/occ=1/val=40, got {preserved.Status}/occ={preserved.OccurrenceCount}/val={preserved.ObservedValue}");
        }

        Console.WriteLine("PASS PG-141: Phase 7.5.6 (P756-F01..F07 + R01 + F02-R02) Monitoring & Alerts verified on PostgreSQL 16 (PG-141.1..PG-141.13).");
    }
}
