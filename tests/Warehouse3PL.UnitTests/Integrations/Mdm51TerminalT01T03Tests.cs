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
using Warehouse3PL.Infrastructure.Services.Integrations;
using Warehouse3PL.UnitTests.Common;

namespace Warehouse3PL.UnitTests.Integrations;

/// <summary>
/// MDM-5.1 Terminal Acceptance Corrections (T01–T03) regression suite.
/// Covers T01 exact-reference cleanup protection (zero-overlap rotation, successive overlap rotation,
/// predicted vs returned reference mismatch, historical SkippedCommittedReference recovery),
/// and T03 fail-closed scoped batch authorization (null auth, unauthenticated, absent user,
/// deactivated Staff, removed permission, reassigned facility, revoked ClientFacilityAccess, scope mismatch).
/// </summary>
public sealed class Mdm51TerminalT01T03Tests
{
    private sealed class FakeHostEnv(string envName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = envName;
        public string ApplicationName { get; set; } = "Warehouse3PL.UnitTests";
        public string ContentRootPath { get; set; } = ".";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class MismatchedPredictionBackend(ISecretVaultBackend inner) : ISecretVaultBackend
    {
        public CredentialVaultProvider Provider => inner.Provider;
        public bool IsProductionCompliant => inner.IsProductionCompliant;
        public string? PredictOpaqueReference(string logicalKey) => $"vault://predicted-different/{logicalKey}";

        public Task<string> StoreSecretAsync(string logicalKey, string plaintextSecret, CancellationToken cancellationToken = default)
            => inner.StoreSecretAsync(logicalKey, plaintextSecret, cancellationToken);

        public Task<string?> RetrieveSecretAsync(string opaqueSecretReference, CancellationToken cancellationToken = default)
            => inner.RetrieveSecretAsync(opaqueSecretReference, cancellationToken);

        public Task RevokeSecretAsync(string opaqueSecretReference, CancellationToken cancellationToken = default)
            => inner.RevokeSecretAsync(opaqueSecretReference, cancellationToken);

        public Task<(bool IsAvailable, string StatusMessage)> CheckHealthAsync(CancellationToken cancellationToken = default)
            => inner.CheckHealthAsync(cancellationToken);
    }

    // =========================================================================
    // T01: Exact-Reference Cleanup Protection
    // =========================================================================

    [Fact]
    public async Task T01_ZeroOverlapRotation_DestroysOldExternalSecret_PreservesReplacement_AndIsIdempotent()
    {
        var tenant = new TestTenantProvider { BypassTenantFilter = true };
        var user = new TestCurrentUserContext { UserId = Guid.NewGuid(), UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] };
        await using var db = TestDbContextFactory.Create(tenant, user, $"Mdm51_T01_Zero_{Guid.NewGuid():N}");

        var opts = Options.Create(new CredentialVaultOptions { Provider = CredentialVaultProvider.LocalEncryptedDev, UseEphemeralTestStore = true });
        var devEnv = new FakeHostEnv("Development");
        var backend = new LocalEncryptedCredentialVaultBackend(opts, devEnv);
        var hub = new IntegrationHubService(db, user, new SandboxIntegrationEventDispatcher());
        var vault = new CredentialVaultService(db, backend, user, opts, devEnv);

        var conn = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "ERP-T01-ZERO", "ERP T01 Zero", IntegrationCategory.Erp, "SAP", IntegrationEnvironment.Sandbox));
        await hub.ActivateConnectionAsync(conn.Id);

        var v1 = await vault.StoreCredentialAsync(conn.Id, new StoreVaultedCredentialRequest("API_KEY", "zero-old-secret-1111"));
        var v2 = await vault.RotateCredentialAsync(conn.Id, new RotateVaultedCredentialRequest("API_KEY", "zero-new-secret-2222", OverlapWindowHours: 0));

        // T01: Old v1 MUST be destroyed in vault backend even though v2 shares its OperationId!
        Assert.Null(await backend.RetrieveSecretAsync(v1.OpaqueSecretReference));
        Assert.Equal("zero-new-secret-2222", await backend.RetrieveSecretAsync(v2.OpaqueSecretReference));

        var v1Ob = await db.VaultSecretCleanupObligations.AsNoTracking()
            .SingleAsync(o => o.VaultedCredentialId == v1.Id);
        Assert.Equal(VaultCleanupStatus.Completed, v1Ob.Status);

        // Repeated cleanup sweeps are idempotent and preserve active v2
        var repeatSweep = await vault.ProcessPendingCleanupObligationsAsync();
        Assert.Equal(0, repeatSweep.CompletedCount);
        Assert.Equal("zero-new-secret-2222", await backend.RetrieveSecretAsync(v2.OpaqueSecretReference));
    }

    [Fact]
    public async Task T01_SuccessiveOverlapRotations_DestroysSupersededSecondary_PreservesPrimaryAndValidSecondary()
    {
        var tenant = new TestTenantProvider { BypassTenantFilter = true };
        var user = new TestCurrentUserContext { UserId = Guid.NewGuid(), UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] };
        await using var db = TestDbContextFactory.Create(tenant, user, $"Mdm51_T01_Ovlp_{Guid.NewGuid():N}");

        var opts = Options.Create(new CredentialVaultOptions { Provider = CredentialVaultProvider.LocalEncryptedDev, UseEphemeralTestStore = true });
        var devEnv = new FakeHostEnv("Development");
        var backend = new LocalEncryptedCredentialVaultBackend(opts, devEnv);
        var hub = new IntegrationHubService(db, user, new SandboxIntegrationEventDispatcher());
        var vault = new CredentialVaultService(db, backend, user, opts, devEnv);

        var conn = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "ERP-T01-OVLP", "ERP T01 Overlap", IntegrationCategory.Erp, "SAP", IntegrationEnvironment.Sandbox));
        await hub.ActivateConnectionAsync(conn.Id);

        var v1 = await vault.StoreCredentialAsync(conn.Id, new StoreVaultedCredentialRequest("API_KEY", "ovlp-secret-v1-1111"));
        var v2 = await vault.RotateCredentialAsync(conn.Id, new RotateVaultedCredentialRequest("API_KEY", "ovlp-secret-v2-2222", OverlapWindowHours: 24));
        var v3 = await vault.RotateCredentialAsync(conn.Id, new RotateVaultedCredentialRequest("API_KEY", "ovlp-secret-v3-3333", OverlapWindowHours: 24));

        // T01: Superseded secondary v1 MUST be destroyed; current primary v3 AND valid overlap secondary v2 MUST stay intact!
        Assert.Null(await backend.RetrieveSecretAsync(v1.OpaqueSecretReference));
        Assert.Equal("ovlp-secret-v2-2222", await backend.RetrieveSecretAsync(v2.OpaqueSecretReference));
        Assert.Equal("ovlp-secret-v3-3333", await backend.RetrieveSecretAsync(v3.OpaqueSecretReference));

        var trusted = IntegrationExecutionScope.TrustedSystemWorker();
        Assert.False(await vault.VerifySecretAsync(conn.Id, "API_KEY", "ovlp-secret-v1-1111", executionScope: trusted));
        Assert.True(await vault.VerifySecretAsync(conn.Id, "API_KEY", "ovlp-secret-v2-2222", executionScope: trusted));
        Assert.True(await vault.VerifySecretAsync(conn.Id, "API_KEY", "ovlp-secret-v3-3333", executionScope: trusted));
    }

    [Fact]
    public async Task T01_MismatchedPredictionRef_AndHistoricalIncorrectlySkippedRecovery_WorkSafely()
    {
        var tenant = new TestTenantProvider { BypassTenantFilter = true };
        var user = new TestCurrentUserContext { UserId = Guid.NewGuid(), UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] };
        await using var db = TestDbContextFactory.Create(tenant, user, $"Mdm51_T01_Hist_{Guid.NewGuid():N}");

        var opts = Options.Create(new CredentialVaultOptions { Provider = CredentialVaultProvider.LocalEncryptedDev, UseEphemeralTestStore = true });
        var devEnv = new FakeHostEnv("Development");
        var rawBackend = new LocalEncryptedCredentialVaultBackend(opts, devEnv);
        var mismatchBackend = new MismatchedPredictionBackend(rawBackend);
        var hub = new IntegrationHubService(db, user, new SandboxIntegrationEventDispatcher());
        var vault = new CredentialVaultService(db, mismatchBackend, user, opts, devEnv);

        var conn = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "ERP-T01-HIST", "ERP T01 Hist", IntegrationCategory.Erp, "SAP", IntegrationEnvironment.Sandbox));
        await hub.ActivateConnectionAsync(conn.Id);

        var v1 = await vault.StoreCredentialAsync(conn.Id, new StoreVaultedCredentialRequest("API_KEY", "pred-mismatch-1111"));

        // Expedite both pre-write predicted ref and actual staged ref obligations -> BOTH must be skipped safely!
        var obs = await db.VaultSecretCleanupObligations.ToListAsync();
        Assert.Equal(2, obs.Count);
        foreach (var o in obs) o.Expedite(DateTime.UtcNow.AddMinutes(-1));
        await db.SaveChangesAsync();

        var skipRes = await vault.ProcessPendingCleanupObligationsAsync();
        Assert.Equal(2, skipRes.SkippedCommittedCount);
        Assert.Equal("pred-mismatch-1111", await rawBackend.RetrieveSecretAsync(v1.OpaqueSecretReference));

        // Simulate a historical obligation for a revoked credential erroneously marked SkippedCommittedReference
        var v2 = await vault.RotateCredentialAsync(conn.Id, new RotateVaultedCredentialRequest("API_KEY", "pred-mismatch-2222", OverlapWindowHours: 0));
        var staleSecretRef = await rawBackend.StoreSecretAsync("legacy/revoked-v0", "historical-leaked-secret");
        var histOb = VaultSecretCleanupObligation.Create(
            Guid.NewGuid(), conn.Id, v1.Id, staleSecretRef, "Historical revoked predecessor", DateTime.UtcNow.AddHours(-2));
        histOb.MarkSkippedCommittedReference(DateTime.UtcNow.AddHours(-1), "Erroneously skipped under prior bug");
        db.VaultSecretCleanupObligations.Add(histOb);
        await db.SaveChangesAsync();

        // Sweep MUST safely requeue and destroy staleSecretRef while preserving active v2!
        var recoverRes = await vault.ProcessPendingCleanupObligationsAsync();
        Assert.Equal(1, recoverRes.CompletedCount);
        Assert.Null(await rawBackend.RetrieveSecretAsync(staleSecretRef));
        Assert.Equal("pred-mismatch-2222", await rawBackend.RetrieveSecretAsync(v2.OpaqueSecretReference));
    }

    [Fact]
    public async Task T01R01_HistoricalSkippedStarvation_ProtectedEntriesOrderedAheadNeverStarveStaleObligations()
    {
        var tenant = new TestTenantProvider { BypassTenantFilter = true };
        var user = new TestCurrentUserContext { UserId = Guid.NewGuid(), UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] };
        await using var db = TestDbContextFactory.Create(tenant, user, $"Mdm51_T01R01_Starve_{Guid.NewGuid():N}");

        var opts = Options.Create(new CredentialVaultOptions { Provider = CredentialVaultProvider.LocalEncryptedDev, UseEphemeralTestStore = true });
        var devEnv = new FakeHostEnv("Development");
        var backend = new LocalEncryptedCredentialVaultBackend(opts, devEnv);
        var hub = new IntegrationHubService(db, user, new SandboxIntegrationEventDispatcher());
        var vault = new CredentialVaultService(db, backend, user, opts, devEnv);

        var conn = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "ERP-T01R01", "ERP T01-R01", IntegrationCategory.Erp, "SAP", IntegrationEnvironment.Sandbox));
        await hub.ActivateConnectionAsync(conn.Id);

        // Create active Primary (v2) + valid RotatingOverlap Secondary (v1)
        var v1 = await vault.StoreCredentialAsync(conn.Id, new StoreVaultedCredentialRequest("API_KEY", "protected-overlap-1111"));
        var v2 = await vault.RotateCredentialAsync(conn.Id, new RotateVaultedCredentialRequest("API_KEY", "protected-primary-2222", OverlapWindowHours: 24));

        // Seed 4 protected historical SkippedCommittedReference obligations ordered EARLIER than 2 stale obligations
        var baseTime = DateTime.UtcNow.AddHours(-5);
        for (int i = 0; i < 2; i++)
        {
            var protPrimary = VaultSecretCleanupObligation.Create(Guid.NewGuid(), conn.Id, v2.Id, v2.OpaqueSecretReference, $"Protected primary #{i}", baseTime.AddMinutes(i));
            protPrimary.MarkSkippedCommittedReference(baseTime.AddMinutes(i + 1), "Protected active primary");
            var protSecondary = VaultSecretCleanupObligation.Create(Guid.NewGuid(), conn.Id, v1.Id, v1.OpaqueSecretReference, $"Protected overlap #{i}", baseTime.AddMinutes(i + 2));
            protSecondary.MarkSkippedCommittedReference(baseTime.AddMinutes(i + 3), "Protected valid overlap");
            db.VaultSecretCleanupObligations.AddRange(protPrimary, protSecondary);
        }

        // Seed 2 stale obligations ordered LATER (beyond batchSize = 2!)
        var staleRef1 = await backend.StoreSecretAsync($"conn/{conn.Id:N}/STALE_1/v1/{Guid.NewGuid():N}", "stale-secret-aaaa");
        var staleRef2 = await backend.StoreSecretAsync($"conn/{conn.Id:N}/STALE_2/v1/{Guid.NewGuid():N}", "stale-secret-bbbb");
        var staleOb1 = VaultSecretCleanupObligation.Create(Guid.NewGuid(), conn.Id, Guid.NewGuid(), staleRef1, "Stale #1", baseTime.AddMinutes(30));
        staleOb1.MarkSkippedCommittedReference(baseTime.AddMinutes(31), "Erroneously skipped stale #1");
        var staleOb2 = VaultSecretCleanupObligation.Create(Guid.NewGuid(), conn.Id, Guid.NewGuid(), staleRef2, "Stale #2", baseTime.AddMinutes(32));
        staleOb2.MarkSkippedCommittedReference(baseTime.AddMinutes(33), "Erroneously skipped stale #2");
        db.VaultSecretCleanupObligations.AddRange(staleOb1, staleOb2);
        await db.SaveChangesAsync();

        // Sweep with batchSize = 2 (smaller than the 4 protected entries ahead of the stale entries!)
        var sweep1 = await vault.ProcessPendingCleanupObligationsAsync(batchSize: 2);
        Assert.Equal(2, sweep1.CompletedCount);

        // Stale secrets destroyed; protected active primary and valid overlap secondary remain retrievable!
        Assert.Null(await backend.RetrieveSecretAsync(staleRef1));
        Assert.Null(await backend.RetrieveSecretAsync(staleRef2));
        Assert.Equal("protected-primary-2222", await backend.RetrieveSecretAsync(v2.OpaqueSecretReference));
        Assert.Equal("protected-overlap-1111", await backend.RetrieveSecretAsync(v1.OpaqueSecretReference));

        // Repeated sweep is idempotent and safe
        var sweep2 = await vault.ProcessPendingCleanupObligationsAsync(batchSize: 2);
        Assert.Equal(0, sweep2.CompletedCount);
        Assert.Equal("protected-primary-2222", await backend.RetrieveSecretAsync(v2.OpaqueSecretReference));
        Assert.Equal("protected-overlap-1111", await backend.RetrieveSecretAsync(v1.OpaqueSecretReference));
    }

    // =========================================================================
    // T03: Fail-Closed Scoped Batch Authorization
    // =========================================================================

    [Fact]
    public async Task T03_FailClosedScopedBatchAuthorization_RejectsAllMissingOrRevokedPrerequisites_AllowsTrustedWorker()
    {
        var tenant = new TestTenantProvider { BypassTenantFilter = true };
        var superId = Guid.NewGuid();
        var superCtx = new TestCurrentUserContext { UserId = superId, UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] };
        await using var db = TestDbContextFactory.Create(tenant, superCtx, $"Mdm51_T03_{Guid.NewGuid():N}");

        var facA = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-T3A", Name = "Fac T3A", CountryCode = "US", Timezone = "America/Chicago", IsActive = true };
        var facB = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-T3B", Name = "Fac T3B", CountryCode = "US", Timezone = "America/Chicago", IsActive = true };
        var cliA = new Client { Id = Guid.NewGuid(), AccountCode = "CLIT3A", CompanyName = "Client T3A", Status = ClientStatus.Active };
        var cfa = new ClientFacilityAccess { ClientId = cliA.Id, FacilityId = facA.Id, Status = FacilityAccessStatus.Active };
        db.Facilities.AddRange(facA, facB);
        db.Clients.Add(cliA);
        db.ClientFacilityAccesses.Add(cfa);
        await db.SaveChangesAsync();

        var seedHub = new IntegrationHubService(db, superCtx, new SandboxIntegrationEventDispatcher());
        var conn = await seedHub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "ERP-T03", "ERP T03", IntegrationCategory.Erp, "SAP", IntegrationEnvironment.Sandbox, FacilityId: facA.Id, ClientId: cliA.Id));
        await seedHub.ActivateConnectionAsync(conn.Id);
        await seedHub.EnqueueOutboxEventAsync(new EnqueueIntegrationOutboxRequest(conn.Id, "OrderSync", "t03-ev-1", "{\"ok\":1}"));

        var scoped = IntegrationExecutionScope.ForAuthorizedConnections([conn.Id], cliA.Id, facA.Id, validateClientScope: true, validateFacilityScope: true);

        // 1. Missing _auth dependency -> MUST fail closed (403), NEVER bypass!
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            seedHub.ProcessPendingBatchAsync("t03-no-auth", executionScope: scoped));

        // 2. Empty Users table / absent user record -> MUST fail closed!
        var authWithEmptyUsers = new IntegrationHubAuthorization(db, superCtx);
        var hubWithEmptyUsers = new IntegrationHubService(db, superCtx, new SandboxIntegrationEventDispatcher(), authWithEmptyUsers);
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            hubWithEmptyUsers.ProcessPendingBatchAsync("t03-empty-users", executionScope: scoped));

        // 3. Unauthenticated caller -> MUST fail closed!
        var anonCtx = new TestCurrentUserContext { UserId = null, UserType = UserType.Staff };
        var anonHub = new IntegrationHubService(db, anonCtx, new SandboxIntegrationEventDispatcher(), new IntegrationHubAuthorization(db, anonCtx));
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            anonHub.ProcessPendingBatchAsync("t03-anon", executionScope: scoped));

        // Seed real Staff user with OutboxReplay permission
        var role = new Role { RoleName = "T03Staff", Description = "T03 Staff" };
        var perm = new RolePermission { Role = role, PermissionKey = Permissions.Integrations.OutboxReplay };
        role.RolePermissions.Add(perm);
        var staff = new User
        {
            Email = "t03-staff@test.local", PasswordHash = "x", FirstName = "T", LastName = "3",
            UserType = UserType.Staff, AssignedFacilityId = facA.Id, Status = UserStatus.Active
        };
        db.Roles.Add(role);
        db.Users.Add(staff);
        db.UserRoles.Add(new UserRole { User = staff, Role = role });
        await db.SaveChangesAsync();

        var staffCtx = new TestCurrentUserContext { UserId = staff.Id, UserType = UserType.Staff, FacilityId = facA.Id };
        var staffHub = new IntegrationHubService(db, staffCtx, new SandboxIntegrationEventDispatcher(), new IntegrationHubAuthorization(db, staffCtx));

        // 4. Exact execution scope mismatch (wrong expectedClientId) -> rejected!
        var mismatchedScope = IntegrationExecutionScope.ForAuthorizedConnections([conn.Id], Guid.NewGuid(), facA.Id, validateClientScope: true, validateFacilityScope: true);
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            staffHub.ProcessPendingBatchAsync("t03-mismatch", executionScope: mismatchedScope));

        // 5. Staff deactivated -> rejected!
        staff.Status = UserStatus.Inactive;
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            staffHub.ProcessPendingBatchAsync("t03-deactivated", executionScope: scoped));
        staff.Status = UserStatus.Active;
        await db.SaveChangesAsync();

        // 6. Staff facility reassigned -> rejected!
        staff.AssignedFacilityId = facB.Id;
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            staffHub.ProcessPendingBatchAsync("t03-reassigned", executionScope: scoped));
        staff.AssignedFacilityId = facA.Id;
        await db.SaveChangesAsync();

        // 7. Permission removed -> rejected!
        db.RolePermissions.Remove(perm);
        await db.SaveChangesAsync();
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            staffHub.ProcessPendingBatchAsync("t03-no-perm", executionScope: scoped));

        // 8. Independent TrustedSystemWorker continues unaffected!
        var bgRes = await seedHub.ProcessPendingBatchAsync("t03-trusted-bg", executionScope: IntegrationExecutionScope.TrustedSystemWorker());
        Assert.Equal(1, bgRes.SucceededCount);
    }
}
