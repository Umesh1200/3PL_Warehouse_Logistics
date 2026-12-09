using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Domain.Entities.Integrations;
using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Application.Common.Interfaces;

/// <summary>
/// MDM-5.1B (D4): Pluggable low-level secret storage backend (AWS Secrets Manager / Azure Key Vault /
/// HashiCorp Vault in Production; AES-256-GCM local encrypted adapter strictly for Development).
/// </summary>
public interface ISecretVaultBackend
{
    CredentialVaultProvider Provider { get; }
    bool IsProductionCompliant { get; }
    Task<string> StoreSecretAsync(string logicalKey, string plaintextSecret, CancellationToken cancellationToken = default);
    Task<string?> RetrieveSecretAsync(string opaqueSecretReference, CancellationToken cancellationToken = default);
    Task RevokeSecretAsync(string opaqueSecretReference, CancellationToken cancellationToken = default);
    Task<(bool IsAvailable, string StatusMessage)> CheckHealthAsync(CancellationToken cancellationToken = default);
    string? PredictOpaqueReference(string logicalKey) => null;
}

/// <summary>
/// MDM-5.1B (D4): Authoritative Credential Vault Service managing VaultedCredential metadata,
/// Primary/Secondary zero-downtime rotation, tenant-scoped secret resolution, and immutable SecretAccessAuditLog.
/// </summary>
public interface ICredentialVaultService
{
    VaultHealthStatusDto GetVaultHealthStatus();
    Task<VaultHealthStatusDto> GetVaultHealthStatusAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CredentialHealthCheckResultDto>> CheckConnectionCredentialsHealthAsync(
        Guid connectionId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<VaultedCredentialDto>> GetCredentialsAsync(
        Guid connectionId,
        CancellationToken cancellationToken = default);

    Task<VaultedCredentialDto?> GetCredentialByIdAsync(
        Guid credentialId,
        CancellationToken cancellationToken = default);

    Task<VaultedCredentialDto> StoreCredentialAsync(
        Guid connectionId,
        StoreVaultedCredentialRequest request,
        CancellationToken cancellationToken = default);

    Task<VaultedCredentialDto> RotateCredentialAsync(
        Guid connectionId,
        RotateVaultedCredentialRequest request,
        CancellationToken cancellationToken = default);

    Task<VaultedCredentialDto> PromoteSecondaryToPrimaryAsync(
        Guid connectionId,
        Guid credentialId,
        CancellationToken cancellationToken = default);

    Task<VaultedCredentialDto> RevokeCredentialAsync(
        Guid connectionId,
        Guid credentialId,
        string? reason = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Internal server-side resolution of active secrets (Primary + non-expired Secondary overlap).
    /// Requires explicit execution scope and exact nullable ClientId/FacilityId validation.
    /// Always records an immutable SecretAccessAuditLog entry. Never exposed via HTTP GET endpoints.
    /// </summary>
    Task<IReadOnlyList<ResolvedActiveSecret>> ResolveActiveSecretsForExecutionAsync(
        Guid connectionId,
        string credentialName,
        Guid? expectedClientId = null,
        CancellationToken cancellationToken = default,
        Guid? expectedFacilityId = null,
        bool validateFacilityScope = false,
        IntegrationExecutionScope? executionScope = null);

    Task<bool> VerifySecretAsync(
        Guid connectionId,
        string credentialName,
        string candidatePlaintext,
        CancellationToken cancellationToken = default,
        IntegrationExecutionScope? executionScope = null);

    Task<VaultCleanupSweepResult> ProcessPendingCleanupObligationsAsync(
        int batchSize = 50,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SecretAccessAuditLogDto>> GetAuditLogsAsync(
        Guid? connectionId = null,
        Guid? credentialId = null,
        int limit = 100,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// MDM-5.1D: Pluggable outbound event dispatcher invoked by the IntegrationOutboxProcessor.
/// In MDM-5.1, only deterministic sandbox/test adapters are bound (no live CBMS/VCTS/NRB/courier calls).
/// </summary>
public interface IIntegrationEventDispatcher
{
    Task<IntegrationDispatchResult> DispatchAsync(
        IntegrationConnection connection,
        IntegrationOutboxEvent outboxEvent,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// MDM-5.1A / 5.1C / 5.1D: Core Integration Hub service for Connection Master, ExternalCodeMapping,
/// and IntegrationOutbox / DLQ management.
/// </summary>
public interface IIntegrationHubService
{
    // 1. Integration Connections
    Task<IReadOnlyList<IntegrationConnectionDto>> GetConnectionsAsync(
        IntegrationCategory? category = null,
        IntegrationEnvironment? environment = null,
        IntegrationConnectionStatus? status = null,
        Guid? facilityId = null,
        Guid? clientId = null,
        CancellationToken cancellationToken = default);

    Task<IntegrationConnectionDto?> GetConnectionByIdAsync(Guid id, CancellationToken cancellationToken = default);

    Task<IntegrationConnectionDto> CreateConnectionAsync(
        CreateIntegrationConnectionRequest request,
        CancellationToken cancellationToken = default);

    Task<IntegrationConnectionDto> UpdateConnectionAsync(
        Guid id,
        UpdateIntegrationConnectionRequest request,
        CancellationToken cancellationToken = default);

    Task<IntegrationConnectionDto> ActivateConnectionAsync(Guid id, CancellationToken cancellationToken = default);
    Task<IntegrationConnectionDto> SuspendConnectionAsync(Guid id, string? reason = null, CancellationToken cancellationToken = default);
    Task<IntegrationConnectionDto> RetireConnectionAsync(Guid id, string? reason = null, CancellationToken cancellationToken = default);

    Task<IntegrationConnectionDto?> ResolveEffectiveConnectionAsync(
        IntegrationCategory category,
        IntegrationEnvironment environment,
        string? providerCode = null,
        string? countryCode = null,
        Guid? facilityId = null,
        Guid? clientId = null,
        CancellationToken cancellationToken = default);

    // 2. External Code Mappings
    Task<IReadOnlyList<ExternalCodeMappingDto>> GetCodeMappingsAsync(
        Guid connectionId,
        ExternalMappingNamespace? @namespace = null,
        ExternalMappingStatus? status = null,
        CancellationToken cancellationToken = default);

    Task<ExternalCodeMappingDto> CreateCodeMappingAsync(
        Guid connectionId,
        CreateExternalCodeMappingRequest request,
        CancellationToken cancellationToken = default);

    Task<ExternalCodeMappingDto> UpdateCodeMappingAsync(
        Guid connectionId,
        Guid mappingId,
        UpdateExternalCodeMappingRequest request,
        CancellationToken cancellationToken = default);

    Task<ExternalCodeMappingDto> SetCodeMappingStatusAsync(
        Guid connectionId,
        Guid mappingId,
        ExternalMappingStatus status,
        string? notes = null,
        CancellationToken cancellationToken = default);

    Task<string?> ResolveExternalCodeAsync(
        Guid connectionId,
        ExternalMappingNamespace @namespace,
        string internalCode,
        DateTime? asOfUtc = null,
        CancellationToken cancellationToken = default);

    Task<string?> ResolveInternalCodeAsync(
        Guid connectionId,
        ExternalMappingNamespace @namespace,
        string externalCode,
        DateTime? asOfUtc = null,
        CancellationToken cancellationToken = default);

    // 3. Integration Outbox & DLQ
    Task<IntegrationOutboxEventDto> EnqueueOutboxEventAsync(
        EnqueueIntegrationOutboxRequest request,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<IntegrationOutboxEventDto>> GetOutboxEventsAsync(
        Guid? connectionId = null,
        IntegrationOutboxStatus? status = null,
        Guid? facilityId = null,
        Guid? clientId = null,
        int limit = 100,
        CancellationToken cancellationToken = default,
        IReadOnlyCollection<Guid>? allowedConnectionIds = null);

    Task<IntegrationOutboxEventDto?> GetOutboxEventByIdAsync(Guid id, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<IntegrationOutboxAuditLogDto>> GetOutboxAuditLogsAsync(
        Guid outboxEventId,
        CancellationToken cancellationToken = default);

    Task<IntegrationOutboxEventDto> ReplayOutboxEventAsync(
        Guid outboxEventId,
        ReplayOutboxEventRequest request,
        CancellationToken cancellationToken = default);

    Task<IntegrationOutboxEventDto> CancelOutboxEventAsync(
        Guid outboxEventId,
        string reason,
        CancellationToken cancellationToken = default);

    Task<IntegrationOutboxMetricsDto> GetOutboxMetricsAsync(
        Guid? connectionId = null,
        Guid? facilityId = null,
        Guid? clientId = null,
        CancellationToken cancellationToken = default,
        IReadOnlyCollection<Guid>? allowedConnectionIds = null);

    Task<IntegrationOutboxSweepResult> ProcessPendingBatchAsync(
        string workerId,
        int batchSize = 20,
        TimeSpan? leaseDuration = null,
        CancellationToken cancellationToken = default,
        IntegrationExecutionScope? executionScope = null);
}
