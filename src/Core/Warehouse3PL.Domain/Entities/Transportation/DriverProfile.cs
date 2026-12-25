using Warehouse3PL.Domain.Common;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Domain.Entities.Transportation;

/// <summary>
/// Authoritative fleet driver master profile (MDM-4.2).
/// Optionally binds to an operational User (UserType.Driver) and/or CarrierMaster.
/// </summary>
public class DriverProfile : AuditableEntity<Guid>, ISoftDeletable
{
    public string DriverCode { get; private set; } = string.Empty;
    public string FullName { get; private set; } = string.Empty;
    public string? PhoneNumber { get; private set; }
    public string? Email { get; private set; }
    public string LicenseNumber { get; private set; } = string.Empty;
    public string? LicenseCountryCode { get; private set; }
    public DateTime LicenseExpiryUtc { get; private set; }
    public string? NationalIdNumber { get; private set; }

    public Guid? UserId { get; private set; }
    public Guid? FacilityId { get; private set; }
    public Guid? ClientId { get; private set; }
    public Guid? CarrierMasterId { get; private set; }

    public DriverProfileStatus Status { get; private set; } = DriverProfileStatus.Draft;
    public bool IsActive { get; private set; }
    public long ConfigRevision { get; private set; } = 1;
    public string? Notes { get; private set; }

    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }
    public Guid? DeletedBy { get; set; }

    public User? User { get; set; }
    public Facility? Facility { get; set; }
    public Client? Client { get; set; }
    public CarrierMaster? CarrierMaster { get; set; }

    private DriverProfile()
    {
        Id = Guid.NewGuid();
    }

    public static DriverProfile Create(
        string driverCode,
        string fullName,
        string licenseNumber,
        DateTime licenseExpiryUtc,
        string? licenseCountryCode = null,
        string? phoneNumber = null,
        string? email = null,
        string? nationalIdNumber = null,
        Guid? userId = null,
        Guid? facilityId = null,
        Guid? clientId = null,
        Guid? carrierMasterId = null,
        string? notes = null)
    {
        if (string.IsNullOrWhiteSpace(driverCode))
            throw new ValidationException(nameof(driverCode), "DriverCode is required.");
        if (string.IsNullOrWhiteSpace(fullName))
            throw new ValidationException(nameof(fullName), "FullName is required.");
        if (string.IsNullOrWhiteSpace(licenseNumber))
            throw new ValidationException(nameof(licenseNumber), "LicenseNumber is required.");

        var normCountry = NormalizeCountryCode(licenseCountryCode);

        return new DriverProfile
        {
            DriverCode = driverCode.Trim().ToUpperInvariant(),
            FullName = fullName.Trim(),
            PhoneNumber = string.IsNullOrWhiteSpace(phoneNumber) ? null : phoneNumber.Trim(),
            Email = string.IsNullOrWhiteSpace(email) ? null : email.Trim(),
            LicenseNumber = licenseNumber.Trim().ToUpperInvariant(),
            LicenseCountryCode = normCountry,
            LicenseExpiryUtc = DateTime.SpecifyKind(licenseExpiryUtc, DateTimeKind.Utc),
            NationalIdNumber = string.IsNullOrWhiteSpace(nationalIdNumber) ? null : nationalIdNumber.Trim(),
            UserId = userId,
            FacilityId = facilityId,
            ClientId = clientId,
            CarrierMasterId = carrierMasterId,
            Status = DriverProfileStatus.Draft,
            IsActive = false,
            ConfigRevision = 1,
            Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim()
        };
    }

    public void Update(
        string fullName,
        string licenseNumber,
        DateTime licenseExpiryUtc,
        string? licenseCountryCode,
        string? phoneNumber,
        string? email,
        string? nationalIdNumber,
        Guid? userId,
        Guid? facilityId,
        Guid? clientId,
        Guid? carrierMasterId,
        string? notes)
    {
        if (Status == DriverProfileStatus.Retired)
            throw new InvalidDomainStateException($"Retired driver profile '{DriverCode}' cannot be modified.");
        if (string.IsNullOrWhiteSpace(fullName))
            throw new ValidationException(nameof(fullName), "FullName is required.");
        if (string.IsNullOrWhiteSpace(licenseNumber))
            throw new ValidationException(nameof(licenseNumber), "LicenseNumber is required.");

        FullName = fullName.Trim();
        LicenseNumber = licenseNumber.Trim().ToUpperInvariant();
        LicenseExpiryUtc = DateTime.SpecifyKind(licenseExpiryUtc, DateTimeKind.Utc);
        LicenseCountryCode = NormalizeCountryCode(licenseCountryCode);
        PhoneNumber = string.IsNullOrWhiteSpace(phoneNumber) ? null : phoneNumber.Trim();
        Email = string.IsNullOrWhiteSpace(email) ? null : email.Trim();
        NationalIdNumber = string.IsNullOrWhiteSpace(nationalIdNumber) ? null : nationalIdNumber.Trim();
        UserId = userId;
        FacilityId = facilityId;
        ClientId = clientId;
        CarrierMasterId = carrierMasterId;
        Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        ConfigRevision++;
    }

    public void Activate(DateTime? asOfUtc = null)
    {
        if (Status == DriverProfileStatus.Retired)
            throw new InvalidDomainStateException($"Retired driver profile '{DriverCode}' cannot be activated.");
        var now = asOfUtc ?? DateTime.UtcNow;
        if (LicenseExpiryUtc <= now)
            throw new InvalidDomainStateException($"Cannot activate driver '{DriverCode}' with an expired license ({LicenseExpiryUtc:yyyy-MM-dd}).");

        Status = DriverProfileStatus.Active;
        IsActive = true;
        ConfigRevision++;
    }

    public void Suspend(string? reason = null)
    {
        if (Status == DriverProfileStatus.Retired)
            throw new InvalidDomainStateException($"Retired driver profile '{DriverCode}' cannot be suspended.");
        Status = DriverProfileStatus.Suspended;
        IsActive = false;
        if (!string.IsNullOrWhiteSpace(reason)) Notes = reason.Trim();
        ConfigRevision++;
    }

    public void Retire(string? reason = null)
    {
        Status = DriverProfileStatus.Retired;
        IsActive = false;
        if (!string.IsNullOrWhiteSpace(reason)) Notes = reason.Trim();
        ConfigRevision++;
    }

    public bool IsEligibleForDispatch(DateTime asOfUtc)
        => !IsDeleted && IsActive && Status == DriverProfileStatus.Active && LicenseExpiryUtc > asOfUtc;

    private static string? NormalizeCountryCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        var norm = code.Trim().ToUpperInvariant();
        if (norm.Length != 2 || !norm.All(char.IsAsciiLetterUpper))
            throw new ValidationException(nameof(LicenseCountryCode), "LicenseCountryCode must be a 2-letter ISO code.");
        return norm;
    }
}
