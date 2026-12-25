namespace Warehouse3PL.Application.Common.Models;
public sealed record ProfitabilityContributionDto(Guid ClientId, Guid FacilityId, string Currency, int ObservationDays,
    decimal StorageRevenue, decimal HandlingRevenue, decimal FreightRevenue, decimal VasRevenue,
    decimal Revenue, decimal CarrierCost, decimal EstimatedDirectLaborCost, decimal ObservedCost,
    decimal Contribution, decimal? ContributionPercent, decimal? ObservedCostToRevenuePercent)
{
    // Phase 7.5.5 (P755-F05-R01-T01): Explicit authoritative availability & completeness semantics
    // (additive init properties preserve 100% compatibility with positional constructors & untouched controllers).
    public decimal? AuthoritativeContribution { get; init; }
    public decimal? AuthoritativeContributionPercent { get; init; }
    public bool IsContributionAvailable { get; init; } = true;
    public bool IsMarginAvailable { get; init; } = true;
    public bool HasCompleteAuthoritativeCostCoverage { get; init; }
    public int AuthoritativeCostCoveredDays { get; init; }
    public string ValuationCompletenessStatus { get; init; } = "LegacySummaryEstimate";
    public string DataSourceBasis { get; init; } = "LegacySummaryFallback";
}
public sealed record ProfitabilityReportDto(DateTime StartDateUtc, DateTime EndDateUtc, DateTime PreviousStartDateUtc,
    DateTime PreviousEndDateUtc, IReadOnlyList<ProfitabilityContributionDto> Current,
    IReadOnlyList<ProfitabilityContributionDto> Previous,
    string Basis = "Projected commercial contribution; direct labor is estimated. Overhead, storage operating cost and other unattributed costs are unavailable. This is not net profit. Currency groups are not combined; null-facility aggregates are excluded.")
{
    public string DataSourceBasis { get; init; } = "LegacySummaryFallback";
    public bool HasPartialCanonicalDateCoverage { get; init; }
    public int CanonicalCoveredDaysCount { get; init; }
    public int LegacyOnlyUncoveredDaysCount { get; init; }

    public IReadOnlyList<ProfitabilityPeriodDeltaDto> Comparisons => Current.Select(current =>
    {
        var previous = Previous.FirstOrDefault(p => p.ClientId == current.ClientId && p.FacilityId == current.FacilityId && p.Currency == current.Currency);
        decimal? contribDelta = previous != null && current.IsContributionAvailable && previous.IsContributionAvailable
            ? (current.AuthoritativeContribution ?? current.Contribution) - (previous.AuthoritativeContribution ?? previous.Contribution)
            : null;
        return new ProfitabilityPeriodDeltaDto(current.ClientId,current.FacilityId,current.Currency,
            previous == null ? null : current.Revenue-previous.Revenue,
            previous == null ? null : current.ObservedCost-previous.ObservedCost,
            contribDelta,
            previous?.Revenue > 0 ? Math.Round((current.Revenue-previous.Revenue)/previous.Revenue*100,2) : null);
    }).ToList();
}
public sealed record ProfitabilityPeriodDeltaDto(Guid ClientId,Guid FacilityId,string Currency,decimal? RevenueDelta,decimal? ObservedCostDelta,decimal? ContributionDelta,decimal? RevenueChangePercent);
