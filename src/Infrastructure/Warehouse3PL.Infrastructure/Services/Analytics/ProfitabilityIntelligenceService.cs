using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Infrastructure.Services.Analytics;

/// <summary>
/// Phase 7.5.5 (P755-F05-R01): Migrated to consume canonical currency-partitioned
/// <c>DailyClientProfitabilityPartitions</c> first (preserving NPR, USD, EUR and negative net billed revenue
/// without discarding secondary currencies or fabricating unknown margins), with transparent fallback to
/// legacy <c>DailyClientProfitabilitySummaries</c> only when no canonical partitions exist for the scope.
/// Preserves user-owned <c>ProfitabilityIntelligenceController.cs</c> untouched.
/// </summary>
public sealed class ProfitabilityIntelligenceService(
    IApplicationDbContext db,
    TransportationAnalyticsAuthorization authorization) : IProfitabilityIntelligenceService
{
    public async Task<ProfitabilityReportDto> GetReportAsync(
        DateTime start,
        DateTime end,
        Guid? clientId,
        Guid? facilityId,
        CancellationToken ct = default)
    {
        start = UtcDate(start);
        end = UtcDate(end);
        if (clientId == Guid.Empty || facilityId == Guid.Empty || end < start || (end - start).TotalDays > 365 || end.Year == 9999 || start < DateTime.MinValue.AddDays((end - start).Days + 1))
            throw new ValidationException("range", "Use nonempty scope identifiers and an ordered range of at most 366 days with an available previous period.");

        var scope = await authorization.ResolveAsync(clientId, facilityId, ct);
        var previousEnd = start.AddDays(-1);
        var previousStart = start.AddDays(-(end - start).Days - 1);
        var endExclusive = end.AddDays(1);

        // 1. Prefer canonical currency-partitioned DailyClientProfitabilityPartitions (P755-F05-R01)
        var partQuery = db.DailyClientProfitabilityPartitions
            .AsNoTracking()
            .Where(x => x.DateUtc >= previousStart && x.DateUtc < endExclusive);
        if (scope.ClientId.HasValue) partQuery = partQuery.Where(x => x.ClientId == scope.ClientId);
        if (scope.FacilityId.HasValue) partQuery = partQuery.Where(x => x.FacilityId == scope.FacilityId);
        if (scope.AuthorizedFacilities != null) partQuery = partQuery.Where(x => scope.AuthorizedFacilities.Contains(x.FacilityId));

        var partitions = await partQuery.ToListAsync(ct);
        if (partitions.Count > 0)
        {
            IReadOnlyList<ProfitabilityContributionDto> SummarizeCanonical(bool current) => partitions
                .Where(x => current ? x.DateUtc >= start : x.DateUtc < start)
                .GroupBy(x => new { x.ClientId, x.FacilityId, Currency = x.CurrencyCode })
                .OrderBy(g => g.Key.ClientId).ThenBy(g => g.Key.FacilityId).ThenBy(g => g.Key.Currency, StringComparer.Ordinal)
                .Select(g =>
                {
                    var storage = g.Sum(x => x.StorageRevenue);
                    var handling = g.Sum(x => x.HandlingRevenue);
                    var freight = g.Sum(x => x.FreightRevenue);
                    var vas = g.Sum(x => x.VasRevenue);
                    var revenue = g.Sum(x => x.NetOperatingRevenue); // Preserves negative net revenue & unattributed adjustments
                    var carrier = g.Sum(x => x.DirectTransportationCost);
                    var labor = g.Sum(x => x.AllocatedAuthoritativeLaborCost + x.AllocatedAuthoritativeIdleCost);
                    var cost = carrier + labor;
                    var hasCompleteAuthEvidence = g.Any(x => x.HasAuthoritativeCostEvidence);
                    var contrib = hasCompleteAuthEvidence ? revenue - cost : 0m;
                    decimal? marginPct = hasCompleteAuthEvidence && revenue > 0m ? Math.Round((revenue - cost) / revenue * 100m, 2) : null;
                    decimal? ctsPct = hasCompleteAuthEvidence && revenue > 0m ? Math.Round(cost / revenue * 100m, 2) : null;
                    return new ProfitabilityContributionDto(
                        g.Key.ClientId, g.Key.FacilityId, g.Key.Currency,
                        g.Select(x => x.DateUtc.Date).Distinct().Count(),
                        storage, handling, freight, vas, revenue, carrier, labor, cost,
                        contrib, marginPct, ctsPct);
                })
                .ToList();

            return new(start, end, previousStart, previousEnd, SummarizeCanonical(true), SummarizeCanonical(false));
        }

        // 2. Fallback to legacy DailyClientProfitabilitySummaries only when canonical partitions are absent
        var query = db.DailyClientProfitabilitySummaries
            .AsNoTracking()
            .Where(x => x.FacilityId.HasValue && x.TimeGrain == TimeGrain.Daily && x.DateUtc >= previousStart && x.DateUtc < endExclusive);
        if (scope.ClientId.HasValue) query = query.Where(x => x.ClientId == scope.ClientId);
        if (scope.FacilityId.HasValue) query = query.Where(x => x.FacilityId == scope.FacilityId);
        if (scope.AuthorizedFacilities != null) query = query.Where(x => scope.AuthorizedFacilities.Contains(x.FacilityId!.Value));

        var rows = await query.ToListAsync(ct);
        IReadOnlyList<ProfitabilityContributionDto> SummarizeLegacy(bool current) => rows
            .Where(x => current ? x.DateUtc >= start : x.DateUtc < start)
            .GroupBy(x => new { x.ClientId, FacilityId = x.FacilityId!.Value, x.Currency })
            .OrderBy(g => g.Key.ClientId).ThenBy(g => g.Key.FacilityId).ThenBy(g => g.Key.Currency, StringComparer.Ordinal)
            .Select(g =>
            {
                var storage = g.Sum(x => x.BilledStorageRevenue);
                var handling = g.Sum(x => x.BilledHandlingRevenue);
                var freight = g.Sum(x => x.BilledFreightRevenue);
                var vas = g.Sum(x => x.BilledVasRevenue);
                var revenue = storage + handling + freight + vas;
                var carrier = g.Sum(x => x.CarrierFreightCost);
                var labor = g.Sum(x => x.DirectLaborEstimatedCost);
                var cost = carrier + labor;
                return new ProfitabilityContributionDto(
                    g.Key.ClientId, g.Key.FacilityId, g.Key.Currency,
                    g.Select(x => x.DateUtc.Date).Distinct().Count(),
                    storage, handling, freight, vas, revenue, carrier, labor, cost,
                    revenue - cost,
                    revenue > 0m ? Math.Round((revenue - cost) / revenue * 100m, 2) : null,
                    revenue > 0m ? Math.Round(cost / revenue * 100m, 2) : null);
            })
            .ToList();

        return new(start, end, previousStart, previousEnd, SummarizeLegacy(true), SummarizeLegacy(false));
    }

    private static DateTime UtcDate(DateTime value) =>
        (value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc)).Date;
}
