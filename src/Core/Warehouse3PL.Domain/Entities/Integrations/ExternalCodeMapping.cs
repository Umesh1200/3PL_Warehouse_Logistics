using Warehouse3PL.Domain.Common;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Domain.Entities.Integrations;

/// <summary>
/// MDM-5.1C: Connection-scoped external code mapping between internal WMS identifiers
/// and external provider/ERP/courier/statutory codes with directionality and effective windows.
/// </summary>
public class ExternalCodeMapping : AuditableEntity<Guid>, ISoftDeletable
{
    public Guid IntegrationConnectionId { get; private set; }
    public ExternalMappingNamespace Namespace { get; private set; }
    public string InternalEntityType { get; private set; } = string.Empty;
    public string InternalCode { get; private set; } = string.Empty;
    public string ExternalCode { get; private set; } = string.Empty;
    public MappingDirection Direction { get; private set; } = MappingDirection.Bidirectional;

    public DateTime EffectiveFromUtc { get; private set; }
    public DateTime? EffectiveToUtc { get; private set; }
    public ExternalMappingStatus Status { get; private set; } = ExternalMappingStatus.Active;
    public bool IsActive { get; private set; } = true;
    public int ConfigRevision { get; private set; } = 1;
    public string? Notes { get; private set; }

    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }
    public Guid? DeletedBy { get; set; }

    public virtual IntegrationConnection IntegrationConnection { get; private set; } = null!;

    private ExternalCodeMapping() { }

    public static ExternalCodeMapping Create(
        Guid integrationConnectionId,
        ExternalMappingNamespace @namespace,
        string internalEntityType,
        string internalCode,
        string externalCode,
        MappingDirection direction = MappingDirection.Bidirectional,
        DateTime? effectiveFromUtc = null,
        DateTime? effectiveToUtc = null,
        string? notes = null)
    {
        if (integrationConnectionId == Guid.Empty)
            throw new ValidationException(nameof(integrationConnectionId), "IntegrationConnectionId is required.");
        if (string.IsNullOrWhiteSpace(internalEntityType))
            throw new ValidationException(nameof(internalEntityType), "InternalEntityType is required.");
        if (string.IsNullOrWhiteSpace(internalCode))
            throw new ValidationException(nameof(internalCode), "InternalCode is required.");
        if (string.IsNullOrWhiteSpace(externalCode))
            throw new ValidationException(nameof(externalCode), "ExternalCode is required.");

        var effFrom = DateTime.SpecifyKind(effectiveFromUtc ?? DateTime.UtcNow, DateTimeKind.Utc);
        DateTime? effTo = effectiveToUtc.HasValue ? DateTime.SpecifyKind(effectiveToUtc.Value, DateTimeKind.Utc) : null;
        if (effTo.HasValue && effTo.Value <= effFrom)
            throw new ValidationException(nameof(effectiveToUtc), "EffectiveToUtc must be strictly after EffectiveFromUtc.");

        return new ExternalCodeMapping
        {
            Id = Guid.NewGuid(),
            IntegrationConnectionId = integrationConnectionId,
            Namespace = @namespace,
            InternalEntityType = internalEntityType.Trim(),
            InternalCode = internalCode.Trim(),
            ExternalCode = externalCode.Trim(),
            Direction = direction,
            EffectiveFromUtc = effFrom,
            EffectiveToUtc = effTo,
            Status = ExternalMappingStatus.Active,
            IsActive = true,
            ConfigRevision = 1,
            Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim()
        };
    }

    public void Update(
        string internalCode,
        string externalCode,
        MappingDirection direction,
        DateTime effectiveFromUtc,
        DateTime? effectiveToUtc,
        string? notes)
    {
        if (Status == ExternalMappingStatus.Deprecated)
            throw new InvalidDomainStateException("Deprecated external code mappings cannot be modified.");
        if (string.IsNullOrWhiteSpace(internalCode))
            throw new ValidationException(nameof(internalCode), "InternalCode is required.");
        if (string.IsNullOrWhiteSpace(externalCode))
            throw new ValidationException(nameof(externalCode), "ExternalCode is required.");

        var effFrom = DateTime.SpecifyKind(effectiveFromUtc, DateTimeKind.Utc);
        DateTime? effTo = effectiveToUtc.HasValue ? DateTime.SpecifyKind(effectiveToUtc.Value, DateTimeKind.Utc) : null;
        if (effTo.HasValue && effTo.Value <= effFrom)
            throw new ValidationException(nameof(effectiveToUtc), "EffectiveToUtc must be strictly after EffectiveFromUtc.");

        InternalCode = internalCode.Trim();
        ExternalCode = externalCode.Trim();
        Direction = direction;
        EffectiveFromUtc = effFrom;
        EffectiveToUtc = effTo;
        Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        ConfigRevision++;
    }

    public void Activate()
    {
        if (Status == ExternalMappingStatus.Deprecated)
            throw new InvalidDomainStateException("Deprecated external code mappings cannot be re-activated.");
        Status = ExternalMappingStatus.Active;
        IsActive = true;
        ConfigRevision++;
    }

    public void Deactivate(string? notes = null)
    {
        if (Status == ExternalMappingStatus.Deprecated) return;
        Status = ExternalMappingStatus.Inactive;
        IsActive = false;
        if (!string.IsNullOrWhiteSpace(notes)) Notes = notes.Trim();
        ConfigRevision++;
    }

    public void Deprecate(string? notes = null)
    {
        Status = ExternalMappingStatus.Deprecated;
        IsActive = false;
        if (!string.IsNullOrWhiteSpace(notes)) Notes = notes.Trim();
        ConfigRevision++;
    }

    public bool IsEffectiveAt(DateTime asOfUtc)
        => !IsDeleted
           && IsActive
           && Status == ExternalMappingStatus.Active
           && EffectiveFromUtc <= asOfUtc
           && (!EffectiveToUtc.HasValue || EffectiveToUtc.Value > asOfUtc);
}
