using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Application.Common.Interfaces;

/// <summary>
/// Input parameters for deterministic financial, tax, compliance, and currency configuration resolution.
/// </summary>
public sealed record FinancialResolutionRequest(
    Guid ClientId,
    Guid? FacilityId = null,
    Guid? LegalEntityId = null,
    Guid? TaxJurisdictionId = null,
    string? ActivityCategory = null,
    DateTime? EffectiveAtUtc = null,
    string? TransactionCurrencyCode = null,
    bool RequireTaxRule = true,
    bool RequireCompliancePolicy = false,
    string? CompliancePolicyCode = null);

/// <summary>
/// Deterministically resolved financial, tax, legal-entity, compliance, and FX configuration snapshot metadata.
/// Preserves strict separation between issuing LegalEntity and physical Facility.
/// </summary>
public sealed record ResolvedFinancialConfiguration(
    Guid ClientId,
    Guid? FacilityId,
    string? FacilityCode,
    string? FacilityCountryCode,
    Guid LegalEntityId,
    string LegalCode,
    string LegalName,
    string SellerCountryCode,
    TaxIdentifierType SellerTaxIdentifierType,
    string SellerTaxRegistrationNumber,
    string SellerAddressSnapshot,
    bool IsCbmsMandated,
    long LegalEntityConfigRevision,
    Guid? ClientTaxProfileId,
    long? ClientTaxProfileConfigRevision,
    string BuyerLegalNameSnapshot,
    string? BuyerAddressSnapshot,
    TaxIdentifierType? BuyerTaxIdentifierType,
    string? BuyerTaxRegistrationNumber,
    TaxExemptionStatus BuyerExemptionStatus,
    string? BuyerExemptionCertificateNumber,
    Guid? TaxJurisdictionId,
    string? TaxJurisdictionCode,
    long? TaxJurisdictionConfigRevision,
    Guid? TaxRateRuleId,
    string? TaxRateRuleCode,
    long? TaxRateRuleConfigRevision,
    TaxType? TaxType,
    TaxExemptionStatus? TaxExemptionTreatment,
    TaxCalculationBasis? TaxCalculationBasis,
    decimal? TaxRatePercentage,
    string? TaxRuleMatchTier,
    Guid? CompliancePolicyId,
    string? CompliancePolicyCode,
    int? CompliancePolicyVersion,
    string TransactionCurrencyCode,
    string ReportingCurrencyCode,
    decimal ExchangeRate,
    Guid? FxRateRecordId,
    string? FxSourceAuthority,
    DateTime? FxEffectiveDateUtc,
    long CountryEpoch,
    long LegalEntityEpoch,
    long ClientEpoch,
    bool StaleCacheEvicted,
    DateTime EffectiveAtUtc);

/// <summary>
/// Authoritative resolver for financial, tax, legal-entity, compliance, and FX configuration.
/// Reads critical financial configuration through authoritative database epoch verification.
/// </summary>
public interface IFinancialConfigurationResolver
{
    Task<ResolvedConfigurationResult<ResolvedFinancialConfiguration>> ResolveAsync(
        FinancialResolutionRequest request,
        CancellationToken cancellationToken = default);
}
