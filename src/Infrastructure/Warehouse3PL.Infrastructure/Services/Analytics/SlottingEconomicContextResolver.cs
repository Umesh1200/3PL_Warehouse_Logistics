using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Entities.Analytics;
using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Infrastructure.Services.Analytics;

/// <summary>
/// Phase 7.5.2: Authoritative multi-country slotting economics and Phase 7.5.1B ABC provenance resolver.
/// Resolves currency strictly through MDM hierarchy (Policy -> Client -> Facility -> LegalEntity -> CountryProfile),
/// never infers currency from country codes, never fabricates USD or FX rates, and marks economic evaluation
/// explicitly Unavailable when authoritative inputs are missing while preserving valid non-monetary suitability.
/// </summary>
public sealed record ResolvedSlottingEconomicContext
{
    public bool IsEconomicEvaluationAvailable { get; init; }
    public string? CurrencyCode { get; init; }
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
    public decimal AmortizationMonths { get; init; } = 3.0m;
}

public sealed record ResolvedAbcProvenance
{
    public AbcClassificationCategory EffectiveAbcClass { get; init; }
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
            LaborHourlyRateUsd = policyDto.LaborHourlyRateUsd,
            MinLaborSavingsUsd = policyDto.MinLaborSavingsUsd,
            HandlingCostPerUnitUsd = policyDto.HandlingCostPerUnitUsd,
            HeavyHandlingSurchargePerTierUsd = policyDto.HeavyHandlingSurchargePerTierUsd,
            BaseDisruptionCostUsd = policyDto.BaseDisruptionCostUsd,
            GoldenZoneOpportunityGainUsd = policyDto.GoldenZoneOpportunityGainUsd,
            TargetMonthlySavingsUsd = policyDto.TargetMonthlySavingsUsd,
            MaxAcceptableRelocationCostUsd = policyDto.MaxAcceptableRelocationCostUsd,
            MaxAcceptableDisruptionCostUsd = 30.0m,
            AmortizationMonths = policyDto.AmortizationMonths
        };
        return ResolveAsync(dbContext, adapter, facilityId, clientId, asOfDateUtc, ct);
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

        string? policyCurrency = NormalizeCurrency(policy.CurrencyCode);
        string? targetCurrency = NormalizeCurrency(clientCurrency)
            ?? NormalizeCurrency(facility?.DefaultCurrencyCode)
            ?? NormalizeCurrency(legalEntityCurrency)
            ?? NormalizeCurrency(countryProfileCurrency);

        string? effectiveCurrency = policyCurrency ?? targetCurrency;

        // 1. Missing currency fails closed — never fabricate USD
        if (string.IsNullOrWhiteSpace(effectiveCurrency))
        {
            return new ResolvedSlottingEconomicContext
            {
                IsEconomicEvaluationAvailable = false,
                CurrencyCode = null,
                Status = "UnavailableMissingCurrency",
                Reason = "No authoritative currency configured on SlottingPolicy, Client, Facility, LegalEntity, or CountryProfile. Non-monetary suitability preserved; economic valuation marked Unavailable.",
                FacilityTimezone = tzId,
                FacilityLocalDate = localDate
            };
        }

        // 2. Explicit unavailable or missing cost rates fails closed — never fabricate zero-cost positive benefit
        if (string.Equals(policy.EconomicCostBasis, "Unavailable", StringComparison.OrdinalIgnoreCase) ||
            policy.LaborHourlyRateUsd <= 0m)
        {
            return new ResolvedSlottingEconomicContext
            {
                IsEconomicEvaluationAvailable = false,
                CurrencyCode = effectiveCurrency,
                Status = "UnavailableMissingCostRates",
                Reason = $"Authoritative labor and relocation cost rates are unavailable for policy '{policy.Name}' ({effectiveCurrency}). Non-monetary suitability preserved; economic valuation marked Unavailable.",
                FacilityTimezone = tzId,
                FacilityLocalDate = localDate
            };
        }

        // 3. Cross-currency conversion via authoritative FxRateRecord when policy currency differs from target reporting currency
        decimal fxMultiplier = 1.0m;
        string reportingCurrency = effectiveCurrency;
        string reason = $"Policy-configured rates in {effectiveCurrency}";

        if (!string.IsNullOrWhiteSpace(policyCurrency) &&
            !string.IsNullOrWhiteSpace(targetCurrency) &&
            !string.Equals(policyCurrency, targetCurrency, StringComparison.OrdinalIgnoreCase))
        {
            var fxRecord = await dbContext.FxRateRecords
                .AsNoTracking()
                .Where(r => r.BaseCurrencyCode == policyCurrency &&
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
                    Status = "UnavailableFxRate",
                    Reason = $"Policy rates are denominated in {policyCurrency}, target scope reporting currency is {targetCurrency}, and no authoritative approved FX rate exists as of {asOfDateUtc:yyyy-MM-dd} UTC. Non-monetary suitability preserved; economic valuation marked Unavailable.",
                    FacilityTimezone = tzId,
                    FacilityLocalDate = localDate
                };
            }

            fxMultiplier = effectiveRate;
            reportingCurrency = targetCurrency;
            reason = $"Policy rates converted from {policyCurrency} to {targetCurrency} via authoritative approved FX rate {effectiveRate:0.######} (effective {fxRecord.EffectiveFromUtc:yyyy-MM-dd} UTC).";
        }

        decimal amort = policy.AmortizationMonths > 0m ? policy.AmortizationMonths : 3.0m;

        return new ResolvedSlottingEconomicContext
        {
            IsEconomicEvaluationAvailable = true,
            CurrencyCode = reportingCurrency,
            Status = "Evaluated",
            Reason = reason,
            FxMultiplier = fxMultiplier,
            FacilityTimezone = tzId,
            FacilityLocalDate = localDate,
            LaborHourlyRate = Math.Round(policy.LaborHourlyRateUsd * fxMultiplier, 4),
            MinLaborSavings = Math.Round(policy.MinLaborSavingsUsd * fxMultiplier, 2),
            HandlingCostPerUnit = Math.Round(policy.HandlingCostPerUnitUsd * fxMultiplier, 4),
            HeavyHandlingSurchargePerTier = Math.Round(policy.HeavyHandlingSurchargePerTierUsd * fxMultiplier, 2),
            BaseDisruptionCost = Math.Round(policy.BaseDisruptionCostUsd * fxMultiplier, 2),
            GoldenZoneOpportunityGain = Math.Round(policy.GoldenZoneOpportunityGainUsd * fxMultiplier, 2),
            TargetMonthlySavings = Math.Round((policy.TargetMonthlySavingsUsd > 0m ? policy.TargetMonthlySavingsUsd : 50.0m) * fxMultiplier, 2),
            MaxAcceptableRelocationCost = Math.Round((policy.MaxAcceptableRelocationCostUsd > 0m ? policy.MaxAcceptableRelocationCostUsd : 100.0m) * fxMultiplier, 2),
            MaxAcceptableDisruptionCost = Math.Round((policy.MaxAcceptableDisruptionCostUsd > 0m ? policy.MaxAcceptableDisruptionCostUsd : 30.0m) * fxMultiplier, 2),
            AmortizationMonths = amort
        };
    }

    public static string NormalizeAbcTier(string? abcClass)
    {
        if (string.IsNullOrWhiteSpace(abcClass)) return "C";
        var s = abcClass.Trim().ToUpperInvariant();
        if (s == "A" || s == "CLASSA" || s == "CLASS A") return "A";
        if (s == "B" || s == "CLASSB" || s == "CLASS B") return "B";
        if (s == "C" || s == "CLASSC" || s == "CLASS C") return "C";
        return "C";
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
    /// Phase 7.5.2: Resolves SKU ABC and velocity provenance consuming Phase 7.5.1B records safely.
    /// Never compares incompatible monetary partitions and never treats unranked monetary SKUs as Class C.
    /// </summary>
    public static ResolvedAbcProvenance ResolveAbcProvenance(
        Item item,
        IReadOnlyList<SkuVelocityClassificationRecord>? records,
        int maxProjectionAgeDays,
        DateTime evalTimeUtc,
        bool isDeadStock)
    {
        if (records == null || records.Count == 0)
        {
            var fallback = SlottingOptimizationService.GetFallbackProfile(item, "CatalogFallback (MissingProjection)", null, null, isDeadStock);
            return new ResolvedAbcProvenance
            {
                EffectiveAbcClass = fallback.abcClass,
                EffectiveVelocityCategory = fallback.velocityCat,
                VelocityTrend = fallback.trend,
                TotalPicks = fallback.totalPicks,
                PickFreqPerDay = fallback.pickFreqPerDay,
                DailyDemandVelocity = fallback.dailyVelocity,
                IsStaleOrMissing = true,
                ClassificationSource = fallback.classificationSource,
                ProvenanceNote = "CatalogFallback (No persisted ABC/Velocity projection)"
            };
        }

        // Deterministically order newest first (fixes unordered FirstOrDefault bug)
        var ordered = records
            .OrderByDescending(r => r.CalculatedAtUtc)
            .ThenByDescending(r => r.Version)
            .ToList();

        var selected = ordered.FirstOrDefault(r => r.ObservationWindow == VelocityObservationWindow.Days90) ?? ordered[0];

        bool isMonetaryCriteria = selected.CriteriaUsed == AbcClassificationCriteria.AnnualConsumptionValue ||
                                  selected.CriteriaUsed == AbcClassificationCriteria.WeightedComposite;
        bool isUnrankedMonetary = isMonetaryCriteria &&
            !string.IsNullOrWhiteSpace(selected.ValuationStatus) &&
            UnrankedValuationStatuses.Contains(selected.ValuationStatus);

        int ageDays = (int)Math.Max(0, (evalTimeUtc - selected.CalculatedAtUtc).TotalDays);
        bool isStale = ageDays > maxProjectionAgeDays;

        // If unranked monetary, do NOT treat as authoritative Class C!
        // Use physical velocity evidence or physical ABC record if available.
        AbcClassificationCategory effectiveAbc = selected.AbcClass;
        string provenanceNote;

        if (isUnrankedMonetary)
        {
            var physicalRecord = ordered.FirstOrDefault(r =>
                r.CriteriaUsed == AbcClassificationCriteria.UnitVelocity ||
                r.CriteriaUsed == AbcClassificationCriteria.PickFrequency ||
                r.CriteriaUsed == AbcClassificationCriteria.OrderLineContribution);

            if (physicalRecord != null)
            {
                effectiveAbc = physicalRecord.AbcClass;
                provenanceNote = $"UnrankedMonetary ({selected.ValuationStatus ?? "Unranked"}) — Using Physical {physicalRecord.CriteriaUsed} ({effectiveAbc})";
            }
            else
            {
                effectiveAbc = selected.VelocityCategory switch
                {
                    InventoryMovementVelocityCategory.FastMoving => AbcClassificationCategory.ClassA,
                    InventoryMovementVelocityCategory.MediumMoving => AbcClassificationCategory.ClassB,
                    _ => AbcClassificationCategory.ClassC
                };
                provenanceNote = $"UnrankedMonetary ({selected.ValuationStatus ?? "Unranked"}) — Using Physical Velocity ({selected.VelocityCategory} -> {effectiveAbc})";
            }
        }
        else if (isMonetaryCriteria)
        {
            var curr = string.IsNullOrWhiteSpace(selected.CurrencyCode) ? "UNSPECIFIED" : selected.CurrencyCode;
            provenanceNote = $"Monetary ({curr}, {selected.CriteriaUsed}) · {selected.AbcClass}";
        }
        else
        {
            provenanceNote = $"Physical ({selected.CriteriaUsed}) · {selected.AbcClass}";
        }

        string trend = isDeadStock ? "Inactive" : "Stable";

        decimal pickFreq = selected.PickFrequencyPerDay;

        return new ResolvedAbcProvenance
        {
            EffectiveAbcClass = effectiveAbc,
            EffectiveVelocityCategory = selected.VelocityCategory,
            VelocityTrend = trend,
            TotalPicks = selected.TotalPickTasksCount,
            PickFreqPerDay = pickFreq,
            DailyDemandVelocity = selected.DailyDemandVelocity,
            IsStaleOrMissing = isStale,
            ClassificationSource = isStale ? "AuthoritativeProjection (Stale)" : "AuthoritativeProjection",
            CalculatedAtUtc = selected.CalculatedAtUtc,
            AgeDays = ageDays,
            IsUnrankedMonetary = isUnrankedMonetary,
            ValuationStatus = selected.ValuationStatus,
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
