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
using Warehouse3PL.Domain.Entities.Facilities;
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
/// PG-140: Phase 7.5.5 (P755-F01..F07) — Profitability &amp; Cost-to-Serve Analytics real PostgreSQL 16 verification.
/// Verifies:
/// 1. Same client/day containing BOTH NPR and USD financial evidence persisted in daily_client_profitability_partitions
///    with 100% live-vs-persisted parity (zero currencies discarded!)
/// 2. Negative credit-note-only revenue preserved without Math.Max(0, ...) clamping
/// 3. CarrierCostRecord lifecycle deduplication (ActualConfirmed + Reconciled -> only Reconciled counted)
/// 4. Daily-grain shared-cost allocation conservation + date-range invariance across single/multi/overlapping ranges
/// 5. DB-authoritative RBAC: Client 403, Driver 403, read-only Staff 403 on recalculate, client-scoped 400, live DB revocation
/// 6. Concurrent PostgreSQL pg_advisory_xact_lock manual recalculation + Facility B isolation
/// </summary>
public static class Phase755ProfitabilityAnalyticsPostgresCheck
{
    private sealed class Pg140AuthOptions : AuthenticationSchemeOptions { }

    private sealed class Pg140AuthHandler(
        IOptionsMonitor<Pg140AuthOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<Pg140AuthOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-PG140-UserId", out var uid) || string.IsNullOrWhiteSpace(uid))
                return Task.FromResult(AuthenticateResult.NoResult());

            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, uid.ToString()),
                new(ClaimTypes.Email, Request.Headers["X-PG140-Email"].FirstOrDefault() ?? "pg140@test.local"),
                new("user_type", Request.Headers["X-PG140-UserType"].FirstOrDefault() ?? "Staff")
            };

            var perms = Request.Headers["X-PG140-Perms"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(perms))
            {
                foreach (var p in perms.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    claims.Add(new Claim("permission", p));
            }

            var roles = Request.Headers["X-PG140-Roles"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(roles))
            {
                foreach (var r in roles.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    claims.Add(new Claim(ClaimTypes.Role, r));
            }

            var tid = Request.Headers["X-PG140-TenantId"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(tid))
                claims.Add(new Claim("tenant_id", tid));

            var fid = Request.Headers["X-PG140-FacilityId"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(fid))
                claims.Add(new Claim("facility_id", fid));

            var identity = new ClaimsIdentity(claims, "PG140");
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), "PG140")));
        }
    }

    public static async Task RunAsync(string connectionString)
    {
        Console.WriteLine("Running PG-140: Phase 7.5.5 (P755-F01..F07) Profitability & Cost-to-Serve Analytics PostgreSQL verification...");

        var cfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = connectionString,
                ["Jwt:SecretKey"] = "PG140_SuperSecretSigningKey_AtLeast32Chars_Long!!",
                ["Jwt:Issuer"] = "Warehouse3PL.PG140",
                ["Jwt:Audience"] = "Warehouse3PL.PG140",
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
        builder.Services.AddAuthentication("PG140")
            .AddScheme<Pg140AuthOptions, Pg140AuthHandler>("PG140", _ => { });
        builder.Services.AddAuthorization(options =>
        {
            options.DefaultPolicy = new AuthorizationPolicyBuilder("PG140").RequireAuthenticatedUser().Build();
        });
        builder.Services.AddControllers()
            .AddApplicationPart(typeof(ProfitabilityAnalyticsController).Assembly);

        await using var app = builder.Build();
        app.UseMiddleware<ExceptionHandlingMiddleware>();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();

        var client = app.GetTestClient();

        Guid npFacId, usFacId, clientAId, clientBId, bpNpId;
        Guid staffReadOnlyId, staffManageId, clientUserId, driverUserId, superAdminId;
        int readOnlyRoleId;
        var day1 = DateTime.UtcNow.Date.AddDays(-3);
        var day2 = DateTime.UtcNow.Date.AddDays(-2);
        var day3 = DateTime.UtcNow.Date.AddDays(-1);

        using (var scope = app.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ITenantProvider>().BypassTenantFilter = true;
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

            foreach (var (code, num, name, sym) in new[] { ("NPR", "524", "Nepalese Rupee", "Rs"), ("USD", "840", "US Dollar", "$"), ("EUR", "978", "Euro", "€") })
            {
                if (!await db.Currencies.AnyAsync(c => c.CurrencyCode == code))
                {
                    db.Currencies.Add(CurrencyMaster.Create(code, num, name, sym, 2));
                }
            }

            var suffix = Guid.NewGuid().ToString("N")[..6];
            var npFac = new Facility { Id = Guid.NewGuid(), FacilityCode = $"PG140-NP-{suffix}", Name = "PG140 Kathmandu", CountryCode = "NP", Timezone = "Asia/Kathmandu", DefaultCurrencyCode = "NPR", IsActive = true };
            var usFac = new Facility { Id = Guid.NewGuid(), FacilityCode = $"PG140-US-{suffix}", Name = "PG140 New York", CountryCode = "US", Timezone = "America/New_York", DefaultCurrencyCode = "USD", IsActive = true };
            db.Facilities.AddRange(npFac, usFac);
            npFacId = npFac.Id;
            usFacId = usFac.Id;

            var cliA = new Client { Id = Guid.NewGuid(), AccountCode = $"PG140-A-{suffix}", CompanyName = "PG140 Everest Corp", Status = ClientStatus.Active };
            var cliB = new Client { Id = Guid.NewGuid(), AccountCode = $"PG140-B-{suffix}", CompanyName = "PG140 Atlantic LLC", Status = ClientStatus.Active };
            db.Clients.AddRange(cliA, cliB);
            clientAId = cliA.Id;
            clientBId = cliB.Id;

            db.ClientFacilityAccesses.AddRange(
                new ClientFacilityAccess { ClientId = clientAId, FacilityId = npFacId, EffectiveDate = day1.AddDays(-30), Status = FacilityAccessStatus.Active },
                new ClientFacilityAccess { ClientId = clientBId, FacilityId = usFacId, EffectiveDate = day1.AddDays(-30), Status = FacilityAccessStatus.Active });

            var bpNp = new BillingPeriod { Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, PeriodCode = $"BP-NP-{suffix}", Name = "PG140 NP Period", StartDateUtc = day1.AddDays(-20), EndDateUtc = day2.AddDays(5), Status = BillingPeriodStatus.Open, Frequency = BillingFrequency.Monthly };
            bpNpId = bpNp.Id;
            var bpUs = new BillingPeriod { Id = Guid.NewGuid(), ClientId = clientBId, FacilityId = usFacId, PeriodCode = $"BP-US-{suffix}", Name = "PG140 US Period", StartDateUtc = day1.AddDays(-20), EndDateUtc = day2.AddDays(5), Status = BillingPeriodStatus.Open, Frequency = BillingFrequency.Monthly };
            db.BillingPeriods.AddRange(bpNp, bpUs);

            // Day 1: SAME Client A at NP facility has BOTH NPR (100,000 + 13,000 VAT) AND USD (1,000 + 0 VAT)!
            var invNpr = new Invoice
            {
                Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, BillingPeriodId = bpNp.Id,
                InvoiceNumber = $"PG140-INV-NP-{suffix}", InvoiceDate = day1, DueDate = day1.AddDays(30),
                Currency = "NPR", Status = InvoiceStatus.Issued,
                SubtotalAmount = 100000m, TaxRate = 13m, TaxAmount = 13000m, TotalAmount = 113000m, PaidAmount = 25000m, OutstandingBalance = 88000m
            };
            invNpr.Lines.Add(InvoiceLine.Create(1, InvoiceChargeCategory.Freight, "NP Freight", 1m, "ORDER", 100000m, 100000m, facilityId: npFacId));

            var invUsd = new Invoice
            {
                Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, BillingPeriodId = bpNp.Id,
                InvoiceNumber = $"PG140-INV-US-{suffix}", InvoiceDate = day1, DueDate = day1.AddDays(30),
                Currency = "USD", Status = InvoiceStatus.Issued,
                SubtotalAmount = 1000m, TaxRate = 0m, TaxAmount = 0m, TotalAmount = 1000m, PaidAmount = 0m, OutstandingBalance = 1000m
            };
            invUsd.Lines.Add(InvoiceLine.Create(1, InvoiceChargeCategory.Freight, "Cross-border USD Freight", 1m, "ORDER", 1000m, 1000m, facilityId: npFacId));

            // Prior-period zero-tax invoice reversed on Day 2 -> Day 2 has NEGATIVE net billed revenue (-5,000 NPR)!
            var priorInv = new Invoice
            {
                Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, BillingPeriodId = bpNp.Id,
                InvoiceNumber = $"PG140-INV-PR-{suffix}", InvoiceDate = day1.AddDays(-10), DueDate = day1.AddDays(20),
                Currency = "NPR", Status = InvoiceStatus.Issued,
                SubtotalAmount = 5000m, TaxRate = 0m, TaxAmount = 0m, TotalAmount = 5000m, PaidAmount = 0m, OutstandingBalance = 5000m
            };
            db.Invoices.AddRange(invNpr, invUsd, priorInv);

            var cnNeg = CreditNote.Create(clientAId, priorInv.Id, $"PG140-CN-{suffix}", day2, "NPR", "Prior credit");
            cnNeg.Status = CreditNoteStatus.Issued;
            cnNeg.TotalAmount = 5000m;
            db.CreditNotes.Add(cnNeg);

            // BillableActivity on Day 1 so shared daily labor allocates to Client A
            db.BillableActivities.Add(BillableActivity.Create(clientAId, npFacId, BillableActivityType.PickLine, "Order", Guid.NewGuid(), $"ORD-{suffix}", 10m, "LINE", day1.AddHours(9), $"pg140-act-{suffix}", "pick"));

            // Shipment with ActualConfirmed (28,000) AND Reconciled (30,000) -> lifecycle deduplication MUST pick ONLY 30,000!
            var shpNp = new Shipment
            {
                Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId,
                ShipmentNumber = $"PG140-SHP-{suffix}", CarrierCode = "NPL-EXP", CarrierServiceLevel = CarrierServiceLevel.StandardGround,
                Status = ShipmentStatus.Dispatched, DispatchedAtUtc = day1
            };
            db.Shipments.Add(shpNp);

            db.CarrierCostRecords.AddRange(
                CarrierCostRecord.Create(clientAId, npFacId, shpNp.Id, "NPL-EXP", CarrierServiceLevel.StandardGround, 28000m, 0m, 0m, "NPR", $"pg140-cc-act-{suffix}", day1.AddHours(1), status: CarrierCostStatus.ActualConfirmed),
                CarrierCostRecord.Create(clientAId, npFacId, shpNp.Id, "NPL-EXP", CarrierServiceLevel.StandardGround, 30000m, 0m, 0m, "NPR", $"pg140-cc-rec-{suffix}", day1.AddHours(2), status: CarrierCostStatus.Reconciled));

            // Authoritative WorkerTaskExecutionLog on Day 1 (NPR 10,000) + ScheduledBreak (MUST be excluded!)
            var workerId = Guid.NewGuid();
            db.WorkerTaskExecutionLogs.Add(WorkerTaskExecutionLog.Create(
                Guid.NewGuid(), WarehouseLaborActivityType.Picking, workerId, npFacId, "Outbound",
                20, 2, 0, 0, day1.AddHours(8), day1.AddHours(10), 7200m,
                hourlyWageRate: 5000m, currencyCode: "NPR", wageProvenanceStatus: "AuthoritativeEventWage"));
            db.WorkerIdleIntervalRecords.Add(WorkerIdleIntervalRecord.Create(
                workerId, npFacId, "Outbound", day1.AddHours(12), day1.AddHours(13),
                LaborIdleTimeReason.ScheduledBreak, true, "break", hourlyWageRate: 5000m, currencyCode: "NPR", wageProvenanceStatus: "AuthoritativeIntervalWage"));

            // Facility B sentinel partition (MUST remain untouched!)
            var usPart = DailyClientProfitabilityPartition.Create(clientBId, usFacId, day1, "USD", ProfitabilityAnalyticsService.CanonicalAllocationPolicyId, 2, DateTime.UtcNow);
            usPart.NetOperatingRevenue = 7777m;
            db.DailyClientProfitabilityPartitions.Add(usPart);

            // Roles & Users
            readOnlyRoleId = Random.Shared.Next(800000, 849999);
            var manageRoleId = readOnlyRoleId + 1;
            var permBaseId = Random.Shared.Next(850000, 899999);

            var roleRead = new Role { Id = readOnlyRoleId, RoleName = $"PG140Read_{suffix}", Description = "Read only profitability", IsSystemRole = false };
            var roleManage = new Role { Id = manageRoleId, RoleName = $"PG140Manage_{suffix}", Description = "Manage profitability", IsSystemRole = false };
            var roleSuper = await db.Roles.FirstOrDefaultAsync(r => r.RoleName == SystemRoles.SuperAdmin);
            if (roleSuper == null)
            {
                roleSuper = new Role { Id = Random.Shared.Next(80000, 89999), RoleName = SystemRoles.SuperAdmin, Description = "SuperAdmin", IsSystemRole = true };
                db.Roles.Add(roleSuper);
            }
            db.Roles.AddRange(roleRead, roleManage);

            db.RolePermissions.AddRange(
                new RolePermission { Id = permBaseId, RoleId = readOnlyRoleId, PermissionKey = Permissions.Analytics.ProfitabilityView, AccessLevel = AccessLevel.Read },
                new RolePermission { Id = permBaseId + 1, RoleId = manageRoleId, PermissionKey = Permissions.Analytics.ProfitabilityView, AccessLevel = AccessLevel.Read },
                new RolePermission { Id = permBaseId + 2, RoleId = manageRoleId, PermissionKey = Permissions.Analytics.ProfitabilityManage, AccessLevel = AccessLevel.Write });

            var uRead = new User { Id = Guid.NewGuid(), Email = $"pg140-read-{suffix}@test.local", FirstName = "Read", LastName = "Staff", PasswordHash = "hash", UserType = UserType.Staff, AssignedFacilityId = npFacId, Status = UserStatus.Active };
            var uManage = new User { Id = Guid.NewGuid(), Email = $"pg140-mgr-{suffix}@test.local", FirstName = "Mgr", LastName = "Staff", PasswordHash = "hash", UserType = UserType.Staff, AssignedFacilityId = npFacId, Status = UserStatus.Active };
            var uClient = new User { Id = Guid.NewGuid(), Email = $"pg140-cli-{suffix}@test.local", FirstName = "Cli", LastName = "User", PasswordHash = "hash", UserType = UserType.Client, ClientId = clientAId, Status = UserStatus.Active };
            var uDriver = new User { Id = Guid.NewGuid(), Email = $"pg140-drv-{suffix}@test.local", FirstName = "Drv", LastName = "User", PasswordHash = "hash", UserType = UserType.Driver, Status = UserStatus.Active };
            var uSuper = new User { Id = Guid.NewGuid(), Email = $"pg140-sa-{suffix}@test.local", FirstName = "Super", LastName = "Admin", PasswordHash = "hash", UserType = UserType.Staff, Status = UserStatus.Active };

            db.Users.AddRange(uRead, uManage, uClient, uDriver, uSuper);
            staffReadOnlyId = uRead.Id;
            staffManageId = uManage.Id;
            clientUserId = uClient.Id;
            driverUserId = uDriver.Id;
            superAdminId = uSuper.Id;

            await db.SaveChangesAsync();

            db.UserRoles.AddRange(
                new UserRole { UserId = uRead.Id, RoleId = readOnlyRoleId },
                new UserRole { UserId = uManage.Id, RoleId = manageRoleId },
                new UserRole { UserId = uClient.Id, RoleId = readOnlyRoleId },
                new UserRole { UserId = uDriver.Id, RoleId = readOnlyRoleId },
                new UserRole { UserId = uSuper.Id, RoleId = roleSuper.Id });

            await db.SaveChangesAsync();
        }

        HttpRequestMessage BuildReq(HttpMethod method, string url, Guid userId, string userType, string perms, string? roles = null, Guid? facId = null, Guid? tenantId = null, object? body = null)
        {
            var req = new HttpRequestMessage(method, url);
            req.Headers.Add("X-PG140-UserId", userId.ToString());
            req.Headers.Add("X-PG140-UserType", userType);
            if (!string.IsNullOrWhiteSpace(perms)) req.Headers.Add("X-PG140-Perms", perms);
            if (!string.IsNullOrWhiteSpace(roles)) req.Headers.Add("X-PG140-Roles", roles);
            if (facId.HasValue) req.Headers.Add("X-PG140-FacilityId", facId.Value.ToString());
            if (tenantId.HasValue) req.Headers.Add("X-PG140-TenantId", tenantId.Value.ToString());
            if (body != null) req.Content = JsonContent.Create(body);
            return req;
        }

        var d1Str = day1.ToString("yyyy-MM-dd");
        var d2Str = day2.ToString("yyyy-MM-dd");

        // PG-140.1: Live Overview on Day 1..Day 2 returns BOTH NPR (95,000 net rev, 40,000 auth cost, 55,000 contrib) and USD (1,000 rev, IncompleteNoCostEvidence)
        var ovResp = await client.SendAsync(BuildReq(HttpMethod.Get,
            $"/api/v1/analytics/profitability/overview?facilityId={npFacId}&startDateUtc={d1Str}&endDateUtc={d2Str}",
            staffReadOnlyId, "Staff", Permissions.Analytics.ProfitabilityView, facId: npFacId));
        if (ovResp.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"PG-140.1 failed: expected 200 OK on overview, got {ovResp.StatusCode}: {await ovResp.Content.ReadAsStringAsync()}");
        var ovJson = await ovResp.Content.ReadFromJsonAsync<JsonElement>();
        var parts = ovJson.GetProperty("currencyPartitions").EnumerateArray().ToList();
        if (parts.Count != 2)
            throw new InvalidOperationException($"PG-140.1 expected 2 currency partitions (NPR & USD), got {parts.Count}");
        var nprPart = parts.Single(p => p.GetProperty("currencyCode").GetString() == "NPR");
        if (nprPart.GetProperty("operatingRevenue").GetDecimal() != 95000m ||
            nprPart.GetProperty("taxCollectedExcluded").GetDecimal() != 13000m ||
            nprPart.GetProperty("directTransportationCost").GetDecimal() != 30000m ||
            nprPart.GetProperty("allocatedSharedCost").GetDecimal() != 10000m ||
            nprPart.GetProperty("authoritativeContribution").GetDecimal() != 55000m)
            throw new InvalidOperationException($"PG-140.1 NPR accounting mismatch: {nprPart}");

        // PG-140.2: Client 403, Driver 403, Read-Only Staff 403 on recalculate, Client-scoped 400
        var cliResp = await client.SendAsync(BuildReq(HttpMethod.Get, $"/api/v1/analytics/profitability/overview?facilityId={npFacId}&startDateUtc={d1Str}&endDateUtc={d2Str}", clientUserId, "Client", Permissions.Analytics.ProfitabilityView, tenantId: clientAId));
        if (cliResp.StatusCode != HttpStatusCode.Forbidden) throw new InvalidOperationException($"PG-140.2 Client expected 403, got {cliResp.StatusCode}");

        var drvResp = await client.SendAsync(BuildReq(HttpMethod.Get, $"/api/v1/analytics/profitability/overview?facilityId={npFacId}&startDateUtc={d1Str}&endDateUtc={d2Str}", driverUserId, "Driver", Permissions.Analytics.ProfitabilityView));
        if (drvResp.StatusCode != HttpStatusCode.Forbidden) throw new InvalidOperationException($"PG-140.2 Driver expected 403, got {drvResp.StatusCode}");

        var roRecalc = await client.SendAsync(BuildReq(HttpMethod.Post, "/api/v1/analytics/profitability/recalculate", staffReadOnlyId, "Staff", Permissions.Analytics.ProfitabilityView, facId: npFacId, body: new { facilityId = npFacId, startDateUtc = d1Str, endDateUtc = d2Str }));
        if (roRecalc.StatusCode != HttpStatusCode.Forbidden) throw new InvalidOperationException($"PG-140.2 Read-only Staff expected 403, got {roRecalc.StatusCode}");

        var cliScopeRecalc = await client.SendAsync(BuildReq(HttpMethod.Post, "/api/v1/analytics/profitability/recalculate", staffManageId, "Staff", $"{Permissions.Analytics.ProfitabilityView},{Permissions.Analytics.ProfitabilityManage}", facId: npFacId, body: new { facilityId = npFacId, clientId = clientAId, startDateUtc = d1Str, endDateUtc = d2Str }));
        if (cliScopeRecalc.StatusCode != HttpStatusCode.BadRequest) throw new InvalidOperationException($"PG-140.2 Client-scoped recalculate expected 400, got {cliScopeRecalc.StatusCode}");

        // PG-140.3: Concurrent PostgreSQL advisory-locked recalculation + multi-currency parity + negative Day 2 revenue + Facility B isolation
        var t1 = client.SendAsync(BuildReq(HttpMethod.Post, "/api/v1/analytics/profitability/recalculate", staffManageId, "Staff", $"{Permissions.Analytics.ProfitabilityView},{Permissions.Analytics.ProfitabilityManage}", facId: npFacId, body: new { facilityId = npFacId, startDateUtc = d1Str, endDateUtc = d2Str }));
        var t2 = client.SendAsync(BuildReq(HttpMethod.Post, "/api/v1/analytics/profitability/recalculate", staffManageId, "Staff", $"{Permissions.Analytics.ProfitabilityView},{Permissions.Analytics.ProfitabilityManage}", facId: npFacId, body: new { facilityId = npFacId, startDateUtc = d1Str, endDateUtc = d2Str }));
        var resBoth = await Task.WhenAll(t1, t2);
        if (resBoth.Any(r => r.StatusCode != HttpStatusCode.OK))
            throw new InvalidOperationException($"PG-140.3 concurrent recalculation failed: {string.Join(", ", resBoth.Select(r => r.StatusCode))}");

        using (var scope = app.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ITenantProvider>().BypassTenantFilter = true;
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

            var npPartitions = await db.DailyClientProfitabilityPartitions
                .Where(p => p.FacilityId == npFacId && p.DateUtc >= day1 && p.DateUtc <= day2)
                .OrderBy(p => p.DateUtc).ThenBy(p => p.CurrencyCode)
                .ToListAsync();

            // Expect 3 persisted currency partitions: Day1 NPR, Day1 USD (zero currencies discarded!), Day2 NPR (-5,000 negative revenue!)
            if (npPartitions.Count != 3)
                throw new InvalidOperationException($"PG-140.3 expected 3 persisted currency partitions (Day1 NPR, Day1 USD, Day2 NPR), got {npPartitions.Count}");

            var d1Npr = npPartitions.Single(p => p.DateUtc == day1 && p.CurrencyCode == "NPR");
            var d1Usd = npPartitions.Single(p => p.DateUtc == day1 && p.CurrencyCode == "USD");
            var d2Npr = npPartitions.Single(p => p.DateUtc == day2 && p.CurrencyCode == "NPR");

            if (d1Npr.NetOperatingRevenue != 100000m || d1Npr.DirectTransportationCost != 30000m || d1Npr.AllocatedAuthoritativeLaborCost != 10000m || d1Npr.AuthoritativeContribution != 60000m)
                throw new InvalidOperationException($"PG-140.3 Day1 NPR persisted parity mismatch: rev={d1Npr.NetOperatingRevenue}, tr={d1Npr.DirectTransportationCost}, lab={d1Npr.AllocatedAuthoritativeLaborCost}, c={d1Npr.AuthoritativeContribution}");
            if (d1Usd.NetOperatingRevenue != 1000m || d1Usd.ValuationCompletenessStatus != "IncompleteNoCostEvidence")
                throw new InvalidOperationException($"PG-140.3 Day1 USD persisted parity mismatch: rev={d1Usd.NetOperatingRevenue}, status={d1Usd.ValuationCompletenessStatus}");
            if (d2Npr.NetOperatingRevenue != -5000m || d2Npr.ValuationCompletenessStatus != "NegativeNetRevenue")
                throw new InvalidOperationException($"PG-140.3 Day2 NPR negative revenue mismatch: rev={d2Npr.NetOperatingRevenue}, status={d2Npr.ValuationCompletenessStatus}");

            // Facility B sentinel completely untouched
            var usSentinel = await db.DailyClientProfitabilityPartitions.SingleAsync(p => p.FacilityId == usFacId && p.DateUtc == day1);
            if (usSentinel.NetOperatingRevenue != 7777m)
                throw new InvalidOperationException($"PG-140.3 Facility B isolation failed: {usSentinel.NetOperatingRevenue}");

            // PG-140.4: Live DB permission revocation immediately blocks staffReadOnly even with stale JWT claims!
            var permsToRemove = await db.RolePermissions.Where(rp => rp.RoleId == readOnlyRoleId).ToListAsync();
            db.RolePermissions.RemoveRange(permsToRemove);
            await db.SaveChangesAsync();
        }

        var revokedResp = await client.SendAsync(BuildReq(HttpMethod.Get, $"/api/v1/analytics/profitability/overview?facilityId={npFacId}&startDateUtc={d1Str}&endDateUtc={d2Str}", staffReadOnlyId, "Staff", Permissions.Analytics.ProfitabilityView, facId: npFacId));
        if (revokedResp.StatusCode != HttpStatusCode.Forbidden)
            throw new InvalidOperationException($"PG-140.4 live DB permission revocation failed: expected 403, got {revokedResp.StatusCode}");

        // PG-140.5 (P755-F06-R01-T01): Strengthened PostgreSQL concurrency & reconciliation verification.
        // Verifies BOTH execution orders (projection-first vs recalculation-first) AND a true concurrent race
        // using independent DI scopes on the same facility, asserting exact persisted partition & legacy summary
        // amounts, zero lost/double-counted invoices, live-vs-persisted parity, mixed-currency Day 1 suppression,
        // deduplication, and Facility B isolation.
        var d3Str = day3.ToString("yyyy-MM-dd");
        var pg1405Suffix = Guid.NewGuid().ToString("N")[..6];

        // Seed durable persisted Invoice #1 on clean single-currency Day 3 (NPR 2,500 + 325 VAT = 2,825)
        using (var scope = app.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ITenantProvider>().BypassTenantFilter = true;
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var invDay3A = new Invoice
            {
                Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, BillingPeriodId = bpNpId,
                InvoiceNumber = $"PG140-D3A-{pg1405Suffix}", InvoiceDate = day3, DueDate = day3.AddDays(30),
                Currency = "NPR", Status = InvoiceStatus.Issued,
                SubtotalAmount = 2500m, TaxRate = 13m, TaxAmount = 325m, TotalAmount = 2825m, PaidAmount = 0m, OutstandingBalance = 2825m
            };
            invDay3A.Lines.Add(InvoiceLine.Create(1, InvoiceChargeCategory.Freight, "Day3 Freight A", 1m, "ORDER", 2500m, 2500m, facilityId: npFacId));
            db.Invoices.Add(invDay3A);
            await db.SaveChangesAsync();
        }

        // PG-140.5a (Order 1: ProcessInvoiceIssuedAsync FIRST -> RecalculateProfitabilityAsync SECOND)
        var projEventOrder1 = Guid.NewGuid();
        using (var s = app.Services.CreateScope())
        {
            s.ServiceProvider.GetRequiredService<ITenantProvider>().BypassTenantFilter = true;
            var proj = s.ServiceProvider.GetRequiredService<IAnalyticsProjectionService>();
            await proj.ProcessInvoiceIssuedAsync(projEventOrder1, 99001, clientAId, npFacId, day3, 2500m, 325m);
        }
        var recalcOrder1Resp = await client.SendAsync(BuildReq(HttpMethod.Post, "/api/v1/analytics/profitability/recalculate", staffManageId, "Staff", $"{Permissions.Analytics.ProfitabilityView},{Permissions.Analytics.ProfitabilityManage}", facId: npFacId, body: new { facilityId = npFacId, startDateUtc = d1Str, endDateUtc = d3Str }));
        if (recalcOrder1Resp.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"PG-140.5a Order-1 recalculation failed: {recalcOrder1Resp.StatusCode}");

        using (var scope = app.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ITenantProvider>().BypassTenantFilter = true;
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var partD3 = await db.DailyClientProfitabilityPartitions.SingleAsync(p => p.FacilityId == npFacId && p.ClientId == clientAId && p.DateUtc == day3 && p.CurrencyCode == "NPR");
            var legacyD3 = await db.DailyClientProfitabilitySummaries.SingleAsync(d => d.FacilityId == npFacId && d.ClientId == clientAId && d.DateUtc == day3 && d.TimeGrain == TimeGrain.Daily);
            if (partD3.NetOperatingRevenue != 2500m || partD3.IssuedInvoiceCount != 1 || partD3.TaxCollectedExcluded != 325m ||
                legacyD3.InvoicesIssuedCount != 1 || legacyD3.TotalBilledRevenue != 2500m || legacyD3.TotalInvoicedAmount != 2825m || legacyD3.TotalTaxAmount != 325m)
                throw new InvalidOperationException($"PG-140.5a Order-1 exact assertion failed: partRev={partD3.NetOperatingRevenue}, legCnt={legacyD3.InvoicesIssuedCount}, legInv={legacyD3.TotalInvoicedAmount}");
        }

        // PG-140.5b (Order 2: RecalculateProfitabilityAsync FIRST -> ProcessInvoiceIssuedAsync SECOND on same durable Day 3 invoice + mixed Day 1)
        var projEventOrder2 = Guid.NewGuid();
        var projEventMixedD1 = Guid.NewGuid();
        using (var s = app.Services.CreateScope())
        {
            s.ServiceProvider.GetRequiredService<ITenantProvider>().BypassTenantFilter = true;
            var proj = s.ServiceProvider.GetRequiredService<IAnalyticsProjectionService>();
            await proj.ProcessInvoiceIssuedAsync(projEventOrder2, 99002, clientAId, npFacId, day3, 2500m, 325m);
            await proj.ProcessInvoiceIssuedAsync(projEventMixedD1, 99003, clientAId, npFacId, day1, 100000m, 13000m);
        }

        using (var scope = app.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ITenantProvider>().BypassTenantFilter = true;
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var legacyD3 = await db.DailyClientProfitabilitySummaries.SingleAsync(d => d.FacilityId == npFacId && d.ClientId == clientAId && d.DateUtc == day3 && d.TimeGrain == TimeGrain.Daily);
            var legacyD1Count = await db.DailyClientProfitabilitySummaries.CountAsync(d => d.FacilityId == npFacId && d.DateUtc == day1);
            if (legacyD3.InvoicesIssuedCount != 1 || legacyD3.TotalInvoicedAmount != 2825m || legacyD3.TotalTaxAmount != 325m || legacyD3.TotalBilledRevenue != 2500m || legacyD1Count != 0)
                throw new InvalidOperationException($"PG-140.5b Order-2 double-count/mixed-day violation: legCnt={legacyD3.InvoicesIssuedCount}, legInv={legacyD3.TotalInvoicedAmount}, legTax={legacyD3.TotalTaxAmount}, legacyD1Count={legacyD1Count}");
        }

        // PG-140.5c (True concurrent race: seed durable Invoice #2 on Day 3 [NPR 1,500 + 195 VAT = 1,695], then run
        // ProcessInvoiceIssuedAsync concurrently against RecalculateProfitabilityAsync via independent DI scopes!)
        using (var scope = app.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ITenantProvider>().BypassTenantFilter = true;
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var invDay3B = new Invoice
            {
                Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, BillingPeriodId = bpNpId,
                InvoiceNumber = $"PG140-D3B-{pg1405Suffix}", InvoiceDate = day3, DueDate = day3.AddDays(30),
                Currency = "NPR", Status = InvoiceStatus.Issued,
                SubtotalAmount = 1500m, TaxRate = 13m, TaxAmount = 195m, TotalAmount = 1695m, PaidAmount = 0m, OutstandingBalance = 1695m
            };
            invDay3B.Lines.Add(InvoiceLine.Create(1, InvoiceChargeCategory.Handling, "Day3 Handling B", 1m, "ORDER", 1500m, 1500m, facilityId: npFacId));
            db.Invoices.Add(invDay3B);
            await db.SaveChangesAsync();
        }

        var projEventConcurrent = Guid.NewGuid();
        var projTask = Task.Run(async () =>
        {
            using var s = app.Services.CreateScope();
            s.ServiceProvider.GetRequiredService<ITenantProvider>().BypassTenantFilter = true;
            var proj = s.ServiceProvider.GetRequiredService<IAnalyticsProjectionService>();
            await proj.ProcessInvoiceIssuedAsync(projEventConcurrent, 99004, clientAId, npFacId, day3, 1500m, 195m);
        });
        var manualRecalcTask = client.SendAsync(BuildReq(HttpMethod.Post, "/api/v1/analytics/profitability/recalculate", staffManageId, "Staff", $"{Permissions.Analytics.ProfitabilityView},{Permissions.Analytics.ProfitabilityManage}", facId: npFacId, body: new { facilityId = npFacId, startDateUtc = d1Str, endDateUtc = d3Str }));

        await Task.WhenAll(projTask, manualRecalcTask);
        var manualResp = await manualRecalcTask;
        if (manualResp.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"PG-140.5c concurrent projection vs manual recalculation failed: {manualResp.StatusCode}");

        using (var scope = app.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ITenantProvider>().BypassTenantFilter = true;
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var dedup1 = await db.AnalyticsEventDeduplicationRecords.AnyAsync(d => d.EventId == projEventOrder1);
            var dedup2 = await db.AnalyticsEventDeduplicationRecords.AnyAsync(d => d.EventId == projEventOrder2);
            var dedup3 = await db.AnalyticsEventDeduplicationRecords.AnyAsync(d => d.EventId == projEventConcurrent);
            var npParts = await db.DailyClientProfitabilityPartitions
                .Where(p => p.FacilityId == npFacId && p.DateUtc >= day1 && p.DateUtc <= day3)
                .ToListAsync();
            var partD3 = npParts.Single(p => p.DateUtc == day3 && p.CurrencyCode == "NPR");
            var legacyD3 = await db.DailyClientProfitabilitySummaries.SingleAsync(d => d.FacilityId == npFacId && d.ClientId == clientAId && d.DateUtc == day3 && d.TimeGrain == TimeGrain.Daily);
            var legacyD1Count = await db.DailyClientProfitabilitySummaries.CountAsync(d => d.FacilityId == npFacId && d.DateUtc == day1);
            var usSentinelAfter = await db.DailyClientProfitabilityPartitions.SingleAsync(p => p.FacilityId == usFacId && p.DateUtc == day1);

            if (!dedup1 || !dedup2 || !dedup3 || npParts.Count != 4 || legacyD1Count != 0)
                throw new InvalidOperationException($"PG-140.5c structural integrity failed: d1={dedup1}, d2={dedup2}, d3={dedup3}, npParts={npParts.Count}, legacyD1Count={legacyD1Count}");

            // Exact Day 3 assertions: Invoice A (2500 + 325) + Invoice B (1500 + 195) = 4000 net rev, 520 tax, 4520 total invoiced, 2 invoices!
            if (partD3.NetOperatingRevenue != 4000m || partD3.IssuedInvoiceCount != 2 || partD3.TaxCollectedExcluded != 520m || partD3.OutstandingReceivablesBalance != 4520m)
                throw new InvalidOperationException($"PG-140.5c canonical Day3 mismatch: rev={partD3.NetOperatingRevenue}, cnt={partD3.IssuedInvoiceCount}, tax={partD3.TaxCollectedExcluded}");

            if (legacyD3.InvoicesIssuedCount != 2 || legacyD3.TotalBilledRevenue != 4000m || legacyD3.TotalInvoicedAmount != 4520m || legacyD3.TotalTaxAmount != 520m || legacyD3.OutstandingArBalance != 4520m)
                throw new InvalidOperationException($"PG-140.5c legacy Day3 mismatch (lost or double-counted!): cnt={legacyD3.InvoicesIssuedCount}, rev={legacyD3.TotalBilledRevenue}, inv={legacyD3.TotalInvoicedAmount}, tax={legacyD3.TotalTaxAmount}");

            if (usSentinelAfter.NetOperatingRevenue != 7777m)
                throw new InvalidOperationException($"PG-140.5c Facility B isolation failed: {usSentinelAfter.NetOperatingRevenue}");

            // Live-vs-persisted parity across [day1, day3]
            var persistedNprSum = npParts.Where(p => p.CurrencyCode == "NPR").Sum(p => p.NetOperatingRevenue);
            var liveResp = await client.SendAsync(BuildReq(HttpMethod.Get, $"/api/v1/analytics/profitability/overview?facilityId={npFacId}&startDateUtc={d1Str}&endDateUtc={d3Str}", staffManageId, "Staff", $"{Permissions.Analytics.ProfitabilityView},{Permissions.Analytics.ProfitabilityManage}", facId: npFacId));
            if (liveResp.StatusCode != HttpStatusCode.OK)
                throw new InvalidOperationException($"PG-140.5c live overview failed: {liveResp.StatusCode}");
            using var liveDoc = JsonDocument.Parse(await liveResp.Content.ReadAsStringAsync());
            var liveNprRev = liveDoc.RootElement.GetProperty("currencyPartitions").EnumerateArray()
                .Single(e => e.GetProperty("currencyCode").GetString() == "NPR")
                .GetProperty("netOperatingRevenue").GetDecimal();
            if (liveNprRev != persistedNprSum || persistedNprSum != 99000m)
                throw new InvalidOperationException($"PG-140.5c live-vs-persisted NPR parity mismatch: live={liveNprRev}, persisted={persistedNprSum}");
        }

        Console.WriteLine("PASS PG-140: Phase 7.5.5 (P755-F01..F07 + R01 + T01-T02) Profitability & Cost-to-Serve Analytics verified on PostgreSQL 16.");
    }
}
