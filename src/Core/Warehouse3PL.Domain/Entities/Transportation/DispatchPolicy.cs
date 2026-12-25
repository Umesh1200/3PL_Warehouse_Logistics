using Warehouse3PL.Domain.Common;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Domain.Entities.Transportation;

/// <summary>
/// Configurable dispatch governance and conditional Nepal VCTS policy master (MDM-4.2).
/// </summary>
public class DispatchPolicy : AuditableEntity<Guid>, ISoftDeletable
{
    public string PolicyCode { get; private set; } = string.Empty;
    public string Name { get; private set; } = string.Empty;
    public string? CountryCode { get; private set; }
    public Guid? FacilityId { get; private set; }
    public Guid? ClientId { get; private set; }
    public Guid? CarrierMasterId { get; private set; }

    public bool RequireDriverProfile { get; private set; }
    public bool RequireVehicleAssignment { get; private set; }
    public bool EnforceVehicleCapacity { get; private set; } = true;
    public bool RequireBillOfLadingBeforeDispatch { get; private set; } = true;
    public bool RequireCustodyAcknowledgment { get; private set; }

    // Conditional VCTS rules (pre-connector readiness; no external DRI submission)
    public bool EnableConditionalVcts { get; private set; }
    public bool BlockDispatchOnMissingVctsData { get; private set; }
    public decimal? VctsConsignmentThresholdAmount { get; private set; }

    public DateTime EffectiveFromUtc { get; private set; }
    public DateTime? EffectiveToUtc { get; private set; }

    public DispatchPolicyStatus Status { get; private set; } = DispatchPolicyStatus.Draft;
    public bool IsActive { get; private set; }
    public int Version { get; private set; } = 1;
    public long ConfigRevision { get; private set; } = 1;
    public string? Notes { get; private set; }

    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }
    public Guid? DeletedBy { get; set; }

    public Facility? Facility { get; set; }
    public Client? Client { get; set; }
    public CarrierMaster? CarrierMaster { get; set; }

    private DispatchPolicy()
    {
        Id = Guid.NewGuid();
    }

    public static DispatchPolicy Create(
        string policyCode,
        string name,
        string? countryCode = null,
        Guid? facilityId = null,
        Guid? clientId = null,
        Guid? carrierMasterId = null,
        bool requireDriverProfile = false,
        bool requireVehicleAssignment = false,
        bool enforceVehicleCapacity = true,
        bool requireBillOfLadingBeforeDispatch = true,
        bool requireCustodyAcknowledgment = false,
        bool enableConditionalVcts = false,
        bool blockDispatchOnMissingVctsData = false,
        decimal? vctsConsignmentThresholdAmount = null,
        DateTime? effectiveFromUtc = null,
        DateTime? effectiveToUtc = null,
        string? notes = null)
    {
        if (string.IsNullOrWhiteSpace(policyCode))
            throw new ValidationException(nameof(policyCode), "PolicyCode is required.");
        if (string.IsNullOrWhiteSpace(name))
            throw new ValidationException(nameof(name), "Name is required.");
        if (vctsConsignmentThresholdAmount.HasValue && vctsConsignmentThresholdAmount.Value < 0m)
            throw new ValidationException(nameof(vctsConsignmentThresholdAmount), "VctsConsignmentThresholdAmount cannot be negative.");

        var effFrom = DateTime.SpecifyKind(effectiveFromUtc ?? DateTime.UtcNow.AddMinutes(-1), DateTimeKind.Utc);
        DateTime? effTo = effectiveToUtc.HasValue ? DateTime.SpecifyKind(effectiveToUtc.Value, DateTimeKind.Utc) : null;
        if (effTo.HasValue && effTo.Value <= effFrom)
            throw new ValidationException(nameof(effectiveToUtc), "EffectiveToUtc must be strictly after EffectiveFromUtc.");

        var normCountry = string.IsNullOrWhiteSpace(countryCode) ? null : countryCode.Trim().ToUpperInvariant();
        if (normCountry != null && (normCountry.Length != 2 || !normCountry.All(char.IsAsciiLetterUpper)))
            throw new ValidationException(nameof(countryCode), "CountryCode must be a 2-letter ISO code.");

        return new DispatchPolicy
        {
            PolicyCode = policyCode.Trim().ToUpperInvariant(),
            Name = name.Trim(),
            CountryCode = normCountry,
            FacilityId = facilityId,
            ClientId = clientId,
            CarrierMasterId = carrierMasterId,
            RequireDriverProfile = requireDriverProfile,
            RequireVehicleAssignment = requireVehicleAssignment,
            EnforceVehicleCapacity = enforceVehicleCapacity,
            RequireBillOfLadingBeforeDispatch = requireBillOfLadingBeforeDispatch,
            RequireCustodyAcknowledgment = requireCustodyAcknowledgment,
            EnableConditionalVcts = enableConditionalVcts,
            BlockDispatchOnMissingVctsData = blockDispatchOnMissingVctsData,
            VctsConsignmentThresholdAmount = vctsConsignmentThresholdAmount,
            EffectiveFromUtc = effFrom,
            EffectiveToUtc = effTo,
            Status = DispatchPolicyStatus.Draft,
            IsActive = false,
            Version = 1,
            ConfigRevision = 1,
            Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim()
        };
    }

    public void Update(
        string name,
        bool requireDriverProfile,
        bool requireVehicleAssignment,
        bool enforceVehicleCapacity,
        bool requireBillOfLadingBeforeDispatch,
        bool requireCustodyAcknowledgment,
        bool enableConditionalVcts,
        bool blockDispatchOnMissingVctsData,
        decimal? vctsConsignmentThresholdAmount,
        DateTime effectiveFromUtc,
        DateTime? effectiveToUtc,
        string? notes)
    {
        if (Status == DispatchPolicyStatus.Archived)
            throw new InvalidDomainStateException($"Archived dispatch policy '{PolicyCode}' cannot be modified.");
        if (string.IsNullOrWhiteSpace(name))
            throw new ValidationException(nameof(name), "Name is required.");
        if (vctsConsignmentThresholdAmount.HasValue && vctsConsignmentThresholdAmount.Value < 0m)
            throw new ValidationException(nameof(vctsConsignmentThresholdAmount), "VctsConsignmentThresholdAmount cannot be negative.");

        var effFrom = DateTime.SpecifyKind(effectiveFromUtc, DateTimeKind.Utc);
        DateTime? effTo = effectiveToUtc.HasValue ? DateTime.SpecifyKind(effectiveToUtc.Value, DateTimeKind.Utc) : null;
        if (effTo.HasValue && effTo.Value <= effFrom)
            throw new ValidationException(nameof(effectiveToUtc), "EffectiveToUtc must be strictly after EffectiveFromUtc.");

        Name = name.Trim();
        RequireDriverProfile = requireDriverProfile;
        RequireVehicleAssignment = requireVehicleAssignment;
        EnforceVehicleCapacity = enforceVehicleCapacity;
        RequireBillOfLadingBeforeDispatch = requireBillOfLadingBeforeDispatch;
        RequireCustodyAcknowledgment = requireCustodyAcknowledgment;
        EnableConditionalVcts = enableConditionalVcts;
        BlockDispatchOnMissingVctsData = blockDispatchOnMissingVctsData;
        VctsConsignmentThresholdAmount = vctsConsignmentThresholdAmount;
        EffectiveFromUtc = effFrom;
        EffectiveToUtc = effTo;
        Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        Version++;
        ConfigRevision++;
    }

    public void Activate()
    {
        if (Status == DispatchPolicyStatus.Archived)
            throw new InvalidDomainStateException($"Archived dispatch policy '{PolicyCode}' cannot be activated.");
        Status = DispatchPolicyStatus.Active;
        IsActive = true;
        ConfigRevision++;
    }

    public void Archive()
    {
        Status = DispatchPolicyStatus.Archived;
        IsActive = false;
        ConfigRevision++;
    }
}
