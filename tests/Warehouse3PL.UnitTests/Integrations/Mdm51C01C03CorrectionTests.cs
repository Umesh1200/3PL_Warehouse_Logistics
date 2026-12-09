using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Integrations;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure.Configuration;
using Warehouse3PL.Infrastructure.Persistence;
using Warehouse3PL.Infrastructure.Services.Integrations;
using Warehouse3PL.UnitTests.Common;

namespace Warehouse3PL.UnitTests.Integrations;

/// <summary>
/// MDM-5.1 Final Acceptance Corrections (C01–C03) regression suite.
/// Covers C01 ambiguous commit reconciliation &amp; durable cleanup obligations &amp; immutable vault paths,
/// C02 mandatory explicit execution scope &amp; null/non-null mismatches &amp; revoked Staff access,
/// and C03 deterministic stale-worker lease fencing with batch continuation.
/// </summary>
public sealed class Mdm51C01C03CorrectionTests
{
    private sealed class FakeHostEnv(string envName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = envName;
        public string ApplicationName { get; set; } = "Warehouse3PL.UnitTests";
        public string ContentRootPath { get; set; } = ".";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class FaultableVaultBackend(ISecretVaultBackend inner) : ISecretVaultBackend
    {
        public bool FailNextRevoke { get; set; }
        public bool LoseNextStoreAck { get; set; }
        public List<string> StoredKeys { get; } = [];
        public List<string> StoredRefs { get; } = [];
        public List<string> RevokedRefs { get; } = [];

        public CredentialVaultProvider Provider => inner.Provider;
        public bool IsProductionCompliant => inner.IsProductionCompliant;
        public string? PredictOpaqueReference(string logicalKey) => inner.PredictOpaqueReference(logicalKey);

        public async Task<string> StoreSecretAsync(string logicalKey, string plaintextSecret, CancellationToken cancellationToken = default)
        {
            StoredKeys.Add(logicalKey);
            var r = await inner.StoreSecretAsync(logicalKey, plaintextSecret, cancellationToken);
            StoredRefs.Add(r);
            if (LoseNextStoreAck)
            {
                LoseNextStoreAck = false;
                throw new HttpRequestException("Simulated lost HTTP acknowledgement after vault write succeeded.");
            }
            return r;
        }

        public Task<string?> RetrieveSecretAsync(string opaqueSecretReference, CancellationToken cancellationToken = default)
            => inner.RetrieveSecretAsync(opaqueSecretReference, cancellationToken);

        public async Task RevokeSecretAsync(string opaqueSecretReference, CancellationToken cancellationToken = default)
        {
            if (FailNextRevoke)
            {
                FailNextRevoke = false;
                throw new DomainException("Simulated transient vault revoke outage.", "VAULT_REVOKE_FAILED");
            }
            RevokedRefs.Add(opaqueSecretReference);
            await inner.RevokeSecretAsync(opaqueSecretReference, cancellationToken);
        }

        public Task<(bool IsAvailable, string StatusMessage)> CheckHealthAsync(CancellationToken cancellationToken = default)
            => inner.CheckHealthAsync(cancellationToken);
    }

    public class AmbiguousCommitDbProxy : DispatchProxy
    {
        public ApplicationDbContext Inner { get; set; } = null!;
        public bool ThrowAfterCommit { get; set; }
        public bool ThrowBeforeCommit { get; set; }

        public static (IApplicationDbContext Proxy, AmbiguousCommitDbProxy Controller) Create(ApplicationDbContext inner)
        {
            var proxy = Create<IApplicationDbContext, AmbiguousCommitDbProxy>();
            var ctrl = (AmbiguousCommitDbProxy)(object)proxy;
            ctrl.Inner = inner;
            return (proxy, ctrl);
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod == null) return null;

            if (targetMethod.Name == nameof(IApplicationDbContext.ExecuteWithIntegrationConnectionLockAsync) &&
                targetMethod.IsGenericMethod)
            {
                var tResult = targetMethod.GetGenericArguments()[0];
                var helper = typeof(AmbiguousCommitDbProxy)
                    .GetMethod(nameof(InterceptLockAsync), BindingFlags.Instance | BindingFlags.NonPublic)!
                    .MakeGenericMethod(tResult);
                return helper.Invoke(this, args);
            }

            return targetMethod.Invoke(Inner, args);
        }

        private async Task<TResult> InterceptLockAsync<TResult>(
            Guid connectionId,
            Func<Task<TResult>> action,
            CancellationToken cancellationToken)
        {
            if (ThrowBeforeCommit)
            {
                ThrowBeforeCommit = false;
                await action();
                foreach (var entry in Inner.ChangeTracker.Entries<VaultedCredential>().ToList())
                {
                    if (entry.Entity.SecretVersion > 1)
                    {
                        Inner.VaultedCredentials.Remove(entry.Entity);
                    }
                }
                await Inner.SaveChangesAsync(cancellationToken);
                throw new InvalidOperationException("Simulated pre-commit DB rollback.");
            }

            var result = await Inner.ExecuteWithIntegrationConnectionLockAsync(connectionId, action, cancellationToken);
            if (ThrowAfterCommit)
            {
                ThrowAfterCommit = false;
                throw new TimeoutException("Simulated lost commit acknowledgement after PostgreSQL COMMIT succeeded.");
            }
            return result;
        }
    }

    // =========================================================================
    // C01: Ambiguous Commit Reconciliation, Durable Cleanup & Immutable Paths
    // =========================================================================

    [Fact]
    public async Task C01_AmbiguousCommitLostAck_PreservesCommittedActiveSecret_AndUsesImmutablePath()
    {
        var tenant = new TestTenantProvider { BypassTenantFilter = true };
        var user = new TestCurrentUserContext { UserId = Guid.NewGuid(), UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] };
        await using var innerDb = TestDbContextFactory.Create(tenant, user, $"Mdm51_C01_Amb_{Guid.NewGuid():N}");
        var (wrappedDb, proxyCtrl) = AmbiguousCommitDbProxy.Create(innerDb);

        var opts = Options.Create(new CredentialVaultOptions { Provider = CredentialVaultProvider.LocalEncryptedDev, UseEphemeralTestStore = true });
        var devEnv = new FakeHostEnv("Development");
        var faultBackend = new FaultableVaultBackend(new LocalEncryptedCredentialVaultBackend(opts, devEnv));
        var hub = new IntegrationHubService(innerDb, user, new SandboxIntegrationEventDispatcher());
        var vault = new CredentialVaultService(wrappedDb, faultBackend, user, opts, devEnv);

        var conn = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "REUSABLE-CODE", "Conn C01", IntegrationCategory.Erp, "SAP", IntegrationEnvironment.Sandbox));
        await hub.ActivateConnectionAsync(conn.Id);

        // Simulate DB committing successfully, then losing acknowledgement (TimeoutException)
        proxyCtrl.ThrowAfterCommit = true;
        await Assert.ThrowsAsync<TimeoutException>(() =>
            vault.StoreCredentialAsync(conn.Id, new StoreVaultedCredentialRequest("API_KEY", "committed-secret-9999")));

        // C01 #2 & #3: Reconciler MUST detect the committed active credential and MUST NOT revoke it!
        Assert.Empty(faultBackend.RevokedRefs);
        Assert.Single(faultBackend.StoredKeys);
        // C01 #8: Collision-resistant vault path contains immutable connection GUID
        Assert.Contains($"conn/{conn.Id:N}/API_KEY/v1/", faultBackend.StoredKeys[0]);
        Assert.True(await vault.VerifySecretAsync(conn.Id, "API_KEY", "committed-secret-9999", executionScope: IntegrationExecutionScope.TrustedSystemWorker()));
    }

    [Fact]
    public async Task C01_RollbackCreatesDurableCleanupObligation_AndRecoversAfterBackendFailureAndRestart()
    {
        var tenant = new TestTenantProvider { BypassTenantFilter = true };
        var user = new TestCurrentUserContext { UserId = Guid.NewGuid(), UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] };
        await using var innerDb = TestDbContextFactory.Create(tenant, user, $"Mdm51_C01_Clean_{Guid.NewGuid():N}");
        var (wrappedDb, proxyCtrl) = AmbiguousCommitDbProxy.Create(innerDb);

        var opts = Options.Create(new CredentialVaultOptions { Provider = CredentialVaultProvider.LocalEncryptedDev, UseEphemeralTestStore = true });
        var devEnv = new FakeHostEnv("Development");
        var localBackend = new LocalEncryptedCredentialVaultBackend(opts, devEnv);
        var faultBackend = new FaultableVaultBackend(localBackend);
        var hub = new IntegrationHubService(innerDb, user, new SandboxIntegrationEventDispatcher());
        var vault1 = new CredentialVaultService(wrappedDb, faultBackend, user, opts, devEnv);

        var conn = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "ERP-C01-CLN", "Conn C01 Clean", IntegrationCategory.Erp, "SAP", IntegrationEnvironment.Sandbox));
        await hub.ActivateConnectionAsync(conn.Id);

        // Store live v1
        var v1 = await vault1.StoreCredentialAsync(conn.Id, new StoreVaultedCredentialRequest("API_KEY", "primary-live-1111"));

        // Rotate v2 fails pre-commit AND cleanup revoke temporarily fails -> obligation persists as FailedRetryable!
        proxyCtrl.ThrowBeforeCommit = true;
        faultBackend.FailNextRevoke = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            vault1.RotateCredentialAsync(conn.Id, new RotateVaultedCredentialRequest("API_KEY", "staged-orphan-2222", OverlapWindowHours: 24)));

        var ob = await innerDb.VaultSecretCleanupObligations.AsNoTracking()
            .SingleAsync(o => o.Status == VaultCleanupStatus.FailedRetryable);
        Assert.Equal(1, ob.AttemptCount);

        // Simulate restart (new CredentialVaultService instance) + backoff elapsed -> cleanup recovers idempotently!
        var trackedOb = await innerDb.VaultSecretCleanupObligations.FirstAsync(o => o.Id == ob.Id);
        innerDb.Entry(trackedOb).Property(x => x.NextAttemptAtUtc).CurrentValue = DateTime.UtcNow.AddMinutes(-1);
        await innerDb.SaveChangesAsync();

        var vaultAfterRestart = new CredentialVaultService(innerDb, faultBackend, user, opts, devEnv);
        var sweep = await vaultAfterRestart.ProcessPendingCleanupObligationsAsync();
        Assert.Equal(1, sweep.CompletedCount);

        var obDone = await innerDb.VaultSecretCleanupObligations.AsNoTracking().SingleAsync(o => o.Id == ob.Id);
        Assert.Equal(VaultCleanupStatus.Completed, obDone.Status);
        // Orphaned staged secret is destroyed while v1 remains intact!
        Assert.Null(await localBackend.RetrieveSecretAsync(obDone.OpaqueSecretReference));
        Assert.NotNull(await localBackend.RetrieveSecretAsync(v1.OpaqueSecretReference));

        // C01 #3: An obligation targeting a still-active committed reference MUST be skipped, never destroyed!
        innerDb.VaultSecretCleanupObligations.Add(VaultSecretCleanupObligation.Create(
            Guid.NewGuid(), conn.Id, v1.Id, v1.OpaqueSecretReference, "Erroneous cleanup attempt", DateTime.UtcNow.AddMinutes(-1)));
        await innerDb.SaveChangesAsync();

        var skipSweep = await vaultAfterRestart.ProcessPendingCleanupObligationsAsync();
        Assert.Equal(1, skipSweep.SkippedCommittedCount);
        Assert.NotNull(await localBackend.RetrieveSecretAsync(v1.OpaqueSecretReference));
    }

    [Fact]
    public async Task C01R01_LostVaultHttpAck_PreservesInFlightGraceWindow_ThenCleansUpOrphanedSecretSafely()
    {
        var tenant = new TestTenantProvider { BypassTenantFilter = true };
        var user = new TestCurrentUserContext { UserId = Guid.NewGuid(), UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] };
        await using var db = TestDbContextFactory.Create(tenant, user, $"Mdm51_C01R01_{Guid.NewGuid():N}");

        var opts = Options.Create(new CredentialVaultOptions
        {
            Provider = CredentialVaultProvider.LocalEncryptedDev,
            UseEphemeralTestStore = true,
            StagingReconciliationGraceSeconds = 60
        });
        var devEnv = new FakeHostEnv("Development");
        var localBackend = new LocalEncryptedCredentialVaultBackend(opts, devEnv);
        var faultBackend = new FaultableVaultBackend(localBackend);
        var hub = new IntegrationHubService(db, user, new SandboxIntegrationEventDispatcher());
        var vault = new CredentialVaultService(db, faultBackend, user, opts, devEnv);

        var conn = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "ERP-C01R01", "Conn C01-R01", IntegrationCategory.Erp, "SAP", IntegrationEnvironment.Sandbox));
        await hub.ActivateConnectionAsync(conn.Id);

        // Vault write succeeds internally, then HTTP acknowledgement is lost!
        faultBackend.LoseNextStoreAck = true;
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            vault.StoreCredentialAsync(conn.Id, new StoreVaultedCredentialRequest("API_KEY", "lost-ack-secret-5555")));

        var writtenRef = Assert.Single(faultBackend.StoredRefs);
        Assert.Equal("lost-ack-secret-5555", await localBackend.RetrieveSecretAsync(writtenRef));

        // While still within in-flight grace window, cleanup sweep MUST NOT prematurely destroy it
        var earlySweep = await vault.ProcessPendingCleanupObligationsAsync();
        Assert.Equal(0, earlySweep.ProcessedCount);
        Assert.Equal("lost-ack-secret-5555", await localBackend.RetrieveSecretAsync(writtenRef));

        // Once grace window elapses, reconciler sees no committed VaultedCredential and cleans up the orphaned secret!
        var stagingOb = await db.VaultSecretCleanupObligations.SingleAsync(o => o.OpaqueSecretReference == writtenRef);
        db.Entry(stagingOb).Property(x => x.NextAttemptAtUtc).CurrentValue = DateTime.UtcNow.AddMinutes(-1);
        await db.SaveChangesAsync();

        var recoverySweep = await vault.ProcessPendingCleanupObligationsAsync();
        Assert.Equal(1, recoverySweep.CompletedCount);
        Assert.Null(await localBackend.RetrieveSecretAsync(writtenRef));
    }

    // =========================================================================
    // C02: Mandatory Explicit Execution Scope & Null/Non-Null Mismatch Rejection
    // =========================================================================

    [Fact]
    public async Task C02_MissingScopeAndNullVsNonNullScopeMismatchesAndRevokedStaffRejected()
    {
        var tenant = new TestTenantProvider { BypassTenantFilter = true };
        var superId = Guid.NewGuid();
        var superCtx = new TestCurrentUserContext { UserId = superId, UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] };
        await using var db = TestDbContextFactory.Create(tenant, superCtx, $"Mdm51_C02_{Guid.NewGuid():N}");

        var facA = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-C2A", Name = "Fac C2A", CountryCode = "US", Timezone = "America/Chicago", IsActive = true };
        var cliA = new Client { Id = Guid.NewGuid(), AccountCode = "CLIC2A", CompanyName = "Client C2A", Status = ClientStatus.Active };
        var access = new ClientFacilityAccess { ClientId = cliA.Id, FacilityId = facA.Id, Status = FacilityAccessStatus.Active };
        db.Facilities.Add(facA);
        db.Clients.Add(cliA);
        db.ClientFacilityAccesses.Add(access);

        var role = new Role { RoleName = "StaffInt", Description = "Staff Int" };
        role.RolePermissions.Add(new RolePermission { Role = role, PermissionKey = Permissions.Integrations.OutboxReplay });
        var superRole = new Role { RoleName = SystemRoles.SuperAdmin, Description = "SuperAdmin" };
        db.Roles.AddRange(role, superRole);

        var superUser = new User { Id = superId, Email = "sup@c02.local", PasswordHash = "x", FirstName = "S", LastName = "A", UserType = UserType.Staff, Status = UserStatus.Active };
        var staffA = new User { Email = "stf@c02.local", PasswordHash = "x", FirstName = "Stf", LastName = "A", UserType = UserType.Staff, AssignedFacilityId = facA.Id, Status = UserStatus.Active };
        db.Users.AddRange(superUser, staffA);
        db.UserRoles.AddRange(new UserRole { User = superUser, Role = superRole }, new UserRole { User = staffA, Role = role });
        await db.SaveChangesAsync();

        var opts = Options.Create(new CredentialVaultOptions { Provider = CredentialVaultProvider.LocalEncryptedDev, UseEphemeralTestStore = true });
        var devEnv = new FakeHostEnv("Development");
        var backend = new LocalEncryptedCredentialVaultBackend(opts, devEnv);
        var hub = new IntegrationHubService(db, superCtx, new SandboxIntegrationEventDispatcher());
        var vault = new CredentialVaultService(db, backend, superCtx, opts, devEnv);

        var globalConn = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "GLOB-C02", "Global C02", IntegrationCategory.Erp, "SAP", IntegrationEnvironment.Sandbox));
        var scopedConn = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "SCOPED-C02", "Scoped C02", IntegrationCategory.Erp, "SAP", IntegrationEnvironment.Sandbox, FacilityId: facA.Id, ClientId: cliA.Id));
        await hub.ActivateConnectionAsync(globalConn.Id);
        await hub.ActivateConnectionAsync(scopedConn.Id);
        await vault.StoreCredentialAsync(globalConn.Id, new StoreVaultedCredentialRequest("API_KEY", "global-secret-1111"));
        await vault.StoreCredentialAsync(scopedConn.Id, new StoreVaultedCredentialRequest("API_KEY", "scoped-secret-2222"));

        // 1. Missing executionScope == null MUST be rejected everywhere!
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            vault.ResolveActiveSecretsForExecutionAsync(scopedConn.Id, "API_KEY", executionScope: null));
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            vault.VerifySecretAsync(scopedConn.Id, "API_KEY", "scoped-secret-2222", executionScope: null));
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            hub.ProcessPendingBatchAsync("no-scope-worker", executionScope: null));

        // 2. Null vs non-null ClientId/FacilityId mismatches rejected in BOTH directions!
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            vault.ResolveActiveSecretsForExecutionAsync(globalConn.Id, "API_KEY", expectedClientId: cliA.Id, executionScope: IntegrationExecutionScope.TrustedSystemWorker()));
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            vault.ResolveActiveSecretsForExecutionAsync(scopedConn.Id, "API_KEY",
                executionScope: IntegrationExecutionScope.ForAuthorizedConnections([scopedConn.Id], expectedClientId: null, validateClientScope: true)));
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            vault.ResolveActiveSecretsForExecutionAsync(globalConn.Id, "API_KEY", expectedFacilityId: facA.Id, validateFacilityScope: true,
                executionScope: IntegrationExecutionScope.TrustedSystemWorker()));

        // 3. Revoked Staff ClientFacilityAccess cannot authorize scoped outbox batch processing!
        access.Status = FacilityAccessStatus.Revoked;
        access.RevokedAtUtc = DateTime.UtcNow;
        await db.SaveChangesAsync();

        var staffCtx = new TestCurrentUserContext { UserId = staffA.Id, UserType = UserType.Staff, FacilityId = facA.Id };
        var staffAuth = new IntegrationHubAuthorization(db, staffCtx);
        var staffHub = new IntegrationHubService(db, staffCtx, new SandboxIntegrationEventDispatcher(), staffAuth);

        await Assert.ThrowsAsync<ForbiddenException>(() =>
            staffHub.ProcessPendingBatchAsync("revoked-staff-worker", executionScope: IntegrationExecutionScope.ForAuthorizedConnections([scopedConn.Id])));
    }

    // =========================================================================
    // C03: Deterministic Stale-Worker Fencing & Batch Continuation
    // =========================================================================

    private sealed class PausingDispatcher(Guid targetEventId, TaskCompletionSource enteredTcs, TaskCompletionSource releaseTcs) : IIntegrationEventDispatcher
    {
        public async Task<IntegrationDispatchResult> DispatchAsync(
            IntegrationConnection connection,
            IntegrationOutboxEvent outboxEvent,
            CancellationToken cancellationToken = default)
        {
            if (outboxEvent.Id == targetEventId)
            {
                enteredTcs.TrySetResult();
                await releaseTcs.Task;
            }
            return new IntegrationDispatchResult(true, false, RedactedMessage: "Simulated ok", IsSimulated: true, OutcomeMode: "Simulated");
        }
    }

    [Fact]
    public async Task C03_StaleWorkerFencing_RejectsLateCompletionPreservesWorkerBAndCompletesRestOfBatch()
    {
        var dbName = $"Mdm51_C03_{Guid.NewGuid():N}";
        var tenant = new TestTenantProvider { BypassTenantFilter = true };
        var user = new TestCurrentUserContext { UserId = Guid.NewGuid(), UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] };

        await using var dbA = TestDbContextFactory.Create(tenant, user, dbName);
        await using var dbB = TestDbContextFactory.Create(tenant, user, dbName);

        var seedHub = new IntegrationHubService(dbA, user, new SandboxIntegrationEventDispatcher());
        var conn = await seedHub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "ERP-C03", "ERP C03", IntegrationCategory.Erp, "SAP", IntegrationEnvironment.Sandbox));
        await seedHub.ActivateConnectionAsync(conn.Id);

        var ev1 = await seedHub.EnqueueOutboxEventAsync(new EnqueueIntegrationOutboxRequest(conn.Id, "OrderSync", "c03-k1", "{\"n\":1}"));
        var ev2 = await seedHub.EnqueueOutboxEventAsync(new EnqueueIntegrationOutboxRequest(conn.Id, "OrderSync", "c03-k2", "{\"n\":2}"));

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var hubA = new IntegrationHubService(dbA, user, new PausingDispatcher(ev1.Id, entered, release));
        var hubB = new IntegrationHubService(dbB, user, new SandboxIntegrationEventDispatcher());
        var trusted = IntegrationExecutionScope.TrustedSystemWorker();

        // Worker A claims both ev1 and ev2, pauses inside DispatchAsync(ev1)
        var workerATask = hubA.ProcessPendingBatchAsync("worker-A", batchSize: 2, leaseDuration: TimeSpan.FromMinutes(2), executionScope: trusted);
        await entered.Task;

        // Expire ev1's lease deterministically on dbB so Worker B recovers ev1 with a new LeaseFencingToken
        var ev1OnB = await dbB.IntegrationOutboxEvents.FirstAsync(e => e.Id == ev1.Id);
        dbB.Entry(ev1OnB).Property(x => x.LeaseExpiresAtUtc).CurrentValue = DateTime.UtcNow.AddMinutes(-5);
        await dbB.SaveChangesAsync();

        var workerBResult = await hubB.ProcessPendingBatchAsync("worker-B", batchSize: 10, executionScope: trusted);
        Assert.Equal(1, workerBResult.LeasesRecoveredCount);
        Assert.Equal(1, workerBResult.SucceededCount);

        // Release Worker A -> must reject ev1 as StaleLeaseRejected, preserve Worker B's state, AND complete ev2!
        release.SetResult();
        var workerAResult = await workerATask;
        Assert.Equal(1, workerAResult.StaleLeaseRejectedCount);
        Assert.Equal(1, workerAResult.SucceededCount);

        var finalEv1 = await hubB.GetOutboxEventByIdAsync(ev1.Id);
        var finalEv2 = await hubB.GetOutboxEventByIdAsync(ev2.Id);
        Assert.Equal(IntegrationOutboxStatus.Succeeded, finalEv1!.Status);
        Assert.Equal(IntegrationOutboxStatus.Succeeded, finalEv2!.Status);

        var ev1Audits = await hubB.GetOutboxAuditLogsAsync(ev1.Id);
        Assert.Contains(ev1Audits, a => a.Action == IntegrationOutboxAuditAction.StaleLeaseRejected && a.WorkerId == "worker-A");
        Assert.Contains(ev1Audits, a => a.Action == IntegrationOutboxAuditAction.Succeeded && a.WorkerId == "worker-B");
    }
}
