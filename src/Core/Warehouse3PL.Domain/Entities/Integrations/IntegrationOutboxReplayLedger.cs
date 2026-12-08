using Warehouse3PL.Domain.Common;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Domain.Entities.Integrations;

/// <summary>
/// MDM-5.1 R05: Append-only durable ledger of every manual replay key used on an outbox event.
/// Prevents reuse of historical replay idempotency keys across subsequent DLQ cycles.
/// </summary>
public class IntegrationOutboxReplayLedger : BaseEntity<Guid>
{
    public Guid OutboxEventId { get; private set; }
    public Guid IntegrationConnectionId { get; private set; }
    public string ReplayIdempotencyKey { get; private set; } = string.Empty;
    public int ReplaySequenceNumber { get; private set; }
    public Guid? ActorUserId { get; private set; }
    public string? Reason { get; private set; }
    public DateTime RecordedAtUtc { get; private set; }

    public virtual IntegrationOutboxEvent OutboxEvent { get; private set; } = null!;

    private IntegrationOutboxReplayLedger() { }

    public static IntegrationOutboxReplayLedger Create(
        Guid outboxEventId,
        Guid integrationConnectionId,
        string replayIdempotencyKey,
        int replaySequenceNumber,
        Guid? actorUserId,
        string? reason,
        DateTime recordedAtUtc)
    {
        if (outboxEventId == Guid.Empty)
            throw new ValidationException(nameof(outboxEventId), "OutboxEventId is required.");
        if (integrationConnectionId == Guid.Empty)
            throw new ValidationException(nameof(integrationConnectionId), "IntegrationConnectionId is required.");
        if (string.IsNullOrWhiteSpace(replayIdempotencyKey))
            throw new ValidationException(nameof(replayIdempotencyKey), "ReplayIdempotencyKey is required.");

        return new IntegrationOutboxReplayLedger
        {
            Id = Guid.NewGuid(),
            OutboxEventId = outboxEventId,
            IntegrationConnectionId = integrationConnectionId,
            ReplayIdempotencyKey = replayIdempotencyKey.Trim(),
            ReplaySequenceNumber = replaySequenceNumber,
            ActorUserId = actorUserId,
            Reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim()[..Math.Min(reason.Trim().Length, 500)],
            RecordedAtUtc = DateTime.SpecifyKind(recordedAtUtc, DateTimeKind.Utc)
        };
    }
}
