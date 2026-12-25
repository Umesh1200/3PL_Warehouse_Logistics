using Warehouse3PL.Domain.Common;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Domain.Entities.Integrations;

/// <summary>
/// MDM-5.1B (D4): Vaulted credential metadata with opaque KMS/Secrets Manager reference,
/// masked last-4 preview, secret version tracking, and Primary/Secondary dual-secret overlap.
/// Plaintext secret values are NEVER persisted in this entity.
/// </summary>
public class VaultedCredential : AuditableEntity<Guid>, ISoftDeletable
{
    public Guid IntegrationConnectionId { get; private set; }
    public string CredentialName { get; private set; } = string.Empty;
    public CredentialSecretSlot Slot { get; private set; } = CredentialSecretSlot.Primary;
    public int SecretVersion { get; private set; } = 1;
    public CredentialVaultProvider VaultProvider { get; private set; }
    public string OpaqueSecretReference { get; private set; } = string.Empty;
    public string MaskedPreview { get; private set; } = "****";

    public VaultedCredentialStatus Status { get; private set; } = VaultedCredentialStatus.Active;
    public DateTime ActivatedAtUtc { get; private set; }
    public DateTime? OverlapExpiresAtUtc { get; private set; }
    public DateTime? ExpiresAtUtc { get; private set; }
    public DateTime? RevokedAtUtc { get; private set; }
    public string? RevocationReason { get; private set; }
    public Guid? OperationId { get; private set; }
    public int ConfigRevision { get; private set; } = 1;

    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }
    public Guid? DeletedBy { get; set; }

    public virtual IntegrationConnection IntegrationConnection { get; private set; } = null!;

    private VaultedCredential() { }

    public static VaultedCredential Create(
        Guid integrationConnectionId,
        string credentialName,
        int secretVersion,
        CredentialVaultProvider vaultProvider,
        string opaqueSecretReference,
        string maskedPreview,
        DateTime activatedAtUtc,
        DateTime? expiresAtUtc = null,
        Guid? operationId = null)
    {
        if (integrationConnectionId == Guid.Empty)
            throw new ValidationException(nameof(integrationConnectionId), "IntegrationConnectionId is required.");
        if (string.IsNullOrWhiteSpace(credentialName))
            throw new ValidationException(nameof(credentialName), "CredentialName is required.");
        if (secretVersion < 1)
            throw new ValidationException(nameof(secretVersion), "SecretVersion must be >= 1.");
        if (string.IsNullOrWhiteSpace(opaqueSecretReference))
            throw new ValidationException(nameof(opaqueSecretReference), "OpaqueSecretReference is required.");
        if (expiresAtUtc.HasValue && expiresAtUtc.Value <= activatedAtUtc)
            throw new ValidationException(nameof(expiresAtUtc), "ExpiresAtUtc must be in the future.");

        return new VaultedCredential
        {
            Id = Guid.NewGuid(),
            IntegrationConnectionId = integrationConnectionId,
            CredentialName = credentialName.Trim().ToUpperInvariant(),
            Slot = CredentialSecretSlot.Primary,
            SecretVersion = secretVersion,
            VaultProvider = vaultProvider,
            OpaqueSecretReference = opaqueSecretReference.Trim(),
            MaskedPreview = string.IsNullOrWhiteSpace(maskedPreview) ? "****" : maskedPreview.Trim(),
            Status = VaultedCredentialStatus.Active,
            ActivatedAtUtc = DateTime.SpecifyKind(activatedAtUtc, DateTimeKind.Utc),
            ExpiresAtUtc = expiresAtUtc.HasValue ? DateTime.SpecifyKind(expiresAtUtc.Value, DateTimeKind.Utc) : null,
            OperationId = operationId,
            ConfigRevision = 1
        };
    }

    public static string BuildMaskedPreview(string plaintext)
    {
        if (string.IsNullOrWhiteSpace(plaintext)) return "****";
        var trimmed = plaintext.Trim();
        if (trimmed.Length <= 4) return "****";
        return $"****{trimmed[^4..]}";
    }

    public void DemoteToSecondaryOverlap(DateTime overlapExpiresAtUtc)
    {
        if (Status == VaultedCredentialStatus.Revoked)
            throw new InvalidDomainStateException($"Revoked credential '{CredentialName}' v{SecretVersion} cannot enter overlap.");
        Slot = CredentialSecretSlot.Secondary;
        Status = VaultedCredentialStatus.RotatingOverlap;
        OverlapExpiresAtUtc = DateTime.SpecifyKind(overlapExpiresAtUtc, DateTimeKind.Utc);
        ConfigRevision++;
    }

    public void PromoteToPrimary(DateTime nowUtc)
    {
        if (Status == VaultedCredentialStatus.Revoked || IsExpired(nowUtc))
            throw new InvalidDomainStateException($"Revoked or expired credential '{CredentialName}' v{SecretVersion} cannot be promoted.");
        Slot = CredentialSecretSlot.Primary;
        Status = VaultedCredentialStatus.Active;
        OverlapExpiresAtUtc = null;
        ActivatedAtUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        ConfigRevision++;
    }

    public void MarkExpired()
    {
        if (Status == VaultedCredentialStatus.Revoked) return;
        Status = VaultedCredentialStatus.Expired;
        ConfigRevision++;
    }

    public void Revoke(DateTime revokedAtUtc, string? reason = null)
    {
        if (Status == VaultedCredentialStatus.Revoked) return;
        Status = VaultedCredentialStatus.Revoked;
        RevokedAtUtc = DateTime.SpecifyKind(revokedAtUtc, DateTimeKind.Utc);
        RevocationReason = string.IsNullOrWhiteSpace(reason) ? "Revoked by administrator" : reason.Trim();
        ConfigRevision++;
    }

    public bool IsExpired(DateTime asOfUtc)
    {
        if (ExpiresAtUtc.HasValue && ExpiresAtUtc.Value <= asOfUtc) return true;
        if (Status == VaultedCredentialStatus.RotatingOverlap && OverlapExpiresAtUtc.HasValue && OverlapExpiresAtUtc.Value <= asOfUtc)
            return true;
        return Status == VaultedCredentialStatus.Expired;
    }

    public bool IsUsableForAuthentication(DateTime asOfUtc)
        => !IsDeleted
           && Status is VaultedCredentialStatus.Active or VaultedCredentialStatus.RotatingOverlap
           && !RevokedAtUtc.HasValue
           && !IsExpired(asOfUtc);
}
