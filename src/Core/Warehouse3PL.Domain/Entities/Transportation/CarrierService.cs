using Warehouse3PL.Domain.Common;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Domain.Entities.Transportation;

/// <summary>
/// Dynamic carrier service offering under a CarrierMaster (MDM-4.1).
/// </summary>
public class CarrierService : AuditableEntity<Guid>, ISoftDeletable
{
    public Guid CarrierMasterId { get; private set; }
    public string ServiceCode { get; private set; } = string.Empty;
    public string ServiceName { get; private set; } = string.Empty;
    public CarrierServiceLevel ServiceLevel { get; private set; } = CarrierServiceLevel.StandardGround;
    public int TransitDaysMin { get; private set; } = 1;
    public int TransitDaysMax { get; private set; } = 3;
    public bool IsGuaranteed { get; private set; }
    public decimal? MaxPackageWeightKg { get; private set; }
    public decimal? MaxPackageLengthCm { get; private set; }
    public string? CutoffTimeLocal { get; private set; }
    public bool IsActive { get; private set; } = true;

    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }
    public Guid? DeletedBy { get; set; }

    public CarrierMaster CarrierMaster { get; set; } = null!;

    protected CarrierService()
    {
        Id = Guid.NewGuid();
    }

    public static CarrierService Create(
        Guid carrierMasterId,
        string serviceCode,
        string serviceName,
        CarrierServiceLevel serviceLevel,
        int transitDaysMin = 1,
        int transitDaysMax = 3,
        bool isGuaranteed = false,
        decimal? maxPackageWeightKg = null,
        decimal? maxPackageLengthCm = null,
        string? cutoffTimeLocal = null,
        bool isActive = true,
        Guid? id = null)
    {
        if (carrierMasterId == Guid.Empty)
            throw new ValidationException(nameof(carrierMasterId), "CarrierMasterId is required.");
        if (string.IsNullOrWhiteSpace(serviceCode))
            throw new ValidationException(nameof(serviceCode), "ServiceCode is required.");
        if (string.IsNullOrWhiteSpace(serviceName))
            throw new ValidationException(nameof(serviceName), "ServiceName is required.");
        if (transitDaysMin < 0)
            throw new ValidationException(nameof(transitDaysMin), "TransitDaysMin cannot be negative.");
        if (transitDaysMax < transitDaysMin)
            throw new ValidationException(nameof(transitDaysMax), "TransitDaysMax cannot be less than TransitDaysMin.");
        if (maxPackageWeightKg.HasValue && maxPackageWeightKg.Value <= 0m)
            throw new ValidationException(nameof(maxPackageWeightKg), "MaxPackageWeightKg must be positive.");
        if (maxPackageLengthCm.HasValue && maxPackageLengthCm.Value <= 0m)
            throw new ValidationException(nameof(maxPackageLengthCm), "MaxPackageLengthCm must be positive.");

        return new CarrierService
        {
            Id = id ?? Guid.NewGuid(),
            CarrierMasterId = carrierMasterId,
            ServiceCode = serviceCode.Trim().ToUpperInvariant(),
            ServiceName = serviceName.Trim(),
            ServiceLevel = serviceLevel,
            TransitDaysMin = transitDaysMin,
            TransitDaysMax = transitDaysMax,
            IsGuaranteed = isGuaranteed,
            MaxPackageWeightKg = maxPackageWeightKg,
            MaxPackageLengthCm = maxPackageLengthCm,
            CutoffTimeLocal = string.IsNullOrWhiteSpace(cutoffTimeLocal) ? null : cutoffTimeLocal.Trim(),
            IsActive = isActive
        };
    }

    public void Update(
        string serviceName,
        CarrierServiceLevel serviceLevel,
        int transitDaysMin,
        int transitDaysMax,
        bool isGuaranteed,
        decimal? maxPackageWeightKg,
        decimal? maxPackageLengthCm,
        string? cutoffTimeLocal)
    {
        if (string.IsNullOrWhiteSpace(serviceName))
            throw new ValidationException(nameof(serviceName), "ServiceName is required.");
        if (transitDaysMin < 0)
            throw new ValidationException(nameof(transitDaysMin), "TransitDaysMin cannot be negative.");
        if (transitDaysMax < transitDaysMin)
            throw new ValidationException(nameof(transitDaysMax), "TransitDaysMax cannot be less than TransitDaysMin.");
        if (maxPackageWeightKg.HasValue && maxPackageWeightKg.Value <= 0m)
            throw new ValidationException(nameof(maxPackageWeightKg), "MaxPackageWeightKg must be positive.");
        if (maxPackageLengthCm.HasValue && maxPackageLengthCm.Value <= 0m)
            throw new ValidationException(nameof(maxPackageLengthCm), "MaxPackageLengthCm must be positive.");

        ServiceName = serviceName.Trim();
        ServiceLevel = serviceLevel;
        TransitDaysMin = transitDaysMin;
        TransitDaysMax = transitDaysMax;
        IsGuaranteed = isGuaranteed;
        MaxPackageWeightKg = maxPackageWeightKg;
        MaxPackageLengthCm = maxPackageLengthCm;
        CutoffTimeLocal = string.IsNullOrWhiteSpace(cutoffTimeLocal) ? null : cutoffTimeLocal.Trim();
    }

    public void SetActive(bool isActive) => IsActive = isActive;
}
