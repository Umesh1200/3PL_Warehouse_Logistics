using Warehouse3PL.Domain.Common;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Domain.Entities.Transportation;

/// <summary>
/// Authoritative vehicle fleet master with capacity, registration, and lifecycle governance (MDM-4.2).
/// </summary>
public class VehicleFleet : AuditableEntity<Guid>, ISoftDeletable
{
    public string VehicleCode { get; private set; } = string.Empty;
    public string RegistrationNumber { get; private set; } = string.Empty;
    public VehicleType VehicleType { get; private set; }
    public string? MakeModel { get; private set; }

    public Guid? FacilityId { get; private set; }
    public Guid? CarrierMasterId { get; private set; }
    public Guid? DefaultDriverProfileId { get; private set; }

    public decimal MaxWeightCapacityKg { get; private set; }
    public decimal MaxVolumeCapacityCm3 { get; private set; }
    public int? MaxPackageCount { get; private set; }

    public DateTime? RegistrationExpiryUtc { get; private set; }
    public DateTime? InsuranceExpiryUtc { get; private set; }

    public VehicleFleetStatus Status { get; private set; } = VehicleFleetStatus.Draft;
    public bool IsActive { get; private set; }
    public long ConfigRevision { get; private set; } = 1;
    public string? Notes { get; private set; }

    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }
    public Guid? DeletedBy { get; set; }

    public Facility? Facility { get; set; }
    public CarrierMaster? CarrierMaster { get; set; }
    public DriverProfile? DefaultDriverProfile { get; set; }

    private VehicleFleet()
    {
        Id = Guid.NewGuid();
    }

    public static VehicleFleet Create(
        string vehicleCode,
        string registrationNumber,
        VehicleType vehicleType,
        decimal maxWeightCapacityKg,
        decimal maxVolumeCapacityCm3,
        int? maxPackageCount = null,
        string? makeModel = null,
        Guid? facilityId = null,
        Guid? carrierMasterId = null,
        Guid? defaultDriverProfileId = null,
        DateTime? registrationExpiryUtc = null,
        DateTime? insuranceExpiryUtc = null,
        string? notes = null)
    {
        if (string.IsNullOrWhiteSpace(vehicleCode))
            throw new ValidationException(nameof(vehicleCode), "VehicleCode is required.");
        if (string.IsNullOrWhiteSpace(registrationNumber))
            throw new ValidationException(nameof(registrationNumber), "RegistrationNumber is required.");
        if (maxWeightCapacityKg <= 0m)
            throw new ValidationException(nameof(maxWeightCapacityKg), "MaxWeightCapacityKg must be strictly positive.");
        if (maxVolumeCapacityCm3 <= 0m)
            throw new ValidationException(nameof(maxVolumeCapacityCm3), "MaxVolumeCapacityCm3 must be strictly positive.");
        if (maxPackageCount.HasValue && maxPackageCount.Value <= 0)
            throw new ValidationException(nameof(maxPackageCount), "MaxPackageCount must be strictly positive when specified.");

        return new VehicleFleet
        {
            VehicleCode = vehicleCode.Trim().ToUpperInvariant(),
            RegistrationNumber = registrationNumber.Trim().ToUpperInvariant(),
            VehicleType = vehicleType,
            MakeModel = string.IsNullOrWhiteSpace(makeModel) ? null : makeModel.Trim(),
            FacilityId = facilityId,
            CarrierMasterId = carrierMasterId,
            DefaultDriverProfileId = defaultDriverProfileId,
            MaxWeightCapacityKg = maxWeightCapacityKg,
            MaxVolumeCapacityCm3 = maxVolumeCapacityCm3,
            MaxPackageCount = maxPackageCount,
            RegistrationExpiryUtc = registrationExpiryUtc.HasValue ? DateTime.SpecifyKind(registrationExpiryUtc.Value, DateTimeKind.Utc) : null,
            InsuranceExpiryUtc = insuranceExpiryUtc.HasValue ? DateTime.SpecifyKind(insuranceExpiryUtc.Value, DateTimeKind.Utc) : null,
            Status = VehicleFleetStatus.Draft,
            IsActive = false,
            ConfigRevision = 1,
            Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim()
        };
    }

    public void Update(
        string registrationNumber,
        VehicleType vehicleType,
        decimal maxWeightCapacityKg,
        decimal maxVolumeCapacityCm3,
        int? maxPackageCount,
        string? makeModel,
        Guid? facilityId,
        Guid? carrierMasterId,
        Guid? defaultDriverProfileId,
        DateTime? registrationExpiryUtc,
        DateTime? insuranceExpiryUtc,
        string? notes)
    {
        if (Status == VehicleFleetStatus.Retired)
            throw new InvalidDomainStateException($"Retired vehicle '{VehicleCode}' cannot be modified.");
        if (string.IsNullOrWhiteSpace(registrationNumber))
            throw new ValidationException(nameof(registrationNumber), "RegistrationNumber is required.");
        if (maxWeightCapacityKg <= 0m)
            throw new ValidationException(nameof(maxWeightCapacityKg), "MaxWeightCapacityKg must be strictly positive.");
        if (maxVolumeCapacityCm3 <= 0m)
            throw new ValidationException(nameof(maxVolumeCapacityCm3), "MaxVolumeCapacityCm3 must be strictly positive.");
        if (maxPackageCount.HasValue && maxPackageCount.Value <= 0)
            throw new ValidationException(nameof(maxPackageCount), "MaxPackageCount must be strictly positive.");

        RegistrationNumber = registrationNumber.Trim().ToUpperInvariant();
        VehicleType = vehicleType;
        MaxWeightCapacityKg = maxWeightCapacityKg;
        MaxVolumeCapacityCm3 = maxVolumeCapacityCm3;
        MaxPackageCount = maxPackageCount;
        MakeModel = string.IsNullOrWhiteSpace(makeModel) ? null : makeModel.Trim();
        FacilityId = facilityId;
        CarrierMasterId = carrierMasterId;
        DefaultDriverProfileId = defaultDriverProfileId;
        RegistrationExpiryUtc = registrationExpiryUtc.HasValue ? DateTime.SpecifyKind(registrationExpiryUtc.Value, DateTimeKind.Utc) : null;
        InsuranceExpiryUtc = insuranceExpiryUtc.HasValue ? DateTime.SpecifyKind(insuranceExpiryUtc.Value, DateTimeKind.Utc) : null;
        Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        ConfigRevision++;
    }

    public void Activate(DateTime? asOfUtc = null)
    {
        if (Status == VehicleFleetStatus.Retired)
            throw new InvalidDomainStateException($"Retired vehicle '{VehicleCode}' cannot be activated.");
        var now = asOfUtc ?? DateTime.UtcNow;
        if (RegistrationExpiryUtc.HasValue && RegistrationExpiryUtc.Value <= now)
            throw new InvalidDomainStateException($"Cannot activate vehicle '{VehicleCode}' with expired registration.");
        if (InsuranceExpiryUtc.HasValue && InsuranceExpiryUtc.Value <= now)
            throw new InvalidDomainStateException($"Cannot activate vehicle '{VehicleCode}' with expired insurance.");

        Status = VehicleFleetStatus.Active;
        IsActive = true;
        ConfigRevision++;
    }

    public void SetMaintenance(string? reason = null)
    {
        if (Status == VehicleFleetStatus.Retired)
            throw new InvalidDomainStateException($"Retired vehicle '{VehicleCode}' cannot enter maintenance.");
        Status = VehicleFleetStatus.InMaintenance;
        IsActive = false;
        if (!string.IsNullOrWhiteSpace(reason)) Notes = reason.Trim();
        ConfigRevision++;
    }

    public void Suspend(string? reason = null)
    {
        if (Status == VehicleFleetStatus.Retired)
            throw new InvalidDomainStateException($"Retired vehicle '{VehicleCode}' cannot be suspended.");
        Status = VehicleFleetStatus.Suspended;
        IsActive = false;
        if (!string.IsNullOrWhiteSpace(reason)) Notes = reason.Trim();
        ConfigRevision++;
    }

    public void Retire(string? reason = null)
    {
        Status = VehicleFleetStatus.Retired;
        IsActive = false;
        if (!string.IsNullOrWhiteSpace(reason)) Notes = reason.Trim();
        ConfigRevision++;
    }

    public bool IsEligibleForDispatch(DateTime asOfUtc)
        => !IsDeleted
           && IsActive
           && Status == VehicleFleetStatus.Active
           && (!RegistrationExpiryUtc.HasValue || RegistrationExpiryUtc.Value > asOfUtc)
           && (!InsuranceExpiryUtc.HasValue || InsuranceExpiryUtc.Value > asOfUtc);

    public void ValidateCapacity(decimal weightKg, decimal volumeCm3, int packageCount)
    {
        if (weightKg > MaxWeightCapacityKg)
            throw new DomainException(
                $"Shipment weight {weightKg:0.##} kg exceeds vehicle '{VehicleCode}' capacity of {MaxWeightCapacityKg:0.##} kg.",
                "VEHICLE_WEIGHT_CAPACITY_EXCEEDED");
        if (volumeCm3 > MaxVolumeCapacityCm3)
            throw new DomainException(
                $"Shipment volume {volumeCm3:0.##} cm3 exceeds vehicle '{VehicleCode}' capacity of {MaxVolumeCapacityCm3:0.##} cm3.",
                "VEHICLE_VOLUME_CAPACITY_EXCEEDED");
        if (MaxPackageCount.HasValue && packageCount > MaxPackageCount.Value)
            throw new DomainException(
                $"Shipment package count {packageCount} exceeds vehicle '{VehicleCode}' max package limit of {MaxPackageCount.Value}.",
                "VEHICLE_PACKAGE_CAPACITY_EXCEEDED");
    }
}
