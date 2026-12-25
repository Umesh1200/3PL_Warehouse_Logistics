using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Entities.Analytics;
using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Infrastructure.Services.Analytics;

/// <summary>
/// Phase 7.5.2 (P752-F01/F02): Authoritative multi-country slotting economics and Phase 7.5.1B ABC provenance resolver.
/// Separates configured policy source currency from effective scope reporting currency, validates currencies against
/// active CurrencyMaster records, never relabels legacy NULL-currency policies, never substitutes hardcoded monetary
/// defaults (25/30/50/100), and marks economic evaluation explicitly Unavailable when authoritative inputs are missing
/// while preserving valid non-monetary suitability.
/// </summary>
public sealed record ResolvedSlottingEconomicContext
{
    public bool IsEconomicEvaluationAvailable { get; init; }
    /// <summary>Effective reporting currency code (target scope currency or policy currency when identical).</summary>
    public string? CurrencyCode { get; init; }
    /// <summary>Authoritative source currency code configured on the SlottingPolicy.</summary>
    public string? SourceCurrencyCode { get; init; }
    /// <summary>Authoritative FX multiplier applied from SourceCurrencyCode to CurrencyCode (1.0 when identical).</summary>
    public decimal? AppliedFxRate { get; init; }
    /// <summary>EffectiveFromUtc of the approved FxRateRecord when cross-currency conversion was applied.</summary>
    public DateTime? FxRateEffectiveDateUtc { get; init; }
    /// <summary>Provenance of economic cost rates (e.g. PolicyExplicit, PolicyConfigured, Unavailable*).</summary>
    public string? EconomicCostBasis { get; init; }
    public string Status { get; init; } = "Evaluated";
    public string? Reason { get; init; }
    public decimal FxMultiplier { get; init; } = 1.0m;
    public string FacilityTimezone { get; init; } = "UTC";
    public string FacilityLocalDate { get; init; } = string.Empty;

    public decimal LaborHourlyRate { get; init; }
    public decimal MinLaborSavings { get; init; }
    public decimal HandlingCostPerUnit { get; init; }
    public decimal HeavyHandlingSurchargePerTier { get; init; }
    public decimal BaseDisruptionCost { get; init; }
    public decimal GoldenZoneOpportunityGain { get; init; }
    public decimal TargetMonthlySavings { get; init; }
    public decimal MaxAcceptableRelocationCost { get; init; }
    public decimal MaxAcceptableDisruptionCost { get; init; }
    public bool UseTotalRelocationCostForDisruptionPenalty { get; init; }
    public decimal AmortizationMonths { get; init; } = 3.0m;
}

public sealed record ResolvedAbcProvenance
{
    public AbcClassificationCategory EffectiveAbcClass { get; init; }
    /// <summary>Display label ("ClassA", "ClassB", "ClassC", or "Unclassified" when neither authoritative monetary ABC nor valid physical/velocity evidence exists).</summary>
    public string EffectiveAbcLabel { get; init; } = "Unclassified";
    public InventoryMovementVelocityCategory EffectiveVelocityCategory { get; init; }
    public string VelocityTrend { get; init; } = "Stable";
    public int TotalPicks { get; init; }
    public decimal PickFreqPerDay { get; init; }
    public decimal DailyDemandVelocity { get; init; }
    public bool IsStaleOrMissing { get; init; }
    public string ClassificationSource { get; init; } = "AuthoritativeProjection";
    public DateTime? CalculatedAtUtc { get; init; }
    public int? AgeDays { get; init; }
    public bool IsUnrankedMonetary { get; init; }
    public string? ValuationStatus { get; init; }
    public string? CurrencyCode { get; init; }
    public string ProvenanceNote { get; init; } = string.Empty;
}

public static class SlottingEconomicContextResolver
{
    private static readonly HashSet<string> UnrankedValuationStatuses = new(StringComparer.OrdinalIgnoreCase)
    {
        "CostUnavailable",
        "CurrencyUnspecified",
        "MovementCurrencyUnavailable",
        "HistoricalProvenanceUnavailable"
    };

    public static Task<ResolvedSlottingEconomicContext> ResolveAsync(
        IApplicationDbContext dbContext,
        Warehouse3PL.Application.Common.Models.SlottingPolicyDto policyDto,
        Guid facilityId,
        Guid? clientId,
        DateTime asOfDateUtc,
        CancellationToken ct)
    {
        var adapter = new SlottingPolicy
        {
            Id = policyDto.Id,
            Name = policyDto.Name,
            CurrencyCode = policyDto.CurrencyCode,
            EconomicCostBasis = policyDto.EconomicCostBasis,
            HasExplicitEconomicRates = policyDto.HasExplicitEconomicRates,
            LaborHourlyRateUsd = policyDto.LaborHourlyRateUsd,
            MinLaborSavingsUsd = policyDto.MinLaborSavingsUsd,
            HandlingCostPerUnitUsd = policyDto.HandlingCostPerUnitUsd,
            HeavyHandlingSurchargePerTierUsd = policyDto.HeavyHandlingSurchargePerTierUsd,
            BaseDisruptionCostUsd = policyDto.BaseDisruptionCostUsd,
            GoldenZoneOpportunityGainUsd = policyDto.GoldenZoneOpportunityGainUsd,
            TargetMonthlySavingsUsd = policyDto.TargetMonthlySavingsUsd,
            MaxAcceptableRelocationCostUsd = policyDto.MaxAcceptableRelocationCostUsd,
            MaxAcceptableDisruptionCostUsd = policyDto.MaxAcceptableDisruptionCostUsd,
            UseTotalRelocationCostForDisruptionPenalty = policyDto.UseTotalRelocationCostForDisruptionPenalty,
            AmortizationMonths = policyDto.AmortizationMonths
        };
        return ResolveAsync(dbContext, adapter, facilityId, clientId, asOfDateUtc, ct);
    }

    public static async Task<bool> IsCurrencyActiveInMasterAsync(
        IApplicationDbContext dbContext,
        string currencyCode,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(currencyCode)) return false;
        var norm = currencyCode.Trim().ToUpperInvariant();
        if (norm.Length != 3 || !norm.All(char.IsAsciiLetterUpper)) return false;

        // P752-F01-R01: Strictly fail closed — NEVER return true when CurrencyMaster is empty or missing an active record.
        return await dbContext.Currencies
            .AsNoTracking()
            .AnyAsync(c => c.CurrencyCode == norm && c.IsActive, ct);
    }

    public static async Task<ResolvedSlottingEconomicContext> ResolveAsync(
        IApplicationDbContext dbContext,
        SlottingPolicy policy,
        Guid facilityId,
        Guid? clientId,
        DateTime asOfDateUtc,
        CancellationToken ct)
    {
        var facility = await dbContext.Facilities
            .AsNoTracking()
            .Where(f => f.Id == facilityId && !f.IsDeleted)
            .Select(f => new
            {
                f.Id,
                f.DefaultCurrencyCode,
                f.CountryCode,
                f.Timezone,
                f.DefaultLegalEntityId
            })
            .FirstOrDefaultAsync(ct);

        string tzId = string.IsNullOrWhiteSpace(facility?.Timezone) ? "UTC" : facility!.Timezone!.Trim();
        string localDate;
        try
        {
            var tz = TimeZoneInfo.FindSystemTimeZoneById(tzId);
            localDate = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, tz).ToString("yyyy-MM-dd");
        }
        catch
        {
            localDate = DateTime.UtcNow.ToString("yyyy-MM-dd");
        }

        string? clientCurrency = null;
        if (clientId.HasValue && clientId.Value != Guid.Empty)
        {
            clientCurrency = await dbContext.Clients
                .AsNoTracking()
                .Where(c => c.Id == clientId.Value && !c.IsDeleted)
                .Select(c => c.Currency)
                .FirstOrDefaultAsync(ct);
        }

        string? legalEntityCurrency = null;
        if (facility?.DefaultLegalEntityId != null)
        {
            legalEntityCurrency = await dbContext.LegalEntities
                .AsNoTracking()
                .Where(le => le.Id == facility.DefaultLegalEntityId.Value)
                .Select(le => le.DefaultCurrencyCode)
                .FirstOrDefaultAsync(ct);
        }

        string? countryProfileCurrency = null;
        if (!string.IsNullOrWhiteSpace(facility?.CountryCode))
        {
            var cc = facility!.CountryCode.Trim().ToUpperInvariant();
            countryProfileCurrency = await dbContext.CountryProfiles
                .AsNoTracking()
                .Where(cp => cp.CountryCode == cc && cp.IsActive)
                .Select(cp => cp.DefaultCurrencyCode)
                .FirstOrDefaultAsync(ct);
        }

        static string? NormalizeCurrency(string? c) =>
            string.IsNullOrWhiteSpace(c) ? null : c.Trim().ToUpperInvariant();

        string? sourceCurrency = NormalizeCurrency(policy.CurrencyCode);
        string? targetCurrency = NormalizeCurrency(clientCurrency)
            ?? NormalizeCurrency(facility?.DefaultCurrencyCode)
            ?? NormalizeCurrency(legalEntityCurrency)
            ?? NormalizeCurrency(countryProfileCurrency);

        string? reportingCurrency = targetCurrency ?? sourceCurrency;

        // 1. Missing currency altogether -> fail closed, never fabricate USD.
        if (string.IsNullOrWhiteSpace(reportingCurrency) && string.IsNullOrWhiteSpace(sourceCurrency))
        {
            return new ResolvedSlottingEconomicContext
            {
                IsEconomicEvaluationAvailable = false,
                CurrencyCode = null,
                SourceCurrencyCode = null,
                EconomicCostBasis = "UnavailableMissingCurrency",
                Status = "UnavailableMissingCurrency",
                Reason = "No authoritative currency configured on SlottingPolicy, Client, Facility, LegalEntity, or CountryProfile. Non-monetary suitability preserved; economic valuation marked Unavailable.",
                FacilityTimezone = tzId,
                FacilityLocalDate = localDate
            };
        }

        // 2. P752-F01: Legacy / unconfigured policy with NULL source currency MUST NOT be relabeled as targetCurrency (NPR/EUR/USD).
        if (string.IsNullOrWhiteSpace(sourceCurrency))
        {
            return new ResolvedSlottingEconomicContext
            {
                IsEconomicEvaluationAvailable = false,
                CurrencyCode = reportingCurrency,
                SourceCurrencyCode = null,
                EconomicCostBasis = "UnavailableUnknownPolicyCurrency",
                Status = "UnavailableUnknownPolicyCurrency",
                Reason = $"SlottingPolicy '{policy.Name}' has no authoritative persisted source currency (legacy/unconfigured provenance). Policy rates cannot be relabeled as {reportingCurrency ?? "an assumed currency"}. Non-monetary suitability preserved; economic valuation marked Unavailable.",
                FacilityTimezone = tzId,
                FacilityLocalDate = localDate
            };
        }

        // 3. P752-F01: Validate configured sourceCurrency (and targetCurrency when present) against active CurrencyMaster.
        if (!await IsCurrencyActiveInMasterAsync(dbContext, sourceCurrency, ct))
        {
            return new ResolvedSlottingEconomicContext
            {
                IsEconomicEvaluationAvailable = false,
                CurrencyCode = reportingCurrency,
                SourceCurrencyCode = sourceCurrency,
                EconomicCostBasis = "UnavailableInvalidCurrency",
                Status = "UnavailableInvalidCurrency",
                Reason = $"Policy source currency '{sourceCurrency}' is not an active currency in the authoritative Currency reference master. Non-monetary suitability preserved; economic valuation marked Unavailable.",
                FacilityTimezone = tzId,
                FacilityLocalDate = localDate
            };
        }

        if (!string.IsNullOrWhiteSpace(targetCurrency) &&
            !string.Equals(targetCurrency, sourceCurrency, StringComparison.OrdinalIgnoreCase) &&
            !await IsCurrencyActiveInMasterAsync(dbContext, targetCurrency, ct))
        {
            return new ResolvedSlottingEconomicContext
            {
                IsEconomicEvaluationAvailable = false,
                CurrencyCode = targetCurrency,
                SourceCurrencyCode = sourceCurrency,
                EconomicCostBasis = "UnavailableInvalidCurrency",
                Status = "UnavailableInvalidCurrency",
                Reason = $"Target scope reporting currency '{targetCurrency}' is not an active currency in the authoritative Currency reference master. Non-monetary suitability preserved; economic valuation marked Unavailable.",
                FacilityTimezone = tzId,
                FacilityLocalDate = localDate
            };
        }

        // 4. P752-F02-R01: Require explicit authoritative economic rate provenance.
        // Treat HasExplicitEconomicRates == null as unknown historical provenance (fail closed),
        // and HasExplicitEconomicRates == false or incomplete/zero required denominators as unavailable.
        if (policy.HasExplicitEconomicRates == null)
        {
            return new ResolvedSlottingEconomicContext
            {
                IsEconomicEvaluationAvailable = false,
                CurrencyCode = reportingCurrency,
                SourceCurrencyCode = sourceCurrency,
                EconomicCostBasis = "UnavailableUnknownEconomicProvenance",
                Status = "UnavailableUnknownEconomicProvenance",
                Reason = $"SlottingPolicy '{policy.Name}' has unknown economic rate provenance (HasExplicitEconomicRates is NULL). Legacy/inherited numerical defaults cannot be treated as authoritative rates. Non-monetary suitability preserved; economic valuation marked Unavailable.",
                FacilityTimezone = tzId,
                FacilityLocalDate = localDate
            };
        }

        if (policy.HasExplicitEconomicRates == false ||
            string.Equals(policy.EconomicCostBasis, "Unavailable", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(policy.EconomicCostBasis, "UnavailableUnconfiguredPolicy", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(policy.EconomicCostBasis, "UnavailableIncompleteEconomicRates", StringComparison.OrdinalIgnoreCase) ||
            policy.LaborHourlyRateUsd <= 0m ||
            policy.TargetMonthlySavingsUsd <= 0m ||
            policy.MaxAcceptableRelocationCostUsd <= 0m ||
            policy.MaxAcceptableDisruptionCostUsd <= 0m)
        {
            return new ResolvedSlottingEconomicContext
            {
                IsEconomicEvaluationAvailable = false,
                CurrencyCode = reportingCurrency,
                SourceCurrencyCode = sourceCurrency,
                EconomicCostBasis = "UnavailableMissingCostRates",
                Status = "UnavailableMissingCostRates",
                Reason = $"Authoritative labor, relocation cost, and economic threshold rates are incomplete or unavailable for policy '{policy.Name}' ({sourceCurrency}). Non-monetary suitability preserved; economic valuation marked Unavailable.",
                FacilityTimezone = tzId,
                FacilityLocalDate = localDate
            };
        }

        // 5. Cross-currency conversion via authoritative VerifiedApproved FxRateRecord when sourceCurrency != targetCurrency
        decimal fxMultiplier = 1.0m;
        DateTime? fxEffectiveDateUtc = null;
        string effectiveReportingCurrency = reportingCurrency ?? sourceCurrency;
        string costBasis = string.IsNullOrWhiteSpace(policy.EconomicCostBasis)
            ? (policy.HasExplicitEconomicRates == true ? "PolicyExplicit" : "PolicyConfigured")
            : policy.EconomicCostBasis.Trim();
        string reason = $"Authoritative policy-configured rates in {sourceCurrency}";

        if (!string.IsNullOrWhiteSpace(targetCurrency) &&
            !string.Equals(sourceCurrency, targetCurrency, StringComparison.OrdinalIgnoreCase))
        {
            var fxRecord = await dbContext.FxRateRecords
                .AsNoTracking()
                .Where(r => r.BaseCurrencyCode == sourceCurrency &&
                            r.QuoteCurrencyCode == targetCurrency &&
                            r.IsActive &&
                            r.ApprovalStatus == FxRateApprovalStatus.VerifiedApproved &&
                            r.EffectiveFromUtc <= asOfDateUtc &&
                            (!r.EffectiveToUtc.HasValue || r.EffectiveToUtc.Value > asOfDateUtc))
                .OrderByDescending(r => r.EffectiveFromUtc)
                .FirstOrDefaultAsync(ct);

            decimal effectiveRate = fxRecord != null && fxRecord.MidRate > 0m
                ? fxRecord.MidRate / Math.Max(1, fxRecord.UnitMultiplier)
                : 0m;

            if (fxRecord == null || effectiveRate <= 0m)
            {
                return new ResolvedSlottingEconomicContext
                {
                    IsEconomicEvaluationAvailable = false,
                    CurrencyCode = targetCurrency,
                    SourceCurrencyCode = sourceCurrency,
                    EconomicCostBasis = "UnavailableFxRate",
                    Status = "UnavailableFxRate",
                    Reason = $"Policy rates are denominated in {sourceCurrency}, target scope reporting currency is {targetCurrency}, and no authoritative VerifiedApproved FX rate exists as of {asOfDateUtc:yyyy-MM-dd} UTC. Non-monetary suitability preserved; economic valuation marked Unavailable.",
                    FacilityTimezone = tzId,
                    FacilityLocalDate = localDate
                };
            }

            fxMultiplier = effectiveRate;
            fxEffectiveDateUtc = fxRecord.EffectiveFromUtc;
            effectiveReportingCurrency = targetCurrency;
            reason = $"Policy rates converted from {sourceCurrency} to {targetCurrency} via authoritative VerifiedApproved FX rate {effectiveRate:0.######} (effective {fxRecord.EffectiveFromUtc:yyyy-MM-dd} UTC).";
        }

        decimal amort = policy.AmortizationMonths > 0m ? policy.AmortizationMonths : 3.0m;

        // P752-F02: Preserve explicit configured values including valid 0m without substituting hardcoded 25/30/50/100 defaults.
        return new ResolvedSlottingEconomicContext
        {
            IsEconomicEvaluationAvailable = true,
            CurrencyCode = effectiveReportingCurrency,
            SourceCurrencyCode = sourceCurrency,
            AppliedFxRate = fxMultiplier,
            FxRateEffectiveDateUtc = fxEffectiveDateUtc,
            EconomicCostBasis = costBasis,
            Status = "Evaluated",
            Reason = reason,
            FxMultiplier = fxMultiplier,
            FacilityTimezone = tzId,
            FacilityLocalDate = localDate,
            LaborHourlyRate = Math.Round(policy.LaborHourlyRateUsd * fxMultiplier, 4),
            MinLaborSavings = Math.Round(Math.Max(0m, policy.MinLaborSavingsUsd) * fxMultiplier, 2),
            HandlingCostPerUnit = Math.Round(Math.Max(0m, policy.HandlingCostPerUnitUsd) * fxMultiplier, 4),
            HeavyHandlingSurchargePerTier = Math.Round(Math.Max(0m, policy.HeavyHandlingSurchargePerTierUsd) * fxMultiplier, 2),
            BaseDisruptionCost = Math.Round(Math.Max(0m, policy.BaseDisruptionCostUsd) * fxMultiplier, 2),
            GoldenZoneOpportunityGain = Math.Round(Math.Max(0m, policy.GoldenZoneOpportunityGainUsd) * fxMultiplier, 2),
            TargetMonthlySavings = Math.Round(Math.Max(0m, policy.TargetMonthlySavingsUsd) * fxMultiplier, 2),
            MaxAcceptableRelocationCost = Math.Round(Math.Max(0m, policy.MaxAcceptableRelocationCostUsd) * fxMultiplier, 2),
            MaxAcceptableDisruptionCost = Math.Round(Math.Max(0m, policy.MaxAcceptableDisruptionCostUsd) * fxMultiplier, 2),
            UseTotalRelocationCostForDisruptionPenalty = policy.UseTotalRelocationCostForDisruptionPenalty,
            AmortizationMonths = amort
        };
    }

    public static string NormalizeAbcTier(string? abcClass)
    {
        if (string.IsNullOrWhiteSpace(abcClass)) return "Unclassified";
        var s = abcClass.Trim().ToUpperInvariant();
        if (s == "A" || s == "CLASSA" || s == "CLASS A") return "A";
        if (s == "B" || s == "CLASSB" || s == "CLASS B") return "B";
        if (s == "C" || s == "CLASSC" || s == "CLASS C") return "C";
        if (s == "UNCLASSIFIED" || s == "UNAVAILABLE" || s == "UNRANKED") return "Unclassified";
        return "Unclassified";
    }

    public static string NormalizeVelocityTier(string? velocityCategory)
    {
        if (string.IsNullOrWhiteSpace(velocityCategory)) return "Medium";
        var s = velocityCategory.Trim().ToUpperInvariant();
        if (s.Contains("FAST") || s.Contains("HIGH")) return "High";
        if (s.Contains("SLOW") || s.Contains("LOW") || s.Contains("NONMOVING") || s.Contains("DEAD")) return "Low";
        return "Medium";
    }

    /// <summary>
    /// Phase 7.5.2 (P752-F03): Resolves SKU ABC and velocity provenance consuming Phase 7.5.1B records safely.
    /// Treats monetary records with absent currency, absent valuation provenance (legacy NULL), rank 0, or explicit
    /// unavailable valuation status as non-authoritative. Validates facility, client, item ownership, freshness,
    /// and observation-window compatibility before falling back to physical ABC; distinguishes physical ABC from
    /// operational velocity; and never silently classifies unavailable monetary SKUs as authoritative Class C.
    /// </summary>
    public static ResolvedAbcProvenance ResolveAbcProvenance(
        Item item,
        IReadOnlyList<SkuVelocityClassificationRecord>? records,
        int maxProjectionAgeDays,
        DateTime evalTimeUtc,
        bool isDeadStock,
        Guid? expectedFacilityId = null,
        Guid? expectedClientId = null)
    {
        int effectiveMaxAgeDays = maxProjectionAgeDays > 0 ? maxProjectionAgeDays : 30;
        var futureCutoffUtc = evalTimeUtc.AddMinutes(5);

        // Enforce strict item/client/facility ownership and reject future-dated clock-skew records.
        var validRecords = (records ?? [])
            .Where(r =>
                r.ItemId == item.Id &&
                (!expectedFacilityId.HasValue || r.FacilityId == expectedFacilityId.Value) &&
                (!expectedClientId.HasValue || r.ClientId == expectedClientId.Value) &&
                (item.ClientId == Guid.Empty || r.ClientId == item.ClientId) &&
                r.CalculatedAtUtc <= futureCutoffUtc)
            .OrderByDescending(r => r.CalculatedAtUtc)
            .ThenByDescending(r => r.Version)
            .ThenBy(r => r.Id)
            .ToList();

        if (validRecords.Count == 0)
        {
            var fallback = SlottingOptimizationService.GetFallbackProfile(item, "CatalogFallback (MissingProjection)", null, null, isDeadStock);
            bool hasCatalogAbc = item.AbcVelocity == AbcVelocity.A ||
                                 item.AbcVelocity == AbcVelocity.B ||
                                 item.AbcVelocity == AbcVelocity.C;
            return new ResolvedAbcProvenance
            {
                EffectiveAbcClass = fallback.abcClass,
                EffectiveAbcLabel = hasCatalogAbc ? fallback.abcClass.ToString() : "Unclassified",
                EffectiveVelocityCategory = fallback.velocityCat,
                VelocityTrend = fallback.trend,
                TotalPicks = fallback.totalPicks,
                PickFreqPerDay = fallback.pickFreqPerDay,
                DailyDemandVelocity = fallback.dailyVelocity,
                IsStaleOrMissing = true,
                ClassificationSource = hasCatalogAbc ? "CatalogFallback (MissingProjection)" : "UnclassifiedUnavailable",
                ProvenanceNote = hasCatalogAbc
                    ? $"CatalogFallback ({fallback.abcClass}) — No persisted ABC/Velocity projection"
                    : "Unclassified — No persisted ABC/Velocity projection or catalog ABC class"
            };
        }

        var selected = validRecords.FirstOrDefault(r => r.ObservationWindow == VelocityObservationWindow.Days90) ?? validRecords[0];

        bool isMonetaryCriteria = selected.CriteriaUsed == AbcClassificationCriteria.AnnualConsumptionValue ||
                                  selected.CriteriaUsed == AbcClassificationCriteria.WeightedComposite;

        string? nonAuthReason = null;
        if (isMonetaryCriteria)
        {
            if (!string.IsNullOrWhiteSpace(selected.ValuationStatus) &&
                UnrankedValuationStatuses.Contains(selected.ValuationStatus))
            {
                nonAuthReason = selected.ValuationStatus;
            }
            else if (string.IsNullOrWhiteSpace(selected.ValuationStatus))
            {
                nonAuthReason = "MissingValuationProvenance";
            }
            else if (string.IsNullOrWhiteSpace(selected.CurrencyCode))
            {
                nonAuthReason = "MissingCurrencyProvenance";
            }
            else if (selected.RankInPortfolio <= 0)
            {
                nonAuthReason = "UnrankedPortfolioZero";
            }
        }

        bool isUnrankedMonetary = nonAuthReason != null;

        int ageDays = (int)Math.Max(0, (evalTimeUtc - selected.CalculatedAtUtc).TotalDays);
        bool isStale = ageDays > effectiveMaxAgeDays;

        AbcClassificationCategory effectiveAbc = selected.AbcClass;
        string effectiveAbcLabel = selected.AbcClass.ToString();
        string classificationSource = isStale ? "AuthoritativeProjection (Stale)" : "AuthoritativeProjection";
        string provenanceNote;

        if (isUnrankedMonetary)
        {
            // Look for a FRESH, OBSERVATION-WINDOW-COMPATIBLE, RANKED physical ABC record owned by the same scope.
            var physicalRecord = validRecords.FirstOrDefault(r =>
                (r.CriteriaUsed == AbcClassificationCriteria.UnitVelocity ||
                 r.CriteriaUsed == AbcClassificationCriteria.PickFrequency ||
                 r.CriteriaUsed == AbcClassificationCriteria.OrderLineContribution) &&
                r.ObservationWindow == selected.ObservationWindow &&
                r.RankInPortfolio > 0 &&
                (evalTimeUtc - r.CalculatedAtUtc).TotalDays <= effectiveMaxAgeDays);

            if (physicalRecord != null)
            {
                effectiveAbc = physicalRecord.AbcClass;
                effectiveAbcLabel = physicalRecord.AbcClass.ToString();
                classificationSource = "PhysicalAbcFallback";
                ageDays = (int)Math.Max(0, (evalTimeUtc - physicalRecord.CalculatedAtUtc).TotalDays);
                isStale = false;
                provenanceNote = $"NonAuthoritativeMonetary ({nonAuthReason}) — Using Physical ABC {physicalRecord.CriteriaUsed} ({physicalRecord.ObservationWindow}, {effectiveAbcLabel})";
            }
            else if (!isStale && (selected.TotalPickTasksCount > 0 || selected.DailyDemandVelocity > 0m))
            {
                // Operational velocity evidence is distinct from physical ABC classification.
                effectiveAbc = selected.VelocityCategory switch
                {
                    InventoryMovementVelocityCategory.FastMoving => AbcClassificationCategory.ClassA,
                    InventoryMovementVelocityCategory.MediumMoving => AbcClassificationCategory.ClassB,
                    _ => AbcClassificationCategory.ClassC
                };
                effectiveAbcLabel = "Unclassified";
                classificationSource = "OperationalVelocityFallback";
                provenanceNote = $"NonAuthoritativeMonetary ({nonAuthReason}) — No compatible fresh Physical ABC; using Operational Velocity ({selected.VelocityCategory})";
            }
            else
            {
                // Never silently classify unavailable monetary SKUs as authoritative Class C.
                effectiveAbc = AbcClassificationCategory.ClassC;
                effectiveAbcLabel = "Unclassified";
                classificationSource = "UnclassifiedUnavailable";
                isStale = true;
                provenanceNote = $"NonAuthoritativeMonetary ({nonAuthReason}) — No compatible fresh Physical ABC or velocity evidence (Unclassified)";
            }
        }
        else if (isMonetaryCriteria)
        {
            provenanceNote = $"Monetary ({selected.CurrencyCode}, {selected.CriteriaUsed}, {selected.ValuationStatus}) · {selected.AbcClass}";
        }
        else
        {
            provenanceNote = $"Physical ({selected.CriteriaUsed}, {selected.ObservationWindow}) · {selected.AbcClass}";
        }

        string trend = isDeadStock ? "Inactive" : "Stable";
        decimal pickFreq = selected.PickFrequencyPerDay;

        return new ResolvedAbcProvenance
        {
            EffectiveAbcClass = effectiveAbc,
            EffectiveAbcLabel = effectiveAbcLabel,
            EffectiveVelocityCategory = selected.VelocityCategory,
            VelocityTrend = trend,
            TotalPicks = selected.TotalPickTasksCount,
            PickFreqPerDay = pickFreq,
            DailyDemandVelocity = selected.DailyDemandVelocity,
            IsStaleOrMissing = isStale,
            ClassificationSource = classificationSource,
            CalculatedAtUtc = selected.CalculatedAtUtc,
            AgeDays = ageDays,
            IsUnrankedMonetary = isUnrankedMonetary,
            ValuationStatus = selected.ValuationStatus ?? nonAuthReason,
            CurrencyCode = selected.CurrencyCode,
            ProvenanceNote = provenanceNote
        };
    }

    public static string DetermineRelativeDisruptionLevel(decimal disruptionCost, decimal maxAcceptableDisruptionCost)
    {
        if (maxAcceptableDisruptionCost <= 0m) return "Low";
        decimal ratio = disruptionCost / maxAcceptableDisruptionCost;
        if (ratio >= 0.67m) return "High";
        if (ratio >= 0.40m) return "Medium";
        return "Low";
    }
}
