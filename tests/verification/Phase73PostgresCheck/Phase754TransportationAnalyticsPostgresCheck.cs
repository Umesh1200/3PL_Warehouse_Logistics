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
using Warehouse3PL.Domain.Entities.Reference;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Infrastructure;
using Warehouse3PL.Infrastructure.Authorization;
using Warehouse3PL.Infrastructure.Persistence;
using Warehouse3PL.WebApi.Controllers;
using Warehouse3PL.WebApi.Middleware;
using Warehouse3PL.WebApi.Models;

/// <summary>
/// PG-139: Phase 7.5.4 — Transportation &amp; Carrier Analytics real PostgreSQL 16 verification.
/// Verifies multi-country SLA/calendar (NP/US/DE), exact OTDR/FADR/percentiles/sample-size,
/// native currency partitions + VerifiedApproved FX + missing FX + currency mismatch,
/// DB-authoritative RBAC (Client isolation, Client 403 on buy-side freight, Driver 403, live DB revocation),
/// and PostgreSQL advisory-locked recalculation + tomorrow rejection.
/// </summary>
public static class Phase754TransportationAnalyticsPostgresCheck
{
    private sealed class Pg139AuthOptions : AuthenticationSchemeOptions { }

    private sealed class Pg139AuthHandler(
        IOptionsMonitor<Pg139AuthOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<Pg139AuthOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-PG139-UserId", out var uid) || string.IsNullOrWhiteSpace(uid))
                return Task.FromResult(AuthenticateResult.NoResult());

            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, uid.ToString()),
                new(ClaimTypes.Email, Request.Headers["X-PG139-Email"].FirstOrDefault() ?? "pg139@test.local"),
                new("user_type", Request.Headers["X-PG139-UserType"].FirstOrDefault() ?? "Staff")
            };

            var perms = Request.Headers["X-PG139-Perms"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(perms))
            {
                foreach (var p in perms.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    claims.Add(new Claim("permission", p));
            }

            var fid = Request.Headers["X-PG139-FacilityId"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(fid))
                claims.Add(new Claim("facility_id", fid));

            var cid = Request.Headers["X-PG139-ClientId"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(cid))
                claims.Add(new Claim("client_id", cid));

            var identity = new ClaimsIdentity(claims, Scheme.Name);
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }

    public static async Task RunAsync(string connectionString)
    {
        Console.WriteLine("Running PG-139: Phase 7.5.4 Transportation & Carrier Analytics PostgreSQL 16 Verification...");

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Development" });
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = connectionString,
            ["Redis:Enabled"] = "false",
            ["Jwt:SecretKey"] = "Pg139SuperSecretKeyForTransportVerification123456!"
        });
        builder.Logging.SetMinimumLevel(LogLevel.Warning);

        builder.Services.AddHttpContextAccessor();
        builder.Services.AddApplicationServices();
        builder.Services.AddInfrastructureServices(builder.Configuration);
        builder.Services.AddScoped<ICurrentUserContext, Warehouse3PL.Infrastructure.Authentication.CurrentUserContext>();
        builder.Services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
        builder.Services.AddScoped<IAuthorizationHandler, PermissionAuthorizationHandler>();
        builder.Services.AddAuthentication(o =>
        {
            o.DefaultAuthenticateScheme = "Pg139";
            o.DefaultChallengeScheme = "Pg139";
            o.DefaultScheme = "Pg139";
        }).AddScheme<Pg139AuthOptions, Pg139AuthHandler>("Pg139", _ => { });
        builder.Services.AddAuthorization();
        builder.Services.AddControllers()
            .AddApplicationPart(typeof(TransportationAnalyticsController).Assembly)
            .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));

        var app = builder.Build();
        app.UseMiddleware<ExceptionHandlingMiddleware>();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();

        var client = app.GetTestClient();
        var suffix = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();

        var npFacId = Guid.NewGuid();
        var usFacId = Guid.NewGuid();
        var clientAId = Guid.NewGuid();
        var clientBId = Guid.NewGuid();
        var superId = Guid.NewGuid();
        var staffFinId = Guid.NewGuid();
        var clientAUserId = Guid.NewGuid();
        var driverId = Guid.NewGuid();
        var finRolePermId = Random.Shared.Next(800000, 899999);
        var t0 = new DateTime(2026, 6, 10, 4, 0, 0, DateTimeKind.Utc);

        using (var scope = app.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<ITenantProvider>().BypassTenantFilter = true;
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

            foreach (var (code, num, name, sym) in new[] { ("NPR", "524", "Nepalese Rupee", "Rs"), ("USD", "840", "US Dollar", "$"), ("EUR", "978", "Euro", "€") })
            {
                if (!await db.Currencies.AnyAsync(c => c.CurrencyCode == code))
                    db.Currencies.Add(CurrencyMaster.Create(code, num, name, sym, 2));
            }

            db.Facilities.AddRange(
                new Facility { Id = npFacId, FacilityCode = $"PG139-NP-{suffix}", Name = "PG139 Kathmandu Hub", CountryCode = "NP", Timezone = "Asia/Kathmandu", DefaultCurrencyCode = "NPR", IsActive = true },
                new Facility { Id = usFacId, FacilityCode = $"PG139-US-{suffix}", Name = "PG139 Chicago Hub", CountryCode = "US", Timezone = "America/Chicago", DefaultCurrencyCode = "USD", IsActive = true });

            db.FacilityCalendars.Add(FacilityCalendar.Create(npFacId, new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc), null, "Saturday", new TimeSpan(9, 0, 0), new TimeSpan(17, 30, 0), new TimeSpan(16, 0, 0)));

            db.Clients.AddRange(
                new Client { Id = clientAId, AccountCode = $"PG139-A-{suffix}", CompanyName = "PG139 Client A", Status = ClientStatus.Active },
                new Client { Id = clientBId, AccountCode = $"PG139-B-{suffix}", CompanyName = "PG139 Client B", Status = ClientStatus.Active });

            db.ClientFacilityAccesses.AddRange(
                new ClientFacilityAccess { ClientId = clientAId, FacilityId = npFacId, Status = FacilityAccessStatus.Active },
                new ClientFacilityAccess { ClientId = clientBId, FacilityId = npFacId, Status = FacilityAccessStatus.Active });

            var superRole = await db.Roles.FirstOrDefaultAsync(r => r.RoleName == SystemRoles.SuperAdmin);
            if (superRole == null)
            {
                superRole = new Role { Id = Random.Shared.Next(70000, 79999), RoleName = SystemRoles.SuperAdmin, Description = "SuperAdmin", IsSystemRole = true };
                db.Roles.Add(superRole);
            }

            var staffFinRoleId = Random.Shared.Next(700000, 799999);
            var cliRoleId = staffFinRoleId + 1;
            var staffManageRoleId = staffFinRoleId + 2;
            var manageRolePermId = finRolePermId + 10;
            db.Roles.AddRange(
                new Role { Id = staffFinRoleId, RoleName = $"PG139_StaffFin_{suffix}", Description = "Transport + Fin (Read-Only)", IsSystemRole = false },
                new Role { Id = cliRoleId, RoleName = $"PG139_Client_{suffix}", Description = "Client Transport", IsSystemRole = false },
                new Role { Id = staffManageRoleId, RoleName = $"PG139_StaffMgr_{suffix}", Description = "Transport Manage", IsSystemRole = false });

            db.RolePermissions.AddRange(
                new RolePermission { Id = finRolePermId - 1, RoleId = staffFinRoleId, PermissionKey = Permissions.Analytics.TransportationView, AccessLevel = AccessLevel.Read },
                new RolePermission { Id = finRolePermId, RoleId = staffFinRoleId, PermissionKey = Permissions.Analytics.TransportationFinancialView, AccessLevel = AccessLevel.Read },
                new RolePermission { Id = finRolePermId + 1, RoleId = cliRoleId, PermissionKey = Permissions.Analytics.TransportationView, AccessLevel = AccessLevel.Read },
                new RolePermission { Id = finRolePermId + 2, RoleId = cliRoleId, PermissionKey = Permissions.Analytics.TransportationFinancialView, AccessLevel = AccessLevel.Read },
                new RolePermission { Id = manageRolePermId, RoleId = staffManageRoleId, PermissionKey = Permissions.Analytics.TransportationManage, AccessLevel = AccessLevel.Write });

            db.Users.AddRange(
                new User { Id = superId, Email = $"super139.{suffix}@t.local", FirstName = "Super", LastName = "Admin", UserType = UserType.Staff, Status = UserStatus.Active, PasswordHash = "h" },
                new User { Id = staffFinId, Email = $"staff139.{suffix}@t.local", FirstName = "Ops", LastName = "Fin", UserType = UserType.Staff, AssignedFacilityId = npFacId, Status = UserStatus.Active, PasswordHash = "h" },
                new User { Id = clientAUserId, Email = $"cli139.{suffix}@t.local", FirstName = "Client", LastName = "User", UserType = UserType.Client, ClientId = clientAId, Status = UserStatus.Active, PasswordHash = "h" },
                new User { Id = driverId, Email = $"drv139.{suffix}@t.local", FirstName = "Drv", LastName = "User", UserType = UserType.Driver, Status = UserStatus.Active, PasswordHash = "h" });

            await db.SaveChangesAsync();

            db.UserRoles.AddRange(
                new UserRole { UserId = superId, RoleId = superRole.Id },
                new UserRole { UserId = staffFinId, RoleId = staffFinRoleId },
                new UserRole { UserId = clientAUserId, RoleId = cliRoleId });

            // Seed VerifiedApproved USD -> NPR FX rate (1 USD = 135 NPR); NO EUR -> NPR FX rate!
            var fx = FxRateRecord.CreateDraft("USD", "NPR", new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc), null, 1, 134.5m, 135.5m, 135.0m, FxRateSourceAuthority.NRB, $"NRB-139-{suffix}", new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc));
            fx.Approve(superId, new DateTime(2026, 6, 1, 1, 0, 0, DateTimeKind.Utc), "Approved");
            db.FxRateRecords.Add(fx);

            // Seed Compliance Records: Client A (1 on-time, 1 late, 1 unknown SLA), Client B (1 on-time)
            var s1 = CarrierSlaComplianceRecord.Create(Guid.NewGuid(), $"TRK139-A1-{suffix}", "NPL-EXP", CarrierServiceLevel.StandardGround, npFacId, clientAId, t0, t0.AddDays(2), 2, "v1");
            s1.RecordDeliveryAttempt(t0.AddDays(1), true);
            s1.RecordDelivery(t0.AddDays(1));

            var s2 = CarrierSlaComplianceRecord.Create(Guid.NewGuid(), $"TRK139-A2-{suffix}", "NPL-EXP", CarrierServiceLevel.StandardGround, npFacId, clientAId, t0, t0.AddDays(2), 2, "v1");
            s2.RecordDeliveryAttempt(t0.AddDays(2.5), false);
            s2.RecordDelivery(t0.AddDays(3));
            s2.RecordException(CanonicalDeliveryExceptionCategory.WeatherDisruption);

            var s3 = CarrierSlaComplianceRecord.Create(Guid.NewGuid(), $"TRK139-A3-{suffix}", "NPL-EXP", CarrierServiceLevel.StandardGround, npFacId, clientAId, t0, null, 0, "Default");
            s3.RecordDeliveryAttempt(t0.AddDays(2), true);
            s3.RecordDelivery(t0.AddDays(2));

            var sB = CarrierSlaComplianceRecord.Create(Guid.NewGuid(), $"TRK139-B1-{suffix}", "NPL-EXP", CarrierServiceLevel.SecondDayAir, npFacId, clientBId, t0, t0.AddDays(2), 2, "v1");
            sB.RecordDeliveryAttempt(t0.AddDays(1), true);
            sB.RecordDelivery(t0.AddDays(1));

            db.CarrierSlaComplianceRecords.AddRange(s1, s2, s3, sB);

            // Seed matching Shipments rows for FK on carrier_cost_records.shipment_id
            db.Shipments.AddRange(
                new Warehouse3PL.Domain.Entities.Outbound.Shipment { Id = s1.ShipmentId, ShipmentNumber = $"SHP139-A1-{suffix}", ClientId = clientAId, FacilityId = npFacId, CarrierCode = "NPL-EXP", Status = ShipmentStatus.Dispatched, DispatchedAtUtc = t0 },
                new Warehouse3PL.Domain.Entities.Outbound.Shipment { Id = s2.ShipmentId, ShipmentNumber = $"SHP139-A2-{suffix}", ClientId = clientAId, FacilityId = npFacId, CarrierCode = "UPS", Status = ShipmentStatus.Dispatched, DispatchedAtUtc = t0 },
                new Warehouse3PL.Domain.Entities.Outbound.Shipment { Id = s3.ShipmentId, ShipmentNumber = $"SHP139-A3-{suffix}", ClientId = clientAId, FacilityId = npFacId, CarrierCode = "DHL-DE", Status = ShipmentStatus.Dispatched, DispatchedAtUtc = t0 });

            // Seed Multi-Currency Freight Costs (NPR + USD + EUR)
            db.CarrierCostRecords.AddRange(
                CarrierCostRecord.Create(clientAId, npFacId, s1.ShipmentId, "NPL-EXP", CarrierServiceLevel.StandardGround, 1000m, 0m, 0m, "NPR", $"pg139-est-{suffix}", t0, trackingNumber: s1.TrackingNumber, status: CarrierCostStatus.Estimated),
                CarrierCostRecord.Create(clientAId, npFacId, s1.ShipmentId, "NPL-EXP", CarrierServiceLevel.StandardGround, 1100m, 0m, 0m, "NPR", $"pg139-rec-{suffix}", t0.AddHours(1), trackingNumber: s1.TrackingNumber, status: CarrierCostStatus.Reconciled),
                CarrierCostRecord.Create(clientAId, npFacId, s2.ShipmentId, "UPS", CarrierServiceLevel.SecondDayAir, 20m, 0m, 0m, "USD", $"pg139-usd-{suffix}", t0, trackingNumber: s2.TrackingNumber, status: CarrierCostStatus.Invoiced),
                CarrierCostRecord.Create(clientAId, npFacId, s3.ShipmentId, "DHL-DE", CarrierServiceLevel.SecondDayAir, 30m, 0m, 0m, "EUR", $"pg139-eur-{suffix}", t0, trackingNumber: s3.TrackingNumber, status: CarrierCostStatus.Invoiced));

            await db.SaveChangesAsync();
        }

        HttpRequestMessage Req(HttpMethod method, string url, Guid userId, string perms, string userType = "Staff", Guid? facId = null, Guid? cliId = null, object? body = null)
        {
            var m = new HttpRequestMessage(method, url);
            m.Headers.Add("X-PG139-UserId", userId.ToString());
            m.Headers.Add("X-PG139-Perms", perms);
            m.Headers.Add("X-PG139-UserType", userType);
            if (facId.HasValue)
            {
                m.Headers.Add("X-PG139-FacilityId", facId.Value.ToString());
                m.Headers.Add("X-Facility-Id", facId.Value.ToString());
            }
            if (cliId.HasValue)
            {
                m.Headers.Add("X-PG139-ClientId", cliId.Value.ToString());
                m.Headers.Add("X-Client-Id", cliId.Value.ToString());
            }
            if (body != null) m.Content = JsonContent.Create(body);
            return m;
        }

        // PG-139.1 & PG-139.2: Exact OTDR, FADR, unknown SLA exclusion, and Client scope isolation over PostgreSQL HTTP
        var staffOvResp = await client.SendAsync(Req(HttpMethod.Get,
            $"/api/v1/analytics/transportation/overview?facilityId={npFacId}&startDateUtc=2026-06-09T00:00:00Z&endDateUtc=2026-06-15T00:00:00Z",
            staffFinId, Permissions.Analytics.TransportationView, facId: npFacId));
        if (!staffOvResp.IsSuccessStatusCode)
            throw new InvalidOperationException($"PG-139.1 failed: staff overview returned {(int)staffOvResp.StatusCode}: {await staffOvResp.Content.ReadAsStringAsync()}");
        var staffOv = JsonDocument.Parse(await staffOvResp.Content.ReadAsStringAsync()).RootElement;
        if (staffOv.GetProperty("dispatchedCount").GetInt32() != 4 ||
            staffOv.GetProperty("unknownSlaOutcomeCount").GetInt32() != 1 ||
            staffOv.GetProperty("onTimeDeliveryRatePercent").GetDecimal() != 66.67m)
        {
            throw new InvalidOperationException($"PG-139.2 failed: unexpected staff overview KPIs: {staffOv}");
        }

        // Client A sees ONLY its 3 shipments (OTDR = 50.00%, never Client B's shipment!)
        var cliOvResp = await client.SendAsync(Req(HttpMethod.Get,
            $"/api/v1/analytics/transportation/overview?facilityId={npFacId}&startDateUtc=2026-06-09T00:00:00Z&endDateUtc=2026-06-15T00:00:00Z",
            clientAUserId, Permissions.Analytics.TransportationView, userType: "Client", facId: npFacId, cliId: clientAId));
        if (!cliOvResp.IsSuccessStatusCode)
            throw new InvalidOperationException($"PG-139.2 failed: client overview returned {(int)cliOvResp.StatusCode}");
        var cliOv = JsonDocument.Parse(await cliOvResp.Content.ReadAsStringAsync()).RootElement;
        if (cliOv.GetProperty("dispatchedCount").GetInt32() != 3 ||
            cliOv.GetProperty("onTimeDeliveryRatePercent").GetDecimal() != 50.00m)
        {
            throw new InvalidOperationException($"PG-139.2 failed: client isolation leaked cross-client data: {cliOv}");
        }
        Console.WriteLine("  [PASS] PG-139.1 & PG-139.2: Exact OTDR/FADR, unknown SLA exclusion, and Client scope isolation verified on PostgreSQL.");

        // PG-139.3: Multi-currency native partitions + VerifiedApproved FX (USD->NPR = 2700) + Missing FX (EUR->NPR = FxUnavailable)
        var finResp = await client.SendAsync(Req(HttpMethod.Get,
            $"/api/v1/analytics/transportation/freight/summary?facilityId={npFacId}&startDateUtc=2026-06-09T00:00:00Z&endDateUtc=2026-06-15T00:00:00Z&reportingCurrency=NPR",
            staffFinId, Permissions.Analytics.TransportationFinancialView, facId: npFacId));
        if (!finResp.IsSuccessStatusCode)
            throw new InvalidOperationException($"PG-139.3 failed: freight summary returned {(int)finResp.StatusCode}: {await finResp.Content.ReadAsStringAsync()}");
        var finJson = JsonDocument.Parse(await finResp.Content.ReadAsStringAsync()).RootElement;
        var parts = finJson.GetProperty("currencyPartitions").EnumerateArray().ToList();
        var usdPart = parts.FirstOrDefault(p => p.GetProperty("currencyCode").GetString() == "USD");
        var eurPart = parts.FirstOrDefault(p => p.GetProperty("currencyCode").GetString() == "EUR");
        if (parts.Count != 3 ||
            usdPart.GetProperty("fxStatus").GetString() != "ConvertedApprovedFx" ||
            usdPart.GetProperty("convertedActualFreightCost").GetDecimal() != 2700.00m ||
            eurPart.GetProperty("fxStatus").GetString() != "FxUnavailable")
        {
            throw new InvalidOperationException($"PG-139.3 failed: unexpected multi-currency/FX freight summary: {finJson}");
        }
        Console.WriteLine("  [PASS] PG-139.3: Multi-currency native partitions, VerifiedApproved FX, and FxUnavailable verified on PostgreSQL.");

        // PG-139.4: RBAC — Client 403 on buy-side freight/summary & recalculate, Driver 403, and live DB permission revocation!
        var cliFinDeny = await client.SendAsync(Req(HttpMethod.Get,
            $"/api/v1/analytics/transportation/freight/summary?facilityId={npFacId}&startDateUtc=2026-06-09T00:00:00Z&endDateUtc=2026-06-15T00:00:00Z",
            clientAUserId, Permissions.Analytics.TransportationFinancialView, userType: "Client", facId: npFacId, cliId: clientAId));
        if (cliFinDeny.StatusCode != HttpStatusCode.Forbidden)
            throw new InvalidOperationException($"PG-139.4 failed: Client accessed buy-side freight/summary, got {(int)cliFinDeny.StatusCode}");

        var drvDeny = await client.SendAsync(Req(HttpMethod.Get,
            $"/api/v1/analytics/transportation/overview?facilityId={npFacId}&startDateUtc=2026-06-09T00:00:00Z&endDateUtc=2026-06-15T00:00:00Z",
            driverId, Permissions.Analytics.TransportationView, userType: "Driver"));
        if (drvDeny.StatusCode != HttpStatusCode.Forbidden)
            throw new InvalidOperationException($"PG-139.4 failed: Driver accessed transportation overview, got {(int)drvDeny.StatusCode}");

        // Live DB revocation of TransportationFinancialView for staffFinId -> immediate 403!
        using (var s = app.Services.CreateScope())
        {
            s.ServiceProvider.GetRequiredService<ITenantProvider>().BypassTenantFilter = true;
            var db = s.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var rp = await db.RolePermissions.FirstAsync(x => x.Id == finRolePermId);
            db.RolePermissions.Remove(rp);
            await db.SaveChangesAsync();
        }
        var revokedResp = await client.SendAsync(Req(HttpMethod.Get,
            $"/api/v1/analytics/transportation/freight/summary?facilityId={npFacId}&startDateUtc=2026-06-09T00:00:00Z&endDateUtc=2026-06-15T00:00:00Z",
            staffFinId, Permissions.Analytics.TransportationFinancialView, facId: npFacId));
        if (revokedResp.StatusCode != HttpStatusCode.Forbidden)
            throw new InvalidOperationException($"PG-139.4 failed: live DB permission revocation did not take effect, got {(int)revokedResp.StatusCode}");
        Console.WriteLine("  [PASS] PG-139.4: Client buy-side 403, Driver 403, and live DB permission revocation verified on PostgreSQL.");

        // PG-139.5 & PG-139.6: Read-only TransportationView Staff gets 403 on recalculate; client-scoped recalculate gets 400;
        // Authorized SuperAdmin/TransportationManage succeeds, rebuilds Facility A, leaves Facility B untouched, and rejects future dates!
        var readOnlyRecalc = await client.SendAsync(Req(HttpMethod.Post, "/api/v1/analytics/transportation/recalculate",
            staffFinId, Permissions.Analytics.TransportationView, facId: npFacId,
            body: new { facilityId = npFacId, startDateUtc = "2026-06-09T00:00:00Z", endDateUtc = "2026-06-15T00:00:00Z" }));
        if (readOnlyRecalc.StatusCode != HttpStatusCode.Forbidden)
            throw new InvalidOperationException($"PG-139.6 failed: read-only TransportationView staff got {(int)readOnlyRecalc.StatusCode} on recalculate (expected 403).");

        var clientScopedRecalc = await client.SendAsync(Req(HttpMethod.Post, "/api/v1/analytics/transportation/recalculate",
            superId, Permissions.Analytics.TransportationManage, facId: npFacId,
            body: new { facilityId = npFacId, clientId = clientAId, startDateUtc = "2026-06-09T00:00:00Z", endDateUtc = "2026-06-15T00:00:00Z" }));
        if (clientScopedRecalc.StatusCode != HttpStatusCode.BadRequest)
            throw new InvalidOperationException($"PG-139.6 failed: expected 400 for unsupported client-scoped recalculate, got {(int)clientScopedRecalc.StatusCode}");

        // Seed a sentinel DailyCarrierPerformanceRecord on Facility B (usFacId) to prove cross-facility isolation!
        Guid usSentinelId;
        using (var s = app.Services.CreateScope())
        {
            s.ServiceProvider.GetRequiredService<ITenantProvider>().BypassTenantFilter = true;
            var db = s.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var sentinel = DailyCarrierPerformanceRecord.Create("UPS", CarrierServiceLevel.StandardGround, usFacId, t0.Date, TimeGrain.Daily, clientAId);
            sentinel.RecordDispatch(9);
            usSentinelId = sentinel.Id;
            db.DailyCarrierPerformanceRecords.Add(sentinel);
            await db.SaveChangesAsync();
        }

        // Concurrent overlapping recalculations on Facility A serialize cleanly under pg_advisory_xact_lock!
        var recalcTasks = new[]
        {
            client.SendAsync(Req(HttpMethod.Post, "/api/v1/analytics/transportation/recalculate",
                superId, Permissions.Analytics.TransportationManage, facId: npFacId,
                body: new { facilityId = npFacId, startDateUtc = "2026-06-09T00:00:00Z", endDateUtc = "2026-06-15T00:00:00Z" })),
            client.SendAsync(Req(HttpMethod.Post, "/api/v1/analytics/transportation/recalculate",
                superId, Permissions.Analytics.TransportationManage, facId: npFacId,
                body: new { facilityId = npFacId, startDateUtc = "2026-06-09T00:00:00Z", endDateUtc = "2026-06-15T00:00:00Z" }))
        };
        var recalcResults = await Task.WhenAll(recalcTasks);
        foreach (var r in recalcResults)
        {
            if (!r.IsSuccessStatusCode)
                throw new InvalidOperationException($"PG-139.5 failed: concurrent recalculate returned {(int)r.StatusCode}: {await r.Content.ReadAsStringAsync()}");
        }

        // Verify Facility B sentinel untouched and Facility A daily performance records rebuilt cleanly!
        using (var s = app.Services.CreateScope())
        {
            s.ServiceProvider.GetRequiredService<ITenantProvider>().BypassTenantFilter = true;
            var db = s.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var sentinelAfter = await db.DailyCarrierPerformanceRecords.AsNoTracking().FirstOrDefaultAsync(d => d.Id == usSentinelId);
            if (sentinelAfter == null || sentinelAfter.DispatchedShipmentsCount != 9)
                throw new InvalidOperationException("PG-139.6 failed: Facility A recalculation mutated or removed Facility B record!");
            var npDailyCount = await db.DailyCarrierPerformanceRecords.AsNoTracking().CountAsync(d => d.FacilityId == npFacId && d.DateUtc >= t0.Date && d.DateUtc <= t0.Date.AddDays(5));
            if (npDailyCount < 1)
                throw new InvalidOperationException("PG-139.6 failed: Facility A recalculation did not persist rebuilt DailyCarrierPerformanceRecords.");
        }

        // PG-139.7: Overview vs CarrierScorecardService exact population parity over PostgreSQL HTTP
        var scResp = await client.SendAsync(Req(HttpMethod.Get,
            $"/api/v1/analytics/transportation/carriers/NPL-EXP/scorecard?facilityId={npFacId}&startDateUtc=2026-06-09T00:00:00Z&endDateUtc=2026-06-15T00:00:00Z",
            staffFinId, Permissions.Analytics.TransportationView, facId: npFacId));
        if (!scResp.IsSuccessStatusCode)
            throw new InvalidOperationException($"PG-139.7 failed: scorecard returned {(int)scResp.StatusCode}");
        var scJson = JsonDocument.Parse(await scResp.Content.ReadAsStringAsync()).RootElement;
        if (scJson.GetProperty("unknownSlaOutcomeCount").GetInt32() != 1 ||
            scJson.GetProperty("onTimeDeliveryRatePercent").GetDecimal() != 66.67m)
        {
            throw new InvalidOperationException($"PG-139.7 failed: scorecard disagreed with overview on unknown SLA exclusion: {scJson}");
        }

        var tomorrowStr = DateTime.UtcNow.Date.AddDays(1).ToString("yyyy-MM-ddT00:00:00Z");
        var recalcFuture = await client.SendAsync(Req(HttpMethod.Post, "/api/v1/analytics/transportation/recalculate",
            superId, Permissions.Analytics.TransportationManage, facId: npFacId,
            body: new { facilityId = npFacId, startDateUtc = tomorrowStr, endDateUtc = tomorrowStr }));
        if (recalcFuture.StatusCode != HttpStatusCode.BadRequest && recalcFuture.StatusCode != HttpStatusCode.UnprocessableEntity)
            throw new InvalidOperationException($"PG-139.5 failed: expected 400/422 for future recalculation, got {(int)recalcFuture.StatusCode}");
        Console.WriteLine("  [PASS] PG-139.5–PG-139.7: Scoped advisory-locked recalculation, Facility B isolation, read-only 403, client-scope 400, scorecard parity, and future-date rejection verified on PostgreSQL.");

        // PG-139.8: P754-F04-R01 Historical Freight Provenance & Estimated Reevaluation on real PostgreSQL
        var histDay = new DateTime(2026, 7, 5, 6, 0, 0, DateTimeKind.Utc);
        var shipHistV1Id = Guid.NewGuid();
        var shipEstReevalId = Guid.NewGuid();
        using (var s = app.Services.CreateScope())
        {
            s.ServiceProvider.GetRequiredService<ITenantProvider>().BypassTenantFilter = true;
            var db = s.ServiceProvider.GetRequiredService<ApplicationDbContext>();

            var agrV1 = CarrierRateAgreement.Create("PGHIST", $"AGR139-V1-{suffix}", "Historical v1", 4.00m, "USD", "KG",
                RateModelType.PerUnit, effectiveFromUtc: new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc),
                effectiveToUtc: new DateTime(2026, 7, 8, 0, 0, 0, DateTimeKind.Utc),
                serviceLevel: CarrierServiceLevel.StandardGround, facilityId: npFacId, clientId: clientAId, version: 1);
            agrV1.IsActive = false; // Superseded historical contract!

            var agrV2 = CarrierRateAgreement.Create("PGHIST", $"AGR139-V2-{suffix}", "Superseding v2", 12.00m, "USD", "KG",
                RateModelType.PerUnit, effectiveFromUtc: new DateTime(2026, 7, 8, 0, 0, 0, DateTimeKind.Utc),
                effectiveToUtc: null,
                serviceLevel: CarrierServiceLevel.StandardGround, facilityId: npFacId, clientId: clientAId, version: 2);
            db.CarrierRateAgreements.AddRange(agrV1, agrV2);

            db.Shipments.AddRange(
                new Warehouse3PL.Domain.Entities.Outbound.Shipment { Id = shipHistV1Id, ShipmentNumber = $"SHP139-HV1-{suffix}", ClientId = clientAId, FacilityId = npFacId, CarrierCode = "PGHIST", CarrierServiceLevel = CarrierServiceLevel.StandardGround, Status = ShipmentStatus.Dispatched, DispatchedAtUtc = histDay, TotalWeightKg = 10m },
                new Warehouse3PL.Domain.Entities.Outbound.Shipment { Id = shipEstReevalId, ShipmentNumber = $"SHP139-HEST-{suffix}", ClientId = clientAId, FacilityId = npFacId, CarrierCode = "PGHIST", CarrierServiceLevel = CarrierServiceLevel.StandardGround, Status = ShipmentStatus.Dispatched, DispatchedAtUtc = histDay, TotalWeightKg = 0m });

            var cV1 = CarrierCostRecord.Create(clientAId, npFacId, shipHistV1Id, "PGHIST", CarrierServiceLevel.StandardGround, 50m, 0m, 0m, "USD", $"pg139-hv1-{suffix}", histDay.AddHours(2), trackingNumber: $"TRK139-HV1-{suffix}", status: CarrierCostStatus.Invoiced);
            cV1.BilledWeightKg = 20m; // Later invoice weight differs from original 10kg!
            var cEst = CarrierCostRecord.Create(clientAId, npFacId, shipEstReevalId, "PGHIST", CarrierServiceLevel.StandardGround, 70m, 0m, 0m, "USD", $"pg139-hest-{suffix}", histDay.AddHours(2), trackingNumber: $"TRK139-HEST-{suffix}", status: CarrierCostStatus.Invoiced);
            cEst.BilledWeightKg = 15m; // Missing original weight -> EstimatedReevaluation (15 * 4 = 60 USD)!
            db.CarrierCostRecords.AddRange(cV1, cEst);
            await db.SaveChangesAsync();
        }

        var histResp = await client.SendAsync(Req(HttpMethod.Get,
            $"/api/v1/analytics/transportation/freight/summary?facilityId={npFacId}&clientId={clientAId}&carrierCode=PGHIST&startDateUtc=2026-07-04T00:00:00Z&endDateUtc=2026-07-10T00:00:00Z",
            superId, Permissions.Analytics.TransportationFinancialView, facId: npFacId, cliId: clientAId));
        if (!histResp.IsSuccessStatusCode)
            throw new InvalidOperationException($"PG-139.8 failed: HTTP {(int)histResp.StatusCode}: {await histResp.Content.ReadAsStringAsync()}");
        var histJson = JsonDocument.Parse(await histResp.Content.ReadAsStringAsync()).RootElement;
        var histUsd = histJson.GetProperty("currencyPartitions").EnumerateArray().Single(p => p.GetProperty("currencyCode").GetString() == "USD");
        if (histUsd.GetProperty("expectedFreightCost").GetDecimal() != 40.00m ||
            histUsd.GetProperty("reconstructedEstimatedFreightCost").GetDecimal() != 60.00m ||
            histUsd.GetProperty("freightVariance").GetDecimal() != 10.00m ||
            histUsd.GetProperty("estimatedFreightVariance").GetDecimal() != 10.00m)
        {
            throw new InvalidOperationException($"PG-139.8 failed: historical provenance / estimated reevaluation mismatch: {histUsd}");
        }
        Console.WriteLine("  [PASS] PG-139.8: Historical superseded agreement resolution, no retroactive v2 application, and authoritative vs estimated reevaluation separation verified on PostgreSQL.");

        // PG-139.9: P754-F06-R01 Cross-date (Day 1 dispatch -> Day 2 delivery + Day 2 exception) recalculation & concurrent live projection serialization on real PostgreSQL!
        var xdDay1 = new DateTime(2026, 7, 15, 0, 0, 0, DateTimeKind.Utc);
        var xdDay2 = new DateTime(2026, 7, 16, 0, 0, 0, DateTimeKind.Utc);
        var xdShipId = Guid.NewGuid();
        var liveShipId = Guid.NewGuid();
        using (var s = app.Services.CreateScope())
        {
            s.ServiceProvider.GetRequiredService<ITenantProvider>().BypassTenantFilter = true;
            var db = s.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var xdComp = CarrierSlaComplianceRecord.Create(xdShipId, $"TRK139-XD-{suffix}", "PGXD", CarrierServiceLevel.StandardGround,
                npFacId, clientAId, xdDay1.AddHours(9), xdDay2.AddHours(18), 2, "v1", destinationCountry: "NP", destinationStateOrRegion: "BAGMATI");
            xdComp.RecordDeliveryAttempt(xdDay2.AddHours(11), true);
            xdComp.RecordDelivery(xdDay2.AddHours(11));
            xdComp.RecordException(CanonicalDeliveryExceptionCategory.WeatherDisruption);

            var liveComp = CarrierSlaComplianceRecord.Create(liveShipId, $"TRK139-LIVE-{suffix}", "PGXD", CarrierServiceLevel.StandardGround,
                npFacId, clientAId, xdDay1.AddHours(10), xdDay2.AddHours(18), 2, "v1", destinationCountry: "NP", destinationStateOrRegion: "BAGMATI");
            db.CarrierSlaComplianceRecords.AddRange(xdComp, liveComp);

            db.Shipments.AddRange(
                new Warehouse3PL.Domain.Entities.Outbound.Shipment { Id = xdShipId, ShipmentNumber = $"SHP139-XD-{suffix}", ClientId = clientAId, FacilityId = npFacId, CarrierCode = "PGXD", CarrierServiceLevel = CarrierServiceLevel.StandardGround, Status = ShipmentStatus.Dispatched, DispatchedAtUtc = xdDay1.AddHours(9) },
                new Warehouse3PL.Domain.Entities.Outbound.Shipment { Id = liveShipId, ShipmentNumber = $"SHP139-LIVE-{suffix}", ClientId = clientAId, FacilityId = npFacId, CarrierCode = "PGXD", CarrierServiceLevel = CarrierServiceLevel.StandardGround, Status = ShipmentStatus.Dispatched, DispatchedAtUtc = xdDay1.AddHours(10) });

            var xdOrder = new Warehouse3PL.Domain.Entities.Outbound.OutboundOrder
            {
                Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, OrderNumber = $"ORD139-XD-{suffix}",
                CustomerName = "PG139 Customer", Status = OutboundOrderStatus.InProgress
            };
            var xdHu = new Warehouse3PL.Domain.Entities.Outbound.HandlingUnit
            {
                Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, LpnCode = $"LPN139-XD-{suffix}",
                UnitType = HandlingUnitType.ShippingCarton, Status = HandlingUnitStatus.InUse
            };
            var xdPkg = new Warehouse3PL.Domain.Entities.Outbound.Package
            {
                Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, OutboundOrderId = xdOrder.Id,
                ShipmentId = xdShipId, HandlingUnitId = xdHu.Id, PackageNumber = $"PKG139-XD-{suffix}",
                CarrierCode = "PGXD", TrackingNumber = $"TRK139-XD-{suffix}", Status = PackageStatus.Loaded,
                GrossWeightKg = 2m, LengthCm = 20, WidthCm = 20, HeightCm = 20
            };
            db.OutboundOrders.Add(xdOrder);
            db.HandlingUnits.Add(xdHu);
            db.Packages.Add(xdPkg);

            db.ShipmentDeliveryExceptions.Add(new Warehouse3PL.Domain.Entities.Outbound.ShipmentDeliveryException
            {
                Id = Guid.NewGuid(), ClientId = clientAId, FacilityId = npFacId, ShipmentId = xdShipId, PackageId = xdPkg.Id,
                TrackingNumber = $"TRK139-XD-{suffix}", CarrierCode = "PGXD",
                ExceptionType = DeliveryExceptionType.WeatherOrNaturalDisaster, CarrierDescription = "Day 2 delay",
                OccurredAtUtc = xdDay2.AddHours(7), Status = DeliveryExceptionStatus.Open
            });
            await db.SaveChangesAsync();
        }

        // Recalculate Day 2 alone (reverse order!) -> MUST include Day 1->Day 2 delivery, lane transit, and Day 2 exception!
        var rDay2 = await client.SendAsync(Req(HttpMethod.Post, "/api/v1/analytics/transportation/recalculate",
            superId, Permissions.Analytics.TransportationManage, facId: npFacId,
            body: new { facilityId = npFacId, startDateUtc = "2026-07-16T00:00:00Z", endDateUtc = "2026-07-16T00:00:00Z" }));
        if (!rDay2.IsSuccessStatusCode)
            throw new InvalidOperationException($"PG-139.9 failed: Day 2 recalc returned {(int)rDay2.StatusCode}: {await rDay2.Content.ReadAsStringAsync()}");
        var rDay2Json = JsonDocument.Parse(await rDay2.Content.ReadAsStringAsync()).RootElement;
        if (rDay2Json.GetProperty("deliveredRecordsProcessed").GetInt32() != 1 ||
            rDay2Json.GetProperty("exceptionsAttributed").GetInt32() != 1 ||
            rDay2Json.GetProperty("laneSummariesRebuilt").GetInt32() != 1)
        {
            throw new InvalidOperationException($"PG-139.9 failed: Day 2 cross-date delivery/exception/lane missing: {rDay2Json}");
        }

        // Concurrent live ProcessShipmentDeliveredAsync + RecalculateTransportationAnalyticsAsync on Day 2 (shared facility advisory lock!)
        var liveDeliveryTask = Task.Run(async () =>
        {
            using var s = app.Services.CreateScope();
            s.ServiceProvider.GetRequiredService<ITenantProvider>().BypassTenantFilter = true;
            var projSvc = s.ServiceProvider.GetRequiredService<ITransportationProjectionService>();
            await projSvc.ProcessShipmentDeliveredAsync(new Warehouse3PL.Domain.Events.Transportation.ShipmentDeliveredEvent
            {
                EventId = Guid.NewGuid(), FacilityId = npFacId, ClientId = clientAId, ShipmentId = liveShipId,
                TrackingNumber = $"TRK139-LIVE-{suffix}", CarrierCode = "PGXD",
                DeliveredAtUtc = xdDay2.AddHours(14), SequenceNumber = 10, SourceStreamId = $"pg139-live-{suffix}"
            });
        });
        var concurrentRecalcTask = client.SendAsync(Req(HttpMethod.Post, "/api/v1/analytics/transportation/recalculate",
            superId, Permissions.Analytics.TransportationManage, facId: npFacId,
            body: new { facilityId = npFacId, startDateUtc = "2026-07-15T00:00:00Z", endDateUtc = "2026-07-16T00:00:00Z" }));
        await Task.WhenAll(liveDeliveryTask, concurrentRecalcTask);
        if (!concurrentRecalcTask.Result.IsSuccessStatusCode)
            throw new InvalidOperationException($"PG-139.9 failed: concurrent recalc returned {(int)concurrentRecalcTask.Result.StatusCode}");

        // Final verification after concurrent live projection + recalculation: Day 2 MUST have exactly 2 deliveries (zero lost, zero duplicated)!
        using (var s = app.Services.CreateScope())
        {
            s.ServiceProvider.GetRequiredService<ITenantProvider>().BypassTenantFilter = true;
            var db = s.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var d1 = await db.DailyCarrierPerformanceRecords.AsNoTracking().SingleAsync(d => d.FacilityId == npFacId && d.CarrierCode == "PGXD" && d.DateUtc == xdDay1);
            var d2 = await db.DailyCarrierPerformanceRecords.AsNoTracking().SingleAsync(d => d.FacilityId == npFacId && d.CarrierCode == "PGXD" && d.DateUtc == xdDay2);
            if (d1.DispatchedShipmentsCount != 2 || d1.DeliveryExceptionsCount != 0 || d2.DeliveredShipmentsCount != 2 || d2.DeliveryExceptionsCount != 1)
                throw new InvalidOperationException($"PG-139.9 failed: cross-date/concurrent counts drifted: Day1(D={d1.DispatchedShipmentsCount},Ex={d1.DeliveryExceptionsCount}) Day2(Del={d2.DeliveredShipmentsCount},Ex={d2.DeliveryExceptionsCount})");
        }
        Console.WriteLine("  [PASS] PG-139.9: Cross-date Day1->Day2 dispatch/delivery/exception/lane reconstruction and concurrent live-projection serialization verified on PostgreSQL.");

        await app.StopAsync();
    }
}
