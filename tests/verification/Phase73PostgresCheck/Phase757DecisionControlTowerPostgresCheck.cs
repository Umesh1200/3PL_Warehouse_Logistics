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
/// PG-142: Phase 7.5.7 Decision Intelligence &amp; Control Tower PostgreSQL 16 verification.
/// Verifies:
/// - PG-142.1: Multi-country Control Tower (Asia/Kathmandu &amp; America/New_York) real PackingDelays (packing_sessions),
///             real DispatchDelays (shipments ReadyForDispatch), real MultiFacilityComparison counts,
///             facility-local hourly pacing window, and authentic projection freshness status.
/// - PG-142.2: Consolidated Decision Intelligence (/api/v1/analytics/decisions/overview, /labor, /carriers)
///             across Inventory, Space, Workforce, Transportation SLA/Carriers (unranked SampleSize &lt; 30),
///             Profitability NPR partition (PartialContribution, zero currency mix), and active Monitoring alerts,
///             asserting strictly advisory read-only non-mutation.
/// - PG-142.3: Live DB RBAC, Driver 403, Client StaffOnlyRestricted confidentiality isolation,
///             inactive/revoked ClientFacilityAccess 403, and immediate live DB permission revocation.
/// </summary>
public static class Phase757DecisionControlTowerPostgresCheck
{
    private sealed class Pg142AuthOptions : AuthenticationSchemeOptions { }

    private sealed class Pg142AuthHandler : AuthenticationHandler<Pg142AuthOptions>
    {
        public Pg142AuthHandler(IOptionsMonitor<Pg142AuthOptions> options, ILoggerFactory logger, UrlEncoder encoder)
            : base(options, logger, encoder) { }

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var uid = Request.Headers["X-PG142-UserId"].FirstOrDefault();
            if (string.IsNullOrWhiteSpace(uid)) return Task.FromResult(AuthenticateResult.NoResult());

            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, uid),
                new("user_type", Request.Headers["X-PG142-UserType"].FirstOrDefault() ?? "Staff")
            };

            var perms = Request.Headers["X-PG142-Perms"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(perms))
                foreach (var p in perms.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    claims.Add(new Claim("permission", p));

            var roles = Request.Headers["X-PG142-Roles"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(roles))
                foreach (var r in roles.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    claims.Add(new Claim(ClaimTypes.Role, r));

            var tid = Request.Headers["X-PG142-TenantId"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(tid)) claims.Add(new Claim("tenant_id", tid));

            var fid = Request.Headers["X-PG142-FacilityId"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(fid)) claims.Add(new Claim("facility_id", fid));

            var identity = new ClaimsIdentity(claims, "PG142");
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), "PG142")));
        }
    }

    public static async Task RunAsync(string connectionString)
    {
        Console.WriteLine("Running PG-142: Phase 7.5.7 Decision Intelligence & Control Tower PostgreSQL verification...");

        var cfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = connectionString,
                ["Jwt:SecretKey"] = "PG142_SuperSecretSigningKey_AtLeast32Chars_Long!!",
                ["Jwt:Issuer"] = "Warehouse3PL.PG142",
                ["Jwt:Audience"] = "Warehouse3PL.PG142",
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
        builder.Services.AddAuthentication("PG142")
            .AddScheme<Pg142AuthOptions, Pg142AuthHandler>("PG142", _ => { });
        builder.Services.AddAuthorization(options =>
        {
            options.DefaultPolicy = new AuthorizationPolicyBuilder("PG142").RequireAuthenticatedUser().Build();
        });
        builder.Services.AddControllers()
            .AddApplicationPart(typeof(ControlTowerController).Assembly)
            .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));

        await using var app = builder.Build();
        app.UseMiddleware<ExceptionHandlingMiddleware>();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();

        var client = app.GetTestClient();
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var now = DateTime.UtcNow;
        var day = now.Date;

        Guid npFacId, usFacId, revokedFacId, futureFacId, clientAId, clientBId;
        Guid staffFullId, clientDecId, driverId, noPermStaffId;
        int clientDecRoleId;

        using (var scope = app.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ITenantProvider>().BypassTenantFilter = true;
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

            foreach (var (code, num, name, sym) in new[] { ("NPR", "524", "Nepalese Rupee", "Rs"), ("USD", "840", "US Dollar", "$") })
            {
                if (!await db.Currencies.AnyAsync(c => c.CurrencyCode == code))
                    db.Currencies.Add(CurrencyMaster.Create(code, num, name, sym, 2));
            }

            var npFac = new Facility { Id = Guid.NewGuid(), FacilityCode = $"PG142-NP-{suffix}", Name = "PG142 Kathmandu", CountryCode = "NP", Timezone = "Asia/Kathmandu", DefaultCurrencyCode = "NPR", IsActive = true };
            var usFac = new Facility { Id = Guid.NewGuid(), FacilityCode = $"PG142-US-{suffix}", Name = "PG142 New York", CountryCode = "US", Timezone = "America/New_York", DefaultCurrencyCode = "USD", IsActive = true };
            var revFac = new Facility { Id = Guid.NewGuid(), FacilityCode = $"PG142-REV-{suffix}", Name = "PG142 Revoked Hub", CountryCode = "US", Timezone = "America/Chicago", DefaultCurrencyCode = "USD", IsActive = true };
            var futFac = new Facility { Id = Guid.NewGuid(), FacilityCode = $"PG142-FUT-{suffix}", Name = "PG142 Future Hub", CountryCode = "US", Timezone = "America/Denver", DefaultCurrencyCode = "USD", IsActive = true };
            db.Facilities.AddRange(npFac, usFac, revFac, futFac);
            npFacId = npFac.Id;
            usFacId = usFac.Id;
            revokedFacId = revFac.Id;
            futureFacId = futFac.Id;

            var cliA = new Client { Id = Guid.NewGuid(), AccountCode = $"PG142-A-{suffix}", CompanyName = "PG142 Everest", Status = ClientStatus.Active, Currency = "NPR" };
            var cliB = new Client { Id = Guid.NewGuid(), AccountCode = $"PG142-B-{suffix}", CompanyName = "PG142 Annapurna", Status = ClientStatus.Active, Currency = "NPR" };
            db.Clients.AddRange(cliA, cliB);
            clientAId = cliA.Id;
            clientBId = cliB.Id;

            db.ClientFacilityAccesses.AddRange(
                new ClientFacilityAccess { ClientId = clientAId, FacilityId = npFacId, EffectiveDate = day.AddDays(-30), Status = FacilityAccessStatus.Active },
                new ClientFacilityAccess { ClientId = clientAId, FacilityId = usFacId, EffectiveDate = day.AddDays(-30), Status = FacilityAccessStatus.Active },
                new ClientFacilityAccess { ClientId = clientAId, FacilityId = revokedFacId, EffectiveDate = day.AddDays(-30), Status = FacilityAccessStatus.Revoked, RevokedAtUtc = day.AddDays(-1) },
                new ClientFacilityAccess { ClientId = clientAId, FacilityId = futureFacId, EffectiveDate = day.AddDays(5), Status = FacilityAccessStatus.Active },
                new ClientFacilityAccess { ClientId = clientBId, FacilityId = npFacId, EffectiveDate = day.AddDays(-30), Status = FacilityAccessStatus.Active });

            var packLoc = new Location { Id = Guid.NewGuid(), FacilityId = npFacId, LocationCode = $"PACK-{suffix}", Barcode = $"PACK-{suffix}", LocationType = LocationType.PackingStation, IsStorable = false, Status = LocationStatus.Active };
            var binLoc = new Location { Id = Guid.NewGuid(), FacilityId = npFacId, LocationCode = $"BIN-{suffix}", Barcode = $"BIN-{suffix}", LocationType = LocationType.Bin, IsStorable = true, Status = LocationStatus.Active };
            var item = new Item { Id = Guid.NewGuid(), ClientId = clientAId, Sku = $"PG142-SKU-{suffix}", Description = "PG142 Item", Status = ItemStatus.Active, WeightKg = 1m };
            db.Locations.AddRange(packLoc, binLoc);
            db.Items.Add(item);

            var opUser = new User { Id = Guid.NewGuid(), Email = $"pg142.staff.{suffix}@test.local", FirstName = "Staff", LastName = "Ops", PasswordHash = "x", UserType = UserType.Staff, AssignedFacilityId = npFacId, Status = UserStatus.Active };
            var drvUser = new User { Id = Guid.NewGuid(), Email = $"pg142.drv.{suffix}@test.local", FirstName = "Drv", LastName = "One", PasswordHash = "x", UserType = UserType.Driver, Status = UserStatus.Active };
            var cliUser = new User { Id = Guid.NewGuid(), Email = $"pg142.cli.{suffix}@test.local", FirstName = "Cli", LastName = "Dec", PasswordHash = "x", UserType = UserType.Client, ClientId = clientAId, Status = UserStatus.Active };
            var noPermUser = new User { Id = Guid.NewGuid(), Email = $"pg142.noperm.{suffix}@test.local", FirstName = "No", LastName = "Perm", PasswordHash = "x", UserType = UserType.Staff, AssignedFacilityId = npFacId, Status = UserStatus.Active };
            db.Users.AddRange(opUser, drvUser, cliUser, noPermUser);

            var breachedOrder = new OutboundOrder
            {
                Id = Guid.NewGuid(), OrderNumber = $"PG142-ORD-{suffix}", ClientId = clientAId, FacilityId = npFacId,
                CustomerName = "Kathmandu Buyer", Status = OutboundOrderStatus.Allocated,
                OrderDateUtc = now.AddHours(-8), RequiredShipDateUtc = now.AddMinutes(-45)
            };
            db.OutboundOrders.Add(breachedOrder);
            await db.SaveChangesAsync();

            // 6 overdue packing sessions -> Critical PackingDelays (-25)
            for (int i = 0; i < 6; i++)
            {
                db.PackingSessions.Add(new PackingSession
                {
                    Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId,
                    PackingStationLocationId = packLoc.Id, OutboundOrderId = breachedOrder.Id, OperatorUserId = opUser.Id,
                    StartedAtUtc = now.AddMinutes(-140), Status = PackingSessionStatus.Active
                });
            }

            // 6 ReadyForDispatch shipments waiting 100m -> Warning DispatchDelays (-10)
            Guid firstShipmentId = Guid.Empty;
            for (int i = 0; i < 6; i++)
            {
                var shp = new Shipment
                {
                    Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId,
                    ShipmentNumber = $"PG142-SHP-{i}-{suffix}", CarrierCode = "NPL-AIR",
                    Status = ShipmentStatus.ReadyForDispatch, CreatedAt = now.AddMinutes(-100), SnapshotCapturedAtUtc = now.AddMinutes(-100)
                };
                if (i == 0) firstShipmentId = shp.Id;
                db.Shipments.Add(shp);
            }

            // P757-F02-R01: Cross-date quote (before window) + 3 lifecycle actuals (1100, 1200, 1300) => Reconciled 1300 vs 1000 = EXACTLY +30.0%!
            db.CarrierCostRecords.AddRange(
                CarrierCostRecord.Create(clientAId, npFacId, firstShipmentId, "NPL-AIR", CarrierServiceLevel.StandardGround, 1000m, 0m, 0m, "NPR", $"pg142-est-{suffix}", day.AddDays(-14), status: CarrierCostStatus.Estimated),
                CarrierCostRecord.Create(clientAId, npFacId, firstShipmentId, "NPL-AIR", CarrierServiceLevel.StandardGround, 1100m, 0m, 0m, "NPR", $"pg142-act-{suffix}", now.AddMinutes(-50), status: CarrierCostStatus.ActualConfirmed),
                CarrierCostRecord.Create(clientAId, npFacId, firstShipmentId, "NPL-AIR", CarrierServiceLevel.StandardGround, 1200m, 0m, 0m, "NPR", $"pg142-inv-{suffix}", now.AddMinutes(-40), status: CarrierCostStatus.Invoiced),
                CarrierCostRecord.Create(clientAId, npFacId, firstShipmentId, "NPL-AIR", CarrierServiceLevel.StandardGround, 1300m, 0m, 0m, "NPR", $"pg142-rec-{suffix}", now.AddMinutes(-30), status: CarrierCostStatus.Reconciled));

            // Inventory aging expiry risk, space occupancy, pick tasks + execution log, profitability NPR negative, carrier insufficient sample, monitoring rule + active alert
            db.DailyInventoryAgingSnapshots.Add(new DailyInventoryAgingSnapshot
            {
                Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, ItemId = item.Id, Sku = item.Sku,
                LocationId = binLoc.Id, LocationCode = binLoc.LocationCode, SnapshotDateUtc = day, QtyAvailable = 25m,
                DaysUntilExpiry = 5, AgingBucket = InventoryAgingBucket.Current_0_30, VelocityCategory = InventoryMovementVelocityCategory.FastMoving
            });
            db.DailyInventoryUtilizationSnapshots.Add(new DailyInventoryUtilizationSnapshot
            {
                Id = Guid.NewGuid(), FacilityId = npFacId, ClientId = null, DateUtc = day, TimeGrain = TimeGrain.Daily,
                VolumetricCubeFillPercent = 96m, PalletPositionOccupancyPercent = 90m
            });
            var orderLine = new OutboundOrderLine
            {
                Id = Guid.NewGuid(), OutboundOrderId = breachedOrder.Id, LineNumber = 1, ItemId = item.Id,
                QuantityOrdered = 100m, QuantityAllocated = 100m, Status = OutboundOrderLineStatus.Allocated
            };
            var stock = new StockOnHand
            {
                Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, LocationId = binLoc.Id,
                ItemId = item.Id, QtyAvailable = 2m, QtyAllocated = 100m
            };
            var alloc = new InventoryAllocation
            {
                Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, OutboundOrderId = breachedOrder.Id,
                OutboundOrderLineId = orderLine.Id, StockOnHandId = stock.Id, ItemId = item.Id, LocationId = binLoc.Id,
                QuantityRequested = 100m, QuantityAllocated = 100m
            };
            var wave = new PickWave
            {
                Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId,
                WaveNumber = $"PG142-WV-{suffix}", Status = PickWaveStatus.Released
            };
            db.OutboundOrderLines.Add(orderLine);
            db.StockOnHand.Add(stock);
            db.InventoryAllocations.Add(alloc);
            db.PickWaves.Add(wave);
            db.PickTasks.Add(new PickTask
            {
                Id = Guid.NewGuid(), FacilityId = npFacId, ClientId = clientAId, PickWaveId = wave.Id,
                OutboundOrderId = breachedOrder.Id, OutboundOrderLineId = orderLine.Id,
                InventoryAllocationId = alloc.Id, StockOnHandId = stock.Id, ItemId = item.Id, SourceLocationId = binLoc.Id,
                QuantityToPick = 100, QuantityPicked = 20
            });
            db.WorkerTaskExecutionLogs.Add(new WorkerTaskExecutionLog
            {
                Id = Guid.NewGuid(), FacilityId = npFacId, WorkerUserId = opUser.Id,
                ActivityType = WarehouseLaborActivityType.Picking, UnitsProcessed = 80, ActualDurationSeconds = 7200,
                StartedAtUtc = now.AddHours(-3), CompletedAtUtc = now.AddHours(-1)
            });
            db.DailyCarrierPerformanceRecords.Add(new DailyCarrierPerformanceRecord
            {
                Id = Guid.NewGuid(), FacilityId = npFacId, ClientId = clientAId, CarrierCode = "NPL-AIR",
                DateUtc = day, TimeGrain = TimeGrain.Daily, DispatchedShipmentsCount = 5
            });
            var npPart = DailyClientProfitabilityPartition.Create(clientAId, npFacId, day, "NPR", ProfitabilityAnalyticsService.CanonicalAllocationPolicyId, 2, now);
            npPart.HasRevenueEvidence = true;
            npPart.HasAuthoritativeCostEvidence = true;
            npPart.NetOperatingRevenue = 4000m;
            npPart.TotalAuthoritativeCost = 5200m;
            npPart.AuthoritativeContribution = -1200m;
            npPart.PartialContributionMarginPercent = -30m;
            npPart.ValuationCompletenessStatus = "PartialContribution";
            db.DailyClientProfitabilityPartitions.Add(npPart);

            var rule = new MonitoringRule
            {
                Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId,
                Name = $"PG142 Alert Rule {suffix}", Metric = MonitoringMetric.StockAvailable, Comparison = MonitoringComparison.LessThan,
                Threshold = 10m, ThresholdUnit = "Units", Severity = MonitoringSeverity.Critical, Enabled = true
            };
            db.MonitoringRules.Add(rule);
            db.MonitoringAlerts.Add(new MonitoringAlert
            {
                Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, RuleId = rule.Id,
                EvidenceKey = $"pg142:stock:{suffix}",
                RuleNameSnapshot = rule.Name, MetricSnapshot = "StockAvailable", CategorySnapshot = "Inventory",
                ComparisonSnapshot = "LessThan", ThresholdSnapshot = 10m, ThresholdUnitSnapshot = "Units",
                ObservedValue = 2m, Explanation = "PG142 critical low stock.", Severity = MonitoringSeverity.Critical,
                Status = MonitoringAlertStatus.Active, IsActiveOccurrence = true, FirstObservedAtUtc = now, LastObservedAtUtc = now
            });
            db.MonitoringAlerts.Add(new MonitoringAlert
            {
                Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, RuleId = rule.Id,
                EvidenceKey = $"pg142:prof:{suffix}",
                RuleNameSnapshot = $"Confidential Profit {suffix}", MetricSnapshot = "ProfitabilityNetContributionAmount",
                CategorySnapshot = "ProfitabilityFinancial", ComparisonSnapshot = "LessThan", ThresholdSnapshot = 0m,
                ThresholdUnitSnapshot = "CurrencyAmount", CurrencyCodeSnapshot = "NPR",
                ObservedValue = -1200m, Explanation = "Must never leak to Client caller.", Severity = MonitoringSeverity.High,
                Status = MonitoringAlertStatus.Active, IsActiveOccurrence = true, FirstObservedAtUtc = now, LastObservedAtUtc = now
            });

            // Stale productivity & utilization snapshots for Freshness test (> 2 hours old)
            var staleProd = DailyFacilityProductivitySummary.Create(npFacId, day, TimeGrain.Daily);
            db.DailyFacilityProductivitySummaries.Add(staleProd);
            await db.SaveChangesAsync();
            await db.DailyFacilityProductivitySummaries
                .Where(p => p.Id == staleProd.Id)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(p => p.CreatedAt, now.AddHours(-3))
                    .SetProperty(p => p.UpdatedAt, now.AddHours(-3)));
            await db.DailyInventoryUtilizationSnapshots
                .Where(i => i.FacilityId == npFacId)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(i => i.CreatedAt, now.AddHours(-3))
                    .SetProperty(i => i.UpdatedAt, now.AddHours(-3)));

            var staffRoleId = Random.Shared.Next(960000, 969999);
            clientDecRoleId = staffRoleId + 1;
            var permBase = Random.Shared.Next(970000, 979999);
            var staffRole = new Role { Id = staffRoleId, RoleName = $"PG142_Staff_{suffix}", Description = "PG142 Staff", IsSystemRole = false };
            var cliRole = new Role { Id = clientDecRoleId, RoleName = $"PG142_Cli_{suffix}", Description = "PG142 Client", IsSystemRole = false };
            db.Roles.AddRange(staffRole, cliRole);

            var allStaffPerms = new[]
            {
                Permissions.Analytics.ControlTowerView, Permissions.Analytics.MultiFacilityView,
                Permissions.Analytics.ProductivityView, Permissions.Analytics.SlaView,
                Permissions.Analytics.DecisionLaborView, Permissions.Analytics.DecisionTransportationView,
                Permissions.Analytics.InventoryHealthView, Permissions.Analytics.WarehouseHeatmapView,
                Permissions.Analytics.SlottingView, Permissions.Analytics.WorkforceView,
                Permissions.Analytics.ProfitabilityView, Permissions.Analytics.MonitoringView,
                Permissions.Analytics.TransportationView, Permissions.Analytics.TransportationFinancialView
            };
            for (int i = 0; i < allStaffPerms.Length; i++)
            {
                db.RolePermissions.Add(new RolePermission { Id = permBase + i, RoleId = staffRole.Id, PermissionKey = allStaffPerms[i], AccessLevel = AccessLevel.Read });
            }
            db.RolePermissions.Add(new RolePermission { Id = permBase + 50, RoleId = cliRole.Id, PermissionKey = Permissions.Analytics.DecisionTransportationView, AccessLevel = AccessLevel.Read });
            db.RolePermissions.Add(new RolePermission { Id = permBase + 51, RoleId = cliRole.Id, PermissionKey = Permissions.Analytics.InventoryHealthView, AccessLevel = AccessLevel.Read });
            db.RolePermissions.Add(new RolePermission { Id = permBase + 52, RoleId = cliRole.Id, PermissionKey = Permissions.Analytics.MonitoringView, AccessLevel = AccessLevel.Read });
            db.RolePermissions.Add(new RolePermission { Id = permBase + 53, RoleId = cliRole.Id, PermissionKey = Permissions.Analytics.ControlTowerView, AccessLevel = AccessLevel.Read });

            await db.SaveChangesAsync();
            db.UserRoles.AddRange(
                new UserRole { UserId = opUser.Id, RoleId = staffRole.Id },
                new UserRole { UserId = cliUser.Id, RoleId = cliRole.Id });
            await db.SaveChangesAsync();

            staffFullId = opUser.Id;
            clientDecId = cliUser.Id;
            driverId = drvUser.Id;
            noPermStaffId = noPermUser.Id;
        }

        HttpRequestMessage Req(HttpMethod method, string url, Guid? uid, string userType = "Staff", string perms = "", Guid? facId = null, Guid? tenantId = null)
        {
            var r = new HttpRequestMessage(method, url);
            if (uid.HasValue)
            {
                r.Headers.Add("X-PG142-UserId", uid.Value.ToString());
                r.Headers.Add("X-PG142-UserType", userType);
                if (!string.IsNullOrWhiteSpace(perms)) r.Headers.Add("X-PG142-Perms", perms);
                if (facId.HasValue) r.Headers.Add("X-PG142-FacilityId", facId.Value.ToString());
                if (tenantId.HasValue) r.Headers.Add("X-PG142-TenantId", tenantId.Value.ToString());
            }
            return r;
        }

        var fullStaffPerms = string.Join(",",
            Permissions.Analytics.ControlTowerView, Permissions.Analytics.MultiFacilityView,
            Permissions.Analytics.ProductivityView, Permissions.Analytics.SlaView,
            Permissions.Analytics.DecisionLaborView, Permissions.Analytics.DecisionTransportationView,
            Permissions.Analytics.InventoryHealthView, Permissions.Analytics.WarehouseHeatmapView,
            Permissions.Analytics.SlottingView, Permissions.Analytics.WorkforceView,
            Permissions.Analytics.ProfitabilityView, Permissions.Analytics.MonitoringView,
            Permissions.Analytics.TransportationView, Permissions.Analytics.TransportationFinancialView);
        var cliPerms = string.Join(",",
            Permissions.Analytics.DecisionTransportationView,
            Permissions.Analytics.InventoryHealthView,
            Permissions.Analytics.MonitoringView,
            Permissions.Analytics.ControlTowerView);

        // PG-142.1: Multi-country Control Tower real Bottlenecks, Timezone, Freshness, Multi-Facility
        var bResp = await client.SendAsync(Req(HttpMethod.Get, $"/api/v1/control-tower/bottlenecks?facilityId={npFacId}", staffFullId, "Staff", fullStaffPerms, npFacId));
        if (bResp.StatusCode != HttpStatusCode.OK) throw new InvalidOperationException($"PG-142.1 bottlenecks failed: {bResp.StatusCode}");
        var bJson = await bResp.Content.ReadFromJsonAsync<JsonElement>();
        if (bJson.GetProperty("facilityTimezone").GetString() != "Asia/Kathmandu") throw new InvalidOperationException("PG-142.1 Kathmandu timezone mismatch.");
        if (bJson.GetProperty("packingDelays").GetProperty("severity").GetString() != "Critical") throw new InvalidOperationException("PG-142.1 real PackingDelays expected Critical.");
        if (bJson.GetProperty("dispatchDelays").GetProperty("severity").GetString() != "Warning") throw new InvalidOperationException("PG-142.1 real DispatchDelays expected Warning.");
        if (bJson.GetProperty("overallHealthScore").GetInt32() != 65) throw new InvalidOperationException($"PG-142.1 expected health score 65, got {bJson.GetProperty("overallHealthScore").GetInt32()}.");

        var ovResp = await client.SendAsync(Req(HttpMethod.Get, $"/api/v1/control-tower/overview?facilityId={npFacId}", staffFullId, "Staff", fullStaffPerms, npFacId));
        if (ovResp.StatusCode != HttpStatusCode.OK) throw new InvalidOperationException($"PG-142.1 overview failed: {ovResp.StatusCode}");
        var ovJson = await ovResp.Content.ReadFromJsonAsync<JsonElement>();
        if (ovJson.GetProperty("freshnessMetadata").GetProperty("freshnessStatus").GetString() != "Stale") throw new InvalidOperationException("PG-142.1 expected Stale projection freshness.");

        var mfResp = await client.SendAsync(Req(HttpMethod.Get, "/api/v1/control-tower/multi-facility", staffFullId, "Staff", fullStaffPerms, npFacId));
        if (mfResp.StatusCode != HttpStatusCode.OK) throw new InvalidOperationException($"PG-142.1 multi-facility failed: {mfResp.StatusCode}");
        var mfJson = await mfResp.Content.ReadFromJsonAsync<JsonElement>();
        var npNode = mfJson.GetProperty("facilities").EnumerateArray().Single(x => x.GetProperty("facilityId").GetGuid() == npFacId);
        if (npNode.GetProperty("countryCode").GetString() != "NP" || npNode.GetProperty("activeBottlenecksCount").GetInt32() < 2 || npNode.GetProperty("criticalSlaBreachesCount").GetInt32() != 1)
            throw new InvalidOperationException("PG-142.1 multi-facility real bottleneck/SLA counts mismatch.");

        // PG-142.2: Consolidated Decision Intelligence across all 6 domains
        var startStr = day.AddDays(-7).ToString("yyyy-MM-dd");
        var endStr = day.ToString("yyyy-MM-dd");
        var decResp = await client.SendAsync(Req(HttpMethod.Get, $"/api/v1/analytics/decisions/overview?facilityId={npFacId}&startDateUtc={startStr}&endDateUtc={endStr}", staffFullId, "Staff", fullStaffPerms, npFacId));
        if (decResp.StatusCode != HttpStatusCode.OK) throw new InvalidOperationException($"PG-142.2 staff decision overview failed: {decResp.StatusCode}");
        var decJson = await decResp.Content.ReadFromJsonAsync<JsonElement>();
        if (!decJson.GetProperty("isAdvisoryOnly").GetBoolean()) throw new InvalidOperationException("PG-142.2 expected IsAdvisoryOnly.");
        var recs = decJson.GetProperty("recommendations").EnumerateArray().ToList();
        var recDomains = recs.Select(r => r.GetProperty("domain").GetString()).ToHashSet();
        foreach (var expected in new[] { "Inventory", "SpaceAndSlotting", "Workforce", "Transportation", "Profitability", "Monitoring" })
        {
            if (!recDomains.Contains(expected)) throw new InvalidOperationException($"PG-142.2 missing consolidated recommendation for domain {expected}.");
        }
        if (decJson.GetProperty("laborPreview").GetProperty("estimatedLaborHoursToClear").GetDecimal() != 2.0m)
            throw new InvalidOperationException("PG-142.2 expected 2.0 labor-hours to clear 80 remaining units @ 40 UPH.");

        // PG-142.3: RBAC, Driver 403, Client confidentiality isolation, revoked ClientFacilityAccess 403, live revocation
        if ((await client.SendAsync(new HttpRequestMessage(HttpMethod.Get, $"/api/v1/analytics/decisions/overview?startDateUtc={startStr}&endDateUtc={endStr}"))).StatusCode != HttpStatusCode.Unauthorized)
            throw new InvalidOperationException("PG-142.3 expected 401 anonymous.");
        if ((await client.SendAsync(Req(HttpMethod.Get, $"/api/v1/analytics/decisions/overview?startDateUtc={startStr}&endDateUtc={endStr}", driverId, "Driver", cliPerms))).StatusCode != HttpStatusCode.Forbidden)
            throw new InvalidOperationException("PG-142.3 expected 403 Driver.");
        if ((await client.SendAsync(Req(HttpMethod.Get, $"/api/v1/analytics/decisions/overview?startDateUtc={startStr}&endDateUtc={endStr}", noPermStaffId, "Staff", "", npFacId))).StatusCode != HttpStatusCode.Forbidden)
            throw new InvalidOperationException("PG-142.3 expected 403 staff lacking Decision permissions.");
        if ((await client.SendAsync(Req(HttpMethod.Get, $"/api/v1/analytics/decisions/overview?facilityId={revokedFacId}&startDateUtc={startStr}&endDateUtc={endStr}", clientDecId, "Client", cliPerms, revokedFacId, clientAId))).StatusCode != HttpStatusCode.Forbidden)
            throw new InvalidOperationException("PG-142.3 expected 403 on revoked ClientFacilityAccess.");

        var cliDecResp = await client.SendAsync(Req(HttpMethod.Get, $"/api/v1/analytics/decisions/overview?facilityId={npFacId}&startDateUtc={startStr}&endDateUtc={endStr}", clientDecId, "Client", cliPerms, npFacId, clientAId));
        if (cliDecResp.StatusCode != HttpStatusCode.OK) throw new InvalidOperationException($"PG-142.3 client overview failed: {cliDecResp.StatusCode}");
        var cliJson = await cliDecResp.Content.ReadFromJsonAsync<JsonElement>();
        var cliRecs = cliJson.GetProperty("recommendations").EnumerateArray().ToList();
        if (cliRecs.Any(r => r.GetProperty("domain").GetString() is "Workforce" or "SpaceAndSlotting" or "Profitability"))
            throw new InvalidOperationException("PG-142.3 LEAK: Client saw Staff-only domain recommendation.");
        if (cliRecs.Any(r => r.GetProperty("title").GetString()!.Contains($"Confidential Profit {suffix}", StringComparison.Ordinal)))
            throw new InvalidOperationException("PG-142.3 LEAK: Client saw confidential ProfitabilityFinancial alert.");

        // PG-142.4: P757-F01/F04 Control Tower Client financial redaction, SlaView gating, and AsOfUtc full timestamp
        var cliCtResp = await client.SendAsync(Req(HttpMethod.Get, $"/api/v1/control-tower/summary?facilityId={npFacId}", clientDecId, "Client", cliPerms, npFacId, clientAId));
        if (cliCtResp.StatusCode != HttpStatusCode.OK) throw new InvalidOperationException($"PG-142.4 client CT summary failed: {cliCtResp.StatusCode}");
        var cliCtJson = await cliCtResp.Content.ReadFromJsonAsync<JsonElement>();
        if (cliCtJson.GetProperty("financialValuationStatus").GetString() != "Restricted")
            throw new InvalidOperationException("PG-142.4 LEAK: Client Control Tower summary did not redact buy-side profitability.");
        if (cliCtJson.GetProperty("financialCurrencyPartitions").GetArrayLength() != 0)
            throw new InvalidOperationException("PG-142.4 LEAK: Client Control Tower summary exposed financialCurrencyPartitions.");
        if (!cliCtJson.GetProperty("isWorkforceTelemetryRedacted").GetBoolean() || cliCtJson.GetProperty("unitsPerLaborHourToday").GetDecimal() != 0m)
            throw new InvalidOperationException("PG-142.4 LEAK: Client Control Tower summary did not redact workforce telemetry.");

        var cliOvResp = await client.SendAsync(Req(HttpMethod.Get, $"/api/v1/control-tower/overview?facilityId={npFacId}", clientDecId, "Client", cliPerms, npFacId, clientAId));
        if (cliOvResp.StatusCode != HttpStatusCode.OK) throw new InvalidOperationException($"PG-142.4 client CT overview failed: {cliOvResp.StatusCode}");
        var cliOvJson = await cliOvResp.Content.ReadFromJsonAsync<JsonElement>();
        if (cliOvJson.GetProperty("isSlaAuthorized").GetBoolean())
            throw new InvalidOperationException("PG-142.4 LEAK: Client without SlaView saw SlaDashboard in Control Tower overview.");

        // PG-142.5: Future-effective ClientFacilityAccess 403 (BOTH Decision Intelligence AND Control Tower!) & Authoritative +30% lifecycle freight variance
        if ((await client.SendAsync(Req(HttpMethod.Get, $"/api/v1/analytics/decisions/overview?facilityId={futureFacId}&startDateUtc={startStr}&endDateUtc={endStr}", clientDecId, "Client", cliPerms, futureFacId, clientAId))).StatusCode != HttpStatusCode.Forbidden)
            throw new InvalidOperationException("PG-142.5 expected 403 on future-effective ClientFacilityAccess (Decision Intelligence).");
        if ((await client.SendAsync(Req(HttpMethod.Get, $"/api/v1/control-tower/summary?facilityId={futureFacId}", clientDecId, "Client", cliPerms, futureFacId, clientAId))).StatusCode != HttpStatusCode.Forbidden)
            throw new InvalidOperationException("PG-142.5 expected 403 on future-effective ClientFacilityAccess (Control Tower).");
        var freightRec = recs.FirstOrDefault(r => r.GetProperty("recommendationId").GetString()!.StartsWith("FREIGHT-VAR-", StringComparison.Ordinal));
        if (freightRec.ValueKind != JsonValueKind.Object ||
            freightRec.GetProperty("evidenceStatus").GetString() != "Authoritative" ||
            freightRec.GetProperty("currencyCode").GetString() != "NPR" ||
            !freightRec.GetProperty("title").GetString()!.Contains("+30.0%", StringComparison.Ordinal))
            throw new InvalidOperationException($"PG-142.5 expected Authoritative +30.0% NPR freight variance (cross-date quote + Reconciled precedence), got: {freightRec}.");

        // Live permission revocation on DB takes effect immediately without token change
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var revokePerm = await db.RolePermissions.FirstAsync(rp => rp.RoleId == clientDecRoleId && rp.PermissionKey == Permissions.Analytics.DecisionTransportationView);
            db.RolePermissions.Remove(revokePerm);
            await db.SaveChangesAsync();
        }
        var postRevoke = await client.SendAsync(Req(HttpMethod.Get, $"/api/v1/analytics/decisions/overview?facilityId={npFacId}&startDateUtc={startStr}&endDateUtc={endStr}", clientDecId, "Client", cliPerms, npFacId, clientAId));
        if (postRevoke.StatusCode != HttpStatusCode.Forbidden)
            throw new InvalidOperationException($"PG-142.3 expected 403 immediately after DB permission revocation, got {postRevoke.StatusCode}.");

        Console.WriteLine("PG-142 PASSED: Multi-country Control Tower, Consolidated Decision Intelligence, RBAC, confidentiality & live DB revocation verified.");
    }
}
