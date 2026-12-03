using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Features.Reference;
using Warehouse3PL.Domain.Entities.Billing;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Reference;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Infrastructure.Services.Billing;

/// <summary>
/// Deterministic resolver for financial, tax, legal-entity, compliance, and FX configuration.
/// Uses <see cref="IConfigurationConsistencyService"/> so every read is verified against
/// authoritative PostgreSQL <c>ConfigurationScopeEpoch</c> rows.
/// </summary>
public sealed class FinancialConfigurationResolver : IFinancialConfigurationResolver
{
    private readonly IApplicationDbContext _db;
    private readonly IConfigurationConsistencyService _consistency;
    private readonly IFxConversionService _fxConversionService;

    public FinancialConfigurationResolver(
        IApplicationDbContext db,
        IConfigurationConsistencyService consistency,
        IFxConversionService fxConversionService)
    {
        _db = db;
        _consistency = consistency;
        _fxConversionService = fxConversionService;
    }

    public async Task<ResolvedConfigurationResult<ResolvedFinancialConfiguration>> ResolveAsync(
        FinancialResolutionRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.ClientId == Guid.Empty)
        {
            throw new DomainException("ClientId is required for financial configuration resolution.", "CLIENT_ID_REQUIRED");
        }

        var asOf = TaxRateRule.NormalizeUtc(request.EffectiveAtUtc ?? DateTime.UtcNow);
        var normActivity = string.IsNullOrWhiteSpace(request.ActivityCategory)
            ? null
            : request.ActivityCategory.Trim().ToUpperInvariant();

        // 1. Resolve physical Facility (if supplied) separately from issuing LegalEntity
        Facility? facility = null;
        if (request.FacilityId.HasValue && request.FacilityId.Value != Guid.Empty)
        {
            facility = await _db.Facilities
                .AsNoTracking()
                .FirstOrDefaultAsync(f => f.Id == request.FacilityId.Value && !f.IsDeleted && f.IsActive, cancellationToken)
                ?? throw new DomainException($"Facility '{request.FacilityId.Value}' was not found or is inactive.", "FACILITY_NOT_FOUND_OR_INACTIVE");
        }

        var targetLegalEntityId = request.LegalEntityId ?? facility?.DefaultLegalEntityId;
        if (!targetLegalEntityId.HasValue || targetLegalEntityId.Value == Guid.Empty)
        {
            throw new DomainException("An active issuing LegalEntity is required for financial configuration resolution.", "MISSING_LEGAL_ENTITY");
        }

        // 2. Load LegalEntity via authoritative epoch-verified cache/DB path
        var leDiag = await _consistency.GetOrLoadVerifiedWithDiagnosticsAsync(
            ConfigurationScopeType.LegalEntity,
            targetLegalEntityId.Value.ToString("D").ToUpperInvariant(),
            "financial_legal_entity",
            async (db, ct) => await db.LegalEntities
                .AsNoTracking()
                .FirstOrDefaultAsync(le => le.Id == targetLegalEntityId.Value && !le.IsDeleted && le.IsActive, ct),
            cancellationToken: cancellationToken);

        var legalEntity = leDiag.Value
            ?? throw new DomainException($"LegalEntity '{targetLegalEntityId.Value}' was not found or is inactive.", "LEGAL_ENTITY_NOT_FOUND_OR_INACTIVE");

        var sellerCountry = TaxJurisdiction.NormalizeCountry(legalEntity.CountryCode);

        // 3. Load Client & ClientTaxProfiles via Client-scoped epoch-verified path
        var clientDiag = await _consistency.GetOrLoadVerifiedWithDiagnosticsAsync(
            ConfigurationScopeType.Client,
            request.ClientId.ToString("D").ToUpperInvariant(),
            "financial_client_tax_bundle",
            async (db, ct) =>
            {
                var client = await db.Clients
                    .AsNoTracking()
                    .FirstOrDefaultAsync(c => c.Id == request.ClientId && !c.IsDeleted && c.Status == ClientStatus.Active, ct);
                var profiles = await db.ClientTaxProfiles
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .Where(p => p.ClientId == request.ClientId && !p.IsDeleted && p.IsActive)
                    .OrderBy(p => p.EffectiveFromUtc)
                    .ToListAsync(ct);
                return new ClientTaxBundle(client, profiles);
            },
            tenantId: request.ClientId,
            cancellationToken: cancellationToken);

        var client = clientDiag.Value.Client
            ?? throw new DomainException($"Client '{request.ClientId}' was not found or is inactive.", "CLIENT_NOT_FOUND_OR_INACTIVE");

        // 4. Load Country-scoped TaxJurisdictions, TaxRateRules, and CountryCompliancePolicies
        var countryDiag = await _consistency.GetOrLoadVerifiedWithDiagnosticsAsync(
            ConfigurationScopeType.Country,
            sellerCountry,
            "financial_country_tax_bundle",
            async (db, ct) =>
            {
                var jurisdictions = await db.TaxJurisdictions
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .Where(j => j.CountryCode == sellerCountry && !j.IsDeleted && j.IsActive)
                    .OrderBy(j => j.JurisdictionCode)
                    .ToListAsync(ct);

                var jurIds = jurisdictions.Select(j => j.Id).ToArray();
                var rules = jurIds.Length == 0
                    ? new List<TaxRateRule>()
                    : await db.TaxRateRules
                        .IgnoreQueryFilters()
                        .AsNoTracking()
                        .Where(r => jurIds.Contains(r.TaxJurisdictionId) && !r.IsDeleted && r.IsActive)
                        .OrderBy(r => r.RuleCode)
                        .ToListAsync(ct);

                var policies = await db.CountryCompliancePolicies
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .Where(p => p.CountryCode == sellerCountry && p.IsActive && p.ApprovalStatus == CompliancePolicyApprovalStatus.VerifiedApproved)
                    .OrderByDescending(p => p.Version)
                    .ToListAsync(ct);

                return new CountryTaxBundle(jurisdictions, rules, policies);
            },
            cancellationToken: cancellationToken);

        // 5. Resolve ClientTaxProfile for country, optional jurisdiction, and effective date
        var matchingProfiles = clientDiag.Value.Profiles
            .Where(p => string.Equals(p.CountryCode, sellerCountry, StringComparison.OrdinalIgnoreCase)
                        && p.EffectiveFromUtc <= asOf
                        && (!p.EffectiveToUtc.HasValue || p.EffectiveToUtc.Value > asOf)
                        && (!request.TaxJurisdictionId.HasValue || p.TaxJurisdictionId == request.TaxJurisdictionId.Value))
            .ToList();

        ClientTaxProfile? selectedProfile = null;
        if (matchingProfiles.Count == 1)
        {
            selectedProfile = matchingProfiles[0];
        }
        else if (matchingProfiles.Count > 1)
        {
            var defaults = matchingProfiles.Where(p => p.IsDefaultForJurisdiction).ToList();
            if (defaults.Count == 1)
            {
                selectedProfile = defaults[0];
            }
            else if (request.RequireTaxRule)
            {
                throw new DomainException(
                    $"Multiple active ClientTaxProfiles match Client '{client.AccountCode}' in country '{sellerCountry}' at '{asOf:O}'.",
                    "AMBIGUOUS_CLIENT_TAX_PROFILE");
            }
        }

        if (request.RequireTaxRule && selectedProfile != null && selectedProfile.ExemptionStatus == TaxExemptionStatus.Exempt)
        {
            var hasValidCert = !string.IsNullOrWhiteSpace(selectedProfile.ExemptionCertificateNumber)
                && (!selectedProfile.ExemptionCertificateExpiresAtUtc.HasValue || selectedProfile.ExemptionCertificateExpiresAtUtc.Value > asOf);
            if (!hasValidCert)
            {
                throw new DomainException(
                    $"Client '{client.AccountCode}' claims Exempt status without a valid non-expired exemption certificate at '{asOf:O}'.",
                    "INVALID_TAX_EXEMPTION_CERTIFICATE");
            }
        }

        // 6. Resolve TaxJurisdiction
        TaxJurisdiction? jurisdiction = null;
        var targetJurId = request.TaxJurisdictionId ?? selectedProfile?.TaxJurisdictionId;
        if (targetJurId.HasValue)
        {
            jurisdiction = countryDiag.Value.Jurisdictions.FirstOrDefault(j => j.Id == targetJurId.Value);
            if (jurisdiction == null && request.RequireTaxRule)
            {
                var existsOtherCountry = await _db.TaxJurisdictions
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .AnyAsync(j => j.Id == targetJurId.Value && !j.IsDeleted && j.IsActive && j.CountryCode != sellerCountry, cancellationToken);
                throw existsOtherCountry
                    ? new DomainException($"TaxJurisdiction '{targetJurId.Value}' does not belong to LegalEntity country '{sellerCountry}'.", "TAX_JURISDICTION_COUNTRY_MISMATCH")
                    : new DomainException($"TaxJurisdiction '{targetJurId.Value}' was not found or is inactive.", "TAX_JURISDICTION_NOT_FOUND_OR_INACTIVE");
            }
        }
        else
        {
            var national = countryDiag.Value.Jurisdictions
                .Where(j => j.JurisdictionLevel == TaxJurisdictionLevel.National)
                .ToList();
            var candidates = national.Count > 0 ? national : countryDiag.Value.Jurisdictions;
            if (candidates.Count == 1)
            {
                jurisdiction = candidates[0];
            }
            else if (candidates.Count > 1 && request.RequireTaxRule)
            {
                throw new DomainException($"Multiple active TaxJurisdictions exist for country '{sellerCountry}'; specify TaxJurisdictionId or configure a ClientTaxProfile.", "AMBIGUOUS_TAX_JURISDICTION");
            }
            else if (candidates.Count == 0 && request.RequireTaxRule)
            {
                throw new DomainException($"No active TaxJurisdiction is configured for country '{sellerCountry}'.", "MISSING_TAX_JURISDICTION");
            }
        }

        // 7. Deterministic TaxRateRule resolution (explicit 4-tier specificity)
        TaxRateRule? selectedRule = null;
        string? matchTier = null;
        if (request.RequireTaxRule)
        {
            if (jurisdiction == null)
            {
                throw new DomainException($"No active TaxJurisdiction is configured for country '{sellerCountry}'.", "MISSING_TAX_JURISDICTION");
            }

            var targetExemption = selectedProfile?.ExemptionStatus ?? TaxExemptionStatus.Taxable;
            var eligibleRules = countryDiag.Value.Rules
                .Where(r => r.TaxJurisdictionId == jurisdiction.Id
                            && r.EffectiveFromUtc <= asOf
                            && (!r.EffectiveToUtc.HasValue || r.EffectiveToUtc.Value > asOf)
                            && r.ExemptionTreatment == targetExemption
                            && (!r.LegalEntityId.HasValue || r.LegalEntityId.Value == legalEntity.Id)
                            && (r.ApplicableActivityCategory == null || (normActivity != null && string.Equals(r.ApplicableActivityCategory, normActivity, StringComparison.OrdinalIgnoreCase))))
                .Select(r => new
                {
                    Rule = r,
                    Tier = ComputeSpecificityTier(r, legalEntity.Id, normActivity),
                })
                .ToList();

            if (eligibleRules.Count == 0)
            {
                throw new DomainException(
                    $"No active TaxRateRule found for jurisdiction '{jurisdiction.JurisdictionCode}', LegalEntity '{legalEntity.LegalCode}', exemption '{targetExemption}', activity '{normActivity ?? "GENERAL"}' at '{asOf:O}'.",
                    "MISSING_TAX_RATE_RULE");
            }

            var bestTier = eligibleRules.Max(x => x.Tier);
            var topMatches = eligibleRules.Where(x => x.Tier == bestTier).Select(x => x.Rule).ToList();
            if (topMatches.Count > 1)
            {
                throw new DomainException(
                    $"Ambiguous TaxRateRules ({topMatches.Count}) matched tier {bestTier} for jurisdiction '{jurisdiction.JurisdictionCode}' at '{asOf:O}'.",
                    "AMBIGUOUS_TAX_RATE_RULE");
            }

            selectedRule = topMatches[0];
            if (selectedRule.CalculationBasis != TaxCalculationBasis.NetAmount)
            {
                throw new DomainException(
                    $"TaxCalculationBasis '{selectedRule.CalculationBasis}' on TaxRateRule '{selectedRule.RuleCode}' is not supported by invoice calculation.",
                    "UNSUPPORTED_TAX_CALCULATION_BASIS");
            }

            if (selectedRule.ExemptionTreatment == TaxExemptionStatus.ReverseCharge ||
                ((selectedRule.ExemptionTreatment == TaxExemptionStatus.ZeroRated || selectedRule.ExemptionTreatment == TaxExemptionStatus.Exempt) &&
                 selectedRule.RatePercentage != 0m))
            {
                throw new DomainException(
                    $"TaxExemptionTreatment '{selectedRule.ExemptionTreatment}' with rate {selectedRule.RatePercentage}% on TaxRateRule '{selectedRule.RuleCode}' is not supported.",
                    "UNSUPPORTED_TAX_EXEMPTION_TREATMENT");
            }

            matchTier = bestTier switch
            {
                4 => "ENTITY_AND_ACTIVITY",
                3 => "ENTITY_GENERAL_ACTIVITY",
                2 => "GENERAL_ENTITY_ACTIVITY",
                _ => "GENERAL_ENTITY_AND_ACTIVITY",
            };
        }

        // 8. CountryCompliancePolicy resolution by obligation, applicability, and effective date
        var effectivePolicies = countryDiag.Value.Policies
            .Where(p => p.EffectiveFromUtc <= asOf && (!p.EffectiveToUtc.HasValue || p.EffectiveToUtc.Value > asOf))
            .ToList();
        var activePolicy = SelectApplicablePolicy(
            effectivePolicies,
            request.CompliancePolicyCode,
            request.RequireTaxRule ? "BILLING" : "TRANSPORT",
            normActivity,
            request.RequireCompliancePolicy,
            sellerCountry,
            asOf);

        if (request.RequireCompliancePolicy && activePolicy == null)
        {
            throw new DomainException($"No active verified CountryCompliancePolicy found for country '{sellerCountry}' at '{asOf:O}'.", "MISSING_COMPLIANCE_POLICY");
        }

        // 9. Currency & FX validation
        var reportingCurrency = NormalizeCurrency(legalEntity.DefaultCurrencyCode);
        var txCurrency = NormalizeCurrency(string.IsNullOrWhiteSpace(request.TransactionCurrencyCode)
            ? reportingCurrency
            : request.TransactionCurrencyCode);

        var globalCurrencyDiag = await _consistency.GetOrLoadVerifiedWithDiagnosticsAsync(
            ConfigurationScopeType.Global,
            "GLOBAL",
            "financial_active_currencies",
            async (db, ct) => await db.Currencies
                .AsNoTracking()
                .Where(c => c.IsActive)
                .Select(c => c.CurrencyCode)
                .ToListAsync(ct),
            cancellationToken: cancellationToken);

        var activeCurrencies = new HashSet<string>(globalCurrencyDiag.Value, StringComparer.OrdinalIgnoreCase);
        if (!activeCurrencies.Contains(reportingCurrency))
        {
            throw new DomainException($"Reporting currency '{reportingCurrency}' is unknown or inactive.", "INACTIVE_OR_UNKNOWN_CURRENCY");
        }

        if (!activeCurrencies.Contains(txCurrency))
        {
            throw new DomainException($"Transaction currency '{txCurrency}' is unknown or inactive.", "INACTIVE_OR_UNKNOWN_CURRENCY");
        }

        decimal exchangeRate = 1m;
        Guid? fxRateRecordId = null;
        string? fxSourceAuthority = null;
        DateTime? fxEffectiveDateUtc = null;
        if (!string.Equals(txCurrency, reportingCurrency, StringComparison.OrdinalIgnoreCase))
        {
            var fx = await _fxConversionService.ConvertAmountAsync(
                1m,
                txCurrency,
                reportingCurrency,
                asOf,
                FxRateType.Mid,
                asOf,
                cancellationToken: cancellationToken);
            exchangeRate = fx.EffectiveUnitRate;
            fxRateRecordId = fx.SourceRecordId;
            fxSourceAuthority = fx.SourceAuthority;
            fxEffectiveDateUtc = fx.EffectiveDateUtc;
        }

        var sellerAddress = FormatAddress(
            legalEntity.RegisteredAddressLine1,
            legalEntity.RegisteredAddressLine2,
            legalEntity.RegisteredCity,
            legalEntity.RegisteredStateOrProvince,
            legalEntity.RegisteredPostalCode,
            sellerCountry);

        var buyerAddress = FormatAddress(
            client.BillingAddressLine1,
            client.BillingAddressLine2,
            client.BillingCity,
            client.BillingStateOrProvince,
            client.BillingPostalCode,
            client.BillingCountryCode);

        var staleEvicted = countryDiag.StaleCacheEvicted || leDiag.StaleCacheEvicted || clientDiag.StaleCacheEvicted;
        var resolved = new ResolvedFinancialConfiguration(
            ClientId: client.Id,
            FacilityId: facility?.Id,
            FacilityCode: facility?.FacilityCode,
            FacilityCountryCode: facility?.CountryCode,
            LegalEntityId: legalEntity.Id,
            LegalCode: legalEntity.LegalCode,
            LegalName: legalEntity.LegalName,
            SellerCountryCode: sellerCountry,
            SellerTaxIdentifierType: legalEntity.TaxIdentifierType,
            SellerTaxRegistrationNumber: legalEntity.TaxRegistrationNumber,
            SellerAddressSnapshot: sellerAddress ?? string.Empty,
            IsCbmsMandated: legalEntity.IsCbmsMandated,
            LegalEntityConfigRevision: legalEntity.ConfigRevision,
            ClientTaxProfileId: selectedProfile?.Id,
            ClientTaxProfileConfigRevision: selectedProfile?.ConfigRevision,
            BuyerLegalNameSnapshot: client.CompanyName,
            BuyerAddressSnapshot: buyerAddress,
            BuyerTaxIdentifierType: selectedProfile?.TaxIdentifierType,
            BuyerTaxRegistrationNumber: selectedProfile?.TaxRegistrationNumber ?? client.TaxRegistrationNumber,
            BuyerExemptionStatus: selectedProfile?.ExemptionStatus ?? TaxExemptionStatus.Taxable,
            BuyerExemptionCertificateNumber: selectedProfile?.ExemptionCertificateNumber,
            TaxJurisdictionId: jurisdiction?.Id,
            TaxJurisdictionCode: jurisdiction?.JurisdictionCode,
            TaxJurisdictionConfigRevision: jurisdiction?.ConfigRevision,
            TaxRateRuleId: selectedRule?.Id,
            TaxRateRuleCode: selectedRule?.RuleCode,
            TaxRateRuleConfigRevision: selectedRule?.ConfigRevision,
            TaxType: selectedRule?.TaxType,
            TaxExemptionTreatment: selectedRule?.ExemptionTreatment,
            TaxCalculationBasis: selectedRule?.CalculationBasis,
            TaxRatePercentage: selectedRule?.RatePercentage,
            TaxRuleMatchTier: matchTier,
            CompliancePolicyId: activePolicy?.Id,
            CompliancePolicyCode: activePolicy?.PolicyCode,
            CompliancePolicyVersion: activePolicy?.Version,
            TransactionCurrencyCode: txCurrency,
            ReportingCurrencyCode: reportingCurrency,
            ExchangeRate: exchangeRate,
            FxRateRecordId: fxRateRecordId,
            FxSourceAuthority: fxSourceAuthority,
            FxEffectiveDateUtc: fxEffectiveDateUtc,
            CountryEpoch: countryDiag.AuthoritativeEpoch,
            LegalEntityEpoch: leDiag.AuthoritativeEpoch,
            ClientEpoch: clientDiag.AuthoritativeEpoch,
            StaleCacheEvicted: staleEvicted,
            EffectiveAtUtc: asOf);

        return new ResolvedConfigurationResult<ResolvedFinancialConfiguration>(
            EffectiveValue: resolved,
            ResolutionState: ConfigResolutionState.ExplicitValue,
            SourceScope: selectedRule?.LegalEntityId.HasValue == true ? ConfigScope.LegalEntity : ConfigScope.Country,
            SourceEntityId: selectedRule?.Id ?? legalEntity.Id,
            EffectiveVersion: 1,
            EffectiveFromUtc: new DateTimeOffset(selectedRule?.EffectiveFromUtc ?? asOf, TimeSpan.Zero),
            EffectiveToUtc: selectedRule?.EffectiveToUtc.HasValue == true ? new DateTimeOffset(selectedRule.EffectiveToUtc.Value, TimeSpan.Zero) : null,
            ResolvedAtUtc: DateTimeOffset.UtcNow,
            AppliedConstraints: new[]
            {
                $"country_epoch:{countryDiag.AuthoritativeEpoch}",
                $"legal_entity_epoch:{leDiag.AuthoritativeEpoch}",
                $"client_epoch:{clientDiag.AuthoritativeEpoch}",
                $"stale_evicted:{staleEvicted}",
            },
            StatutorySourceRef: selectedRule?.StatutoryReference ?? activePolicy?.StatutorySourceRef,
            ApprovalStatus: activePolicy?.ApprovalStatus.ToString(),
            SourceEntityCode: selectedRule?.RuleCode ?? legalEntity.LegalCode,
            ConfigRevision: selectedRule?.ConfigRevision ?? legalEntity.ConfigRevision);
    }

    private static CountryCompliancePolicy? SelectApplicablePolicy(
        List<CountryCompliancePolicy> effectivePolicies,
        string? requestedPolicyCode,
        string operationObligation,
        string? normActivity,
        bool requireCompliancePolicy,
        string sellerCountry,
        DateTime asOf)
    {
        if (!string.IsNullOrWhiteSpace(requestedPolicyCode))
        {
            var normCode = requestedPolicyCode.Trim().ToUpperInvariant();
            var explicitMatches = effectivePolicies
                .Where(p => string.Equals(p.PolicyCode, normCode, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(p => p.Version)
                .ToList();
            if (explicitMatches.Count == 0)
            {
                return null;
            }

            var chosen = explicitMatches[0];
            if (!EvaluateCombinedPredicate(chosen.ApplicabilityPredicateJson, operationObligation, normActivity, out var isUnsupported))
            {
                throw new DomainException(
                    isUnsupported
                        ? $"Compliance policy '{chosen.PolicyCode}' has an invalid or unsupported applicability predicate."
                        : $"Compliance policy '{chosen.PolicyCode}' is not applicable to '{operationObligation}' / '{normActivity ?? "GENERAL"}'.",
                    isUnsupported ? "UNSUPPORTED_COMPLIANCE_PREDICATE" : "INCOMPATIBLE_COMPLIANCE_POLICY_APPLICABILITY");
            }

            return chosen;
        }

        var obligationMatches = new List<CountryCompliancePolicy>();
        foreach (var p in effectivePolicies)
        {
            if (IsGeneralPredicate(p.ApplicabilityPredicateJson))
            {
                continue;
            }

            if (EvaluateCombinedPredicate(p.ApplicabilityPredicateJson, operationObligation, normActivity, out var isUnsupported))
            {
                obligationMatches.Add(p);
            }
            else if (isUnsupported && requireCompliancePolicy)
            {
                throw new DomainException(
                    $"Compliance policy '{p.PolicyCode}' has an invalid or unsupported applicability predicate.",
                    "UNSUPPORTED_COMPLIANCE_PREDICATE");
            }
        }

        if (obligationMatches.Count > 0)
        {
            var distinctCodes = obligationMatches.Select(p => p.PolicyCode).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (distinctCodes.Count == 1)
            {
                return obligationMatches.OrderByDescending(p => p.Version).First();
            }

            if (requireCompliancePolicy)
            {
                throw new DomainException(
                    $"Multiple active CountryCompliancePolicies match obligation '{operationObligation}' in country '{sellerCountry}' at '{asOf:O}'.",
                    "AMBIGUOUS_COMPLIANCE_POLICY");
            }
            return null;
        }

        // General/unscoped policies (empty/{}) apply only if there is a single distinct PolicyCode
        var generalPolicies = effectivePolicies
            .Where(p => IsGeneralPredicate(p.ApplicabilityPredicateJson))
            .ToList();
        var generalCodes = generalPolicies.Select(p => p.PolicyCode).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (generalCodes.Count == 1)
        {
            return generalPolicies.OrderByDescending(p => p.Version).First();
        }

        if (generalCodes.Count > 1 && requireCompliancePolicy)
        {
            throw new DomainException(
                $"Multiple general CountryCompliancePolicies exist for country '{sellerCountry}' at '{asOf:O}'; specify CompliancePolicyCode.",
                "AMBIGUOUS_COMPLIANCE_POLICY");
        }

        return null;
    }

    private static bool EvaluateCombinedPredicate(string? predicateJson, string operationObligation, string? normActivity, out bool isUnsupported)
    {
        isUnsupported = false;
        if (IsGeneralPredicate(predicateJson))
        {
            return true;
        }

        try
        {
            using var doc = JsonDocument.Parse(predicateJson!);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                isUnsupported = true;
                return false;
            }

            bool hasSupportedCondition = false;
            bool hasOtherProperties = false;

            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Name is "obligation" or "documentType" or "operationType")
                {
                    if (prop.Value.ValueKind != JsonValueKind.String)
                    {
                        isUnsupported = true;
                        return false;
                    }
                    hasSupportedCondition = true;
                    var val = prop.Value.GetString()?.Trim().ToUpperInvariant();
                    var matchesObligation = val == operationObligation ||
                        (operationObligation == "BILLING" && (val is "INVOICE" or "CBMS")) ||
                        (operationObligation == "TRANSPORT" && (val is "SHIPMENT" or "BOL" or "VCTS"));
                    if (!matchesObligation)
                    {
                        return false;
                    }
                }
                else if (prop.Name == "activityCategory")
                {
                    if (prop.Value.ValueKind != JsonValueKind.String)
                    {
                        isUnsupported = true;
                        return false;
                    }
                    hasSupportedCondition = true;
                    if (normActivity == null || !string.Equals(prop.Value.GetString()?.Trim(), normActivity, StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }
                }
                else
                {
                    hasOtherProperties = true;
                }
            }

            if (hasOtherProperties)
            {
                if (!ReferenceMappings.TryParsePredicate(predicateJson, out var parsed, out _) || parsed == null)
                {
                    isUnsupported = true;
                    return false;
                }

                if (parsed.RequiredBusinessClassifications.Count > 0 ||
                    parsed.ExemptBusinessClassifications.Count > 0 ||
                    parsed.RequiredCargoClasses.Count > 0 ||
                    parsed.ExemptCargoClasses.Count > 0)
                {
                    isUnsupported = true;
                    return false;
                }
            }

            if (!hasSupportedCondition)
            {
                isUnsupported = true;
                return false;
            }

            return true;
        }
        catch (JsonException)
        {
            isUnsupported = true;
            return false;
        }
    }

    private static string? FormatAddress(string? line1, string? line2, string? city, string? state, string? postal, string? country)
    {
        var parts = new[] { line1, line2, city, state, postal, country }
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s!.Trim())
            .ToArray();
        return parts.Length == 0 ? null : string.Join(", ", parts);
    }

    private static bool IsGeneralPredicate(string? predicateJson)
    {
        if (string.IsNullOrWhiteSpace(predicateJson)) return true;
        try
        {
            using var doc = JsonDocument.Parse(predicateJson);
            return doc.RootElement.ValueKind == JsonValueKind.Object && !doc.RootElement.EnumerateObject().Any();
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static int ComputeSpecificityTier(TaxRateRule rule, Guid legalEntityId, string? normActivity)
    {
        var matchesEntity = rule.LegalEntityId.HasValue && rule.LegalEntityId.Value == legalEntityId;
        var matchesActivity = normActivity != null && !string.IsNullOrWhiteSpace(rule.ApplicableActivityCategory);
        return (matchesEntity, matchesActivity) switch
        {
            (true, true) => 4,
            (true, false) => 3,
            (false, true) => 2,
            (false, false) => 1,
        };
    }

    private static string NormalizeCurrency(string? code)
        => string.IsNullOrWhiteSpace(code) ? string.Empty : code.Trim().ToUpperInvariant();

    private sealed record ClientTaxBundle(Client? Client, List<ClientTaxProfile> Profiles);
    private sealed record CountryTaxBundle(List<TaxJurisdiction> Jurisdictions, List<TaxRateRule> Rules, List<CountryCompliancePolicy> Policies);
}
