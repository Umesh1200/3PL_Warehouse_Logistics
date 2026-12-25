using Warehouse3PL.Domain.Common;
using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Domain.Entities.Integrations;

/// <summary>
/// MDM-5.1D: Immutable append-only audit log for outbox processing, lease recovery,
/// DLQ transition, and authorized manual replay.
/// </summary>
public class IntegrationOutboxAuditLog : BaseEntity<Guid>
{
    public Guid OutboxEventId { get; private set; }
    public Guid IntegrationConnectionId { get; private set; }
    public IntegrationOutboxAuditAction Action { get; private set; }
    public int AttemptNumber { get; private set; }
    public Guid? ActorUserId { get; private set; }
    public string? WorkerId { get; private set; }
    public string? ErrorCode { get; private set; }
    public string? Details { get; private set; }
    public DateTime OccurredAtUtc { get; private set; }

    public virtual IntegrationOutboxEvent OutboxEvent { get; private set; } = null!;

    private IntegrationOutboxAuditLog() { }

    public static IntegrationOutboxAuditLog Create(
        Guid outboxEventId,
        Guid integrationConnectionId,
        IntegrationOutboxAuditAction action,
        int attemptNumber,
        Guid? actorUserId = null,
        string? workerId = null,
        string? errorCode = null,
        string? details = null,
        DateTime? occurredAtUtc = null)
    {
        return new IntegrationOutboxAuditLog
        {
            Id = Guid.NewGuid(),
            OutboxEventId = outboxEventId,
            IntegrationConnectionId = integrationConnectionId,
            Action = action,
            AttemptNumber = attemptNumber,
            ActorUserId = actorUserId,
            WorkerId = string.IsNullOrWhiteSpace(workerId) ? null : workerId.Trim(),
            ErrorCode = string.IsNullOrWhiteSpace(errorCode) ? null : errorCode.Trim(),
            Details = string.IsNullOrWhiteSpace(details) ? null : details.Trim(),
            OccurredAtUtc = DateTime.SpecifyKind(occurredAtUtc ?? DateTime.UtcNow, DateTimeKind.Utc)
        };
    }
}
