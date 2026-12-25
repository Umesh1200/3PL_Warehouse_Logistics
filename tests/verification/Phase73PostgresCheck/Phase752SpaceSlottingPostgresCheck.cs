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
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Analytics;
using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Inventory;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Infrastructure;
using Warehouse3PL.Infrastructure.Authentication;
using Warehouse3PL.Infrastructure.Authorization;
using Warehouse3PL.Infrastructure.Persistence;
using Warehouse3PL.Infrastructure.Services.Analytics;
using Warehouse3PL.WebApi.Controllers;
using Warehouse3PL.WebApi.Middleware;

/// <summary>
/// PG-137: Phase 7.5.2 Space Utilization, Slotting Optimization, 2D Geometric Packing,
/// Multi-Country Slotting Economics &amp; Product Affinity PostgreSQL 16 Verification.
/// </summary>
public static class Phase752SpaceSlottingPostgresCheck
{
    private sealed class Pg137AuthOptions : AuthenticationSchemeOptions { }

    private sealed class Pg137AuthHandler(
        IOptionsMonitor<Pg137AuthOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<Pg137AuthOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-PG137-UserId", out var uid) || string.IsNullOrWhiteSpace(uid))
                return Task.FromResult(AuthenticateResult.NoResult());

            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, uid.ToString()),
                new(ClaimTypes.Email, Request.Headers["X-PG137-Email"].FirstOrDefault() ?? "pg137@test.local"),
                new("user_type", Request.Headers["X-PG137-UserType"].FirstOrDefault() ?? "Staff")
            };

            var perms = Request.Headers["X-PG137-Perms"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(perms))
            {
                foreach (var p in perms.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    claims.Add(new Claim("permission", p));
            }

            var fid = Request.Headers["X-PG137-FacilityId"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(fid))
                claims.Add(new Claim("facility_id", fid));

            var tid = Request.Headers["X-PG137-TenantId"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(tid))
                claims.Add(new Claim("tenant_id", tid));

            var identity = new ClaimsIdentity(claims, Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }

    public static async Task RunAsync(string connectionString)
    {
        Console.WriteLine("Running PG-137: Phase 7.5.2 Space Utilization, Slotting Economics, 2D Packing & Product Affinity PostgreSQL 16 Verification...");

        // 1. Verify additive migration columns exist on PostgreSQL
        await using (var conn = new NpgsqlConnection(connectionString))
        {
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand(@"
                SELECT
                    (SELECT COUNT(*) FROM information_schema.columns WHERE table_name = 'slotting_policies' AND column_name IN ('currency_code','economic_cost_basis')) AS pol_cols,
                    (SELECT COUNT(*) FROM information_schema.columns WHERE table_name = 'slotting_recommendation_batches' AND column_name IN ('currency_code','economic_evaluation_status','economic_evaluation_reason')) AS batch_cols,
                    (SELECT COUNT(*) FROM information_schema.columns WHERE table_name = 'slotting_recommendations' AND column_name IN ('currency_code','economic_evaluation_status','economic_evaluation_reason','quantity','abc_provenance_note')) AS rec_cols,
                    (SELECT COUNT(*) FROM information_schema.columns WHERE table_name = 'product_affinity_policies' AND column_name = 'alpha_fdr') AS aff_cols;
            ", conn);
            await using var r = await cmd.ExecuteReaderAsync();
            await r.ReadAsync();
            if (r.GetInt64(0) != 2 || r.GetInt64(1) != 3 || r.GetInt64(2) != 5 || r.GetInt64(3) != 1)
                throw new InvalidOperationException($"PG-137.1 schema columns missing: pol={r.GetInt64(0)}, batch={r.GetInt64(1)}, rec={r.GetInt64(2)}, aff={r.GetInt64(3)}");
        }
        Console.WriteLine("PASS PG-137.1: Phase 7.5.2 additive nullable schema columns verified on PostgreSQL 16.");

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Microsoft.Extensions.Hosting.Environments.Development
        });
        builder.WebHost.UseTestServer();
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = connectionString,
            ["Redis:Enabled"] = "false",
            ["Jwt:SecretKey"] = "PG137_SUPER_SECRET_TEST_SIGNING_KEY_AT_LEAST_32_CHARS_LONG"
        });
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddApplicationServices();
        builder.Services.AddInfrastructureServices(builder.Configuration);
        builder.Services.AddScoped<ICurrentUserContext, CurrentUserContext>();
        builder.Services.AddAuthentication(opts =>
            {
                opts.DefaultScheme = "PG137";
                opts.DefaultAuthenticateScheme = "PG137";
                opts.DefaultChallengeScheme = "PG137";
            })
            .AddScheme<Pg137AuthOptions, Pg137AuthHandler>("PG137", _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddControllers()
            .AddApplicationPart(typeof(SpaceUtilizationAnalyticsController).Assembly)
            .AddJsonOptions(o => o.JsonSerializerOptions.PropertyNameCaseInsensitive = true);

        await using var app = builder.Build();
        app.UseMiddleware<ExceptionHandlingMiddleware>();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();

        var suffix = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var facId = Guid.NewGuid();
        var zonePickId = Guid.NewGuid();
        var zoneBulkId = Guid.NewGuid();
        var locPickId = Guid.NewGuid();
        var locBulkId = Guid.NewGuid();
        var clientAId = Guid.NewGuid();
        var clientBId = Guid.NewGuid();
        var itemA1Id = Guid.NewGuid();
        var itemA2Id = Guid.NewGuid();
        var itemNoDimsId = Guid.NewGuid();
        var stockId = Guid.NewGuid();
        var staffUserId = Guid.NewGuid();
        var clientUserId = Guid.NewGuid();
        var driverUserId = Guid.NewGuid();

        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var now = DateTime.UtcNow;

            var fac = new Facility
            {
                Id = facId,
                FacilityCode = $"FAC-PG137-{suffix}",
                Name = $"PG137 Kathmandu Hub {suffix}",
                CountryCode = "NP",
                DefaultCurrencyCode = "NPR",
                Timezone = "Asia/Kathmandu",
                IsActive = true
            };
            var zPick = new WarehouseZone { Id = zonePickId, FacilityId = facId, ZoneCode = "Z-PICK", Name = "Pick Face", ZoneType = WarehouseZoneType.PickFace, IsActive = true };
            var zBulk = new WarehouseZone { Id = zoneBulkId, FacilityId = facId, ZoneCode = "Z-BULK", Name = "Bulk Reserve", ZoneType = WarehouseZoneType.BulkStorage, IsActive = true };

            var locPick = new Location
            {
                Id = locPickId, FacilityId = facId, ZoneId = zonePickId, LocationCode = $"PK-{suffix}-01",
                NormalizedLocationCode = $"PK-{suffix}-01", Barcode = $"PK-{suffix}-01", NormalizedBarcode = $"PK-{suffix}-01",
                LocationType = LocationType.Bin, AisleCode = "A1", RackCode = "R1", ShelfLevel = 1, BinNumber = 1,
                XCoord = 2m, YCoord = 2m, ZCoord = 1.1m, LengthCm = 120m, WidthCm = 80m, HeightCm = 150m, MaxWeightKg = 500m,
                IsActive = true, IsPickable = true
            };
            var locBulk = new Location
            {
                Id = locBulkId, FacilityId = facId, ZoneId = zoneBulkId, LocationCode = $"BK-{suffix}-01",
                NormalizedLocationCode = $"BK-{suffix}-01", Barcode = $"BK-{suffix}-01", NormalizedBarcode = $"BK-{suffix}-01",
                LocationType = LocationType.BulkFloor, AisleCode = "B5", RackCode = "R5", ShelfLevel = 4, BinNumber = 1,
                XCoord = 45m, YCoord = 30m, ZCoord = 3.2m, LengthCm = 120m, WidthCm = 80m, HeightCm = 150m, MaxWeightKg = 800m,
                IsActive = true, IsPickable = true
            };

            var clientA = new Client { Id = clientAId, AccountCode = $"NP-A-{suffix}", CompanyName = "Nepal Alpha PG137", Currency = "NPR", Status = ClientStatus.Active };
            var clientB = new Client { Id = clientBId, AccountCode = $"NP-B-{suffix}", CompanyName = "Nepal Beta PG137", Currency = "NPR", Status = ClientStatus.Active };

            var itemA1 = new Item { Id = itemA1Id, ClientId = clientAId, Sku = $"SKU-NP-A1-{suffix}", ShortName = "Himalayan Tea", AbcVelocity = AbcVelocity.A, LengthCm = 30m, WidthCm = 20m, HeightCm = 20m, WeightKg = 2m, AllowPlanarRotation = true, StackabilityFactor = 3, UnitPrice = 1200m, UnitPriceCurrencyCode = "NPR" };
            var itemA2 = new Item { Id = itemA2Id, ClientId = clientAId, Sku = $"SKU-NP-A2-{suffix}", ShortName = "Spiced Sugar", AbcVelocity = AbcVelocity.A, LengthCm = 25m, WidthCm = 20m, HeightCm = 20m, WeightKg = 1.5m, AllowPlanarRotation = true, StackabilityFactor = 3, UnitPrice = 800m, UnitPriceCurrencyCode = "NPR" };
            var itemNoDims = new Item { Id = itemNoDimsId, ClientId = clientAId, Sku = $"SKU-NODIMS-{suffix}", ShortName = "Unmeasured SKU", LengthCm = 0m, WidthCm = 0m, HeightCm = 0m, WeightKg = 1m };

            var stockA1 = new StockOnHand { Id = stockId, FacilityId = facId, ClientId = clientAId, ItemId = itemA1Id, LocationId = locBulkId, QtyAvailable = 10m };

            var slotPolicy = SlottingPolicy.Create($"Nepal NPR Policy {suffix}", facId, clientAId, laborHourlyRateUsd: 450m, minLaborSavingsUsd: 50m);
            slotPolicy.CurrencyCode = "NPR";
            slotPolicy.EconomicCostBasis = "PolicyExplicit";
            slotPolicy.HasExplicitEconomicRates = true;
            slotPolicy.PolicyScope = PolicyScope.ClientOverride;

            // Seed 32 qualifying orders for Client A (co-occurring A1 & A2)
            var orders = new List<OutboundOrder>();
            var lines = new List<OutboundOrderLine>();
            for (int i = 0; i < 32; i++)
            {
                var oid = Guid.NewGuid();
                orders.Add(new OutboundOrder
                {
                    Id = oid, ClientId = clientAId, FacilityId = facId, OrderNumber = $"PG137-ORD-{suffix}-{i:D2}",
                    Status = OutboundOrderStatus.Completed, OrderDateUtc = now.AddDays(-5)
                });
                if (i < 20)
                {
                    lines.Add(new OutboundOrderLine { Id = Guid.NewGuid(), OutboundOrderId = oid, LineNumber = 1, ItemId = itemA1Id, QuantityOrdered = 2, Status = OutboundOrderLineStatus.Completed });
                    lines.Add(new OutboundOrderLine { Id = Guid.NewGuid(), OutboundOrderId = oid, LineNumber = 2, ItemId = itemA2Id, QuantityOrdered = 2, Status = OutboundOrderLineStatus.Completed });
                }
                else if (i < 26)
                {
                    lines.Add(new OutboundOrderLine { Id = Guid.NewGuid(), OutboundOrderId = oid, LineNumber = 1, ItemId = itemA1Id, QuantityOrdered = 1, Status = OutboundOrderLineStatus.Completed });
                }
                else
                {
                    lines.Add(new OutboundOrderLine { Id = Guid.NewGuid(), OutboundOrderId = oid, LineNumber = 1, ItemId = itemA2Id, QuantityOrdered = 1, Status = OutboundOrderLineStatus.Completed });
                }
            }

            var staffRole = new Role { RoleName = $"PG137Staff_{suffix}", Description = "PG137 Staff" };
            staffRole.RolePermissions.Add(new RolePermission { PermissionKey = Permissions.Analytics.WarehouseHeatmapView, AccessLevel = AccessLevel.Read });
            staffRole.RolePermissions.Add(new RolePermission { PermissionKey = Permissions.Analytics.SlottingView, AccessLevel = AccessLevel.Read });
            staffRole.RolePermissions.Add(new RolePermission { PermissionKey = Permissions.Analytics.SlottingManage, AccessLevel = AccessLevel.Write });
            var clientRole = new Role { RoleName = $"PG137Client_{suffix}", Description = "PG137 Client" };
            clientRole.RolePermissions.Add(new RolePermission { PermissionKey = Permissions.Analytics.SlottingView, AccessLevel = AccessLevel.Read });
            var driverRole = new Role { RoleName = $"PG137Driver_{suffix}", Description = "PG137 Driver" };
            driverRole.RolePermissions.Add(new RolePermission { PermissionKey = Permissions.Analytics.SlottingView, AccessLevel = AccessLevel.Read });

            db.Facilities.Add(fac);
            db.WarehouseZones.AddRange(zPick, zBulk);
            db.Locations.AddRange(locPick, locBulk);
            db.Clients.AddRange(clientA, clientB);
            db.ClientFacilityAccesses.AddRange(
                new ClientFacilityAccess { ClientId = clientAId, FacilityId = facId, Status = FacilityAccessStatus.Active },
                new ClientFacilityAccess { ClientId = clientBId, FacilityId = facId, Status = FacilityAccessStatus.Active });
            db.Items.AddRange(itemA1, itemA2, itemNoDims);
            db.StockOnHand.Add(stockA1);
            db.SlottingPolicies.Add(slotPolicy);
            db.OutboundOrders.AddRange(orders);
            db.OutboundOrderLines.AddRange(lines);
            db.Roles.AddRange(staffRole, clientRole, driverRole);
            await db.SaveChangesAsync();

            var staffUser = new User { Id = staffUserId, Email = $"staff.pg137.{suffix}@test.local", FirstName = "Staff", LastName = "PG137", PasswordHash = "x", UserType = UserType.Staff, AssignedFacilityId = facId, Status = UserStatus.Active };
            staffUser.UserRoles.Add(new UserRole { UserId = staffUserId, RoleId = staffRole.Id });
            var clientUser = new User { Id = clientUserId, Email = $"client.pg137.{suffix}@test.local", FirstName = "Client", LastName = "PG137", PasswordHash = "x", UserType = UserType.Client, ClientId = clientAId, AssignedFacilityId = facId, Status = UserStatus.Active };
            clientUser.UserRoles.Add(new UserRole { UserId = clientUserId, RoleId = clientRole.Id });
            var driverUser = new User { Id = driverUserId, Email = $"driver.pg137.{suffix}@test.local", FirstName = "Driver", LastName = "PG137", PasswordHash = "x", UserType = UserType.Driver, Status = UserStatus.Active };
            driverUser.UserRoles.Add(new UserRole { UserId = driverUserId, RoleId = driverRole.Id });
            db.Users.AddRange(staffUser, clientUser, driverUser);
            await db.SaveChangesAsync();
        }

        var http = app.GetTestClient();
        HttpRequestMessage Req(HttpMethod m, string url, Guid uid, string ut, string perms, Guid? fid = null, Guid? tid = null, object? body = null)
        {
            var r = new HttpRequestMessage(m, url);
            r.Headers.Add("X-PG137-UserId", uid.ToString());
            r.Headers.Add("X-PG137-UserType", ut);
            r.Headers.Add("X-PG137-Perms", perms);
            if (fid.HasValue) r.Headers.Add("X-PG137-FacilityId", fid.Value.ToString());
            if (tid.HasValue) r.Headers.Add("X-PG137-TenantId", tid.Value.ToString());
            if (body != null) r.Content = JsonContent.Create(body);
            return r;
        }
        const string staffPerms = $"{Permissions.Analytics.WarehouseHeatmapView},{Permissions.Analytics.SlottingView},{Permissions.Analytics.SlottingManage}";
        var jsonOpts = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };

        // PG-137.2: Space Utilization refresh (200 Staff, 400 historical date, 403 Driver, summary + history)
        var histReject = await http.SendAsync(Req(HttpMethod.Post, $"/api/v1/analytics/space-utilization/facility/{facId}/refresh?asOfDateUtc={DateTime.UtcNow.AddDays(-2):yyyy-MM-dd}", staffUserId, "Staff", staffPerms, facId));
        if (histReject.StatusCode != HttpStatusCode.BadRequest)
            throw new InvalidOperationException($"PG-137.2 expected 400 for historical space refresh, got {(int)histReject.StatusCode}");

        var drvSpace = await http.SendAsync(Req(HttpMethod.Post, $"/api/v1/analytics/space-utilization/facility/{facId}/refresh", driverUserId, "Driver", Permissions.Analytics.SlottingView));
        if (drvSpace.StatusCode != HttpStatusCode.Forbidden)
            throw new InvalidOperationException($"PG-137.2 expected 403 for Driver space refresh, got {(int)drvSpace.StatusCode}");

        var spaceRef = await http.SendAsync(Req(HttpMethod.Post, $"/api/v1/analytics/space-utilization/facility/{facId}/refresh", staffUserId, "Staff", staffPerms, facId));
        spaceRef.EnsureSuccessStatusCode();
        var refDto = await spaceRef.Content.ReadFromJsonAsync<SpaceUtilizationSnapshotRefreshResultDto>(jsonOpts);
        if (refDto == null || refDto.LocationsProcessed != 2 || refDto.FacilityTimezone != "Asia/Kathmandu")
            throw new InvalidOperationException($"PG-137.2 space refresh unexpected result: {JsonSerializer.Serialize(refDto)}");

        var spaceSum = await http.SendAsync(Req(HttpMethod.Get, $"/api/v1/analytics/space-utilization/facility/{facId}/summary", staffUserId, "Staff", staffPerms, facId));
        spaceSum.EnsureSuccessStatusCode();
        Console.WriteLine("PASS PG-137.2: Space utilization canonical UTC snapshot refresh, historical 400 guard & Driver 403 verified.");

        // PG-137.3: 2D Geometric Packing (fit & missing dimensions unavailable)
        var packFitRes = await http.SendAsync(Req(HttpMethod.Get, $"/api/v1/analytics/slotting/geometric-packing?skuId={itemA1Id}&locationId={locPickId}&quantity=4", staffUserId, "Staff", staffPerms, facId));
        packFitRes.EnsureSuccessStatusCode();
        var packFit = await packFitRes.Content.ReadFromJsonAsync<GeometricPackingEvaluationDto>(jsonOpts);
        if (packFit == null || !packFit.IsGeometryAvailable || !packFit.CanFit)
            throw new InvalidOperationException($"PG-137.3 expected 2D fit, got {JsonSerializer.Serialize(packFit)}");

        var packMissRes = await http.SendAsync(Req(HttpMethod.Get, $"/api/v1/analytics/slotting/geometric-packing?skuId={itemNoDimsId}&locationId={locPickId}&quantity=1", staffUserId, "Staff", staffPerms, facId));
        packMissRes.EnsureSuccessStatusCode();
        var packMiss = await packMissRes.Content.ReadFromJsonAsync<GeometricPackingEvaluationDto>(jsonOpts);
        if (packMiss == null || packMiss.IsGeometryAvailable)
            throw new InvalidOperationException("PG-137.3 expected IsGeometryAvailable=false for dimensionless SKU.");
        Console.WriteLine("PASS PG-137.3: 2D geometric packing fit & missing-dimensions unavailable state verified.");

        // PG-137.4: Multi-country NPR simulation + lifecycle + advisory-only stock integrity
        var simRes = await http.SendAsync(Req(HttpMethod.Post, "/api/v1/analytics/slotting/relocations/prioritize", staffUserId, "Staff", staffPerms, facId, body: new { facilityId = facId, clientId = clientAId, shiftType = "Standard", maxMoves = 10 }));
        simRes.EnsureSuccessStatusCode();
        var simDto = await simRes.Content.ReadFromJsonAsync<RelocationPrioritizationResultDto>(jsonOpts);
        if (simDto == null || simDto.CurrencyCode != "NPR" || simDto.LedgerMutationsOccurred != 0 || simDto.PhysicalInventoryTransfersTriggered != 0)
            throw new InvalidOperationException($"PG-137.4 unexpected simulation result: {JsonSerializer.Serialize(simDto)}");

        using (var verifyScope = app.Services.CreateScope())
        {
            var db = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var stockAfter = await db.StockOnHand.IgnoreQueryFilters().AsNoTracking().FirstAsync(s => s.Id == stockId);
            if (stockAfter.LocationId != locBulkId || stockAfter.QtyAvailable != 10m)
                throw new InvalidOperationException("PG-137.4 ADVISORY VIOLATION: StockOnHand was mutated during slotting simulation!");
        }
        Console.WriteLine("PASS PG-137.4: Multi-country NPR slotting simulation & advisory-only StockOnHand integrity verified.");

        // PG-137.5: Product Affinity mining + pairs/clusters query + strict client isolation + Driver/Client 403
        var drvAff = await http.SendAsync(Req(HttpMethod.Get, $"/api/v1/analytics/affinity/facility/{facId}/pairs", driverUserId, "Driver", Permissions.Analytics.SlottingView));
        if (drvAff.StatusCode != HttpStatusCode.Forbidden)
            throw new InvalidOperationException($"PG-137.5 expected 403 for Driver affinity query, got {(int)drvAff.StatusCode}");

        var cliAff = await http.SendAsync(Req(HttpMethod.Get, $"/api/v1/analytics/affinity/facility/{facId}/pairs", clientUserId, "Client", Permissions.Analytics.SlottingView, tid: clientAId));
        if (cliAff.StatusCode != HttpStatusCode.Forbidden)
            throw new InvalidOperationException($"PG-137.5 expected 403 for Client affinity query, got {(int)cliAff.StatusCode}");

        var mineRes = await http.SendAsync(Req(HttpMethod.Post, $"/api/v1/analytics/affinity/facility/{facId}/mine", staffUserId, "Staff", staffPerms, facId, body: new { clientId = clientAId }));
        mineRes.EnsureSuccessStatusCode();
        var mineDto = await mineRes.Content.ReadFromJsonAsync<ProductAffinityMiningResultDto>(jsonOpts);
        if (mineDto == null || !mineDto.SampleSizeSufficient || mineDto.TotalQualifyingOrders != 32)
            throw new InvalidOperationException($"PG-137.5 unexpected mining result: {JsonSerializer.Serialize(mineDto)}");

        var pairsBRes = await http.SendAsync(Req(HttpMethod.Get, $"/api/v1/analytics/affinity/facility/{facId}/pairs?clientId={clientBId}", staffUserId, "Staff", staffPerms, facId));
        pairsBRes.EnsureSuccessStatusCode();
        var pairsB = await pairsBRes.Content.ReadFromJsonAsync<ProductAffinityPairsPageDto>(jsonOpts);
        if (pairsB == null || pairsB.Items.Count != 0 || !pairsB.IsInsufficientEvidence)
            throw new InvalidOperationException("PG-137.5 CLIENT ISOLATION VIOLATION: Client B saw Client A affinity pairs!");

        Console.WriteLine("PASS PG-137.5: Product Affinity mining, strict client isolation & RBAC 403 verified on PostgreSQL 16.");

        // PG-137.6: Real PostgreSQL concurrent overlapping MineAffinityAsync (pg_advisory_xact_lock) & persisted run provenance
        var concurrentTasks = new[]
        {
            http.SendAsync(Req(HttpMethod.Post, $"/api/v1/analytics/affinity/facility/{facId}/mine", staffUserId, "Staff", staffPerms, facId, body: new { clientId = clientAId, alphaFdr = 0.05m })),
            http.SendAsync(Req(HttpMethod.Post, $"/api/v1/analytics/affinity/facility/{facId}/mine", staffUserId, "Staff", staffPerms, facId, body: new { clientId = clientAId, alphaFdr = 0.05m }))
        };
        var concResults = await Task.WhenAll(concurrentTasks);
        foreach (var cr in concResults) cr.EnsureSuccessStatusCode();

        using (var runCheckScope = app.Services.CreateScope())
        {
            var db = runCheckScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            int runCount = await db.ProductAffinityMiningRuns.IgnoreQueryFilters().CountAsync(r => r.FacilityId == facId && r.ClientId == clientAId);
            if (runCount < 3)
                throw new InvalidOperationException($"PG-137.6 expected >= 3 persisted ProductAffinityMiningRuns, got {runCount}");
            var activePairs = await db.ProductAffinityPairs.IgnoreQueryFilters().Where(p => p.FacilityId == facId && p.ClientId == clientAId).ToListAsync();
            var distinctBatchIds = activePairs.Select(p => p.MiningBatchId).Distinct().Count();
            if (activePairs.Count > 0 && distinctBatchIds != 1)
                throw new InvalidOperationException($"PG-137.6 CONCURRENCY VIOLATION: Expected atomic single-batch pair replacement, found {distinctBatchIds} distinct batch IDs.");
        }
        Console.WriteLine("PASS PG-137.6: PostgreSQL concurrent overlapping affinity mining serialized via pg_advisory_xact_lock with atomic batch replacement.");

        // PG-137.8 (P752-F01-R01 & P752-F02-R01): Fail-closed currency validation & incomplete/currency-only policy provenance on PostgreSQL 16
        var badCurrPolRes = await http.SendAsync(Req(HttpMethod.Post, "/api/v1/analytics/slotting/policies", staffUserId, "Staff", staffPerms, facId, body: new
        {
            name = $"InvalidCurr_{suffix}",
            facilityId = facId,
            currencyCode = "ZZZ"
        }));
        if (badCurrPolRes.StatusCode != HttpStatusCode.BadRequest)
            throw new InvalidOperationException($"PG-137.8 expected 400 for inactive/unknown currency 'ZZZ', got {(int)badCurrPolRes.StatusCode}");

        var currOnlyPolRes = await http.SendAsync(Req(HttpMethod.Post, "/api/v1/analytics/slotting/policies", staffUserId, "Staff", staffPerms, facId, body: new
        {
            name = $"CurrOnly_{suffix}",
            facilityId = facId,
            currencyCode = "NPR"
        }));
        currOnlyPolRes.EnsureSuccessStatusCode();
        var currOnlyPol = await currOnlyPolRes.Content.ReadFromJsonAsync<SlottingPolicyDto>(jsonOpts);
        if (currOnlyPol == null || currOnlyPol.HasExplicitEconomicRates != false || currOnlyPol.EconomicCostBasis != "UnavailableIncompleteEconomicRates")
            throw new InvalidOperationException($"PG-137.8 expected HasExplicitEconomicRates=false for currency-only policy, got {JsonSerializer.Serialize(currOnlyPol)}");
        Console.WriteLine("PASS PG-137.8: Fail-closed CurrencyMaster validation & currency-only policy unavailable provenance verified on PostgreSQL 16.");

        // PG-137.9 (P752-F06-R01): Deterministic PostgreSQL out-of-order publication fencing & Failure lifecycle using independent DbContexts
        using (var scopeOlder = app.Services.CreateScope())
        using (var scopeNewer = app.Services.CreateScope())
        {
            scopeOlder.ServiceProvider.GetRequiredService<ITenantProvider>().BypassTenantFilter = true;
            scopeNewer.ServiceProvider.GetRequiredService<ITenantProvider>().BypassTenantFilter = true;
            var dbOlder = scopeOlder.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var dbNewer = scopeNewer.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var logger = scopeOlder.ServiceProvider.GetRequiredService<ILogger<ProductAffinityMiningService>>();
            var pgUser = new Pg137SystemUserContext(staffUserId, facId);
            var svcOlder = new ProductAffinityMiningService(dbOlder, pgUser, logger);
            var svcNewer = new ProductAffinityMiningService(dbNewer, pgUser, logger);

            var tEarlier = DateTime.UtcNow.AddMinutes(5);
            var tLater = tEarlier.AddMinutes(5);
            var tFail = tLater.AddMinutes(5);

            ProductAffinityMiningResultDto? newerPub = null;
            svcOlder.BeforePublishHookAsync = async ct =>
            {
                newerPub = await svcNewer.MineAffinityAsync(new MineProductAffinityRequestDto
                {
                    FacilityId = facId, ClientId = clientAId, AlphaFdr = 0.01m, AsOfDateUtc = tLater, SaveMinedAffinity = true
                }, ct);
            };

            var olderPub = await svcOlder.MineAffinityAsync(new MineProductAffinityRequestDto
            {
                FacilityId = facId, ClientId = clientAId, AlphaFdr = 0.04m, AsOfDateUtc = tEarlier, SaveMinedAffinity = true
            });
            if (newerPub == null)
                throw new InvalidOperationException("PG-137.9 newer concurrent run did not execute.");

            var activeRuns = await dbNewer.ProductAffinityMiningRuns.IgnoreQueryFilters()
                .AsNoTracking()
                .Where(r => r.FacilityId == facId && r.ClientId == clientAId && r.IsPersistedAsActive)
                .ToListAsync();
            if (activeRuns.Count != 1 || activeRuns[0].MiningBatchId != newerPub.MiningBatchId || activeRuns[0].EffectiveAlphaFdr != 0.01m)
                throw new InvalidOperationException($"PG-137.9 FENCING VIOLATION: Expected strictly 1 active run ({newerPub.MiningBatchId}, alpha=0.01), got {activeRuns.Count}");

            var activePairsAfterFence = await dbNewer.ProductAffinityPairs.IgnoreQueryFilters()
                .AsNoTracking()
                .Where(p => p.FacilityId == facId && p.ClientId == clientAId)
                .ToListAsync();
            if (activePairsAfterFence.Any(p => p.MiningBatchId != newerPub.MiningBatchId))
                throw new InvalidOperationException("PG-137.9 FENCING VIOLATION: Persisted pairs MiningBatchId does not match authoritative active run!");

            // Genuine execution failure preserves prior active published model as historical/stale
            var svcFail = new ProductAffinityMiningService(dbNewer, pgUser, logger)
            {
                BeforePublishHookAsync = _ => throw new InvalidOperationException("PG-137.9 simulated publication fault")
            };
            bool threw = false;
            try
            {
                await svcFail.MineAffinityAsync(new MineProductAffinityRequestDto
                {
                    FacilityId = facId, ClientId = clientAId, AlphaFdr = 0.01m, AsOfDateUtc = tFail, SaveMinedAffinity = true
                });
            }
            catch (InvalidOperationException)
            {
                threw = true;
            }
            if (!threw) throw new InvalidOperationException("PG-137.9 expected simulated fault to throw.");

            var pageAfterFail = await svcNewer.GetAffinityPairsPageAsync(facId, clientAId);
            if (pageAfterFail.LastRunStatus != "Failed" || !pageAfterFail.IsStale || pageAfterFail.PersistedAlphaFdr != 0.01m || pageAfterFail.Items.Count == 0)
                throw new InvalidOperationException($"PG-137.9 failure lifecycle mismatch: status={pageAfterFail.LastRunStatus}, stale={pageAfterFail.IsStale}, alpha={pageAfterFail.PersistedAlphaFdr}, items={pageAfterFail.Items.Count}");
        }
        Console.WriteLine("PASS PG-137.9: Deterministic PostgreSQL out-of-order publication fencing, single active run, MiningBatchId consistency & Failed stale lifecycle verified.");

        // PG-137.7: Fail-closed all-revoked client affinity isolation on PostgreSQL 16
        using (var revokeScope = app.Services.CreateScope())
        {
            var db = revokeScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var accesses = await db.ClientFacilityAccesses.IgnoreQueryFilters().Where(a => a.FacilityId == facId).ToListAsync();
            if (accesses.Count != 2)
                throw new InvalidOperationException($"PG-137.7 setup expected 2 ClientFacilityAccess rows to revoke, found {accesses.Count}");
            foreach (var a in accesses)
            {
                a.Status = FacilityAccessStatus.Revoked;
                a.RevokedAtUtc = DateTime.UtcNow;
            }
            await db.SaveChangesAsync();
        }

        var revokedFacPairsRes = await http.SendAsync(Req(HttpMethod.Get, $"/api/v1/analytics/affinity/facility/{facId}/pairs", staffUserId, "Staff", staffPerms, facId));
        revokedFacPairsRes.EnsureSuccessStatusCode();
        var revokedFacPairs = await revokedFacPairsRes.Content.ReadFromJsonAsync<ProductAffinityPairsPageDto>(jsonOpts);
        if (revokedFacPairs == null || revokedFacPairs.Items.Count != 0 || revokedFacPairs.TotalCount != 0)
            throw new InvalidOperationException($"PG-137.7 FAIL-OPEN VIOLATION: Expected 0 affinity pairs when all client access revoked, got {revokedFacPairs?.TotalCount}");

        var revokedExplicitRes = await http.SendAsync(Req(HttpMethod.Get, $"/api/v1/analytics/affinity/facility/{facId}/pairs?clientId={clientAId}", staffUserId, "Staff", staffPerms, facId));
        if (revokedExplicitRes.StatusCode != HttpStatusCode.Forbidden)
            throw new InvalidOperationException($"PG-137.7 expected 403 for explicit revoked client, got {(int)revokedExplicitRes.StatusCode}");

        Console.WriteLine("PASS PG-137.7: Fail-closed all-revoked client Product Affinity isolation verified on PostgreSQL 16.");
        await app.StopAsync();
    }

    private sealed class Pg137SystemUserContext(Guid userId, Guid facilityId) : ICurrentUserContext
    {
        public Guid? UserId => userId;
        public string? Email => "pg137@test.local";
        public Guid? TenantId => null;
        public Guid? FacilityId => facilityId;
        public Guid? RequestedFacilityId => facilityId;
        public UserType? UserType => Warehouse3PL.Domain.Enums.UserType.Staff;
        public IReadOnlyList<string> Roles => ["SuperAdmin"];
        public IReadOnlyList<string> Permissions => [Warehouse3PL.Domain.Constants.Permissions.Analytics.SlottingView, Warehouse3PL.Domain.Constants.Permissions.Analytics.SlottingManage];
        public bool IsAuthenticated => true;
        public bool IsStaff => true;
        public bool IsSuperAdmin => true;
        public bool HasPermission(string permission) => true;
        public bool IsInRole(string role) => role == "SuperAdmin";
    }
}
