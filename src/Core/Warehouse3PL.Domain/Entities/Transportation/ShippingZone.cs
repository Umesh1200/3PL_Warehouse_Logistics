using Warehouse3PL.Domain.Common;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Domain.Entities.Transportation;

/// <summary>
/// Geographic shipping zone for deterministic carrier routing and rate resolution (MDM-4.1).
/// </summary>
public class ShippingZone : AuditableEntity<Guid>, ISoftDeletable
{
    public string ZoneCode { get; private set; } = string.Empty;
    public string Name { get; private set; } = string.Empty;
    public Guid? CarrierMasterId { get; private set; }
    public string CountryCode { get; private set; } = "US";
    public Guid? OriginFacilityId { get; private set; }
    public ShippingZoneType ZoneType { get; private set; } = ShippingZoneType.Domestic;
    public int? DefaultTransitDays { get; private set; }
    public bool IsActive { get; private set; } = true;

    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }
    public Guid? DeletedBy { get; set; }

    public CarrierMaster? CarrierMaster { get; set; }
    public Facility? OriginFacility { get; set; }
    public ICollection<ShippingZoneRule> Rules { get; set; } = new List<ShippingZoneRule>();

    protected ShippingZone()
    {
        Id = Guid.NewGuid();
    }

    public static ShippingZone Create(
        string zoneCode,
        string name,
        string countryCode,
        ShippingZoneType zoneType = ShippingZoneType.Domestic,
        Guid? carrierMasterId = null,
        Guid? originFacilityId = null,
        int? defaultTransitDays = null,
        bool isActive = true,
        Guid? id = null)
    {
        if (string.IsNullOrWhiteSpace(zoneCode))
            throw new ValidationException(nameof(zoneCode), "ZoneCode is required.");
        if (string.IsNullOrWhiteSpace(name))
            throw new ValidationException(nameof(name), "Zone Name is required.");
        if (string.IsNullOrWhiteSpace(countryCode) || countryCode.Trim().Length != 2)
            throw new ValidationException(nameof(countryCode), "CountryCode must be a 2-letter ISO code.");
        if (defaultTransitDays.HasValue && defaultTransitDays.Value < 0)
            throw new ValidationException(nameof(defaultTransitDays), "DefaultTransitDays cannot be negative.");

        return new ShippingZone
        {
            Id = id ?? Guid.NewGuid(),
            ZoneCode = zoneCode.Trim().ToUpperInvariant(),
            Name = name.Trim(),
            CountryCode = countryCode.Trim().ToUpperInvariant(),
            ZoneType = zoneType,
            CarrierMasterId = carrierMasterId,
            OriginFacilityId = originFacilityId,
            DefaultTransitDays = defaultTransitDays,
            IsActive = isActive
        };
    }

    public void Update(
        string name,
        ShippingZoneType zoneType,
        int? defaultTransitDays)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ValidationException(nameof(name), "Zone Name is required.");
        if (defaultTransitDays.HasValue && defaultTransitDays.Value < 0)
            throw new ValidationException(nameof(defaultTransitDays), "DefaultTransitDays cannot be negative.");

        Name = name.Trim();
        ZoneType = zoneType;
        DefaultTransitDays = defaultTransitDays;
    }

    public void SetActive(bool isActive) => IsActive = isActive;
}
