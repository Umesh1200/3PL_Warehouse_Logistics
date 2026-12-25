using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Application.Common.Models;

// =========================================================================
// MDM-5.1A: Integration Connection Master
// =========================================================================

public sealed record IntegrationConnectionDto(
    Guid Id,
    string ConnectionCode,
    string Name,
    IntegrationCategory Category,
    string ProviderCode,
    IntegrationEnvironment Environment,
    IntegrationAuthType AuthType,
    string? CountryCode,
    Guid? FacilityId,
    Guid? ClientId,
    string? BaseEndpointUrl,
    string? CapabilitiesJson,
    string? ConfigurationJson,
    int TimeoutSeconds,
    int MaxRetryAttempts,
    int BaseBackoffSeconds,
    IntegrationConnectionStatus Status,
    bool IsActive,
    int ConfigRevision,
    string? Notes,
    DateTime CreatedAt,
    DateTime? UpdatedAt);

public sealed record CreateIntegrationConnectionRequest(
    string ConnectionCode,
    string Name,
    IntegrationCategory Category,
    string ProviderCode,
    IntegrationEnvironment Environment = IntegrationEnvironment.Sandbox,
    IntegrationAuthType AuthType = IntegrationAuthType.ApiKey,
    string? CountryCode = null,
    Guid? FacilityId = null,
    Guid? ClientId = null,
    string? BaseEndpointUrl = null,
    string? CapabilitiesJson = null,
    string? ConfigurationJson = null,
    int TimeoutSeconds = 30,
    int MaxRetryAttempts = 5,
    int BaseBackoffSeconds = 30,
    string? Notes = null);

public sealed record UpdateIntegrationConnectionRequest(
    string Name,
    string ProviderCode,
    IntegrationAuthType AuthType,
    string? CountryCode = null,
    Guid? FacilityId = null,
    Guid? ClientId = null,
    string? BaseEndpointUrl = null,
    string? CapabilitiesJson = null,
    string? ConfigurationJson = null,
    int TimeoutSeconds = 30,
    int MaxRetryAttempts = 5,
    int BaseBackoffSeconds = 30,
    string? Notes = null,
    int? ExpectedConfigRevision = null);

public sealed record IntegrationLifecycleActionRequest(string? Reason = null);

// =========================================================================
// MDM-5.1B: Credential Vault (D4) — Never exposes plaintext in DTOs
// =========================================================================

public sealed record VaultHealthStatusDto(
    CredentialVaultProvider ActiveProvider,
    string EnvironmentName,
    bool IsProductionCompliant,
    bool IsExternalKmsConfigured,
    string StatusMessage,
    bool IsOperationallyAvailable = false,
    IReadOnlyList<string>? SupportedProductionProviders = null);

public sealed record CredentialHealthCheckResultDto(
    Guid CredentialId,
    string CredentialName,
    CredentialSecretSlot Slot,
    int SecretVersion,
    VaultedCredentialStatus Status,
    bool IsBackendSecretAvailable,
    bool IsExpired,
    string DiagnosticCode);

public sealed record VaultedCredentialDto(
    Guid Id,
    Guid IntegrationConnectionId,
    string CredentialName,
    CredentialSecretSlot Slot,
    int SecretVersion,
    CredentialVaultProvider VaultProvider,
    string OpaqueSecretReference,
    string MaskedPreview,
    VaultedCredentialStatus Status,
    DateTime ActivatedAtUtc,
    DateTime? OverlapExpiresAtUtc,
    DateTime? ExpiresAtUtc,
    DateTime? RevokedAtUtc,
    string? RevocationReason,
    int ConfigRevision);

public sealed record StoreVaultedCredentialRequest(
    string CredentialName,
    string PlaintextSecret,
    DateTime? ExpiresAtUtc = null);

public sealed record RotateVaultedCredentialRequest(
    string CredentialName,
    string NewPlaintextSecret,
    int OverlapWindowHours = 24,
    DateTime? ExpiresAtUtc = null,
    string? Reason = null);

public sealed record RevokeVaultedCredentialRequest(string? Reason = null);

public sealed record SecretAccessAuditLogDto(
    Guid Id,
    Guid? VaultedCredentialId,
    Guid IntegrationConnectionId,
    Guid? ClientId,
    Guid? FacilityId,
    SecretAccessAction Action,
    int? SecretVersion,
    Guid? ActorUserId,
    string? ActorUserType,
    string? CorrelationId,
    string Outcome,
    string? Details,
    DateTime OccurredAtUtc);

public sealed record ResolvedActiveSecret(
    Guid VaultedCredentialId,
    string CredentialName,
    CredentialSecretSlot Slot,
    int SecretVersion,
    string PlaintextSecret,
    DateTime? ExpiresAtUtc);

// =========================================================================
// MDM-5.1C: External Code Mapping
// =========================================================================

public sealed record ExternalCodeMappingDto(
    Guid Id,
    Guid IntegrationConnectionId,
    ExternalMappingNamespace Namespace,
    string InternalEntityType,
    string InternalCode,
    string ExternalCode,
    MappingDirection Direction,
    DateTime EffectiveFromUtc,
    DateTime? EffectiveToUtc,
    ExternalMappingStatus Status,
    bool IsActive,
    int ConfigRevision,
    string? Notes);

public sealed record CreateExternalCodeMappingRequest(
    ExternalMappingNamespace Namespace,
    string InternalEntityType,
    string InternalCode,
    string ExternalCode,
    MappingDirection Direction = MappingDirection.Bidirectional,
    DateTime? EffectiveFromUtc = null,
    DateTime? EffectiveToUtc = null,
    string? Notes = null);

public sealed record UpdateExternalCodeMappingRequest(
    string InternalCode,
    string ExternalCode,
    MappingDirection Direction,
    DateTime EffectiveFromUtc,
    DateTime? EffectiveToUtc = null,
    string? Notes = null,
    int? ExpectedConfigRevision = null);

// =========================================================================
// MDM-5.1D: Integration Outbox, Retry & DLQ
// =========================================================================

public sealed record IntegrationOutboxEventDto(
    Guid Id,
    Guid IntegrationConnectionId,
    string? ConnectionCode,
    Guid? ClientId,
    Guid? FacilityId,
    string EventKey,
    string IdempotencyKey,
    string EventType,
    int PayloadVersion,
    string PayloadHashSha256,
    IntegrationOutboxStatus Status,
    int AttemptCount,
    int MaxAttempts,
    DateTime NextAttemptAtUtc,
    string? LeaseOwner,
    DateTime? LeaseExpiresAtUtc,
    string? LastErrorCode,
    string? LastErrorMessage,
    DateTime? ProcessedAtUtc,
    DateTime? DeadLetteredAtUtc,
    int ReplayCount,
    string? LastReplayIdempotencyKey,
    int ConfigRevision,
    DateTime CreatedAt);

public sealed record IntegrationOutboxAuditLogDto(
    Guid Id,
    Guid OutboxEventId,
    Guid IntegrationConnectionId,
    IntegrationOutboxAuditAction Action,
    int AttemptNumber,
    Guid? ActorUserId,
    string? WorkerId,
    string? ErrorCode,
    string? Details,
    DateTime OccurredAtUtc);

public sealed record EnqueueIntegrationOutboxRequest(
    Guid IntegrationConnectionId,
    string EventType,
    string IdempotencyKey,
    string PayloadJson,
    int PayloadVersion = 1,
    int? MaxAttempts = null,
    string? EventKey = null);

public enum StatutoryReconciliationDecision
{
    Unresolved = 0,
    ConfirmedNotAccepted = 1,
    ConfirmedAcceptedExternally = 2
}

public sealed record StatutoryReconciliationEvidence(
    StatutoryReconciliationDecision Decision,
    string? ExternalReference = null,
    string? EvidenceSummary = null,
    DateTime? VerifiedAtUtc = null);

public sealed record ReplayOutboxEventRequest(
    string ReplayIdempotencyKey,
    int AdditionalAttempts = 3,
    string? Reason = null,
    StatutoryReconciliationEvidence? Reconciliation = null);

public sealed record IntegrationOutboxMetricsDto(
    int PendingCount,
    int ProcessingCount,
    int FailedRetryableCount,
    int DeadLetteredCount,
    int SucceededCount,
    int CancelledCount,
    double OldestPendingLagSeconds,
    int TotalRetriesObserved);

public sealed record IntegrationDispatchResult(
    bool IsSuccess,
    bool IsTransientFailure,
    string? ErrorCode = null,
    string? RedactedMessage = null,
    bool IsSimulated = false,
    string OutcomeMode = "Live",
    string? ProviderAcknowledgementId = null,
    bool IsAmbiguousOutcome = false);

public sealed record IntegrationOutboxSweepResult(
    int ClaimedCount,
    int SucceededCount,
    int RetryScheduledCount,
    int DeadLetteredCount,
    int LeasesRecoveredCount,
    int StaleLeaseRejectedCount = 0);

public sealed record VaultCleanupSweepResult(
    int ProcessedCount,
    int CompletedCount,
    int SkippedCommittedCount,
    int FailedRetryableCount);

/// <summary>
/// MDM-5.1 R02 / C02: Mandatory explicit execution scope required for server-side credential resolution
/// and outbox processing. Missing scope is NEVER implicitly trusted.
/// </summary>
public sealed record IntegrationExecutionScope(
    bool IsTrustedSystemWorker,
    IReadOnlyCollection<Guid>? AllowedConnectionIds = null,
    Guid? ExpectedClientId = null,
    Guid? ExpectedFacilityId = null,
    bool ValidateClientScope = false,
    bool ValidateFacilityScope = false)
{
    public static IntegrationExecutionScope TrustedSystemWorker() => new(IsTrustedSystemWorker: true);

    public static IntegrationExecutionScope ForAuthorizedConnections(
        IReadOnlyCollection<Guid> allowedConnectionIds,
        Guid? expectedClientId = null,
        Guid? expectedFacilityId = null,
        bool validateClientScope = false,
        bool validateFacilityScope = false) =>
        new(
            IsTrustedSystemWorker: false,
            AllowedConnectionIds: allowedConnectionIds,
            ExpectedClientId: expectedClientId,
            ExpectedFacilityId: expectedFacilityId,
            ValidateClientScope: validateClientScope,
            ValidateFacilityScope: validateFacilityScope);
}
