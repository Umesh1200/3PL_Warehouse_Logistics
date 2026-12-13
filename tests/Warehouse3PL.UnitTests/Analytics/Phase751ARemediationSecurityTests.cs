using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Analytics;
using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Infrastructure.Authentication;
using Warehouse3PL.Infrastructure.Authorization;
using Warehouse3PL.Infrastructure.Persistence;
using Warehouse3PL.Infrastructure.Persistence.Interceptors;
using Warehouse3PL.Infrastructure.Services;
using Warehouse3PL.Infrastructure.Services.Analytics;
using Warehouse3PL.WebApi.Controllers;
using Warehouse3PL.WebApi.Middleware;

namespace Warehouse3PL.UnitTests.Analytics;

/// <summary>
/// Phase 7.5.1A Consolidated Security Acceptance Remediation (P751A-F01 through P751A-F06)
/// End-to-end HTTP-boundary &amp; reflection verification suite.
/// </summary>
public sealed class Phase751ARemediationSecurityTests
{
    private sealed class TestHeaderAuthOptions : AuthenticationSchemeOptions { }

    private sealed class TestHeaderAuthHandler(
        IOptionsMonitor<TestHeaderAuthOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<TestHeaderAuthOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-Test-UserId", out var uid) || string.IsNullOrWhiteSpace(uid))
                return Task.FromResult(AuthenticateResult.NoResult());

            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, uid.ToString()),
                new("sub", uid.ToString()),
                new(ClaimTypes.Email, "remed@p751a.local")
            };
            if (Request.Headers.TryGetValue("X-Test-UserType", out var ut) && !string.IsNullOrWhiteSpace(ut))
                claims.Add(new Claim("user_type", ut.ToString()));
            if (Request.Headers.TryGetValue("X-Test-Roles", out var roles) && !string.IsNullOrWhiteSpace(roles))
                foreach (var r in roles.ToString().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    claims.Add(new Claim(ClaimTypes.Role, r));
            if (Request.Headers.TryGetValue("X-Test-Perms", out var perms) && !string.IsNullOrWhiteSpace(perms))
                foreach (var p in perms.ToString().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    claims.Add(new Claim("permission", p));
            if (Request.Headers.TryGetValue("X-Test-FacId", out var fid) && !string.IsNullOrWhiteSpace(fid))
                claims.Add(new Claim("facility_id", fid.ToString()));
            if (Request.Headers.TryGetValue("X-Test-TenantId", out var tid) && !string.IsNullOrWhiteSpace(tid))
                claims.Add(new Claim("tenant_id", tid.ToString()));

            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(new ClaimsIdentity(claims, "RemedTest")), "RemedTest")));
        }
    }

    private sealed class TestTenantProvider : ITenantProvider
    {
        public Guid? TenantId { get; private set; }
        public bool HasTenant => TenantId.HasValue;
        public bool BypassTenantFilter { get; set; } = true;
        public void SetTenantId(Guid tenantId) => TenantId = tenantId;
    }

    private sealed class Harness : IAsyncDisposable
    {
        public WebApplication App { get; }
        public HttpClient Client { get; }

        public Guid FacAId { get; } = Guid.NewGuid();
        public Guid FacBId { get; } = Guid.NewGuid();
        public Guid ZoneA1Id { get; } = Guid.NewGuid();
        public Guid ZoneA2Id { get; } = Guid.NewGuid();
        public Guid ZoneB1Id { get; } = Guid.NewGuid();
        public Guid LocA1Id { get; } = Guid.NewGuid();
        public Guid Client1Id { get; } = Guid.NewGuid();
        public Guid Client2Id { get; } = Guid.NewGuid();
        public Guid ItemC1Id { get; } = Guid.NewGuid();

        public Guid SuperAdminId { get; } = Guid.NewGuid();
        public Guid StaffFacANoCostId { get; } = Guid.NewGuid();
        public Guid StaffFacAWithCostId { get; } = Guid.NewGuid();
        public Guid StaffMultiFacId { get; } = Guid.NewGuid();
        public Guid WorkerSelfId { get; } = Guid.NewGuid();

        public Guid RuleFacAId { get; } = Guid.NewGuid();
        public Guid RuleFacBId { get; } = Guid.NewGuid();
        public Guid AlertFacAId { get; } = Guid.NewGuid();
        public Guid AlertFacBId { get; } = Guid.NewGuid();

        public DateTime TodayUtc { get; } = DateTime.UtcNow.Date;

        private Harness(WebApplication app)
        {
            App = app;
            Client = app.GetTestClient();
        }

        public static async Task<Harness> CreateAsync()
        {
            var dbName = $"P751ARemed_{Guid.NewGuid():N}";
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();

            builder.Services.AddHttpContextAccessor();
            builder.Services.AddSingleton<IDateTimeProvider, DateTimeProvider>();
            builder.Services.AddScoped<ICurrentUserContext, CurrentUserContext>();
            builder.Services.AddScoped<ITenantProvider, TestTenantProvider>();
            builder.Services.AddScoped<AuditableEntityInterceptor>();
            builder.Services.AddDbContext<ApplicationDbContext>(o => o.UseInMemoryDatabase(dbName));
            builder.Services.AddScoped<IApplicationDbContext>(sp => sp.GetRequiredService<ApplicationDbContext>());

            builder.Services.AddScoped<PartnerMasterAuthorization>();
            builder.Services.AddScoped<PolicyMasterAuthorization>();
            builder.Services.AddScoped<AnalyticsAuthorization>();
            builder.Services.AddScoped<TransportationAnalyticsAuthorization>();
            builder.Services.AddScoped<IAnalyticsQueryService, AnalyticsQueryService>();
            builder.Services.AddScoped<IAnalyticsProjectionService, AnalyticsProjectionService>();
            builder.Services.AddScoped<ITransportationProjectionService, TransportationProjectionService>();
            builder.Services.AddScoped<IDelayAttributionService, DelayAttributionService>();
            builder.Services.AddScoped<IClaimsReadinessService, ClaimsReadinessService>();
            builder.Services.AddScoped<ICarrierScorecardService, CarrierScorecardService>();
            builder.Services.AddSingleton<IFxRateProvider>(sp => new FxRateProvider(sp.GetService<IServiceScopeFactory>()));
            builder.Services.AddScoped<IFreightReconciliationService, FreightReconciliationService>();
            builder.Services.AddScoped<IFreightCostVarianceService, FreightCostVarianceService>();
            builder.Services.AddScoped<IProfitabilityIntelligenceService, ProfitabilityIntelligenceService>();
            builder.Services.AddScoped<IDecisionIntelligenceService, DecisionIntelligenceService>();
            builder.Services.AddScoped<MonitoringService>();
            builder.Services.AddScoped<IMonitoringService>(sp => sp.GetRequiredService<MonitoringService>());
            builder.Services.AddScoped<ISlottingOptimizationService, SlottingOptimizationService>();
            builder.Services.AddScoped<IRelocationRecommendationService, RelocationRecommendationService>();
            builder.Services.AddScoped<IPolicyMasterService, Warehouse3PL.Application.Common.Services.PolicyMasterService>();
            builder.Services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
            builder.Services.AddScoped<IAuthorizationHandler, PermissionAuthorizationHandler>();

            builder.Services.AddAuthentication("RemedTest")
                .AddScheme<TestHeaderAuthOptions, TestHeaderAuthHandler>("RemedTest", _ => { });
            builder.Services.AddAuthorization();
            builder.Services.AddControllers().AddApplicationPart(typeof(WorkforceAnalyticsController).Assembly);

            var app = builder.Build();
            app.UseMiddleware<ExceptionHandlingMiddleware>();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapControllers();
            await app.StartAsync();

            var h = new Harness(app);
            await h.SeedAsync();
            return h;
        }

        private async Task SeedAsync()
        {
            using var scope = App.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

            db.Facilities.AddRange(
                new Facility { Id = FacAId, FacilityCode = "FA", Name = "Facility A", CountryCode = "US", Timezone = "UTC", IsActive = true },
                new Facility { Id = FacBId, FacilityCode = "FB", Name = "Facility B", CountryCode = "US", Timezone = "UTC", IsActive = true });

            db.WarehouseZones.AddRange(
                new WarehouseZone { Id = ZoneA1Id, FacilityId = FacAId, ZoneCode = "ZA1", Name = "Zone A1", ZoneType = WarehouseZoneType.BulkStorage, IsActive = true },
                new WarehouseZone { Id = ZoneA2Id, FacilityId = FacAId, ZoneCode = "ZA2", Name = "Zone A2", ZoneType = WarehouseZoneType.BulkStorage, IsActive = true },
                new WarehouseZone { Id = ZoneB1Id, FacilityId = FacBId, ZoneCode = "ZB1", Name = "Zone B1", ZoneType = WarehouseZoneType.BulkStorage, IsActive = true });

            db.Locations.Add(new Location
            {
                Id = LocA1Id, FacilityId = FacAId, ZoneId = ZoneA1Id,
                LocationCode = "A1-01", Barcode = "A1-01", LocationType = LocationType.Bin, IsStorable = true, Status = LocationStatus.Active
            });

            db.Clients.AddRange(
                new Client { Id = Client1Id, AccountCode = "C1", CompanyName = "Client 1", Currency = "USD", Status = ClientStatus.Active },
                new Client { Id = Client2Id, AccountCode = "C2", CompanyName = "Client 2", Currency = "USD", Status = ClientStatus.Active });

            db.ClientFacilityAccesses.AddRange(
                new ClientFacilityAccess { ClientId = Client1Id, FacilityId = FacAId, Status = FacilityAccessStatus.Active },
                new ClientFacilityAccess { ClientId = Client2Id, FacilityId = FacAId, Status = FacilityAccessStatus.Active },
                new ClientFacilityAccess { ClientId = Client2Id, FacilityId = FacBId, Status = FacilityAccessStatus.Active });

            db.Items.Add(new Item
            {
                Id = ItemC1Id, ClientId = Client1Id, Sku = "SKU-AUTH-01", Description = "Authorized SKU", Status = ItemStatus.Active, WeightKg = 1m
            });

            int rid = 200;
            long rpid = 2000;
            Role MakeRole(string name, params string[] perms)
            {
                var r = new Role { Id = rid++, RoleName = name, Description = name };
                foreach (var p in perms) r.RolePermissions.Add(new RolePermission { Id = rpid++, RoleId = r.Id, PermissionKey = p, AccessLevel = AccessLevel.Write });
                db.Roles.Add(r);
                return r;
            }

            var superRole = MakeRole(SystemRoles.SuperAdmin, Permissions.GetAllPermissions().ToArray());
            var staffNoCostRole = MakeRole("StaffNoCost",
                Permissions.Analytics.WorkforceView,
                Permissions.Analytics.WorkforceManageStandards,
                Permissions.Analytics.SkuVelocityIngest,
                Permissions.Analytics.InventoryHealthView,
                Permissions.Analytics.AbcPolicyManage,
                Permissions.Analytics.MonitoringView,
                Permissions.Analytics.MonitoringManage);
            var staffWithCostRole = MakeRole("StaffWithCost",
                Permissions.Analytics.WorkforceView,
                Permissions.Analytics.WorkforceCostView);
            var multiFacRole = MakeRole("MultiFac",
                Permissions.Analytics.WorkforceView,
                Permissions.Analytics.WorkforceCostView,
                Permissions.Analytics.MultiFacilityView,
                Permissions.Analytics.MonitoringView,
                Permissions.Analytics.MonitoringManage);
            var selfRole = MakeRole("SelfOnly", Permissions.Analytics.WorkforceSelfView);

            void AddUser(Guid id, string email, Guid? facId, int roleId)
            {
                var u = new User
                {
                    Id = id, Email = email, PasswordHash = "H", FirstName = "F", LastName = "L",
                    UserType = UserType.Staff, AssignedFacilityId = facId, Status = UserStatus.Active
                };
                u.UserRoles.Add(new UserRole { UserId = id, RoleId = roleId });
                db.Users.Add(u);
            }

            AddUser(SuperAdminId, "sa@remed.local", null, superRole.Id);
            AddUser(StaffFacANoCostId, "nocost@remed.local", FacAId, staffNoCostRole.Id);
            AddUser(StaffFacAWithCostId, "withcost@remed.local", FacAId, staffWithCostRole.Id);
            AddUser(StaffMultiFacId, "multi@remed.local", FacAId, multiFacRole.Id);
            AddUser(WorkerSelfId, "worker@remed.local", FacAId, selfRole.Id);

            // Seed multi-facility historical records for WorkerSelfId in BOTH FacA and FacB!
            // Day -2 in FacA (first chronologically), Day -1 in FacB (second chronologically), Today in FacA and FacB
            var sumA = DailyWorkerProductivitySummary.Create(WorkerSelfId, FacAId, "Picking", TodayUtc.AddDays(-2), hourlyWageRate: 25.00m);
            sumA.RecordTaskExecution(40, 8, 2, 0, 1800m, 1800m, hourlyWageRate: 25.00m, currencyCode: "USD");
            var sumB = DailyWorkerProductivitySummary.Create(WorkerSelfId, FacBId, "Picking", TodayUtc.AddDays(-1), hourlyWageRate: 30.00m);
            sumB.RecordTaskExecution(60, 12, 3, 0, 1800m, 1800m, hourlyWageRate: 30.00m, currencyCode: "USD");
            var sumTodayA = DailyWorkerProductivitySummary.Create(WorkerSelfId, FacAId, "Picking", TodayUtc, hourlyWageRate: 25.00m);
            sumTodayA.RecordTaskExecution(50, 10, 2, 0, 3600m, 3600m, hourlyWageRate: 25.00m, currencyCode: "USD");
            db.DailyWorkerProductivitySummaries.AddRange(sumA, sumB, sumTodayA);

            var logA = WorkerTaskExecutionLog.Create(
                Guid.NewGuid(), WarehouseLaborActivityType.Picking, WorkerSelfId, FacAId, "Picking",
                20, 4, 1, 0, TodayUtc.AddHours(1), TodayUtc.AddHours(2), 3600m, hourlyWageRate: 25.00m, zoneId: ZoneA1Id, currencyCode: "USD");
            var logB = WorkerTaskExecutionLog.Create(
                Guid.NewGuid(), WarehouseLaborActivityType.Picking, WorkerSelfId, FacBId, "Picking",
                30, 6, 1, 0, TodayUtc.AddHours(-3), TodayUtc.AddHours(-2), 3600m, hourlyWageRate: 30.00m, zoneId: ZoneB1Id, currencyCode: "USD");
            db.WorkerTaskExecutionLogs.AddRange(logA, logB);

            var idleA = WorkerIdleIntervalRecord.Create(WorkerSelfId, FacAId, "Picking", TodayUtc.AddHours(2), TodayUtc.AddHours(2).AddMinutes(15), LaborIdleTimeReason.WaitingForTask);
            var idleB = WorkerIdleIntervalRecord.Create(WorkerSelfId, FacBId, "Picking", TodayUtc.AddHours(-2), TodayUtc.AddHours(-2).AddMinutes(20), LaborIdleTimeReason.WaitingForTask);
            db.WorkerIdleIntervalRecords.AddRange(idleA, idleB);

            // Seed Monitoring rules & alerts in FacA and FacB
            db.MonitoringRules.AddRange(
                new MonitoringRule { Id = RuleFacAId, ClientId = Client1Id, FacilityId = FacAId, Name = "RuleA", Metric = MonitoringMetric.StockAvailable, Comparison = MonitoringComparison.LessThan, Threshold = 10, Severity = MonitoringSeverity.High, Enabled = true },
                new MonitoringRule { Id = RuleFacBId, ClientId = Client2Id, FacilityId = FacBId, Name = "RuleB", Metric = MonitoringMetric.StockAvailable, Comparison = MonitoringComparison.LessThan, Threshold = 10, Severity = MonitoringSeverity.High, Enabled = true });

            db.MonitoringAlerts.AddRange(
                new MonitoringAlert { Id = AlertFacAId, RuleId = RuleFacAId, ClientId = Client1Id, FacilityId = FacAId, EvidenceKey = "kA", Status = MonitoringAlertStatus.Active, Severity = MonitoringSeverity.High, FirstObservedAtUtc = TodayUtc, LastObservedAtUtc = TodayUtc },
                new MonitoringAlert { Id = AlertFacBId, RuleId = RuleFacBId, ClientId = Client2Id, FacilityId = FacBId, EvidenceKey = "kB", Status = MonitoringAlertStatus.Active, Severity = MonitoringSeverity.High, FirstObservedAtUtc = TodayUtc, LastObservedAtUtc = TodayUtc });

            await db.SaveChangesAsync();
        }

        public HttpRequestMessage Req(
            HttpMethod method, string url, Guid userId, string? roles = null, string? perms = null,
            Guid? jwtFac = null, string? rawHeaderFac = null, string? rawHeaderTenant = null, string? rawHeaderClient = null,
            object? body = null)
        {
            var req = new HttpRequestMessage(method, url);
            req.Headers.Add("X-Test-UserId", userId.ToString());
            req.Headers.Add("X-Test-UserType", "Staff");
            if (roles != null) req.Headers.Add("X-Test-Roles", roles);
            if (perms != null) req.Headers.Add("X-Test-Perms", perms);
            if (jwtFac.HasValue) req.Headers.Add("X-Test-FacId", jwtFac.Value.ToString());
            if (rawHeaderFac != null) req.Headers.Add("X-Facility-Id", rawHeaderFac);
            if (rawHeaderTenant != null) req.Headers.Add("X-Tenant-Id", rawHeaderTenant);
            if (rawHeaderClient != null) req.Headers.Add("X-Client-Id", rawHeaderClient);
            if (body != null) req.Content = JsonContent.Create(body);
            return req;
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await App.DisposeAsync();
        }
    }

    [Fact]
    public async Task P751A_F01_WorkforceFacilityScope_IsolatesMultiFacilityHistoryInSql_AndIgnoresStaleJwtFacility()
    {
        await using var h = await Harness.CreateAsync();
        var start = h.TodayUtc.AddDays(-5).ToString("O");
        var end = h.TodayUtc.AddDays(1).ToString("O");

        // 1. StaffFacA (even with STALE JWT facility_id=FacB!) MUST only see FacA rows across productivity, task-logs, and idle-intervals
        var prodResp = await h.Client.SendAsync(h.Req(HttpMethod.Get,
            $"/api/v1/analytics/workforce/worker/{h.WorkerSelfId}?startDateUtc={Uri.EscapeDataString(start)}&endDateUtc={Uri.EscapeDataString(end)}",
            h.StaffFacANoCostId, perms: Permissions.Analytics.WorkforceView, jwtFac: h.FacBId));
        Assert.Equal(HttpStatusCode.OK, prodResp.StatusCode);
        var prodDoc = JsonDocument.Parse(await prodResp.Content.ReadAsStringAsync());
        var prodRows = prodDoc.RootElement.EnumerateArray().ToList();
        Assert.Equal(2, prodRows.Count); // Only FacA rows (Day -2 and Today), NOT FacB (Day -1)!
        Assert.All(prodRows, r => Assert.Equal(h.FacAId, r.GetProperty("facilityId").GetGuid()));

        var logResp = await h.Client.SendAsync(h.Req(HttpMethod.Get,
            $"/api/v1/analytics/workforce/worker/{h.WorkerSelfId}/task-logs?startDateUtc={Uri.EscapeDataString(start)}&endDateUtc={Uri.EscapeDataString(end)}",
            h.StaffFacANoCostId, perms: Permissions.Analytics.WorkforceView, jwtFac: h.FacBId));
        Assert.Equal(HttpStatusCode.OK, logResp.StatusCode);
        var logRows = JsonDocument.Parse(await logResp.Content.ReadAsStringAsync()).RootElement.EnumerateArray().ToList();
        Assert.Single(logRows);
        Assert.Equal(h.FacAId, logRows[0].GetProperty("facilityId").GetGuid());

        var idleResp = await h.Client.SendAsync(h.Req(HttpMethod.Get,
            $"/api/v1/analytics/workforce/worker/{h.WorkerSelfId}/idle-intervals?startDateUtc={Uri.EscapeDataString(start)}&endDateUtc={Uri.EscapeDataString(end)}",
            h.StaffFacANoCostId, perms: Permissions.Analytics.WorkforceView, jwtFac: h.FacBId));
        Assert.Equal(HttpStatusCode.OK, idleResp.StatusCode);
        var idleRows = JsonDocument.Parse(await idleResp.Content.ReadAsStringAsync()).RootElement.EnumerateArray().ToList();
        Assert.Single(idleRows);
        Assert.Equal(h.FacAId, idleRows[0].GetProperty("facilityId").GetGuid());

        // 2. MultiFacilityView Staff sees BOTH FacA and FacB rows (3 productivity rows, 2 task logs, 2 idle intervals)
        var multiProdResp = await h.Client.SendAsync(h.Req(HttpMethod.Get,
            $"/api/v1/analytics/workforce/worker/{h.WorkerSelfId}?startDateUtc={Uri.EscapeDataString(start)}&endDateUtc={Uri.EscapeDataString(end)}",
            h.StaffMultiFacId, perms: $"{Permissions.Analytics.WorkforceView},{Permissions.Analytics.MultiFacilityView}"));
        Assert.Equal(HttpStatusCode.OK, multiProdResp.StatusCode);
        var multiRows = JsonDocument.Parse(await multiProdResp.Content.ReadAsStringAsync()).RootElement.EnumerateArray().ToList();
        Assert.Equal(3, multiRows.Count);
        Assert.Contains(multiRows, r => r.GetProperty("facilityId").GetGuid() == h.FacAId);
        Assert.Contains(multiRows, r => r.GetProperty("facilityId").GetGuid() == h.FacBId);
    }

    [Fact]
    public async Task P751A_F02_WorkforceWageAndCostConfidentiality_RedactsToNullWithoutCostPermission_AndPopulatesWithCostPermission()
    {
        await using var h = await Harness.CreateAsync();
        var start = h.TodayUtc.AddDays(-5).ToString("O");
        var end = h.TodayUtc.AddDays(1).ToString("O");

        // 1. Self-view caller (WorkforceSelfView only) -> monetary fields MUST be JSON null (NOT 0!)
        var selfProd = await h.Client.SendAsync(h.Req(HttpMethod.Get,
            $"/api/v1/analytics/workforce/worker/{h.WorkerSelfId}?startDateUtc={Uri.EscapeDataString(start)}&endDateUtc={Uri.EscapeDataString(end)}",
            h.WorkerSelfId, perms: Permissions.Analytics.WorkforceSelfView));
        Assert.Equal(HttpStatusCode.OK, selfProd.StatusCode);
        var selfRow = JsonDocument.Parse(await selfProd.Content.ReadAsStringAsync()).RootElement.EnumerateArray().First();
        Assert.Equal(JsonValueKind.Null, selfRow.GetProperty("hourlyWageRate").ValueKind);
        Assert.Equal(JsonValueKind.Null, selfRow.GetProperty("totalLaborCost").ValueKind);
        Assert.Equal(JsonValueKind.Null, selfRow.GetProperty("laborCostPerUnit").ValueKind);
        Assert.Equal(JsonValueKind.Null, selfRow.GetProperty("laborCostPerTask").ValueKind);

        var selfLogs = await h.Client.SendAsync(h.Req(HttpMethod.Get,
            $"/api/v1/analytics/workforce/worker/{h.WorkerSelfId}/task-logs?startDateUtc={Uri.EscapeDataString(start)}&endDateUtc={Uri.EscapeDataString(end)}",
            h.WorkerSelfId, perms: Permissions.Analytics.WorkforceSelfView));
        Assert.Equal(HttpStatusCode.OK, selfLogs.StatusCode);
        var selfLogRow = JsonDocument.Parse(await selfLogs.Content.ReadAsStringAsync()).RootElement.EnumerateArray().First();
        Assert.Equal(JsonValueKind.Null, selfLogRow.GetProperty("hourlyWageRate").ValueKind);
        Assert.Equal(JsonValueKind.Null, selfLogRow.GetProperty("calculatedLaborCost").ValueKind);

        // 2. Staff with WorkforceView WITHOUT WorkforceCostView -> facility summary & department costs MUST be null
        var facSumNoCost = await h.Client.SendAsync(h.Req(HttpMethod.Get,
            $"/api/v1/analytics/workforce/facility/{h.FacAId}?dateUtc={Uri.EscapeDataString(h.TodayUtc.ToString("O"))}",
            h.StaffFacANoCostId, perms: Permissions.Analytics.WorkforceView));
        Assert.Equal(HttpStatusCode.OK, facSumNoCost.StatusCode);
        var facDocNoCost = JsonDocument.Parse(await facSumNoCost.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(JsonValueKind.Null, facDocNoCost.GetProperty("totalLaborCost").ValueKind);
        Assert.Equal(JsonValueKind.Null, facDocNoCost.GetProperty("averageCostPerUnit").ValueKind);
        Assert.Equal(JsonValueKind.Null, facDocNoCost.GetProperty("departmentBreakdowns")[0].GetProperty("totalLaborCost").ValueKind);

        // 3. Staff WITH WorkforceCostView -> receives exact non-null wage/cost values
        var facSumWithCost = await h.Client.SendAsync(h.Req(HttpMethod.Get,
            $"/api/v1/analytics/workforce/facility/{h.FacAId}?dateUtc={Uri.EscapeDataString(h.TodayUtc.ToString("O"))}",
            h.StaffFacAWithCostId, perms: $"{Permissions.Analytics.WorkforceView},{Permissions.Analytics.WorkforceCostView}"));
        Assert.Equal(HttpStatusCode.OK, facSumWithCost.StatusCode);
        var facDocWithCost = JsonDocument.Parse(await facSumWithCost.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(JsonValueKind.Number, facDocWithCost.GetProperty("totalLaborCost").ValueKind);
        Assert.True(facDocWithCost.GetProperty("totalLaborCost").GetDecimal() > 0m);
        Assert.Equal(JsonValueKind.Number, facDocWithCost.GetProperty("departmentBreakdowns")[0].GetProperty("totalLaborCost").ValueKind);

        var prodWithCost = await h.Client.SendAsync(h.Req(HttpMethod.Get,
            $"/api/v1/analytics/workforce/worker/{h.WorkerSelfId}?startDateUtc={Uri.EscapeDataString(start)}&endDateUtc={Uri.EscapeDataString(end)}",
            h.StaffFacAWithCostId, perms: $"{Permissions.Analytics.WorkforceView},{Permissions.Analytics.WorkforceCostView}"));
        var costRow = JsonDocument.Parse(await prodWithCost.Content.ReadAsStringAsync()).RootElement.EnumerateArray().First();
        Assert.Equal(25.00m, costRow.GetProperty("hourlyWageRate").GetDecimal());
    }

    [Fact]
    public async Task P751A_F03_LaborStandardZoneOwnership_RejectsForeignAndGlobalZoneScopes_AcceptsOwnedZone()
    {
        await using var h = await Harness.CreateAsync();

        // 1. Foreign zone (ZoneB1 belongs to FacB, StaffFacA posts for FacA) -> 403
        var foreignZoneReq = new CreateLaborStandardProfileRequest(
            WarehouseLaborActivityType.Picking, "Picking", 15m, FacilityId: h.FacAId, ZoneId: h.ZoneB1Id);
        var foreignResp = await h.Client.SendAsync(h.Req(HttpMethod.Post, "/api/v1/analytics/workforce/standards",
            h.StaffFacANoCostId, perms: Permissions.Analytics.WorkforceManageStandards, body: foreignZoneReq));
        Assert.Equal(HttpStatusCode.Forbidden, foreignResp.StatusCode);

        // 2. Global facility (null) + ZoneId -> 403 even for SuperAdmin
        var globalZoneReq = new CreateLaborStandardProfileRequest(
            WarehouseLaborActivityType.Picking, "Picking", 15m, FacilityId: null, ZoneId: h.ZoneA1Id);
        var globalZoneResp = await h.Client.SendAsync(h.Req(HttpMethod.Post, "/api/v1/analytics/workforce/standards",
            h.SuperAdminId, roles: SystemRoles.SuperAdmin, perms: Permissions.Analytics.WorkforceManageStandards, body: globalZoneReq));
        Assert.Equal(HttpStatusCode.Forbidden, globalZoneResp.StatusCode);

        // 3. Valid owned zone (ZoneA1 in FacA) -> 201 Created
        var validReq = new CreateLaborStandardProfileRequest(
            WarehouseLaborActivityType.Picking, "Picking", 15m, FacilityId: h.FacAId, ZoneId: h.ZoneA1Id);
        var validResp = await h.Client.SendAsync(h.Req(HttpMethod.Post, "/api/v1/analytics/workforce/standards",
            h.StaffFacANoCostId, perms: Permissions.Analytics.WorkforceManageStandards, body: validReq));
        Assert.Equal(HttpStatusCode.Created, validResp.StatusCode);
    }

    [Fact]
    public async Task P751A_F04_MovementEventResourceIntegrity_ValidatesSkuZoneLocationAndDemandContract()
    {
        await using var h = await Harness.CreateAsync();
        var baseReq = new ProcessInventoryMovementEventRequest
        {
            EventId = Guid.NewGuid(),
            SequenceNumber = 1,
            FacilityId = h.FacAId,
            ClientId = h.Client1Id,
            ItemId = h.ItemC1Id,
            Sku = "SKU-AUTH-01",
            EventType = InventoryMovementEventType.OutboundPick,
            Quantity = 5m,
            TimestampUtc = DateTime.UtcNow,
            SourceLocationId = h.LocA1Id,
            ZoneId = h.ZoneA1Id,
            UnitCost = 10m,
            ReferenceNumber = "PICK-100",
            IsCanonicalDemand = true
        };

        // 1. Conflicting SKU text -> 403
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.SendAsync(h.Req(HttpMethod.Post, "/api/v1/analytics/sku-velocity/movement-events",
            h.StaffFacANoCostId, perms: Permissions.Analytics.SkuVelocityIngest, body: baseReq with { EventId = Guid.NewGuid(), Sku = "FORGED-SKU" }))).StatusCode);

        // 2. Foreign ZoneId (FacB) -> 403
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.SendAsync(h.Req(HttpMethod.Post, "/api/v1/analytics/sku-velocity/movement-events",
            h.StaffFacANoCostId, perms: Permissions.Analytics.SkuVelocityIngest, body: baseReq with { EventId = Guid.NewGuid(), ZoneId = h.ZoneB1Id }))).StatusCode);

        // 3. Location/Zone mismatch within same facility (LocA1 is in ZoneA1, supplied ZoneA2) -> 403
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.SendAsync(h.Req(HttpMethod.Post, "/api/v1/analytics/sku-velocity/movement-events",
            h.StaffFacANoCostId, perms: Permissions.Analytics.SkuVelocityIngest, body: baseReq with { EventId = Guid.NewGuid(), ZoneId = h.ZoneA2Id }))).StatusCode);

        // 4. Empty EventId -> 403
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.SendAsync(h.Req(HttpMethod.Post, "/api/v1/analytics/sku-velocity/movement-events",
            h.StaffFacANoCostId, perms: Permissions.Analytics.SkuVelocityIngest, body: baseReq with { EventId = Guid.Empty }))).StatusCode);

        // 5. IsCanonicalDemand = true on InboundReceipt -> 400 BadRequest
        Assert.Equal(HttpStatusCode.BadRequest, (await h.Client.SendAsync(h.Req(HttpMethod.Post, "/api/v1/analytics/sku-velocity/movement-events",
            h.StaffFacANoCostId, perms: Permissions.Analytics.SkuVelocityIngest, body: baseReq with { EventId = Guid.NewGuid(), EventType = InventoryMovementEventType.InboundReceipt, IsCanonicalDemand = true }))).StatusCode);

        // 6. Valid authoritative request -> 202 Accepted
        Assert.Equal(HttpStatusCode.Accepted, (await h.Client.SendAsync(h.Req(HttpMethod.Post, "/api/v1/analytics/sku-velocity/movement-events",
            h.StaffFacANoCostId, perms: Permissions.Analytics.SkuVelocityIngest, body: baseReq))).StatusCode);
    }

    [Fact]
    public void P751A_F05_MandatoryFailClosedAuthorizationDependencies_NoOptionalOrLegacyConstructors()
    {
        // TransportationAnalyticsAuthorization must require non-null AnalyticsAuthorization
        var taCtors = typeof(TransportationAnalyticsAuthorization).GetConstructors();
        Assert.Single(taCtors);
        var authParam = taCtors[0].GetParameters().Single(p => p.ParameterType == typeof(AnalyticsAuthorization));
        Assert.False(authParam.HasDefaultValue, "TransportationAnalyticsAuthorization.analyticsAuth must NOT be optional.");
        using var dummyDb = Warehouse3PL.UnitTests.Common.TestDbContextFactory.Create(
            new Warehouse3PL.UnitTests.Common.TestTenantProvider(), new Warehouse3PL.UnitTests.Common.TestCurrentUserContext(), Guid.NewGuid().ToString());
        Assert.Throws<ArgumentNullException>(() => new TransportationAnalyticsAuthorization(
            dummyDb, new Warehouse3PL.UnitTests.Common.TestCurrentUserContext(), null!));

        // All 8 Tier-3 analytics controllers must require AnalyticsAuthorization in EVERY public constructor
        var tier3Controllers = new[]
        {
            typeof(ControlTowerController),
            typeof(WorkforceAnalyticsController),
            typeof(InventoryAgingAnalyticsController),
            typeof(SpaceUtilizationAnalyticsController),
            typeof(SkuVelocityAnalyticsController),
            typeof(AbcClassificationAnalyticsController),
            typeof(InventoryHealthAnalyticsController),
            typeof(SlottingOptimizationController)
        };

        foreach (var ctrl in tier3Controllers)
        {
            var ctors = ctrl.GetConstructors();
            Assert.NotEmpty(ctors);
            foreach (var ctor in ctors)
            {
                var p = ctor.GetParameters().FirstOrDefault(x => x.ParameterType == typeof(AnalyticsAuthorization));
                Assert.True(p != null && !p.HasDefaultValue,
                    $"{ctrl.Name} has a constructor without mandatory non-optional AnalyticsAuthorization.");
            }
        }
    }

    [Fact]
    public async Task P751A_F06_HeaderReconciliationAndMonitoringResourceOwnership_EnforcedFailClosed()
    {
        await using var h = await Harness.CreateAsync();

        // 1. Conflicting X-Tenant-Id and X-Client-Id headers WITH OMITTED clientId query param -> 403
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.SendAsync(h.Req(HttpMethod.Get,
            $"/api/v1/analytics/inventory-health/facility/{h.FacAId}/unified-dashboard",
            h.SuperAdminId, roles: SystemRoles.SuperAdmin, perms: Permissions.Analytics.InventoryHealthView,
            rawHeaderTenant: h.Client1Id.ToString(), rawHeaderClient: h.Client2Id.ToString()))).StatusCode);

        // 2. Malformed X-Facility-Id header -> 403 (never silently ignored as unrestricted!)
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.SendAsync(h.Req(HttpMethod.Get,
            $"/api/v1/analytics/inventory-health/facility/{h.FacAId}/unified-dashboard",
            h.SuperAdminId, roles: SystemRoles.SuperAdmin, perms: Permissions.Analytics.InventoryHealthView,
            rawHeaderFac: "not-a-valid-guid"))).StatusCode);

        // 3. X-Client-Id participates in effective scope resolution for Staff/SuperAdmin when clientId query omitted
        var clientHeaderResp = await h.Client.SendAsync(h.Req(HttpMethod.Get,
            $"/api/v1/analytics/inventory-health/facility/{h.FacAId}/unified-dashboard",
            h.StaffFacANoCostId, perms: Permissions.Analytics.InventoryHealthView,
            rawHeaderClient: h.Client1Id.ToString()));
        Assert.Equal(HttpStatusCode.OK, clientHeaderResp.StatusCode);
        var dashDoc = JsonDocument.Parse(await clientHeaderResp.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal(h.Client1Id, dashDoc.GetProperty("clientId").GetGuid());

        // 4. Cross-facility Monitoring rule & alert mutations by StaffFacA AND by MultiFacilityView Staff -> 403!
        var multiPerms = $"{Permissions.Analytics.MonitoringView},{Permissions.Analytics.MonitoringManage},{Permissions.Analytics.MultiFacilityView}";
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.SendAsync(h.Req(HttpMethod.Put,
            $"/api/v1/analytics/monitoring/rules/{h.RuleFacBId}/enabled", h.StaffMultiFacId, perms: multiPerms, body: false))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.SendAsync(h.Req(HttpMethod.Post,
            $"/api/v1/analytics/monitoring/rules/{h.RuleFacBId}/evaluate", h.StaffMultiFacId, perms: multiPerms))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.SendAsync(h.Req(HttpMethod.Post,
            $"/api/v1/analytics/monitoring/alerts/{h.AlertFacBId}/acknowledge", h.StaffMultiFacId, perms: multiPerms))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.SendAsync(h.Req(HttpMethod.Post,
            $"/api/v1/analytics/monitoring/alerts/{h.AlertFacBId}/resolve", h.StaffMultiFacId, perms: multiPerms,
            body: new { notes = "Cross-facility attempt" }))).StatusCode);

        // 5. Positive authorized Monitoring mutations on own facility FacA -> 200 OK
        Assert.Equal(HttpStatusCode.OK, (await h.Client.SendAsync(h.Req(HttpMethod.Put,
            $"/api/v1/analytics/monitoring/rules/{h.RuleFacAId}/enabled", h.StaffFacANoCostId, perms: Permissions.Analytics.MonitoringManage, body: true))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await h.Client.SendAsync(h.Req(HttpMethod.Post,
            $"/api/v1/analytics/monitoring/alerts/{h.AlertFacAId}/acknowledge", h.StaffFacANoCostId, perms: Permissions.Analytics.MonitoringManage))).StatusCode);
    }

    [Fact]
    public async Task P751A_F04_R01_MovementEventProvenanceAndClientFacilityIntegrity_EnforcedIndependentlyOfPrivilege()
    {
        await using var h = await Harness.CreateAsync();

        var baseReq = new ProcessInventoryMovementEventRequest
        {
            EventId = Guid.NewGuid(),
            SequenceNumber = 10,
            FacilityId = h.FacAId,
            ClientId = h.Client1Id,
            ItemId = h.ItemC1Id,
            Sku = "SKU-AUTH-01",
            EventType = InventoryMovementEventType.OutboundPick,
            Quantity = 4m,
            TimestampUtc = DateTime.UtcNow,
            SourceLocationId = h.LocA1Id,
            ZoneId = h.ZoneA1Id,
            UnitCost = 12m,
            ReferenceNumber = "SO-9001",
            IsCanonicalDemand = true
        };

        // 1. SuperAdmin posting for (Client1, FacB) where Client1 has NO active ClientFacilityAccess to FacB -> 403 Forbidden
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.SendAsync(h.Req(HttpMethod.Post, "/api/v1/analytics/sku-velocity/movement-events",
            h.SuperAdminId, roles: SystemRoles.SuperAdmin, perms: Permissions.Analytics.SkuVelocityIngest,
            body: baseReq with { EventId = Guid.NewGuid(), FacilityId = h.FacBId, SourceLocationId = null, ZoneId = null }))).StatusCode);

        // 2. OutboundAllocation with IsCanonicalDemand = true -> 400 BadRequest (not qualifying customer demand)
        Assert.Equal(HttpStatusCode.BadRequest, (await h.Client.SendAsync(h.Req(HttpMethod.Post, "/api/v1/analytics/sku-velocity/movement-events",
            h.StaffFacANoCostId, perms: Permissions.Analytics.SkuVelocityIngest,
            body: baseReq with { EventId = Guid.NewGuid(), EventType = InventoryMovementEventType.OutboundAllocation, IsCanonicalDemand = true }))).StatusCode);

        // 3. Negative UnitCost and control chars in ReferenceNumber -> 400 BadRequest
        Assert.Equal(HttpStatusCode.BadRequest, (await h.Client.SendAsync(h.Req(HttpMethod.Post, "/api/v1/analytics/sku-velocity/movement-events",
            h.StaffFacANoCostId, perms: Permissions.Analytics.SkuVelocityIngest,
            body: baseReq with { EventId = Guid.NewGuid(), UnitCost = -1m }))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await h.Client.SendAsync(h.Req(HttpMethod.Post, "/api/v1/analytics/sku-velocity/movement-events",
            h.StaffFacANoCostId, perms: Permissions.Analytics.SkuVelocityIngest,
            body: baseReq with { EventId = Guid.NewGuid(), ReferenceNumber = "SO-9001\nSPOOF" }))).StatusCode);

        // 4. Positive HTTP ingestion namespaces ReferenceNumber with EXT-HTTP: provenance prefix
        var pickEventId = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.Accepted, (await h.Client.SendAsync(h.Req(HttpMethod.Post, "/api/v1/analytics/sku-velocity/movement-events",
            h.SuperAdminId, roles: SystemRoles.SuperAdmin, perms: Permissions.Analytics.SkuVelocityIngest,
            body: baseReq with { EventId = pickEventId }))).StatusCode);

        // 5. Subsequent HTTP ShipmentDispatch with same external reference deduplicates against EXT-HTTP:SO-9001
        var dispatchEventId = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.Accepted, (await h.Client.SendAsync(h.Req(HttpMethod.Post, "/api/v1/analytics/sku-velocity/movement-events",
            h.StaffFacANoCostId, perms: Permissions.Analytics.SkuVelocityIngest,
            body: baseReq with { EventId = dispatchEventId, SequenceNumber = 11, EventType = InventoryMovementEventType.ShipmentDispatch, IsCanonicalDemand = null }))).StatusCode);

        // 6. Trusted internal projection path preserves unprefixed internal operational reference without colliding with EXT-HTTP:
        var internalEventId = Guid.NewGuid();
        using (var scope = h.App.Services.CreateScope())
        {
            var proj = scope.ServiceProvider.GetRequiredService<IAnalyticsProjectionService>();
            await proj.ProcessInventoryMovementEventAsync(
                internalEventId, 12, h.FacAId, h.Client1Id, h.ItemC1Id, "SKU-AUTH-01",
                InventoryMovementEventType.ShipmentDispatch, 4m, DateTime.UtcNow,
                h.LocA1Id, null, h.ZoneA1Id, 12m, "SO-9001", null);

            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var httpPick = await db.InventoryMovementEventLogs.IgnoreQueryFilters().FirstAsync(x => x.EventId == pickEventId);
            var httpDisp = await db.InventoryMovementEventLogs.IgnoreQueryFilters().FirstAsync(x => x.EventId == dispatchEventId);
            var internalDisp = await db.InventoryMovementEventLogs.IgnoreQueryFilters().FirstAsync(x => x.EventId == internalEventId);

            Assert.Equal("EXT-HTTP:SO-9001", httpPick.ReferenceNumber);
            Assert.True(httpPick.IsCanonicalDemand);
            Assert.Equal("EXT-HTTP:SO-9001", httpDisp.ReferenceNumber);
            Assert.False(httpDisp.IsCanonicalDemand); // Deduplicated against EXT-HTTP:SO-9001
            Assert.Equal("SO-9001", internalDisp.ReferenceNumber); // Unprefixed internal reference preserved
            Assert.True(internalDisp.IsCanonicalDemand); // Not falsely deduplicated by external HTTP event!

            // 7. Revoke Client1->FacA access -> even SuperAdmin is now rejected with 403 Forbidden
            var cfa = await db.ClientFacilityAccesses.IgnoreQueryFilters().FirstAsync(x => x.ClientId == h.Client1Id && x.FacilityId == h.FacAId);
            cfa.Status = FacilityAccessStatus.Revoked;
            cfa.RevokedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.SendAsync(h.Req(HttpMethod.Post, "/api/v1/analytics/sku-velocity/movement-events",
            h.SuperAdminId, roles: SystemRoles.SuperAdmin, perms: Permissions.Analytics.SkuVelocityIngest,
            body: baseReq with { EventId = Guid.NewGuid() }))).StatusCode);
    }

    [Fact]
    public async Task P751A_F06_R01_EffectiveClientScopePropagation_EnforcedForStaffAndSuperAdminAcrossVelocityAndAging()
    {
        await using var h = await Harness.CreateAsync();
        var itemC2Id = Guid.NewGuid();
        var today = h.TodayUtc;

        using (var scope = h.App.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Items.Add(new Item
            {
                Id = itemC2Id, ClientId = h.Client2Id, Sku = "SKU-AUTH-02", Description = "Client 2 SKU", Status = ItemStatus.Active, WeightKg = 1m
            });
            db.InventoryMovementEventLogs.AddRange(
                InventoryMovementEventLog.Create(Guid.NewGuid(), h.FacAId, h.Client1Id, h.ItemC1Id, "SKU-AUTH-01",
                    InventoryMovementEventType.OutboundPick, 10m, DateTime.UtcNow.AddDays(-2), unitCost: 5m, isCanonicalDemand: true),
                InventoryMovementEventLog.Create(Guid.NewGuid(), h.FacAId, h.Client2Id, itemC2Id, "SKU-AUTH-02",
                    InventoryMovementEventType.OutboundPick, 20m, DateTime.UtcNow.AddDays(-2), unitCost: 8m, isCanonicalDemand: true));
            var agingPolicy = InventoryAgingPolicy.Create("Default", h.FacAId, null);
            db.DailyInventoryAgingSnapshots.AddRange(
                DailyInventoryAgingSnapshot.Create(h.Client1Id, h.FacAId, h.LocA1Id, "A1-01", h.ItemC1Id, "SKU-AUTH-01",
                    today, 10m, today.AddDays(-10), today.AddDays(-2), today.AddDays(-2), null, agingPolicy, unitCost: 5m, lotNumber: "LOT-C1"),
                DailyInventoryAgingSnapshot.Create(h.Client2Id, h.FacAId, h.LocA1Id, "A1-01", itemC2Id, "SKU-AUTH-02",
                    today, 20m, today.AddDays(-15), today.AddDays(-2), today.AddDays(-2), null, agingPolicy, unitCost: 8m, lotNumber: "LOT-C2"));
            await db.SaveChangesAsync();
        }

        // 1. Staff with explicit ?clientId=Client1 requesting Client2's item -> 403 Forbidden
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.SendAsync(h.Req(HttpMethod.Get,
            $"/api/v1/analytics/sku-velocity/facility/{h.FacAId}?clientId={h.Client1Id}&itemId={itemC2Id}",
            h.StaffFacANoCostId, perms: Permissions.Analytics.InventoryHealthView))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.SendAsync(h.Req(HttpMethod.Get,
            $"/api/v1/analytics/sku-velocity/facility/{h.FacAId}/sku/{itemC2Id}/multi-window?clientId={h.Client1Id}",
            h.StaffFacANoCostId, perms: Permissions.Analytics.InventoryHealthView))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.SendAsync(h.Req(HttpMethod.Get,
            $"/api/v1/analytics/inventory-aging/facility/{h.FacAId}/sku/{itemC2Id}/lots?clientId={h.Client1Id}&asOfDateUtc={Uri.EscapeDataString(today.ToString("O"))}",
            h.StaffFacANoCostId, perms: Permissions.Analytics.InventoryHealthView))).StatusCode);

        // 2. Staff & SuperAdmin with header-derived X-Client-Id / X-Tenant-Id = Client1 requesting Client2's item -> 403 Forbidden
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.SendAsync(h.Req(HttpMethod.Get,
            $"/api/v1/analytics/sku-velocity/facility/{h.FacAId}/sku/{itemC2Id}/multi-window",
            h.StaffFacANoCostId, perms: Permissions.Analytics.InventoryHealthView, rawHeaderClient: h.Client1Id.ToString()))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.SendAsync(h.Req(HttpMethod.Get,
            $"/api/v1/analytics/sku-velocity/facility/{h.FacAId}/sku/{itemC2Id}/multi-window",
            h.SuperAdminId, roles: SystemRoles.SuperAdmin, perms: Permissions.Analytics.InventoryHealthView, rawHeaderClient: h.Client1Id.ToString()))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.SendAsync(h.Req(HttpMethod.Get,
            $"/api/v1/analytics/inventory-aging/facility/{h.FacAId}/sku/{itemC2Id}/lots?asOfDateUtc={Uri.EscapeDataString(today.ToString("O"))}",
            h.StaffFacANoCostId, perms: Permissions.Analytics.InventoryHealthView, rawHeaderTenant: h.Client1Id.ToString()))).StatusCode);

        // 3. Positive matching-client requests (explicit & header-derived) -> 200 OK
        var matchVelocity = await h.Client.SendAsync(h.Req(HttpMethod.Get,
            $"/api/v1/analytics/sku-velocity/facility/{h.FacAId}/sku/{h.ItemC1Id}/multi-window?clientId={h.Client1Id}",
            h.StaffFacANoCostId, perms: Permissions.Analytics.InventoryHealthView));
        Assert.Equal(HttpStatusCode.OK, matchVelocity.StatusCode);
        var matchLots = await h.Client.SendAsync(h.Req(HttpMethod.Get,
            $"/api/v1/analytics/inventory-aging/facility/{h.FacAId}/sku/{h.ItemC1Id}/lots?asOfDateUtc={Uri.EscapeDataString(today.ToString("O"))}",
            h.StaffFacANoCostId, perms: Permissions.Analytics.InventoryHealthView, rawHeaderClient: h.Client1Id.ToString()));
        Assert.Equal(HttpStatusCode.OK, matchLots.StatusCode);

        // 4. Positive facility-wide requests (omitted ClientId, no client header) -> 200 OK
        Assert.Equal(HttpStatusCode.OK, (await h.Client.SendAsync(h.Req(HttpMethod.Get,
            $"/api/v1/analytics/sku-velocity/facility/{h.FacAId}/sku/{itemC2Id}/multi-window",
            h.StaffFacANoCostId, perms: Permissions.Analytics.InventoryHealthView))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await h.Client.SendAsync(h.Req(HttpMethod.Get,
            $"/api/v1/analytics/inventory-aging/facility/{h.FacAId}/sku/{itemC2Id}/lots?asOfDateUtc={Uri.EscapeDataString(today.ToString("O"))}",
            h.StaffFacANoCostId, perms: Permissions.Analytics.InventoryHealthView))).StatusCode);
    }

    [Fact]
    public async Task P751A_F06_R02_AbcPolicyAndCalculationScopeCompatibility_RejectsClientSpecificPolicyOnFacilityWideRun()
    {
        await using var h = await Harness.CreateAsync();
        var itemC2Id = Guid.NewGuid();
        Guid client1PolicyId;
        Guid facilityPolicyId;
        Guid globalPolicyId;

        using (var scope = h.App.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Items.Add(new Item
            {
                Id = itemC2Id, ClientId = h.Client2Id, Sku = "SKU-AUTH-02", Description = "Client 2 SKU", Status = ItemStatus.Active, WeightKg = 1m
            });
            var c1Pol = AbcClassificationPolicy.Create("Client1 Policy", facilityId: h.FacAId, clientId: h.Client1Id);
            var facPol = AbcClassificationPolicy.Create("FacA Policy", facilityId: h.FacAId, clientId: null);
            var globPol = AbcClassificationPolicy.Create("Global Policy", facilityId: null, clientId: null);
            db.AbcClassificationPolicies.AddRange(c1Pol, facPol, globPol);
            await db.SaveChangesAsync();
            client1PolicyId = c1Pol.Id;
            facilityPolicyId = facPol.Id;
            globalPolicyId = globPol.Id;
        }

        // 1. Client-specific policy with omitted (null) ClientId -> 403 Forbidden for Staff AND SuperAdmin
        var nullClientReq = new ExecuteAbcClassificationBatchRequest { FacilityId = h.FacAId, ClientId = null, PolicyId = client1PolicyId };
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.SendAsync(h.Req(HttpMethod.Post,
            $"/api/v1/analytics/abc-classification/facility/{h.FacAId}/calculate-batch",
            h.StaffFacANoCostId, perms: Permissions.Analytics.AbcPolicyManage, body: nullClientReq))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.SendAsync(h.Req(HttpMethod.Post,
            $"/api/v1/analytics/abc-classification/facility/{h.FacAId}/calculate-batch",
            h.SuperAdminId, roles: SystemRoles.SuperAdmin, perms: Permissions.Analytics.AbcPolicyManage, body: nullClientReq))).StatusCode);

        // 2. Client-specific policy with mismatching ClientId (Client2) -> 403 Forbidden
        var mismatchReq = new ExecuteAbcClassificationBatchRequest { FacilityId = h.FacAId, ClientId = h.Client2Id, PolicyId = client1PolicyId };
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.SendAsync(h.Req(HttpMethod.Post,
            $"/api/v1/analytics/abc-classification/facility/{h.FacAId}/calculate-batch",
            h.StaffFacANoCostId, perms: Permissions.Analytics.AbcPolicyManage, body: mismatchReq))).StatusCode);

        // 3. Defense-in-depth at service boundary: direct call with client-specific policy & null ClientId throws ForbiddenException
        using (var scope = h.App.Services.CreateScope())
        {
            var proj = scope.ServiceProvider.GetRequiredService<IAnalyticsProjectionService>();
            await Assert.ThrowsAsync<Warehouse3PL.Domain.Exceptions.ForbiddenException>(() =>
                proj.CalculateAbcClassificationBatchAsync(h.FacAId, clientId: null, policyId: client1PolicyId));
        }

        // 4. Positive matching ClientId (Client1) -> 200 OK, and persisted records/version history belong strictly to Client1
        var matchReq = new ExecuteAbcClassificationBatchRequest { FacilityId = h.FacAId, ClientId = h.Client1Id, PolicyId = client1PolicyId };
        var matchResp = await h.Client.SendAsync(h.Req(HttpMethod.Post,
            $"/api/v1/analytics/abc-classification/facility/{h.FacAId}/calculate-batch",
            h.StaffFacANoCostId, perms: Permissions.Analytics.AbcPolicyManage, body: matchReq));
        Assert.Equal(HttpStatusCode.OK, matchResp.StatusCode);

        using (var scope = h.App.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var recs = await db.SkuVelocityClassificationRecords.IgnoreQueryFilters()
                .Where(r => r.PolicyId == client1PolicyId).ToListAsync();
            Assert.NotEmpty(recs);
            Assert.All(recs, r => Assert.Equal(h.Client1Id, r.ClientId));
            Assert.DoesNotContain(recs, r => r.ItemId == itemC2Id);
        }

        // 5. Positive facility-wide & global policies with omitted ClientId -> 200 OK
        Assert.Equal(HttpStatusCode.OK, (await h.Client.SendAsync(h.Req(HttpMethod.Post,
            $"/api/v1/analytics/abc-classification/facility/{h.FacAId}/calculate-batch",
            h.StaffFacANoCostId, perms: Permissions.Analytics.AbcPolicyManage,
            body: new ExecuteAbcClassificationBatchRequest { FacilityId = h.FacAId, ClientId = null, PolicyId = facilityPolicyId }))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await h.Client.SendAsync(h.Req(HttpMethod.Post,
            $"/api/v1/analytics/abc-classification/facility/{h.FacAId}/calculate-batch",
            h.StaffFacANoCostId, perms: Permissions.Analytics.AbcPolicyManage,
            body: new ExecuteAbcClassificationBatchRequest { FacilityId = h.FacAId, ClientId = null, PolicyId = globalPolicyId }))).StatusCode);
    }
}
