using System.Security.Cryptography;
using System.Text;
using Warehouse3PL.Domain.Common;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Domain.Entities.Integrations;

/// <summary>
/// MDM-5.1D: Durable transactional integration outbox event with SHA-256 payload integrity,
/// lease-based concurrent claiming, bounded exponential retry, and DLQ lifecycle.
/// Delivery semantics: at-least-once with stable IdempotencyKey propagation.
/// </summary>
public class IntegrationOutboxEvent : AuditableEntity<Guid>
{
    public Guid IntegrationConnectionId { get; private set; }
    public Guid? ClientId { get; private set; }
    public Guid? FacilityId { get; private set; }

    public string EventKey { get; private set; } = string.Empty;
    public string IdempotencyKey { get; private set; } = string.Empty;
    public string EventType { get; private set; } = string.Empty;
    public int PayloadVersion { get; private set; } = 1;
    public string PayloadJson { get; private set; } = "{}";
    public string PayloadHashSha256 { get; private set; } = string.Empty;

    public IntegrationOutboxStatus Status { get; private set; } = IntegrationOutboxStatus.Pending;
    public int AttemptCount { get; private set; }
    public int MaxAttempts { get; private set; } = 5;
    public DateTime NextAttemptAtUtc { get; private set; }
    public string? LeaseOwner { get; private set; }
    public DateTime? LeaseExpiresAtUtc { get; private set; }
    public Guid? LeaseFencingToken { get; private set; }

    public string? LastErrorCode { get; private set; }
    public string? LastErrorMessage { get; private set; }
    public DateTime? ProcessedAtUtc { get; private set; }
    public DateTime? DeadLetteredAtUtc { get; private set; }
    public int ReplayCount { get; private set; }
    public string? LastReplayIdempotencyKey { get; private set; }
    public int ConfigRevision { get; private set; } = 1;

    public virtual IntegrationConnection IntegrationConnection { get; private set; } = null!;
    public virtual ICollection<IntegrationOutboxAuditLog> AuditLogs { get; private set; } = new List<IntegrationOutboxAuditLog>();

    private IntegrationOutboxEvent() { }

    public static string ComputePayloadSha256(string payloadJson)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(payloadJson ?? string.Empty));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    public static IntegrationOutboxEvent Create(
        Guid integrationConnectionId,
        Guid? clientId,
        Guid? facilityId,
        string eventType,
        string idempotencyKey,
        string payloadJson,
        int payloadVersion = 1,
        int maxAttempts = 5,
        string? eventKey = null,
        DateTime? nowUtc = null)
    {
        if (integrationConnectionId == Guid.Empty)
            throw new ValidationException(nameof(integrationConnectionId), "IntegrationConnectionId is required.");
        if (string.IsNullOrWhiteSpace(eventType))
            throw new ValidationException(nameof(eventType), "EventType is required.");
        if (string.IsNullOrWhiteSpace(idempotencyKey))
            throw new ValidationException(nameof(idempotencyKey), "IdempotencyKey is required.");
        if (string.IsNullOrWhiteSpace(payloadJson))
            throw new ValidationException(nameof(payloadJson), "PayloadJson is required.");
        if (payloadVersion < 1)
            throw new ValidationException(nameof(payloadVersion), "PayloadVersion must be >= 1.");
        if (maxAttempts is < 1 or > 20)
            throw new ValidationException(nameof(maxAttempts), "MaxAttempts must be between 1 and 20.");

        var ts = DateTime.SpecifyKind(nowUtc ?? DateTime.UtcNow, DateTimeKind.Utc);
        var trimmedPayload = payloadJson.Trim();

        return new IntegrationOutboxEvent
        {
            Id = Guid.NewGuid(),
            IntegrationConnectionId = integrationConnectionId,
            ClientId = clientId,
            FacilityId = facilityId,
            EventKey = string.IsNullOrWhiteSpace(eventKey) ? $"EVT-{Guid.NewGuid():N}"[..24].ToUpperInvariant() : eventKey.Trim(),
            IdempotencyKey = idempotencyKey.Trim(),
            EventType = eventType.Trim(),
            PayloadVersion = payloadVersion,
            PayloadJson = trimmedPayload,
            PayloadHashSha256 = ComputePayloadSha256(trimmedPayload),
            Status = IntegrationOutboxStatus.Pending,
            AttemptCount = 0,
            MaxAttempts = maxAttempts,
            NextAttemptAtUtc = ts,
            ConfigRevision = 1
        };
    }

    public bool VerifyPayloadIntegrity()
        => string.Equals(ComputePayloadSha256(PayloadJson), PayloadHashSha256, StringComparison.OrdinalIgnoreCase);

    public void Claim(string workerId, DateTime nowUtc, TimeSpan leaseDuration, Guid? fencingToken = null)
    {
        if (string.IsNullOrWhiteSpace(workerId))
            throw new ValidationException(nameof(workerId), "WorkerId is required.");
        if (AttemptCount >= MaxAttempts)
            throw new InvalidDomainStateException($"Outbox event '{EventKey}' has exhausted its retry budget ({AttemptCount}/{MaxAttempts}).");
        Status = IntegrationOutboxStatus.Processing;
        LeaseOwner = workerId.Trim();
        LeaseExpiresAtUtc = DateTime.SpecifyKind(nowUtc.Add(leaseDuration), DateTimeKind.Utc);
        LeaseFencingToken = fencingToken ?? Guid.NewGuid();
        AttemptCount++;
        ConfigRevision++;
    }

    public bool HasValidLease(string workerId, Guid fencingToken, DateTime nowUtc)
        => Status == IntegrationOutboxStatus.Processing
           && string.Equals(LeaseOwner, workerId?.Trim(), StringComparison.Ordinal)
           && LeaseFencingToken.HasValue
           && LeaseFencingToken.Value == fencingToken
           && LeaseExpiresAtUtc.HasValue
           && LeaseExpiresAtUtc.Value > nowUtc;

    public void MarkSucceeded(DateTime nowUtc)
    {
        Status = IntegrationOutboxStatus.Succeeded;
        ProcessedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        LeaseOwner = null;
        LeaseExpiresAtUtc = null;
        LeaseFencingToken = null;
        LastErrorCode = null;
        LastErrorMessage = null;
        ConfigRevision++;
    }

    public void RecordTransientFailure(DateTime nowUtc, int baseBackoffSeconds, string errorCode, string redactedMessage)
    {
        LeaseOwner = null;
        LeaseExpiresAtUtc = null;
        LeaseFencingToken = null;
        LastErrorCode = Truncate(errorCode, 80);
        LastErrorMessage = Truncate(redactedMessage, 1000);

        if (AttemptCount >= MaxAttempts)
        {
            Status = IntegrationOutboxStatus.DeadLettered;
            DeadLetteredAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        }
        else
        {
            Status = IntegrationOutboxStatus.FailedRetryable;
            var multiplier = Math.Pow(2, Math.Max(0, AttemptCount - 1));
            var delaySeconds = Math.Min(3600, Math.Max(1, (int)(baseBackoffSeconds * multiplier)));
            NextAttemptAtUtc = DateTime.SpecifyKind(nowUtc.AddSeconds(delaySeconds), DateTimeKind.Utc);
        }

        ConfigRevision++;
    }

    public void MarkDeadLettered(DateTime nowUtc, string errorCode, string redactedMessage)
    {
        Status = IntegrationOutboxStatus.DeadLettered;
        DeadLetteredAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        LeaseOwner = null;
        LeaseExpiresAtUtc = null;
        LeaseFencingToken = null;
        LastErrorCode = Truncate(errorCode, 80);
        LastErrorMessage = Truncate(redactedMessage, 1000);
        ConfigRevision++;
    }

    public void PrepareManualReplay(DateTime nowUtc, string replayIdempotencyKey, int additionalAttempts = 3)
    {
        if (Status != IntegrationOutboxStatus.DeadLettered && Status != IntegrationOutboxStatus.FailedRetryable)
            throw new InvalidDomainStateException($"Only DeadLettered or FailedRetryable events may be replayed (current status: '{Status}').");
        if (string.IsNullOrWhiteSpace(replayIdempotencyKey))
            throw new ValidationException(nameof(replayIdempotencyKey), "ReplayIdempotencyKey is required.");
        if (AttemptCount >= 20)
            throw new InvalidDomainStateException("Outbox event has reached the maximum lifetime attempt ceiling (20) and cannot be replayed further.");

        Status = IntegrationOutboxStatus.Pending;
        NextAttemptAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        LeaseOwner = null;
        LeaseExpiresAtUtc = null;
        LeaseFencingToken = null;
        DeadLetteredAtUtc = null;
        ReplayCount++;
        LastReplayIdempotencyKey = replayIdempotencyKey.Trim();
        MaxAttempts = Math.Min(20, Math.Max(MaxAttempts, AttemptCount + Math.Clamp(additionalAttempts, 1, 10)));
        ConfigRevision++;
    }

    public void Cancel(string reason)
    {
        if (Status == IntegrationOutboxStatus.Succeeded)
            throw new InvalidDomainStateException("Cannot cancel an already succeeded integration outbox event.");
        Status = IntegrationOutboxStatus.Cancelled;
        LeaseOwner = null;
        LeaseExpiresAtUtc = null;
        LeaseFencingToken = null;
        LastErrorCode = "CANCELLED";
        LastErrorMessage = Truncate(reason, 1000);
        ConfigRevision++;
    }

    /// <summary>
    /// T02-R01: Durably resolves an ambiguous statutory submission on an inactive (Suspended/Retired)
    /// connection as ConfirmedNotAccepted without scheduling retransmission through that connection.
    /// </summary>
    public void ResolveAmbiguityAsReconciledNotAccepted(DateTime nowUtc, string replayIdempotencyKey, string summary)
    {
        if (Status != IntegrationOutboxStatus.DeadLettered && Status != IntegrationOutboxStatus.FailedRetryable)
            throw new InvalidDomainStateException($"Cannot resolve ambiguity from status '{Status}'.");
        if (string.IsNullOrWhiteSpace(replayIdempotencyKey))
            throw new ValidationException(nameof(replayIdempotencyKey), "ReplayIdempotencyKey is required.");

        Status = IntegrationOutboxStatus.Cancelled;
        LeaseOwner = null;
        LeaseExpiresAtUtc = null;
        LeaseFencingToken = null;
        LastErrorCode = "STATUTORY_RECONCILED_NOT_ACCEPTED";
        LastErrorMessage = Truncate(summary, 1000);
        LastReplayIdempotencyKey = replayIdempotencyKey.Trim();
        ReplayCount++;
        ProcessedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        ConfigRevision++;
    }

    /// <summary>
    /// C02-R01: Safely releases a claimed-but-undispatched lease when the initiating Staff caller's
    /// authorization is revoked mid-batch, without consuming an external delivery attempt or marking success.
    /// </summary>
    public void ReleaseLeaseAfterAuthorizationRevoked(DateTime nowUtc, string errorCode, string redactedMessage)
    {
        Status = IntegrationOutboxStatus.FailedRetryable;
        AttemptCount = Math.Max(0, AttemptCount - 1);
        NextAttemptAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        LeaseOwner = null;
        LeaseExpiresAtUtc = null;
        LeaseFencingToken = null;
        LastErrorCode = Truncate(errorCode, 80);
        LastErrorMessage = Truncate(redactedMessage, 1000);
        ConfigRevision++;
    }

    private static string? Truncate(string? value, int maxLen)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var t = value.Trim();
        return t.Length <= maxLen ? t : t[..maxLen];
    }
}
