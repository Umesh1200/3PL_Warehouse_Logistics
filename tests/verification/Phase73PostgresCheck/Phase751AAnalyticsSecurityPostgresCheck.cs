using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;
using Warehouse3PL.Application;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Analytics;
using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Infrastructure;
using Warehouse3PL.Infrastructure.Authentication;
using Warehouse3PL.Infrastructure.Persistence;
using Warehouse3PL.Infrastructure.Persistence.Seed;
using Warehouse3PL.WebApi.Controllers;
using Warehouse3PL.WebApi.Middleware;

/// <summary>
/// PG-135: Phase 7.5.1A Consolidated Analytics Security Foundation Verification on PostgreSQL 16.
/// Exercises real HTTP requests through TestServer + ExceptionHandlingMiddleware + HasPermission +
/// DB-authoritative AnalyticsAuthorization and TransportationAnalyticsAuthorization against PostgreSQL 16.
/// </summary>
public static class Phase751AAnalyticsSecurityPostgresCheck
{
    private sealed class PgHeaderAuthOptions : AuthenticationSchemeOptions { }

    private sealed class PgHeaderAuthHandler : AuthenticationHandler<PgHeaderAuthOptions>
    {
        public PgHeaderAuthHandler(
            IOptionsMonitor<PgHeaderAuthOptions> options,
            ILoggerFactory logger,
            UrlEncoder encoder)
            : base(options, logger, encoder) { }

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-Test-UserId", out var userIdVal) ||
                string.IsNullOrWhiteSpace(userIdVal.ToString()))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, userIdVal.ToString()),
                new("sub", userIdVal.ToString()),
                new(ClaimTypes.Email, Request.Headers["X-Test-Email"].FirstOrDefault() ?? "pg135@test.local")
            };

            if (Request.Headers.TryGetValue("X-Test-UserType", out var ut) && !string.IsNullOrWhiteSpace(ut))
                claims.Add(new Claim("user_type", ut.ToString()));

            if (Request.Headers.TryGetValue("X-Test-Roles", out var roles) && !string.IsNullOrWhiteSpace(roles))
            {
                foreach (var r in roles.ToString().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    claims.Add(new Claim(ClaimTypes.Role, r));
            }

            if (Request.Headers.TryGetValue("X-Test-Perms", out var perms) && !string.IsNullOrWhiteSpace(perms))
            {
                foreach (var p in perms.ToString().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    claims.Add(new Claim("permission", p));
            }

            if (Request.Headers.TryGetValue("X-Test-FacId", out var fid) && !string.IsNullOrWhiteSpace(fid))
                claims.Add(new Claim("facility_id", fid.ToString()));

            if (Request.Headers.TryGetValue("X-Test-TenantId", out var tid) && !string.IsNullOrWhiteSpace(tid))
                claims.Add(new Claim("tenant_id", tid.ToString()));

            var identity = new ClaimsIdentity(claims, "PgTest");
            var principal = new ClaimsPrincipal(identity);
            var ticket = new AuthenticationTicket(principal, "PgTest");
            return Task.FromResult(AuthenticateResult.Success(ticket));
        }
    }

    public static async Task RunAsync(string baseConnectionString)
    {
        Console.WriteLine("\n[Phase 7.5.1A] Running Consolidated Analytics Security Foundation Verification (PG-135)...");
        var adminBuilder = new NpgsqlConnectionStringBuilder(baseConnectionString);
        var testDbName = $"p751a_pg_{Guid.NewGuid():N}"[..24];

        await using (var adminConn = new NpgsqlConnection(adminBuilder.ConnectionString))
        {
            await adminConn.OpenAsync();
            await using var cmd = new NpgsqlCommand($"CREATE DATABASE \"{testDbName}\";", adminConn);
            await cmd.ExecuteNonQueryAsync();
        }

        try
        {
            var testBuilder = new NpgsqlConnectionStringBuilder(baseConnectionString) { Database = testDbName };
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                EnvironmentName = Microsoft.Extensions.Hosting.Environments.Development
            });
            builder.WebHost.UseTestServer();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = testBuilder.ConnectionString,
                ["Jwt:SecretKey"] = "PG135_Test_Secret_Key_Must_Be_At_Least_32_Bytes_Long!"
            });

            builder.Services.AddHttpContextAccessor();
            builder.Services.AddApplicationServices();
            builder.Services.AddInfrastructureServices(builder.Configuration);
            builder.Services.AddScoped<ICurrentUserContext, CurrentUserContext>();
            builder.Services.AddAuthentication(opts =>
                {
                    opts.DefaultScheme = "PgTest";
                    opts.DefaultAuthenticateScheme = "PgTest";
                    opts.DefaultChallengeScheme = "PgTest";
                })
                .AddScheme<PgHeaderAuthOptions, PgHeaderAuthHandler>("PgTest", _ => { });
            builder.Services.AddAuthorization();
            builder.Services.AddControllers()
                .AddApplicationPart(typeof(ControlTowerController).Assembly);

            await using var app = builder.Build();
            app.UseMiddleware<ExceptionHandlingMiddleware>();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapControllers();
            await app.StartAsync();

            Guid facAId, facBId, client1Id, client2Id, itemC1Id, itemC2Id, locAId, locBId, zoneAId, zoneBId;
            Guid superAdminId, staffFacAId, staffMultiFacId, staffSelfOnlyId, staffInvOnlyId, client1UserId, driverUserId;
            Guid ruleFacBId;
            int staffRoleId;

            using (var scope = app.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                await db.Database.MigrateAsync();
                var initializer = scope.ServiceProvider.GetRequiredService<DbInitializer>();
                await initializer.SeedAsync();

                // Verify dedicated SkuVelocityIngest permission seeded for SuperAdmin only
                var superAdminRole = await db.Roles.IgnoreQueryFilters()
                    .Include(r => r.RolePermissions)
                    .FirstAsync(r => r.RoleName == SystemRoles.SuperAdmin);
                if (!superAdminRole.RolePermissions.Any(rp => rp.PermissionKey == Permissions.Analytics.SkuVelocityIngest))
                    throw new InvalidOperationException("PG-135 FAIL: SuperAdmin missing analytics:sku-velocity:ingest.");

                facAId = Guid.NewGuid();
                facBId = Guid.NewGuid();
                client1Id = Guid.NewGuid();
                client2Id = Guid.NewGuid();
                itemC1Id = Guid.NewGuid();
                itemC2Id = Guid.NewGuid();
                locAId = Guid.NewGuid();
                locBId = Guid.NewGuid();

                db.Facilities.AddRange(
                    new Facility { Id = facAId, FacilityCode = "PG135-FA", Name = "PG135 Facility A", IsActive = true, Timezone = "UTC", CountryCode = "US" },
                    new Facility { Id = facBId, FacilityCode = "PG135-FB", Name = "PG135 Facility B", IsActive = true, Timezone = "UTC", CountryCode = "US" });

                db.Clients.AddRange(
                    new Client { Id = client1Id, AccountCode = "PG135-C1", CompanyName = "PG135 Client 1", Currency = "USD", Status = ClientStatus.Active },
                    new Client { Id = client2Id, AccountCode = "PG135-C2", CompanyName = "PG135 Client 2", Currency = "USD", Status = ClientStatus.Active });

                db.ClientFacilityAccesses.AddRange(
                    new ClientFacilityAccess { ClientId = client1Id, FacilityId = facAId, Status = FacilityAccessStatus.Active },
                    new ClientFacilityAccess { ClientId = client2Id, FacilityId = facAId, Status = FacilityAccessStatus.Active },
                    new ClientFacilityAccess { ClientId = client2Id, FacilityId = facBId, Status = FacilityAccessStatus.Active });

                db.Items.AddRange(
                    new Item { Id = itemC1Id, ClientId = client1Id, Sku = "PG135-SKU-1", Description = "PG135 Item 1", Status = ItemStatus.Active, WeightKg = 1m },
                    new Item { Id = itemC2Id, ClientId = client2Id, Sku = "PG135-SKU-2", Description = "PG135 Item 2", Status = ItemStatus.Active, WeightKg = 1m });

                zoneAId = Guid.NewGuid();
                zoneBId = Guid.NewGuid();
                db.WarehouseZones.AddRange(
                    new WarehouseZone { Id = zoneAId, FacilityId = facAId, ZoneCode = "Z-A", Name = "Zone A", ZoneType = WarehouseZoneType.BulkStorage, IsActive = true },
                    new WarehouseZone { Id = zoneBId, FacilityId = facBId, ZoneCode = "Z-B", Name = "Zone B", ZoneType = WarehouseZoneType.BulkStorage, IsActive = true });

                db.Locations.AddRange(
                    new Location { Id = locAId, FacilityId = facAId, ZoneId = zoneAId, LocationCode = "A-01-01", Barcode = "A-01-01", LocationType = LocationType.Bin, IsStorable = true, Status = LocationStatus.Active },
                    new Location { Id = locBId, FacilityId = facBId, ZoneId = zoneBId, LocationCode = "B-01-01", Barcode = "B-01-01", LocationType = LocationType.Bin, IsStorable = true, Status = LocationStatus.Active });

                Role CreateRole(string name, params string[] permNames)
                {
                    var role = new Role { RoleName = name, Description = name };
                    foreach (var pn in permNames)
                    {
                        role.RolePermissions.Add(new RolePermission { PermissionKey = pn, AccessLevel = AccessLevel.Write });
                    }
                    db.Roles.Add(role);
                    return role;
                }

                var staffRole = CreateRole("PG135_StaffAnalytics",
                    Permissions.Analytics.ControlTowerView,
                    Permissions.Analytics.WorkforceView,
                    Permissions.Analytics.InventoryHealthView,
                    Permissions.Analytics.WarehouseHeatmapView,
                    Permissions.Analytics.AbcPolicyManage,
                    Permissions.Analytics.InventoryAgingManage,
                    Permissions.Analytics.WorkforceManageStandards,
                    Permissions.Analytics.SlottingView,
                    Permissions.Analytics.SlottingManage,
                    Permissions.Analytics.TransportationView,
                    Permissions.Analytics.ProfitabilityView,
                    Permissions.Analytics.MonitoringView,
                    Permissions.Analytics.MonitoringManage,
                    Permissions.Analytics.DecisionLaborView,
                    Permissions.Analytics.SkuVelocityIngest);

                var multiFacRole = CreateRole("PG135_MultiFacAnalytics",
                    Permissions.Analytics.ControlTowerView,
                    Permissions.Analytics.WarehouseHeatmapView,
                    Permissions.Analytics.InventoryHealthView,
                    Permissions.Analytics.AbcPolicyManage,
                    Permissions.Analytics.MultiFacilityView,
                    Permissions.Analytics.SkuVelocityIngest);

                var selfRole = CreateRole("PG135_WorkforceSelfOnly", Permissions.Analytics.WorkforceSelfView);
                var invOnlyRole = CreateRole("PG135_InvViewOnly", Permissions.Inventory.View);
                var clientRole = CreateRole("PG135_ClientAnalytics",
                    Permissions.Analytics.ControlTowerView,
                    Permissions.Analytics.InventoryHealthView,
                    Permissions.Analytics.TransportationView,
                    Permissions.Analytics.ProfitabilityView);

                await db.SaveChangesAsync();
                staffRoleId = staffRole.Id;

                User CreateUser(string email, UserType userType, Guid? assignedFac, Guid? assignedClient, int roleId)
                {
                    var u = new User
                    {
                        Id = Guid.NewGuid(),
                        Email = email,
                        PasswordHash = "PG135_HASH",
                        FirstName = "PG135",
                        LastName = userType.ToString(),
                        UserType = userType,
                        AssignedFacilityId = assignedFac,
                        ClientId = assignedClient,
                        Status = UserStatus.Active
                    };
                    u.UserRoles.Add(new UserRole { UserId = u.Id, RoleId = roleId });
                    db.Users.Add(u);
                    return u;
                }

                superAdminId = CreateUser("pg135.super@test.local", UserType.Staff, null, null, superAdminRole.Id).Id;
                staffFacAId = CreateUser("pg135.staffa@test.local", UserType.Staff, facAId, null, staffRole.Id).Id;
                staffMultiFacId = CreateUser("pg135.multifac@test.local", UserType.Staff, facAId, null, multiFacRole.Id).Id;
                staffSelfOnlyId = CreateUser("pg135.self@test.local", UserType.Staff, facAId, null, selfRole.Id).Id;
                staffInvOnlyId = CreateUser("pg135.invonly@test.local", UserType.Staff, facAId, null, invOnlyRole.Id).Id;
                client1UserId = CreateUser("pg135.client1@test.local", UserType.Client, facAId, client1Id, clientRole.Id).Id;
                driverUserId = CreateUser("pg135.driver@test.local", UserType.Driver, null, null, staffRole.Id).Id;

                // Seed multi-facility workforce history for staffSelfOnlyId (FacA & FacB) + FacB monitoring rule for F01/F02/F06
                var sumA = DailyWorkerProductivitySummary.Create(staffSelfOnlyId, facAId, "Picking", DateTime.UtcNow.Date.AddDays(-2), hourlyWageRate: 28.50m);
                sumA.RecordTaskExecution(30, 5, 1, 0, 1800m, 1800m);
                var sumB = DailyWorkerProductivitySummary.Create(staffSelfOnlyId, facBId, "Picking", DateTime.UtcNow.Date.AddDays(-1), hourlyWageRate: 35.00m);
                sumB.RecordTaskExecution(50, 8, 2, 0, 1800m, 1800m);
                db.DailyWorkerProductivitySummaries.AddRange(sumA, sumB);

                ruleFacBId = Guid.NewGuid();
                db.MonitoringRules.Add(new MonitoringRule
                {
                    Id = ruleFacBId, ClientId = client2Id, FacilityId = facBId, Name = "PG135-RuleB",
                    Metric = MonitoringMetric.StockAvailable, Comparison = MonitoringComparison.LessThan,
                    Threshold = 5m, Severity = MonitoringSeverity.High, Enabled = true
                });

                await db.SaveChangesAsync();
            }

            var client = app.GetTestClient();

            HttpRequestMessage Req(
                HttpMethod method, string url,
                Guid? userId, string? userType = null, string? roles = null, string? perms = null,
                Guid? facClaim = null, Guid? tenantClaim = null,
                Guid? headerFac = null, object? body = null)
            {
                var req = new HttpRequestMessage(method, url);
                if (userId.HasValue) req.Headers.Add("X-Test-UserId", userId.Value.ToString());
                if (userType != null) req.Headers.Add("X-Test-UserType", userType);
                if (roles != null) req.Headers.Add("X-Test-Roles", roles);
                if (perms != null) req.Headers.Add("X-Test-Perms", perms);
                if (facClaim.HasValue) req.Headers.Add("X-Test-FacId", facClaim.Value.ToString());
                if (tenantClaim.HasValue) req.Headers.Add("X-Test-TenantId", tenantClaim.Value.ToString());
                if (headerFac.HasValue) req.Headers.Add("X-Facility-Id", headerFac.Value.ToString());
                if (body != null) req.Content = JsonContent.Create(body);
                return req;
            }

            void AssertStatus(HttpResponseMessage resp, HttpStatusCode expected, string label)
            {
                if (resp.StatusCode != expected)
                    throw new InvalidOperationException($"PG-135 FAIL [{label}]: expected {(int)expected} {expected}, got {(int)resp.StatusCode} {resp.StatusCode}.");
            }

            // 1. Anonymous -> 401
            AssertStatus(await client.SendAsync(Req(HttpMethod.Get, $"/api/v1/control-tower/summary?facilityId={facAId}", null)), HttpStatusCode.Unauthorized, "Anon ControlTower");
            AssertStatus(await client.SendAsync(Req(HttpMethod.Get, $"/api/v1/analytics/space-utilization/facility/{facAId}/summary", null)), HttpStatusCode.Unauthorized, "Anon SpaceUtil");
            AssertStatus(await client.SendAsync(Req(HttpMethod.Get, $"/api/v1/analytics/workforce/facility/{facAId}", null)), HttpStatusCode.Unauthorized, "Anon Workforce");
            AssertStatus(await client.SendAsync(Req(HttpMethod.Get, $"/api/v1/analytics/slotting/facility/{facAId}/batches", null)), HttpStatusCode.Unauthorized, "Anon Slotting");
            Console.WriteLine("  [PG-135.1] Anonymous 401 Unauthorized across Tier-3 controllers PASSED.");

            // 2. Forged SuperAdmin claim -> 403
            AssertStatus(await client.SendAsync(Req(
                HttpMethod.Get, $"/api/v1/control-tower/summary?facilityId={facBId}",
                staffFacAId, "Staff", SystemRoles.SuperAdmin, Permissions.Analytics.ControlTowerView, facAId)),
                HttpStatusCode.Forbidden, "Forged SuperAdmin cross-facility");
            Console.WriteLine("  [PG-135.2] Forged SuperAdmin JWT claim rejected (403) PASSED.");

            // 3. Explicit Driver denial -> 403 across Tier-2 and Tier-3
            var driverPerms = string.Join(",", Permissions.Analytics.ControlTowerView, Permissions.Analytics.TransportationView, Permissions.Analytics.InventoryHealthView, Permissions.Analytics.SlottingView);
            AssertStatus(await client.SendAsync(Req(HttpMethod.Get, $"/api/v1/control-tower/summary?facilityId={facAId}", driverUserId, "Driver", null, driverPerms)), HttpStatusCode.Forbidden, "Driver ControlTower");
            AssertStatus(await client.SendAsync(Req(HttpMethod.Get, $"/api/v1/analytics/transportation/carriers/FEDEX/scorecard?facilityId={facAId}&startDateUtc=2026-01-01T00:00:00Z&endDateUtc=2026-01-31T00:00:00Z", driverUserId, "Driver", null, driverPerms)), HttpStatusCode.Forbidden, "Driver Transportation");
            AssertStatus(await client.SendAsync(Req(HttpMethod.Get, $"/api/v1/analytics/slotting/facility/{facAId}/batches", driverUserId, "Driver", null, driverPerms)), HttpStatusCode.Forbidden, "Driver Slotting");
            Console.WriteLine("  [PG-135.3] Explicit Driver denial (403) across Tier-2 and Tier-3 PASSED.");

            // 4. Facility-scoped Staff positive & negative
            var staffPerms = string.Join(",", Permissions.Analytics.ControlTowerView, Permissions.Analytics.InventoryHealthView, Permissions.Analytics.WarehouseHeatmapView, Permissions.Analytics.AbcPolicyManage, Permissions.Analytics.SkuVelocityIngest, Permissions.Analytics.TransportationView);
            AssertStatus(await client.SendAsync(Req(HttpMethod.Get, $"/api/v1/control-tower/summary?facilityId={facAId}", staffFacAId, "Staff", null, staffPerms, facAId)), HttpStatusCode.OK, "StaffFacA own facility ControlTower");
            AssertStatus(await client.SendAsync(Req(HttpMethod.Get, $"/api/v1/control-tower/summary?facilityId={facBId}", staffFacAId, "Staff", null, staffPerms, facAId)), HttpStatusCode.Forbidden, "StaffFacA foreign facility ControlTower");
            AssertStatus(await client.SendAsync(Req(HttpMethod.Get, $"/api/v1/control-tower/summary?facilityId={facAId}", staffFacAId, "Staff", null, staffPerms, facAId, headerFac: facBId)), HttpStatusCode.Forbidden, "StaffFacA header/query conflict");
            AssertStatus(await client.SendAsync(Req(HttpMethod.Post, "/api/v1/analytics/abc-classification/policy", staffFacAId, "Staff", null, staffPerms, facAId,
                body: new UpsertAbcClassificationPolicyRequest { FacilityId = null, ClientId = null, Name = "GlobalAttempt" })), HttpStatusCode.Forbidden, "StaffFacA global ABC policy write");
            Console.WriteLine("  [PG-135.4] Facility-scoped Staff isolation, header consistency & global-write rejection PASSED.");

            // 5. MultiFacilityView read-only vs foreign-facility mutation rejection
            var multiPerms = string.Join(",", Permissions.Analytics.ControlTowerView, Permissions.Analytics.MultiFacilityView, Permissions.Analytics.AbcPolicyManage);
            AssertStatus(await client.SendAsync(Req(HttpMethod.Get, $"/api/v1/control-tower/summary?facilityId={facBId}", staffMultiFacId, "Staff", null, multiPerms, facAId)), HttpStatusCode.OK, "MultiFac read FacB");
            AssertStatus(await client.SendAsync(Req(HttpMethod.Post, $"/api/v1/analytics/abc-classification/facility/{facBId}/calculate-batch", staffMultiFacId, "Staff", null, multiPerms, facAId,
                body: new ExecuteAbcClassificationBatchRequest { FacilityId = facBId })), HttpStatusCode.Forbidden, "MultiFac foreign-facility mutation rejected");
            Console.WriteLine("  [PG-135.5] MultiFacilityView read-only enforcement (200 read, 403 mutation) PASSED.");

            // 6. WorkforceSelfView isolation + F01 SQL facility isolation + F02 wage/cost redaction on real PostgreSQL
            AssertStatus(await client.SendAsync(Req(HttpMethod.Get, $"/api/v1/analytics/workforce/worker/{staffFacAId}", staffSelfOnlyId, "Staff", null, Permissions.Analytics.WorkforceSelfView, facAId)), HttpStatusCode.Forbidden, "WorkforceSelfView other worker rejected");
            var wfStart = Uri.EscapeDataString(DateTime.UtcNow.Date.AddDays(-5).ToString("O"));
            var wfEnd = Uri.EscapeDataString(DateTime.UtcNow.Date.AddDays(1).ToString("O"));
            var selfResp = await client.SendAsync(Req(HttpMethod.Get, $"/api/v1/analytics/workforce/worker/{staffSelfOnlyId}?startDateUtc={wfStart}&endDateUtc={wfEnd}", staffSelfOnlyId, "Staff", null, Permissions.Analytics.WorkforceSelfView, facBId));
            AssertStatus(selfResp, HttpStatusCode.OK, "WorkforceSelfView own worker 200");
            var selfRows = JsonDocument.Parse(await selfResp.Content.ReadAsStringAsync()).RootElement.EnumerateArray().ToList();
            if (selfRows.Count != 1 || selfRows[0].GetProperty("facilityId").GetGuid() != facAId)
                throw new InvalidOperationException($"PG-135 FAIL [F01 SQL facility isolation]: expected 1 FacA row, got {selfRows.Count}.");
            if (selfRows[0].GetProperty("hourlyWageRate").ValueKind != JsonValueKind.Null ||
                selfRows[0].GetProperty("totalLaborCost").ValueKind != JsonValueKind.Null)
                throw new InvalidOperationException("PG-135 FAIL [F02 wage/cost confidentiality]: restricted cost fields must be JSON null.");
            Console.WriteLine("  [PG-135.6] WorkforceSelfView isolation, F01 SQL facility scoping & F02 cost redaction PASSED.");

            // 6b. F03 Foreign ZoneId on labor standards rejected on PostgreSQL
            var badZoneStd = new CreateLaborStandardProfileRequest(WarehouseLaborActivityType.Picking, "Picking", 10m, FacilityId: facAId, ZoneId: zoneBId);
            AssertStatus(await client.SendAsync(Req(HttpMethod.Post, "/api/v1/analytics/workforce/standards", staffFacAId, "Staff", null, Permissions.Analytics.WorkforceManageStandards, facAId, body: badZoneStd)), HttpStatusCode.Forbidden, "F03 foreign ZoneId rejected");
            Console.WriteLine("  [PG-135.6b] F03 Labor standard foreign ZoneId rejection PASSED.");

            // 7. Dedicated analytics:sku-velocity:ingest & resource ownership
            var moveReqValid = new ProcessInventoryMovementEventRequest
            {
                EventId = Guid.NewGuid(),
                SequenceNumber = 1,
                FacilityId = facAId,
                ClientId = client1Id,
                ItemId = itemC1Id,
                Sku = "PG135-SKU-1",
                EventType = InventoryMovementEventType.OutboundPick,
                Quantity = 5m,
                TimestampUtc = DateTime.UtcNow,
                SourceLocationId = locAId,
                UnitCost = 10m,
                ReferenceNumber = "REF-1",
                IsCanonicalDemand = true
            };
            AssertStatus(await client.SendAsync(Req(HttpMethod.Post, "/api/v1/analytics/sku-velocity/movement-events", staffInvOnlyId, "Staff", null, Permissions.Inventory.View, facAId, body: moveReqValid)), HttpStatusCode.Forbidden, "Inventory.View cannot ingest movement events");

            var moveReqCrossItem = moveReqValid with { EventId = Guid.NewGuid(), ItemId = itemC2Id };
            AssertStatus(await client.SendAsync(Req(HttpMethod.Post, "/api/v1/analytics/sku-velocity/movement-events", staffFacAId, "Staff", null, staffPerms, facAId, body: moveReqCrossItem)), HttpStatusCode.Forbidden, "Cross-client Item rejected on movement ingest");

            var moveReqCrossLoc = moveReqValid with { EventId = Guid.NewGuid(), SourceLocationId = locBId };
            AssertStatus(await client.SendAsync(Req(HttpMethod.Post, "/api/v1/analytics/sku-velocity/movement-events", staffFacAId, "Staff", null, staffPerms, facAId, body: moveReqCrossLoc)), HttpStatusCode.Forbidden, "Cross-facility Location rejected on movement ingest");

            var moveReqBadSku = moveReqValid with { EventId = Guid.NewGuid(), Sku = "FORGED-SKU" };
            AssertStatus(await client.SendAsync(Req(HttpMethod.Post, "/api/v1/analytics/sku-velocity/movement-events", staffFacAId, "Staff", null, staffPerms, facAId, body: moveReqBadSku)), HttpStatusCode.Forbidden, "F04 conflicting SKU rejected");

            var moveReqBadZone = moveReqValid with { EventId = Guid.NewGuid(), ZoneId = zoneBId };
            AssertStatus(await client.SendAsync(Req(HttpMethod.Post, "/api/v1/analytics/sku-velocity/movement-events", staffFacAId, "Staff", null, staffPerms, facAId, body: moveReqBadZone)), HttpStatusCode.Forbidden, "F04 foreign ZoneId rejected");

            AssertStatus(await client.SendAsync(Req(HttpMethod.Post, "/api/v1/analytics/sku-velocity/movement-events", staffFacAId, "Staff", null, staffPerms, facAId, body: moveReqValid)), HttpStatusCode.Accepted, "Authorized Staff movement ingest 202");
            Console.WriteLine("  [PG-135.7] Dedicated analytics:sku-velocity:ingest & F04 resource integrity (SKU/Zone/Location) PASSED.");

            // 7b. F06 Conflicting X-Tenant-Id / X-Client-Id with omitted clientId & cross-facility Monitoring mutation
            var conflictReq = Req(HttpMethod.Get, $"/api/v1/analytics/inventory-health/facility/{facAId}/unified-dashboard", superAdminId, "Staff", SystemRoles.SuperAdmin, Permissions.Analytics.InventoryHealthView);
            conflictReq.Headers.Add("X-Tenant-Id", client1Id.ToString());
            conflictReq.Headers.Add("X-Client-Id", client2Id.ToString());
            AssertStatus(await client.SendAsync(conflictReq), HttpStatusCode.Forbidden, "F06 conflicting X-Tenant-Id/X-Client-Id with omitted clientId");
            AssertStatus(await client.SendAsync(Req(HttpMethod.Put, $"/api/v1/analytics/monitoring/rules/{ruleFacBId}/enabled", staffFacAId, "Staff", null, Permissions.Analytics.MonitoringManage, facAId, body: false)), HttpStatusCode.Forbidden, "F06 cross-facility monitoring rule toggle rejected");
            Console.WriteLine("  [PG-135.7b] F06 Header conflict reconciliation & cross-facility monitoring mutation rejection PASSED.");

            // 7c. Residual F04-R01, F06-R01 & F06-R02 checks on real PostgreSQL 16
            // F04-R01: SuperAdmin movement ingest for (client1Id, facBId) with no active ClientFacilityAccess -> 403; OutboundAllocation IsCanonicalDemand=true -> 400; HTTP provenance prefix persisted
            AssertStatus(await client.SendAsync(Req(HttpMethod.Post, "/api/v1/analytics/sku-velocity/movement-events", superAdminId, "Staff", SystemRoles.SuperAdmin, Permissions.Analytics.SkuVelocityIngest,
                body: moveReqValid with { EventId = Guid.NewGuid(), FacilityId = facBId, SourceLocationId = null })), HttpStatusCode.Forbidden, "F04-R01 SuperAdmin inactive ClientFacilityAccess rejected");
            AssertStatus(await client.SendAsync(Req(HttpMethod.Post, "/api/v1/analytics/sku-velocity/movement-events", staffFacAId, "Staff", null, staffPerms, facAId,
                body: moveReqValid with { EventId = Guid.NewGuid(), EventType = InventoryMovementEventType.OutboundAllocation, IsCanonicalDemand = true })), HttpStatusCode.BadRequest, "F04-R01 OutboundAllocation canonical demand rejected");
            using (var scope = app.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var persistedMove = await db.InventoryMovementEventLogs.IgnoreQueryFilters().FirstAsync(x => x.EventId == moveReqValid.EventId);
                if (persistedMove.ReferenceNumber != "EXT-HTTP:REF-1")
                    throw new InvalidOperationException($"PG-135 FAIL [F04-R01 provenance]: expected 'EXT-HTTP:REF-1', got '{persistedMove.ReferenceNumber}'.");
            }

            // F06-R01: Staff with effective Client1 scope (query or X-Client-Id header) cannot query Client2 item on multi-window velocity or lot aging
            var hdrCrossItemReq = Req(HttpMethod.Get, $"/api/v1/analytics/sku-velocity/facility/{facAId}/sku/{itemC2Id}/multi-window", staffFacAId, "Staff", null, staffPerms, facAId);
            hdrCrossItemReq.Headers.Add("X-Client-Id", client1Id.ToString());
            AssertStatus(await client.SendAsync(hdrCrossItemReq), HttpStatusCode.Forbidden, "F06-R01 Staff X-Client-Id=Client1 requesting Client2 item multi-window rejected");
            AssertStatus(await client.SendAsync(Req(HttpMethod.Get, $"/api/v1/analytics/inventory-aging/facility/{facAId}/sku/{itemC2Id}/lots?clientId={client1Id}", staffFacAId, "Staff", null, staffPerms, facAId)), HttpStatusCode.Forbidden, "F06-R01 Staff ?clientId=Client1 requesting Client2 item lots rejected");
            AssertStatus(await client.SendAsync(Req(HttpMethod.Get, $"/api/v1/analytics/sku-velocity/facility/{facAId}/sku/{itemC1Id}/multi-window?clientId={client1Id}", staffFacAId, "Staff", null, staffPerms, facAId)), HttpStatusCode.OK, "F06-R01 Staff matching client multi-window 200");

            // F06-R02: Client-specific ABC policy rejected on null-client and mismatching-client batch runs; allowed on matching-client run
            Guid pgClient1PolicyId;
            using (var scope = app.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var c1Pol = AbcClassificationPolicy.Create("PG135 Client1 Policy", facilityId: facAId, clientId: client1Id);
                db.AbcClassificationPolicies.Add(c1Pol);
                await db.SaveChangesAsync();
                pgClient1PolicyId = c1Pol.Id;
            }
            AssertStatus(await client.SendAsync(Req(HttpMethod.Post, $"/api/v1/analytics/abc-classification/facility/{facAId}/calculate-batch", staffFacAId, "Staff", null, staffPerms, facAId,
                body: new ExecuteAbcClassificationBatchRequest { FacilityId = facAId, ClientId = null, PolicyId = pgClient1PolicyId })), HttpStatusCode.Forbidden, "F06-R02 client-specific ABC policy with null ClientId rejected");
            AssertStatus(await client.SendAsync(Req(HttpMethod.Post, $"/api/v1/analytics/abc-classification/facility/{facAId}/calculate-batch", staffFacAId, "Staff", null, staffPerms, facAId,
                body: new ExecuteAbcClassificationBatchRequest { FacilityId = facAId, ClientId = client2Id, PolicyId = pgClient1PolicyId })), HttpStatusCode.Forbidden, "F06-R02 client-specific ABC policy with mismatching ClientId rejected");
            AssertStatus(await client.SendAsync(Req(HttpMethod.Post, $"/api/v1/analytics/abc-classification/facility/{facAId}/calculate-batch", staffFacAId, "Staff", null, staffPerms, facAId,
                body: new ExecuteAbcClassificationBatchRequest { FacilityId = facAId, ClientId = client1Id, PolicyId = pgClient1PolicyId })), HttpStatusCode.OK, "F06-R02 client-specific ABC policy with matching ClientId 200");
            Console.WriteLine("  [PG-135.7c] Residual F04-R01 provenance/CFA, F06-R01 effective client propagation & F06-R02 ABC policy compatibility PASSED.");

            // 8. Client scope, cross-tenant rejection & live ClientFacilityAccess revocation
            var clientPerms = string.Join(",", Permissions.Analytics.ControlTowerView, Permissions.Analytics.InventoryHealthView, Permissions.Analytics.TransportationView);
            AssertStatus(await client.SendAsync(Req(HttpMethod.Get, $"/api/v1/analytics/inventory-health/facility/{facAId}/unified-dashboard?clientId={client1Id}", client1UserId, "Client", null, clientPerms, facAId, client1Id)), HttpStatusCode.OK, "Client1 own facility/tenant");
            AssertStatus(await client.SendAsync(Req(HttpMethod.Get, $"/api/v1/analytics/inventory-health/facility/{facAId}/unified-dashboard?clientId={client2Id}", client1UserId, "Client", null, clientPerms, facAId, client1Id)), HttpStatusCode.Forbidden, "Client1 cross-tenant rejected");
            AssertStatus(await client.SendAsync(Req(HttpMethod.Get, $"/api/v1/analytics/inventory-health/facility/{facBId}/unified-dashboard?clientId={client1Id}", client1UserId, "Client", null, clientPerms, facAId, client1Id)), HttpStatusCode.Forbidden, "Client1 unauthorized facility rejected");

            using (var scope = app.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var cfa = await db.ClientFacilityAccesses.IgnoreQueryFilters().FirstAsync(x => x.ClientId == client1Id && x.FacilityId == facAId);
                cfa.Status = FacilityAccessStatus.Revoked;
                cfa.RevokedAtUtc = DateTime.UtcNow;
                await db.SaveChangesAsync();
            }

            AssertStatus(await client.SendAsync(Req(HttpMethod.Get, $"/api/v1/control-tower/summary?facilityId={facAId}&clientId={client1Id}", client1UserId, "Client", null, clientPerms, facAId, client1Id)), HttpStatusCode.Forbidden, "Client1 revoked ClientFacilityAccess immediately rejected");
            AssertStatus(await client.SendAsync(Req(HttpMethod.Get, $"/api/v1/analytics/transportation/carriers/FEDEX/scorecard?facilityId={facAId}&clientId={client1Id}&startDateUtc=2026-01-01T00:00:00Z&endDateUtc=2026-01-31T00:00:00Z", client1UserId, "Client", null, clientPerms, facAId, client1Id)), HttpStatusCode.Forbidden, "Client1 revoked ClientFacilityAccess rejected on Tier-2");
            Console.WriteLine("  [PG-135.8] Live ClientFacilityAccess revocation on Tier-2 and Tier-3 PASSED.");

            // 9. Live DB permission revocation & user deactivation with existing JWT claims
            using (var scope = app.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var rps = await db.RolePermissions.IgnoreQueryFilters()
                    .Where(rp => rp.RoleId == staffRoleId &&
                                 (rp.PermissionKey == Permissions.Analytics.ControlTowerView ||
                                  rp.PermissionKey == Permissions.Analytics.TransportationView))
                    .ToListAsync();
                db.RolePermissions.RemoveRange(rps);
                await db.SaveChangesAsync();
            }

            AssertStatus(await client.SendAsync(Req(HttpMethod.Get, $"/api/v1/control-tower/summary?facilityId={facAId}", staffFacAId, "Staff", null, staffPerms, facAId)), HttpStatusCode.Forbidden, "Live DB permission revocation on Tier-3");
            AssertStatus(await client.SendAsync(Req(HttpMethod.Get, $"/api/v1/analytics/transportation/carriers/FEDEX/scorecard?facilityId={facAId}&startDateUtc=2026-01-01T00:00:00Z&endDateUtc=2026-01-31T00:00:00Z", staffFacAId, "Staff", null, staffPerms, facAId)), HttpStatusCode.Forbidden, "Live DB permission revocation on Tier-2");

            using (var scope = app.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var user = await db.Users.IgnoreQueryFilters().FirstAsync(u => u.Id == staffMultiFacId);
                user.Status = UserStatus.Inactive;
                await db.SaveChangesAsync();
            }

            var deactivatedResp = await client.SendAsync(Req(HttpMethod.Get, $"/api/v1/control-tower/summary?facilityId={facAId}", staffMultiFacId, "Staff", null, multiPerms, facAId));
            if (deactivatedResp.StatusCode != HttpStatusCode.Unauthorized && deactivatedResp.StatusCode != HttpStatusCode.Forbidden)
                throw new InvalidOperationException($"PG-135 FAIL [Deactivated user]: expected 401/403, got {(int)deactivatedResp.StatusCode}.");

            Console.WriteLine("  [PG-135.9] Live DB permission revocation & user deactivation PASSED.");
            Console.WriteLine("  [PG-135] ALL Phase 7.5.1A Consolidated Analytics Security PostgreSQL Checks PASSED!");
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await using var adminConn = new NpgsqlConnection(adminBuilder.ConnectionString);
            await adminConn.OpenAsync();
            await using var terminate = new NpgsqlCommand(
                $"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{testDbName}' AND pid <> pg_backend_pid();", adminConn);
            await terminate.ExecuteNonQueryAsync();
            await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{testDbName}\";", adminConn);
            await drop.ExecuteNonQueryAsync();
        }
    }
}
