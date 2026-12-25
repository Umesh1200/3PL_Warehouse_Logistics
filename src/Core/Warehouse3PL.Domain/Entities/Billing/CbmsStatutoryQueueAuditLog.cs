using Warehouse3PL.Domain.Common;
using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Domain.Entities.Billing;

/// <summary>
/// Immutable lifecycle audit history record for a CBMS statutory queue entry.
/// </summary>
public class CbmsStatutoryQueueAuditLog : AuditableEntity<Guid>, ITenantEntity
{
    public Guid QueueEntryId { get; set; }
    public Guid ClientId { get; set; }
    public CbmsQueueStatus? FromStatus { get; set; }
    public CbmsQueueStatus ToStatus { get; set; }
    public string Action { get; set; } = string.Empty;
    public string? Reason { get; set; }
    public Guid ActorUserId { get; set; }
    public DateTime OccurredAtUtc { get; set; }

    public CbmsStatutoryQueueEntry QueueEntry { get; set; } = null!;

    public CbmsStatutoryQueueAuditLog()
    {
        Id = Guid.NewGuid();
    }

    public static CbmsStatutoryQueueAuditLog Create(
        Guid queueEntryId,
        Guid clientId,
        CbmsQueueStatus? fromStatus,
        CbmsQueueStatus toStatus,
        string action,
        string? reason,
        Guid actorUserId,
        DateTime occurredAtUtc)
    {
        return new CbmsStatutoryQueueAuditLog
        {
            Id = Guid.NewGuid(),
            QueueEntryId = queueEntryId,
            ClientId = clientId,
            FromStatus = fromStatus,
            ToStatus = toStatus,
            Action = action.Trim(),
            Reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim(),
            ActorUserId = actorUserId,
            OccurredAtUtc = occurredAtUtc
        };
    }
}
