using Warehouse3PL.Domain.Entities.Billing;
using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Application.Features.TaxMasters;

public sealed record TaxJurisdictionDto(
    Guid Id,
    string JurisdictionCode,
    string Name,
    string CountryCode,
    Guid? AdministrativeDivisionId,
    TaxJurisdictionLevel JurisdictionLevel,
    string? TaxAuthorityName,
    string DefaultCurrencyCode,
    long ConfigRevision,
    bool IsActive,
    DateTime CreatedAt,
    DateTime? UpdatedAt);

public sealed record TaxRateRuleDto(
    Guid Id,
    Guid TaxJurisdictionId,
    Guid? LegalEntityId,
    string RuleCode,
    string RuleName,
    TaxType TaxType,
    TaxExemptionStatus ExemptionTreatment,
    TaxCalculationBasis CalculationBasis,
    decimal RatePercentage,
    string? ApplicableActivityCategory,
    DateTime EffectiveFromUtc,
    DateTime? EffectiveToUtc,
    string? StatutoryReference,
    long ConfigRevision,
    bool IsActive,
    DateTime CreatedAt,
    DateTime? UpdatedAt);

public sealed record ClientTaxProfileDto(
    Guid Id,
    Guid ClientId,
    Guid TaxJurisdictionId,
    string CountryCode,
    TaxIdentifierType TaxIdentifierType,
    string? TaxRegistrationNumber,
    TaxExemptionStatus ExemptionStatus,
    string? ExemptionCertificateNumber,
    DateTime? ExemptionCertificateExpiresAtUtc,
    DateTime EffectiveFromUtc,
    DateTime? EffectiveToUtc,
    bool IsDefaultForJurisdiction,
    long ConfigRevision,
    bool IsActive,
    DateTime CreatedAt,
    DateTime? UpdatedAt);

internal static class TaxMasterMappings
{
    public static TaxJurisdictionDto ToDto(this TaxJurisdiction j) => new(
        j.Id,
        j.JurisdictionCode,
        j.Name,
        j.CountryCode,
        j.AdministrativeDivisionId,
        j.JurisdictionLevel,
        j.TaxAuthorityName,
        j.DefaultCurrencyCode,
        j.ConfigRevision,
        j.IsActive,
        j.CreatedAt,
        j.UpdatedAt);

    public static TaxRateRuleDto ToDto(this TaxRateRule r) => new(
        r.Id,
        r.TaxJurisdictionId,
        r.LegalEntityId,
        r.RuleCode,
        r.RuleName,
        r.TaxType,
        r.ExemptionTreatment,
        r.CalculationBasis,
        r.RatePercentage,
        r.ApplicableActivityCategory,
        r.EffectiveFromUtc,
        r.EffectiveToUtc,
        r.StatutoryReference,
        r.ConfigRevision,
        r.IsActive,
        r.CreatedAt,
        r.UpdatedAt);

    public static ClientTaxProfileDto ToDto(this ClientTaxProfile p) => new(
        p.Id,
        p.ClientId,
        p.TaxJurisdictionId,
        p.CountryCode,
        p.TaxIdentifierType,
        p.TaxRegistrationNumber,
        p.ExemptionStatus,
        p.ExemptionCertificateNumber,
        p.ExemptionCertificateExpiresAtUtc,
        p.EffectiveFromUtc,
        p.EffectiveToUtc,
        p.IsDefaultForJurisdiction,
        p.ConfigRevision,
        p.IsActive,
        p.CreatedAt,
        p.UpdatedAt);
}
