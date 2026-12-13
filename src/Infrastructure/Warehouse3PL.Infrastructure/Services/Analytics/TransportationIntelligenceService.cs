using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Domain.Entities.Analytics;
using Warehouse3PL.Domain.Entities.Billing;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Infrastructure.Services.Analytics;

/// <summary>
/// Phase 7.5.4: Facility/client-scoped Transportation Overview, Carrier Scorecard Comparison,
/// Multi-Currency Native-Partitioned Freight Cost &amp; Reconciliation Intelligence, and Authorized Recalculation.
/// </summary>
public class TransportationIntelligenceService : ITransportationIntelligenceService
{
    private const int MinimumReliableSampleSize = 30;
    private readonly IApplicationDbContext _dbContext;
    private readonly ITransportationProjectionService _projectionService;

    public TransportationIntelligenceService(
        IApplicationDbContext dbContext,
        ITransportationProjectionService projectionService)
    {
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
        _projectionService = projectionService ?? throw new ArgumentNullException(nameof(projectionService));
    }

    public async Task<TransportationOverviewDto> GetTransportationOverviewAsync(
        DateTime startDateUtc,
        DateTime endDateUtc,
        Guid? facilityId = null,
        Guid? clientId = null,
        string? carrierCode = null,
        CarrierServiceLevel? serviceLevel = null,
        CancellationToken cancellationToken = default)
    {
        var start = DateTime.SpecifyKind(startDateUtc.Date, DateTimeKind.Utc);
        var end = DateTime.SpecifyKind(endDateUtc.Date, DateTimeKind.Utc);
        if (end < start)
            throw new ValidationException("EndDateUtc", "EndDateUtc cannot be earlier than StartDateUtc.");
        if ((end - start).TotalDays > 366)
            throw new ValidationException("DateRange", "Reporting period cannot exceed 366 days.");

        var endExclusive = end.AddDays(1);
        var nowUtc = DateTime.UtcNow;

        string? facilityTz = null;
        string? facilityLocalDate = null;
        string? countryCode = null;
        string? reportingCurrency = null;

        if (facilityId.HasValue)
        {
            var fac = await _dbContext.Facilities
                .AsNoTracking()
                .FirstOrDefaultAsync(f => f.Id == facilityId.Value, cancellationToken);
            if (fac != null)
            {
                facilityTz = fac.Timezone;
                countryCode = fac.CountryCode;
                reportingCurrency = fac.DefaultCurrencyCode;
                var (tzInfo, isTzValid, _) = WorkforceScheduleContextResolver.TryResolveTimeZoneInfo(fac.Timezone);
                if (isTzValid && tzInfo != null)
                {
                    facilityLocalDate = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, tzInfo).ToString("yyyy-MM-dd");
                }
            }
        }

        // 1. Load eligible operational shipments for lifecycle counts (Pending / ReadyForDispatch / Dispatched)
        var shipQuery = _dbContext.Shipments
            .AsNoTracking()
            .Where(s => s.CreatedAt >= start && s.CreatedAt < endExclusive && s.Status != ShipmentStatus.Cancelled);

        if (facilityId.HasValue)
            shipQuery = shipQuery.Where(s => s.FacilityId == facilityId.Value);
        if (clientId.HasValue)
            shipQuery = shipQuery.Where(s => s.ClientId == clientId.Value);
        if (!string.IsNullOrWhiteSpace(carrierCode))
        {
            var normCarrier = carrierCode.Trim().ToUpperInvariant();
            shipQuery = shipQuery.Where(s => s.CarrierCode != null && s.CarrierCode.ToUpper() == normCarrier);
        }

        var shipments = await shipQuery
            .Select(s => new { s.Id, s.Status, s.CarrierCode, s.DispatchedAtUtc, s.CreatedAt })
            .ToListAsync(cancellationToken);

        // 2. Load authoritative CarrierSlaComplianceRecords (dispatched/delivered/on-time/late/unknown/FADR/transit)
        var compQuery = _dbContext.CarrierSlaComplianceRecords
            .AsNoTracking()
            .Where(r => r.DispatchedAtUtc >= start && r.DispatchedAtUtc < endExclusive);

        if (facilityId.HasValue)
            compQuery = compQuery.Where(r => r.FacilityId == facilityId.Value);
        if (clientId.HasValue)
            compQuery = compQuery.Where(r => r.ClientId == clientId.Value);
        if (!string.IsNullOrWhiteSpace(carrierCode))
        {
            var normCarrier = carrierCode.Trim().ToUpperInvariant();
            compQuery = compQuery.Where(r => r.CarrierCode == normCarrier);
        }
        if (serviceLevel.HasValue)
            compQuery = compQuery.Where(r => r.CarrierServiceLevel == serviceLevel.Value);

        var complianceRows = await compQuery.ToListAsync(cancellationToken);

        // 3. Load configured active carriers & SLA policies for truthful carrier names & policy presence
        var carrierMasterQuery = _dbContext.CarrierMasters
            .AsNoTracking()
            .Where(c => !c.IsDeleted && c.IsActive);
        if (facilityId.HasValue)
            carrierMasterQuery = carrierMasterQuery.Where(c => c.FacilityId == null || c.FacilityId == facilityId.Value);
        if (clientId.HasValue)
            carrierMasterQuery = carrierMasterQuery.Where(c => c.ClientId == null || c.ClientId == clientId.Value);

        var carrierNames = (await carrierMasterQuery
                .Select(c => new { c.CarrierCode, c.Name })
                .ToListAsync(cancellationToken))
            .GroupBy(c => c.CarrierCode.Trim().ToUpperInvariant())
            .ToDictionary(g => g.Key, g => g.First().Name, StringComparer.OrdinalIgnoreCase);

        var activePolicyCarriers = new HashSet<string>(
            await _dbContext.CarrierContractualSlaPolicies
                .AsNoTracking()
                .Where(p => p.IsActive &&
                            (!facilityId.HasValue || p.OriginFacilityId == null || p.OriginFacilityId == facilityId.Value) &&
                            (!clientId.HasValue || p.ClientId == null || p.ClientId == clientId.Value))
                .Select(p => p.CarrierCode)
                .Distinct()
                .ToListAsync(cancellationToken),
            StringComparer.OrdinalIgnoreCase);

        // Lifecycle counts: never count undelivered shipments as completed deliveries
        var complianceByShipmentId = complianceRows.ToDictionary(r => r.ShipmentId, r => r);
        var pendingCount = shipments.Count(s => s.Status == ShipmentStatus.Draft || s.Status == ShipmentStatus.ReadyForDispatch);
        var dispatchedCount = complianceRows.Count;
        var deliveredRows = complianceRows.Where(r => r.DeliveredAtUtc.HasValue).ToList();
        var deliveredCount = deliveredRows.Count;
        var inTransitCount = Math.Max(0, dispatchedCount - deliveredCount);
        var totalShipments = pendingCount + dispatchedCount;

        var onTimeCount = deliveredRows.Count(r => r.IsOnTime == true);
        var lateCount = deliveredRows.Count(r => r.IsOnTime == false);
        var unknownSlaCount = deliveredRows.Count(r => r.IsOnTime == null);
        var exceptionCount = complianceRows.Count(r => r.HasDeliveryException);

        var firstAttemptEligible = deliveredRows.Where(r => r.AttemptCount > 0 || r.FirstAttemptAtUtc.HasValue || r.IsFirstAttemptSuccess).ToList();
        var firstAttemptSuccess = firstAttemptEligible.Count(r => r.IsFirstAttemptSuccess);
        var firstAttemptFailure = firstAttemptEligible.Count - firstAttemptSuccess;
        var firstAttemptUnknown = deliveredCount - firstAttemptEligible.Count;

        // Valid transit-time observations: strictly non-negative (DeliveredAtUtc >= DispatchedAtUtc)
        var validTransitDays = new List<decimal>();
        int excludedInvalidTransit = 0;
        foreach (var r in deliveredRows)
        {
            var rawDays = r.ActualTransitDays ?? (r.DeliveredAtUtc.HasValue
                ? (decimal)(r.DeliveredAtUtc.Value - r.DispatchedAtUtc).TotalDays
                : (decimal?)null);
            if (!rawDays.HasValue || rawDays.Value < 0m)
            {
                excludedInvalidTransit++;
                continue;
            }
            validTransitDays.Add(Math.Round(rawDays.Value, 4));
        }

        validTransitDays.Sort();
        var slaEvaluatedCount = onTimeCount + lateCount;
        decimal? otdr = slaEvaluatedCount > 0 ? Math.Round((decimal)onTimeCount / slaEvaluatedCount * 100m, 2) : null;
        decimal? fadr = firstAttemptEligible.Count > 0 ? Math.Round((decimal)firstAttemptSuccess / firstAttemptEligible.Count * 100m, 2) : null;
        decimal? excRate = dispatchedCount > 0 ? Math.Round((decimal)exceptionCount / dispatchedCount * 100m, 2) : null;
        decimal? avgTransit = validTransitDays.Count > 0 ? Math.Round(validTransitDays.Average(), 2) : null;
        decimal? medianTransit = validTransitDays.Count > 0 ? Math.Round(ComputeLinearPercentile(validTransitDays, 50m), 2) : null;

        // Daily throughput trends (canonical UTC date)
        var dailyTrends = complianceRows
            .GroupBy(r => DateTime.SpecifyKind(r.DispatchedAtUtc.Date, DateTimeKind.Utc))
            .OrderBy(g => g.Key)
            .Select(g => new TransportationDailyTrendPointDto
            {
                DateUtc = g.Key,
                DispatchedCount = g.Count(),
                DeliveredCount = g.Count(x => x.DeliveredAtUtc.HasValue),
                OnTimeCount = g.Count(x => x.DeliveredAtUtc.HasValue && x.IsOnTime == true),
                LateCount = g.Count(x => x.DeliveredAtUtc.HasValue && x.IsOnTime == false),
                ExceptionCount = g.Count(x => x.HasDeliveryException)
            })
            .ToList();

        // Carrier scorecard comparison rows (configured + observed carriers, zero hardcoded carriers)
        var carrierScorecards = complianceRows
            .GroupBy(r => r.CarrierCode.Trim().ToUpperInvariant())
            .OrderBy(g => g.Key)
            .Select(g =>
            {
                var cDelivered = g.Where(x => x.DeliveredAtUtc.HasValue).ToList();
                var cOnTime = cDelivered.Count(x => x.IsOnTime == true);
                var cLate = cDelivered.Count(x => x.IsOnTime == false);
                var cUnknown = cDelivered.Count(x => x.IsOnTime == null);
                var cSlaEval = cOnTime + cLate;
                var cFadrElig = cDelivered.Where(x => x.AttemptCount > 0 || x.FirstAttemptAtUtc.HasValue || x.IsFirstAttemptSuccess).ToList();
                var cFadrOk = cFadrElig.Count(x => x.IsFirstAttemptSuccess);
                var cFadrFail = cFadrElig.Count - cFadrOk;
                var cFadrUnknown = cDelivered.Count - cFadrElig.Count;
                var cTransit = cDelivered
                    .Select(x => x.ActualTransitDays ?? (decimal)(x.DeliveredAtUtc!.Value - x.DispatchedAtUtc).TotalDays)
                    .Where(d => d >= 0m)
                    .OrderBy(d => d)
                    .ToList();

                return new TransportationCarrierOverviewRowDto
                {
                    CarrierCode = g.Key,
                    CarrierName = carrierNames.GetValueOrDefault(g.Key, g.Key),
                    ServiceLevels = g.Select(x => x.CarrierServiceLevel.ToString()).Distinct().OrderBy(s => s).ToList(),
                    EligibleShipmentCount = g.Count(),
                    DeliveredCount = cDelivered.Count,
                    OnTimeCount = cOnTime,
                    LateCount = cLate,
                    UnknownSlaCount = cUnknown,
                    FirstAttemptEligibleCount = cFadrElig.Count,
                    FirstAttemptSuccessCount = cFadrOk,
                    FirstAttemptFailureCount = cFadrFail,
                    FirstAttemptUnknownCount = cFadrUnknown,
                    ExceptionCount = g.Count(x => x.HasDeliveryException),
                    OnTimeDeliveryRatePercent = cSlaEval > 0 ? Math.Round((decimal)cOnTime / cSlaEval * 100m, 2) : null,
                    FirstAttemptDeliveryRatePercent = cFadrElig.Count > 0 ? Math.Round((decimal)cFadrOk / cFadrElig.Count * 100m, 2) : null,
                    AverageTransitDays = cTransit.Count > 0 ? Math.Round(cTransit.Average(), 2) : null,
                    MedianTransitDays = cTransit.Count > 0 ? Math.Round(ComputeLinearPercentile(cTransit, 50m), 2) : null,
                    SampleSize = cTransit.Count,
                    IsStatisticallyReliable = cTransit.Count >= MinimumReliableSampleSize,
                    HasConfiguredSlaPolicy = activePolicyCarriers.Contains(g.Key)
                };
            })
            .ToList();

        // Service-level breakdowns
        var serviceLevelBreakdowns = complianceRows
            .GroupBy(r => r.CarrierServiceLevel)
            .OrderBy(g => g.Key.ToString())
            .Select(g =>
            {
                var sDel = g.Where(x => x.DeliveredAtUtc.HasValue).ToList();
                var sOnTime = sDel.Count(x => x.IsOnTime == true);
                var sLate = sDel.Count(x => x.IsOnTime == false);
                var sSla = sOnTime + sLate;
                var sTransit = sDel
                    .Select(x => x.ActualTransitDays ?? (decimal)(x.DeliveredAtUtc!.Value - x.DispatchedAtUtc).TotalDays)
                    .Where(d => d >= 0m)
                    .ToList();

                return new TransportationServiceLevelRowDto
                {
                    ServiceLevel = g.Key.ToString(),
                    ShipmentCount = g.Count(),
                    DeliveredCount = sDel.Count,
                    OnTimeDeliveryRatePercent = sSla > 0 ? Math.Round((decimal)sOnTime / sSla * 100m, 2) : null,
                    AverageTransitDays = sTransit.Count > 0 ? Math.Round(sTransit.Average(), 2) : null,
                    ExceptionCount = g.Count(x => x.HasDeliveryException)
                };
            })
            .ToList();

        var lastTimestamp = complianceRows.Count > 0
            ? complianceRows.Max(r => r.UpdatedAt ?? r.CreatedAt)
            : (DateTime?)null;
        var freshness = complianceRows.Count == 0 && pendingCount == 0
            ? "NoData"
            : lastTimestamp.HasValue && (nowUtc - lastTimestamp.Value).TotalHours > 24.0
                ? "Stale"
                : "Fresh";

        return new TransportationOverviewDto
        {
            FacilityId = facilityId,
            ClientId = clientId,
            FacilityTimezone = facilityTz,
            FacilityLocalDate = facilityLocalDate,
            CountryCode = countryCode,
            ReportingCurrencyCode = reportingCurrency,
            StartDateUtc = start,
            EndDateUtc = end,
            CalculatedAtUtc = lastTimestamp ?? nowUtc,
            DataFreshnessStatus = freshness,
            TotalShipments = totalShipments,
            PendingCount = pendingCount,
            InTransitCount = inTransitCount,
            DispatchedCount = dispatchedCount,
            DeliveredCount = deliveredCount,
            OnTimeCount = onTimeCount,
            LateCount = lateCount,
            UnknownSlaOutcomeCount = unknownSlaCount,
            DeliveryExceptionCount = exceptionCount,
            FirstAttemptEligibleCount = firstAttemptEligible.Count,
            FirstAttemptSuccessCount = firstAttemptSuccess,
            FirstAttemptFailureCount = firstAttemptFailure,
            FirstAttemptUnknownCount = firstAttemptUnknown,
            ExcludedInvalidTransitCount = excludedInvalidTransit,
            OnTimeDeliveryRatePercent = otdr,
            FirstAttemptDeliveryRatePercent = fadr,
            DeliveryExceptionRatePercent = excRate,
            AverageTransitDays = avgTransit,
            MedianTransitDays = medianTransit,
            TransitSampleSize = validTransitDays.Count,
            MinimumSampleSize = MinimumReliableSampleSize,
            IsStatisticallyReliable = validTransitDays.Count >= MinimumReliableSampleSize,
            DailyTrends = dailyTrends,
            CarrierScorecards = carrierScorecards,
            ServiceLevelBreakdowns = serviceLevelBreakdowns,
            KpiDefinitions = new Dictionary<string, string>
            {
                ["OTDR"] = "OnTimeCount / (OnTimeCount + LateCount) * 100. Excludes undelivered shipments and deliveries with unknown SLA outcome.",
                ["FADR"] = "FirstAttemptSuccessCount / FirstAttemptEligibleCount * 100. Only delivered shipments with recorded attempt evidence.",
                ["ExceptionRate"] = "DeliveryExceptionCount / DispatchedCount * 100.",
                ["TransitTime"] = "Elapsed days (DeliveredAtUtc - DispatchedAtUtc) for non-negative delivered observations; statistical reliability requires n >= 30."
            }
        };
    }

    public async Task<TransportationFreightSummaryDto> GetTransportationFreightSummaryAsync(
        DateTime startDateUtc,
        DateTime endDateUtc,
        Guid? facilityId = null,
        Guid? clientId = null,
        string? carrierCode = null,
        CarrierServiceLevel? serviceLevel = null,
        string? requestedReportingCurrency = null,
        DateTime? asOfUtc = null,
        CancellationToken cancellationToken = default)
    {
        var start = DateTime.SpecifyKind(startDateUtc.Date, DateTimeKind.Utc);
        var end = DateTime.SpecifyKind(endDateUtc.Date, DateTimeKind.Utc);
        if (end < start)
            throw new ValidationException("EndDateUtc", "EndDateUtc cannot be earlier than StartDateUtc.");
        if ((end - start).TotalDays > 366)
            throw new ValidationException("DateRange", "Reporting period cannot exceed 366 days.");

        var endExclusive = end.AddDays(1);
        var nowUtc = DateTime.UtcNow;
        var effectiveAsOf = asOfUtc.HasValue
            ? (asOfUtc.Value.Kind == DateTimeKind.Utc ? asOfUtc.Value : DateTime.SpecifyKind(asOfUtc.Value, DateTimeKind.Utc))
            : endExclusive.AddTicks(-1);

        string? facilityTz = null;
        string? countryCode = null;
        string? facilityReportingCurrency = null;

        if (facilityId.HasValue)
        {
            var fac = await _dbContext.Facilities
                .AsNoTracking()
                .FirstOrDefaultAsync(f => f.Id == facilityId.Value, cancellationToken);
            if (fac != null)
            {
                facilityTz = fac.Timezone;
                countryCode = fac.CountryCode;
                facilityReportingCurrency = fac.DefaultCurrencyCode;
            }
        }

        // P754-F05: Fail-closed currency validation against active CurrencyMaster (NO empty-master bypass!).
        string? targetReportingCurrency = !string.IsNullOrWhiteSpace(requestedReportingCurrency)
            ? requestedReportingCurrency.Trim().ToUpperInvariant()
            : (!string.IsNullOrWhiteSpace(facilityReportingCurrency) ? facilityReportingCurrency.Trim().ToUpperInvariant() : null);

        var activeCurrencies = new HashSet<string>(
            await _dbContext.Currencies
                .AsNoTracking()
                .Where(c => c.IsActive)
                .Select(c => c.CurrencyCode)
                .ToListAsync(cancellationToken),
            StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(requestedReportingCurrency) &&
            !IsValidActiveCurrency(targetReportingCurrency, activeCurrencies))
        {
            throw new ValidationException("ReportingCurrency", $"Requested reporting currency '{requestedReportingCurrency}' is not an active ISO-4217 currency in CurrencyMaster.");
        }

        if (targetReportingCurrency != null && !IsValidActiveCurrency(targetReportingCurrency, activeCurrencies))
        {
            targetReportingCurrency = null;
        }

        // Load shipments in window to track missing-cost coverage truthfully
        var compQuery = _dbContext.CarrierSlaComplianceRecords
            .AsNoTracking()
            .Where(r => r.DispatchedAtUtc >= start && r.DispatchedAtUtc < endExclusive);
        if (facilityId.HasValue)
            compQuery = compQuery.Where(r => r.FacilityId == facilityId.Value);
        if (clientId.HasValue)
            compQuery = compQuery.Where(r => r.ClientId == clientId.Value);
        if (!string.IsNullOrWhiteSpace(carrierCode))
        {
            var normCarrier = carrierCode.Trim().ToUpperInvariant();
            compQuery = compQuery.Where(r => r.CarrierCode == normCarrier);
        }
        if (serviceLevel.HasValue)
            compQuery = compQuery.Where(r => r.CarrierServiceLevel == serviceLevel.Value);

        var dispatchedCompliance = await compQuery
            .Select(r => new
            {
                r.ShipmentId,
                r.ClientId,
                r.FacilityId,
                r.TrackingNumber,
                r.CarrierCode,
                r.CarrierServiceLevel,
                r.DispatchedAtUtc,
                r.DestinationCountry,
                r.DestinationStateOrRegion,
                r.DestinationPostalCodePrefix
            })
            .ToListAsync(cancellationToken);

        var complianceByShipId = dispatchedCompliance
            .GroupBy(r => r.ShipmentId)
            .ToDictionary(g => g.Key, g => g.First());

        // Load buy-side CarrierCostRecords (preserving original source currency — NEVER relabeling!)
        var costQuery = _dbContext.CarrierCostRecords
            .AsNoTracking()
            .Where(c => c.CostAssessedAtUtc >= start && c.CostAssessedAtUtc < endExclusive);
        if (facilityId.HasValue)
            costQuery = costQuery.Where(c => c.FacilityId == facilityId.Value);
        if (clientId.HasValue)
            costQuery = costQuery.Where(c => c.ClientId == clientId.Value);
        if (!string.IsNullOrWhiteSpace(carrierCode))
        {
            var normCarrier = carrierCode.Trim().ToUpperInvariant();
            costQuery = costQuery.Where(c => c.CarrierCode.ToUpper() == normCarrier);
        }
        if (serviceLevel.HasValue)
            costQuery = costQuery.Where(c => c.CarrierServiceLevel == serviceLevel.Value);

        var costRecords = await costQuery
            .OrderByDescending(c => c.CostAssessedAtUtc)
            .ThenBy(c => c.Id)
            .ToListAsync(cancellationToken);

        // Group cost records by ShipmentId to distinguish Expected/Estimated vs Actual/Invoiced vs Reconciled
        var costsByShipment = costRecords.GroupBy(c => c.ShipmentId).ToDictionary(g => g.Key, g => g.ToList());
        var allShipmentIds = complianceByShipId.Keys
            .Concat(costsByShipment.Keys)
            .Distinct()
            .ToList();

        // P754-F04: Load authoritative Shipment & Package metadata for shipment-scoped rate-agreement rating
        var shipmentDetails = allShipmentIds.Count > 0
            ? await _dbContext.Shipments
                .AsNoTracking()
                .Include(s => s.Packages)
                .Where(s => allShipmentIds.Contains(s.Id))
                .ToDictionaryAsync(s => s.Id, cancellationToken)
            : new Dictionary<Guid, Shipment>();

        // P754-F04-R01: Load ALL non-deleted CarrierRateAgreements WITH Tiers whose historical effective window
        // overlaps [start, effectiveAsOf] — DO NOT exclude valid historical agreements solely because IsActive == false!
        var agreementQuery = _dbContext.CarrierRateAgreements
            .AsNoTracking()
            .Include(a => a.Tiers)
            .Where(a => !a.IsDeleted &&
                        a.EffectiveFromUtc <= effectiveAsOf &&
                        (a.EffectiveToUtc == null || a.EffectiveToUtc >= start));
        if (facilityId.HasValue)
            agreementQuery = agreementQuery.Where(a => a.FacilityId == null || a.FacilityId == facilityId.Value);
        if (clientId.HasValue)
            agreementQuery = agreementQuery.Where(a => a.ClientId == null || a.ClientId == clientId.Value);

        var agreements = await agreementQuery.ToListAsync(cancellationToken);

        const decimal displayComparisonTolerance = 0.01m;

        int shipmentsWithExpected = 0;
        int shipmentsWithEstimatedReevaluation = 0;
        int shipmentsWithActual = 0;
        int shipmentsWithReconciled = 0;
        int shipmentsWithMissingCost = 0;
        int shipmentsWithExplicitZero = 0;
        int unreconciledCount = 0;
        int discrepancyCount = 0;
        int currencyMismatchCount = 0;

        var reconRows = new List<TransportationReconciliationRowDto>();

        // P754-F03 & P754-F04-R01: Independent per-component native currency partition accumulators.
        // Authoritative expected freight & variance are strictly separated from reconstructed estimated reevaluations!
        var partShipments = new Dictionary<string, HashSet<Guid>>(StringComparer.OrdinalIgnoreCase);
        var partActualShipments = new Dictionary<string, HashSet<Guid>>(StringComparer.OrdinalIgnoreCase);
        var partExpectedShipments = new Dictionary<string, HashSet<Guid>>(StringComparer.OrdinalIgnoreCase);
        var partComponentCount = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var partRecordCount = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var partExpected = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var partHasExpected = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var partReconstructedEst = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var partHasReconstructedEst = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var partEstimated = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var partHasEstimated = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var partActual = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var partHasActual = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var partReconciled = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var partHasReconciled = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var partAccessorial = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var partHasAccessorial = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var partWeightKg = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var partUnreconciled = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var partDiscrepancies = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var partVarianceSum = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var partVarianceComparable = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var partEstVarianceSum = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var partEstVarianceComparable = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        void EnsurePartition(string curr, Guid shipId)
        {
            if (!partShipments.TryGetValue(curr, out var set))
            {
                set = [];
                partShipments[curr] = set;
            }
            set.Add(shipId);
        }

        var carrierAcc = new Dictionary<(string Carrier, string Svc, string Curr),
            (HashSet<Guid> Ships, int Components, decimal Exp, bool HasExp, decimal Act, bool HasAct, decimal Acc, bool HasAcc, decimal Var, bool HasVar, int Disc)>();

        void AddCarrierComponent(
            string cCode, string svcLevel, string curr, Guid shipId,
            decimal? exp = null, decimal? act = null, decimal? acc = null, decimal? varAmt = null, bool isDisc = false)
        {
            var cKey = (cCode, svcLevel, curr);
            if (!carrierAcc.TryGetValue(cKey, out var cVal))
                cVal = ([], 0, 0m, false, 0m, false, 0m, false, 0m, false, 0);
            cVal.Ships.Add(shipId);
            if (exp.HasValue) { cVal.Exp += exp.Value; cVal.HasExp = true; cVal.Components++; }
            if (act.HasValue) { cVal.Act += act.Value; cVal.HasAct = true; cVal.Components++; }
            if (acc.HasValue) { cVal.Acc += acc.Value; cVal.HasAcc = true; }
            if (varAmt.HasValue) { cVal.Var += varAmt.Value; cVal.HasVar = true; }
            if (isDisc) cVal.Disc++;
            carrierAcc[cKey] = cVal;
        }

        foreach (var shipId in allShipmentIds)
        {
            costsByShipment.TryGetValue(shipId, out var shipCosts);
            shipCosts ??= [];
            shipmentDetails.TryGetValue(shipId, out var shipment);
            complianceByShipId.TryGetValue(shipId, out var compRow);

            if (shipCosts.Count == 0)
            {
                shipmentsWithMissingCost++;
                continue;
            }

            var estimatedRec = shipCosts.FirstOrDefault(c => c.Status == CarrierCostStatus.Estimated);
            var actualRec = shipCosts.FirstOrDefault(c =>
                c.Status == CarrierCostStatus.ActualConfirmed ||
                c.Status == CarrierCostStatus.Invoiced ||
                c.Status == CarrierCostStatus.Reconciled ||
                c.Status == CarrierCostStatus.Disputed);
            var primaryRec = actualRec ?? estimatedRec ?? shipCosts[0];

            var effectiveClientId = shipment?.ClientId ?? compRow?.ClientId ?? primaryRec.ClientId;
            var effectiveFacilityId = shipment?.FacilityId ?? compRow?.FacilityId ?? primaryRec.FacilityId;
            var effectiveCarrierCode = primaryRec.CarrierCode.Trim().ToUpperInvariant();
            var effectiveServiceLevel = primaryRec.CarrierServiceLevel;
            var effectiveServiceLevelStr = effectiveServiceLevel.ToString();
            var effectiveTimestamp = shipment?.DispatchedAtUtc
                ?? compRow?.DispatchedAtUtc
                ?? actualRec?.CostAssessedAtUtc
                ?? estimatedRec?.CostAssessedAtUtc
                ?? primaryRec.CostAssessedAtUtc;

            // 1. Validate Estimated / Expected charge independently (P754-F03, F04, F04-R01, F05)
            // Strictly distinguish:
            //   - AuthoritativeQuote (persisted CarrierCostStatus.Estimated)
            //   - AuthoritativeHistoricalContract (FlatFee or shipment-originated PerUnit weight/pieces under historical effective agreement)
            //   - EstimatedReevaluation (reconstructed from subsequent invoice weight -> NEVER folded into authoritative expected/variance!)
            //   - Unavailable (missing quote & missing/incomplete rating inputs)
            decimal? expectedAmount = null;
            string? expectedCurrency = null;
            string expectedBasis = "Unavailable";
            string expectedProvenance = "Unavailable";
            string? agreementCode = null;
            int? agreementVersion = null;
            decimal? estimatedReevalAmount = null;
            string? estimatedReevalCurrency = null;
            decimal? estimatedValidAmount = null;
            string? estimatedValidCurrency = null;

            if (estimatedRec != null)
            {
                var estCurr = estimatedRec.Currency?.Trim().ToUpperInvariant();
                if (IsValidActiveCurrency(estCurr, activeCurrencies))
                {
                    expectedAmount = estimatedRec.TotalCarrierCost;
                    expectedCurrency = estCurr;
                    expectedBasis = "AuthoritativeQuote";
                    expectedProvenance = "CarrierQuoteEstimate";
                    estimatedValidAmount = estimatedRec.TotalCarrierCost;
                    estimatedValidCurrency = estCurr;
                }
                else
                {
                    expectedProvenance = "UnavailableInvalidCurrency";
                }
            }
            else
            {
                // P754-F04-R01: Resolve historical agreement version strictly by shipment effective timestamp
                // (including valid historical inactive versions, never applying superseding agreements retroactively).
                var rated = ResolveContractedExpectedFreight(
                    agreements,
                    activeCurrencies,
                    effectiveCarrierCode,
                    effectiveServiceLevel,
                    effectiveClientId,
                    effectiveFacilityId,
                    effectiveTimestamp,
                    shipment,
                    actualRec,
                    compRow?.DestinationCountry,
                    compRow?.DestinationStateOrRegion,
                    compRow?.DestinationPostalCodePrefix);

                expectedBasis = rated.Basis;
                expectedProvenance = rated.Provenance;
                agreementCode = rated.AgreementCode;
                agreementVersion = rated.AgreementVersion;

                if (rated.Basis == "AuthoritativeHistoricalContract")
                {
                    expectedAmount = rated.Amount;
                    expectedCurrency = rated.Currency;
                }
                else if (rated.Basis == "EstimatedReevaluation")
                {
                    // NEVER represent subsequent-invoice-weight reevaluation as authoritative expected freight!
                    estimatedReevalAmount = rated.Amount;
                    estimatedReevalCurrency = rated.Currency;
                }
            }

            // 2. Validate Actual charge independently (P754-F03, F05)
            decimal? actualAmount = null;
            string? actualCurrency = null;
            string actualProvenance = "Unavailable";
            if (actualRec != null)
            {
                var actCurr = actualRec.Currency?.Trim().ToUpperInvariant();
                if (IsValidActiveCurrency(actCurr, activeCurrencies))
                {
                    actualAmount = actualRec.TotalCarrierCost;
                    actualCurrency = actCurr;
                    actualProvenance = actualRec.Status == CarrierCostStatus.Reconciled ? "ReconciledCarrierInvoice"
                        : actualRec.Status == CarrierCostStatus.Invoiced ? "CarrierInvoice"
                        : actualRec.Status == CarrierCostStatus.Disputed ? "DisputedCarrierInvoice"
                        : "ConfirmedCarrierCost";
                }
                else
                {
                    actualProvenance = "UnavailableInvalidCurrency";
                }
            }

            // 3. Validate Accessorial component independently
            decimal? accessorialAmount = null;
            string? accessorialCurrency = null;
            if (actualAmount.HasValue && actualRec != null)
            {
                accessorialAmount = actualRec.AccessorialCost;
                accessorialCurrency = actualCurrency;
            }
            else if (estimatedValidAmount.HasValue && estimatedRec != null)
            {
                accessorialAmount = estimatedRec.AccessorialCost;
                accessorialCurrency = estimatedValidCurrency;
            }

            // If NEITHER expected NOR estimated reevaluation NOR actual has a valid active currency, fail closed as missing cost
            if (!expectedAmount.HasValue && !estimatedReevalAmount.HasValue && !actualAmount.HasValue)
            {
                shipmentsWithMissingCost++;
                continue;
            }

            if ((actualAmount.HasValue && actualAmount.Value == 0m && actualRec!.BaseTransportationCost == 0m) ||
                (!actualAmount.HasValue && expectedAmount.HasValue && expectedAmount.Value == 0m))
            {
                shipmentsWithExplicitZero++;
            }

            if (expectedAmount.HasValue) shipmentsWithExpected++;
            if (estimatedReevalAmount.HasValue) shipmentsWithEstimatedReevaluation++;
            if (actualAmount.HasValue) shipmentsWithActual++;
            if (actualAmount.HasValue && actualRec?.Status == CarrierCostStatus.Reconciled) shipmentsWithReconciled++;

            // Authoritative variance (strictly Authoritative expected vs Actual)
            bool authCurrencyMismatch = expectedCurrency != null && actualCurrency != null &&
                                        !string.Equals(expectedCurrency, actualCurrency, StringComparison.OrdinalIgnoreCase);
            bool estCurrencyMismatch = !expectedAmount.HasValue && estimatedReevalCurrency != null && actualCurrency != null &&
                                       !string.Equals(estimatedReevalCurrency, actualCurrency, StringComparison.OrdinalIgnoreCase);
            bool currencyMismatch = authCurrencyMismatch || estCurrencyMismatch;

            decimal? variance = null;
            string? varianceCurrency = null;
            if (expectedAmount.HasValue && actualAmount.HasValue && !authCurrencyMismatch)
            {
                variance = Math.Round(actualAmount.Value - expectedAmount.Value, 2);
                varianceCurrency = actualCurrency;
            }

            // Separate estimated variance (NEVER mixed into authoritative VarianceAmount!)
            decimal? estimatedVariance = null;
            string? estimatedVarianceCurrency = null;
            if (estimatedReevalAmount.HasValue && actualAmount.HasValue && !estCurrencyMismatch)
            {
                estimatedVariance = Math.Round(actualAmount.Value - estimatedReevalAmount.Value, 2);
                estimatedVarianceCurrency = actualCurrency;
            }

            if (currencyMismatch)
            {
                currencyMismatchCount++;
            }

            bool isDiscrepancy = actualRec?.Status == CarrierCostStatus.Disputed ||
                                 currencyMismatch ||
                                 (variance.HasValue && Math.Abs(variance.Value) > displayComparisonTolerance);
            bool isUnreconciled = !actualAmount.HasValue || actualRec == null || actualRec.Status != CarrierCostStatus.Reconciled;
            if (isUnreconciled) unreconciledCount++;
            if (isDiscrepancy) discrepancyCount++;

            string reconStatus = currencyMismatch
                ? "CurrencyMismatchUnavailable"
                : !actualAmount.HasValue
                    ? (actualRec != null ? "UnavailableInvalidActualCurrency" : "EstimatedOnlyUnreconciled")
                    : actualRec!.Status == CarrierCostStatus.Disputed
                        ? "Disputed"
                        : actualRec.Status == CarrierCostStatus.Reconciled
                            ? (isDiscrepancy ? "ReconciledWithVariance" : "Reconciled")
                            : (isDiscrepancy ? "DiscrepancyDetected" : "Unreconciled");

            string? exReason = currencyMismatch
                ? $"Expected currency ({expectedCurrency ?? estimatedReevalCurrency}) does not match actual currency ({actualCurrency}); variance marked unavailable."
                : actualRec?.Status == CarrierCostStatus.Disputed
                    ? (actualRec.Notes ?? "Carrier invoice disputed.")
                    : (variance.HasValue && Math.Abs(variance.Value) > displayComparisonTolerance
                        ? $"Actual charge differs from authoritative expected by {varianceCurrency} {variance.Value:+0.00;-0.00}."
                        : (estimatedVariance.HasValue && Math.Abs(estimatedVariance.Value) > displayComparisonTolerance
                            ? $"Estimated reevaluation differs from actual by {estimatedVarianceCurrency} {estimatedVariance.Value:+0.00;-0.00} (non-authoritative)."
                            : null));

            reconRows.Add(new TransportationReconciliationRowDto
            {
                ShipmentId = shipId,
                CarrierCostRecordId = primaryRec.Id,
                TrackingNumber = primaryRec.TrackingNumber ?? string.Empty,
                CarrierCode = effectiveCarrierCode,
                ServiceLevel = effectiveServiceLevelStr,
                CostStatus = primaryRec.Status.ToString(),
                CarrierInvoiceNumber = primaryRec.CarrierInvoiceNumber,
                ExpectedCharge = expectedAmount,
                ExpectedCurrency = expectedCurrency,
                ExpectedChargeBasis = expectedBasis,
                ExpectedChargeProvenance = expectedProvenance,
                AgreementCode = agreementCode,
                AgreementVersion = agreementVersion,
                EstimatedReevaluatedCharge = estimatedReevalAmount,
                EstimatedReevaluatedCurrency = estimatedReevalCurrency,
                ActualCharge = actualAmount,
                ActualCurrency = actualCurrency,
                ActualChargeProvenance = actualProvenance,
                AccessorialCharge = accessorialAmount,
                AccessorialCurrency = accessorialCurrency,
                VarianceAmount = variance,
                VarianceCurrency = varianceCurrency,
                EstimatedVarianceAmount = estimatedVariance,
                EstimatedVarianceCurrency = estimatedVarianceCurrency,
                HasCurrencyMismatch = currencyMismatch,
                ReconciliationStatus = reconStatus,
                ExceptionReason = exReason,
                AssessedAtUtc = primaryRec.CostAssessedAtUtc,
                ReconciledAtUtc = primaryRec.ReconciledAtUtc
            });

            // 4. Accumulate each valid monetary component into its OWN native currency partition (P754-F03)
            var touchedCurrencies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Count valid cost records per their own currency
            foreach (var rec in shipCosts)
            {
                var rc = rec.Currency?.Trim().ToUpperInvariant();
                if (IsValidActiveCurrency(rc, activeCurrencies))
                {
                    partRecordCount[rc!] = partRecordCount.GetValueOrDefault(rc!) + 1;
                }
            }

            if (expectedAmount.HasValue && expectedCurrency != null)
            {
                EnsurePartition(expectedCurrency, shipId);
                touchedCurrencies.Add(expectedCurrency);
                if (!partExpectedShipments.TryGetValue(expectedCurrency, out var expSet))
                {
                    expSet = [];
                    partExpectedShipments[expectedCurrency] = expSet;
                }
                expSet.Add(shipId);
                partExpected[expectedCurrency] = partExpected.GetValueOrDefault(expectedCurrency) + expectedAmount.Value;
                partHasExpected[expectedCurrency] = true;
                partComponentCount[expectedCurrency] = partComponentCount.GetValueOrDefault(expectedCurrency) + 1;
                AddCarrierComponent(effectiveCarrierCode, effectiveServiceLevelStr, expectedCurrency, shipId, exp: expectedAmount.Value);
            }

            if (estimatedReevalAmount.HasValue && estimatedReevalCurrency != null)
            {
                EnsurePartition(estimatedReevalCurrency, shipId);
                touchedCurrencies.Add(estimatedReevalCurrency);
                partReconstructedEst[estimatedReevalCurrency] = partReconstructedEst.GetValueOrDefault(estimatedReevalCurrency) + estimatedReevalAmount.Value;
                partHasReconstructedEst[estimatedReevalCurrency] = true;
                partComponentCount[estimatedReevalCurrency] = partComponentCount.GetValueOrDefault(estimatedReevalCurrency) + 1;
            }

            if (estimatedValidAmount.HasValue && estimatedValidCurrency != null)
            {
                EnsurePartition(estimatedValidCurrency, shipId);
                touchedCurrencies.Add(estimatedValidCurrency);
                partEstimated[estimatedValidCurrency] = partEstimated.GetValueOrDefault(estimatedValidCurrency) + estimatedValidAmount.Value;
                partHasEstimated[estimatedValidCurrency] = true;
            }

            if (actualAmount.HasValue && actualCurrency != null && actualRec != null)
            {
                EnsurePartition(actualCurrency, shipId);
                touchedCurrencies.Add(actualCurrency);
                if (!partActualShipments.TryGetValue(actualCurrency, out var actSet))
                {
                    actSet = [];
                    partActualShipments[actualCurrency] = actSet;
                }
                actSet.Add(shipId);
                partActual[actualCurrency] = partActual.GetValueOrDefault(actualCurrency) + actualAmount.Value;
                partHasActual[actualCurrency] = true;
                partComponentCount[actualCurrency] = partComponentCount.GetValueOrDefault(actualCurrency) + 1;

                if (actualRec.Status == CarrierCostStatus.Reconciled)
                {
                    partReconciled[actualCurrency] = partReconciled.GetValueOrDefault(actualCurrency) + actualAmount.Value;
                    partHasReconciled[actualCurrency] = true;
                }

                if (actualRec.BilledWeightKg.HasValue && actualRec.BilledWeightKg.Value > 0m)
                {
                    partWeightKg[actualCurrency] = partWeightKg.GetValueOrDefault(actualCurrency) + actualRec.BilledWeightKg.Value;
                }

                AddCarrierComponent(effectiveCarrierCode, effectiveServiceLevelStr, actualCurrency, shipId, act: actualAmount.Value);
            }

            if (accessorialAmount.HasValue && accessorialCurrency != null)
            {
                EnsurePartition(accessorialCurrency, shipId);
                touchedCurrencies.Add(accessorialCurrency);
                partAccessorial[accessorialCurrency] = partAccessorial.GetValueOrDefault(accessorialCurrency) + accessorialAmount.Value;
                partHasAccessorial[accessorialCurrency] = true;
                AddCarrierComponent(effectiveCarrierCode, effectiveServiceLevelStr, accessorialCurrency, shipId, acc: accessorialAmount.Value);
            }

            if (variance.HasValue && varianceCurrency != null)
            {
                partVarianceSum[varianceCurrency] = partVarianceSum.GetValueOrDefault(varianceCurrency) + variance.Value;
                partVarianceComparable[varianceCurrency] = true;
                AddCarrierComponent(effectiveCarrierCode, effectiveServiceLevelStr, varianceCurrency, shipId, varAmt: variance.Value);
            }

            if (estimatedVariance.HasValue && estimatedVarianceCurrency != null)
            {
                partEstVarianceSum[estimatedVarianceCurrency] = partEstVarianceSum.GetValueOrDefault(estimatedVarianceCurrency) + estimatedVariance.Value;
                partEstVarianceComparable[estimatedVarianceCurrency] = true;
            }

            // Attribute discrepancy/unreconciled status to primary valid currency without duplicating across partitions
            var statusCurrency = actualCurrency ?? expectedCurrency ?? estimatedReevalCurrency;
            if (statusCurrency != null)
            {
                if (isUnreconciled)
                    partUnreconciled[statusCurrency] = partUnreconciled.GetValueOrDefault(statusCurrency) + 1;
                if (isDiscrepancy)
                {
                    partDiscrepancies[statusCurrency] = partDiscrepancies.GetValueOrDefault(statusCurrency) + 1;
                    AddCarrierComponent(effectiveCarrierCode, effectiveServiceLevelStr, statusCurrency, shipId, isDisc: true);
                }
            }
        }

        // Build native currency partitions with optional VerifiedApproved FX conversion
        var partitions = new List<TransportationFreightCurrencyPartitionDto>();
        bool anyFxUnavailable = false;
        foreach (var curr in partShipments.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
        {
            var sCount = partShipments[curr].Count;
            var actShipCount = partActualShipments.TryGetValue(curr, out var aSet) ? aSet.Count : 0;
            var expShipCount = partExpectedShipments.TryGetValue(curr, out var eSet) ? eSet.Count : 0;

            // P754-F03 & P754-F04-R01: Preserve explicit 0.00 vs unavailable null, and keep reconstructed estimates separate!
            decimal? exp = partHasExpected.GetValueOrDefault(curr) ? Math.Round(partExpected.GetValueOrDefault(curr), 2) : null;
            decimal? reconEst = partHasReconstructedEst.GetValueOrDefault(curr) ? Math.Round(partReconstructedEst.GetValueOrDefault(curr), 2) : null;
            decimal? est = partHasEstimated.GetValueOrDefault(curr) ? Math.Round(partEstimated.GetValueOrDefault(curr), 2) : null;
            decimal? act = partHasActual.GetValueOrDefault(curr) ? Math.Round(partActual.GetValueOrDefault(curr), 2) : null;
            decimal? rec = partHasReconciled.GetValueOrDefault(curr) ? Math.Round(partReconciled.GetValueOrDefault(curr), 2) : null;
            decimal? acc = partHasAccessorial.GetValueOrDefault(curr) ? Math.Round(partAccessorial.GetValueOrDefault(curr), 2) : null;
            var wt = partWeightKg.GetValueOrDefault(curr);
            decimal? pVar = partVarianceComparable.GetValueOrDefault(curr) ? Math.Round(partVarianceSum.GetValueOrDefault(curr), 2) : null;
            decimal? pEstVar = partEstVarianceComparable.GetValueOrDefault(curr) ? Math.Round(partEstVarianceSum.GetValueOrDefault(curr), 2) : null;

            string fxStatus = "NotRequested";
            string? convCurr = null;
            decimal? convAct = null;
            decimal? convExp = null;
            decimal? fxRate = null;
            DateTime? fxEff = null;
            string? fxSrc = null;
            string? fxProv = null;

            if (!string.IsNullOrWhiteSpace(targetReportingCurrency))
            {
                convCurr = targetReportingCurrency;
                if (string.Equals(curr, targetReportingCurrency, StringComparison.OrdinalIgnoreCase))
                {
                    fxStatus = "SameCurrency";
                    convAct = act;
                    convExp = exp;
                    fxRate = 1.0m;
                    fxEff = effectiveAsOf;
                    fxSrc = "SameCurrencyIdentity";
                    fxProv = "SameCurrencyIdentity";
                }
                else
                {
                    var (rate, effDate, src, prov) = await WorkforceScheduleContextResolver.TryResolveApprovedFxRateAsync(
                        _dbContext, curr, targetReportingCurrency, effectiveAsOf, cancellationToken);
                    if (rate.HasValue)
                    {
                        fxStatus = "ConvertedApprovedFx";
                        fxRate = rate.Value;
                        fxEff = effDate;
                        fxSrc = src;
                        fxProv = prov;
                        convAct = act.HasValue ? Math.Round(act.Value * rate.Value, 2) : null;
                        convExp = exp.HasValue ? Math.Round(exp.Value * rate.Value, 2) : null;
                    }
                    else
                    {
                        fxStatus = "FxUnavailable";
                        fxProv = $"UnavailableApprovedFxRate:{curr}->{targetReportingCurrency}";
                        anyFxUnavailable = true;
                    }
                }
            }

            partitions.Add(new TransportationFreightCurrencyPartitionDto
            {
                CurrencyCode = curr,
                ShipmentCount = sCount,
                ActualCostedShipmentCount = actShipCount,
                ExpectedCostedShipmentCount = expShipCount,
                MonetaryComponentCount = partComponentCount.GetValueOrDefault(curr),
                CostedRecordCount = partRecordCount.GetValueOrDefault(curr),
                ExpectedFreightCost = exp,
                ReconstructedEstimatedFreightCost = reconEst,
                EstimatedFreightCost = est,
                ActualRecordedFreightCost = act,
                ReconciledFreightCost = rec,
                AccessorialCost = acc,
                FreightVariance = pVar,
                EstimatedFreightVariance = pEstVar,
                CostPerShipment = actShipCount > 0 && act.HasValue ? Math.Round(act.Value / actShipCount, 2) : null,
                CostPerKg = wt > 0m && act.HasValue ? Math.Round(act.Value / wt, 4) : null,
                UnreconciledCount = partUnreconciled.GetValueOrDefault(curr),
                DiscrepancyCount = partDiscrepancies.GetValueOrDefault(curr),
                FxStatus = fxStatus,
                ConvertedReportingCurrencyCode = convCurr,
                ConvertedActualFreightCost = convAct,
                ConvertedExpectedFreightCost = convExp,
                AppliedFxRate = fxRate,
                FxRateEffectiveDateUtc = fxEff,
                FxRateSource = fxSrc,
                FxRateProvenance = fxProv
            });
        }

        var carrierBreakdowns = carrierAcc
            .OrderBy(kv => kv.Key.Carrier)
            .ThenBy(kv => kv.Key.Svc)
            .ThenBy(kv => kv.Key.Curr)
            .Select(kv => new TransportationCarrierFreightRowDto
            {
                CarrierCode = kv.Key.Carrier,
                ServiceLevel = kv.Key.Svc,
                CurrencyCode = kv.Key.Curr,
                ShipmentCount = kv.Value.Ships.Count,
                MonetaryComponentCount = kv.Value.Components,
                ExpectedFreightCost = kv.Value.HasExp ? Math.Round(kv.Value.Exp, 2) : null,
                ActualRecordedFreightCost = kv.Value.HasAct ? Math.Round(kv.Value.Act, 2) : null,
                AccessorialCost = kv.Value.HasAcc ? Math.Round(kv.Value.Acc, 2) : null,
                FreightVariance = kv.Value.HasVar ? Math.Round(kv.Value.Var, 2) : null,
                DiscrepancyCount = kv.Value.Disc
            })
            .ToList();

        var totalEval = allShipmentIds.Count;
        var costedShipments = totalEval - shipmentsWithMissingCost;
        var coveragePct = totalEval > 0 ? Math.Round((decimal)costedShipments / totalEval * 100m, 2) : 0m;
        var isMixed = partitions.Count > 1;
        var valStatus = totalEval == 0
            ? "NoData"
            : partitions.Count == 0
                ? "UnavailableMissingCost"
                : anyFxUnavailable && !string.IsNullOrWhiteSpace(requestedReportingCurrency)
                    ? "UnavailableMissingFx"
                    : isMixed
                        ? "MixedCurrencyPartitioned"
                        : shipmentsWithMissingCost > 0 || currencyMismatchCount > 0
                            ? "PartialCoverage"
                            : "Available";

        return new TransportationFreightSummaryDto
        {
            FacilityId = facilityId,
            ClientId = clientId,
            FacilityTimezone = facilityTz,
            CountryCode = countryCode,
            ReportingCurrencyCode = facilityReportingCurrency,
            RequestedReportingCurrency = targetReportingCurrency,
            ValuationStatus = valStatus,
            IsMonetaryDataAvailable = partitions.Count > 0,
            IsMixedCurrency = isMixed,
            StartDateUtc = start,
            EndDateUtc = end,
            AsOfUtc = effectiveAsOf,
            CalculatedAtUtc = nowUtc,
            TotalShipmentsEvaluated = totalEval,
            ShipmentsWithExpectedCost = shipmentsWithExpected,
            ShipmentsWithEstimatedReevaluation = shipmentsWithEstimatedReevaluation,
            ShipmentsWithActualCost = shipmentsWithActual,
            ShipmentsWithReconciledCost = shipmentsWithReconciled,
            ShipmentsWithMissingCost = shipmentsWithMissingCost,
            ShipmentsWithExplicitZeroCost = shipmentsWithExplicitZero,
            UnreconciledShipmentCount = unreconciledCount,
            DiscrepancyCount = discrepancyCount,
            CurrencyMismatchCount = currencyMismatchCount,
            CostCoveragePercent = coveragePct,
            DisplayComparisonTolerance = displayComparisonTolerance,
            ComparisonToleranceNote = "Analytical display indicator only (0.01); does not override authoritative billing or invoice reconciliation tolerances.",
            CurrencyPartitions = partitions,
            CarrierBreakdowns = carrierBreakdowns,
            ReconciliationRecords = reconRows.OrderByDescending(r => r.AssessedAtUtc).ThenBy(r => r.ShipmentId).ToList()
        };
    }

    public async Task<TransportationRecalculationResultDto> RecalculateTransportationAnalyticsAsync(
        Guid facilityId,
        DateTime startDateUtc,
        DateTime endDateUtc,
        CancellationToken cancellationToken = default)
    {
        if (facilityId == Guid.Empty)
            throw new ValidationException("FacilityId", "A valid FacilityId is required for scoped transportation recalculation.");

        var start = DateTime.SpecifyKind(startDateUtc.Date, DateTimeKind.Utc);
        var end = DateTime.SpecifyKind(endDateUtc.Date, DateTimeKind.Utc);
        if (end < start)
            throw new ValidationException("EndDateUtc", "EndDateUtc cannot be earlier than StartDateUtc.");
        if (end > DateTime.UtcNow.Date)
            throw new ValidationException("EndDateUtc", "Cannot recalculate transportation analytics for future UTC dates.");
        if ((end - start).TotalDays > 366)
            throw new ValidationException("DateRange", "Recalculation window cannot exceed 366 days.");

        var endExclusive = end.AddDays(1);
        var nowUtc = DateTime.UtcNow;

        // P754-F06-R01: Date-boundary-correct, strictly facility-scoped analytical recalculation!
        // 1. Dispatches are rebuilt strictly from DispatchedAtUtc in [start, endExclusive).
        // 2. Deliveries & LaneTransitSummaries are rebuilt strictly from DeliveredAtUtc in [start, endExclusive),
        //    INCLUDING shipments dispatched before 'start' and delivered inside the window!
        // 3. Exceptions are attributed strictly by authoritative ShipmentDeliveryException.OccurredAtUtc in [start, endExclusive),
        //    never duplicating exceptions or fabricating occurrence dates on DispatchedAtUtc.
        // 4. Serialized with live TransportationProjectionService updates via shared facility pg_advisory_xact_lock.
        async Task<TransportationRecalculationResultDto> ExecuteCoreAsync()
        {
            // 1A. Load dispatch-date compliance population strictly for this facility & window
            var dispatchedCompliance = await _dbContext.CarrierSlaComplianceRecords
                .AsNoTracking()
                .Where(r => r.FacilityId == facilityId &&
                            r.DispatchedAtUtc >= start &&
                            r.DispatchedAtUtc < endExclusive)
                .ToListAsync(cancellationToken);

            // 1B. Load delivery-date compliance population strictly for this facility & window
            //     (independent of when DispatchedAtUtc occurred!)
            var deliveredCompliance = await _dbContext.CarrierSlaComplianceRecords
                .AsNoTracking()
                .Where(r => r.FacilityId == facilityId &&
                            r.DeliveredAtUtc.HasValue &&
                            r.DeliveredAtUtc.Value >= start &&
                            r.DeliveredAtUtc.Value < endExclusive)
                .ToListAsync(cancellationToken);

            // 2. Load facility-scoped authoritative delivery exceptions occurring in [start, endExclusive)
            var exceptionsInWindow = await _dbContext.ShipmentDeliveryExceptions
                .AsNoTracking()
                .Where(e => e.FacilityId == facilityId &&
                            e.OccurredAtUtc >= start &&
                            e.OccurredAtUtc < endExclusive)
                .ToListAsync(cancellationToken);

            // Build lookup of carrier service levels for exception attribution
            var serviceLevelByShipId = dispatchedCompliance
                .Concat(deliveredCompliance)
                .GroupBy(c => c.ShipmentId)
                .ToDictionary(g => g.Key, g => g.First().CarrierServiceLevel);

            var missingServiceShipIds = exceptionsInWindow
                .Where(e => e.ShipmentId.HasValue && !serviceLevelByShipId.ContainsKey(e.ShipmentId.Value))
                .Select(e => e.ShipmentId!.Value)
                .Distinct()
                .ToList();
            if (missingServiceShipIds.Count > 0)
            {
                var extraSvcs = await _dbContext.CarrierSlaComplianceRecords
                    .AsNoTracking()
                    .Where(r => r.FacilityId == facilityId && missingServiceShipIds.Contains(r.ShipmentId))
                    .Select(r => new { r.ShipmentId, r.CarrierServiceLevel })
                    .ToListAsync(cancellationToken);
                foreach (var s in extraSvcs)
                {
                    serviceLevelByShipId[s.ShipmentId] = s.CarrierServiceLevel;
                }
            }

            // Detect any historical compliance records with QualifyingExceptionsCount > 0 lacking detailed
            // ShipmentDeliveryException rows so we report unavailable exception-date provenance truthfully
            // without fabricating occurrence dates on DispatchedAtUtc or duplicating detailed records!
            var flaggedExceptionShipIds = dispatchedCompliance
                .Concat(deliveredCompliance)
                .Where(c => c.QualifyingExceptionsCount > 0)
                .Select(c => c.ShipmentId)
                .Distinct()
                .ToList();
            int unattributedHistoricalExceptions = 0;
            if (flaggedExceptionShipIds.Count > 0)
            {
                var shipIdsWithDetailedExceptions = (await _dbContext.ShipmentDeliveryExceptions
                    .AsNoTracking()
                    .Where(e => e.FacilityId == facilityId && e.ShipmentId.HasValue && flaggedExceptionShipIds.Contains(e.ShipmentId.Value))
                    .Select(e => e.ShipmentId!.Value)
                    .Distinct()
                    .ToListAsync(cancellationToken))
                    .ToHashSet();

                unattributedHistoricalExceptions = dispatchedCompliance
                    .Concat(deliveredCompliance)
                    .GroupBy(c => c.ShipmentId)
                    .Select(g => g.First())
                    .Where(c => c.QualifyingExceptionsCount > 0 && !shipIdsWithDetailedExceptions.Contains(c.ShipmentId))
                    .Sum(c => c.QualifyingExceptionsCount);
            }

            // 3. Remove and deterministically rebuild DailyCarrierPerformanceRecords strictly for this facility & window
            var existingDaily = await _dbContext.DailyCarrierPerformanceRecords
                .Where(d => d.FacilityId == facilityId &&
                            d.TimeGrain == TimeGrain.Daily &&
                            d.DateUtc >= start &&
                            d.DateUtc < endExclusive)
                .ToListAsync(cancellationToken);

            if (existingDaily.Count > 0)
            {
                _dbContext.DailyCarrierPerformanceRecords.RemoveRange(existingDaily);
            }

            var dailyMap = new Dictionary<(string Carrier, CarrierServiceLevel Svc, Guid? Client, DateTime Date), DailyCarrierPerformanceRecord>();

            DailyCarrierPerformanceRecord GetOrAddDaily(string cCode, CarrierServiceLevel svc, Guid? cId, DateTime dt)
            {
                var key = (cCode.Trim().ToUpperInvariant(), svc, cId, DateTime.SpecifyKind(dt.Date, DateTimeKind.Utc));
                if (!dailyMap.TryGetValue(key, out var rec))
                {
                    rec = DailyCarrierPerformanceRecord.Create(key.Item1, key.Item2, facilityId, key.Item4, TimeGrain.Daily, key.Item3);
                    dailyMap[key] = rec;
                }
                return rec;
            }

            // 3A. Attribute dispatches strictly to DispatchedAtUtc.Date
            foreach (var comp in dispatchedCompliance)
            {
                var dispatchDaily = GetOrAddDaily(comp.CarrierCode, comp.CarrierServiceLevel, comp.ClientId, comp.DispatchedAtUtc);
                dispatchDaily.RecordDispatch(1);
            }

            // 3B. Attribute deliveries strictly to DeliveredAtUtc.Date (independent of DispatchedAtUtc!)
            foreach (var comp in deliveredCompliance)
            {
                var deliverDaily = GetOrAddDaily(comp.CarrierCode, comp.CarrierServiceLevel, comp.ClientId, comp.DeliveredAtUtc!.Value);
                bool hasAttempt = comp.AttemptCount > 0 || comp.FirstAttemptAtUtc.HasValue || comp.IsFirstAttemptSuccess;
                bool? firstAttempt = hasAttempt ? comp.IsFirstAttemptSuccess : null;
                decimal? validTransit = comp.ActualTransitDays.HasValue && comp.ActualTransitDays.Value >= 0m
                    ? comp.ActualTransitDays.Value
                    : null;
                deliverDaily.RecordDelivery(comp.IsOnTime, firstAttempt, validTransit);
            }

            // 3C. Attribute exceptions strictly to authoritative ShipmentDeliveryException.OccurredAtUtc.Date (deduplicated)
            int exceptionsAttributed = 0;
            foreach (var ex in exceptionsInWindow.Where(e => !string.IsNullOrWhiteSpace(e.CarrierCode)))
            {
                var svc = ex.ShipmentId.HasValue && serviceLevelByShipId.TryGetValue(ex.ShipmentId.Value, out var resolvedSvc)
                    ? resolvedSvc
                    : CarrierServiceLevel.StandardGround;
                var exDaily = GetOrAddDaily(ex.CarrierCode!, svc, ex.ClientId, ex.OccurredAtUtc);
                exDaily.RecordException(1);
                exceptionsAttributed++;
            }

            if (dailyMap.Count > 0)
            {
                await _dbContext.DailyCarrierPerformanceRecords.AddRangeAsync(dailyMap.Values, cancellationToken);
            }

            // 4. Remove and deterministically rebuild LaneTransitSummaries strictly from delivery-date population!
            var existingLanes = await _dbContext.LaneTransitSummaries
                .Where(l => l.OriginFacilityId == facilityId &&
                            l.TimeGrain == TimeGrain.Daily &&
                            l.DateUtc >= start &&
                            l.DateUtc < endExclusive)
                .ToListAsync(cancellationToken);

            if (existingLanes.Count > 0)
            {
                _dbContext.LaneTransitSummaries.RemoveRange(existingLanes);
            }

            var laneMap = new Dictionary<(string Country, string State, string Carrier, CarrierServiceLevel Svc, DateTime Date), LaneTransitSummary>();
            foreach (var comp in deliveredCompliance)
            {
                var country = string.IsNullOrWhiteSpace(comp.DestinationCountry) ? "UNKNOWN" : comp.DestinationCountry.Trim().ToUpperInvariant();
                var state = comp.DestinationStateOrRegion?.Trim().ToUpperInvariant() ?? string.Empty;
                var cCode = comp.CarrierCode.Trim().ToUpperInvariant();
                var dt = DateTime.SpecifyKind(comp.DeliveredAtUtc!.Value.Date, DateTimeKind.Utc);
                var lKey = (country, state, cCode, comp.CarrierServiceLevel, dt);
                if (!laneMap.TryGetValue(lKey, out var lane))
                {
                    lane = LaneTransitSummary.Create(facilityId, country, state, cCode, comp.CarrierServiceLevel, dt, TimeGrain.Daily);
                    laneMap[lKey] = lane;
                }
                decimal? validTransit = comp.ActualTransitDays.HasValue && comp.ActualTransitDays.Value >= 0m
                    ? comp.ActualTransitDays.Value
                    : null;
                lane.RecordDelivery(validTransit, comp.IsOnTime);
            }

            if (laneMap.Count > 0)
            {
                await _dbContext.LaneTransitSummaries.AddRangeAsync(laneMap.Values, cancellationToken);
            }

            await _dbContext.SaveChangesAsync(cancellationToken);

            var costCount = await _dbContext.CarrierCostRecords
                .AsNoTracking()
                .CountAsync(c => c.FacilityId == facilityId && c.CostAssessedAtUtc >= start && c.CostAssessedAtUtc < endExclusive, cancellationToken);

            var distinctProcessed = dispatchedCompliance.Select(c => c.ShipmentId)
                .Concat(deliveredCompliance.Select(c => c.ShipmentId))
                .Distinct()
                .Count();

            return new TransportationRecalculationResultDto
            {
                FacilityId = facilityId,
                StartDateUtc = start,
                EndDateUtc = end,
                CalculatedAtUtc = nowUtc,
                ComplianceRecordsProcessed = distinctProcessed,
                DispatchedRecordsProcessed = dispatchedCompliance.Count,
                DeliveredRecordsProcessed = deliveredCompliance.Count,
                ExceptionsAttributed = exceptionsAttributed,
                UnattributedHistoricalExceptionsCount = unattributedHistoricalExceptions,
                DailyPerformanceRecordsRebuilt = dailyMap.Count,
                LaneSummariesRebuilt = laneMap.Count,
                CostRecordsEvaluated = costCount,
                Status = "Completed"
            };
        }

        if (_dbContext is DbContext efDb && efDb.Database.IsNpgsql())
        {
            var strategy = efDb.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(async () =>
            {
                await using var tx = await efDb.Database.BeginTransactionAsync(cancellationToken);
                var lockKey = $"transport_recalc:{facilityId:N}";
                await efDb.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0::bigint))",
                    cancellationToken);
                var result = await ExecuteCoreAsync();
                await tx.CommitAsync(cancellationToken);
                return result;
            });
        }

        return await ExecuteCoreAsync();
    }

    private static bool IsValidActiveCurrency(string? currencyCode, HashSet<string> activeCurrencies)
    {
        if (string.IsNullOrWhiteSpace(currencyCode)) return false;
        var trimmed = currencyCode.Trim().ToUpperInvariant();
        if (trimmed.Length != 3 || !trimmed.All(char.IsLetter)) return false;
        // Fail closed when CurrencyMaster is empty or does not contain an active record for this currency!
        return activeCurrencies.Contains(trimmed);
    }

    /// <summary>
    /// P754-F04-R01: Historical shipment-scoped CarrierRateAgreement resolution and rating.
    /// - Resolves historical agreement versions by effective timestamp window WITHOUT excluding valid superseded/inactive versions.
    /// - Never applies a superseding agreement retroactively (EffectiveFromUtc > effectiveTimestampUtc).
    /// - Enforces client isolation, facility scope, service level, geographic selectors, and active currency validation.
    /// - Uses CarrierRateAgreement.CalculateRating(...) exclusively.
    /// - Distinguishes AuthoritativeHistoricalContract (FlatFee or shipment-originated dispatch weight/pieces) from
    ///   EstimatedReevaluation (when original shipment weight is unavailable and only subsequent invoice BilledWeightKg exists).
    /// </summary>
    private static (decimal? Amount, string? Currency, string Basis, string Provenance, string? AgreementCode, int? AgreementVersion) ResolveContractedExpectedFreight(
        IReadOnlyList<CarrierRateAgreement> agreements,
        HashSet<string> activeCurrencies,
        string carrierCode,
        CarrierServiceLevel serviceLevel,
        Guid shipmentClientId,
        Guid shipmentFacilityId,
        DateTime effectiveTimestampUtc,
        Shipment? shipment,
        CarrierCostRecord? actualRec,
        string? destinationCountry,
        string? destinationState,
        string? destinationPostalPrefix)
    {
        var candidates = agreements
            .Where(a =>
                !a.IsDeleted &&
                string.Equals(a.CarrierCode, carrierCode, StringComparison.OrdinalIgnoreCase) &&
                (!a.CarrierServiceLevel.HasValue || a.CarrierServiceLevel.Value == serviceLevel) &&
                (a.ClientId == null || a.ClientId == shipmentClientId) &&
                (a.FacilityId == null || a.FacilityId == shipmentFacilityId) &&
                a.EffectiveFromUtc <= effectiveTimestampUtc &&
                (!a.EffectiveToUtc.HasValue || a.EffectiveToUtc.Value >= effectiveTimestampUtc) &&
                (string.IsNullOrWhiteSpace(a.DestinationCountryCode) ||
                 (!string.IsNullOrWhiteSpace(destinationCountry) &&
                  string.Equals(a.DestinationCountryCode.Trim(), destinationCountry.Trim(), StringComparison.OrdinalIgnoreCase))) &&
                (string.IsNullOrWhiteSpace(a.DestinationStateOrProvince) ||
                 (!string.IsNullOrWhiteSpace(destinationState) &&
                  string.Equals(a.DestinationStateOrProvince.Trim(), destinationState.Trim(), StringComparison.OrdinalIgnoreCase))) &&
                (string.IsNullOrWhiteSpace(a.DestinationPostalCodePrefix) ||
                 (!string.IsNullOrWhiteSpace(destinationPostalPrefix) &&
                  destinationPostalPrefix.Trim().StartsWith(a.DestinationPostalCodePrefix.Trim(), StringComparison.OrdinalIgnoreCase))))
            // Deterministic precedence: Client-specific > Facility-specific > ServiceLevel-specific > Geo-specific > Newest effective <= dispatch > Version
            .OrderByDescending(a => a.ClientId.HasValue ? 1 : 0)
            .ThenByDescending(a => a.FacilityId.HasValue ? 1 : 0)
            .ThenByDescending(a => a.CarrierServiceLevel.HasValue ? 1 : 0)
            .ThenByDescending(a => !string.IsNullOrWhiteSpace(a.DestinationPostalCodePrefix) ? 3
                : !string.IsNullOrWhiteSpace(a.DestinationStateOrProvince) ? 2
                : !string.IsNullOrWhiteSpace(a.DestinationCountryCode) ? 1 : 0)
            .ThenByDescending(a => a.EffectiveFromUtc)
            .ThenByDescending(a => a.Version)
            .ThenBy(a => a.Id)
            .ToList();

        var agr = candidates.FirstOrDefault();
        if (agr == null)
        {
            return (null, null, "Unavailable", "Unavailable", null, null);
        }

        var agrCurr = agr.Currency?.Trim().ToUpperInvariant();
        if (!IsValidActiveCurrency(agrCurr, activeCurrencies))
        {
            return (null, null, "Unavailable", "UnavailableInvalidAgreementCurrency", agr.AgreementCode, agr.Version);
        }

        try
        {
            if (agr.RateModel == RateModelType.FlatFee ||
                string.Equals(agr.UnitOfMeasure, "SHIPMENT", StringComparison.OrdinalIgnoreCase))
            {
                var rated = agr.CalculateRating(1m, valuationTime: effectiveTimestampUtc, isQuantityAlreadyInContractUom: true);
                return (rated.TotalAmount, agrCurr, "AuthoritativeHistoricalContract",
                    $"CarrierRateAgreement:{agr.AgreementCode}:v{agr.Version}:FlatFee", agr.AgreementCode, agr.Version);
            }

            // PerUnit rating: prefer authoritative original shipment/package weight;
            // ONLY fall back to subsequent invoice BilledWeightKg as an explicitly labeled EstimatedReevaluation!
            if (string.Equals(agr.UnitOfMeasure, "KG", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(agr.UnitOfMeasure, "LB", StringComparison.OrdinalIgnoreCase))
            {
                decimal? billableKg = null;
                bool isSubsequentInvoiceWeight = false;

                if (shipment != null)
                {
                    decimal grossKg = shipment.TotalWeightKg > 0m
                        ? shipment.TotalWeightKg
                        : shipment.Packages.Sum(p => p.GrossWeightKg);
                    decimal dimKg = 0m;
                    if (agr.DimensionalWeightDivisor is > 0m)
                    {
                        decimal totalVolCm3 = shipment.TotalVolumeCm3 > 0m
                            ? shipment.TotalVolumeCm3
                            : shipment.Packages.Sum(p => p.LengthCm * p.WidthCm * p.HeightCm);
                        if (totalVolCm3 > 0m)
                        {
                            dimKg = decimal.Round(totalVolCm3 / agr.DimensionalWeightDivisor.Value, 4, MidpointRounding.AwayFromZero);
                        }
                    }
                    var maxW = Math.Max(grossKg, dimKg);
                    if (maxW > 0m) billableKg = maxW;
                }

                if (!billableKg.HasValue && actualRec?.BilledWeightKg is > 0m)
                {
                    // Original shipment weight unavailable; using subsequent carrier invoice weight -> EstimatedReevaluation!
                    billableKg = actualRec.BilledWeightKg.Value;
                    isSubsequentInvoiceWeight = true;
                }

                if (!billableKg.HasValue || billableKg.Value <= 0m)
                {
                    return (null, null, "Unavailable", "UnavailableIncompleteRatingInputs", agr.AgreementCode, agr.Version);
                }

                decimal qtyInContractUom = string.Equals(agr.UnitOfMeasure, "LB", StringComparison.OrdinalIgnoreCase)
                    ? decimal.Round(billableKg.Value * 2.20462262m, 4, MidpointRounding.AwayFromZero)
                    : billableKg.Value;

                if (agr.WeightRoundingIncrement is > 0m)
                {
                    qtyInContractUom = Math.Ceiling(qtyInContractUom / agr.WeightRoundingIncrement.Value) * agr.WeightRoundingIncrement.Value;
                }

                var rated = agr.CalculateRating(qtyInContractUom, valuationTime: effectiveTimestampUtc, isQuantityAlreadyInContractUom: true);
                if (isSubsequentInvoiceWeight)
                {
                    return (rated.TotalAmount, agrCurr, "EstimatedReevaluation",
                        $"EstimatedReevaluation:CarrierRateAgreement:{agr.AgreementCode}:v{agr.Version}:SubsequentInvoiceWeight", agr.AgreementCode, agr.Version);
                }

                return (rated.TotalAmount, agrCurr, "AuthoritativeHistoricalContract",
                    $"CarrierRateAgreement:{agr.AgreementCode}:v{agr.Version}:RatedPer{agr.UnitOfMeasure}", agr.AgreementCode, agr.Version);
            }

            if (string.Equals(agr.UnitOfMeasure, "UNIT", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(agr.UnitOfMeasure, "PIECE", StringComparison.OrdinalIgnoreCase))
            {
                int pieces = shipment?.TotalPackagesCount > 0
                    ? shipment.TotalPackagesCount
                    : (shipment?.Packages.Count ?? 0);
                if (pieces <= 0)
                {
                    return (null, null, "Unavailable", "UnavailableIncompleteRatingInputs", agr.AgreementCode, agr.Version);
                }

                var rated = agr.CalculateRating(pieces, valuationTime: effectiveTimestampUtc, isQuantityAlreadyInContractUom: true);
                return (rated.TotalAmount, agrCurr, "AuthoritativeHistoricalContract",
                    $"CarrierRateAgreement:{agr.AgreementCode}:v{agr.Version}:RatedPer{agr.UnitOfMeasure}", agr.AgreementCode, agr.Version);
            }

            return (null, null, "Unavailable", "UnavailableUnsupportedRateModel", agr.AgreementCode, agr.Version);
        }
        catch (ValidationException)
        {
            return (null, null, "Unavailable", "UnavailableIndeterminateHistoricalRate", agr.AgreementCode, agr.Version);
        }
    }

    private static decimal ComputeLinearPercentile(IReadOnlyList<decimal> sortedValues, decimal percentile)
    {
        if (sortedValues.Count == 0) return 0m;
        if (sortedValues.Count == 1) return sortedValues[0];
        var index = (percentile / 100m) * (sortedValues.Count - 1);
        var lower = (int)Math.Floor(index);
        var upper = (int)Math.Ceiling(index);
        if (lower == upper) return sortedValues[lower];
        var weight = index - lower;
        return sortedValues[lower] + (sortedValues[upper] - sortedValues[lower]) * weight;
    }
}
