using Warehouse3PL.Domain.Common;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Domain.Entities.Transportation;

/// <summary>
/// Geographic matching rule belonging to a ShippingZone (MDM-4.1).
/// Evaluates destination country, state/province, city, postal prefix, or postal range.
/// </summary>
public class ShippingZoneRule : AuditableEntity<Guid>, ISoftDeletable
{
    public Guid ShippingZoneId { get; private set; }
    public string DestinationCountryCode { get; private set; } = "US";
    public string? DestinationStateOrProvince { get; private set; }
    public string? PostalCodePrefix { get; private set; }
    public string? PostalCodeRangeStart { get; private set; }
    public string? PostalCodeRangeEnd { get; private set; }
    public string? DestinationCity { get; private set; }
    public int Priority { get; private set; } = 100;
    public bool IsActive { get; private set; } = true;

    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }
    public Guid? DeletedBy { get; set; }

    public ShippingZone ShippingZone { get; set; } = null!;

    protected ShippingZoneRule()
    {
        Id = Guid.NewGuid();
    }

    public static ShippingZoneRule Create(
        Guid shippingZoneId,
        string destinationCountryCode,
        string? destinationStateOrProvince = null,
        string? postalCodePrefix = null,
        string? postalCodeRangeStart = null,
        string? postalCodeRangeEnd = null,
        string? destinationCity = null,
        int priority = 100,
        bool isActive = true,
        Guid? id = null)
    {
        if (shippingZoneId == Guid.Empty)
            throw new ValidationException(nameof(shippingZoneId), "ShippingZoneId is required.");
        if (string.IsNullOrWhiteSpace(destinationCountryCode) || destinationCountryCode.Trim().Length != 2)
            throw new ValidationException(nameof(destinationCountryCode), "DestinationCountryCode must be a 2-letter ISO code.");

        var start = string.IsNullOrWhiteSpace(postalCodeRangeStart) ? null : postalCodeRangeStart.Trim().ToUpperInvariant();
        var end = string.IsNullOrWhiteSpace(postalCodeRangeEnd) ? null : postalCodeRangeEnd.Trim().ToUpperInvariant();
        if ((start != null && end == null) || (start == null && end != null))
            throw new ValidationException(nameof(postalCodeRangeStart), "Both PostalCodeRangeStart and PostalCodeRangeEnd must be provided together.");
        if (start != null && end != null && string.Compare(start, end, StringComparison.OrdinalIgnoreCase) > 0)
            throw new ValidationException(nameof(postalCodeRangeEnd), "PostalCodeRangeEnd must be >= PostalCodeRangeStart.");

        return new ShippingZoneRule
        {
            Id = id ?? Guid.NewGuid(),
            ShippingZoneId = shippingZoneId,
            DestinationCountryCode = destinationCountryCode.Trim().ToUpperInvariant(),
            DestinationStateOrProvince = string.IsNullOrWhiteSpace(destinationStateOrProvince) ? null : destinationStateOrProvince.Trim(),
            PostalCodePrefix = string.IsNullOrWhiteSpace(postalCodePrefix) ? null : postalCodePrefix.Trim().ToUpperInvariant(),
            PostalCodeRangeStart = start,
            PostalCodeRangeEnd = end,
            DestinationCity = string.IsNullOrWhiteSpace(destinationCity) ? null : destinationCity.Trim(),
            Priority = priority,
            IsActive = isActive
        };
    }

    public void SetActive(bool isActive) => IsActive = isActive;

    /// <summary>
    /// Returns a specificity score (&gt; 0) if this rule matches the destination address, or 0 if it does not match.
    /// </summary>
    public int MatchScore(string countryCode, string? stateOrProvince, string? postalCode, string? city)
    {
        if (!IsActive) return 0;
        var normCountry = (countryCode ?? string.Empty).Trim().ToUpperInvariant();
        if (!string.Equals(DestinationCountryCode, normCountry, StringComparison.OrdinalIgnoreCase))
            return 0;

        int score = 1;

        if (!string.IsNullOrWhiteSpace(DestinationStateOrProvince))
        {
            if (string.IsNullOrWhiteSpace(stateOrProvince) ||
                !string.Equals(DestinationStateOrProvince, stateOrProvince.Trim(), StringComparison.OrdinalIgnoreCase))
                return 0;
            score += 10;
        }

        if (!string.IsNullOrWhiteSpace(DestinationCity))
        {
            if (string.IsNullOrWhiteSpace(city) ||
                !string.Equals(DestinationCity, city.Trim(), StringComparison.OrdinalIgnoreCase))
                return 0;
            score += 20;
        }

        var normPostal = string.IsNullOrWhiteSpace(postalCode) ? string.Empty : postalCode.Trim().ToUpperInvariant();
        if (!string.IsNullOrWhiteSpace(PostalCodePrefix))
        {
            if (string.IsNullOrEmpty(normPostal) ||
                !normPostal.StartsWith(PostalCodePrefix, StringComparison.OrdinalIgnoreCase))
                return 0;
            score += 30 + PostalCodePrefix.Length;
        }

        if (!string.IsNullOrWhiteSpace(PostalCodeRangeStart) && !string.IsNullOrWhiteSpace(PostalCodeRangeEnd))
        {
            if (string.IsNullOrEmpty(normPostal) ||
                string.Compare(normPostal, PostalCodeRangeStart, StringComparison.OrdinalIgnoreCase) < 0 ||
                string.Compare(normPostal, PostalCodeRangeEnd, StringComparison.OrdinalIgnoreCase) > 0)
                return 0;
            score += 40;
        }

        return score;
    }
}
