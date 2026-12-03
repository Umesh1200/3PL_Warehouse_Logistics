using Warehouse3PL.Domain.Common;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Domain.Entities.Billing;

/// <summary>
/// Effective-dated, configurable tax rate rule under a <see cref="TaxJurisdiction"/>.
/// Supports optional seller <see cref="LegalEntity"/> specificity and activity category scoping,
/// with strict non-overlap enforcement across active rules.
/// </summary>
public class TaxRateRule : AuditableEntity<Guid>, ISoftDeletable
{
    public Guid TaxJurisdictionId { get; set; }
    public Guid? LegalEntityId { get; set; }
    public string RuleCode { get; set; } = string.Empty;
    public string RuleName { get; set; } = string.Empty;
    public TaxType TaxType { get; set; } = TaxType.VAT;
    public TaxExemptionStatus ExemptionTreatment { get; set; } = TaxExemptionStatus.Taxable;
    public TaxCalculationBasis CalculationBasis { get; set; } = TaxCalculationBasis.NetAmount;
    public decimal RatePercentage { get; set; }
    public string? ApplicableActivityCategory { get; set; }
    public DateTime EffectiveFromUtc { get; set; }
    public DateTime? EffectiveToUtc { get; set; }
    public string? StatutoryReference { get; set; }
    public long ConfigRevision { get; set; } = 1;
    public bool IsActive { get; set; } = true;

    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }
    public Guid? DeletedBy { get; set; }

    public TaxJurisdiction TaxJurisdiction { get; set; } = null!;
    public LegalEntity? LegalEntity { get; set; }

    public TaxRateRule()
    {
        Id = Guid.NewGuid();
    }

    public static TaxRateRule Create(
        Guid taxJurisdictionId,
        Guid? legalEntityId,
        string ruleCode,
        string ruleName,
        TaxType taxType,
        TaxExemptionStatus exemptionTreatment,
        TaxCalculationBasis calculationBasis,
        decimal ratePercentage,
        string? applicableActivityCategory,
        DateTime effectiveFromUtc,
        DateTime? effectiveToUtc,
        string? statutoryReference,
        Guid? id = null)
    {
        var entity = new TaxRateRule();
        if (id.HasValue && id.Value != Guid.Empty)
        {
            entity.Id = id.Value;
        }

        entity.UpdateDetails(
            taxJurisdictionId,
            legalEntityId,
            ruleCode,
            ruleName,
            taxType,
            exemptionTreatment,
            calculationBasis,
            ratePercentage,
            applicableActivityCategory,
            effectiveFromUtc,
            effectiveToUtc,
            statutoryReference);
        return entity;
    }

    public void UpdateDetails(
        Guid taxJurisdictionId,
        Guid? legalEntityId,
        string ruleCode,
        string ruleName,
        TaxType taxType,
        TaxExemptionStatus exemptionTreatment,
        TaxCalculationBasis calculationBasis,
        decimal ratePercentage,
        string? applicableActivityCategory,
        DateTime effectiveFromUtc,
        DateTime? effectiveToUtc,
        string? statutoryReference)
    {
        if (taxJurisdictionId == Guid.Empty)
        {
            throw new DomainException("TAX_RULE_INVALID_JURISDICTION", "TaxJurisdictionId is required.");
        }

        var normCode = TaxJurisdiction.NormalizeCode(ruleCode, "TAX_RULE_INVALID_CODE", "RuleCode", 50);
        if (string.IsNullOrWhiteSpace(ruleName) || ruleName.Trim().Length > 150)
        {
            throw new DomainException("TAX_RULE_INVALID_NAME", "RuleName is required and must not exceed 150 characters.");
        }

        if (ratePercentage < 0m || ratePercentage > 100m)
        {
            throw new DomainException("TAX_RULE_INVALID_RATE", "RatePercentage must be between 0 and 100.");
        }

        if (exemptionTreatment is TaxExemptionStatus.ZeroRated or TaxExemptionStatus.Exempt && ratePercentage != 0m)
        {
            throw new DomainException("TAX_RULE_EXEMPT_NONZERO", $"RatePercentage must be 0 when ExemptionTreatment is '{exemptionTreatment}'.");
        }

        var fromUtc = NormalizeUtc(effectiveFromUtc);
        DateTime? toUtc = effectiveToUtc.HasValue ? NormalizeUtc(effectiveToUtc.Value) : null;
        if (toUtc.HasValue && toUtc.Value <= fromUtc)
        {
            throw new DomainException("TAX_RULE_INVALID_WINDOW", "EffectiveToUtc must be strictly greater than EffectiveFromUtc.");
        }

        string? normActivity = null;
        if (!string.IsNullOrWhiteSpace(applicableActivityCategory))
        {
            normActivity = applicableActivityCategory.Trim().ToUpperInvariant();
            if (normActivity.Length > 60)
            {
                throw new DomainException("TAX_RULE_INVALID_ACTIVITY", "ApplicableActivityCategory must not exceed 60 characters.");
            }
        }

        if (!string.IsNullOrWhiteSpace(statutoryReference) && statutoryReference.Trim().Length > 200)
        {
            throw new DomainException("TAX_RULE_INVALID_REFERENCE", "StatutoryReference must not exceed 200 characters.");
        }

        TaxJurisdictionId = taxJurisdictionId;
        LegalEntityId = legalEntityId == Guid.Empty ? null : legalEntityId;
        RuleCode = normCode;
        RuleName = ruleName.Trim();
        TaxType = taxType;
        ExemptionTreatment = exemptionTreatment;
        CalculationBasis = calculationBasis;
        RatePercentage = decimal.Round(ratePercentage, 4, MidpointRounding.AwayFromZero);
        ApplicableActivityCategory = normActivity;
        EffectiveFromUtc = fromUtc;
        EffectiveToUtc = toUtc;
        StatutoryReference = string.IsNullOrWhiteSpace(statutoryReference) ? null : statutoryReference.Trim();
        ConfigRevision++;
    }

    public void SetActive(bool isActive)
    {
        if (IsActive == isActive) return;
        IsActive = isActive;
        ConfigRevision++;
    }

    public bool IsEffectiveAt(DateTime asOfUtc)
    {
        var utc = NormalizeUtc(asOfUtc);
        return IsActive && !IsDeleted && EffectiveFromUtc <= utc && (!EffectiveToUtc.HasValue || EffectiveToUtc.Value > utc);
    }

    public bool Overlaps(DateTime otherFromUtc, DateTime? otherToUtc)
    {
        var aStart = EffectiveFromUtc;
        var aEnd = EffectiveToUtc ?? DateTime.MaxValue;
        var bStart = NormalizeUtc(otherFromUtc);
        var bEnd = otherToUtc.HasValue ? NormalizeUtc(otherToUtc.Value) : DateTime.MaxValue;
        return aStart < bEnd && bStart < aEnd;
    }

    public static DateTime NormalizeUtc(DateTime value)
        => value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
        };
}
