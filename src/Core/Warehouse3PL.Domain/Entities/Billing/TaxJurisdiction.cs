using Warehouse3PL.Domain.Common;
using Warehouse3PL.Domain.Entities.Reference;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Domain.Entities.Billing;

/// <summary>
/// Configurable tax jurisdiction master scoped to an ISO 3166-1 country and optional administrative division.
/// </summary>
public class TaxJurisdiction : AuditableEntity<Guid>, ISoftDeletable
{
    public string JurisdictionCode { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string CountryCode { get; set; } = string.Empty;
    public Guid? AdministrativeDivisionId { get; set; }
    public TaxJurisdictionLevel JurisdictionLevel { get; set; } = TaxJurisdictionLevel.National;
    public string? TaxAuthorityName { get; set; }
    public string DefaultCurrencyCode { get; set; } = string.Empty;
    public long ConfigRevision { get; set; } = 1;
    public bool IsActive { get; set; } = true;

    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }
    public Guid? DeletedBy { get; set; }

    public CountryProfile CountryProfile { get; set; } = null!;
    public AdministrativeDivision? AdministrativeDivision { get; set; }
    public ICollection<TaxRateRule> RateRules { get; set; } = [];
    public ICollection<ClientTaxProfile> ClientTaxProfiles { get; set; } = [];

    public TaxJurisdiction()
    {
        Id = Guid.NewGuid();
    }

    public static TaxJurisdiction Create(
        string jurisdictionCode,
        string name,
        string countryCode,
        Guid? administrativeDivisionId,
        TaxJurisdictionLevel jurisdictionLevel,
        string? taxAuthorityName,
        string defaultCurrencyCode,
        Guid? id = null)
    {
        var entity = new TaxJurisdiction();
        if (id.HasValue && id.Value != Guid.Empty)
        {
            entity.Id = id.Value;
        }

        entity.UpdateDetails(
            jurisdictionCode,
            name,
            countryCode,
            administrativeDivisionId,
            jurisdictionLevel,
            taxAuthorityName,
            defaultCurrencyCode);
        return entity;
    }

    public void UpdateDetails(
        string jurisdictionCode,
        string name,
        string countryCode,
        Guid? administrativeDivisionId,
        TaxJurisdictionLevel jurisdictionLevel,
        string? taxAuthorityName,
        string defaultCurrencyCode)
    {
        var normCode = NormalizeCode(jurisdictionCode, "TAX_JURISDICTION_INVALID_CODE", "JurisdictionCode", 40);
        var normCountry = NormalizeCountry(countryCode);
        var normCurrency = NormalizeCurrency(defaultCurrencyCode);

        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 150)
        {
            throw new DomainException("TAX_JURISDICTION_INVALID_NAME", "Jurisdiction Name is required and must not exceed 150 characters.");
        }

        if (jurisdictionLevel == TaxJurisdictionLevel.National && administrativeDivisionId.HasValue)
        {
            throw new DomainException("TAX_JURISDICTION_NATIONAL_WITH_DIVISION", "National tax jurisdictions cannot specify an AdministrativeDivisionId.");
        }

        if (!string.IsNullOrWhiteSpace(taxAuthorityName) && taxAuthorityName.Trim().Length > 150)
        {
            throw new DomainException("TAX_JURISDICTION_INVALID_AUTHORITY", "TaxAuthorityName must not exceed 150 characters.");
        }

        JurisdictionCode = normCode;
        Name = name.Trim();
        CountryCode = normCountry;
        AdministrativeDivisionId = administrativeDivisionId == Guid.Empty ? null : administrativeDivisionId;
        JurisdictionLevel = jurisdictionLevel;
        TaxAuthorityName = string.IsNullOrWhiteSpace(taxAuthorityName) ? null : taxAuthorityName.Trim();
        DefaultCurrencyCode = normCurrency;
        ConfigRevision++;
    }

    public void SetActive(bool isActive)
    {
        if (IsActive == isActive) return;
        IsActive = isActive;
        ConfigRevision++;
    }

    internal static string NormalizeCode(string value, string errorCode, string fieldName, int maxLength)
    {
        var trimmed = (value ?? string.Empty).Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(trimmed) || trimmed.Length > maxLength)
        {
            throw new DomainException(errorCode, $"{fieldName} is required and must not exceed {maxLength} characters.");
        }

        return trimmed;
    }

    public static string NormalizeCountry(string countryCode)
    {
        var norm = (countryCode ?? string.Empty).Trim().ToUpperInvariant();
        if (norm.Length != 2 || !norm.All(char.IsAsciiLetterUpper))
        {
            throw new DomainException("TAX_INVALID_COUNTRY", "CountryCode must be a 2-letter uppercase ISO 3166-1 alpha-2 code.");
        }

        return norm;
    }

    internal static string NormalizeCurrency(string currencyCode)
    {
        var norm = (currencyCode ?? string.Empty).Trim().ToUpperInvariant();
        if (norm.Length != 3 || !norm.All(char.IsAsciiLetterUpper))
        {
            throw new DomainException("TAX_INVALID_CURRENCY", "DefaultCurrencyCode must be a 3-letter uppercase ISO 4217 currency code.");
        }

        return norm;
    }
}
