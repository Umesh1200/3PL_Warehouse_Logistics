using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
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
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure.Authentication;
using Warehouse3PL.Infrastructure.Authorization;
using Warehouse3PL.Infrastructure.Persistence;
using Warehouse3PL.Infrastructure.Services;
using Warehouse3PL.Infrastructure.Services.Analytics;
using Warehouse3PL.UnitTests.Common;
using Warehouse3PL.WebApi.Controllers;
using Warehouse3PL.WebApi.Middleware;

namespace Warehouse3PL.UnitTests.Analytics;

/// <summary>
/// Phase 7.5.1A — Consolidated Analytics Security Foundation Regression Suite.
/// Exercises real HTTP requests through TestServer + ExceptionHandlingMiddleware + HasPermission/HasAnyPermission +
/// DB-authoritative AnalyticsAuthorization and TransportationAnalyticsAuthorization.
/// </summary>
public sealed class Phase751AAnalyticsSecurityFoundationTests
{
    private sealed class TestHeaderAuthOptions : AuthenticationSchemeOptions { }

    private sealed class TestHeaderAuthHandler : AuthenticationHandler<TestHeaderAuthOptions>
    {
        public TestHeaderAuthHandler(
            IOptionsMonitor<TestHeaderAuthOptions> options,
            ILoggerFactory logger,
            UrlEncoder encoder)
            : base(options, logger, encoder) { }

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-Test-UserId", out var uid) || string.IsNullOrWhiteSpace(uid))
                return Task.FromResult(AuthenticateResult.NoResult());

            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, uid.ToString()),
                new("sub", uid.ToString()),
                new(ClaimTypes.Email, Request.Headers["X-Test-Email"].FirstOrDefault() ?? "p751a@test.local")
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

            var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, "P751ATest"));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, "P751ATest")));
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
        public string DbName { get; }
        public Guid FacAId { get; } = Guid.NewGuid();
        public Guid FacBId { get; } = Guid.NewGuid();
        public Guid Client1Id { get; } = Guid.NewGuid();
        public Guid Client2Id { get; } = Guid.NewGuid();
        public Guid ItemC1Id { get; } = Guid.NewGuid();
        public Guid ItemC2Id { get; } = Guid.NewGuid();
        public Guid LocAId { get; } = Guid.NewGuid();
        public Guid LocBId { get; } = Guid.NewGuid();
        public Guid BatchFacAId { get; } = Guid.NewGuid();
        public Guid BatchFacBId { get; } = Guid.NewGuid();
        public Guid RecFacAId { get; } = Guid.NewGuid();
        public Guid RecFacBId { get; } = Guid.NewGuid();

        public Guid SuperAdminId { get; } = Guid.NewGuid();
        public Guid StaffFacAId { get; } = Guid.NewGuid();
        public Guid StaffMultiFacId { get; } = Guid.NewGuid();
        public Guid StaffNoFacId { get; } = Guid.NewGuid();
        public Guid StaffSelfOnlyId { get; } = Guid.NewGuid();
        public Guid StaffInvOnlyId { get; } = Guid.NewGuid();
        public Guid Client1UserId { get; } = Guid.NewGuid();
        public Guid DriverUserId { get; } = Guid.NewGuid();
        public int StaffRoleId { get; private set; }

        private Harness(WebApplication app, string dbName)
        {
            App = app;
            DbName = dbName;
            Client = app.GetTestClient();
        }

        public static async Task<Harness> CreateAsync()
        {
            var dbName = $"P751A_{Guid.NewGuid():N}";
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseTestServer();
            builder.Logging.ClearProviders();

            builder.Services.AddHttpContextAccessor();
            builder.Services.AddSingleton<IDateTimeProvider, DateTimeProvider>();
            builder.Services.AddScoped<ICurrentUserContext, CurrentUserContext>();
            builder.Services.AddScoped<ITenantProvider, TestTenantProvider>();
            builder.Services.AddScoped<Warehouse3PL.Infrastructure.Persistence.Interceptors.AuditableEntityInterceptor>();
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
            builder.Services.AddScoped<IWorkingCalendarService, Warehouse3PL.Infrastructure.Services.Reference.WorkingCalendarService>();
            builder.Services.AddScoped<ITransportationProjectionService, TransportationProjectionService>();
            builder.Services.AddScoped<ITransportationIntelligenceService, TransportationIntelligenceService>();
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

            builder.Services.AddAuthentication("P751ATest")
                .AddScheme<TestHeaderAuthOptions, TestHeaderAuthHandler>("P751ATest", _ => { });
            builder.Services.AddAuthorization();
            builder.Services.AddControllers()
                .AddApplicationPart(typeof(ControlTowerController).Assembly);

            var app = builder.Build();
            app.UseMiddleware<ExceptionHandlingMiddleware>();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapControllers();
            await app.StartAsync();

            var h = new Harness(app, dbName);
            await h.SeedAsync();
            return h;
        }

        private async Task SeedAsync()
        {
            using var scope = App.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

            int nextRoleId = 100;
            long nextRpId = 1000;
            Role AddRole(string name, IEnumerable<string> permNames)
            {
                var roleId = nextRoleId++;
                var role = new Role { Id = roleId, RoleName = name, Description = name };
                foreach (var pn in permNames)
                {
                    role.RolePermissions.Add(new RolePermission
                    {
                        Id = nextRpId++,
                        RoleId = roleId,
                        PermissionKey = pn,
                        AccessLevel = AccessLevel.Write
                    });
                }
                db.Roles.Add(role);
                return role;
            }

            var superRole = AddRole(SystemRoles.SuperAdmin, Permissions.GetAllPermissions());
            var staffRole = AddRole("P751A_Staff", new[]
            {
                Permissions.Analytics.ControlTowerView,
                Permissions.Analytics.WorkforceView,
                Permissions.Analytics.WorkforceManageStandards,
                Permissions.Analytics.WorkforceCostView,
                Permissions.Analytics.InventoryHealthView,
                Permissions.Analytics.InventoryAgingManage,
                Permissions.Analytics.AbcPolicyManage,
                Permissions.Analytics.WarehouseHeatmapView,
                Permissions.Analytics.SlottingView,
                Permissions.Analytics.SlottingManage,
                Permissions.Analytics.TransportationView,
                Permissions.Analytics.ProfitabilityView,
                Permissions.Analytics.MonitoringView,
                Permissions.Analytics.MonitoringManage,
                Permissions.Analytics.DecisionLaborView,
                Permissions.Analytics.DecisionTransportationView,
                Permissions.Analytics.SkuVelocityIngest
            });
            StaffRoleId = staffRole.Id;

            var multiRole = AddRole("P751A_MultiFac", new[]
            {
                Permissions.Analytics.ControlTowerView,
                Permissions.Analytics.WarehouseHeatmapView,
                Permissions.Analytics.InventoryHealthView,
                Permissions.Analytics.AbcPolicyManage,
                Permissions.Analytics.SlottingView,
                Permissions.Analytics.SlottingManage,
                Permissions.Analytics.MonitoringView,
                Permissions.Analytics.MonitoringManage,
                Permissions.Analytics.MultiFacilityView,
                Permissions.Analytics.SkuVelocityIngest
            });
            var selfRole = AddRole("P751A_SelfOnly", new[] { Permissions.Analytics.WorkforceSelfView });
            var invRole = AddRole("P751A_InvViewOnly", new[] { Permissions.Inventory.View });
            var clientRole = AddRole("P751A_Client", new[]
            {
                Permissions.Analytics.ControlTowerView,
                Permissions.Analytics.InventoryHealthView,
                Permissions.Analytics.TransportationView,
                Permissions.Analytics.ProfitabilityView
            });

            db.Facilities.AddRange(
                new Facility { Id = FacAId, FacilityCode = "FA", Name = "Facility A", IsActive = true, Timezone = "UTC", CountryCode = "US" },
                new Facility { Id = FacBId, FacilityCode = "FB", Name = "Facility B", IsActive = true, Timezone = "UTC", CountryCode = "US" });

            db.Clients.AddRange(
                new Client { Id = Client1Id, AccountCode = "C1", CompanyName = "Client 1", Currency = "USD", Status = ClientStatus.Active },
                new Client { Id = Client2Id, AccountCode = "C2", CompanyName = "Client 2", Currency = "USD", Status = ClientStatus.Active });

            db.ClientFacilityAccesses.AddRange(
                new ClientFacilityAccess { ClientId = Client1Id, FacilityId = FacAId, Status = FacilityAccessStatus.Active },
                new ClientFacilityAccess { ClientId = Client2Id, FacilityId = FacAId, Status = FacilityAccessStatus.Active },
                new ClientFacilityAccess { ClientId = Client2Id, FacilityId = FacBId, Status = FacilityAccessStatus.Active });

            db.Items.AddRange(
                new Item { Id = ItemC1Id, ClientId = Client1Id, Sku = "SKU-C1", Description = "Item C1", Status = ItemStatus.Active, WeightKg = 1m },
                new Item { Id = ItemC2Id, ClientId = Client2Id, Sku = "SKU-C2", Description = "Item C2", Status = ItemStatus.Active, WeightKg = 1m });

            var zoneAId = Guid.NewGuid();
            var zoneBId = Guid.NewGuid();
            db.WarehouseZones.AddRange(
                new WarehouseZone { Id = zoneAId, FacilityId = FacAId, ZoneCode = "ZA", Name = "Zone A", ZoneType = WarehouseZoneType.BulkStorage, IsActive = true },
                new WarehouseZone { Id = zoneBId, FacilityId = FacBId, ZoneCode = "ZB", Name = "Zone B", ZoneType = WarehouseZoneType.BulkStorage, IsActive = true });

            db.Locations.AddRange(
                new Location { Id = LocAId, FacilityId = FacAId, ZoneId = zoneAId, LocationCode = "A-01", Barcode = "A-01", LocationType = LocationType.Bin, IsStorable = true, Status = LocationStatus.Active },
                new Location { Id = LocBId, FacilityId = FacBId, ZoneId = zoneBId, LocationCode = "B-01", Barcode = "B-01", LocationType = LocationType.Bin, IsStorable = true, Status = LocationStatus.Active });

            var policyId = Guid.NewGuid();
            db.SlottingRecommendationBatches.AddRange(
                new SlottingRecommendationBatch { Id = BatchFacAId, FacilityId = FacAId, ClientId = Client1Id, PolicyId = policyId, Status = SlottingBatchStatus.Draft },
                new SlottingRecommendationBatch { Id = BatchFacBId, FacilityId = FacBId, ClientId = Client2Id, PolicyId = policyId, Status = SlottingBatchStatus.Draft });

            db.SlottingRecommendations.AddRange(
                new SlottingRecommendation { Id = RecFacAId, BatchId = BatchFacAId, ItemId = ItemC1Id, ItemSku = "SKU-C1", ClientId = Client1Id, CurrentLocationId = LocAId, ProposedLocationId = LocAId },
                new SlottingRecommendation { Id = RecFacBId, BatchId = BatchFacBId, ItemId = ItemC2Id, ItemSku = "SKU-C2", ClientId = Client2Id, CurrentLocationId = LocBId, ProposedLocationId = LocBId });

            void AddUser(Guid id, string email, UserType ut, Guid? facId, Guid? clientId, int roleId)
            {
                var u = new User
                {
                    Id = id,
                    Email = email,
                    PasswordHash = "HASH",
                    FirstName = "Test",
                    LastName = ut.ToString(),
                    UserType = ut,
                    AssignedFacilityId = facId,
                    ClientId = clientId,
                    Status = UserStatus.Active
                };
                u.UserRoles.Add(new UserRole { UserId = id, RoleId = roleId });
                db.Users.Add(u);
            }

            AddUser(SuperAdminId, "super@p751a.local", UserType.Staff, null, null, superRole.Id);
            AddUser(StaffFacAId, "staffa@p751a.local", UserType.Staff, FacAId, null, staffRole.Id);
            AddUser(StaffMultiFacId, "multi@p751a.local", UserType.Staff, FacAId, null, multiRole.Id);
            AddUser(StaffNoFacId, "nofac@p751a.local", UserType.Staff, null, null, staffRole.Id);
            AddUser(StaffSelfOnlyId, "self@p751a.local", UserType.Staff, FacAId, null, selfRole.Id);
            AddUser(StaffInvOnlyId, "inv@p751a.local", UserType.Staff, FacAId, null, invRole.Id);
            AddUser(Client1UserId, "c1@p751a.local", UserType.Client, FacAId, Client1Id, clientRole.Id);
            AddUser(DriverUserId, "driver@p751a.local", UserType.Driver, null, null, staffRole.Id);

            await db.SaveChangesAsync();
        }

        public HttpRequestMessage BuildReq(
            HttpMethod method, string url,
            Guid? userId, string? userType = null, string? roles = null, string? perms = null,
            Guid? facClaim = null, Guid? tenantClaim = null,
            Guid? headerFac = null, Guid? headerTenant = null, Guid? headerClient = null,
            object? body = null)
        {
            var req = new HttpRequestMessage(method, url);
            if (userId.HasValue) req.Headers.Add("X-Test-UserId", userId.Value.ToString());
            if (userType != null) req.Headers.Add("X-Test-UserType", userType);
            if (roles != null) req.Headers.Add("X-Test-Roles", roles);
            if (perms != null) req.Headers.Add("X-Test-Perms", perms);
            if (facClaim.HasValue) req.Headers.Add("X-Test-FacId", facClaim.Value.ToString());
            if (tenantClaim.HasValue) req.Headers.Add("X-Test-TenantId", tenantClaim.Value.ToString());
            if (headerFac.HasValue) req.Headers.Add("X-Facility-Id", headerFac.Value.ToString());
            if (headerTenant.HasValue) req.Headers.Add("X-Tenant-Id", headerTenant.Value.ToString());
            if (headerClient.HasValue) req.Headers.Add("X-Client-Id", headerClient.Value.ToString());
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
    public void All13AnalyticsControllers_HaveClassLevelAuthorize_AndExpectedSecurityAttributes()
    {
        var controllers = new[]
        {
            typeof(ControlTowerController),
            typeof(WorkforceAnalyticsController),
            typeof(InventoryAgingAnalyticsController),
            typeof(SpaceUtilizationAnalyticsController),
            typeof(SkuVelocityAnalyticsController),
            typeof(AbcClassificationAnalyticsController),
            typeof(InventoryHealthAnalyticsController),
            typeof(SlottingOptimizationController),
            typeof(TransportationAnalyticsController),
            typeof(ProfitabilityIntelligenceController),
            typeof(DecisionIntelligenceController),
            typeof(MonitoringController),
            typeof(ProductAffinityPoliciesController)
        };

        foreach (var ctrl in controllers)
        {
            var hasAuthorize = ctrl.GetCustomAttributes(typeof(AuthorizeAttribute), inherit: true).Any();
            Assert.True(hasAuthorize, $"{ctrl.Name} MUST have class-level [Authorize].");
        }

        // Verify POST movement-events requires dedicated analytics:sku-velocity:ingest (NOT inventory:view)
        var ingestMethod = typeof(SkuVelocityAnalyticsController).GetMethod(nameof(SkuVelocityAnalyticsController.IngestInventoryMovementEvent))!;
        var permAttr = ingestMethod.GetCustomAttribute<HasPermissionAttribute>();
        Assert.NotNull(permAttr);
        Assert.Equal(Permissions.Analytics.SkuVelocityIngest, permAttr!.Policy);

        // Verify Workforce worker endpoints use HasAnyPermission(WorkforceView, WorkforceSelfView)
        var workerMethod = typeof(WorkforceAnalyticsController).GetMethod(nameof(WorkforceAnalyticsController.GetWorkerProductivity))!;
        var anyAttr = workerMethod.GetCustomAttribute<HasAnyPermissionAttribute>();
        Assert.NotNull(anyAttr);
        Assert.Contains(Permissions.Analytics.WorkforceView, anyAttr!.Policy!);
        Assert.Contains(Permissions.Analytics.WorkforceSelfView, anyAttr.Policy!);
    }

    [Fact]
    public async Task T01_AnonymousCaller_Returns401_AcrossTier2AndTier3Analytics()
    {
        await using var h = await Harness.CreateAsync();

        var urls = new[]
        {
            $"/api/v1/control-tower/summary?facilityId={h.FacAId}",
            $"/api/v1/analytics/workforce/facility/{h.FacAId}",
            $"/api/v1/analytics/inventory-aging/facility/{h.FacAId}/summary",
            $"/api/v1/analytics/space-utilization/facility/{h.FacAId}/summary",
            $"/api/v1/analytics/sku-velocity/facility/{h.FacAId}/summary",
            $"/api/v1/analytics/abc-classification/facility/{h.FacAId}/summary",
            $"/api/v1/analytics/inventory-health/facility/{h.FacAId}/unified-dashboard",
            $"/api/v1/analytics/slotting/facility/{h.FacAId}/batches",
            $"/api/v1/analytics/transportation/carriers/FEDEX/scorecard?facilityId={h.FacAId}&startDateUtc=2026-01-01T00:00:00Z&endDateUtc=2026-01-31T00:00:00Z",
            $"/api/v1/analytics/profitability/contributions?facilityId={h.FacAId}&startDateUtc=2026-01-01T00:00:00Z&endDateUtc=2026-01-31T00:00:00Z",
            $"/api/v1/analytics/monitoring/alerts?facilityId={h.FacAId}"
        };

        foreach (var url in urls)
        {
            var resp = await h.Client.SendAsync(h.BuildReq(HttpMethod.Get, url, null));
            Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
        }
    }

    [Fact]
    public async Task T02_T03_SuperAdminPermitted_AndForgedSuperAdminClaimRejected()
    {
        await using var h = await Harness.CreateAsync();

        // Real DB SuperAdmin succeeds across FacA and FacB
        var okA = await h.Client.SendAsync(h.BuildReq(HttpMethod.Get, $"/api/v1/control-tower/summary?facilityId={h.FacAId}",
            h.SuperAdminId, "Staff", SystemRoles.SuperAdmin, Permissions.Analytics.ControlTowerView));
        Assert.Equal(HttpStatusCode.OK, okA.StatusCode);

        var okB = await h.Client.SendAsync(h.BuildReq(HttpMethod.Get, $"/api/v1/control-tower/summary?facilityId={h.FacBId}",
            h.SuperAdminId, "Staff", SystemRoles.SuperAdmin, Permissions.Analytics.ControlTowerView));
        Assert.Equal(HttpStatusCode.OK, okB.StatusCode);

        // StaffFacA with forged SuperAdmin role claim in JWT is rejected on FacB and on global write
        var forgedRead = await h.Client.SendAsync(h.BuildReq(HttpMethod.Get, $"/api/v1/control-tower/summary?facilityId={h.FacBId}",
            h.StaffFacAId, "Staff", SystemRoles.SuperAdmin, Permissions.Analytics.ControlTowerView, h.FacAId));
        Assert.Equal(HttpStatusCode.Forbidden, forgedRead.StatusCode);

        var forgedGlobalWrite = await h.Client.SendAsync(h.BuildReq(HttpMethod.Post, "/api/v1/analytics/abc-classification/policy",
            h.StaffFacAId, "Staff", SystemRoles.SuperAdmin, Permissions.Analytics.AbcPolicyManage, h.FacAId,
            body: new UpsertAbcClassificationPolicyRequest { FacilityId = null, ClientId = null, Name = "ForgedGlobal" }));
        Assert.Equal(HttpStatusCode.Forbidden, forgedGlobalWrite.StatusCode);
    }

    [Fact]
    public async Task T04_T05_T06_StaffScopeIsolation_MissingPermission_AndUnassignedFacility()
    {
        await using var h = await Harness.CreateAsync();

        // Active facility Staff permitted on FacA
        var okOwn = await h.Client.SendAsync(h.BuildReq(HttpMethod.Get, $"/api/v1/analytics/space-utilization/facility/{h.FacAId}/summary",
            h.StaffFacAId, "Staff", null, Permissions.Analytics.WarehouseHeatmapView, h.FacAId));
        Assert.Equal(HttpStatusCode.OK, okOwn.StatusCode);

        // Denied on FacB (read & mutation)
        var denyForeign = await h.Client.SendAsync(h.BuildReq(HttpMethod.Get, $"/api/v1/analytics/space-utilization/facility/{h.FacBId}/summary",
            h.StaffFacAId, "Staff", null, Permissions.Analytics.WarehouseHeatmapView, h.FacAId));
        Assert.Equal(HttpStatusCode.Forbidden, denyForeign.StatusCode);

        var denyForeignBatch = await h.Client.SendAsync(h.BuildReq(HttpMethod.Get, $"/api/v1/analytics/slotting/batches/{h.BatchFacBId}",
            h.StaffFacAId, "Staff", null, Permissions.Analytics.SlottingView, h.FacAId));
        Assert.Equal(HttpStatusCode.Forbidden, denyForeignBatch.StatusCode);

        var denyForeignRec = await h.Client.SendAsync(h.BuildReq(HttpMethod.Get, $"/api/v1/analytics/slotting/recommendations/{h.RecFacBId}/inspect",
            h.StaffFacAId, "Staff", null, Permissions.Analytics.SlottingView, h.FacAId));
        Assert.Equal(HttpStatusCode.Forbidden, denyForeignRec.StatusCode);

        // Staff missing permission (InvOnly has Inventory.View, not ControlTowerView) -> 403
        var denyNoPerm = await h.Client.SendAsync(h.BuildReq(HttpMethod.Get, $"/api/v1/control-tower/summary?facilityId={h.FacAId}",
            h.StaffInvOnlyId, "Staff", null, Permissions.Inventory.View, h.FacAId));
        Assert.Equal(HttpStatusCode.Forbidden, denyNoPerm.StatusCode);

        // Staff without assigned facility & without MultiFacilityView -> 403
        var denyNoFac = await h.Client.SendAsync(h.BuildReq(HttpMethod.Get, $"/api/v1/control-tower/summary?facilityId={h.FacAId}",
            h.StaffNoFacId, "Staff", null, Permissions.Analytics.ControlTowerView));
        Assert.Equal(HttpStatusCode.Forbidden, denyNoFac.StatusCode);
    }

    [Fact]
    public async Task T07_MultiFacilityView_AllowsForeignRead_RejectsForeignMutation()
    {
        await using var h = await Harness.CreateAsync();
        var perms = string.Join(",", Permissions.Analytics.ControlTowerView, Permissions.Analytics.MultiFacilityView, Permissions.Analytics.AbcPolicyManage, Permissions.Analytics.SlottingManage);

        var okForeignRead = await h.Client.SendAsync(h.BuildReq(HttpMethod.Get, $"/api/v1/control-tower/summary?facilityId={h.FacBId}",
            h.StaffMultiFacId, "Staff", null, perms, h.FacAId));
        Assert.Equal(HttpStatusCode.OK, okForeignRead.StatusCode);

        var denyForeignMutation = await h.Client.SendAsync(h.BuildReq(HttpMethod.Post, $"/api/v1/analytics/abc-classification/facility/{h.FacBId}/calculate-batch",
            h.StaffMultiFacId, "Staff", null, perms, h.FacAId,
            body: new ExecuteAbcClassificationBatchRequest { FacilityId = h.FacBId }));
        Assert.Equal(HttpStatusCode.Forbidden, denyForeignMutation.StatusCode);

        var denyForeignSlottingApprove = await h.Client.SendAsync(h.BuildReq(HttpMethod.Post, $"/api/v1/analytics/slotting/batches/{h.BatchFacBId}/approve",
            h.StaffMultiFacId, "Staff", null, perms, h.FacAId,
            body: new List<Guid>()));
        Assert.Equal(HttpStatusCode.Forbidden, denyForeignSlottingApprove.StatusCode);
    }

    [Fact]
    public async Task T08_T09_T10_ClientScopeIsolation_LiveFacilityAccessRevocation_AndInternalDenial()
    {
        await using var h = await Harness.CreateAsync();
        var clientPerms = string.Join(",", Permissions.Analytics.ControlTowerView, Permissions.Analytics.InventoryHealthView, Permissions.Analytics.TransportationView);

        // Authorized Client1 on FacA (explicit and omitted clientId)
        Assert.Equal(HttpStatusCode.OK, (await h.Client.SendAsync(h.BuildReq(HttpMethod.Get, $"/api/v1/analytics/inventory-health/facility/{h.FacAId}/unified-dashboard?clientId={h.Client1Id}",
            h.Client1UserId, "Client", null, clientPerms, h.FacAId, h.Client1Id))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await h.Client.SendAsync(h.BuildReq(HttpMethod.Get, $"/api/v1/analytics/inventory-health/facility/{h.FacAId}/unified-dashboard",
            h.Client1UserId, "Client", null, clientPerms, h.FacAId, h.Client1Id))).StatusCode);

        // Cross-tenant Client2 rejected
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.SendAsync(h.BuildReq(HttpMethod.Get, $"/api/v1/analytics/inventory-health/facility/{h.FacAId}/unified-dashboard?clientId={h.Client2Id}",
            h.Client1UserId, "Client", null, clientPerms, h.FacAId, h.Client1Id))).StatusCode);

        // Cross-tenant item multi-window rejected
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.SendAsync(h.BuildReq(HttpMethod.Get, $"/api/v1/analytics/sku-velocity/facility/{h.FacAId}/sku/{h.ItemC2Id}/multi-window",
            h.Client1UserId, "Client", null, clientPerms, h.FacAId, h.Client1Id))).StatusCode);

        // Unauthorized facility FacB rejected
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.SendAsync(h.BuildReq(HttpMethod.Get, $"/api/v1/control-tower/summary?facilityId={h.FacBId}&clientId={h.Client1Id}",
            h.Client1UserId, "Client", null, clientPerms, h.FacAId, h.Client1Id))).StatusCode);

        // Internal-only endpoints rejected for Client even with claims
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.SendAsync(h.BuildReq(HttpMethod.Get, $"/api/v1/analytics/inventory-health/facility/{h.FacAId}/topology",
            h.Client1UserId, "Client", null, clientPerms, h.FacAId, h.Client1Id))).StatusCode);

        // Live ClientFacilityAccess revocation immediately blocks both Tier-3 and Tier-2
        using (var scope = h.App.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var cfa = await db.ClientFacilityAccesses.IgnoreQueryFilters().FirstAsync(x => x.ClientId == h.Client1Id && x.FacilityId == h.FacAId);
            cfa.Status = FacilityAccessStatus.Revoked;
            cfa.RevokedAtUtc = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.SendAsync(h.BuildReq(HttpMethod.Get, $"/api/v1/control-tower/summary?facilityId={h.FacAId}&clientId={h.Client1Id}",
            h.Client1UserId, "Client", null, clientPerms, h.FacAId, h.Client1Id))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.SendAsync(h.BuildReq(HttpMethod.Get, $"/api/v1/analytics/transportation/carriers/FEDEX/scorecard?facilityId={h.FacAId}&clientId={h.Client1Id}&startDateUtc=2026-01-01T00:00:00Z&endDateUtc=2026-01-31T00:00:00Z",
            h.Client1UserId, "Client", null, clientPerms, h.FacAId, h.Client1Id))).StatusCode);
    }

    [Fact]
    public async Task T11_HeaderRouteQueryBodyInconsistencies_Return403()
    {
        await using var h = await Harness.CreateAsync();

        // Conflicting X-Facility-Id header vs query
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.SendAsync(h.BuildReq(HttpMethod.Get, $"/api/v1/control-tower/summary?facilityId={h.FacAId}",
            h.StaffFacAId, "Staff", null, Permissions.Analytics.ControlTowerView, h.FacAId, headerFac: h.FacBId))).StatusCode);

        // Conflicting X-Tenant-Id header vs query
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.SendAsync(h.BuildReq(HttpMethod.Get, $"/api/v1/analytics/inventory-health/facility/{h.FacAId}/unified-dashboard?clientId={h.Client1Id}",
            h.SuperAdminId, "Staff", SystemRoles.SuperAdmin, Permissions.Analytics.InventoryHealthView, headerTenant: h.Client2Id))).StatusCode);

        // Conflicting route batchId vs body BatchId on approve-plan
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.SendAsync(h.BuildReq(HttpMethod.Post, $"/api/v1/analytics/slotting/batches/{h.BatchFacAId}/approve-plan",
            h.SuperAdminId, "Staff", SystemRoles.SuperAdmin, Permissions.Analytics.SlottingManage,
            body: new RelocationApprovalRequestDto { BatchId = h.BatchFacBId, ApprovedRecommendationIds = [] }))).StatusCode);

        // Conflicting route facilityId vs body FacilityId on calculate-batch
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.SendAsync(h.BuildReq(HttpMethod.Post, $"/api/v1/analytics/abc-classification/facility/{h.FacAId}/calculate-batch",
            h.SuperAdminId, "Staff", SystemRoles.SuperAdmin, Permissions.Analytics.AbcPolicyManage,
            body: new ExecuteAbcClassificationBatchRequest { FacilityId = h.FacBId }))).StatusCode);
    }

    [Fact]
    public async Task T12_T13_LiveDbDeactivationAndPermissionRevocation_ImmediatelyBlocksWithExistingJwt()
    {
        await using var h = await Harness.CreateAsync();
        var staffPerms = string.Join(",", Permissions.Analytics.ControlTowerView, Permissions.Analytics.TransportationView);

        // Works before revocation
        Assert.Equal(HttpStatusCode.OK, (await h.Client.SendAsync(h.BuildReq(HttpMethod.Get, $"/api/v1/control-tower/summary?facilityId={h.FacAId}",
            h.StaffFacAId, "Staff", null, staffPerms, h.FacAId))).StatusCode);

        // Revoke ControlTowerView + TransportationView in DB while JWT still carries both claims
        using (var scope = h.App.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var toRemove = await db.RolePermissions.IgnoreQueryFilters()
                .Where(rp => rp.RoleId == h.StaffRoleId &&
                             (rp.PermissionKey == Permissions.Analytics.ControlTowerView ||
                              rp.PermissionKey == Permissions.Analytics.TransportationView))
                .ToListAsync();
            db.RolePermissions.RemoveRange(toRemove);
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.SendAsync(h.BuildReq(HttpMethod.Get, $"/api/v1/control-tower/summary?facilityId={h.FacAId}",
            h.StaffFacAId, "Staff", null, staffPerms, h.FacAId))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.SendAsync(h.BuildReq(HttpMethod.Get, $"/api/v1/analytics/transportation/carriers/FEDEX/scorecard?facilityId={h.FacAId}&startDateUtc=2026-01-01T00:00:00Z&endDateUtc=2026-01-31T00:00:00Z",
            h.StaffFacAId, "Staff", null, staffPerms, h.FacAId))).StatusCode);

        // Deactivate StaffMultiFac user in DB -> rejected immediately
        using (var scope = h.App.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var u = await db.Users.IgnoreQueryFilters().FirstAsync(x => x.Id == h.StaffMultiFacId);
            u.Status = UserStatus.Inactive;
            await db.SaveChangesAsync();
        }

        var resp = await h.Client.SendAsync(h.BuildReq(HttpMethod.Get, $"/api/v1/control-tower/summary?facilityId={h.FacAId}",
            h.StaffMultiFacId, "Staff", null, Permissions.Analytics.ControlTowerView, h.FacAId));
        Assert.True(resp.StatusCode == HttpStatusCode.Unauthorized || resp.StatusCode == HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task T14_DriverPrincipal_ExplicitlyDenied403_AcrossAllTiers()
    {
        await using var h = await Harness.CreateAsync();
        var allPerms = string.Join(",", Permissions.Analytics.ControlTowerView, Permissions.Analytics.TransportationView,
            Permissions.Analytics.ProfitabilityView, Permissions.Analytics.MonitoringView, Permissions.Analytics.SlottingView);

        var endpoints = new[]
        {
            $"/api/v1/control-tower/summary?facilityId={h.FacAId}",
            $"/api/v1/analytics/transportation/carriers/FEDEX/scorecard?facilityId={h.FacAId}&startDateUtc=2026-01-01T00:00:00Z&endDateUtc=2026-01-31T00:00:00Z",
            $"/api/v1/analytics/profitability/contributions?facilityId={h.FacAId}&startDateUtc=2026-01-01T00:00:00Z&endDateUtc=2026-01-31T00:00:00Z",
            $"/api/v1/analytics/monitoring/alerts?facilityId={h.FacAId}",
            $"/api/v1/analytics/slotting/facility/{h.FacAId}/batches"
        };

        foreach (var ep in endpoints)
        {
            var resp = await h.Client.SendAsync(h.BuildReq(HttpMethod.Get, ep, h.DriverUserId, "Driver", null, allPerms));
            Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
        }
    }

    [Fact]
    public async Task T15_WorkforceSelfView_AllowsOwnWorker_DeniesOtherWorkerAndFacility()
    {
        await using var h = await Harness.CreateAsync();

        // Denied on another worker
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.SendAsync(h.BuildReq(HttpMethod.Get, $"/api/v1/analytics/workforce/worker/{h.StaffFacAId}",
            h.StaffSelfOnlyId, "Staff", null, Permissions.Analytics.WorkforceSelfView, h.FacAId))).StatusCode);

        // Denied on facility summary (requires WorkforceView)
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.SendAsync(h.BuildReq(HttpMethod.Get, $"/api/v1/analytics/workforce/facility/{h.FacAId}",
            h.StaffSelfOnlyId, "Staff", null, Permissions.Analytics.WorkforceSelfView, h.FacAId))).StatusCode);

        // Permitted on own worker ID
        var ownResp = await h.Client.SendAsync(h.BuildReq(HttpMethod.Get, $"/api/v1/analytics/workforce/worker/{h.StaffSelfOnlyId}",
            h.StaffSelfOnlyId, "Staff", null, Permissions.Analytics.WorkforceSelfView, h.FacAId));
        Assert.Equal(HttpStatusCode.OK, ownResp.StatusCode);
    }

    [Fact]
    public async Task T16_T17_SkuVelocityIngestPermission_ResourceOwnership_AndInternalIngestionPreserved()
    {
        await using var h = await Harness.CreateAsync();

        var validReq = new ProcessInventoryMovementEventRequest
        {
            EventId = Guid.NewGuid(),
            SequenceNumber = 1,
            FacilityId = h.FacAId,
            ClientId = h.Client1Id,
            ItemId = h.ItemC1Id,
            Sku = "SKU-C1",
            EventType = InventoryMovementEventType.OutboundPick,
            Quantity = 10m,
            TimestampUtc = DateTime.UtcNow,
            SourceLocationId = h.LocAId,
            UnitCost = 5m,
            ReferenceNumber = "REF-1",
            IsCanonicalDemand = true
        };

        // Inventory.View alone is rejected (403)
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.SendAsync(h.BuildReq(HttpMethod.Post, "/api/v1/analytics/sku-velocity/movement-events",
            h.StaffInvOnlyId, "Staff", null, Permissions.Inventory.View, h.FacAId, body: validReq))).StatusCode);

        // Cross-client Item rejected (403)
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.SendAsync(h.BuildReq(HttpMethod.Post, "/api/v1/analytics/sku-velocity/movement-events",
            h.StaffFacAId, "Staff", null, Permissions.Analytics.SkuVelocityIngest, h.FacAId,
            body: validReq with { EventId = Guid.NewGuid(), ItemId = h.ItemC2Id }))).StatusCode);

        // Cross-facility Location rejected (403)
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Client.SendAsync(h.BuildReq(HttpMethod.Post, "/api/v1/analytics/sku-velocity/movement-events",
            h.StaffFacAId, "Staff", null, Permissions.Analytics.SkuVelocityIngest, h.FacAId,
            body: validReq with { EventId = Guid.NewGuid(), SourceLocationId = h.LocBId }))).StatusCode);

        // Authorized Staff with dedicated permission & matching resources succeeds (202)
        Assert.Equal(HttpStatusCode.Accepted, (await h.Client.SendAsync(h.BuildReq(HttpMethod.Post, "/api/v1/analytics/sku-velocity/movement-events",
            h.StaffFacAId, "Staff", null, Permissions.Analytics.SkuVelocityIngest, h.FacAId, body: validReq))).StatusCode);

        // Internal operational ingestion via IAnalyticsProjectionService continues to work without HTTP context
        using var scope = h.App.Services.CreateScope();
        var proj = scope.ServiceProvider.GetRequiredService<IAnalyticsProjectionService>();
        await proj.ProcessInventoryMovementEventAsync(
            Guid.NewGuid(), 2, h.FacAId, h.Client1Id, h.ItemC1Id, "SKU-C1", InventoryMovementEventType.OutboundPick, 3m, DateTime.UtcNow, h.LocAId, null, null, 5m, "INTERNAL-REF", true);
    }

    [Fact]
    public async Task T18_T19_RelocationForbiddenAndNullClientIsolation_AndPermissionCatalogSeed()
    {
        Assert.Contains(Permissions.Analytics.SkuVelocityIngest, Permissions.GetAllPermissions());

        await using var h = await Harness.CreateAsync();
        using var scope = h.App.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        // Driver rejected with ForbiddenException
        var driverCtx = new TestCurrentUserContext { UserId = h.DriverUserId, UserType = UserType.Driver };
        var driverSvc = new RelocationRecommendationService(db, driverCtx, NullLogger<RelocationRecommendationService>.Instance);
        await Assert.ThrowsAsync<ForbiddenException>(() => driverSvc.GetBatchesForFacilityAsync(h.FacAId));

        // Client passing clientId: null rejected with ForbiddenException
        var clientCtx = new TestCurrentUserContext { UserId = h.Client1UserId, UserType = UserType.Client, TenantId = h.Client1Id, FacilityId = h.FacAId };
        var clientSvc = new RelocationRecommendationService(db, clientCtx, NullLogger<RelocationRecommendationService>.Instance);
        await Assert.ThrowsAsync<ForbiddenException>(() => clientSvc.GetBatchesForFacilityAsync(h.FacAId, clientId: null));
    }
}
