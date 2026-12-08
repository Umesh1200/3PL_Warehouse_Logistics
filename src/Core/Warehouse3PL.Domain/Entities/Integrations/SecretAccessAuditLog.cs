using Warehouse3PL.Domain.Common;
using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Domain.Entities.Integrations;

/// <summary>
/// MDM-5.1B (D4): Immutable append-only audit trail for every credential creation, read,
/// rotation, promotion, verification, revocation, and denied access attempt.
/// Never stores plaintext secret values.
/// </summary>
public class SecretAccessAuditLog : BaseEntity<Guid>
{
    public Guid? VaultedCredentialId { get; private set; }
    public Guid IntegrationConnectionId { get; private set; }
    public Guid? ClientId { get; private set; }
    public Guid? FacilityId { get; private set; }
    public SecretAccessAction Action { get; private set; }
    public int? SecretVersion { get; private set; }
    public Guid? ActorUserId { get; private set; }
    public string? ActorUserType { get; private set; }
    public string? CorrelationId { get; private set; }
    public string Outcome { get; private set; } = "Success";
    public string? Details { get; private set; }
    public DateTime OccurredAtUtc { get; private set; }

    private SecretAccessAuditLog() { }

    public static SecretAccessAuditLog Create(
        Guid integrationConnectionId,
        Guid? vaultedCredentialId,
        Guid? clientId,
        Guid? facilityId,
        SecretAccessAction action,
        int? secretVersion,
        Guid? actorUserId,
        string? actorUserType,
        string outcome,
        string? details = null,
        string? correlationId = null,
        DateTime? occurredAtUtc = null)
    {
        return new SecretAccessAuditLog
        {
            Id = Guid.NewGuid(),
            IntegrationConnectionId = integrationConnectionId,
            VaultedCredentialId = vaultedCredentialId,
            ClientId = clientId,
            FacilityId = facilityId,
            Action = action,
            SecretVersion = secretVersion,
            ActorUserId = actorUserId,
            ActorUserType = string.IsNullOrWhiteSpace(actorUserType) ? null : actorUserType.Trim(),
            CorrelationId = string.IsNullOrWhiteSpace(correlationId) ? null : correlationId.Trim(),
            Outcome = string.IsNullOrWhiteSpace(outcome) ? "Success" : outcome.Trim(),
            Details = string.IsNullOrWhiteSpace(details) ? null : details.Trim(),
            OccurredAtUtc = DateTime.SpecifyKind(occurredAtUtc ?? DateTime.UtcNow, DateTimeKind.Utc)
        };
    }
}
