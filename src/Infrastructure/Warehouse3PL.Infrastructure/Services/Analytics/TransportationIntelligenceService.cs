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

        // Validate requested reporting currency fail-closed against active CurrencyMaster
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
            !activeCurrencies.Contains(targetReportingCurrency!))
        {
            throw new ValidationException("ReportingCurrency", $"Requested reporting currency '{requestedReportingCurrency}' is not an active ISO-4217 currency in CurrencyMaster.");
        }

        if (targetReportingCurrency != null && activeCurrencies.Count > 0 && !activeCurrencies.Contains(targetReportingCurrency))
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

        var dispatchedShipments = await compQuery
            .Select(r => new { r.ShipmentId, r.TrackingNumber, r.CarrierCode, r.CarrierServiceLevel })
            .ToListAsync(cancellationToken);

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

        // Load matching active CarrierRateAgreements to resolve contracted/expected freight where applicable
        var agreementQuery = _dbContext.CarrierRateAgreements
            .AsNoTracking()
            .Where(a => a.IsActive && a.EffectiveFromUtc <= effectiveAsOf && (a.EffectiveToUtc == null || a.EffectiveToUtc >= start));
        if (facilityId.HasValue)
            agreementQuery = agreementQuery.Where(a => a.FacilityId == null || a.FacilityId == facilityId.Value);
        if (clientId.HasValue)
            agreementQuery = agreementQuery.Where(a => a.ClientId == null || a.ClientId == clientId.Value);

        var agreements = await agreementQuery.ToListAsync(cancellationToken);

        // Group cost records by ShipmentId to distinguish Expected/Estimated vs Actual/Invoiced vs Reconciled
        var costsByShipment = costRecords.GroupBy(c => c.ShipmentId).ToDictionary(g => g.Key, g => g.ToList());
        var allShipmentIds = dispatchedShipments.Select(s => s.ShipmentId)
            .Concat(costsByShipment.Keys)
            .Distinct()
            .ToList();

        int shipmentsWithExpected = 0;
        int shipmentsWithActual = 0;
        int shipmentsWithReconciled = 0;
        int shipmentsWithMissingCost = 0;
        int shipmentsWithExplicitZero = 0;
        int unreconciledCount = 0;
        int discrepancyCount = 0;
        int currencyMismatchCount = 0;

        var reconRows = new List<TransportationReconciliationRowDto>();

        // Partition accumulators by validated active source currency (NEVER combine raw NPR/USD/EUR!)
        var partShipments = new Dictionary<string, HashSet<Guid>>(StringComparer.OrdinalIgnoreCase);
        var partRecordCount = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var partExpected = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var partEstimated = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var partActual = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var partReconciled = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var partAccessorial = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var partWeightKg = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var partUnreconciled = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var partDiscrepancies = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var partVarianceSum = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var partVarianceComparable = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        var carrierAcc = new Dictionary<(string Carrier, string Svc, string Curr), (HashSet<Guid> Ships, decimal Exp, decimal Act, decimal Acc, decimal Var, bool HasVar, int Disc)>();

        foreach (var shipId in allShipmentIds)
        {
            if (!costsByShipment.TryGetValue(shipId, out var shipCosts) || shipCosts.Count == 0)
            {
                shipmentsWithMissingCost++;
                continue;
            }

            // Pick latest record per shipment for reconciliation summary; evaluate all valid active-currency records
            var estimatedRec = shipCosts.FirstOrDefault(c => c.Status == CarrierCostStatus.Estimated);
            var actualRec = shipCosts.FirstOrDefault(c =>
                c.Status == CarrierCostStatus.ActualConfirmed ||
                c.Status == CarrierCostStatus.Invoiced ||
                c.Status == CarrierCostStatus.Reconciled ||
                c.Status == CarrierCostStatus.Disputed);
            var primaryRec = actualRec ?? estimatedRec ?? shipCosts[0];

            var rawCurr = primaryRec.Currency?.Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(rawCurr) || (activeCurrencies.Count > 0 && !activeCurrencies.Contains(rawCurr)))
            {
                // Fail closed on absent/inactive currency
                shipmentsWithMissingCost++;
                continue;
            }

            if (primaryRec.TotalCarrierCost == 0m && primaryRec.BaseTransportationCost == 0m)
            {
                shipmentsWithExplicitZero++;
            }

            // Resolve expected charge: prefer Estimated cost record, else contracted agreement base rate
            decimal? expectedAmount = null;
            string? expectedCurrency = null;
            string expectedProvenance = "Unavailable";
            if (estimatedRec != null)
            {
                expectedAmount = estimatedRec.TotalCarrierCost;
                expectedCurrency = estimatedRec.Currency.Trim().ToUpperInvariant();
                expectedProvenance = "CarrierQuoteEstimate";
            }
            else
            {
                var matchingAgr = agreements.FirstOrDefault(a =>
                    string.Equals(a.CarrierCode, primaryRec.CarrierCode, StringComparison.OrdinalIgnoreCase) &&
                    a.CarrierServiceLevel == primaryRec.CarrierServiceLevel);
                if (matchingAgr != null && !string.IsNullOrWhiteSpace(matchingAgr.Currency))
                {
                    expectedAmount = matchingAgr.BaseRate;
                    expectedCurrency = matchingAgr.Currency.Trim().ToUpperInvariant();
                    expectedProvenance = $"CarrierRateAgreement:{matchingAgr.Id:N}";
                }
            }

            decimal? actualAmount = actualRec?.TotalCarrierCost;
            string? actualCurrency = actualRec?.Currency?.Trim().ToUpperInvariant();
            string actualProvenance = actualRec != null
                ? (actualRec.Status == CarrierCostStatus.Reconciled ? "ReconciledCarrierInvoice"
                    : actualRec.Status == CarrierCostStatus.Invoiced ? "CarrierInvoice"
                    : actualRec.Status == CarrierCostStatus.Disputed ? "DisputedCarrierInvoice"
                    : "ConfirmedCarrierCost")
                : "Unavailable";

            if (expectedAmount.HasValue) shipmentsWithExpected++;
            if (actualAmount.HasValue) shipmentsWithActual++;
            if (actualRec?.Status == CarrierCostStatus.Reconciled) shipmentsWithReconciled++;

            bool currencyMismatch = expectedCurrency != null && actualCurrency != null &&
                                    !string.Equals(expectedCurrency, actualCurrency, StringComparison.OrdinalIgnoreCase);
            decimal? variance = null;
            string? varianceCurrency = null;
            if (expectedAmount.HasValue && actualAmount.HasValue && !currencyMismatch)
            {
                variance = Math.Round(actualAmount.Value - expectedAmount.Value, 2);
                varianceCurrency = actualCurrency;
            }
            else if (currencyMismatch)
            {
                currencyMismatchCount++;
            }

            bool isDiscrepancy = actualRec?.Status == CarrierCostStatus.Disputed ||
                                 currencyMismatch ||
                                 (variance.HasValue && Math.Abs(variance.Value) > 0.01m);
            bool isUnreconciled = actualRec == null || actualRec.Status != CarrierCostStatus.Reconciled;
            if (isUnreconciled) unreconciledCount++;
            if (isDiscrepancy) discrepancyCount++;

            string reconStatus = currencyMismatch
                ? "CurrencyMismatchUnavailable"
                : actualRec == null
                    ? "EstimatedOnlyUnreconciled"
                    : actualRec.Status == CarrierCostStatus.Disputed
                        ? "Disputed"
                        : actualRec.Status == CarrierCostStatus.Reconciled
                            ? (isDiscrepancy ? "ReconciledWithVariance" : "Reconciled")
                            : (isDiscrepancy ? "DiscrepancyDetected" : "Unreconciled");

            string? exReason = currencyMismatch
                ? $"Expected currency ({expectedCurrency}) does not match actual currency ({actualCurrency}); variance marked unavailable."
                : actualRec?.Status == CarrierCostStatus.Disputed
                    ? (actualRec.Notes ?? "Carrier invoice disputed.")
                    : (variance.HasValue && Math.Abs(variance.Value) > 0.01m
                        ? $"Actual charge differs from expected by {varianceCurrency} {variance.Value:+0.00;-0.00}."
                        : null);

            reconRows.Add(new TransportationReconciliationRowDto
            {
                ShipmentId = shipId,
                CarrierCostRecordId = primaryRec.Id,
                TrackingNumber = primaryRec.TrackingNumber ?? string.Empty,
                CarrierCode = primaryRec.CarrierCode.Trim().ToUpperInvariant(),
                ServiceLevel = primaryRec.CarrierServiceLevel.ToString(),
                CostStatus = primaryRec.Status.ToString(),
                CarrierInvoiceNumber = primaryRec.CarrierInvoiceNumber,
                ExpectedCharge = expectedAmount,
                ExpectedCurrency = expectedCurrency,
                ExpectedChargeProvenance = expectedProvenance,
                ActualCharge = actualAmount,
                ActualCurrency = actualCurrency,
                ActualChargeProvenance = actualProvenance,
                AccessorialCharge = primaryRec.AccessorialCost,
                VarianceAmount = variance,
                VarianceCurrency = varianceCurrency,
                HasCurrencyMismatch = currencyMismatch,
                ReconciliationStatus = reconStatus,
                ExceptionReason = exReason,
                AssessedAtUtc = primaryRec.CostAssessedAtUtc,
                ReconciledAtUtc = primaryRec.ReconciledAtUtc
            });

            // Accumulate into native currency partition
            if (!partShipments.TryGetValue(rawCurr, out var set))
            {
                set = [];
                partShipments[rawCurr] = set;
            }
            set.Add(shipId);
            partRecordCount[rawCurr] = partRecordCount.GetValueOrDefault(rawCurr) + shipCosts.Count;
            if (expectedAmount.HasValue && string.Equals(expectedCurrency, rawCurr, StringComparison.OrdinalIgnoreCase))
                partExpected[rawCurr] = partExpected.GetValueOrDefault(rawCurr) + expectedAmount.Value;
            if (estimatedRec != null && string.Equals(estimatedRec.Currency.Trim(), rawCurr, StringComparison.OrdinalIgnoreCase))
                partEstimated[rawCurr] = partEstimated.GetValueOrDefault(rawCurr) + estimatedRec.TotalCarrierCost;
            if (actualAmount.HasValue && string.Equals(actualCurrency, rawCurr, StringComparison.OrdinalIgnoreCase))
                partActual[rawCurr] = partActual.GetValueOrDefault(rawCurr) + actualAmount.Value;
            if (actualRec?.Status == CarrierCostStatus.Reconciled && string.Equals(actualCurrency, rawCurr, StringComparison.OrdinalIgnoreCase))
                partReconciled[rawCurr] = partReconciled.GetValueOrDefault(rawCurr) + actualRec.TotalCarrierCost;
            partAccessorial[rawCurr] = partAccessorial.GetValueOrDefault(rawCurr) + primaryRec.AccessorialCost;
            if (primaryRec.BilledWeightKg.HasValue && primaryRec.BilledWeightKg.Value > 0m)
                partWeightKg[rawCurr] = partWeightKg.GetValueOrDefault(rawCurr) + primaryRec.BilledWeightKg.Value;
            if (isUnreconciled)
                partUnreconciled[rawCurr] = partUnreconciled.GetValueOrDefault(rawCurr) + 1;
            if (isDiscrepancy)
                partDiscrepancies[rawCurr] = partDiscrepancies.GetValueOrDefault(rawCurr) + 1;
            if (variance.HasValue && string.Equals(varianceCurrency, rawCurr, StringComparison.OrdinalIgnoreCase))
            {
                partVarianceSum[rawCurr] = partVarianceSum.GetValueOrDefault(rawCurr) + variance.Value;
                partVarianceComparable[rawCurr] = true;
            }

            // Carrier + ServiceLevel + Currency breakdown
            var cKey = (primaryRec.CarrierCode.Trim().ToUpperInvariant(), primaryRec.CarrierServiceLevel.ToString(), rawCurr);
            if (!carrierAcc.TryGetValue(cKey, out var cVal))
                cVal = ([], 0m, 0m, 0m, 0m, false, 0);
            cVal.Ships.Add(shipId);
            if (expectedAmount.HasValue && string.Equals(expectedCurrency, rawCurr, StringComparison.OrdinalIgnoreCase))
                cVal.Exp += expectedAmount.Value;
            if (actualAmount.HasValue && string.Equals(actualCurrency, rawCurr, StringComparison.OrdinalIgnoreCase))
                cVal.Act += actualAmount.Value;
            cVal.Acc += primaryRec.AccessorialCost;
            if (variance.HasValue && string.Equals(varianceCurrency, rawCurr, StringComparison.OrdinalIgnoreCase))
            {
                cVal.Var += variance.Value;
                cVal.HasVar = true;
            }
            if (isDiscrepancy) cVal.Disc++;
            carrierAcc[cKey] = cVal;
        }

        // Build native currency partitions with optional VerifiedApproved FX conversion
        var partitions = new List<TransportationFreightCurrencyPartitionDto>();
        bool anyFxUnavailable = false;
        foreach (var curr in partShipments.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
        {
            var sCount = partShipments[curr].Count;
            var exp = Math.Round(partExpected.GetValueOrDefault(curr), 2);
            var est = Math.Round(partEstimated.GetValueOrDefault(curr), 2);
            var act = Math.Round(partActual.GetValueOrDefault(curr), 2);
            var rec = Math.Round(partReconciled.GetValueOrDefault(curr), 2);
            var acc = Math.Round(partAccessorial.GetValueOrDefault(curr), 2);
            var wt = partWeightKg.GetValueOrDefault(curr);
            decimal? pVar = partVarianceComparable.GetValueOrDefault(curr) ? Math.Round(partVarianceSum.GetValueOrDefault(curr), 2) : null;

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
                        convAct = Math.Round(act * rate.Value, 2);
                        convExp = Math.Round(exp * rate.Value, 2);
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
                CostedRecordCount = partRecordCount.GetValueOrDefault(curr),
                ExpectedFreightCost = exp,
                EstimatedFreightCost = est,
                ActualRecordedFreightCost = act,
                ReconciledFreightCost = rec,
                AccessorialCost = acc,
                FreightVariance = pVar,
                CostPerShipment = sCount > 0 && act > 0m ? Math.Round(act / sCount, 2) : null,
                CostPerKg = wt > 0m && act > 0m ? Math.Round(act / wt, 4) : null,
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
                ExpectedFreightCost = Math.Round(kv.Value.Exp, 2),
                ActualRecordedFreightCost = Math.Round(kv.Value.Act, 2),
                AccessorialCost = Math.Round(kv.Value.Acc, 2),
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
            ShipmentsWithActualCost = shipmentsWithActual,
            ShipmentsWithReconciledCost = shipmentsWithReconciled,
            ShipmentsWithMissingCost = shipmentsWithMissingCost,
            ShipmentsWithExplicitZeroCost = shipmentsWithExplicitZero,
            UnreconciledShipmentCount = unreconciledCount,
            DiscrepancyCount = discrepancyCount,
            CurrencyMismatchCount = currencyMismatchCount,
            CostCoveragePercent = coveragePct,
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

        async Task<TransportationRecalculationResultDto> ExecuteCoreAsync()
        {
            await _projectionService.ReplayTransportationProjectionsFromDurableStoresAsync(
                sourceStreamId: null, fromDateUtc: start, toDateUtc: endExclusive, cancellationToken: cancellationToken);

            var compCount = await _dbContext.CarrierSlaComplianceRecords
                .AsNoTracking()
                .CountAsync(r => r.FacilityId == facilityId && r.DispatchedAtUtc >= start && r.DispatchedAtUtc < endExclusive, cancellationToken);
            var costCount = await _dbContext.CarrierCostRecords
                .AsNoTracking()
                .CountAsync(c => c.FacilityId == facilityId && c.CostAssessedAtUtc >= start && c.CostAssessedAtUtc < endExclusive, cancellationToken);

            return new TransportationRecalculationResultDto
            {
                FacilityId = facilityId,
                StartDateUtc = start,
                EndDateUtc = end,
                CalculatedAtUtc = nowUtc,
                ComplianceRecordsProcessed = compCount,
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
