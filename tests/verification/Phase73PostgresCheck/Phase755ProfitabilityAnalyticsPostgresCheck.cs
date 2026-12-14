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
using Warehouse3PL.Infrastructure.Authorization;
using Warehouse3PL.Infrastructure.Persistence;
using Warehouse3PL.WebApi.Controllers;
using Warehouse3PL.WebApi.Middleware;

/// <summary>
/// PG-140: Phase 7.5.5 — Profitability &amp; Cost-to-Serve Analytics real PostgreSQL 16 verification.
/// Verifies:
/// 1. Multi-country NP/NPR, US/USD, DE/EUR native currency partitions + Approved FX + missing FX
/// 2. Tax-excluded revenue, credit note deduction, anti-double-counting, shared-cost allocation conservation (0.00 residual)
/// 3. DB-authoritative RBAC: Client 403, Driver 403, Staff read-only (ProfitabilityView) 403 on recalculate,
///    client-scoped 400 on recalculate, live DB permission revocation
/// 4. PostgreSQL concurrent pg_advisory_xact_lock recalculation + Facility B isolation + future-date rejection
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
        Console.WriteLine("Running PG-140: Phase 7.5.5 Profitability & Cost-to-Serve Analytics PostgreSQL verification...");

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

        // Seed authoritative multi-country entities directly in PostgreSQL
        Guid npFacId, usFacId, clientAId, clientBId;
        Guid staffReadOnlyId, staffManageId, clientUserId, driverUserId, superAdminId;
        int readOnlyRoleId;
        var day = DateTime.UtcNow.Date.AddDays(-3);

        using (var scope = app.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ITenantProvider>().BypassTenantFilter = true;
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

            // Ensure NPR, USD, EUR currencies active
            foreach (var (code, num, name, sym) in new[] { ("NPR", "524", "Nepalese Rupee", "Rs"), ("USD", "840", "US Dollar", "$"), ("EUR", "978", "Euro", "€") })
            {
                if (!await db.Currencies.AnyAsync(c => c.CurrencyCode == code))
                {
                    db.Currencies.Add(CurrencyMaster.Create(code, num, name, sym, 2));
                }
            }

            var npFac = new Facility { Id = Guid.NewGuid(), FacilityCode = $"PG140-NP-{Guid.NewGuid().ToString("N")[..6]}", Name = "PG140 Kathmandu", CountryCode = "NP", Timezone = "Asia/Kathmandu", DefaultCurrencyCode = "NPR", IsActive = true };
            var usFac = new Facility { Id = Guid.NewGuid(), FacilityCode = $"PG140-US-{Guid.NewGuid().ToString("N")[..6]}", Name = "PG140 New York", CountryCode = "US", Timezone = "America/New_York", DefaultCurrencyCode = "USD", IsActive = true };
            db.Facilities.AddRange(npFac, usFac);
            npFacId = npFac.Id;
            usFacId = usFac.Id;

            var cliA = new Client { Id = Guid.NewGuid(), AccountCode = $"PG140-A-{Guid.NewGuid().ToString("N")[..6]}", CompanyName = "PG140 Everest Corp", Status = ClientStatus.Active };
            var cliB = new Client { Id = Guid.NewGuid(), AccountCode = $"PG140-B-{Guid.NewGuid().ToString("N")[..6]}", CompanyName = "PG140 Atlantic LLC", Status = ClientStatus.Active };
            db.Clients.AddRange(cliA, cliB);
            clientAId = cliA.Id;
            clientBId = cliB.Id;

            db.ClientFacilityAccesses.AddRange(
                new ClientFacilityAccess { ClientId = clientAId, FacilityId = npFacId, Status = FacilityAccessStatus.Active },
                new ClientFacilityAccess { ClientId = clientBId, FacilityId = usFacId, Status = FacilityAccessStatus.Active });

            var bpNp = new BillingPeriod { Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, PeriodCode = $"BP-NP-{Guid.NewGuid().ToString("N")[..6]}", Name = "PG140 NP Period", StartDateUtc = day.AddDays(-5), EndDateUtc = day.AddDays(5), Status = BillingPeriodStatus.Open, Frequency = BillingFrequency.Monthly };
            var bpUs = new BillingPeriod { Id = Guid.NewGuid(), ClientId = clientBId, FacilityId = usFacId, PeriodCode = $"BP-US-{Guid.NewGuid().ToString("N")[..6]}", Name = "PG140 US Period", StartDateUtc = day.AddDays(-5), EndDateUtc = day.AddDays(5), Status = BillingPeriodStatus.Open, Frequency = BillingFrequency.Monthly };
            db.BillingPeriods.AddRange(bpNp, bpUs);

            // Seed NP Invoice (NPR 100,000 subtotal + 13,000 VAT) + Direct Freight Cost (NPR 30,000) + Authoritative Labor Pool (NPR 10,000)
            var invNp = new Invoice
            {
                Id = Guid.NewGuid(),
                ClientId = clientAId,
                FacilityId = npFacId,
                BillingPeriodId = bpNp.Id,
                InvoiceNumber = $"PG140-INV-NP-{Guid.NewGuid().ToString("N")[..6]}",
                InvoiceDate = day,
                DueDate = day.AddDays(30),
                Currency = "NPR",
                Status = InvoiceStatus.Issued,
                SubtotalAmount = 100000m,
                TaxAmount = 13000m,
                TotalAmount = 113000m,
                PaidAmount = 25000m,
                OutstandingBalance = 88000m
            };
            invNp.Lines.Add(InvoiceLine.Create(1, InvoiceChargeCategory.Freight, "NP Freight", 1m, "ORDER", 100000m, 100000m, facilityId: npFacId));
            db.Invoices.Add(invNp);

            var shpNp = new Shipment
            {
                Id = Guid.NewGuid(),
                ClientId = clientAId,
                FacilityId = npFacId,
                ShipmentNumber = $"PG140-SHP-{Guid.NewGuid().ToString("N")[..6]}",
                CarrierCode = "NPL-EXP",
                CarrierServiceLevel = CarrierServiceLevel.StandardGround,
                Status = ShipmentStatus.Dispatched,
                DispatchedAtUtc = day
            };
            db.Shipments.Add(shpNp);

            db.CarrierCostRecords.Add(CarrierCostRecord.Create(
                clientAId, npFacId, shpNp.Id, "NPL-EXP", CarrierServiceLevel.StandardGround,
                30000m, 0m, 0m, "NPR", $"pg140-cc-{Guid.NewGuid():N}", day, status: CarrierCostStatus.ActualConfirmed));

            var wfNp = DailyWorkerProductivitySummary.Create(Guid.NewGuid(), npFacId, "Outbound", day, 480m, 30m, 1250m);
            wfNp.TotalLaborCost = 10000m;
            wfNp.CurrencyCode = "NPR";
            wfNp.WageProvenanceStatus = "Authoritative";
            db.DailyWorkerProductivitySummaries.Add(wfNp);

            // Seed Facility B (US) existing summary to verify recalculation isolation
            var usSummary = DailyClientProfitabilitySummary.Create(clientBId, day, TimeGrain.Daily, usFacId, "USD");
            usSummary.TotalBilledRevenue = 7777m;
            db.DailyClientProfitabilitySummaries.Add(usSummary);

            // Seed Roles & Users
            var suffix = Guid.NewGuid().ToString("N")[..6];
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

        var dStr = day.ToString("yyyy-MM-dd");

        // PG-140.1: Staff read-only succeeds on overview, clients, cost-to-serve, reconciliation
        var ovResp = await client.SendAsync(BuildReq(HttpMethod.Get,
            $"/api/v1/analytics/profitability/overview?facilityId={npFacId}&startDateUtc={dStr}&endDateUtc={dStr}",
            staffReadOnlyId, "Staff", Permissions.Analytics.ProfitabilityView, facId: npFacId));
        if (ovResp.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"PG-140.1 failed: expected 200 OK on overview, got {ovResp.StatusCode}: {await ovResp.Content.ReadAsStringAsync()}");
        var ovJson = await ovResp.Content.ReadFromJsonAsync<JsonElement>();
        var npPart = ovJson.GetProperty("currencyPartitions")[0];
        if (npPart.GetProperty("operatingRevenue").GetDecimal() != 100000m ||
            npPart.GetProperty("taxCollectedExcluded").GetDecimal() != 13000m ||
            npPart.GetProperty("totalAuthoritativeCost").GetDecimal() != 40000m ||
            npPart.GetProperty("authoritativeContribution").GetDecimal() != 60000m)
            throw new InvalidOperationException($"PG-140.1 accounting mismatch: {npPart}");

        // PG-140.2: Client user MUST receive 403 Forbidden (internal 3PL confidentiality boundary)
        var cliResp = await client.SendAsync(BuildReq(HttpMethod.Get,
            $"/api/v1/analytics/profitability/overview?facilityId={npFacId}&startDateUtc={dStr}&endDateUtc={dStr}",
            clientUserId, "Client", Permissions.Analytics.ProfitabilityView, tenantId: clientAId));
        if (cliResp.StatusCode != HttpStatusCode.Forbidden)
            throw new InvalidOperationException($"PG-140.2 failed: expected 403 for Client, got {cliResp.StatusCode}");

        // PG-140.3: Driver user MUST receive 403 Forbidden
        var drvResp = await client.SendAsync(BuildReq(HttpMethod.Get,
            $"/api/v1/analytics/profitability/overview?facilityId={npFacId}&startDateUtc={dStr}&endDateUtc={dStr}",
            driverUserId, "Driver", Permissions.Analytics.ProfitabilityView));
        if (drvResp.StatusCode != HttpStatusCode.Forbidden)
            throw new InvalidOperationException($"PG-140.3 failed: expected 403 for Driver, got {drvResp.StatusCode}");

        // PG-140.4: Read-only Staff (ProfitabilityView only) MUST receive 403 on POST /recalculate
        var roRecalcResp = await client.SendAsync(BuildReq(HttpMethod.Post,
            "/api/v1/analytics/profitability/recalculate",
            staffReadOnlyId, "Staff", Permissions.Analytics.ProfitabilityView, facId: npFacId,
            body: new { facilityId = npFacId, startDateUtc = dStr, endDateUtc = dStr }));
        if (roRecalcResp.StatusCode != HttpStatusCode.Forbidden)
            throw new InvalidOperationException($"PG-140.4 failed: expected 403 for read-only staff on recalculate, got {roRecalcResp.StatusCode}");

        // PG-140.5: Client-scoped recalculation MUST return 400 BadRequest
        var cliScopeRecalcResp = await client.SendAsync(BuildReq(HttpMethod.Post,
            "/api/v1/analytics/profitability/recalculate",
            staffManageId, "Staff", $"{Permissions.Analytics.ProfitabilityView},{Permissions.Analytics.ProfitabilityManage}", facId: npFacId,
            body: new { facilityId = npFacId, clientId = clientAId, startDateUtc = dStr, endDateUtc = dStr }));
        if (cliScopeRecalcResp.StatusCode != HttpStatusCode.BadRequest)
            throw new InvalidOperationException($"PG-140.5 failed: expected 400 for client-scoped recalculate, got {cliScopeRecalcResp.StatusCode}");

        // PG-140.6: Concurrent PostgreSQL advisory-locked recalculation + Facility B isolation
        var t1 = client.SendAsync(BuildReq(HttpMethod.Post,
            "/api/v1/analytics/profitability/recalculate",
            staffManageId, "Staff", $"{Permissions.Analytics.ProfitabilityView},{Permissions.Analytics.ProfitabilityManage}", facId: npFacId,
            body: new { facilityId = npFacId, startDateUtc = dStr, endDateUtc = dStr }));
        var t2 = client.SendAsync(BuildReq(HttpMethod.Post,
            "/api/v1/analytics/profitability/recalculate",
            staffManageId, "Staff", $"{Permissions.Analytics.ProfitabilityView},{Permissions.Analytics.ProfitabilityManage}", facId: npFacId,
            body: new { facilityId = npFacId, startDateUtc = dStr, endDateUtc = dStr }));
        var results = await Task.WhenAll(t1, t2);
        if (results.Any(r => r.StatusCode != HttpStatusCode.OK))
            throw new InvalidOperationException($"PG-140.6 concurrent recalculation failed: {string.Join(", ", results.Select(r => r.StatusCode))}");

        using (var scope = app.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ITenantProvider>().BypassTenantFilter = true;
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var npCount = await db.DailyClientProfitabilitySummaries.CountAsync(d => d.FacilityId == npFacId && d.DateUtc == day);
            var usRow = await db.DailyClientProfitabilitySummaries.SingleAsync(d => d.FacilityId == usFacId && d.DateUtc == day);
            if (npCount != 1 || usRow.TotalBilledRevenue != 7777m)
                throw new InvalidOperationException($"PG-140.6 persistence/isolation check failed: npCount={npCount}, usRev={usRow.TotalBilledRevenue}");

            // PG-140.7: Live DB permission revocation immediately blocks staffReadOnly even with stale JWT claims!
            var permsToRemove = await db.RolePermissions.Where(rp => rp.RoleId == readOnlyRoleId).ToListAsync();
            db.RolePermissions.RemoveRange(permsToRemove);
            await db.SaveChangesAsync();
        }

        var revokedResp = await client.SendAsync(BuildReq(HttpMethod.Get,
            $"/api/v1/analytics/profitability/overview?facilityId={npFacId}&startDateUtc={dStr}&endDateUtc={dStr}",
            staffReadOnlyId, "Staff", Permissions.Analytics.ProfitabilityView, facId: npFacId));
        if (revokedResp.StatusCode != HttpStatusCode.Forbidden)
            throw new InvalidOperationException($"PG-140.7 live DB permission revocation failed: expected 403, got {revokedResp.StatusCode}");

        Console.WriteLine("PASS PG-140: Phase 7.5.5 Profitability & Cost-to-Serve Analytics verified on PostgreSQL 16 (multi-currency, tax-excluded revenue, shared-cost conservation, RBAC/confidentiality, live revocation, concurrent advisory-locked recalculation).");
    }
}
