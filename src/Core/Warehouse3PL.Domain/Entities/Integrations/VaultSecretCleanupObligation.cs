using Warehouse3PL.Domain.Common;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Domain.Entities.Integrations;

/// <summary>
/// MDM-5.1 C01: Durable cleanup obligation for staged, superseded, or revoked external vault secrets.
/// Ensures cleanup survives process restarts, temporary vault failures, and caller-owned outer transactions,
/// and never destroys a reference still required by committed active credential metadata.
/// </summary>
public class VaultSecretCleanupObligation : BaseEntity<Guid>
{
    public Guid OperationId { get; private set; }
    public Guid IntegrationConnectionId { get; private set; }
    public Guid? VaultedCredentialId { get; private set; }
    public string OpaqueSecretReference { get; private set; } = string.Empty;
    public string Reason { get; private set; } = string.Empty;
    public VaultCleanupStatus Status { get; private set; } = VaultCleanupStatus.Pending;
    public int AttemptCount { get; private set; }
    public DateTime NextAttemptAtUtc { get; private set; }
    public string? LastError { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? CompletedAtUtc { get; private set; }

    private VaultSecretCleanupObligation() { }

    public static VaultSecretCleanupObligation Create(
        Guid operationId,
        Guid integrationConnectionId,
        Guid? vaultedCredentialId,
        string opaqueSecretReference,
        string reason,
        DateTime createdAtUtc,
        DateTime? nextAttemptAtUtc = null)
    {
        if (operationId == Guid.Empty)
            throw new ValidationException(nameof(operationId), "OperationId is required.");
        if (integrationConnectionId == Guid.Empty)
            throw new ValidationException(nameof(integrationConnectionId), "IntegrationConnectionId is required.");
        if (string.IsNullOrWhiteSpace(opaqueSecretReference))
            throw new ValidationException(nameof(opaqueSecretReference), "OpaqueSecretReference is required.");

        var ts = DateTime.SpecifyKind(createdAtUtc, DateTimeKind.Utc);
        var nextAt = DateTime.SpecifyKind(nextAttemptAtUtc ?? ts, DateTimeKind.Utc);
        var trimmedReason = string.IsNullOrWhiteSpace(reason) ? "Secret cleanup obligation" : reason.Trim();
        if (trimmedReason.Length > 300) trimmedReason = trimmedReason[..300];

        return new VaultSecretCleanupObligation
        {
            Id = Guid.NewGuid(),
            OperationId = operationId,
            IntegrationConnectionId = integrationConnectionId,
            VaultedCredentialId = vaultedCredentialId,
            OpaqueSecretReference = opaqueSecretReference.Trim(),
            Reason = trimmedReason,
            Status = VaultCleanupStatus.Pending,
            AttemptCount = 0,
            NextAttemptAtUtc = nextAt,
            CreatedAtUtc = ts
        };
    }

    public void Expedite(DateTime nowUtc)
    {
        if (Status is VaultCleanupStatus.Pending or VaultCleanupStatus.FailedRetryable)
        {
            NextAttemptAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        }
    }

    /// <summary>
    /// T01: Safely requeues a historical SkippedCommittedReference obligation for a known superseded/revoked
    /// credential so exact-reference verification can destroy it if no active/overlap credential uses that reference.
    /// </summary>
    public void RequeueForExactReferenceVerification(DateTime nowUtc)
    {
        if (Status == VaultCleanupStatus.SkippedCommittedReference && VaultedCredentialId.HasValue)
        {
            Status = VaultCleanupStatus.Pending;
            CompletedAtUtc = null;
            LastError = null;
            NextAttemptAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        }
    }

    public void MarkCompleted(DateTime nowUtc)
    {
        AttemptCount++;
        Status = VaultCleanupStatus.Completed;
        CompletedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        LastError = null;
    }

    public void MarkSkippedCommittedReference(DateTime nowUtc, string details)
    {
        AttemptCount++;
        Status = VaultCleanupStatus.SkippedCommittedReference;
        CompletedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        LastError = string.IsNullOrWhiteSpace(details) ? "Reference still active in committed metadata." : details.Trim()[..Math.Min(details.Trim().Length, 500)];
    }

    public void RecordFailure(DateTime nowUtc, string redactedError)
    {
        AttemptCount++;
        Status = VaultCleanupStatus.FailedRetryable;
        var backoffSeconds = Math.Min(3600, Math.Max(5, (int)(15 * Math.Pow(2, Math.Min(8, AttemptCount - 1)))));
        NextAttemptAtUtc = DateTime.SpecifyKind(nowUtc.AddSeconds(backoffSeconds), DateTimeKind.Utc);
        LastError = string.IsNullOrWhiteSpace(redactedError) ? "Vault cleanup failed." : redactedError.Trim()[..Math.Min(redactedError.Trim().Length, 500)];
    }
}
