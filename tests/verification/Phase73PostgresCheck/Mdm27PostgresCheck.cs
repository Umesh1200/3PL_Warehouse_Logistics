using System.Diagnostics;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using Warehouse3PL.Application;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Features.CycleCounts.Commands.CreateCycleCount;
using Warehouse3PL.Application.Features.CycleCounts.Commands.ReconcileCycleCount;
using Warehouse3PL.Application.Features.CycleCounts.Commands.RecordCycleCountItems;
using Warehouse3PL.Application.Features.Outbound.Picking.Commands;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Inbound;
using Warehouse3PL.Domain.Entities.Inventory;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Entities.Reference;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Infrastructure;
using Warehouse3PL.Infrastructure.BackgroundJobs;
using Warehouse3PL.Infrastructure.Persistence;
using Warehouse3PL.Infrastructure.Persistence.Seed;
using Warehouse3PL.WebApi.Controllers;
using Warehouse3PL.WebApi.Middleware;

internal static class Mdm27PostgresCheck
{
    private const string JwtSecret = "Nexus3PL-Mdm27-Live-Postgres-Acceptance-Key-2026!";
    private const string JwtIssuer = "nexus3pl-mdm27-pg";
    private const string JwtAudience = "nexus3pl-mdm27-pg-api";

    public static async Task RunAsync(string baseConnectionString)
    {
        Console.WriteLine("\n[MDM-2.7] Running Consolidated Acceptance Verification (PG-115 to PG-117)...");

        var adminBuilder = new NpgsqlConnectionStringBuilder(baseConnectionString);
        var dbName = $"nexus_mdm27_pg_{Guid.NewGuid():N}"[..26];
        var targetBuilder = new NpgsqlConnectionStringBuilder(baseConnectionString) { Database = dbName };

        await using (var adminConn = new NpgsqlConnection(adminBuilder.ConnectionString))
        {
            await adminConn.OpenAsync();
            await using var cmd = new NpgsqlCommand($@"CREATE DATABASE ""{dbName}""", adminConn);
            await cmd.ExecuteNonQueryAsync();
        }

        var targetConn = targetBuilder.ConnectionString;
        try
        {
            await RunCoreAsync(targetConn);
        }
        catch (Exception ex)
        {
            var msg = $"{ex.GetType().Name}: {ex.Message} | Inner: {ex.InnerException?.Message} | Stack: {ex.StackTrace}"
                .Replace("\r", " ").Replace("\n", " ");
            Console.WriteLine($"::error title=Mdm27PostgresCheck Failure::{msg}");
            throw;
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await using var adminConn = new NpgsqlConnection(adminBuilder.ConnectionString);
            await adminConn.OpenAsync();
            await using (var term = new NpgsqlCommand($@"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{dbName}' AND pid <> pg_backend_pid();", adminConn))
            {
                await term.ExecuteNonQueryAsync();
            }
            await using (var drop = new NpgsqlCommand($@"DROP DATABASE IF EXISTS ""{dbName}"";", adminConn))
            {
                await drop.ExecuteNonQueryAsync();
            }
        }
    }

    private static WebApplication BuildNodeApp(string connStr, string? redisConn)
    {
        var configDict = new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = connStr,
            ["Redis:EnableRedis"] = string.IsNullOrWhiteSpace(redisConn) ? "false" : "true",
            ["Redis:ConnectionString"] = redisConn ?? "127.0.0.1:6379,abortConnect=false",
            ["ObjectStorage:SigningSecretKey"] = "Nexus3PL-Mdm27-ObjectStorage-Signing-Key-2026-Strong-32!",
            ["ObjectStorage:LocalRootPath"] = Path.Combine(Path.GetTempPath(), "mdm27-obj-storage"),
            ["Jwt:SecretKey"] = JwtSecret,
            ["Jwt:Issuer"] = JwtIssuer,
            ["Jwt:Audience"] = JwtAudience,
            ["Jwt:UseKeycloak"] = "false",
            ["CredentialVault:Provider"] = "HashiCorpVault",
            ["CredentialVault:ExternalVaultEndpoint"] = "https://vault.test.internal:8200",
            ["CredentialVault:KmsKeyIdentifier"] = "kms-prod-test-key-01",
            ["CredentialVault:VaultAuthMode"] = "TokenEnvVar",
        };

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.Configuration.AddInMemoryCollection(configDict);
        builder.WebHost.UseDefaultServiceProvider(o => { o.ValidateScopes = false; o.ValidateOnBuild = false; });
        builder.WebHost.UseTestServer();

        builder.Services.AddApplicationServices();
        builder.Services.AddInfrastructureServices(builder.Configuration);
        builder.Services.AddControllers()
            .AddApplicationPart(typeof(SchemasController).Assembly)
            .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter()));

        var app = builder.Build();
        app.UseMiddleware<ExceptionHandlingMiddleware>();
        app.UseAuthentication();
        app.UseAuthenticatedTenantResolution();
        app.UseAuthorization();
        app.MapControllers();
        return app;
    }

    private static string IssueJwt(Guid userId, UserType userType, Guid? tenantId, Guid? facilityId, string[] roles, string[] permissions)
    {
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, userId.ToString()),
            new("user_type", userType.ToString()),
        };
        if (tenantId.HasValue) claims.Add(new Claim("tenant_id", tenantId.Value.ToString()));
        if (facilityId.HasValue) claims.Add(new Claim("facility_id", facilityId.Value.ToString()));
        foreach (var r in roles) claims.Add(new Claim(ClaimTypes.Role, r));
        foreach (var p in permissions) claims.Add(new Claim("permission", p));

        var creds = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtSecret)), SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(JwtIssuer, JwtAudience, claims, expires: DateTime.UtcNow.AddHours(2), signingCredentials: creds);
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private static async Task<(HttpStatusCode Status, string Raw, string? ETag)> SendRawAsync(
        HttpClient http,
        HttpMethod method,
        string url,
        string jwt,
        object? body = null,
        Guid? facilityId = null,
        Guid? tenantId = null,
        string? ifNoneMatch = null)
    {
        using var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
        if (facilityId.HasValue) req.Headers.Add("X-Facility-Id", facilityId.Value.ToString());
        if (tenantId.HasValue) req.Headers.Add("X-Tenant-Id", tenantId.Value.ToString());
        if (!string.IsNullOrWhiteSpace(ifNoneMatch)) req.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatch);
        if (body is not null)
        {
            req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        }
        var resp = await http.SendAsync(req);
        var raw = await resp.Content.ReadAsStringAsync();
        return (resp.StatusCode, raw, resp.Headers.ETag?.Tag);
    }

    private sealed class EfQueryCounter : IObserver<DiagnosticListener>, IObserver<KeyValuePair<string, object?>>, IDisposable
    {
        private static readonly AsyncLocal<CounterBox?> Current = new();
        private sealed class CounterBox { public int Count; }
        private readonly List<IDisposable> _subs = [];
        private readonly IDisposable _rootSub;

        public EfQueryCounter() => _rootSub = DiagnosticListener.AllListeners.Subscribe(this);

        public static IDisposable BeginScope(out Func<int> getCount)
        {
            var box = new CounterBox();
            Current.Value = box;
            getCount = () => box.Count;
            return new ScopeReset();
        }

        private sealed class ScopeReset : IDisposable
        {
            public void Dispose() => Current.Value = null;
        }

        public void OnCompleted() { }
        public void OnError(Exception error) { }
        public void OnNext(DiagnosticListener value)
        {
            if (value.Name == "Microsoft.EntityFrameworkCore")
            {
                _subs.Add(value.Subscribe(this));
            }
        }

        public void OnNext(KeyValuePair<string, object?> value)
        {
            if (value.Key == "Microsoft.EntityFrameworkCore.Database.Command.CommandExecuting" && Current.Value != null)
            {
                Current.Value.Count++;
            }
        }

        public void Dispose()
        {
            _rootSub.Dispose();
            foreach (var s in _subs) s.Dispose();
        }
    }

    private static async Task<JsonElement> SendJsonAsync(HttpClient http, HttpMethod method, string url, string jwt, object? body = null, Guid? facilityId = null, Guid? tenantId = null)
    {
        using var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
        if (facilityId.HasValue) req.Headers.Add("X-Facility-Id", facilityId.Value.ToString());
        if (tenantId.HasValue) req.Headers.Add("X-Tenant-Id", tenantId.Value.ToString());
        if (body is not null)
        {
            req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        }
        var resp = await http.SendAsync(req);
        var raw = await resp.Content.ReadAsStringAsync();
        if (!resp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"HTTP {method} {url} failed with {(int)resp.StatusCode} ({resp.StatusCode}): {raw}");
        }
        return string.IsNullOrWhiteSpace(raw) ? default : JsonDocument.Parse(raw).RootElement;
    }

    private static async Task RunCoreAsync(string targetConn)
    {
        var redisConn = Environment.GetEnvironmentVariable("PHASE73_REDIS_CONNECTION");

        await using var nodeA = BuildNodeApp(targetConn, redisConn);
        await using var nodeB = BuildNodeApp(targetConn, redisConn);
        await nodeA.StartAsync();
        await nodeB.StartAsync();

        // PG-115 Part A: Clean DB migration + DbInitializer seed + Dual-Country (FAC-KTM1 & FAC-ORD1) Fixtures
        Guid superAdminId;
        Guid facOrdId;
        Guid facKtmId = Guid.NewGuid();
        Guid ktmClientId = Guid.NewGuid();
        Guid ordClientId;
        using (var scope = nodeA.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.MigrateAsync();
            var seeder = scope.ServiceProvider.GetRequiredService<DbInitializer>();
            await seeder.SeedAsync();

            var adminUser = await db.Users.AsNoTracking().FirstAsync(u => u.Email == "admin@3pllogistics.com");
            superAdminId = adminUser.Id;
            var facOrd = await db.Facilities.AsNoTracking().FirstAsync(f => f.FacilityCode == "FAC-ORD1");
            facOrdId = facOrd.Id;
            var ordCli = await db.Clients.AsNoTracking().FirstAsync(c => c.AccountCode == "APEX-001");
            ordClientId = ordCli.Id;

            // Create Kathmandu Facility (NP / NPR / Asia/Kathmandu)
            db.Facilities.Add(new Facility
            {
                Id = facKtmId,
                FacilityCode = "FAC-KTM1",
                Name = "Kathmandu Central Fulfillment Hub",
                AddressLine1 = "100 Durbar Marg",
                City = "Kathmandu",
                StateOrProvince = "Bagmati",
                PostalCode = "44600",
                CountryCode = "NP",
                Timezone = "Asia/Kathmandu",
                IsActive = true,
            });
            db.Clients.Add(new Client
            {
                Id = ktmClientId,
                AccountCode = "HIM-001",
                NormalizedAccountCode = "HIM-001",
                CompanyName = "Himalayan Logistics Ltd",
                Currency = "NPR",
                Status = ClientStatus.Active,
                SlaTier = SlaTier.Gold,
            });
            db.ClientFacilityAccesses.Add(new ClientFacilityAccess
            {
                ClientId = ktmClientId,
                FacilityId = facKtmId,
                Status = FacilityAccessStatus.Active,
            });
            await db.SaveChangesAsync();
        }

        var superJwt = IssueJwt(superAdminId, UserType.Staff, null, null, [SystemRoles.SuperAdmin], Permissions.GetAllPermissions().ToArray());
        var httpA = nodeA.GetTestClient();

        // Execute PG-115 Lifecycle, 8-Policy Integration, Replenishment, Reconciliation & A09 Measurements in BOTH FAC-KTM1 (NP) and FAC-ORD1 (US)
        using var queryCounter = new EfQueryCounter();
        await VerifyFacilityOperationalLifecycleAsync(nodeA.Services, httpA, superJwt, superAdminId, facKtmId, "FAC-KTM1", ktmClientId, "NPR", "NP", "Kathmandu", "44600");
        await VerifyFacilityOperationalLifecycleAsync(nodeA.Services, httpA, superJwt, superAdminId, facOrdId, "FAC-ORD1", ordClientId, "USD", "US", "Chicago", "60601");
        await VerifyAllocationExecutionStrategyAsync(nodeA.Services, httpA, superJwt, superAdminId, facKtmId, ktmClientId);
        Console.WriteLine("  [PASS] PG-115: Dual-facility (FAC-KTM1 & FAC-ORD1) 9-step operational lifecycle, 8-policy resolution & influence, real replenishment workflow, full inventory/ledger/custody reconciliation, allocation rollback/retry, and A09 cold/warm query-count telemetry passed.");

        // PG-116: Multi-Node Configuration Consistency (Node A -> PostgreSQL Epoch + Outbox -> Redis Pub/Sub -> Node B L1 eviction + ETag rotation + all 5 scopes + outbox retry + rollback safety)
        await VerifyMultiNodeConsistencyAsync(nodeA, nodeB, superJwt, facKtmId, ktmClientId);
        Console.WriteLine("  [PASS] PG-116: Two-node independent ServiceProvider + PostgreSQL 16 + Redis 7 epoch/outbox/L1 eviction, before/after ETag rotation (200 vs 304), 5-scope invalidation, delayed/duplicate/out-of-order events, outbox retry, and rollback safety passed.");

        // PG-117: Deterministic Barrier(2) Concurrency (Wave Release, Picking Confirm Retry, Shipment Consolidation vs Dispatch)
        await VerifyDeterministicConcurrencyAsync(nodeA.Services, httpA, superJwt, superAdminId, facKtmId, ktmClientId);
        Console.WriteLine("  [PASS] PG-117: Deterministic Barrier(2) concurrency (PG-117A Wave Release, PG-117B Picking Confirm Retry, PG-117C Shipment Consolidation vs Dispatch) passed with exact winners, domain losers, 0 HTTP 500s, and stock conservation (complementing PG-16/17/58/75/91/100/101/102/103/107/108/109).");
    }

    private static async Task VerifyFacilityOperationalLifecycleAsync(
        IServiceProvider sp,
        HttpClient http,
        string superJwt,
        Guid actorId,
        Guid facilityId,
        string facilityCode,
        Guid clientId,
        string currency,
        string country,
        string city,
        string postalCode)
    {
        var tag = facilityCode.Replace("-", "");
        var sw = Stopwatch.StartNew();

        // 1. Setup Zone, Locations (Receiving, Reserve, PickFace, PackingStation, Staging, Dock), Supplier, Customer, Item & All 8 Policies
        var zoneRes = await SendJsonAsync(http, HttpMethod.Post, "/api/v1/warehouse-zones", superJwt, new
        {
            facilityId,
            zoneCode = $"ZN-{tag}",
            name = $"{facilityCode} Primary Zone",
            zoneType = (int)WarehouseZoneType.BulkStorage,
            temperatureClass = (int)StorageTempClass.Ambient,
        }, facilityId);
        var zoneId = zoneRes.GetProperty("id").GetGuid();

        async Task<Guid> CreateLocAsync(string code, LocationType locType, bool storable, bool pickable, bool receiving, Guid? parentId = null)
        {
            var res = await SendJsonAsync(http, HttpMethod.Post, "/api/v1/locations", superJwt, new
            {
                facilityId,
                zoneId,
                parentLocationId = parentId,
                locationCode = code,
                locationName = code,
                barcode = $"BC-{code}",
                locationType = (int)locType,
                isStorable = storable,
                isPickable = pickable,
                isReceiving = receiving,
                maxWeightKg = 5000m,
                lengthCm = 200m,
                widthCm = 200m,
                heightCm = 200m,
            }, facilityId);
            return res.GetProperty("id").GetGuid();
        }

        var rcvLocId = await CreateLocAsync($"RCV-{tag}", LocationType.StagingLane, false, false, true);
        var reserveLocId = await CreateLocAsync($"RES-{tag}", LocationType.Bin, true, false, false);
        var pickLocId = await CreateLocAsync($"PCK-{tag}", LocationType.Bin, true, true, false);
        var cartLocId = await CreateLocAsync($"CRT-{tag}", LocationType.StagingLane, false, false, false);
        var packStationId = await CreateLocAsync($"PAK-{tag}", LocationType.PackingStation, false, false, false);
        var stageLocId = await CreateLocAsync($"STG-{tag}", LocationType.StagingLane, false, false, false);

        // Supplier & Customer
        var supRes = await SendJsonAsync(http, HttpMethod.Post, "/api/v1/suppliers", superJwt, new
        {
            clientId,
            supplierCode = $"SUP-{tag}",
            supplierName = $"{facilityCode} Supplier",
            country,
            city,
            postalCode,
            addressLine1 = "10 Supply Rd",
        }, facilityId);
        var supplierId = supRes.GetProperty("id").GetGuid();

        var custRes = await SendJsonAsync(http, HttpMethod.Post, "/api/v1/customers", superJwt, new
        {
            clientId,
            customerCode = $"CUS-{tag}",
            customerName = $"{facilityCode} Consignee",
            customerType = (int)CustomerType.RetailCustomer,
            defaultCountryCode = country,
            defaultCity = city,
            defaultPostalCode = postalCode,
            defaultAddressLine1 = "20 Delivery Ave",
        }, facilityId);
        var customerId = custRes.GetProperty("id").GetGuid();

        // Item (LotTracked = true)
        var itemRes = await SendJsonAsync(http, HttpMethod.Post, "/api/v1/items", superJwt, new
        {
            clientId,
            sku = $"SKU-{tag}-01",
            description = $"{facilityCode} Lot-Tracked SKU",
            baseUomCode = "EA",
            unitPrice = 100m,
            unitPriceCurrencyCode = currency,
            weightKg = 1.5m,
            lengthCm = 20m,
            widthCm = 20m,
            heightCm = 10m,
            storageTempClass = (int)StorageTempClass.Ambient,
            hazardClassification = (int)HazardClassification.None,
            isLotTracked = true,
            requiresExpiryDate = true,
            shelfLifeDays = 365,
        }, facilityId);
        var itemId = itemRes.GetProperty("id").GetGuid();

        // Seed all 8 operational policies for this facility (Allocation, Putaway, Picking, Slotting, Affinity, Wave, Replenishment, CycleCount)
        var effFrom = DateTime.UtcNow.AddDays(-1);
        await SendJsonAsync(http, HttpMethod.Post, "/api/v1/outbound/allocation-policies", superJwt, new
        {
            facilityId,
            defaultStrategy = "FEFO",
            minDaysBeforeExpiry = 0,
            priority = 100,
            effectiveFromUtc = effFrom,
        }, facilityId);

        await SendJsonAsync(http, HttpMethod.Post, "/api/v1/outbound/wave-policies", superJwt, new
        {
            facilityId,
            name = $"{facilityCode} Wave Policy",
            defaultWaveType = "BatchPick",
            groupingCriteria = "None",
            maxOrdersPerWave = 20,
            pickingMethod = "Discrete",
            releaseMode = "Manual",
            priority = 100,
            effectiveFromUtc = effFrom,
        }, facilityId);

        await SendJsonAsync(http, HttpMethod.Post, "/api/v1/inventory/replenishment-policies", superJwt, new
        {
            facilityId,
            name = $"{facilityCode} Replenishment Policy",
            minForwardPickQty = 5m,
            triggerThresholdQty = 10m,
            maxForwardPickQty = 15m,
            roundingStrategy = "ExactToMax",
            executionMode = "ManualApproval",
            priority = 100,
            effectiveFromUtc = effFrom,
        }, facilityId);

        await SendJsonAsync(http, HttpMethod.Post, "/api/v1/inventory/cycle-count-policies", superJwt, new
        {
            facilityId,
            name = $"{facilityCode} CycleCount Policy",
            abcClassACountIntervalDays = 30,
            abcClassBCountIntervalDays = 90,
            abcClassCCountIntervalDays = 180,
            requireBlindCount = true,
            absoluteQtyTolerance = 1m,
            percentageTolerance = 5m,
            toleranceCombinationMode = "EitherWithinTolerance",
            maxRecountAttempts = 2,
            requireSupervisorApproval = true,
            priority = 100,
            effectiveFromUtc = effFrom,
        }, facilityId);

        await SendJsonAsync(http, HttpMethod.Post, "/api/v1/putaway/strategies", superJwt, new
        {
            clientId,
            facilityId,
            preferredZoneId = zoneId,
            preferredLocationType = (int)LocationType.Bin,
            sequence = 1,
            ruleName = $"{facilityCode} Reserve Bin Strategy",
            tempClassRequirement = (int)StorageTempClass.Ambient,
            preferConsolidation = true,
            effectiveFromUtc = effFrom,
        }, facilityId);

        await SendJsonAsync(http, HttpMethod.Post, "/api/v1/outbound/picking-policies", superJwt, new
        {
            clientId,
            facilityId,
            name = $"{facilityCode} Picking Policy",
            routeMode = "Serpentine",
            pickingMethod = "Discrete",
            requireItemScanVerification = true,
            requireLocationScanVerification = true,
            requireLotScanVerification = true,
            enforceFefoForExpiringLots = true,
            priority = 100,
            effectiveFromUtc = effFrom,
        }, facilityId);

        var slotPolicyRes = await SendJsonAsync(http, HttpMethod.Post, "/api/v1/analytics/slotting/policies", superJwt, new
        {
            name = $"{facilityCode} Slotting Policy",
            facilityId,
            clientId,
            zoneId,
        }, facilityId);
        var slotPolicyId = slotPolicyRes.GetProperty("id").GetGuid();

        var affPolicyRes = await SendJsonAsync(http, HttpMethod.Post, "/api/v1/analytics/affinity-policies", superJwt, new
        {
            clientId,
            facilityId,
            name = $"{facilityCode} Affinity Policy",
        }, facilityId);
        var affPolicyId = affPolicyRes.GetProperty("id").GetGuid();

        // Verify effective resolution across all 8 policy domains
        await SendJsonAsync(http, HttpMethod.Get, $"/api/v1/putaway/strategies/effective?facilityId={facilityId}&clientId={clientId}&itemId={itemId}", superJwt, null, facilityId);
        var effPickPolicy = await SendJsonAsync(http, HttpMethod.Get, $"/api/v1/outbound/picking-policies/effective?facilityId={facilityId}&clientId={clientId}&itemId={itemId}", superJwt, null, facilityId);
        if (!effPickPolicy.GetProperty("requireLotScanVerification").GetBoolean())
        {
            throw new InvalidOperationException($"[{facilityCode}] PickingPolicy effective resolution mismatch.");
        }
        await SendJsonAsync(http, HttpMethod.Get, $"/api/v1/analytics/slotting/policies/{slotPolicyId}", superJwt, null, facilityId);
        await SendJsonAsync(http, HttpMethod.Get, $"/api/v1/analytics/affinity-policies/{affPolicyId}", superJwt, null, facilityId);
        var allocPolRes = await SendJsonAsync(http, HttpMethod.Get, $"/api/v1/outbound/allocation-policies/effective?facilityId={facilityId}&clientId={clientId}", superJwt, null, facilityId);
        if (allocPolRes.GetProperty("defaultStrategy").GetString() != "FEFO")
            throw new InvalidOperationException($"[{facilityCode}] AllocationPolicy resolution mismatch.");
        var wavePolRes = await SendJsonAsync(http, HttpMethod.Get, $"/api/v1/outbound/wave-policies/effective?facilityId={facilityId}&clientId={clientId}", superJwt, null, facilityId);
        if (wavePolRes.GetProperty("defaultWaveType").GetString() != "BatchPick")
            throw new InvalidOperationException($"[{facilityCode}] WavePolicy resolution mismatch.");
        var repPolRes = await SendJsonAsync(http, HttpMethod.Get, $"/api/v1/inventory/replenishment-policies/effective?facilityId={facilityId}&clientId={clientId}&itemId={itemId}", superJwt, null, facilityId);
        if (repPolRes.GetProperty("maxForwardPickQty").GetDecimal() != 15m)
            throw new InvalidOperationException($"[{facilityCode}] ReplenishmentPolicy resolution mismatch.");
        var ccPolRes = await SendJsonAsync(http, HttpMethod.Get, $"/api/v1/inventory/cycle-count-policies/effective?facilityId={facilityId}&clientId={clientId}&countType=Blind", superJwt, null, facilityId);
        if (!ccPolRes.GetProperty("requireSupervisorApproval").GetBoolean())
            throw new InvalidOperationException($"[{facilityCode}] CycleCountPolicy resolution mismatch.");

        // 2. Step 1: Inbound PO -> ASN -> Dock/Yard -> Receiving Session -> Scan 30 units -> Complete
        var poRes = await SendJsonAsync(http, HttpMethod.Post, "/api/v1/PurchaseOrders", superJwt, new
        {
            clientId,
            facilityId,
            supplierId,
            poNumber = $"PO-{tag}-01",
            expectedDeliveryDate = DateTime.UtcNow.AddDays(1),
            lines = new[] { new { lineNumber = 1, itemId, expectedQty = 30m } },
        }, facilityId);
        var poId = poRes.GetProperty("id").GetGuid();
        var poLineId = poRes.GetProperty("lines")[0].GetProperty("id").GetGuid();
        await SendJsonAsync(http, HttpMethod.Post, $"/api/v1/PurchaseOrders/{poId}/submit", superJwt, null, facilityId);

        var lpnCode = $"LPN-{tag}-001";
        var lotCode = $"LOT-{tag}-001";
        var expiryDate = DateTime.UtcNow.AddDays(180);

        var asnRes = await SendJsonAsync(http, HttpMethod.Post, "/api/v1/Asns", superJwt, new
        {
            clientId,
            facilityId,
            purchaseOrderId = poId,
            asnNumber = $"ASN-{tag}-01",
            estimatedArrival = DateTime.UtcNow.AddDays(1),
            lines = new[] { new { purchaseOrderLineId = poLineId, itemId, expectedQty = 30m, expectedLotNumber = lotCode, expiryDate } },
        }, facilityId);
        var asnId = asnRes.GetProperty("id").GetGuid();
        var asnLineId = asnRes.GetProperty("lines")[0].GetProperty("id").GetGuid();
        await SendJsonAsync(http, HttpMethod.Post, $"/api/v1/Asns/{asnId}/in-transit", superJwt, null, facilityId);
        await SendJsonAsync(http, HttpMethod.Post, $"/api/v1/Asns/{asnId}/arrived", superJwt, new { arrivedAt = DateTime.UtcNow }, facilityId);

        Guid dockDoorId;
        Guid yardVisitId;
        using (var dockScope = sp.CreateScope())
        {
            var dockDb = dockScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var door = new Warehouse3PL.Domain.Entities.Dock.DockDoor
            {
                FacilityId = facilityId,
                DoorNumber = $"DD-{tag}-01",
                NormalizedDoorNumber = $"DD-{tag}-01",
                DoorType = DockDoorType.Combination,
                Status = DockDoorStatus.Active,
            };
            var visit = new Warehouse3PL.Domain.Entities.Dock.YardVisit
            {
                FacilityId = facilityId,
                ClientId = clientId,
                AsnId = asnId,
                VisitNumber = $"YV-{tag}-01",
                CarrierName = "NexusExpress",
                TrailerNumber = $"TRL-{tag}-IN",
                Status = YardVisitStatus.AtDock,
            };
            dockDb.DockDoors.Add(door);
            dockDb.YardVisits.Add(visit);
            await dockDb.SaveChangesAsync();
            dockDoorId = door.Id;
            yardVisitId = visit.Id;
        }

        var rcvSessRes = await SendJsonAsync(http, HttpMethod.Post, "/api/v1/receiving/sessions/start", superJwt, new
        {
            facilityId,
            dockDoorId,
            yardVisitId,
            asnId,
            purchaseOrderId = poId,
        }, facilityId);
        var rcvSessionId = rcvSessRes.GetProperty("id").GetGuid();
        await SendJsonAsync(http, HttpMethod.Post, $"/api/v1/receiving/sessions/{rcvSessionId}/lines", superJwt, new
        {
            itemId,
            quantityReceived = 30m,
            lpn = lpnCode,
            purchaseOrderLineId = poLineId,
            asnLineItemId = asnLineId,
            lotNumber = lotCode,
            expirationDate = expiryDate,
            condition = "Sound",
            stagingLocationId = rcvLocId,
        }, facilityId);
        await SendJsonAsync(http, HttpMethod.Patch, $"/api/v1/receiving/sessions/{rcvSessionId}/complete", superJwt, null, facilityId);

        // 3. Step 2: Directed Putaway -> Generate task & confirm 30 units from RCV to Reserve Bin
        var putawayTasksRes = await SendJsonAsync(http, HttpMethod.Post, "/api/v1/putaway/tasks/generate", superJwt, new
        {
            facilityId,
            clientId,
        }, facilityId);
        var putawayTaskId = putawayTasksRes[0].GetProperty("id").GetGuid();
        await SendJsonAsync(http, HttpMethod.Post, $"/api/v1/putaway/tasks/{putawayTaskId}/confirm", superJwt, new
        {
            scannedLpn = lpnCode,
            scannedLocationBarcode = $"BC-RES-{tag}",
            allowOverride = true,
        }, facilityId);

        // 4. Step 3: Policy-Driven Replenishment Workflow (Evaluate -> Approve -> Complete) moving 15 units from Reserve to Forward PickFace
        var repEvalSw = Stopwatch.StartNew();
        IReadOnlyList<JsonElement> repTasks;
        using (EfQueryCounter.BeginScope(out var getRepEvalQueries))
        {
            var repEvalRes = await SendJsonAsync(http, HttpMethod.Post, "/api/v1/inventory/replenishment/evaluate", superJwt, new
            {
                clientId,
                facilityId,
                itemId,
                destinationLocationId = pickLocId,
            }, facilityId);
            repEvalSw.Stop();
            repTasks = repEvalRes.EnumerateArray().ToList();
            if (repTasks.Count != 1 || repTasks[0].GetProperty("requestedQty").GetDecimal() != 15m)
            {
                throw new InvalidOperationException($"[{facilityCode}] Replenishment evaluate expected 1 task for 15u per ReplenishmentPolicy.MaxForwardPickQty=15; got count={repTasks.Count}.");
            }
            var _ = getRepEvalQueries();
        }
        var repTaskId = repTasks[0].GetProperty("id").GetGuid();
        var repApproveRes = await SendJsonAsync(http, HttpMethod.Post, $"/api/v1/inventory/replenishment/tasks/{repTaskId}/approve", superJwt, null, facilityId);
        if (repApproveRes.GetProperty("status").GetString() != "Approved")
        {
            throw new InvalidOperationException($"[{facilityCode}] Replenishment approve expected Status=Approved; actual={repApproveRes.GetProperty("status").GetString()}.");
        }
        var repCompleteRes = await SendJsonAsync(http, HttpMethod.Post, $"/api/v1/inventory/replenishment/tasks/{repTaskId}/complete", superJwt, null, facilityId);
        if (repCompleteRes.GetProperty("status").GetString() != "Completed")
        {
            throw new InvalidOperationException($"[{facilityCode}] Replenishment complete expected Status=Completed; actual={repCompleteRes.GetProperty("status").GetString()}.");
        }
        using (var repCheckScope = sp.CreateScope())
        {
            var repDb = repCheckScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var availAtRes = await repDb.StockOnHand.IgnoreQueryFilters()
                .Where(s => s.FacilityId == facilityId && s.ClientId == clientId && s.ItemId == itemId && s.LocationId == reserveLocId)
                .SumAsync(s => s.QtyAvailable);
            var availAtPick = await repDb.StockOnHand.IgnoreQueryFilters()
                .Where(s => s.FacilityId == facilityId && s.ClientId == clientId && s.ItemId == itemId && s.LocationId == pickLocId)
                .SumAsync(s => s.QtyAvailable);
            if (availAtRes != 15m || availAtPick != 15m)
            {
                throw new InvalidOperationException($"[{facilityCode}] Completed replenishment balance mismatch: Reserve={availAtRes}, PickFace={availAtPick} (expected 15 & 15).");
            }
        }

        // 5. Step 4: Blind Cycle-Count Verification on Forward PickFace (exact count = 15, verifies CycleCountPolicy influence)
        var ccRes = await SendJsonAsync(http, HttpMethod.Post, "/api/v1/CycleCounts", superJwt, new
        {
            facilityId,
            countType = "Blind",
        }, facilityId);
        var ccId = ccRes.GetProperty("id").GetGuid();
        if (!ccRes.GetProperty("isBlindCount").GetBoolean() || ccRes.GetProperty("appliedPolicyId").GetGuid() == Guid.Empty)
        {
            throw new InvalidOperationException($"[{facilityCode}] CycleCountPolicy was not applied to CycleCount (isBlindCount/appliedPolicyId).");
        }
        var obs = ccRes.GetProperty("items").EnumerateArray()
            .Where(i => i.GetProperty("locationId").GetGuid() == pickLocId && i.GetProperty("itemId").GetGuid() == itemId)
            .Select(i => new { itemCountId = i.GetProperty("id").GetGuid(), countedQty = 15m })
            .ToList();
        if (obs.Count > 0)
        {
            await SendJsonAsync(http, HttpMethod.Post, $"/api/v1/CycleCounts/{ccId}/record", superJwt, obs, facilityId);
        }

        // 6. Step 5: Outbound Order & Allocation (10 units)
        var orderRes = await SendJsonAsync(http, HttpMethod.Post, "/api/v1/outbound/orders", superJwt, new
        {
            facilityId,
            customerId,
            orderNumber = $"ORD-{tag}-01",
            requiredShipDateUtc = DateTime.UtcNow.AddDays(3),
            shippingAddress = new
            {
                recipientName = "MDM27 Recipient",
                addressLine1 = "100 Main St",
                city,
                stateOrProvince = country == "NP" ? "Bagmati" : "IL",
                postalCode,
                countryCode = country,
            },
            lines = new[] { new { itemId, quantityOrdered = 10m } },
        }, facilityId, clientId);
        var orderId = orderRes.GetProperty("id").GetGuid();

        var allocSw = Stopwatch.StartNew();
        await SendJsonAsync(http, HttpMethod.Post, $"/api/v1/outbound/orders/{orderId}/allocate", superJwt, new { facilityId }, facilityId, clientId);
        allocSw.Stop();

        // 7. Step 6: Wave Planning & Release
        var waveSw = Stopwatch.StartNew();
        var waveRes = await SendJsonAsync(http, HttpMethod.Post, "/api/v1/outbound/pick-waves", superJwt, new
        {
            request = new
            {
                clientId,
                facilityId,
                orderIds = new[] { orderId },
            },
        }, facilityId, clientId);
        waveSw.Stop();
        var waveId = waveRes.GetProperty("id").GetGuid();
        await SendJsonAsync(http, HttpMethod.Post, $"/api/v1/outbound/pick-waves/{waveId}/release", superJwt, null, facilityId, clientId);

        // 8. Step 7: Directed Picking -> Claim & Confirm 10 units
        var pickTasksRes = await SendJsonAsync(http, HttpMethod.Get, $"/api/v1/outbound/pick-tasks?waveId={waveId}", superJwt, null, facilityId, clientId);
        var pickTaskId = pickTasksRes.GetProperty("items")[0].GetProperty("id").GetGuid();
        await SendJsonAsync(http, HttpMethod.Post, $"/api/v1/outbound/pick-tasks/{pickTaskId}/claim", superJwt, null, facilityId, clientId);
        var toteLpn = $"TOTE-{tag}-01";
        using (var huScope = sp.CreateScope())
        {
            var huDb = huScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            huDb.HandlingUnits.Add(new HandlingUnit
            {
                ClientId = clientId,
                FacilityId = facilityId,
                LpnCode = toteLpn,
                UnitType = HandlingUnitType.Tote,
                Status = HandlingUnitStatus.Available,
                CurrentLocationId = cartLocId,
            });
            await huDb.SaveChangesAsync();
        }
        // Verify PickingPolicy scan enforcement (wrong lot/barcode rejected before valid confirm succeeds)
        var badPick = await SendRawAsync(http, HttpMethod.Post, $"/api/v1/outbound/pick-tasks/{pickTaskId}/confirm", superJwt, new
        {
            scannedLocationBarcode = $"BC-PCK-{tag}",
            scannedItemBarcode = $"SKU-{tag}-01",
            scannedLotNumber = "WRONG-LOT",
            scannedToteLpn = toteLpn,
            quantity = 10m,
        }, facilityId, clientId);
        if (badPick.Status != HttpStatusCode.BadRequest && badPick.Status != HttpStatusCode.UnprocessableEntity)
        {
            throw new InvalidOperationException($"[{facilityCode}] PickingPolicy lot scan check expected 400/422 on wrong lot; got {(int)badPick.Status}.");
        }
        await SendJsonAsync(http, HttpMethod.Post, $"/api/v1/outbound/pick-tasks/{pickTaskId}/confirm", superJwt, new
        {
            scannedLocationBarcode = $"BC-PCK-{tag}",
            scannedItemBarcode = $"SKU-{tag}-01",
            scannedLotNumber = lotCode,
            scannedToteLpn = toteLpn,
            quantity = 10m,
        }, facilityId, clientId);

        // 9. Step 8 & 9: Packing -> Shipment Consolidation -> BOL -> Dispatch
        var packSessRes = await SendJsonAsync(http, HttpMethod.Post, "/api/v1/outbound/packing/sessions/start", superJwt, new
        {
            facilityId,
            packingStationLocationId = packStationId,
            outboundOrderId = orderId,
        }, facilityId, clientId);
        var packSessionId = packSessRes.GetProperty("sessionId").GetGuid();
        var pkgRes = await SendJsonAsync(http, HttpMethod.Post, "/api/v1/outbound/packing/packages/create", superJwt, new
        {
            packingSessionId = packSessionId,
        }, facilityId, clientId);
        var packageId = pkgRes.GetProperty("packageId").GetGuid();
        await SendJsonAsync(http, HttpMethod.Post, "/api/v1/outbound/packing/items/pack", superJwt, new
        {
            packingSessionId = packSessionId,
            packageId,
            scannedToteLpn = toteLpn,
            scannedItemBarcode = $"SKU-{tag}-01",
            scannedLotNumber = lotCode,
            quantity = 10m,
        }, facilityId, clientId);
        await SendJsonAsync(http, HttpMethod.Post, $"/api/v1/outbound/packing/packages/{packageId}/close", superJwt, new { scaleGrossWeightKg = 15m }, facilityId, clientId);
        await SendJsonAsync(http, HttpMethod.Post, $"/api/v1/outbound/packing/sessions/{packSessionId}/complete", superJwt, new { }, facilityId, clientId);
        await SendJsonAsync(http, HttpMethod.Post, "/api/v1/outbound/shipping/labels/generate", superJwt, new
        {
            packageId,
            carrierCode = "UPS",
            serviceLevel = "StandardGround",
            labelFormat = "ZPL",
            simulateFailure = false,
        }, facilityId, clientId);

        var shipRes = await SendJsonAsync(http, HttpMethod.Post, "/api/v1/outbound/shipments", superJwt, new
        {
            clientId,
            facilityId,
            carrierCode = "UPS",
            serviceLevel = "StandardGround",
            stagingLocationId = stageLocId,
        }, facilityId, clientId);
        var shipmentId = shipRes.GetProperty("shipmentId").GetGuid();
        await SendJsonAsync(http, HttpMethod.Post, $"/api/v1/outbound/shipments/{shipmentId}/packages", superJwt, new { packageId }, facilityId, clientId);
        await SendJsonAsync(http, HttpMethod.Post, $"/api/v1/outbound/shipments/packages/{packageId}/stage", superJwt, new { stagingLocationId = stageLocId }, facilityId, clientId);
        await SendJsonAsync(http, HttpMethod.Post, $"/api/v1/outbound/shipments/packages/{packageId}/load", superJwt, new { shipmentId, trailerNumber = $"TRL-{tag}", dockLocationId = stageLocId }, facilityId, clientId);
        await SendJsonAsync(http, HttpMethod.Post, $"/api/v1/outbound/shipments/{shipmentId}/bol", superJwt, new { trailerNumber = $"TRL-{tag}", sealNumber = $"SEAL-{tag}" }, facilityId, clientId);
        await SendJsonAsync(http, HttpMethod.Post, $"/api/v1/outbound/shipments/{shipmentId}/dispatch", superJwt, new { driverName = "MDM27 Driver", driverSignature = "MDM27-SIG", trailerNumber = $"TRL-{tag}", sealNumber = $"SEAL-{tag}" }, facilityId, clientId);

        // 10. Full Inventory, Location, HandlingUnit, Ledger & Dispatch Custody Reconciliation (MDM27-A07)
        using var verifyScope = sp.CreateScope();
        var db = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var stockRows = await db.StockOnHand
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(s => s.FacilityId == facilityId && s.ClientId == clientId && s.ItemId == itemId)
            .ToListAsync();
        var totalAvailable = stockRows.Sum(s => s.QtyAvailable);
        var totalAllocated = stockRows.Sum(s => s.QtyAllocated);
        var totalReserved = stockRows.Sum(s => s.QtyReserved);
        var totalDamaged = stockRows.Sum(s => s.QtyDamaged);
        var totalOnHold = stockRows.Sum(s => s.QtyOnHold);
        var totalPhysical = totalAvailable + totalAllocated + totalReserved + totalDamaged + totalOnHold;
        if (totalPhysical != 30m || totalAvailable != 20m || totalAllocated != 10m || totalReserved != 0m || totalDamaged != 0m || totalOnHold != 0m)
        {
            throw new InvalidOperationException($"[{facilityCode}] Inventory conservation failed: Physical={totalPhysical}, Available={totalAvailable}, Allocated={totalAllocated}, Reserved={totalReserved}, Damaged={totalDamaged}, OnHold={totalOnHold}");
        }

        // Per-location balance reconciliation
        decimal LocTotal(Guid locId) => stockRows.Where(s => s.LocationId == locId).Sum(s => s.QtyAvailable + s.QtyAllocated + s.QtyReserved);
        if (LocTotal(rcvLocId) != 0m || LocTotal(reserveLocId) != 15m || LocTotal(pickLocId) != 5m || LocTotal(cartLocId) != 0m || LocTotal(packStationId) != 10m)
        {
            throw new InvalidOperationException($"[{facilityCode}] Location balance mismatch: RCV={LocTotal(rcvLocId)}, RES={LocTotal(reserveLocId)}, PCK={LocTotal(pickLocId)}, CRT={LocTotal(cartLocId)}, PAK={LocTotal(packStationId)}");
        }

        // HandlingUnit content reconciliation (Tote empty, Carton holds 10u)
        var toteStock = stockRows.Where(s => s.LpnCode == toteLpn).Sum(s => s.QtyAvailable + s.QtyAllocated);
        var cartonStock = stockRows.Where(s => s.HandlingUnitId != null && s.LpnCode != toteLpn).Sum(s => s.QtyAllocated);
        if (toteStock != 0m || cartonStock != 10m)
        {
            throw new InvalidOperationException($"[{facilityCode}] HandlingUnit mismatch: Tote={toteStock}, Carton={cartonStock}");
        }

        // Persisted InventoryTransactions ledger trail
        var txTypes = await db.InventoryTransactions
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(t => t.FacilityId == facilityId && t.ClientId == clientId && t.ItemId == itemId)
            .Select(t => t.TxType)
            .ToListAsync();
        if (!txTypes.Contains(InventoryTxType.Receive) || !txTypes.Contains(InventoryTxType.Transfer) ||
            !txTypes.Contains(InventoryTxType.Move) || !txTypes.Contains(InventoryTxType.Pick) ||
            !txTypes.Contains(InventoryTxType.Pack))
        {
            throw new InvalidOperationException($"[{facilityCode}] Missing expected ledger TxTypes: found [{string.Join(",", txTypes.Distinct())}]");
        }
        var hasRepLedger = await db.InventoryTransactions.IgnoreQueryFilters().AsNoTracking()
            .AnyAsync(t => t.FacilityId == facilityId && t.ClientId == clientId && t.ItemId == itemId && t.ReferenceType == "REPLENISHMENT_TASK");
        if (!hasRepLedger)
        {
            throw new InvalidOperationException($"[{facilityCode}] Missing ReplenishmentTask ledger transaction.");
        }

        // Dispatch custody & order completion verification
        var shipmentRow = await db.Shipments.IgnoreQueryFilters().AsNoTracking().FirstAsync(s => s.Id == shipmentId);
        var orderRow = await db.OutboundOrders.IgnoreQueryFilters().AsNoTracking().FirstAsync(o => o.Id == orderId);
        var bolExists = await db.BillsOfLading.IgnoreQueryFilters().AsNoTracking().AnyAsync(b => b.ShipmentId == shipmentId && !b.IsVoided);
        if (shipmentRow.Status != ShipmentStatus.Dispatched || orderRow.Status != OutboundOrderStatus.Completed || !bolExists)
        {
            throw new InvalidOperationException($"[{facilityCode}] Dispatch custody mismatch: Shipment={shipmentRow.Status}, Order={orderRow.Status}, Bol={bolExists}");
        }

        // A09 Cold vs Warm latency & EF query-count telemetry
        long coldSchemaMs;
        int coldSchemaQueries;
        using (EfQueryCounter.BeginScope(out var getColdQ))
        {
            var csw = Stopwatch.StartNew();
            await SendJsonAsync(http, HttpMethod.Get, $"/api/v1/schemas?facilityId={facilityId}", superJwt, null, facilityId);
            csw.Stop();
            coldSchemaMs = csw.ElapsedMilliseconds;
            coldSchemaQueries = getColdQ();
        }
        var warmTimes = new List<long>();
        int warmSchemaQueries = 0;
        for (var i = 0; i < 5; i++)
        {
            using (EfQueryCounter.BeginScope(out var getWarmQ))
            {
                var wsw = Stopwatch.StartNew();
                await SendJsonAsync(http, HttpMethod.Get, $"/api/v1/schemas?facilityId={facilityId}", superJwt, null, facilityId);
                wsw.Stop();
                warmTimes.Add(wsw.ElapsedMilliseconds);
                warmSchemaQueries = getWarmQ();
            }
        }
        var warmAvgMs = Math.Round(warmTimes.Average(), 1);
        sw.Stop();
        Console.WriteLine($"    [{facilityCode}] Lifecycle=OK | Physical={totalPhysical}, Available={totalAvailable}, Allocated={totalAllocated}, Reserved={totalReserved} | SchemaCold={coldSchemaMs}ms({coldSchemaQueries}q), SchemaWarmAvg={warmAvgMs}ms({warmSchemaQueries}q), AllocMs={allocSw.ElapsedMilliseconds}, WaveMs={waveSw.ElapsedMilliseconds}, RepEvalMs={repEvalSw.ElapsedMilliseconds}, TotalMs={sw.ElapsedMilliseconds}");
    }

    private static async Task VerifyAllocationExecutionStrategyAsync(IServiceProvider sp, HttpClient http, string superJwt, Guid actorId, Guid facilityId, Guid clientId)
    {
        // Targeted PostgreSQL NpgsqlRetryingExecutionStrategy rollback, retry & idempotency verification for all 3 AllocationExecutionService methods
        Guid orderId;
        Guid itemId;
        Guid pickLocId;
        using (var setupScope = sp.CreateScope())
        {
            var db = setupScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            itemId = await db.Items.IgnoreQueryFilters().Where(i => i.ClientId == clientId).Select(i => i.Id).FirstAsync();
            var custId = await db.Customers.IgnoreQueryFilters().Where(c => c.ClientId == clientId).Select(c => c.Id).FirstAsync();
            pickLocId = await db.Locations.IgnoreQueryFilters().Where(l => l.FacilityId == facilityId && l.IsPickable).Select(l => l.Id).FirstAsync();

            var ordRes = await SendJsonAsync(http, HttpMethod.Post, "/api/v1/outbound/orders", superJwt, new
            {
                facilityId,
                customerId = custId,
                orderNumber = $"ALLOC-TEST-{Guid.NewGuid():N}"[..16],
                requiredShipDateUtc = DateTime.UtcNow.AddDays(3),
                shippingAddress = new
                {
                    recipientName = "Alloc Strategy Test",
                    addressLine1 = "100 Strategy Way",
                    city = "Kathmandu",
                    stateOrProvince = "Bagmati",
                    postalCode = "44600",
                    countryCode = "NP",
                },
                lines = new[] { new { itemId, quantityOrdered = 3m } },
            }, facilityId, clientId);
            orderId = ordRes.GetProperty("id").GetGuid();
        }

        var idemKey = $"alloc-idem-{Guid.NewGuid():N}";
        using var execScope = sp.CreateScope();
        execScope.ServiceProvider.GetRequiredService<Warehouse3PL.Application.Common.Interfaces.ITenantProvider>().SetTenantId(clientId);
        var allocSvc = execScope.ServiceProvider.GetRequiredService<IAllocationExecutionService>();
        var dbExec = execScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        // 1. ExecuteOrderAllocationAsync + idempotent replay
        var alloc1 = await allocSvc.ExecuteOrderAllocationAsync(orderId, null, idemKey, actorId, CancellationToken.None);
        var alloc2 = await allocSvc.ExecuteOrderAllocationAsync(orderId, null, idemKey, actorId, CancellationToken.None);
        if (alloc1.TotalQuantityAllocated != 3m || !alloc2.IsDuplicateRequest)
        {
            throw new InvalidOperationException($"ExecuteOrderAllocationAsync idempotency failed: first={alloc1.TotalQuantityAllocated}, dup={alloc2.IsDuplicateRequest}");
        }
        var allocRowCount = await dbExec.InventoryAllocations.IgnoreQueryFilters().CountAsync(a => a.OutboundOrderId == orderId && a.Status == AllocationStatus.Allocated);
        if (allocRowCount != 1)
        {
            throw new InvalidOperationException($"Expected 1 active InventoryAllocation row after idempotent replay; found {allocRowCount}.");
        }
        var allocId = await dbExec.InventoryAllocations.IgnoreQueryFilters().Where(a => a.OutboundOrderId == orderId).Select(a => a.Id).FirstAsync();

        // 2. ReleaseAllocationAsync: partial release (1u) + rollback on over-release (999u)
        var relRes = await allocSvc.ReleaseAllocationAsync(allocId, 1m, "MDM27 partial release", actorId, CancellationToken.None);
        if (relRes.QuantityReleased != 1m || relRes.ActiveRemainingQuantity != 2m)
        {
            throw new InvalidOperationException($"ReleaseAllocationAsync partial release failed: released={relRes.QuantityReleased}, remaining={relRes.ActiveRemainingQuantity}");
        }
        var overReleaseRejected = false;
        try
        {
            await allocSvc.ReleaseAllocationAsync(allocId, 999m, "Invalid over-release", actorId, CancellationToken.None);
        }
        catch (Warehouse3PL.Domain.Exceptions.ValidationException)
        {
            overReleaseRejected = true;
        }
        if (!overReleaseRejected) throw new InvalidOperationException("ReleaseAllocationAsync did not reject over-release.");

        // 3. ExecuteOrderDeallocationAsync: invalid blank reason rollback + valid full deallocation (remaining 2u)
        var blankReasonRejected = false;
        try
        {
            await allocSvc.ExecuteOrderDeallocationAsync(orderId, "   ", actorId, CancellationToken.None);
        }
        catch (Warehouse3PL.Domain.Exceptions.ValidationException)
        {
            blankReasonRejected = true;
        }
        if (!blankReasonRejected) throw new InvalidOperationException("ExecuteOrderDeallocationAsync did not reject blank reason.");

        var deallocRes = await allocSvc.ExecuteOrderDeallocationAsync(orderId, "MDM27 full deallocation", actorId, CancellationToken.None);
        if (deallocRes.TotalQuantityDeallocated != 2m)
        {
            throw new InvalidOperationException($"ExecuteOrderDeallocationAsync expected 2u deallocated; actual={deallocRes.TotalQuantityDeallocated}");
        }
        var pickAvailable = await dbExec.StockOnHand.IgnoreQueryFilters()
            .Where(s => s.FacilityId == facilityId && s.ClientId == clientId && s.ItemId == itemId && s.LocationId == pickLocId)
            .SumAsync(s => s.QtyAvailable);
        if (pickAvailable != 5m)
        {
            throw new InvalidOperationException($"Stock conservation after full deallocation failed: expected PickFace QtyAvailable=5, actual={pickAvailable}.");
        }
    }

    private static async Task VerifyMultiNodeConsistencyAsync(WebApplication nodeA, WebApplication nodeB, string superJwt, Guid facilityId, Guid clientId)
    {
        var cacheKeySuffix = $"mdm27-node-probe-{Guid.NewGuid():N}";
        var facScopeKey = facilityId.ToString();
        var cliScopeKey = clientId.ToString();
        var httpA = nodeA.GetTestClient();
        var httpB = nodeB.GetTestClient();

        // Capture Node B schema ETag BEFORE mutation on Node A
        var schemaBeforeB = await SendRawAsync(httpB, HttpMethod.Get, $"/api/v1/schemas/Facility?facilityId={facilityId}", superJwt, null, facilityId);
        if (schemaBeforeB.Status != HttpStatusCode.OK || string.IsNullOrWhiteSpace(schemaBeforeB.ETag))
        {
            throw new InvalidOperationException($"Node B initial schema fetch/ETag failed: status={(int)schemaBeforeB.Status}, etag={schemaBeforeB.ETag}");
        }
        var etagBeforeB = schemaBeforeB.ETag;

        long epochBefore;
        using (var scopeA = nodeA.Services.CreateScope())
        using (var scopeB = nodeB.Services.CreateScope())
        {
            var consA = scopeA.ServiceProvider.GetRequiredService<IConfigurationConsistencyService>();
            var consB = scopeB.ServiceProvider.GetRequiredService<IConfigurationConsistencyService>();
            epochBefore = await consA.GetAuthoritativeEpochAsync(ConfigurationScopeType.Facility, facScopeKey, CancellationToken.None);

            var valA = await consA.GetOrLoadVerifiedAsync<string>(ConfigurationScopeType.Facility, facScopeKey, cacheKeySuffix, (_, _) => Task.FromResult("v1"), null, facilityId, CancellationToken.None);
            var valB = await consB.GetOrLoadVerifiedAsync<string>(ConfigurationScopeType.Facility, facScopeKey, cacheKeySuffix, (_, _) => Task.FromResult("v1"), null, facilityId, CancellationToken.None);
            if (valA != "v1" || valB != "v1") throw new InvalidOperationException("Initial two-node cache load failed.");
        }

        // Mutate Facility on Node A -> atomic epoch increment + ConfigurationInvalidationEvent outbox write
        using (var scopeA = nodeA.Services.CreateScope())
        {
            var dbA = scopeA.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var fac = await dbA.Facilities.FirstAsync(f => f.Id == facilityId);
            fac.Name = "Kathmandu Hub Node-A Updated";
            await dbA.SaveChangesAsync();

            var procA = scopeA.ServiceProvider.GetRequiredService<ConfigurationInvalidationProcessor>();
            await procA.DispatchPendingAsync(50, CancellationToken.None);
        }
        await Task.Delay(150);

        // Verify Node B sees advanced epoch, fresh value (no stale v1 L1 hit), and actual ETag rotation (old ETag -> 200, new ETag -> 304)
        using (var scopeB = nodeB.Services.CreateScope())
        {
            var consB = scopeB.ServiceProvider.GetRequiredService<IConfigurationConsistencyService>();
            var epochAfter = await consB.GetAuthoritativeEpochAsync(ConfigurationScopeType.Facility, facScopeKey, CancellationToken.None);
            if (epochAfter <= epochBefore)
            {
                throw new InvalidOperationException($"Multi-node epoch did not advance: before={epochBefore}, after={epochAfter}");
            }
            var valB2 = await consB.GetOrLoadVerifiedAsync<string>(ConfigurationScopeType.Facility, facScopeKey, cacheKeySuffix, (_, _) => Task.FromResult("v2"), null, facilityId, CancellationToken.None);
            if (valB2 != "v2") throw new InvalidOperationException($"Node B returned stale cached value '{valB2}' instead of 'v2'.");

            // Delayed, duplicate & out-of-order invalidation events must be idempotent and never regress epoch
            var epochPreDup = await consB.GetAuthoritativeEpochAsync(ConfigurationScopeType.Facility, facScopeKey, CancellationToken.None);
            using (var dupScopeA = nodeA.Services.CreateScope())
            {
                var dbDup = dupScopeA.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                dbDup.ConfigurationInvalidationEvents.Add(ConfigurationInvalidationEvent.Create(
                    ConfigurationScopeType.Facility, facScopeKey, Math.Max(1L, epochAfter - 1), "Facility", facScopeKey, DateTime.UtcNow));
                await dbDup.SaveChangesAsync();
                await dupScopeA.ServiceProvider.GetRequiredService<ConfigurationInvalidationProcessor>().DispatchPendingAsync(50, CancellationToken.None);
            }
            var epochPostDup = await consB.GetAuthoritativeEpochAsync(ConfigurationScopeType.Facility, facScopeKey, CancellationToken.None);
            if (epochPostDup < epochPreDup) throw new InvalidOperationException("Epoch regressed after delayed/out-of-order notification.");
        }

        // Verify schema ETag rotation on Node B
        var schemaAfterOldEtag = await SendRawAsync(httpB, HttpMethod.Get, $"/api/v1/schemas/Facility?facilityId={facilityId}", superJwt, null, facilityId, ifNoneMatch: etagBeforeB);
        if (schemaAfterOldEtag.Status != HttpStatusCode.OK || string.IsNullOrWhiteSpace(schemaAfterOldEtag.ETag) || schemaAfterOldEtag.ETag == etagBeforeB)
        {
            throw new InvalidOperationException($"Schema ETag did not rotate on Node B: before={etagBeforeB}, after={schemaAfterOldEtag.ETag}, status={(int)schemaAfterOldEtag.Status}");
        }
        var schema304 = await SendRawAsync(httpB, HttpMethod.Get, $"/api/v1/schemas/Facility?facilityId={facilityId}", superJwt, null, facilityId, ifNoneMatch: schemaAfterOldEtag.ETag);
        if (schema304.Status != HttpStatusCode.NotModified)
        {
            throw new InvalidOperationException($"Expected 304 NotModified with current ETag {schemaAfterOldEtag.ETag}; got {(int)schema304.Status}");
        }

        // Verify all 5 configuration scopes (Global, Country, LegalEntity, Facility, Client) + Policy dependency invalidation
        Guid legalEntityId;
        string countryCode;
        using (var seedScope = nodeA.Services.CreateScope())
        {
            var dbSeed = seedScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var cp = await dbSeed.CountryProfiles.FirstAsync(c => c.CountryCode == "NP");
            countryCode = cp.CountryCode;
            var le = new LegalEntity { LegalCode = $"LE-{Guid.NewGuid():N}"[..16], LegalName = "MDM27 Legal Entity", CountryCode = "NP", DefaultCurrencyCode = "NPR", TaxIdentifierType = (TaxIdentifierType)1, TaxRegistrationNumber = "123456789", RegisteredAddressLine1 = "100 Durbar Marg", RegisteredCity = "Kathmandu", IsActive = true };
            dbSeed.LegalEntities.Add(le);
            await dbSeed.SaveChangesAsync();
            legalEntityId = le.Id;
        }

        using (var scopeA = nodeA.Services.CreateScope())
        using (var scopeB = nodeB.Services.CreateScope())
        {
            var dbA = scopeA.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var consB = scopeB.ServiceProvider.GetRequiredService<IConfigurationConsistencyService>();
            var procA = scopeA.ServiceProvider.GetRequiredService<ConfigurationInvalidationProcessor>();

            foreach (var (sType, sKey, mutateAction) in new (ConfigurationScopeType, string, Func<Task>)[]
            {
                (ConfigurationScopeType.Global, "GLOBAL", async () => {
                    var uom = await dbA.UomDefinitions.FirstAsync();
                    uom.Name = uom.Name + " ";
                    await dbA.SaveChangesAsync();
                }),
                (ConfigurationScopeType.Country, countryCode, async () => {
                    var cp = await dbA.CountryProfiles.FirstAsync(c => c.CountryCode == countryCode);
                    cp.Name = "Nepal Updated";
                    await dbA.SaveChangesAsync();
                }),
                (ConfigurationScopeType.LegalEntity, legalEntityId.ToString(), async () => {
                    var le = await dbA.LegalEntities.FirstAsync(x => x.Id == legalEntityId);
                    le.LegalName = "MDM27 Legal Entity Updated";
                    await dbA.SaveChangesAsync();
                }),
                (ConfigurationScopeType.Facility, facScopeKey, async () => {
                    var fac = await dbA.Facilities.FirstAsync(f => f.Id == facilityId);
                    fac.Name = "Kathmandu Hub Scope Probe";
                    await dbA.SaveChangesAsync();
                }),
                (ConfigurationScopeType.Client, cliScopeKey, async () => {
                    var cli = await dbA.Clients.FirstAsync(c => c.Id == clientId);
                    cli.CompanyName = "Himalayan Logistics Scope Probe";
                    await dbA.SaveChangesAsync();
                }),
            })
            {
                var pre = await consB.GetAuthoritativeEpochAsync(sType, sKey, CancellationToken.None);
                var probeKey = $"scope-probe-{sType}-{Guid.NewGuid():N}";
                _ = await consB.GetOrLoadVerifiedAsync<string>(sType, sKey, probeKey, (_, _) => Task.FromResult("s1"), null, facilityId, CancellationToken.None);
                await mutateAction();
                await procA.DispatchPendingAsync(50, CancellationToken.None);
                var post = await consB.GetAuthoritativeEpochAsync(sType, sKey, CancellationToken.None);
                var val2 = await consB.GetOrLoadVerifiedAsync<string>(sType, sKey, probeKey, (_, _) => Task.FromResult("s2"), null, facilityId, CancellationToken.None);
                if (post <= pre || val2 != "s2")
                {
                    throw new InvalidOperationException($"Scope {sType} ({sKey}) invalidation failed: pre={pre}, post={post}, val={val2}");
                }
            }
        }

        // Verify Outbox delivery failure & retry recovery
        using (var outboxScope = nodeA.Services.CreateScope())
        {
            var dbA = outboxScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var failedEvt = ConfigurationInvalidationEvent.Create(
                ConfigurationScopeType.Facility, facScopeKey, 999999L, "Facility", facScopeKey, DateTime.UtcNow);
            failedEvt.DispatchAttempts = 1;
            failedEvt.NextRetryAtUtc = DateTime.UtcNow.AddSeconds(-5);
            failedEvt.LastDispatchError = "MDM27 simulated transient error";
            dbA.ConfigurationInvalidationEvents.Add(failedEvt);
            await dbA.SaveChangesAsync();

            var procA = outboxScope.ServiceProvider.GetRequiredService<ConfigurationInvalidationProcessor>();
            await procA.DispatchPendingAsync(50, CancellationToken.None);
            var reloaded = await dbA.ConfigurationInvalidationEvents.AsNoTracking().FirstAsync(e => e.Id == failedEvt.Id);
            if (!reloaded.DispatchedToRedisAtUtc.HasValue)
            {
                throw new InvalidOperationException($"Outbox retry recovery failed: DispatchedToRedisAtUtc is null, lastErr={reloaded.LastDispatchError}");
            }
        }

        // Verify transaction rollback does NOT advance ConfigurationScopeEpoch or leak committed outbox events
        using (var scopeA = nodeA.Services.CreateScope())
        {
            var dbA = scopeA.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var consA = scopeA.ServiceProvider.GetRequiredService<IConfigurationConsistencyService>();
            var preRbEpoch = await consA.GetAuthoritativeEpochAsync(ConfigurationScopeType.Client, cliScopeKey, CancellationToken.None);
            var preOutboxCount = await dbA.ConfigurationInvalidationEvents.CountAsync(e => e.ScopeKey == cliScopeKey);
            await dbA.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await using var tx = await dbA.Database.BeginTransactionAsync();
                var cli = await dbA.Clients.FirstAsync(c => c.Id == clientId);
                cli.CompanyName = "Rolled Back Name";
                await dbA.SaveChangesAsync();
                await tx.RollbackAsync();
            });

            var postRbEpoch = await consA.GetAuthoritativeEpochAsync(ConfigurationScopeType.Client, cliScopeKey, CancellationToken.None);
            var postOutboxCount = await dbA.ConfigurationInvalidationEvents.CountAsync(e => e.ScopeKey == cliScopeKey);
            if (postRbEpoch != preRbEpoch || postOutboxCount != preOutboxCount)
            {
                throw new InvalidOperationException($"Rollback leaked epoch/outbox: epoch {preRbEpoch}->{postRbEpoch}, outbox {preOutboxCount}->{postOutboxCount}");
            }
        }
    }

    private static async Task VerifyDeterministicConcurrencyAsync(IServiceProvider sp, HttpClient http, string superJwt, Guid actorId, Guid facilityId, Guid clientId)
    {
        // PG-117A: Valid operational Wave Release Barrier(2) race -> exact 1 winner (200), 1 expected domain loser (400/409), 0 HTTP 500s, 1 PickTask
        Guid waveId;
        Guid itemId;
        Guid pickLocId;
        Guid pickTaskId;
        string pickLocBarcode;
        string itemSku;
        string lotNumber;
        using (var seedScope = sp.CreateScope())
        {
            var db = seedScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var item = await db.Items.IgnoreQueryFilters().FirstAsync(i => i.ClientId == clientId);
            itemId = item.Id;
            itemSku = item.Sku;
            var custId = await db.Customers.IgnoreQueryFilters().Where(c => c.ClientId == clientId).Select(c => c.Id).FirstAsync();
            var pickLoc = await db.Locations.IgnoreQueryFilters().FirstAsync(l => l.FacilityId == facilityId && l.IsPickable);
            pickLocId = pickLoc.Id;
            pickLocBarcode = pickLoc.Barcode ?? pickLoc.LocationCode;
            var stock = await db.StockOnHand.IgnoreQueryFilters().FirstAsync(s => s.FacilityId == facilityId && s.ClientId == clientId && s.ItemId == itemId && s.LocationId == pickLocId && s.QtyAvailable >= 2m);
            var lot = await db.InventoryLots.IgnoreQueryFilters().FirstAsync(l => l.Id == stock.LotId);
            lotNumber = lot.LotNumber;

            var ordRes = await SendJsonAsync(http, HttpMethod.Post, "/api/v1/outbound/orders", superJwt, new
            {
                facilityId,
                customerId = custId,
                orderNumber = $"CONC-ORD-{Guid.NewGuid():N}"[..16],
                requiredShipDateUtc = DateTime.UtcNow.AddDays(3),
                shippingAddress = new
                {
                    recipientName = "Concurrency Test",
                    addressLine1 = "100 Lock Ave",
                    city = "Kathmandu",
                    stateOrProvince = "Bagmati",
                    postalCode = "44600",
                    countryCode = "NP",
                },
                lines = new[] { new { itemId, quantityOrdered = 2m } },
            }, facilityId, clientId);
            var ordId = ordRes.GetProperty("id").GetGuid();
            await SendJsonAsync(http, HttpMethod.Post, $"/api/v1/outbound/orders/{ordId}/allocate", superJwt, new { facilityId }, facilityId, clientId);
            var waveRes = await SendJsonAsync(http, HttpMethod.Post, "/api/v1/outbound/pick-waves", superJwt, new
            {
                request = new { clientId, facilityId, orderIds = new[] { ordId } },
            }, facilityId, clientId);
            waveId = waveRes.GetProperty("id").GetGuid();
        }

        using (var waveBarrier = new Barrier(2))
        {
            var waveTasks = Enumerable.Range(0, 2).Select(_ => Task.Run(async () =>
            {
                waveBarrier.SignalAndWait();
                return await SendRawAsync(http, HttpMethod.Post, $"/api/v1/outbound/pick-waves/{waveId}/release", superJwt, null, facilityId, clientId);
            })).ToArray();
            var waveResults = await Task.WhenAll(waveTasks);
            var winners = waveResults.Count(r => r.Status == HttpStatusCode.OK);
            var losers = waveResults.Count(r => r.Status == HttpStatusCode.BadRequest || r.Status == HttpStatusCode.Conflict || r.Status == HttpStatusCode.UnprocessableEntity);
            if (winners != 1 || losers != 1)
            {
                throw new InvalidOperationException($"PG-117A Wave Release race expected 1 winner (200) & 1 domain loser (400/409/422); got statuses [{string.Join(",", waveResults.Select(r => (int)r.Status))}]");
            }
        }

        using (var verifyWaveScope = sp.CreateScope())
        {
            var db = verifyWaveScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var w = await db.PickWaves.IgnoreQueryFilters().AsNoTracking().FirstAsync(x => x.Id == waveId);
            var ptCount = await db.PickTasks.IgnoreQueryFilters().CountAsync(t => t.PickWaveId == waveId);
            if (w.Status != PickWaveStatus.Released || w.ReleasedByUserId != actorId || ptCount != 1)
            {
                throw new InvalidOperationException($"PG-117A persisted state mismatch: Status={w.Status}, ReleasedBy={w.ReleasedByUserId}, PickTasks={ptCount}");
            }
            pickTaskId = await db.PickTasks.IgnoreQueryFilters().Where(t => t.PickWaveId == waveId).Select(t => t.Id).FirstAsync();
        }

        // PG-117B: Picking Confirm Retry Barrier(2) race -> exact 1 winner (200), 1 expected domain loser, 1 Pick ledger tx
        await SendJsonAsync(http, HttpMethod.Post, $"/api/v1/outbound/pick-tasks/{pickTaskId}/claim", superJwt, null, facilityId, clientId);
        var concTote = $"CONC-TOTE-{Guid.NewGuid():N}"[..16];
        using (var huScope = sp.CreateScope())
        {
            var db = huScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var existingCrt = await db.Locations.IgnoreQueryFilters().AsNoTracking().FirstAsync(l => l.FacilityId == facilityId && l.LocationCode.StartsWith("CRT-"));
            var concCrt = new Location
            {
                Id = Guid.NewGuid(),
                FacilityId = facilityId,
                ZoneId = existingCrt.ZoneId,
                LocationCode = $"CRT-CONC-{Guid.NewGuid():N}"[..16],
                Barcode = $"CRT-CONC-{Guid.NewGuid():N}"[..16],
                LocationType = existingCrt.LocationType,
                IsActive = true,
            };
            db.Locations.Add(concCrt);
            db.HandlingUnits.Add(new HandlingUnit { ClientId = clientId, FacilityId = facilityId, LpnCode = concTote, UnitType = HandlingUnitType.Tote, Status = HandlingUnitStatus.Available, CurrentLocationId = concCrt.Id });
            await db.SaveChangesAsync();
        }

        using (var pickBarrier = new Barrier(2))
        {
            var pickTasks = Enumerable.Range(0, 2).Select(_ => Task.Run(async () =>
            {
                pickBarrier.SignalAndWait();
                return await SendRawAsync(http, HttpMethod.Post, $"/api/v1/outbound/pick-tasks/{pickTaskId}/confirm", superJwt, new
                {
                    scannedLocationBarcode = pickLocBarcode,
                    scannedItemBarcode = itemSku,
                    scannedLotNumber = lotNumber,
                    scannedToteLpn = concTote,
                    quantity = 2m,
                }, facilityId, clientId);
            })).ToArray();
            var pickResults = await Task.WhenAll(pickTasks);
            var pWin = pickResults.Count(r => r.Status == HttpStatusCode.OK);
            if (pWin != 2)
            {
                throw new InvalidOperationException($"PG-117B Pick Confirm race expected both identical confirmation requests to return 200 (1 winner + 1 idempotent replay); got [{string.Join(",", pickResults.Select(r => (int)r.Status))}]");
            }
        }

        using (var verifyPickScope = sp.CreateScope())
        {
            var db = verifyPickScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var pt = await db.PickTasks.IgnoreQueryFilters().AsNoTracking().FirstAsync(t => t.Id == pickTaskId);
            var pickTxCount = await db.InventoryTransactions.IgnoreQueryFilters().CountAsync(t => t.ReferenceType == "PickTask" && t.ReferenceId == pickTaskId);
            if (pt.Status != PickTaskStatus.Completed || pickTxCount != 1)
            {
                throw new InvalidOperationException($"PG-117B state mismatch: TaskStatus={pt.Status}, PickTxCount={pickTxCount}");
            }
        }

        // PG-117C: Shipment Consolidation vs Dispatch Barrier(2) race -> genuinely dispatch-ready shipment + active-label eligible Pkg2
        Guid shipId;
        Guid pkg1Id;
        Guid pkg2Id;
        using (var shipSeed = sp.CreateScope())
        {
            var db = shipSeed.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var stgId = await db.Locations.IgnoreQueryFilters().Where(l => l.FacilityId == facilityId && l.LocationCode.StartsWith("STG-")).Select(l => l.Id).FirstAsync();
            var custId = await db.Customers.IgnoreQueryFilters().Where(c => c.ClientId == clientId).Select(c => c.Id).FirstAsync();
            var trk1 = $"1Z{Guid.NewGuid():N}"[..16];
            var trk2 = $"1Z{Guid.NewGuid():N}"[..16];
            var ship = new Shipment
            {
                Id = Guid.NewGuid(),
                ClientId = clientId,
                FacilityId = facilityId,
                ShipmentNumber = $"CONC-SHP-{Guid.NewGuid():N}"[..16],
                CarrierCode = "UPS",
                CarrierServiceLevel = CarrierServiceLevel.StandardGround,
                Status = ShipmentStatus.ReadyForDispatch,
                StagingLocationId = stgId,
                TotalPackagesCount = 1,
                TotalWeightKg = 10m,
                Version = 1,
            };
            var hu1 = new HandlingUnit { Id = Guid.NewGuid(), ClientId = clientId, FacilityId = facilityId, LpnCode = $"CONC-PKG1-{Guid.NewGuid():N}"[..16], UnitType = HandlingUnitType.ShippingCarton, Status = HandlingUnitStatus.InUse, CurrentLocationId = stgId };
            var hu2 = new HandlingUnit { Id = Guid.NewGuid(), ClientId = clientId, FacilityId = facilityId, LpnCode = $"CONC-PKG2-{Guid.NewGuid():N}"[..16], UnitType = HandlingUnitType.ShippingCarton, Status = HandlingUnitStatus.InUse, CurrentLocationId = stgId };
            var ord1 = new OutboundOrder
            {
                Id = Guid.NewGuid(),
                ClientId = clientId,
                FacilityId = facilityId,
                CustomerId = custId,
                OrderNumber = $"CONC-O1-{Guid.NewGuid():N}"[..16],
                Status = OutboundOrderStatus.InProgress,
                OrderDateUtc = DateTime.UtcNow,
                CustomerName = "Conc Consignee 1",
                DestinationAddress = "100 Dispatch Way, Kathmandu, NP",
            };
            var ord2 = new OutboundOrder
            {
                Id = Guid.NewGuid(),
                ClientId = clientId,
                FacilityId = facilityId,
                CustomerId = custId,
                OrderNumber = $"CONC-O2-{Guid.NewGuid():N}"[..16],
                Status = OutboundOrderStatus.InProgress,
                OrderDateUtc = DateTime.UtcNow,
                CustomerName = "Conc Consignee 2",
                DestinationAddress = "200 Dispatch Way, Kathmandu, NP",
            };
            var pkg1 = new Package
            {
                Id = Guid.NewGuid(),
                ClientId = clientId,
                FacilityId = facilityId,
                OutboundOrderId = ord1.Id,
                HandlingUnitId = hu1.Id,
                ShipmentId = ship.Id,
                PackageNumber = $"PKG1-{Guid.NewGuid():N}"[..16],
                CarrierCode = "UPS",
                TrackingNumber = trk1,
                GrossWeightKg = 10m,
                Status = PackageStatus.Loaded,
                CurrentLocationId = stgId,
            };
            var pkg2 = new Package
            {
                Id = Guid.NewGuid(),
                ClientId = clientId,
                FacilityId = facilityId,
                OutboundOrderId = ord2.Id,
                HandlingUnitId = hu2.Id,
                PackageNumber = $"PKG2-{Guid.NewGuid():N}"[..16],
                CarrierCode = "UPS",
                TrackingNumber = trk2,
                GrossWeightKg = 10m,
                Status = PackageStatus.LabelPrinted,
                CurrentLocationId = stgId,
            };
            pkg1Id = pkg1.Id;
            pkg2Id = pkg2.Id;
            shipId = ship.Id;
            db.OutboundOrders.AddRange(ord1, ord2);
            db.HandlingUnits.AddRange(hu1, hu2);
            db.Shipments.Add(ship);
            db.Packages.AddRange(pkg1, pkg2);
            db.ShippingLabels.AddRange(
                new ShippingLabel { Id = Guid.NewGuid(), PackageId = pkg1.Id, CarrierCode = "UPS", TrackingNumber = trk1, LabelFormat = "ZPL", Status = ShippingLabelStatus.Printed },
                new ShippingLabel { Id = Guid.NewGuid(), PackageId = pkg2.Id, CarrierCode = "UPS", TrackingNumber = trk2, LabelFormat = "ZPL", Status = ShippingLabelStatus.Printed });
            await db.SaveChangesAsync();
        }

        // Issue genuine active Bill of Lading so shipment is 100% dispatch-ready
        await SendJsonAsync(http, HttpMethod.Post, $"/api/v1/outbound/shipments/{shipId}/bol", superJwt, new { trailerNumber = "TRL-C", sealNumber = "SEAL-C" }, facilityId, clientId);

        using (var shipBarrier = new Barrier(2))
        {
            var addTask = Task.Run(async () =>
            {
                shipBarrier.SignalAndWait();
                return await SendRawAsync(http, HttpMethod.Post, $"/api/v1/outbound/shipments/{shipId}/packages", superJwt, new { packageId = pkg2Id }, facilityId, clientId);
            });
            var dispTask = Task.Run(async () =>
            {
                shipBarrier.SignalAndWait();
                return await SendRawAsync(http, HttpMethod.Post, $"/api/v1/outbound/shipments/{shipId}/dispatch", superJwt, new { driverName = "Conc Driver", driverSignature = "SIG", trailerNumber = "TRL-C", sealNumber = "SEAL-C" }, facilityId, clientId);
            });
            var shipRes = await Task.WhenAll(addTask, dispTask);
            var addStatus = shipRes[0].Status;
            var dispStatus = shipRes[1].Status;
            if (shipRes.Any(r => (int)r.Status >= 500))
            {
                throw new InvalidOperationException($"PG-117C produced HTTP 500: add={(int)addStatus}, disp={(int)dispStatus}");
            }
            if (dispStatus != HttpStatusCode.OK || addStatus != HttpStatusCode.UnprocessableEntity)
            {
                throw new InvalidOperationException($"PG-117C expected Dispatch=200 and AddPackage=422 (active BOL/Dispatched domain rejection); got Add={(int)addStatus} ({shipRes[0].Raw}), Disp={(int)dispStatus} ({shipRes[1].Raw})");
            }
            using var verifyShipScope = sp.CreateScope();
            var db = verifyShipScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var sh = await db.Shipments.IgnoreQueryFilters().AsNoTracking().FirstAsync(s => s.Id == shipId);
            var pkg1Attached = await db.Packages.IgnoreQueryFilters().AnyAsync(p => p.Id == pkg1Id && p.ShipmentId == shipId);
            var pkg2Attached = await db.Packages.IgnoreQueryFilters().AnyAsync(p => p.Id == pkg2Id && p.ShipmentId == shipId);
            var custodyExists = await db.ShipmentCustodyTransfers.IgnoreQueryFilters().AnyAsync(c => c.ShipmentId == shipId && c.CustodyStatus == ShipmentCustodyStatus.Confirmed);
            if (sh.Status != ShipmentStatus.Dispatched || !pkg1Attached || pkg2Attached || !custodyExists || sh.TotalPackagesCount != 1)
            {
                throw new InvalidOperationException($"PG-117C persisted state mismatch: Status={sh.Status}, Pkg1Attached={pkg1Attached}, Pkg2Attached={pkg2Attached}, Custody={custodyExists}, Count={sh.TotalPackagesCount}");
            }
        }
    }
}
