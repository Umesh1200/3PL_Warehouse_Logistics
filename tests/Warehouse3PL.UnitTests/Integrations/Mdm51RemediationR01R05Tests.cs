using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Warehouse3PL.Application;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Integrations;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure;
using Warehouse3PL.Infrastructure.Configuration;
using Warehouse3PL.Infrastructure.Persistence;
using Warehouse3PL.Infrastructure.Services.Integrations;
using Warehouse3PL.UnitTests.Common;
using Warehouse3PL.WebApi.Controllers;

namespace Warehouse3PL.UnitTests.Integrations;

/// <summary>
/// MDM-5.1 Consolidated Acceptance Remediation (R01–R05) regression suite.
/// Covers production HashiCorp Vault KV v2 HTTP contract, unconditional startup validation,
/// R02 authorization/metrics/batch isolation &amp; scope lock, R03 staged credential durability/rollback/restart/immutability/redaction,
/// R04 production gating across all categories &amp; lease fencing &amp; abandoned-lease retry budget,
/// and R05 enqueue idempotency conflicts &amp; durable historical replay key ledger.
/// </summary>
public sealed class Mdm51RemediationR01R05Tests
{
    private sealed class FakeHostEnv(string envName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = envName;
        public string ApplicationName { get; set; } = "Warehouse3PL.UnitTests";
        public string ContentRootPath { get; set; } = ".";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class InMemoryHashiCorpVaultKvV2Handler : HttpMessageHandler
    {
        private readonly Dictionary<string, Dictionary<int, (string Value, bool Destroyed)>> _secrets = new(StringComparer.Ordinal);
        public int AuthLoginCalls { get; private set; }
        public int StoreCalls { get; private set; }
        public int ReadCalls { get; private set; }
        public int DestroyCalls { get; private set; }
        public bool Sealed { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var query = request.RequestUri.Query;

            if (path.Equals("/v1/sys/health", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(Sealed ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK);
            }

            if (path.Equals("/v1/auth/kubernetes/login", StringComparison.Ordinal) ||
                path.Equals("/v1/auth/approle/login", StringComparison.Ordinal))
            {
                AuthLoginCalls++;
                var body = await request.Content!.ReadAsStringAsync(cancellationToken);
                using var doc = JsonDocument.Parse(body);
                return JsonResponse(HttpStatusCode.OK, new
                {
                    auth = new { client_token = "hvs.contract-test-token", lease_duration = 3600 }
                });
            }

            if (!request.Headers.TryGetValues("X-Vault-Token", out var tokens) ||
                !tokens.Contains("hvs.contract-test-token"))
            {
                return new HttpResponseMessage(HttpStatusCode.Forbidden);
            }

            if (request.Method == HttpMethod.Post && path.StartsWith("/v1/secret/data/", StringComparison.Ordinal))
            {
                StoreCalls++;
                var logicalPath = path["/v1/secret/data/".Length..];
                var body = await request.Content!.ReadAsStringAsync(cancellationToken);
                using var doc = JsonDocument.Parse(body);
                var val = doc.RootElement.GetProperty("data").GetProperty("value").GetString()!;

                if (!_secrets.TryGetValue(logicalPath, out var versions))
                {
                    versions = new Dictionary<int, (string, bool)>();
                    _secrets[logicalPath] = versions;
                }
                var nextVersion = versions.Count == 0 ? 1 : versions.Keys.Max() + 1;
                versions[nextVersion] = (val, false);

                return JsonResponse(HttpStatusCode.OK, new { data = new { version = nextVersion } });
            }

            if (request.Method == HttpMethod.Get && path.StartsWith("/v1/secret/data/", StringComparison.Ordinal))
            {
                ReadCalls++;
                var logicalPath = path["/v1/secret/data/".Length..];
                if (!_secrets.TryGetValue(logicalPath, out var versions))
                    return new HttpResponseMessage(HttpStatusCode.NotFound);

                var ver = 1;
                if (query.Contains("version=", StringComparison.Ordinal))
                {
                    var qPart = query.Split("version=")[1].Split('&')[0];
                    int.TryParse(qPart, out ver);
                }

                if (!versions.TryGetValue(ver, out var entry))
                    return new HttpResponseMessage(HttpStatusCode.NotFound);

                return JsonResponse(HttpStatusCode.OK, new
                {
                    data = new
                    {
                        data = entry.Destroyed ? null : new { value = entry.Value },
                        metadata = new { version = ver, destroyed = entry.Destroyed, deletion_time = "" }
                    }
                });
            }

            if (request.Method == HttpMethod.Post && path.StartsWith("/v1/secret/destroy/", StringComparison.Ordinal))
            {
                DestroyCalls++;
                var logicalPath = path["/v1/secret/destroy/".Length..];
                var body = await request.Content!.ReadAsStringAsync(cancellationToken);
                using var doc = JsonDocument.Parse(body);
                if (_secrets.TryGetValue(logicalPath, out var versions))
                {
                    foreach (var vElem in doc.RootElement.GetProperty("versions").EnumerateArray())
                    {
                        var v = vElem.GetInt32();
                        if (versions.TryGetValue(v, out var existing))
                        {
                            versions[v] = (existing.Value, true);
                        }
                    }
                }
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        private static HttpResponseMessage JsonResponse(HttpStatusCode code, object payload) =>
            new(code) { Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json") };
    }

    private sealed class FaultInjectingVaultBackend(ISecretVaultBackend inner) : ISecretVaultBackend
    {
        public bool FailNextStore { get; set; }
        public List<string> RevokedReferences { get; } = [];
        public List<string> StoredReferences { get; } = [];

        public CredentialVaultProvider Provider => inner.Provider;
        public bool IsProductionCompliant => inner.IsProductionCompliant;

        public async Task<string> StoreSecretAsync(string logicalKey, string plaintextSecret, CancellationToken cancellationToken = default)
        {
            if (FailNextStore)
            {
                FailNextStore = false;
                throw new DomainException("Simulated vault write outage.", "VAULT_WRITE_FAILED");
            }
            var r = await inner.StoreSecretAsync(logicalKey, plaintextSecret, cancellationToken);
            StoredReferences.Add(r);
            return r;
        }

        public Task<string?> RetrieveSecretAsync(string opaqueSecretReference, CancellationToken cancellationToken = default)
            => inner.RetrieveSecretAsync(opaqueSecretReference, cancellationToken);

        public async Task RevokeSecretAsync(string opaqueSecretReference, CancellationToken cancellationToken = default)
        {
            RevokedReferences.Add(opaqueSecretReference);
            await inner.RevokeSecretAsync(opaqueSecretReference, cancellationToken);
        }

        public Task<(bool IsAvailable, string StatusMessage)> CheckHealthAsync(CancellationToken cancellationToken = default)
            => inner.CheckHealthAsync(cancellationToken);
    }

    // =========================================================================
    // R01: Functional Production HashiCorp Vault KV v2 Contract & Startup Guard
    // =========================================================================

    [Fact]
    public async Task R01_HashiCorpVaultBackend_PerformsRealKvV2AuthStoreVersionedReadDestroyAndHealth()
    {
        var handler = new InMemoryHashiCorpVaultKvV2Handler();
        var httpClient = new HttpClient(handler);
        var opts = Options.Create(new CredentialVaultOptions
        {
            Provider = CredentialVaultProvider.HashiCorpVault,
            ExternalVaultEndpoint = "https://vault.prod.internal:8200",
            KmsKeyIdentifier = "kms-vault-prod-key-01",
            VaultMountPath = "secret",
            VaultAuthMode = HashiCorpVaultAuthMode.KubernetesServiceAccount,
            KubernetesRole = "nexus3pl-api-role",
            KubernetesTokenPath = "/var/run/secrets/k8s/token"
        });

        var backend = new HashiCorpVaultCredentialVaultBackend(
            opts,
            httpClient,
            fileReader: (_, _) => Task.FromResult("eyJhbGciOiJSUzI1NiJ9.k8s-sa-jwt.sig"));

        Assert.True(backend.IsProductionCompliant);
        Assert.Equal(CredentialVaultProvider.HashiCorpVault, backend.Provider);

        var (healthy, _) = await backend.CheckHealthAsync();
        Assert.True(healthy);

        var refV1 = await backend.StoreSecretAsync("ERP-PROD/API_KEY", "prod-secret-v1-aaaa");
        var refV2 = await backend.StoreSecretAsync("ERP-PROD/API_KEY", "prod-secret-v2-bbbb");
        Assert.EndsWith("#v1", refV1);
        Assert.EndsWith("#v2", refV2);
        Assert.Equal(1, handler.AuthLoginCalls); // cached client token reused

        Assert.Equal("prod-secret-v1-aaaa", await backend.RetrieveSecretAsync(refV1));
        Assert.Equal("prod-secret-v2-bbbb", await backend.RetrieveSecretAsync(refV2));

        // Permanent KV v2 destroy of v1 leaves v2 intact
        await backend.RevokeSecretAsync(refV1);
        Assert.Null(await backend.RetrieveSecretAsync(refV1));
        Assert.Equal("prod-secret-v2-bbbb", await backend.RetrieveSecretAsync(refV2));
        Assert.Equal(1, handler.DestroyCalls);

        handler.Sealed = true;
        var (sealedHealthy, _) = await backend.CheckHealthAsync();
        Assert.False(sealedHealthy);
    }

    [Fact]
    public async Task R01_UnconditionalStartupValidation_RejectsMissingOrUnsupportedVaultConfigOutsideDevelopment()
    {
        // Undefined enum rejected
        var undefinedEnum = new CredentialVaultOptions { Provider = (CredentialVaultProvider)999 };
        Assert.False(undefinedEnum.ValidateForEnvironment(isDevelopment: true).IsValid);
        Assert.False(undefinedEnum.ValidateForEnvironment(isDevelopment: false).IsValid);

        // Unimplemented AWS/Azure rejected truthfully
        var awsOpts = new CredentialVaultOptions
        {
            Provider = CredentialVaultProvider.AwsSecretsManager,
            ExternalVaultEndpoint = "https://secretsmanager.us-east-1.amazonaws.com",
            KmsKeyIdentifier = "arn:aws:kms:us-east-1:123456789012:key/test"
        };
        Assert.False(awsOpts.ValidateForEnvironment(isDevelopment: false).IsValid);

        // Missing CredentialVault section in Production host MUST fail closed at StartAsync()!
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = "Host=localhost;Database=unused;Username=postgres;Password=postgres",
            ["Redis:EnableRedis"] = "false",
            ["ObjectStorage:SigningSecretKey"] = "ProductionGradeTestSigningSecretKeyForR01Verification2026!"
            // Intentionally omitting CredentialVault:* section
        });
        builder.Services.AddApplicationServices();
        builder.Services.AddInfrastructureServices(builder.Configuration);

        using var host = builder.Build();
        await Assert.ThrowsAsync<OptionsValidationException>(() => host.StartAsync());
    }

    // =========================================================================
    // R02: Authorization, Cross-Facility Batch Rejection, Metrics Isolation & Scope Lock
    // =========================================================================

    [Fact]
    public async Task R02_EnforcesCrossFacilityBatchRejection_MetricsIsolation_HeaderConsistency_AndScopeLock()
    {
        var tenant = new TestTenantProvider { BypassTenantFilter = true };
        var superId = Guid.NewGuid();
        var seedUser = new TestCurrentUserContext { UserId = superId, UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] };
        await using var db = TestDbContextFactory.Create(tenant, seedUser, $"Mdm51_R02_{Guid.NewGuid():N}");

        var facA = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-R2A", Name = "Fac A", CountryCode = "US", Timezone = "America/Chicago", IsActive = true };
        var facB = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-R2B", Name = "Fac B", CountryCode = "US", Timezone = "America/Chicago", IsActive = true };
        var cliA = new Client { Id = Guid.NewGuid(), AccountCode = "CLIR2A", CompanyName = "Client A", Status = ClientStatus.Active };
        var cliB = new Client { Id = Guid.NewGuid(), AccountCode = "CLIR2B", CompanyName = "Client B", Status = ClientStatus.Active };
        db.Facilities.AddRange(facA, facB);
        db.Clients.AddRange(cliA, cliB);
        db.ClientFacilityAccesses.AddRange(
            new ClientFacilityAccess { ClientId = cliA.Id, FacilityId = facA.Id, Status = FacilityAccessStatus.Active },
            new ClientFacilityAccess { ClientId = cliB.Id, FacilityId = facB.Id, Status = FacilityAccessStatus.Active });

        var role = new Role { RoleName = "IntOps", Description = "Integration Ops" };
        role.RolePermissions.Add(new RolePermission { Role = role, PermissionKey = Permissions.Integrations.View });
        role.RolePermissions.Add(new RolePermission { Role = role, PermissionKey = Permissions.Integrations.Manage });
        role.RolePermissions.Add(new RolePermission { Role = role, PermissionKey = Permissions.Integrations.OutboxView });
        role.RolePermissions.Add(new RolePermission { Role = role, PermissionKey = Permissions.Integrations.OutboxReplay });
        var superRole = new Role { RoleName = SystemRoles.SuperAdmin, Description = "SuperAdmin" };
        db.Roles.AddRange(role, superRole);

        var superUser = new User { Id = superId, Email = "super@r02.local", PasswordHash = "x", FirstName = "Sup", LastName = "Adm", UserType = UserType.Staff, Status = UserStatus.Active };
        var staffA = new User { Email = "staffa@r02.local", PasswordHash = "x", FirstName = "Stf", LastName = "A", UserType = UserType.Staff, AssignedFacilityId = facA.Id, Status = UserStatus.Active };
        var clientAUser = new User { Email = "clia@r02.local", PasswordHash = "x", FirstName = "Cli", LastName = "A", UserType = UserType.Client, ClientId = cliA.Id, Status = UserStatus.Active };
        db.Users.AddRange(superUser, staffA, clientAUser);
        db.UserRoles.AddRange(
            new UserRole { User = superUser, Role = superRole },
            new UserRole { User = staffA, Role = role },
            new UserRole { User = clientAUser, Role = role });
        await db.SaveChangesAsync();

        var superHub = new IntegrationHubService(db, seedUser, new SandboxIntegrationEventDispatcher());
        var connA = await superHub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "ERP-A", "ERP A", IntegrationCategory.Erp, "SAP", IntegrationEnvironment.Sandbox, FacilityId: facA.Id, ClientId: cliA.Id));
        var connB = await superHub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "ERP-B", "ERP B", IntegrationCategory.Erp, "SAP", IntegrationEnvironment.Sandbox, FacilityId: facB.Id, ClientId: cliB.Id));
        var carrierGlobal = await superHub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "CARR-GLOB", "Global Carrier", IntegrationCategory.Carrier, "DHL", IntegrationEnvironment.Sandbox));
        await superHub.ActivateConnectionAsync(connA.Id);
        await superHub.ActivateConnectionAsync(connB.Id);
        await superHub.ActivateConnectionAsync(carrierGlobal.Id);

        await superHub.EnqueueOutboxEventAsync(new EnqueueIntegrationOutboxRequest(connA.Id, "OrderSync", "k-a", "{\"ok\":1}"));
        await superHub.EnqueueOutboxEventAsync(new EnqueueIntegrationOutboxRequest(connB.Id, "OrderSync", "k-b", "{\"ok\":2}"));
        await superHub.EnqueueOutboxEventAsync(new EnqueueIntegrationOutboxRequest(carrierGlobal.Id, "LabelSync", "k-g", "{\"ok\":3}"));

        // 1. Cross-facility manual batch sweep: non-SuperAdmin Staff A rejected when unscoped OR targeting connB, succeeds ONLY for connA!
        var staffACtx = new TestCurrentUserContext { UserId = staffA.Id, UserType = UserType.Staff, FacilityId = facA.Id };
        var staffAuth = new IntegrationHubAuthorization(db, staffACtx);
        var staffHub = new IntegrationHubService(db, staffACtx, new SandboxIntegrationEventDispatcher(), staffAuth);
        var staffController = new IntegrationOutboxController(staffHub, staffAuth);

        await Assert.ThrowsAsync<ForbiddenException>(() => staffController.ProcessBatch(batchSize: 10, connectionId: null));
        await Assert.ThrowsAsync<ForbiddenException>(() => staffController.ProcessBatch(batchSize: 10, connectionId: connB.Id));

        var scopedOk = await staffController.ProcessBatch(batchSize: 10, connectionId: connA.Id);
        var sweepVal = Assert.IsType<IntegrationOutboxSweepResult>(Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(scopedOk.Result).Value);
        Assert.Equal(1, sweepVal.SucceededCount); // ONLY connA was processed; connB and carrierGlobal remain Pending!

        // 2. Cross-tenant outbox metrics isolation: Client A sees ONLY connA (1 Succeeded, 0 Pending) — NEVER connB or carrierGlobal!
        var cliACtx = new TestCurrentUserContext { UserId = clientAUser.Id, UserType = UserType.Client, TenantId = cliA.Id };
        var cliAuth = new IntegrationHubAuthorization(db, cliACtx);
        var cliController = new IntegrationOutboxController(superHub, cliAuth);

        var metricsResult = await cliController.GetMetrics(connectionId: null, facilityId: null, clientId: null);
        var metrics = Assert.IsType<IntegrationOutboxMetricsDto>(Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(metricsResult.Result).Value);
        Assert.Equal(1, metrics.SucceededCount);
        Assert.Equal(0, metrics.PendingCount);

        // 3. Conflicting X-Tenant-Id vs X-Client-Id headers rejected
        var conflictingCtx = new TestCurrentUserContext
        {
            UserId = staffA.Id, UserType = UserType.Staff, FacilityId = facA.Id,
            RequestedTenantId = cliA.Id, RequestedClientId = cliB.Id
        };
        var conflictingAuth = new IntegrationHubAuthorization(db, conflictingCtx);
        await Assert.ThrowsAsync<ForbiddenException>(() => conflictingAuth.VerifyCallerAsync([Permissions.Integrations.View]));

        // 4. Connection scope reassignment blocked once outbox events exist (CONNECTION_SCOPE_LOCKED_BY_HISTORY)
        var lockEx = await Assert.ThrowsAsync<DomainException>(() =>
            superHub.UpdateConnectionAsync(connA.Id, new UpdateIntegrationConnectionRequest(
                "ERP A", "SAP", IntegrationAuthType.ApiKey, FacilityId: facB.Id, ClientId: cliB.Id)));
        Assert.Equal("CONNECTION_SCOPE_LOCKED_BY_HISTORY", lockEx.Code);
    }

    // =========================================================================
    // R03: Credential Lifecycle Durability, Rollback Compensation, Restart, Immutability & Redaction
    // =========================================================================

    [Fact]
    public async Task R03_FailedReplacementPreservesPrimary_RestartPersistsLocalDev_AuditImmutable_AndRedactionBlocksSecrets()
    {
        var tenant = new TestTenantProvider { BypassTenantFilter = true };
        var user = new TestCurrentUserContext { UserId = Guid.NewGuid(), UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] };
        await using var db = TestDbContextFactory.Create(tenant, user, $"Mdm51_R03_{Guid.NewGuid():N}");

        var tempStoreFile = Path.Combine(Path.GetTempPath(), $"mdm51-r03-vault-{Guid.NewGuid():N}.enc.json");
        try
        {
            var opts = Options.Create(new CredentialVaultOptions
            {
                Provider = CredentialVaultProvider.LocalEncryptedDev,
                LocalDevVaultStorePath = tempStoreFile,
                UseEphemeralTestStore = false
            });
            var devEnv = new FakeHostEnv("Development");
            var durableBackend1 = new LocalEncryptedCredentialVaultBackend(opts, devEnv);
            var faultBackend = new FaultInjectingVaultBackend(durableBackend1);
            var hub = new IntegrationHubService(db, user, new SandboxIntegrationEventDispatcher());
            var vault = new CredentialVaultService(db, faultBackend, user, opts, devEnv);

            var conn = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
                "ERP-R03", "ERP R03", IntegrationCategory.Erp, "SAP", IntegrationEnvironment.Sandbox));
            await hub.ActivateConnectionAsync(conn.Id);

            // Store v1
            var v1 = await vault.StoreCredentialAsync(conn.Id, new StoreVaultedCredentialRequest("API_KEY", "live-primary-secret-1111"));

            // Failed replacement write during zero-overlap rotation MUST preserve v1 untouched!
            faultBackend.FailNextStore = true;
            await Assert.ThrowsAsync<DomainException>(() =>
                vault.RotateCredentialAsync(conn.Id, new RotateVaultedCredentialRequest("API_KEY", "new-secret-2222", OverlapWindowHours: 0)));

            Assert.Empty(faultBackend.RevokedReferences);
            Assert.True(await vault.VerifySecretAsync(conn.Id, "API_KEY", "live-primary-secret-1111", executionScope: IntegrationExecutionScope.TrustedSystemWorker()));

            // Process restart durability: new backend instance reads persisted encrypted file
            var durableBackend2 = new LocalEncryptedCredentialVaultBackend(opts, devEnv);
            Assert.Equal("live-primary-secret-1111", await durableBackend2.RetrieveSecretAsync(v1.OpaqueSecretReference));

            // Backend secret loss detected honestly by health check and audited as Failed
            await durableBackend2.RevokeSecretAsync(v1.OpaqueSecretReference);
            var health = await vault.CheckConnectionCredentialsHealthAsync(conn.Id);
            Assert.Single(health);
            Assert.False(health[0].IsBackendSecretAvailable);
            Assert.Equal("VAULT_SECRET_UNAVAILABLE", health[0].DiagnosticCode);

            // Append-only immutability: modifying or deleting SecretAccessAuditLog is rejected!
            var anyAudit = await db.SecretAccessAuditLogs.FirstAsync();
            db.SecretAccessAuditLogs.Remove(anyAudit);
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync());
            db.Entry(anyAudit).State = EntityState.Unchanged;

            // Structured non-secret config validation & safe endpoint validation
            await Assert.ThrowsAsync<ValidationException>(() =>
                hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
                    "BAD-CFG", "Bad Cfg", IntegrationCategory.Webhook, "CUSTOM", IntegrationEnvironment.Sandbox,
                    ConfigurationJson: "{\"nested\":{\"api_key\":\"leaked-val\"}}")));

            await Assert.ThrowsAsync<ValidationException>(() =>
                hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
                    "BAD-URL", "Bad URL", IntegrationCategory.Webhook, "CUSTOM", IntegrationEnvironment.Production,
                    BaseEndpointUrl: "http://169.254.169.254/latest/meta-data")));

            // Multi-layer redaction (JSON-quoted secret, Basic auth, JWT, known secret)
            var redacted = IntegrationSecretRedactor.Redact(
                "{\"client_secret\":\"topSecret999\"} Authorization: Basic dXNlcjpwYXNz eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NSJ9.signature12345 rawValXYZ",
                knownSecrets: ["rawValXYZ"]);
            Assert.DoesNotContain("topSecret999", redacted);
            Assert.DoesNotContain("dXNlcjpwYXNz", redacted);
            Assert.DoesNotContain("signature12345", redacted);
            Assert.DoesNotContain("rawValXYZ", redacted);
        }
        finally
        {
            if (File.Exists(tempStoreFile)) File.Delete(tempStoreFile);
        }
    }

    // =========================================================================
    // R04: Production Gate Across ALL Categories, Lease Fencing & Abandoned-Lease Budget
    // =========================================================================

    [Theory]
    [InlineData(IntegrationCategory.Carrier)]
    [InlineData(IntegrationCategory.StatutoryCbms)]
    [InlineData(IntegrationCategory.StatutoryVcts)]
    [InlineData(IntegrationCategory.StatutoryFx)]
    [InlineData(IntegrationCategory.Storage)]
    [InlineData(IntegrationCategory.Erp)]
    [InlineData(IntegrationCategory.Ecommerce)]
    [InlineData(IntegrationCategory.Webhook)]
    [InlineData(IntegrationCategory.Custom)]
    public async Task R04_SandboxDispatcher_RejectsProductionSuccessAcrossEveryCategory(IntegrationCategory category)
    {
        var dispatcher = new SandboxIntegrationEventDispatcher();
        var conn = IntegrationConnection.Create(
            $"PROD-{category}", $"Prod {category}", category, "PROV", IntegrationEnvironment.Production, IntegrationAuthType.ApiKey);
        conn.Activate();
        var ev = IntegrationOutboxEvent.Create(conn.Id, null, null, "TestEvent", $"idemp-{category}", "{\"ok\":true}");

        var res = await dispatcher.DispatchAsync(conn, ev);
        Assert.False(res.IsSuccess);
        Assert.False(res.IsTransientFailure);
        Assert.Equal("MDM_5_2_CONNECTOR_GATED", res.ErrorCode);
        Assert.True(res.IsSimulated);
    }

    [Fact]
    public async Task R04_AbandonedLeaseExhaustsRetryBudgetAndDeadLettersInsteadOfInfiniteLoop()
    {
        var tenant = new TestTenantProvider { BypassTenantFilter = true };
        var user = new TestCurrentUserContext { UserId = Guid.NewGuid(), UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] };
        await using var db = TestDbContextFactory.Create(tenant, user, $"Mdm51_R04_{Guid.NewGuid():N}");

        var hub = new IntegrationHubService(db, user, new SandboxIntegrationEventDispatcher());
        var conn = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "ERP-R04", "ERP R04", IntegrationCategory.Erp, "SAP", IntegrationEnvironment.Sandbox));
        await hub.ActivateConnectionAsync(conn.Id);

        var evDto = await hub.EnqueueOutboxEventAsync(new EnqueueIntegrationOutboxRequest(
            conn.Id, "OrderSync", "abandoned-1", "{\"ok\":true}", MaxAttempts: 1));

        // Simulate worker crashing on attempt 1 (AttemptCount == MaxAttempts == 1, expired lease)
        var tracked = await db.IntegrationOutboxEvents.FirstAsync(e => e.Id == evDto.Id);
        tracked.Claim("crashed-worker", DateTime.UtcNow.AddMinutes(-10), TimeSpan.FromMinutes(1), Guid.NewGuid());
        await db.SaveChangesAsync();

        var sweep = await hub.ProcessPendingBatchAsync("recovery-worker", executionScope: IntegrationExecutionScope.TrustedSystemWorker());
        Assert.Equal(1, sweep.DeadLetteredCount);
        Assert.Equal(0, sweep.SucceededCount);

        var after = await hub.GetOutboxEventByIdAsync(evDto.Id);
        Assert.Equal(IntegrationOutboxStatus.DeadLettered, after!.Status);
        Assert.Equal("LEASE_ABANDONED_MAX_ATTEMPTS_EXCEEDED", after.LastErrorCode);
        Assert.Equal(1, after.AttemptCount); // NEVER exceeded MaxAttempts!
    }

    // =========================================================================
    // R05: Enqueue Idempotency Conflict & Durable Historical Replay Key Ledger
    // =========================================================================

    [Fact]
    public async Task R05_EnqueueIdempotencyConflict_AndHistoricalReplayKeyReuseRejected()
    {
        var tenant = new TestTenantProvider { BypassTenantFilter = true };
        var user = new TestCurrentUserContext { UserId = Guid.NewGuid(), UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] };
        await using var db = TestDbContextFactory.Create(tenant, user, $"Mdm51_R05_{Guid.NewGuid():N}");

        var hub = new IntegrationHubService(db, user, new SandboxIntegrationEventDispatcher());
        var conn = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "ERP-R05", "ERP R05", IntegrationCategory.Erp, "SAP", IntegrationEnvironment.Sandbox));
        await hub.ActivateConnectionAsync(conn.Id);

        // Identical retry returns same event
        var ev1 = await hub.EnqueueOutboxEventAsync(new EnqueueIntegrationOutboxRequest(
            conn.Id, "OrderSync", "same-key-1", "{\"simulateOutcome\":\"permanent_failure\"}", PayloadVersion: 1, MaxAttempts: 1));
        var ev1Dup = await hub.EnqueueOutboxEventAsync(new EnqueueIntegrationOutboxRequest(
            conn.Id, "OrderSync", "same-key-1", "{\"simulateOutcome\":\"permanent_failure\"}", PayloadVersion: 1, MaxAttempts: 1));
        Assert.Equal(ev1.Id, ev1Dup.Id);

        // Conflicting payload with same idempotency key -> IDEMPOTENCY_KEY_CONFLICT
        var conflictEx = await Assert.ThrowsAsync<DomainException>(() =>
            hub.EnqueueOutboxEventAsync(new EnqueueIntegrationOutboxRequest(
                conn.Id, "OrderSync", "same-key-1", "{\"amount\":999}", PayloadVersion: 1, MaxAttempts: 1)));
        Assert.Equal("IDEMPOTENCY_KEY_CONFLICT", conflictEx.Code);

        // Cycle 1: fails -> DLQ -> replayed with "hist-key-1" -> fails again -> DLQ
        var workerScope = IntegrationExecutionScope.TrustedSystemWorker();
        await hub.ProcessPendingBatchAsync("w1", executionScope: workerScope);
        await hub.ReplayOutboxEventAsync(ev1.Id, new ReplayOutboxEventRequest("hist-key-1", 1, "First replay"));
        // Idempotent duplicate of current pending replay succeeds
        var samePending = await hub.ReplayOutboxEventAsync(ev1.Id, new ReplayOutboxEventRequest("hist-key-1", 1, "First replay"));
        Assert.Equal(1, samePending.ReplayCount);

        await hub.ProcessPendingBatchAsync("w1", executionScope: workerScope); // DeadLettered again

        // Cycle 2: reusing historical key "hist-key-1" MUST be rejected!
        var replayEx = await Assert.ThrowsAsync<DomainException>(() =>
            hub.ReplayOutboxEventAsync(ev1.Id, new ReplayOutboxEventRequest("hist-key-1", 1, "Reusing old key")));
        Assert.Equal("HISTORICAL_REPLAY_KEY_REUSED", replayEx.Code);

        // New key "hist-key-2" succeeds!
        var replayed2 = await hub.ReplayOutboxEventAsync(ev1.Id, new ReplayOutboxEventRequest("hist-key-2", 1, "Fresh key"));
        Assert.Equal(2, replayed2.ReplayCount);
    }
}
