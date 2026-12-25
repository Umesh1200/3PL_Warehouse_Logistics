using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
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
using Warehouse3PL.Infrastructure.Persistence.Interceptors;
using Warehouse3PL.Infrastructure.Services.Integrations;
using Warehouse3PL.UnitTests.Common;

namespace Warehouse3PL.UnitTests.Integrations;

public sealed class Mdm51IntegrationHubVaultAndOutboxTests
{
    private sealed class FakeHostEnv(string envName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = envName;
        public string ApplicationName { get; set; } = "Warehouse3PL.UnitTests";
        public string ContentRootPath { get; set; } = ".";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static ApplicationDbContext CreateDb(TestTenantProvider tenant, TestCurrentUserContext user, string? dbName = null)
        => TestDbContextFactory.Create(tenant, user, dbName ?? $"Mdm51_{Guid.NewGuid():N}");

    [Fact]
    public void VaultOptions_FailClosedInProduction_ForLocalDevOrIncompleteKms()
    {
        var localOpts = new CredentialVaultOptions { Provider = CredentialVaultProvider.LocalEncryptedDev };
        Assert.True(localOpts.ValidateForEnvironment(isDevelopment: true).IsValid);
        Assert.False(localOpts.ValidateForEnvironment(isDevelopment: false).IsValid);

        var missingEndpoint = new CredentialVaultOptions { Provider = CredentialVaultProvider.AwsSecretsManager };
        Assert.False(missingEndpoint.ValidateForEnvironment(isDevelopment: false).IsValid);

        var httpEndpoint = new CredentialVaultOptions
        {
            Provider = CredentialVaultProvider.AzureKeyVault,
            ExternalVaultEndpoint = "http://insecure.vault.local",
            KmsKeyIdentifier = "key-12345678"
        };
        Assert.False(httpEndpoint.ValidateForEnvironment(isDevelopment: false).IsValid);

        var unimplementedAws = new CredentialVaultOptions
        {
            Provider = CredentialVaultProvider.AwsSecretsManager,
            ExternalVaultEndpoint = "https://secretsmanager.us-east-1.amazonaws.com",
            KmsKeyIdentifier = "arn:aws:kms:us-east-1:123456789012:key/abcd-1234"
        };
        Assert.False(unimplementedAws.ValidateForEnvironment(isDevelopment: false).IsValid);

        var validProd = new CredentialVaultOptions
        {
            Provider = CredentialVaultProvider.HashiCorpVault,
            ExternalVaultEndpoint = "https://vault.prod.internal:8200",
            KmsKeyIdentifier = "kms-vault-prod-key-01",
            VaultAuthMode = HashiCorpVaultAuthMode.TokenEnvVar
        };
        Assert.True(validProd.ValidateForEnvironment(isDevelopment: false).IsValid);

        Assert.Throws<InvalidOperationException>(() =>
            new LocalEncryptedCredentialVaultBackend(Options.Create(localOpts), new FakeHostEnv("Production")));
    }

    [Fact]
    public async Task CredentialVault_EnforcesOverlapRotation_AuditTrail_TenantIsolation_AndZeroPlaintextLeakage()
    {
        var tenant = new TestTenantProvider { BypassTenantFilter = true };
        var staffUser = new TestCurrentUserContext { UserId = Guid.NewGuid(), UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] };
        await using var db = CreateDb(tenant, staffUser);

        var cliA = new Client { Id = Guid.NewGuid(), AccountCode = "CLIA", CompanyName = "Client A", Status = ClientStatus.Active };
        var cliB = new Client { Id = Guid.NewGuid(), AccountCode = "CLIB", CompanyName = "Client B", Status = ClientStatus.Active };
        var fac = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-V1", Name = "Vault Hub", CountryCode = "US", Timezone = "America/Chicago", IsActive = true };
        db.Clients.AddRange(cliA, cliB);
        db.Facilities.Add(fac);
        db.ClientFacilityAccesses.Add(new ClientFacilityAccess { ClientId = cliA.Id, FacilityId = fac.Id, Status = FacilityAccessStatus.Active });
        await db.SaveChangesAsync();

        var opts = Options.Create(new CredentialVaultOptions { Provider = CredentialVaultProvider.LocalEncryptedDev, UseEphemeralTestStore = true });
        var devEnv = new FakeHostEnv("Development");
        var backend = new LocalEncryptedCredentialVaultBackend(opts, devEnv);
        var hub = new IntegrationHubService(db, staffUser, new SandboxIntegrationEventDispatcher());
        var vault = new CredentialVaultService(db, backend, staffUser, opts, devEnv);

        var conn = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "ERP-CLIA", "Client A ERP", IntegrationCategory.Erp, "SAP",
            IntegrationEnvironment.Sandbox, IntegrationAuthType.ApiKey, "US", fac.Id, cliA.Id));
        await hub.ActivateConnectionAsync(conn.Id);

        const string secretV1 = "super-secret-alpha-1111";
        const string secretV2 = "super-secret-bravo-2222";

        var v1 = await vault.StoreCredentialAsync(conn.Id, new StoreVaultedCredentialRequest("API_KEY", secretV1));
        Assert.Equal("****1111", v1.MaskedPreview);
        Assert.DoesNotContain(secretV1, v1.OpaqueSecretReference);
        Assert.Equal(CredentialSecretSlot.Primary, v1.Slot);

        // Rotate with 24h overlap -> both v1 (Secondary) and v2 (Primary) verify
        var v2 = await vault.RotateCredentialAsync(conn.Id, new RotateVaultedCredentialRequest("API_KEY", secretV2, 24, Reason: "Quarterly rotation"));
        Assert.Equal(2, v2.SecretVersion);
        Assert.Equal("****2222", v2.MaskedPreview);
        var trustedScope = IntegrationExecutionScope.TrustedSystemWorker();
        Assert.True(await vault.VerifySecretAsync(conn.Id, "API_KEY", secretV1, executionScope: trustedScope));
        Assert.True(await vault.VerifySecretAsync(conn.Id, "API_KEY", secretV2, executionScope: trustedScope));

        // Revoke v1 -> v1 rejected, v2 still valid
        await vault.RevokeCredentialAsync(conn.Id, v1.Id, "Overlap complete");
        Assert.False(await vault.VerifySecretAsync(conn.Id, "API_KEY", secretV1, executionScope: trustedScope));
        Assert.True(await vault.VerifySecretAsync(conn.Id, "API_KEY", secretV2, executionScope: trustedScope));

        // Cross-tenant execution resolution rejected & audited
        await Assert.ThrowsAsync<ForbiddenException>(() =>
            vault.ResolveActiveSecretsForExecutionAsync(conn.Id, "API_KEY", expectedClientId: cliB.Id, executionScope: trustedScope));

        var audits = await vault.GetAuditLogsAsync(conn.Id);
        Assert.True(audits.Count >= 6);
        Assert.Contains(audits, a => a.Action == SecretAccessAction.Created);
        Assert.Contains(audits, a => a.Action == SecretAccessAction.Rotated);
        Assert.Contains(audits, a => a.Action == SecretAccessAction.Revoked);
        Assert.Contains(audits, a => a.Action == SecretAccessAction.AccessDenied);
        Assert.All(audits, a =>
        {
            Assert.DoesNotContain(secretV1, a.Details ?? string.Empty);
            Assert.DoesNotContain(secretV2, a.Details ?? string.Empty);
        });
    }

    [Fact]
    public async Task Authorization_EnforcesClientChannelIsolation_StaffFacilityScope_AndDriverBlock()
    {
        var tenant = new TestTenantProvider { BypassTenantFilter = true };
        var seedUser = new TestCurrentUserContext { UserId = Guid.NewGuid(), UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] };
        var dbName = $"Mdm51_Auth_{Guid.NewGuid():N}";
        await using var db = CreateDb(tenant, seedUser, dbName);

        var facA = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-A", Name = "Fac A", CountryCode = "US", Timezone = "America/Chicago", IsActive = true };
        var facB = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-B", Name = "Fac B", CountryCode = "US", Timezone = "America/Chicago", IsActive = true };
        var cliA = new Client { Id = Guid.NewGuid(), AccountCode = "CLIA", CompanyName = "Client A", Status = ClientStatus.Active };
        var cliB = new Client { Id = Guid.NewGuid(), AccountCode = "CLIB", CompanyName = "Client B", Status = ClientStatus.Active };
        db.Facilities.AddRange(facA, facB);
        db.Clients.AddRange(cliA, cliB);
        db.ClientFacilityAccesses.Add(new ClientFacilityAccess { ClientId = cliA.Id, FacilityId = facA.Id, Status = FacilityAccessStatus.Active });

        var intRole = new Role { RoleName = "IntegrationAdmin", Description = "Int Admin" };
        intRole.RolePermissions.Add(new RolePermission { Role = intRole, PermissionKey = Permissions.Integrations.View });
        intRole.RolePermissions.Add(new RolePermission { Role = intRole, PermissionKey = Permissions.Integrations.Manage });
        db.Roles.Add(intRole);

        var clientAUser = new User { Email = "ca@test.local", PasswordHash = "x", FirstName = "C", LastName = "A", UserType = UserType.Client, ClientId = cliA.Id, Status = UserStatus.Active };
        var staffAUser = new User { Email = "sa@test.local", PasswordHash = "x", FirstName = "S", LastName = "A", UserType = UserType.Staff, AssignedFacilityId = facA.Id, Status = UserStatus.Active };
        var driverUser = new User { Email = "dr@test.local", PasswordHash = "x", FirstName = "D", LastName = "R", UserType = UserType.Driver, Status = UserStatus.Active };
        db.Users.AddRange(clientAUser, staffAUser, driverUser);
        db.UserRoles.AddRange(
            new UserRole { User = clientAUser, Role = intRole },
            new UserRole { User = staffAUser, Role = intRole },
            new UserRole { User = driverUser, Role = intRole });
        await db.SaveChangesAsync();

        // 1. Driver strictly blocked
        var drvAuth = new IntegrationHubAuthorization(db, new TestCurrentUserContext { UserId = driverUser.Id, UserType = UserType.Driver });
        await Assert.ThrowsAsync<ForbiddenException>(() => drvAuth.VerifyCallerAsync([Permissions.Integrations.View]));

        // 2. Client A allowed own ERP channel, blocked from Carrier/StatutoryCbms and Client B
        var cliAuth = new IntegrationHubAuthorization(db, new TestCurrentUserContext { UserId = clientAUser.Id, UserType = UserType.Client });
        var verifiedClient = await cliAuth.VerifyCallerAsync([Permissions.Integrations.Manage]);
        Assert.True(cliAuth.CanAccessConnection(verifiedClient, IntegrationCategory.Erp, facA.Id, cliA.Id, isWrite: true));
        Assert.False(cliAuth.CanAccessConnection(verifiedClient, IntegrationCategory.Carrier, facA.Id, cliA.Id, isWrite: false));
        Assert.False(cliAuth.CanAccessConnection(verifiedClient, IntegrationCategory.StatutoryCbms, facA.Id, cliA.Id, isWrite: false));
        Assert.False(cliAuth.CanAccessConnection(verifiedClient, IntegrationCategory.Erp, facA.Id, cliB.Id, isWrite: false));

        // 3. Facility-A Staff allowed Fac A writes, blocked from Fac B writes and global writes
        var staffAuth = new IntegrationHubAuthorization(db, new TestCurrentUserContext { UserId = staffAUser.Id, UserType = UserType.Staff, FacilityId = facA.Id });
        var verifiedStaff = await staffAuth.VerifyCallerAsync([Permissions.Integrations.Manage]);
        Assert.True(staffAuth.CanAccessConnection(verifiedStaff, IntegrationCategory.Carrier, facA.Id, cliA.Id, isWrite: true));
        Assert.False(staffAuth.CanAccessConnection(verifiedStaff, IntegrationCategory.Carrier, facB.Id, null, isWrite: true));
        Assert.False(staffAuth.CanAccessConnection(verifiedStaff, IntegrationCategory.Carrier, null, null, isWrite: true));

        // 4. Forged X-Facility-Id header rejected
        var forgedAuth = new IntegrationHubAuthorization(db, new TestCurrentUserContext
        {
            UserId = staffAUser.Id, UserType = UserType.Staff, FacilityId = facA.Id, RequestedFacilityId = facB.Id
        });
        await Assert.ThrowsAsync<ForbiddenException>(() => forgedAuth.VerifyCallerAsync([Permissions.Integrations.View]));
    }

    [Fact]
    public async Task Connections_Mappings_And_OutboxDlqReplay_EnforcePrecedenceIntegrityAndMdm52Gate()
    {
        var tenant = new TestTenantProvider { BypassTenantFilter = true };
        var staffUser = new TestCurrentUserContext { UserId = Guid.NewGuid(), UserType = UserType.Staff, RolesList = [SystemRoles.SuperAdmin] };
        await using var db = CreateDb(tenant, staffUser);

        var fac = new Facility { Id = Guid.NewGuid(), FacilityCode = "FAC-O1", Name = "Outbox Hub", CountryCode = "NP", Timezone = "Asia/Kathmandu", IsActive = true };
        var cli = new Client { Id = Guid.NewGuid(), AccountCode = "CLIO1", CompanyName = "Client O1", Status = ClientStatus.Active };
        db.Facilities.Add(fac);
        db.Clients.Add(cli);
        await db.SaveChangesAsync();

        var hub = new IntegrationHubService(db, staffUser, new SandboxIntegrationEventDispatcher());

        // Precedence + ambiguity check
        var globalConn = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "ERP-GLOB", "Global ERP", IntegrationCategory.Erp, "SAP", IntegrationEnvironment.Sandbox));
        await hub.ActivateConnectionAsync(globalConn.Id);
        var facConn = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "ERP-FAC", "Facility ERP", IntegrationCategory.Erp, "SAP", IntegrationEnvironment.Sandbox, FacilityId: fac.Id));
        await hub.ActivateConnectionAsync(facConn.Id);

        var resolved = await hub.ResolveEffectiveConnectionAsync(IntegrationCategory.Erp, IntegrationEnvironment.Sandbox, "SAP", "NP", fac.Id, cli.Id);
        Assert.Equal(facConn.Id, resolved!.Id);

        // Ambiguous duplicate at same specificity tier -> rejected
        var facConn2 = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "ERP-FAC-2", "Facility ERP 2", IntegrationCategory.Erp, "SAP", IntegrationEnvironment.Sandbox, FacilityId: fac.Id));
        await hub.ActivateConnectionAsync(facConn2.Id);
        var ambigEx = await Assert.ThrowsAsync<DomainException>(() =>
            hub.ResolveEffectiveConnectionAsync(IntegrationCategory.Erp, IntegrationEnvironment.Sandbox, "SAP", "NP", fac.Id, cli.Id));
        Assert.Equal("INTEGRATION_CONNECTION_AMBIGUOUS", ambigEx.Code);

        // External code mapping resolution + overlap conflict rejection
        await hub.CreateCodeMappingAsync(facConn.Id, new CreateExternalCodeMappingRequest(
            ExternalMappingNamespace.SkuCode, "Item", "SKU-100", "SAP-MAT-100", MappingDirection.Bidirectional));
        Assert.Equal("SAP-MAT-100", await hub.ResolveExternalCodeAsync(facConn.Id, ExternalMappingNamespace.SkuCode, "SKU-100"));
        Assert.Equal("SKU-100", await hub.ResolveInternalCodeAsync(facConn.Id, ExternalMappingNamespace.SkuCode, "SAP-MAT-100"));

        var mapAmbig = await Assert.ThrowsAsync<DomainException>(() => hub.CreateCodeMappingAsync(facConn.Id, new CreateExternalCodeMappingRequest(
            ExternalMappingNamespace.SkuCode, "Item", "SKU-100", "SAP-MAT-999", MappingDirection.Outbound)));
        Assert.Equal("EXTERNAL_MAPPING_AMBIGUOUS", mapAmbig.Code);

        // Outbox DLQ transition -> manual replay -> success, plus secret redaction in error message
        var ev = await hub.EnqueueOutboxEventAsync(new EnqueueIntegrationOutboxRequest(
            facConn.Id, "OrderExported", "idemp-1",
            "{\"simulateOutcome\":\"fail_until_replay\",\"simulateMessage\":\"Upstream rejected Bearer secret_token_12345\"}",
            MaxAttempts: 2));

        var workerScope = IntegrationExecutionScope.TrustedSystemWorker();
        var sweep1 = await hub.ProcessPendingBatchAsync("worker-1", executionScope: workerScope);
        Assert.Equal(1, sweep1.DeadLetteredCount);
        var dlqEv = await hub.GetOutboxEventByIdAsync(ev.Id);
        Assert.Equal(IntegrationOutboxStatus.DeadLettered, dlqEv!.Status);
        Assert.DoesNotContain("secret_token_12345", dlqEv.LastErrorMessage ?? string.Empty);

        var replayed = await hub.ReplayOutboxEventAsync(ev.Id, new ReplayOutboxEventRequest("rep-key-1", 2, "Retry after fix"));
        Assert.Equal(IntegrationOutboxStatus.Pending, replayed.Status);
        Assert.Equal(1, replayed.ReplayCount);

        var sweep2 = await hub.ProcessPendingBatchAsync("worker-1", executionScope: workerScope);
        Assert.Equal(1, sweep2.SucceededCount);
        var doneEv = await hub.GetOutboxEventByIdAsync(ev.Id);
        Assert.Equal(IntegrationOutboxStatus.Succeeded, doneEv!.Status);

        // MDM-5.2 statutory gate: Production StatutoryCbms fails permanently with MDM_5_2_CONNECTOR_GATED
        var cbmsProd = await hub.CreateConnectionAsync(new CreateIntegrationConnectionRequest(
            "CBMS-NP-PROD", "IRD CBMS Prod", IntegrationCategory.StatutoryCbms, "IRD-NP", IntegrationEnvironment.Production, CountryCode: "NP"));
        await hub.ActivateConnectionAsync(cbmsProd.Id);
        var cbmsEv = await hub.EnqueueOutboxEventAsync(new EnqueueIntegrationOutboxRequest(
            cbmsProd.Id, "InvoiceCbmsSubmit", "cbms-idemp-1", "{\"invoice\":\"INV-1\"}"));
        var sweep3 = await hub.ProcessPendingBatchAsync("worker-1", executionScope: workerScope);
        Assert.Equal(1, sweep3.DeadLetteredCount);
        var cbmsAfter = await hub.GetOutboxEventByIdAsync(cbmsEv.Id);
        Assert.Equal("MDM_5_2_CONNECTOR_GATED", cbmsAfter!.LastErrorCode);
    }
}
