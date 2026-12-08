using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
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
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Billing;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Infrastructure;
using Warehouse3PL.Infrastructure.Authentication;
using Warehouse3PL.Infrastructure.Authorization;
using Warehouse3PL.Infrastructure.Persistence;
using Warehouse3PL.Infrastructure.Persistence.Seed;
using Warehouse3PL.WebApi.Controllers;
using Warehouse3PL.WebApi.Middleware;

public static class Mdm31PostgresCheck
{
    private const string JwtSecret = "Phase73PostgresCheck-Mdm31-TaxMasters-Key-123456!";
    private const string JwtIssuer = "phase73-mdm31-check";
    private const string JwtAudience = "phase73-mdm31-audience";

    public static async Task RunAsync(string baseConnectionString)
    {
        Console.WriteLine("\n[MDM-3.1] Running Financial & Tax Master Foundations Verification (PG-118)...");

        var adminCsb = new NpgsqlConnectionStringBuilder(baseConnectionString);
        var dbName = $"wh3pl_mdm31_{Guid.NewGuid():N}"[..32];
        var targetCsb = new NpgsqlConnectionStringBuilder(baseConnectionString) { Database = dbName };

        await CreateDbAsync(adminCsb.ConnectionString, dbName);
        try
        {
            await RunCoreAsync(targetCsb.ConnectionString);
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            await DropDbAsync(adminCsb.ConnectionString, dbName);
        }
    }

    private static async Task RunCoreAsync(string targetConn)
    {
        var configDict = new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = targetConn,
            ["Redis:EnableRedis"] = "false",
            ["ObjectStorage:SigningSecretKey"] = "Nexus3PL-Mdm31-ObjectStorage-Signing-Key-2026-Strong-32!",
            ["ObjectStorage:LocalRootPath"] = Path.Combine(Path.GetTempPath(), "mdm31-obj-storage"),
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

        builder.Services.AddHttpContextAccessor();
        builder.Services.AddApplicationServices();
        builder.Services.AddInfrastructureServices(builder.Configuration);
        builder.Services.AddControllers().AddApplicationPart(typeof(TaxJurisdictionsController).Assembly);

        await using var app = builder.Build();
        app.UseMiddleware<ExceptionHandlingMiddleware>();
        app.UseAuthentication();
        app.UseAuthenticatedTenantResolution();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();

        var http = app.GetTestClient();

        Guid staffId;
        Guid clientId;
        Guid leNpId;
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.MigrateAsync();
            await scope.ServiceProvider.GetRequiredService<DbInitializer>().SeedAsync();

            staffId = await db.Users.IgnoreQueryFilters()
                .Where(u => u.UserType == UserType.Staff)
                .Select(u => u.Id)
                .FirstAsync();
            clientId = await db.Clients.IgnoreQueryFilters()
                .Select(c => c.Id)
                .FirstAsync();

            var le = LegalEntity.Create(
                $"LE-M31-{Guid.NewGuid():N}"[..16],
                "MDM31 Nepal Entity",
                null,
                "NP",
                TaxIdentifierType.PAN,
                "601234567",
                "Ring Road",
                null,
                "Kathmandu",
                "Bagmati",
                "44600",
                true,
                null,
                "NPR");
            db.LegalEntities.Add(le);
            await db.SaveChangesAsync();
            leNpId = le.Id;
        }

        var staffJwt = IssueJwt(staffId, UserType.Staff, null,
        [
            Permissions.Global.ComplianceView,
            Permissions.Global.ComplianceManage,
            Permissions.Billing.View,
            Permissions.Billing.ManageRates,
            Permissions.Clients.View,
            Permissions.Clients.Edit,
        ]);

        // 1. Create TaxJurisdiction, TaxRateRule, ClientTaxProfile over HTTP on live PG16
        var jurRes = await SendJsonAsync(http, HttpMethod.Post, "/api/v1/tax-jurisdictions", staffJwt, new
        {
            jurisdictionCode = $"NP-M31-{Guid.NewGuid():N}"[..16],
            name = "Nepal National Tax",
            countryCode = "NP",
            administrativeDivisionId = (Guid?)null,
            jurisdictionLevel = TaxJurisdictionLevel.National,
            taxAuthorityName = "IRD",
            defaultCurrencyCode = "NPR",
        });
        var jurId = jurRes.GetProperty("id").GetGuid();

        var fromUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        await SendJsonAsync(http, HttpMethod.Post, "/api/v1/tax-rate-rules", staffJwt, new
        {
            taxJurisdictionId = jurId,
            legalEntityId = leNpId,
            ruleCode = $"RULE-M31-{Guid.NewGuid():N}"[..16],
            ruleName = "PG16 VAT Rule",
            taxType = TaxType.VAT,
            exemptionTreatment = TaxExemptionStatus.Taxable,
            calculationBasis = TaxCalculationBasis.NetAmount,
            ratePercentage = 13.0m,
            applicableActivityCategory = "STORAGE",
            effectiveFromUtc = fromUtc,
            effectiveToUtc = (DateTime?)null,
            statutoryReference = "VAT Act",
        });

        await SendJsonAsync(http, HttpMethod.Post, "/api/v1/client-tax-profiles", staffJwt, new
        {
            clientId,
            taxJurisdictionId = jurId,
            countryCode = "NP",
            taxIdentifierType = TaxIdentifierType.PAN,
            taxRegistrationNumber = "609876543",
            exemptionStatus = TaxExemptionStatus.Taxable,
            exemptionCertificateNumber = (string?)null,
            exemptionCertificateExpiresAtUtc = (DateTime?)null,
            effectiveFromUtc = fromUtc,
            effectiveToUtc = (DateTime?)null,
            isDefaultForJurisdiction = true,
        });

        // 2. Verify PostgreSQL EXCLUDE USING gist enforces non-overlap at DB level (23P01) even bypassing app logic
        using (var dbScope = app.Services.CreateScope())
        {
            var db = dbScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

            db.TaxRateRules.Add(TaxRateRule.Create(
                jurId,
                leNpId,
                $"RAW-OVL-{Guid.NewGuid():N}"[..16],
                "Raw Overlap",
                TaxType.VAT,
                TaxExemptionStatus.Taxable,
                TaxCalculationBasis.NetAmount,
                15m,
                "STORAGE",
                fromUtc.AddDays(10),
                null,
                null));

            var ruleGistRejected = false;
            try
            {
                await db.SaveChangesAsync();
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException pg && pg.SqlState == "23P01")
            {
                ruleGistRejected = true;
            }
            if (!ruleGistRejected)
            {
                throw new InvalidOperationException("PG-118 failed: PostgreSQL EXCLUDE USING gist did not reject overlapping active TaxRateRule.");
            }
            db.ChangeTracker.Clear();

            db.ClientTaxProfiles.Add(ClientTaxProfile.Create(
                clientId,
                jurId,
                "NP",
                TaxIdentifierType.VAT,
                "609876544",
                TaxExemptionStatus.Taxable,
                null,
                null,
                fromUtc.AddDays(10),
                null));

            var profGistRejected = false;
            try
            {
                await db.SaveChangesAsync();
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException pg && pg.SqlState == "23P01")
            {
                profGistRejected = true;
            }
            if (!profGistRejected)
            {
                throw new InvalidOperationException("PG-118 failed: PostgreSQL EXCLUDE USING gist did not reject overlapping active ClientTaxProfile.");
            }
            db.ChangeTracker.Clear();

            // 3. Concurrent Barrier(2) overlapping TaxRateRule creation -> exact 1 winner (201), 1 conflict (409), 0 HTTP 500s
            using (var ruleBarrier = new Barrier(2))
            {
                var raceTasks = Enumerable.Range(0, 2).Select(idx => Task.Run(async () =>
                {
                    ruleBarrier.SignalAndWait();
                    using var req = new HttpRequestMessage(HttpMethod.Post, "/api/v1/tax-rate-rules");
                    req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", staffJwt);
                    req.Content = new StringContent(JsonSerializer.Serialize(new
                    {
                        taxJurisdictionId = jurId,
                        legalEntityId = (Guid?)null,
                        ruleCode = $"RACE-{idx}-{Guid.NewGuid():N}"[..16],
                        ruleName = $"Race Rule {idx}",
                        taxType = TaxType.Excise,
                        exemptionTreatment = TaxExemptionStatus.Taxable,
                        calculationBasis = TaxCalculationBasis.NetAmount,
                        ratePercentage = 7.5m,
                        applicableActivityCategory = "RACE_CAT",
                        effectiveFromUtc = fromUtc,
                        effectiveToUtc = (DateTime?)null,
                        statutoryReference = "Concurrency Check",
                    }), Encoding.UTF8, "application/json");
                    using var res = await http.SendAsync(req);
                    return res.StatusCode;
                })).ToArray();
                var raceStatuses = await Task.WhenAll(raceTasks);
                if (raceStatuses.Count(s => s == HttpStatusCode.Created) != 1 ||
                    raceStatuses.Count(s => s == HttpStatusCode.Conflict) != 1)
                {
                    throw new InvalidOperationException($"PG-118 concurrent rule race expected [201,409]; got [{string.Join(",", raceStatuses.Select(s => (int)s))}]");
                }
            }

            // 4. Verify ConfigurationScopeEpoch & ConfigurationInvalidationEvent emitted on live PG16
            var epochs = await db.ConfigurationScopeEpochs.AsNoTracking().ToListAsync();
            if (!epochs.Any(e => e.ScopeType == ConfigurationScopeType.Country && e.ScopeKey == "NP") ||
                !epochs.Any(e => e.ScopeType == ConfigurationScopeType.LegalEntity && e.ScopeKey == leNpId.ToString("D").ToUpperInvariant()) ||
                !epochs.Any(e => e.ScopeType == ConfigurationScopeType.Client && e.ScopeKey == clientId.ToString("D").ToUpperInvariant()) ||
                !epochs.Any(e => e.ScopeType == ConfigurationScopeType.Global && e.ScopeKey == "GLOBAL"))
            {
                throw new InvalidOperationException("PG-118 failed: expected ConfigurationScopeEpochs for Country, LegalEntity, Client, and Global were not persisted.");
            }

            var outboxTypes = await db.ConfigurationInvalidationEvents.AsNoTracking()
                .Select(e => e.EntityType)
                .Distinct()
                .ToListAsync();
            if (!outboxTypes.Contains(nameof(TaxJurisdiction)) ||
                !outboxTypes.Contains(nameof(TaxRateRule)) ||
                !outboxTypes.Contains(nameof(ClientTaxProfile)))
            {
                throw new InvalidOperationException("PG-118 failed: ConfigurationInvalidationEvents missing for TaxJurisdiction/TaxRateRule/ClientTaxProfile.");
            }
        }

        Console.WriteLine("  [PASS] PG-118: MDM-3.1 TaxJurisdiction, TaxRateRule, ClientTaxProfile PG16 migration, EXCLUDE USING gist non-overlap (23P01), and config consistency passed.");
    }

    private static string IssueJwt(Guid userId, UserType userType, Guid? tenantId, string[] permissions)
    {
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, userId.ToString()),
            new(ClaimTypes.NameIdentifier, userId.ToString()),
            new("user_type", userType.ToString()),
        };
        if (tenantId.HasValue) claims.Add(new Claim("tenant_id", tenantId.Value.ToString()));
        foreach (var p in permissions) claims.Add(new Claim("permission", p));

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtSecret));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
        var token = new JwtSecurityToken(JwtIssuer, JwtAudience, claims, expires: DateTime.UtcNow.AddHours(1), signingCredentials: creds);
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private static async Task<JsonElement> SendJsonAsync(HttpClient http, HttpMethod method, string url, string jwt, object body)
    {
        using var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
        req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var res = await http.SendAsync(req);
        var raw = await res.Content.ReadAsStringAsync();
        if (!res.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"PG-118 HTTP {(int)res.StatusCode} from {method} {url}: {raw}");
        }
        return JsonDocument.Parse(raw).RootElement.Clone();
    }

    private static async Task CreateDbAsync(string adminConn, string dbName)
    {
        var b = new NpgsqlConnectionStringBuilder(adminConn) { Database = "postgres" };
        await using var conn = new NpgsqlConnection(b.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand($"CREATE DATABASE \"{dbName}\";", conn);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task DropDbAsync(string adminConn, string dbName)
    {
        var b = new NpgsqlConnectionStringBuilder(adminConn) { Database = "postgres" };
        await using var conn = new NpgsqlConnection(b.ConnectionString);
        await conn.OpenAsync();
        await using var term = new NpgsqlCommand($"SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '{dbName}' AND pid <> pg_backend_pid();", conn);
        await term.ExecuteNonQueryAsync();
        await using var cmd = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{dbName}\";", conn);
        await cmd.ExecuteNonQueryAsync();
    }
}
