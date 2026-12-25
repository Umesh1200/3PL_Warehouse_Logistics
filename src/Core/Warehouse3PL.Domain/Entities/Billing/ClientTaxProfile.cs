using Warehouse3PL.Domain.Common;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Reference;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Domain.Entities.Billing;

/// <summary>
/// Tenant-scoped tax registration and exemption profile for a <see cref="Client"/>
/// within a <see cref="TaxJurisdiction"/>.
/// </summary>
public class ClientTaxProfile : AuditableEntity<Guid>, ITenantEntity, ISoftDeletable
{
    public Guid ClientId { get; set; }
    public Guid TaxJurisdictionId { get; set; }
    public string CountryCode { get; set; } = string.Empty;
    public TaxIdentifierType TaxIdentifierType { get; set; }
    public string? TaxRegistrationNumber { get; set; }
    public TaxExemptionStatus ExemptionStatus { get; set; } = TaxExemptionStatus.Taxable;
    public string? ExemptionCertificateNumber { get; set; }
    public DateTime? ExemptionCertificateExpiresAtUtc { get; set; }
    public DateTime EffectiveFromUtc { get; set; }
    public DateTime? EffectiveToUtc { get; set; }
    public bool IsDefaultForJurisdiction { get; set; } = true;
    public long ConfigRevision { get; set; } = 1;
    public bool IsActive { get; set; } = true;

    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }
    public Guid? DeletedBy { get; set; }

    public Client Client { get; set; } = null!;
    public TaxJurisdiction TaxJurisdiction { get; set; } = null!;
    public CountryProfile CountryProfile { get; set; } = null!;

    public ClientTaxProfile()
    {
        Id = Guid.NewGuid();
    }

    public static ClientTaxProfile Create(
        Guid clientId,
        Guid taxJurisdictionId,
        string countryCode,
        TaxIdentifierType taxIdentifierType,
        string? taxRegistrationNumber,
        TaxExemptionStatus exemptionStatus,
        string? exemptionCertificateNumber,
        DateTime? exemptionCertificateExpiresAtUtc,
        DateTime effectiveFromUtc,
        DateTime? effectiveToUtc,
        bool isDefaultForJurisdiction = true,
        Guid? id = null)
    {
        var entity = new ClientTaxProfile();
        if (id.HasValue && id.Value != Guid.Empty)
        {
            entity.Id = id.Value;
        }

        entity.UpdateDetails(
            clientId,
            taxJurisdictionId,
            countryCode,
            taxIdentifierType,
            taxRegistrationNumber,
            exemptionStatus,
            exemptionCertificateNumber,
            exemptionCertificateExpiresAtUtc,
            effectiveFromUtc,
            effectiveToUtc,
            isDefaultForJurisdiction);
        return entity;
    }

    public void UpdateDetails(
        Guid clientId,
        Guid taxJurisdictionId,
        string countryCode,
        TaxIdentifierType taxIdentifierType,
        string? taxRegistrationNumber,
        TaxExemptionStatus exemptionStatus,
        string? exemptionCertificateNumber,
        DateTime? exemptionCertificateExpiresAtUtc,
        DateTime effectiveFromUtc,
        DateTime? effectiveToUtc,
        bool isDefaultForJurisdiction)
    {
        if (clientId == Guid.Empty)
        {
            throw new DomainException("CLIENT_TAX_INVALID_CLIENT", "ClientId is required.");
        }

        if (taxJurisdictionId == Guid.Empty)
        {
            throw new DomainException("CLIENT_TAX_INVALID_JURISDICTION", "TaxJurisdictionId is required.");
        }

        var normCountry = TaxJurisdiction.NormalizeCountry(countryCode);
        string? normTaxNumber = null;
        if (!string.IsNullOrWhiteSpace(taxRegistrationNumber))
        {
            normTaxNumber = LegalEntity.ValidateTaxRegistration(normCountry, taxIdentifierType, taxRegistrationNumber);
        }
        else if (exemptionStatus != TaxExemptionStatus.Exempt)
        {
            throw new DomainException("CLIENT_TAX_MISSING_REGISTRATION", "TaxRegistrationNumber is required unless ExemptionStatus is Exempt.");
        }

        if (!string.IsNullOrWhiteSpace(exemptionCertificateNumber) && exemptionCertificateNumber.Trim().Length > 80)
        {
            throw new DomainException("CLIENT_TAX_INVALID_CERT", "ExemptionCertificateNumber must not exceed 80 characters.");
        }

        var fromUtc = TaxRateRule.NormalizeUtc(effectiveFromUtc);
        DateTime? toUtc = effectiveToUtc.HasValue ? TaxRateRule.NormalizeUtc(effectiveToUtc.Value) : null;
        if (toUtc.HasValue && toUtc.Value <= fromUtc)
        {
            throw new DomainException("CLIENT_TAX_INVALID_WINDOW", "EffectiveToUtc must be strictly greater than EffectiveFromUtc.");
        }

        DateTime? certExpUtc = exemptionCertificateExpiresAtUtc.HasValue
            ? TaxRateRule.NormalizeUtc(exemptionCertificateExpiresAtUtc.Value)
            : null;

        ClientId = clientId;
        TaxJurisdictionId = taxJurisdictionId;
        CountryCode = normCountry;
        TaxIdentifierType = taxIdentifierType;
        TaxRegistrationNumber = normTaxNumber;
        ExemptionStatus = exemptionStatus;
        ExemptionCertificateNumber = string.IsNullOrWhiteSpace(exemptionCertificateNumber) ? null : exemptionCertificateNumber.Trim();
        ExemptionCertificateExpiresAtUtc = certExpUtc;
        EffectiveFromUtc = fromUtc;
        EffectiveToUtc = toUtc;
        IsDefaultForJurisdiction = isDefaultForJurisdiction;
        ConfigRevision++;
    }

    public void SetActive(bool isActive)
    {
        if (IsActive == isActive) return;
        IsActive = isActive;
        ConfigRevision++;
    }

    public bool Overlaps(DateTime otherFromUtc, DateTime? otherToUtc)
    {
        var aStart = EffectiveFromUtc;
        var aEnd = EffectiveToUtc ?? DateTime.MaxValue;
        var bStart = TaxRateRule.NormalizeUtc(otherFromUtc);
        var bEnd = otherToUtc.HasValue ? TaxRateRule.NormalizeUtc(otherToUtc.Value) : DateTime.MaxValue;
        return aStart < bEnd && bStart < aEnd;
    }
}
