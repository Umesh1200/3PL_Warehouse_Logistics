using Warehouse3PL.Domain.Common;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Domain.Entities.Transportation;

/// <summary>
/// Authoritative carrier master definition supporting country, facility, and client scope,
/// dynamic service configuration, and adapter resolution (MDM-4.1).
/// External commercial connectors remain gated under MDM-5.2.
/// </summary>
public class CarrierMaster : AuditableEntity<Guid>, ISoftDeletable
{
    public string CarrierCode { get; private set; } = string.Empty;
    public string Name { get; private set; } = string.Empty;

    /// <summary>
    /// Optional 2-letter ISO country scope (e.g. US, NP). Null indicates global/multi-country carrier.
    /// </summary>
    public string? CountryCode { get; private set; }

    /// <summary>
    /// Optional facility scope. Null indicates all facilities within the country/network.
    /// </summary>
    public Guid? FacilityId { get; private set; }

    /// <summary>
    /// Optional client scope for client-dedicated carrier accounts. Null indicates 3PL master carrier.
    /// </summary>
    public Guid? ClientId { get; private set; }

    public CarrierMode Mode { get; private set; } = CarrierMode.Parcel;
    public CarrierIntegrationMode IntegrationMode { get; private set; } = CarrierIntegrationMode.Simulated;
    public string DefaultCurrencyCode { get; private set; } = "USD";
    public string? ScacCode { get; private set; }
    public string? AccountNumber { get; private set; }
    public string? TrackingUrlTemplate { get; private set; }

    public CarrierMasterStatus Status { get; private set; } = CarrierMasterStatus.Draft;
    public bool IsActive { get; private set; }
    public bool SupportsLabelGeneration { get; private set; } = true;
    public bool SupportsRateShopping { get; private set; } = true;
    public bool SupportsTrackingWebhooks { get; private set; }
    public long ConfigRevision { get; private set; } = 1;
    public string? Notes { get; private set; }

    // Soft delete
    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }
    public Guid? DeletedBy { get; set; }

    // Navigations
    public Facility? Facility { get; set; }
    public Client? Client { get; set; }
    public ICollection<CarrierService> Services { get; set; } = new List<CarrierService>();
    public ICollection<ShippingZone> Zones { get; set; } = new List<ShippingZone>();

    protected CarrierMaster()
    {
        Id = Guid.NewGuid();
    }

    public static CarrierMaster Create(
        string carrierCode,
        string name,
        CarrierMode mode = CarrierMode.Parcel,
        CarrierIntegrationMode integrationMode = CarrierIntegrationMode.Simulated,
        string defaultCurrencyCode = "USD",
        string? countryCode = null,
        Guid? facilityId = null,
        Guid? clientId = null,
        string? scacCode = null,
        string? accountNumber = null,
        string? trackingUrlTemplate = null,
        bool supportsLabelGeneration = true,
        bool supportsRateShopping = true,
        bool supportsTrackingWebhooks = false,
        string? notes = null,
        Guid? id = null)
    {
        if (string.IsNullOrWhiteSpace(carrierCode))
            throw new ValidationException(nameof(carrierCode), "CarrierCode is required.");
        if (string.IsNullOrWhiteSpace(name))
            throw new ValidationException(nameof(name), "Carrier Name is required.");

        var normCurrency = NormalizeCurrency(defaultCurrencyCode);
        var normCountry = NormalizeCountry(countryCode);

        return new CarrierMaster
        {
            Id = id ?? Guid.NewGuid(),
            CarrierCode = carrierCode.Trim().ToUpperInvariant(),
            Name = name.Trim(),
            CountryCode = normCountry,
            FacilityId = facilityId,
            ClientId = clientId,
            Mode = mode,
            IntegrationMode = integrationMode,
            DefaultCurrencyCode = normCurrency,
            ScacCode = string.IsNullOrWhiteSpace(scacCode) ? null : scacCode.Trim().ToUpperInvariant(),
            AccountNumber = string.IsNullOrWhiteSpace(accountNumber) ? null : accountNumber.Trim(),
            TrackingUrlTemplate = string.IsNullOrWhiteSpace(trackingUrlTemplate) ? null : trackingUrlTemplate.Trim(),
            Status = CarrierMasterStatus.Draft,
            IsActive = false,
            SupportsLabelGeneration = supportsLabelGeneration,
            SupportsRateShopping = supportsRateShopping,
            SupportsTrackingWebhooks = supportsTrackingWebhooks,
            ConfigRevision = 1,
            Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim()
        };
    }

    public void UpdateDetails(
        string name,
        CarrierMode mode,
        CarrierIntegrationMode integrationMode,
        string defaultCurrencyCode,
        string? countryCode,
        Guid? facilityId,
        Guid? clientId,
        string? scacCode,
        string? accountNumber,
        string? trackingUrlTemplate,
        bool supportsLabelGeneration,
        bool supportsRateShopping,
        bool supportsTrackingWebhooks,
        string? notes)
    {
        if (Status == CarrierMasterStatus.Retired)
            throw new InvalidDomainStateException($"Retired carrier '{CarrierCode}' cannot be modified.");
        if (string.IsNullOrWhiteSpace(name))
            throw new ValidationException(nameof(name), "Carrier Name is required.");

        Name = name.Trim();
        Mode = mode;
        IntegrationMode = integrationMode;
        DefaultCurrencyCode = NormalizeCurrency(defaultCurrencyCode);
        CountryCode = NormalizeCountry(countryCode);
        FacilityId = facilityId;
        ClientId = clientId;
        ScacCode = string.IsNullOrWhiteSpace(scacCode) ? null : scacCode.Trim().ToUpperInvariant();
        AccountNumber = string.IsNullOrWhiteSpace(accountNumber) ? null : accountNumber.Trim();
        TrackingUrlTemplate = string.IsNullOrWhiteSpace(trackingUrlTemplate) ? null : trackingUrlTemplate.Trim();
        SupportsLabelGeneration = supportsLabelGeneration;
        SupportsRateShopping = supportsRateShopping;
        SupportsTrackingWebhooks = supportsTrackingWebhooks;
        Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        ConfigRevision++;
    }

    public void Activate()
    {
        if (Status == CarrierMasterStatus.Retired)
            throw new InvalidDomainStateException($"Retired carrier '{CarrierCode}' cannot be reactivated.");
        Status = CarrierMasterStatus.Active;
        IsActive = true;
        ConfigRevision++;
    }

    public void Suspend(string? reason = null)
    {
        if (Status == CarrierMasterStatus.Retired)
            throw new InvalidDomainStateException($"Retired carrier '{CarrierCode}' cannot be suspended.");
        Status = CarrierMasterStatus.Suspended;
        IsActive = false;
        if (!string.IsNullOrWhiteSpace(reason))
            Notes = reason.Trim();
        ConfigRevision++;
    }

    public void Retire(string? reason = null)
    {
        Status = CarrierMasterStatus.Retired;
        IsActive = false;
        if (!string.IsNullOrWhiteSpace(reason))
            Notes = reason.Trim();
        ConfigRevision++;
    }

    private static string NormalizeCurrency(string currency)
    {
        if (string.IsNullOrWhiteSpace(currency) || currency.Trim().Length != 3)
            throw new ValidationException(nameof(currency), "DefaultCurrencyCode must be a 3-letter ISO currency code.");
        return currency.Trim().ToUpperInvariant();
    }

    private static string? NormalizeCountry(string? country)
    {
        if (string.IsNullOrWhiteSpace(country)) return null;
        var trimmed = country.Trim().ToUpperInvariant();
        if (trimmed.Length != 2)
            throw new ValidationException(nameof(country), "CountryCode must be a 2-letter ISO code.");
        return trimmed;
    }
}
