using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Analytics;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Infrastructure.Services.Analytics;

/// <summary>
/// Query service delivering high-performance, read-model analytics for the Operational Control Tower,
/// hourly throughput pacing, live dock turn-time heatmaps, order SLA countdowns, and multi-facility rollups.
/// Strictly enforces multi-tenant isolation and facility-level access controls.
/// DB-SPEC-3PL-2026 Phase 6.0 Analytics Foundation &amp; Phase 6.1 Executive Control Tower.
/// </summary>
public class AnalyticsQueryService : IAnalyticsQueryService
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ICurrentUserContext _currentUser;
    private readonly ILogger<AnalyticsQueryService> _logger;

    public AnalyticsQueryService(
        IApplicationDbContext dbContext,
        ICurrentUserContext currentUser,
        ILogger<AnalyticsQueryService> logger)
    {
        _dbContext = dbContext;
        _currentUser = currentUser;
        _logger = logger;
    }

    public async Task<IReadOnlyList<FacilityProductivityDto>> GetFacilityProductivityAsync(
        Guid facilityId,
        DateTime startDateUtc,
        DateTime endDateUtc,
        TimeGrain grain = TimeGrain.Daily,
        CancellationToken cancellationToken = default)
    {
        ValidateFacilityAccess(facilityId);

        var start = startDateUtc.Date;
        var end = endDateUtc.Date;

        var records = await _dbContext.DailyFacilityProductivitySummaries
            .AsNoTracking()
            .Where(s => s.FacilityId == facilityId && s.DateUtc >= start && s.DateUtc <= end && s.TimeGrain == grain)
            .OrderBy(s => s.DateUtc)
            .Select(s => new FacilityProductivityDto
            {
                FacilityId = s.FacilityId,
                DateUtc = s.DateUtc,
                TimeGrain = s.TimeGrain,
                OrdersReceivedCount = s.OrdersReceivedCount,
                OrdersAllocatedCount = s.OrdersAllocatedCount,
                LinesPickedCount = s.LinesPickedCount,
                UnitsPickedCount = s.UnitsPickedCount,
                CartonsPackedCount = s.CartonsPackedCount,
                OrdersDispatchedCount = s.OrdersDispatchedCount,
                PackagesDispatchedCount = s.PackagesDispatchedCount,
                InboundPalletsReceivedCount = s.InboundPalletsReceivedCount,
                InboundPutawayCompletedCount = s.InboundPutawayCompletedCount,
                ReturnsInspectedCount = s.ReturnsInspectedCount,
                ActiveWorkerHeadcount = s.ActiveWorkerHeadcount,
                TotalLaborHours = s.TotalLaborHours,
                TotalPickHours = s.TotalPickHours,
                TotalPutawayHours = s.TotalPutawayHours,
                UnitsPerLaborHour = s.UnitsPerLaborHour,
                PutawayPerLaborHour = s.PutawayPerLaborHour,
                AverageFulfillmentCycleTimeHours = s.AverageFulfillmentCycleTimeHours,
                SameDayDispatchAdherencePercent = s.SameDayDispatchAdherencePercent
            })
            .ToListAsync(cancellationToken);

        return records;
    }

    public async Task<IReadOnlyList<HourlyThroughputPacingDto>> GetHourlyThroughputPacingAsync(
        Guid facilityId,
        DateTime startUtc,
        DateTime endUtc,
        CancellationToken cancellationToken = default,
        Warehouse3PL.Application.Common.Security.AuthorizedAnalyticsScope? authorizedScope = null)
    {
        if (authorizedScope != null)
        {
            if (authorizedScope.UserType == UserType.Driver)
                throw new ForbiddenException("Driver accounts are forbidden from accessing hourly throughput telemetry.");
            if (authorizedScope.AuthorizedFacilities != null && !authorizedScope.AuthorizedFacilities.Contains(facilityId))
                throw new ForbiddenException("Caller is not authorized for the requested facility.");
        }
        else
        {
            ValidateFacilityAccess(facilityId);
        }

        if (endUtc < startUtc || (endUtc - startUtc).TotalDays > 31)
        {
            throw new ValidationException("dates", "Hourly throughput pacing requires an ordered UTC window of at most 31 days.");
        }

        // P757-F01-R02: Redact internal 3PL workforce telemetry (headcount, labor hours, UPH) for Client callers.
        var isClientCaller = authorizedScope != null
            ? authorizedScope.UserType == UserType.Client
            : (!_currentUser.IsStaff && !_currentUser.IsSuperAdmin);
        var hasFractionalStartOffset = startUtc.Minute != 0 || startUtc.Second != 0;

        // P757-F04-R01 & R02: Floor startUtc to the overlapping UTC hour bucket (important for fractional offsets such as Asia/Kathmandu +05:45)
        // and use half-open upper boundary (< endUtc when endUtc > startUtc), explicitly flagging any overlapping UTC bucket!
        var startBucketFloorUtc = new DateTime(startUtc.Year, startUtc.Month, startUtc.Day, startUtc.Hour, 0, 0, DateTimeKind.Utc);
        var rawRecords = await _dbContext.HourlyFacilityThroughputSnapshots
            .AsNoTracking()
            .Where(s => s.FacilityId == facilityId &&
                        s.HourTimestampUtc >= startBucketFloorUtc &&
                        (endUtc > startUtc ? s.HourTimestampUtc < endUtc : s.HourTimestampUtc <= endUtc))
            .OrderBy(s => s.HourTimestampUtc)
            .ToListAsync(cancellationToken);

        var records = rawRecords.Select(s =>
        {
            var overlapsBoundary = hasFractionalStartOffset && s.HourTimestampUtc == startBucketFloorUtc;
            return new HourlyThroughputPacingDto
            {
                FacilityId = s.FacilityId,
                HourTimestampUtc = s.HourTimestampUtc,
                OrdersReceivedCount = s.OrdersReceivedCount,
                OrdersAllocatedCount = s.OrdersAllocatedCount,
                LinesPickedCount = s.LinesPickedCount,
                UnitsPickedCount = s.UnitsPickedCount,
                CartonsPackedCount = s.CartonsPackedCount,
                OrdersDispatchedCount = s.OrdersDispatchedCount,
                PackagesDispatchedCount = s.PackagesDispatchedCount,
                InboundPalletsReceivedCount = s.InboundPalletsReceivedCount,
                InboundPutawayCompletedCount = s.InboundPutawayCompletedCount,
                ReturnsInspectedCount = s.ReturnsInspectedCount,
                ActiveWorkerHeadcount = isClientCaller ? 0 : s.ActiveWorkerHeadcount,
                TotalLaborHours = isClientCaller ? 0m : s.TotalLaborHours,
                PickDurationHours = isClientCaller ? 0m : s.PickDurationHours,
                PutawayDurationHours = isClientCaller ? 0m : s.PutawayDurationHours,
                UnitsPerLaborHour = isClientCaller ? 0m : s.UnitsPerLaborHour,
                PutawayPerLaborHour = isClientCaller ? 0m : s.PutawayPerLaborHour,
                AverageCycleTimeHours = s.AverageCycleTimeHours,
                SameDayDispatchAdherencePercent = s.SameDayDispatchAdherencePercent,
                ProjectionVersion = s.ProjectionVersion,
                OverlapsFractionalTimezoneBoundary = overlapsBoundary,
                ReportingBucketNote = overlapsBoundary
                    ? "UTC hour bucket partially overlaps fractional-offset facility local-day start boundary."
                    : null,
                IsWorkforceTelemetryRedacted = isClientCaller,
                TelemetryScopeBasis = isClientCaller ? "FacilityWideShared_WorkforceRedacted" : "FacilityOperational"
            };
        }).ToList();

        return records;
    }

    public async Task<IReadOnlyList<ClientProfitabilityDto>> GetClientProfitabilityAsync(
        Guid clientId,
        DateTime startDateUtc,
        DateTime endDateUtc,
        Guid? facilityId = null,
        TimeGrain grain = TimeGrain.Daily,
        CancellationToken cancellationToken = default)
    {
        ValidateTenantAccess(clientId);
        if (facilityId.HasValue)
        {
            ValidateFacilityAccess(facilityId.Value);
        }

        var start = DateTime.SpecifyKind(startDateUtc.Date, DateTimeKind.Utc);
        var end = DateTime.SpecifyKind(endDateUtc.Date, DateTimeKind.Utc);

        // P755-F05-R01: Prefer canonical currency-partitioned DailyClientProfitabilityPartitions for facility-daily reads
        // so all currency partitions (NPR, USD, EUR) and negative net revenue are preserved without losing secondary currencies.
        if (facilityId.HasValue && grain == TimeGrain.Daily)
        {
            var canonicalParts = await _dbContext.DailyClientProfitabilityPartitions
                .AsNoTracking()
                .Where(p => p.ClientId == clientId &&
                            p.FacilityId == facilityId.Value &&
                            p.DateUtc >= start &&
                            p.DateUtc <= end)
                .OrderBy(p => p.DateUtc)
                .ThenBy(p => p.CurrencyCode)
                .ToListAsync(cancellationToken);

            if (canonicalParts.Count > 0)
            {
                // P755-F05-R01-T01: Detect partial canonical date-range coverage explicitly when legacy-only dates
                // exist inside [start, end] without silently mixing incompatible methodologies.
                var canonicalDates = canonicalParts.Select(p => p.DateUtc.Date).ToHashSet();
                var legacyDatesInRange = await _dbContext.DailyClientProfitabilitySummaries
                    .AsNoTracking()
                    .Where(s => s.ClientId == clientId &&
                                s.FacilityId == facilityId.Value &&
                                s.DateUtc >= start &&
                                s.DateUtc <= end &&
                                s.TimeGrain == TimeGrain.Daily)
                    .Select(s => s.DateUtc)
                    .ToListAsync(cancellationToken);
                var hasPartialCanonicalCoverage = legacyDatesInRange.Any(d => !canonicalDates.Contains(d.Date));
                var coverageStatus = hasPartialCanonicalCoverage ? "CanonicalPartialCoverage" : "CanonicalComplete";

                return canonicalParts.Select(p =>
                {
                    var isContributionAvailable = p.AuthoritativeContribution.HasValue;
                    var isMarginAvailable = p.AuthoritativeContribution.HasValue && p.NetOperatingRevenue > 0m && p.PartialContributionMarginPercent.HasValue;
                    var hasFreightEvidence = p.FreightRevenue != 0m || p.DirectTransportationCost != 0m;
                    decimal? authoritativeFreightMargin = hasFreightEvidence ? p.FreightRevenue - p.DirectTransportationCost : null;
                    decimal? authoritativeFreightMarginPct = p.FreightRevenue > 0m && (p.DirectTransportationCost > 0m || p.HasAuthoritativeCostEvidence)
                        ? Math.Round((p.FreightRevenue - p.DirectTransportationCost) / p.FreightRevenue * 100m, 2)
                        : null;

                    return new ClientProfitabilityDto
                    {
                        ClientId = p.ClientId,
                        FacilityId = p.FacilityId,
                        DateUtc = p.DateUtc,
                        TimeGrain = TimeGrain.Daily,
                        Currency = p.CurrencyCode,
                        BilledStorageRevenue = p.StorageRevenue,
                        BilledHandlingRevenue = p.HandlingRevenue,
                        BilledFreightRevenue = p.FreightRevenue,
                        BilledVasRevenue = p.VasRevenue,
                        TotalBilledRevenue = p.NetOperatingRevenue,
                        CarrierFreightCost = p.DirectTransportationCost,
                        NetFreightMargin = authoritativeFreightMargin ?? 0m,
                        FreightMarginPercent = authoritativeFreightMarginPct ?? 0m,
                        DirectLaborEstimatedCost = p.AllocatedAuthoritativeLaborCost + p.AllocatedAuthoritativeIdleCost,
                        NetCommercialMargin = p.AuthoritativeContribution ?? 0m,
                        CommercialMarginPercent = isMarginAvailable
                            ? p.PartialContributionMarginPercent!.Value
                            : 0m,
                        InvoicesIssuedCount = p.IssuedInvoiceCount,
                        TotalInvoicedAmount = p.PostedInvoiceSubtotal + p.TaxCollectedExcluded,
                        TotalTaxAmount = p.TaxCollectedExcluded,
                        PaymentsCollectedAmount = p.PaymentsReceivedNotNewRevenue,
                        CreditsAppliedAmount = p.CreditNotesRevenueDeducted,
                        OutstandingArBalance = p.OutstandingReceivablesBalance,
                        DataSourceBasis = "CanonicalPartition",
                        CoverageStatus = coverageStatus,
                        HasPartialCanonicalDateCoverage = hasPartialCanonicalCoverage,
                        ValuationCompletenessStatus = p.ValuationCompletenessStatus,
                        HasAuthoritativeRevenueEvidence = p.HasRevenueEvidence,
                        HasAuthoritativeCostEvidence = p.HasAuthoritativeCostEvidence,
                        IsContributionAvailable = isContributionAvailable,
                        IsMarginAvailable = isMarginAvailable,
                        AuthoritativeContribution = p.AuthoritativeContribution,
                        AuthoritativeContributionMarginPercent = isMarginAvailable ? p.PartialContributionMarginPercent : null,
                        AuthoritativeFreightMargin = authoritativeFreightMargin,
                        AuthoritativeFreightMarginPercent = authoritativeFreightMarginPct
                    };
                }).ToList();
            }
        }

        var query = _dbContext.DailyClientProfitabilitySummaries
            .AsNoTracking()
            .Where(s => s.ClientId == clientId && s.DateUtc >= start && s.DateUtc <= end && s.TimeGrain == grain);

        if (facilityId.HasValue)
        {
            query = query.Where(s => s.FacilityId == facilityId.Value);
        }
        else
        {
            query = query.Where(s => s.FacilityId == null);
        }

        var records = await query
            .OrderBy(s => s.DateUtc)
            .Select(s => new ClientProfitabilityDto
            {
                ClientId = s.ClientId,
                FacilityId = s.FacilityId,
                DateUtc = s.DateUtc,
                TimeGrain = s.TimeGrain,
                Currency = s.Currency,
                BilledStorageRevenue = s.BilledStorageRevenue,
                BilledHandlingRevenue = s.BilledHandlingRevenue,
                BilledFreightRevenue = s.BilledFreightRevenue,
                BilledVasRevenue = s.BilledVasRevenue,
                TotalBilledRevenue = s.TotalBilledRevenue,
                CarrierFreightCost = s.CarrierFreightCost,
                NetFreightMargin = s.NetFreightMargin,
                FreightMarginPercent = s.FreightMarginPercent,
                DirectLaborEstimatedCost = s.DirectLaborEstimatedCost,
                NetCommercialMargin = s.NetCommercialMargin,
                CommercialMarginPercent = s.CommercialMarginPercent,
                InvoicesIssuedCount = s.InvoicesIssuedCount,
                TotalInvoicedAmount = s.TotalInvoicedAmount,
                TotalTaxAmount = s.TotalTaxAmount,
                PaymentsCollectedAmount = s.PaymentsCollectedAmount,
                CreditsAppliedAmount = s.CreditsAppliedAmount,
                OutstandingArBalance = s.OutstandingArBalance,
                DataSourceBasis = "LegacySummary",
                CoverageStatus = "LegacyFallback",
                HasPartialCanonicalDateCoverage = false,
                ValuationCompletenessStatus = "LegacySummaryEstimate",
                HasAuthoritativeRevenueEvidence = s.TotalBilledRevenue != 0m || s.InvoicesIssuedCount > 0,
                HasAuthoritativeCostEvidence = s.CarrierFreightCost != 0m || s.DirectLaborEstimatedCost != 0m,
                IsContributionAvailable = true,
                IsMarginAvailable = s.TotalBilledRevenue > 0m,
                AuthoritativeContribution = s.NetCommercialMargin,
                AuthoritativeContributionMarginPercent = s.TotalBilledRevenue > 0m ? s.CommercialMarginPercent : null,
                AuthoritativeFreightMargin = (s.BilledFreightRevenue != 0m || s.CarrierFreightCost != 0m) ? s.NetFreightMargin : null,
                AuthoritativeFreightMarginPercent = s.BilledFreightRevenue > 0m ? s.FreightMarginPercent : null
            })
            .ToListAsync(cancellationToken);

        return records;
    }

    public async Task<IReadOnlyList<InventoryUtilizationDto>> GetInventoryUtilizationAsync(
        Guid facilityId,
        DateTime startDateUtc,
        DateTime endDateUtc,
        Guid? clientId = null,
        TimeGrain grain = TimeGrain.Daily,
        CancellationToken cancellationToken = default)
    {
        ValidateFacilityAccess(facilityId);
        if (clientId.HasValue)
        {
            ValidateTenantAccess(clientId.Value);
        }

        var start = startDateUtc.Date;
        var end = endDateUtc.Date;

        var query = _dbContext.DailyInventoryUtilizationSnapshots
            .AsNoTracking()
            .Where(s => s.FacilityId == facilityId && s.DateUtc >= start && s.DateUtc <= end && s.TimeGrain == grain);

        if (clientId.HasValue)
        {
            query = query.Where(s => s.ClientId == clientId.Value);
        }
        else
        {
            query = query.Where(s => s.ClientId == null);
        }

        var records = await query
            .OrderBy(s => s.DateUtc)
            .Select(s => new InventoryUtilizationDto
            {
                FacilityId = s.FacilityId,
                ClientId = s.ClientId,
                DateUtc = s.DateUtc,
                TimeGrain = s.TimeGrain,
                TotalStorageLocations = s.TotalStorageLocations,
                OccupiedStorageLocations = s.OccupiedStorageLocations,
                PalletPositionOccupancyPercent = s.PalletPositionOccupancyPercent,
                TotalCapacityCubicMeters = s.TotalCapacityCubicMeters,
                OccupiedCubicMeters = s.OccupiedCubicMeters,
                VolumetricCubeFillPercent = s.VolumetricCubeFillPercent,
                TotalActiveSkus = s.TotalActiveSkus,
                TotalInventoryUnits = s.TotalInventoryUnits,
                TotalInventoryValue = s.TotalInventoryValue,
                DeadStockSkusCount = s.DeadStockSkusCount,
                DeadStockUnitsCount = s.DeadStockUnitsCount,
                DeadStockValue = s.DeadStockValue,
                DeadStockRatioPercent = s.DeadStockRatioPercent
            })
            .ToListAsync(cancellationToken);

        return records;
    }

    public async Task<IReadOnlyList<CarrierPerformanceDto>> GetCarrierPerformanceAsync(
        string carrierCode,
        Guid? facilityId,
        DateTime startDateUtc,
        DateTime endDateUtc,
        TimeGrain grain = TimeGrain.Daily,
        CancellationToken cancellationToken = default)
    {
        if (facilityId.HasValue)
        {
            ValidateFacilityAccess(facilityId.Value);
        }

        var normalizedCarrier = carrierCode.Trim().ToUpperInvariant();
        var start = startDateUtc.Date;
        var end = endDateUtc.Date;

        var query = _dbContext.DailyCarrierPerformanceRecords
            .AsNoTracking()
            .Where(r => r.CarrierCode == normalizedCarrier && r.DateUtc >= start && r.DateUtc <= end && r.TimeGrain == grain);

        if (facilityId.HasValue)
        {
            query = query.Where(r => r.FacilityId == facilityId.Value);
        }

        var records = await query
            .OrderBy(r => r.DateUtc)
            .Select(r => new CarrierPerformanceDto
            {
                CarrierCode = r.CarrierCode,
                CarrierServiceLevel = r.CarrierServiceLevel,
                FacilityId = r.FacilityId,
                ClientId = r.ClientId,
                DateUtc = r.DateUtc,
                TimeGrain = r.TimeGrain,
                DispatchedShipmentsCount = r.DispatchedShipmentsCount,
                DeliveredShipmentsCount = r.DeliveredShipmentsCount,
                InTransitShipmentsCount = r.InTransitShipmentsCount,
                OverdueInTransitCount = r.OverdueInTransitCount,
                CompletedDeliveryOutcomesCount = r.CompletedDeliveryOutcomesCount,
                OnTimeDeliveredCount = r.OnTimeDeliveredCount,
                LateDeliveredCount = r.LateDeliveredCount,
                FirstAttemptDeliveredCount = r.FirstAttemptDeliveredCount,
                DeliveryExceptionsCount = r.DeliveryExceptionsCount,
                OnTimeDeliveryRatePercent = r.OnTimeDeliveryRatePercent,
                FirstAttemptDeliveryRatePercent = r.FirstAttemptDeliveryRatePercent,
                DeliveryExceptionRatePercent = r.DeliveryExceptionRatePercent,
                AverageTransitDays = r.AverageTransitDays
            })
            .ToListAsync(cancellationToken);

        return records;
    }

    public async Task<(string Timezone, string LocalDate, DateTime LocalDayStartUtc, DateTime LocalDayEndUtc)> GetFacilityLocalDayWindowUtcAsync(
        Guid facilityId,
        DateTime utcReference,
        CancellationToken cancellationToken = default)
    {
        var timezone = await GetFacilityTimezoneAsync(facilityId, cancellationToken);
        var (localDate, startUtc, endUtc) = ComputeLocalDayWindowUtc(timezone, utcReference);
        return (timezone, localDate, startUtc, endUtc);
    }

    private static (string LocalDate, DateTime LocalDayStartUtc, DateTime LocalDayEndUtc) ComputeLocalDayWindowUtc(
        string? timezoneId,
        DateTime utcReference)
    {
        var normalizedUtc = utcReference.Kind == DateTimeKind.Utc
            ? utcReference
            : DateTime.SpecifyKind(utcReference, DateTimeKind.Utc);
        var tz = ResolveFacilityTimeZoneInfo(timezoneId);
        var localNow = TimeZoneInfo.ConvertTimeFromUtc(normalizedUtc, tz);
        var localMidnight = DateTime.SpecifyKind(localNow.Date, DateTimeKind.Unspecified);
        if (tz.IsInvalidTime(localMidnight))
        {
            localMidnight = localMidnight.AddHours(1);
        }
        var localNextMidnight = DateTime.SpecifyKind(localNow.Date.AddDays(1), DateTimeKind.Unspecified);
        if (tz.IsInvalidTime(localNextMidnight))
        {
            localNextMidnight = localNextMidnight.AddHours(1);
        }
        var startUtc = DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeToUtc(localMidnight, tz), DateTimeKind.Utc);
        var endUtc = DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeToUtc(localNextMidnight, tz), DateTimeKind.Utc);
        return (localNow.ToString("yyyy-MM-dd"), startUtc, endUtc);
    }

    public async Task<DockYardOperationalStatusDto> GetDockYardStatusAsync(
        Guid facilityId,
        DateTime? asOfUtc = null,
        CancellationToken cancellationToken = default,
        Warehouse3PL.Application.Common.Security.AuthorizedAnalyticsScope? authorizedScope = null)
    {
        if (authorizedScope != null)
        {
            if (authorizedScope.UserType == UserType.Driver)
                throw new ForbiddenException("Driver accounts are forbidden from accessing dock/yard telemetry.");
            if (authorizedScope.AuthorizedFacilities != null && !authorizedScope.AuthorizedFacilities.Contains(facilityId))
                throw new ForbiddenException("Caller is not authorized for the requested facility.");
        }
        else
        {
            ValidateFacilityAccess(facilityId);
        }

        var now = asOfUtc ?? DateTime.UtcNow;
        var date = now.Date;
        var (timezone, localDate, _, _) = await GetFacilityLocalDayWindowUtcAsync(facilityId, now, cancellationToken);
        var snapshot = await _dbContext.FacilityDockYardSnapshots
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.FacilityId == facilityId && s.DateUtc == date && s.TimeGrain == TimeGrain.Daily, cancellationToken);

        if (snapshot == null)
        {
            return new DockYardOperationalStatusDto
            {
                FacilityId = facilityId,
                DateUtc = date,
                TimeGrain = TimeGrain.Daily,
                FacilityTimezone = timezone,
                FacilityLocalDate = localDate,
                HasSnapshotEvidence = false
            };
        }

        return new DockYardOperationalStatusDto
        {
            FacilityId = snapshot.FacilityId,
            DateUtc = snapshot.DateUtc,
            TimeGrain = snapshot.TimeGrain,
            TotalDockDoorsCount = snapshot.TotalDockDoorsCount,
            OccupiedDockDoorsCount = snapshot.OccupiedDockDoorsCount,
            DockDoorUtilizationPercent = snapshot.DockDoorUtilizationPercent,
            TotalYardSpotsCount = snapshot.TotalYardSpotsCount,
            OccupiedYardSpotsCount = snapshot.OccupiedYardSpotsCount,
            YardOccupancyPercent = snapshot.YardOccupancyPercent,
            TrucksCheckedInCount = snapshot.TrucksCheckedInCount,
            TrucksDepartedCount = snapshot.TrucksDepartedCount,
            TrucksWaitingInYardCount = snapshot.TrucksWaitingInYardCount,
            TrucksAtDockCount = snapshot.TrucksAtDockCount,
            AverageYardWaitTimeMinutes = snapshot.AverageYardWaitTimeMinutes,
            AverageDockServiceTimeMinutes = snapshot.AverageDockServiceTimeMinutes,
            AverageTotalTurnTimeMinutes = snapshot.AverageTotalTurnTimeMinutes,
            FacilityTimezone = timezone,
            FacilityLocalDate = localDate,
            HasSnapshotEvidence = true
        };
    }

    public async Task<OrderFulfillmentSlaDashboardDto> GetOrderFulfillmentSlaDashboardAsync(
        Guid? facilityId,
        Guid? clientId = null,
        DateTime? asOfUtc = null,
        CancellationToken cancellationToken = default,
        Warehouse3PL.Application.Common.Security.AuthorizedAnalyticsScope? authorizedScope = null)
    {
        if (facilityId.HasValue)
        {
            ValidateFacilityAccess(facilityId.Value);
        }

        if (authorizedScope?.ClientId.HasValue == true)
        {
            clientId = authorizedScope.ClientId.Value;
        }
        else if (clientId.HasValue)
        {
            ValidateTenantAccess(clientId.Value);
        }
        else if (!_currentUser.IsStaff && _currentUser.TenantId.HasValue)
        {
            clientId = _currentUser.TenantId.Value;
        }

        var now = asOfUtc ?? DateTime.UtcNow;
        var query = _dbContext.OutboundOrders.AsNoTracking().Where(o => !o.IsDeleted);

        if (facilityId.HasValue)
        {
            query = query.Where(o => o.FacilityId == facilityId.Value);
        }
        else if (authorizedScope?.AuthorizedFacilities != null)
        {
            query = query.Where(o => authorizedScope.AuthorizedFacilities.Contains(o.FacilityId));
        }

        if (clientId.HasValue)
        {
            query = query.Where(o => o.ClientId == clientId.Value);
        }

        // Active orders or completed today
        var cutoffWindow = now.Date.AddDays(-2);
        query = query.Where(o => o.Status != OutboundOrderStatus.Cancelled && (o.Status != OutboundOrderStatus.Completed || o.OrderDateUtc >= cutoffWindow));

        // P757-F04-R04: Evaluate the COMPLETE applicable authorized cohort (remove silent Take(500) truncation);
        // keep display limits strictly on UrgentOrders.Take(20).
        var orders = await query
            .Select(o => new
            {
                o.Id,
                o.OrderNumber,
                o.ClientId,
                o.FacilityId,
                o.CustomerName,
                o.ServiceLevel,
                o.CarrierCode,
                o.OrderDateUtc,
                o.RequiredShipDateUtc,
                o.Status,
                o.DeliveryStatus,
                o.DeliveredAtUtc
            })
            .ToListAsync(cancellationToken);

        // P757-F04-R05: Resolve COMPLETE package/shipment dispatch evidence for Completed orders.
        // An order has authoritative dispatch evidence ONLY when it has at least one non-deleted package
        // and EVERY non-deleted package is linked to a non-deleted, non-cancelled Shipment with DispatchedAtUtc.
        var completedOrderIds = orders
            .Where(o => o.Status == OutboundOrderStatus.Completed)
            .Select(o => o.Id)
            .ToList();
        var dispatchedAtByOrderId = new Dictionary<Guid, DateTime>();
        if (completedOrderIds.Count > 0)
        {
            var packageRows = await _dbContext.Packages
                .AsNoTracking()
                .Where(p => !p.IsDeleted && completedOrderIds.Contains(p.OutboundOrderId))
                .Select(p => new
                {
                    p.OutboundOrderId,
                    HasVerifiedDispatch = p.Shipment != null &&
                                          !p.Shipment.IsDeleted &&
                                          p.Shipment.Status != ShipmentStatus.Cancelled &&
                                          p.Shipment.DispatchedAtUtc.HasValue,
                    DispatchedAtUtc = p.Shipment != null &&
                                      !p.Shipment.IsDeleted &&
                                      p.Shipment.Status != ShipmentStatus.Cancelled
                        ? p.Shipment.DispatchedAtUtc
                        : null
                })
                .ToListAsync(cancellationToken);

            foreach (var grp in packageRows.GroupBy(p => p.OutboundOrderId))
            {
                if (grp.All(p => p.HasVerifiedDispatch && p.DispatchedAtUtc.HasValue))
                {
                    dispatchedAtByOrderId[grp.Key] = DateTime.SpecifyKind(
                        grp.Max(p => p.DispatchedAtUtc!.Value),
                        DateTimeKind.Utc);
                }
            }
        }

        int onTrack = 0;
        int approaching = 0;
        int atRisk = 0;
        int breached = 0;
        int completedWithin = 0;
        int completedOutside = 0;
        int heuristicFallbackCount = 0;
        int missingCompletionEvidenceCount = 0;
        int contractualTotal = 0;
        int contractualWithin = 0;

        var urgentList = new List<OrderSlaItemDto>();

        foreach (var order in orders)
        {
            var isHeuristic = !order.RequiredShipDateUtc.HasValue;
            if (isHeuristic) heuristicFallbackCount++;
            var reqDate = order.RequiredShipDateUtc ?? order.OrderDateUtc.AddHours(24);
            var remainingMinutes = (reqDate - now).TotalMinutes;
            FulfillmentSlaStatus slaStatus;

            if (order.Status == OutboundOrderStatus.Completed)
            {
                // P757-F04-R05:
                // 1) Complete multi-package Shipment.DispatchedAtUtc is authoritative for shipping SLA (on-time or late).
                // 2) Verified full delivery (DeliveryStatus == Delivered && DeliveredAtUtc <= reqDate) proves on-time shipping.
                // 3) Late delivery without authoritative dispatch evidence, or incomplete multi-package dispatch evidence
                //    without conclusive full early delivery, is inconclusive and MUST be excluded from contractual adherence.
                if (dispatchedAtByOrderId.TryGetValue(order.Id, out var shipDispatchedUtc))
                {
                    if (!isHeuristic) contractualTotal++;
                    if (shipDispatchedUtc <= reqDate)
                    {
                        slaStatus = FulfillmentSlaStatus.CompletedWithinSla;
                        completedWithin++;
                        if (!isHeuristic) contractualWithin++;
                    }
                    else
                    {
                        slaStatus = FulfillmentSlaStatus.CompletedOutsideSla;
                        completedOutside++;
                    }
                }
                else if (order.DeliveryStatus == OrderDeliveryStatus.Delivered &&
                         order.DeliveredAtUtc.HasValue &&
                         order.DeliveredAtUtc.Value <= reqDate)
                {
                    if (!isHeuristic) contractualTotal++;
                    slaStatus = FulfillmentSlaStatus.CompletedWithinSla;
                    completedWithin++;
                    if (!isHeuristic) contractualWithin++;
                }
                else
                {
                    missingCompletionEvidenceCount++;
                    continue;
                }
            }
            else
            {
                if (!isHeuristic) contractualTotal++;
                if (remainingMinutes < 0)
                {
                    slaStatus = FulfillmentSlaStatus.Breached;
                    breached++;
                }
                else if (remainingMinutes <= 60)
                {
                    slaStatus = FulfillmentSlaStatus.AtRisk;
                    atRisk++;
                }
                else if (remainingMinutes <= 120)
                {
                    slaStatus = FulfillmentSlaStatus.ApproachingDeadline;
                    approaching++;
                    if (!isHeuristic) contractualWithin++;
                }
                else
                {
                    slaStatus = FulfillmentSlaStatus.OnTrack;
                    onTrack++;
                    if (!isHeuristic) contractualWithin++;
                }

                if (slaStatus is FulfillmentSlaStatus.AtRisk or FulfillmentSlaStatus.ApproachingDeadline or FulfillmentSlaStatus.Breached)
                {
                    urgentList.Add(new OrderSlaItemDto
                    {
                        OrderId = order.Id,
                        OrderNumber = order.OrderNumber,
                        ClientId = order.ClientId,
                        FacilityId = order.FacilityId,
                        CustomerName = order.CustomerName,
                        ServiceLevel = order.ServiceLevel,
                        CarrierCode = order.CarrierCode,
                        OrderDateUtc = order.OrderDateUtc,
                        RequiredShipDateUtc = order.RequiredShipDateUtc,
                        RemainingMinutes = Math.Round(remainingMinutes, 1),
                        SlaStatus = slaStatus,
                        CurrentOrderStatus = order.Status,
                        IsHeuristicDeadline = isHeuristic
                    });
                }
            }
        }

        int totalOrders = onTrack + approaching + atRisk + breached + completedWithin + completedOutside;
        decimal adherence = totalOrders > 0
            ? Math.Round(((decimal)(completedWithin + onTrack + approaching) / totalOrders) * 100m, 2)
            : 100m;
        decimal? contractualAdherence = contractualTotal > 0
            ? Math.Round(((decimal)contractualWithin / contractualTotal) * 100m, 2)
            : null;
        var hasCompleteContractualCohort = contractualTotal > 0 && missingCompletionEvidenceCount == 0 && heuristicFallbackCount == 0;

        var slaTimezone = facilityId.HasValue ? await GetFacilityTimezoneAsync(facilityId.Value, cancellationToken) : "UTC";
        var (slaLocalDate, _, _) = ComputeLocalDayWindowUtc(slaTimezone, now);

        return new OrderFulfillmentSlaDashboardDto
        {
            FacilityId = facilityId,
            ClientId = clientId,
            AsOfUtc = now,
            OnTrackCount = onTrack,
            ApproachingDeadlineCount = approaching,
            AtRiskCount = atRisk,
            BreachedCount = breached,
            CompletedWithinSlaCount = completedWithin,
            CompletedOutsideSlaCount = completedOutside,
            SlaAdherencePercent = adherence,
            AuthoritativeSlaAdherencePercent = contractualAdherence,
            ContractualEvaluatedOrdersCount = contractualTotal,
            ContractualSlaAdherencePercent = contractualAdherence,
            HasSlaOrders = totalOrders > 0,
            TotalEvaluatedOrdersCount = totalOrders,
            HeuristicFallbackOrdersCount = heuristicFallbackCount,
            MissingCompletionEvidenceOrdersCount = missingCompletionEvidenceCount,
            HasCompleteContractualSlaCohort = hasCompleteContractualCohort,
            SlaDeadlineBasis = totalOrders == 0 && missingCompletionEvidenceCount == 0
                ? "NoOrdersEvaluated"
                : contractualTotal == 0
                    ? (missingCompletionEvidenceCount > 0 && heuristicFallbackCount == 0 ? "InsufficientCompletionEvidence" : "Heuristic24hFallbackOnly")
                    : missingCompletionEvidenceCount > 0 || heuristicFallbackCount > 0
                        ? "IncompleteContractualCohort"
                        : "AuthoritativeContractualOnly",
            UrgentOrders = urgentList.OrderBy(u => u.RemainingMinutes).Take(20).ToList(),
            FacilityTimezone = slaTimezone,
            FacilityLocalDate = slaLocalDate
        };
    }

    public async Task<FacilityBottleneckAnalysisDto> GetFacilityBottlenecksAsync(
        Guid facilityId,
        DateTime? asOfUtc = null,
        CancellationToken cancellationToken = default,
        Warehouse3PL.Application.Common.Security.AuthorizedAnalyticsScope? authorizedScope = null)
    {
        ValidateFacilityAccess(facilityId);

        var now = asOfUtc ?? DateTime.UtcNow;
        var date = now.Date;
        var (timezone, localDate, localDayStartUtc, localDayEndUtc) = await GetFacilityLocalDayWindowUtcAsync(facilityId, now, cancellationToken);

        Guid? clientConfinementId = authorizedScope?.ClientId
            ?? (!_currentUser.IsStaff && !_currentUser.IsSuperAdmin ? _currentUser.TenantId : null);

        // 1. Receiving Congestion
        var dockSnapshot = await _dbContext.FacilityDockYardSnapshots
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.FacilityId == facilityId && s.DateUtc == date && s.TimeGrain == TimeGrain.Daily, cancellationToken);

        var hasDockEvidence = dockSnapshot != null;
        var waitingTrucks = dockSnapshot?.TrucksWaitingInYardCount ?? 0;
        var avgWaitMins = dockSnapshot?.AverageYardWaitTimeMinutes ?? 0m;
        var yardOcc = dockSnapshot?.YardOccupancyPercent ?? 0m;

        var recSeverity = BottleneckSeverity.Normal;
        var recMsg = hasDockEvidence
            ? "Receiving queue operating within capacity."
            : "No dock/yard telemetry snapshot recorded for this business date.";
        var recAction = hasDockEvidence
            ? "Normal operations."
            : "Record dock check-ins or telemetry events before treating yard congestion as verified clear.";

        if (avgWaitMins > 60m || yardOcc > 85m || waitingTrucks > 5)
        {
            recSeverity = BottleneckSeverity.Critical;
            recMsg = $"Critical yard congestion: {waitingTrucks} trucks waiting (avg wait: {avgWaitMins}m, yard: {yardOcc}%).";
            recAction = "Authorize overtime receiving doors or redirect inbound appointments.";
        }
        else if (avgWaitMins > 30m || yardOcc > 70m || waitingTrucks > 2)
        {
            recSeverity = BottleneckSeverity.Warning;
            recMsg = $"Receiving approaching capacity: {waitingTrucks} trucks waiting (avg wait: {avgWaitMins}m).";
            recAction = "Prioritize dock door assignment for arriving carriers.";
        }

        // 2. Picking Backlog (tenant-confined for Client callers; excludes soft-deleted orders)
        var pickOrderQ = _dbContext.OutboundOrders
            .AsNoTracking()
            .Where(o => o.FacilityId == facilityId && !o.IsDeleted &&
                        (o.Status == OutboundOrderStatus.Allocated || o.Status == OutboundOrderStatus.InProgress));
        if (clientConfinementId.HasValue)
        {
            pickOrderQ = pickOrderQ.Where(o => o.ClientId == clientConfinementId.Value);
        }
        var allocatedOrders = await pickOrderQ.CountAsync(cancellationToken);

        var pickSeverity = BottleneckSeverity.Normal;
        var pickMsg = allocatedOrders > 0
            ? $"Picking throughput pacing matches wave plan ({allocatedOrders} active orders)."
            : "No active allocated or in-progress picking orders in queue.";
        var pickAction = "Maintain current picker wave allocations.";

        if (allocatedOrders > 50)
        {
            pickSeverity = BottleneckSeverity.Critical;
            pickMsg = $"Severe pick queue backlog: {allocatedOrders} active orders unpicked.";
            pickAction = "Reassign putaway workers to multi-line wave picking.";
        }
        else if (allocatedOrders > 20)
        {
            pickSeverity = BottleneckSeverity.Warning;
            pickMsg = $"Picking queue elevated: {allocatedOrders} active orders in queue.";
            pickAction = "Release expedited pick waves for urgent order profiles.";
        }

        // 3. Packing Delays (authoritative live query over PackingSessions; tenant-confined for Client callers)
        var openPackQ = _dbContext.PackingSessions
            .AsNoTracking()
            .Where(p => p.FacilityId == facilityId && !p.IsDeleted &&
                        (p.Status == PackingSessionStatus.Active || p.Status == PackingSessionStatus.Suspended));
        var completedPackQ = _dbContext.PackingSessions
            .AsNoTracking()
            .Where(p => p.FacilityId == facilityId && !p.IsDeleted && p.Status == PackingSessionStatus.Completed &&
                        p.CompletedAtUtc.HasValue && p.CompletedAtUtc.Value >= localDayStartUtc && p.CompletedAtUtc.Value < localDayEndUtc);
        if (clientConfinementId.HasValue)
        {
            openPackQ = openPackQ.Where(p => p.ClientId == clientConfinementId.Value);
            completedPackQ = completedPackQ.Where(p => p.ClientId == clientConfinementId.Value);
        }
        var openPackingSessions = await openPackQ.Select(p => new { p.Status, p.StartedAtUtc }).ToListAsync(cancellationToken);
        var completedPackingToday = await completedPackQ.CountAsync(cancellationToken);

        var openPackCount = openPackingSessions.Count;
        var suspendedPackCount = openPackingSessions.Count(p => p.Status == PackingSessionStatus.Suspended);
        var maxPackDwellMinutes = openPackCount > 0
            ? Math.Round(openPackingSessions.Max(p => Math.Max(0m, (decimal)(now - p.StartedAtUtc).TotalMinutes)), 1)
            : 0m;
        var hasPackEvidence = openPackCount > 0 || completedPackingToday > 0;

        var packingSeverity = BottleneckSeverity.Normal;
        var packMsg = hasPackEvidence
            ? openPackCount > 0
                ? $"Packing stations active: {openPackCount} open session(s), max dwell {maxPackDwellMinutes}m."
                : $"Packing stations operating cleanly ({completedPackingToday} completed today)."
            : "No active or completed packing sessions recorded for this facility business date.";
        var packAction = hasPackEvidence
            ? "Regular packing station cadence."
            : "No packing congestion detected; queue reflects zero active packing sessions.";

        if (openPackCount > 15 || maxPackDwellMinutes > 120m || suspendedPackCount > 5)
        {
            packingSeverity = BottleneckSeverity.Critical;
            packMsg = $"Critical packing bottleneck: {openPackCount} open session(s) ({suspendedPackCount} suspended, max dwell {maxPackDwellMinutes}m).";
            packAction = "Resolve suspended packing holds and add packers to congested stations.";
        }
        else if (openPackCount > 5 || maxPackDwellMinutes > 60m || suspendedPackCount > 2)
        {
            packingSeverity = BottleneckSeverity.Warning;
            packMsg = $"Packing queue elevated: {openPackCount} open session(s) (max dwell {maxPackDwellMinutes}m).";
            packAction = "Rebalance pack benches and prioritize aging active sessions.";
        }

        // 4. Dispatch Delays (authoritative live query over ReadyForDispatch Shipments; tenant-confined for Client callers)
        var stagedShipQ = _dbContext.Shipments
            .AsNoTracking()
            .Where(s => s.FacilityId == facilityId && !s.IsDeleted && s.Status == ShipmentStatus.ReadyForDispatch);
        // P757-F04-R01: Count dispatch events regardless of subsequent lifecycle status (Dispatched, InTransit, Delivered),
        // using half-open [localDayStartUtc, localDayEndUtc) bounds!
        var dispTodayQ = _dbContext.Shipments
            .AsNoTracking()
            .Where(s => s.FacilityId == facilityId && !s.IsDeleted && s.Status != ShipmentStatus.Cancelled &&
                        s.DispatchedAtUtc.HasValue && s.DispatchedAtUtc.Value >= localDayStartUtc && s.DispatchedAtUtc.Value < localDayEndUtc);
        if (clientConfinementId.HasValue)
        {
            stagedShipQ = stagedShipQ.Where(s => s.ClientId == clientConfinementId.Value);
            dispTodayQ = dispTodayQ.Where(s => s.ClientId == clientConfinementId.Value);
        }
        var stagedShipments = await stagedShipQ.Select(s => new { s.CreatedAt, s.SnapshotCapturedAtUtc }).ToListAsync(cancellationToken);
        var dispatchedTodayCount = await dispTodayQ.CountAsync(cancellationToken);

        var stagedShipmentCount = stagedShipments.Count;
        var maxDispatchWaitMinutes = stagedShipmentCount > 0
            ? Math.Round(stagedShipments.Max(s => Math.Max(0m, (decimal)(now - (s.SnapshotCapturedAtUtc ?? s.CreatedAt)).TotalMinutes)), 1)
            : 0m;
        var hasDispatchEvidence = stagedShipmentCount > 0 || dispatchedTodayCount > 0;

        var dispatchSeverity = BottleneckSeverity.Normal;
        var dispMsg = hasDispatchEvidence
            ? stagedShipmentCount > 0
                ? $"Dispatch staging flowing: {stagedShipmentCount} ready shipment(s), max staging dwell {maxDispatchWaitMinutes}m."
                : $"Shipping staging clear ({dispatchedTodayCount} dispatched today)."
            : "No staged or dispatched shipments recorded for this facility business date.";
        var dispAction = hasDispatchEvidence
            ? "Monitor upcoming carrier pull times."
            : "No dispatch delay detected; queue reflects zero staged un-dispatched shipments.";

        if (stagedShipmentCount > 15 || maxDispatchWaitMinutes > 180m)
        {
            dispatchSeverity = BottleneckSeverity.Critical;
            dispMsg = $"Critical dispatch delay: {stagedShipmentCount} shipments awaiting carrier handover (max wait {maxDispatchWaitMinutes}m).";
            dispAction = "Escalate carrier dock spotting, BOL sign-off, and trailer dispatch.";
        }
        else if (stagedShipmentCount > 5 || maxDispatchWaitMinutes > 90m)
        {
            dispatchSeverity = BottleneckSeverity.Warning;
            dispMsg = $"Dispatch staging backlog: {stagedShipmentCount} ready shipments awaiting handover (max wait {maxDispatchWaitMinutes}m).";
            dispAction = "Prioritize dock staging and carrier manifest release.";
        }

        // Calculate health score: 100 - (10 per warning) - (25 per critical) across all 4 stages
        int penalties = 0;
        foreach (var sev in new[] { recSeverity, pickSeverity, packingSeverity, dispatchSeverity })
        {
            if (sev == BottleneckSeverity.Critical) penalties += 25;
            else if (sev == BottleneckSeverity.Warning) penalties += 10;
        }

        int healthScore = Math.Max(0, 100 - penalties);
        int verifiedStageCount = (hasDockEvidence ? 1 : 0) + 1 + (hasPackEvidence ? 1 : 0) + (hasDispatchEvidence ? 1 : 0);

        return new FacilityBottleneckAnalysisDto
        {
            FacilityId = facilityId,
            EvaluatedAtUtc = now,
            FacilityTimezone = timezone,
            FacilityLocalDate = localDate,
            HasCompleteStageEvidence = verifiedStageCount == 4,
            VerifiedStageCount = verifiedStageCount,
            ReceivingCongestion = new BottleneckStageHealthDto
            {
                Stage = OperationalBottleneckStage.ReceivingCongestion,
                Severity = recSeverity,
                QueueDepth = waitingTrucks,
                MetricValue = avgWaitMins,
                MetricUnit = "Minutes",
                SummaryMessage = recMsg,
                RecommendedAction = recAction,
                HasOperationalEvidence = hasDockEvidence,
                EvidenceBasis = hasDockEvidence
                    ? (clientConfinementId.HasValue ? "FacilityWideDockYardSnapshot" : "FacilityDockYardSnapshot")
                    : "NoDockYardSnapshot",
                AvailabilityStatus = hasDockEvidence ? "Authoritative" : "NoSnapshot"
            },
            PickingBacklog = new BottleneckStageHealthDto
            {
                Stage = OperationalBottleneckStage.PickingBacklog,
                Severity = pickSeverity,
                QueueDepth = allocatedOrders,
                MetricValue = allocatedOrders,
                MetricUnit = "Orders",
                SummaryMessage = pickMsg,
                RecommendedAction = pickAction,
                HasOperationalEvidence = true,
                EvidenceBasis = "LiveOutboundOrders",
                AvailabilityStatus = "Authoritative"
            },
            PackingDelays = new BottleneckStageHealthDto
            {
                Stage = OperationalBottleneckStage.PackingDelays,
                Severity = packingSeverity,
                QueueDepth = openPackCount,
                MetricValue = maxPackDwellMinutes,
                MetricUnit = "Minutes",
                SummaryMessage = packMsg,
                RecommendedAction = packAction,
                HasOperationalEvidence = hasPackEvidence,
                EvidenceBasis = hasPackEvidence ? "LivePackingSessions" : "NoPackingActivityRecorded",
                AvailabilityStatus = hasPackEvidence ? "Authoritative" : "NoActivity"
            },
            DispatchDelays = new BottleneckStageHealthDto
            {
                Stage = OperationalBottleneckStage.DispatchDelays,
                Severity = dispatchSeverity,
                QueueDepth = stagedShipmentCount,
                MetricValue = maxDispatchWaitMinutes,
                MetricUnit = "Minutes",
                SummaryMessage = dispMsg,
                RecommendedAction = dispAction,
                HasOperationalEvidence = hasDispatchEvidence,
                EvidenceBasis = stagedShipmentCount > 0
                    ? "EstimatedStagingWaitFromShipmentTimestamp"
                    : dispatchedTodayCount > 0
                        ? "LiveDispatchEvents"
                        : "NoDispatchActivityRecorded",
                AvailabilityStatus = stagedShipmentCount > 0
                    ? "Estimated"
                    : dispatchedTodayCount > 0
                        ? "Authoritative"
                        : "NoActivity"
            },
            OverallHealthScore = healthScore
        };
    }

    public async Task<MultiFacilityComparisonDto> GetMultiFacilityComparisonAsync(
        DateTime? asOfUtc = null,
        CancellationToken cancellationToken = default,
        Warehouse3PL.Application.Common.Security.AuthorizedAnalyticsScope? authorizedScope = null)
    {
        if (_currentUser.UserType == UserType.Driver || authorizedScope?.UserType == UserType.Driver)
        {
            throw new ForbiddenException("Driver accounts are forbidden from accessing multi-facility analytics.");
        }

        if (authorizedScope?.UserType == UserType.Client)
        {
            throw new ForbiddenException("Client accounts are forbidden from accessing multi-facility network comparisons.");
        }

        var now = asOfUtc ?? DateTime.UtcNow;
        var date = now.Date;

        var facilityQuery = _dbContext.Facilities.AsNoTracking().Where(f => f.IsActive && !f.IsDeleted);

        // P757-F01-R03: Always respect explicitly selected FacilityId and AuthorizedFacilities (e.g., network-scope Client memberships)
        if (authorizedScope != null)
        {
            if (authorizedScope.FacilityId.HasValue)
            {
                facilityQuery = facilityQuery.Where(f => f.Id == authorizedScope.FacilityId.Value);
            }
            else if (authorizedScope.AuthorizedFacilities != null)
            {
                facilityQuery = facilityQuery.Where(f => authorizedScope.AuthorizedFacilities.Contains(f.Id));
            }
            else if (!authorizedScope.IsSuperAdmin && !authorizedScope.HasMultiFacilityRead)
            {
                throw new ForbiddenException("Multi-facility comparison requires MultiFacilityView permission.");
            }
        }
        else if (!_currentUser.IsStaff && !_currentUser.IsSuperAdmin && _currentUser.FacilityId.HasValue)
        {
            facilityQuery = facilityQuery.Where(f => f.Id == _currentUser.FacilityId.Value);
        }

        var scopedClientId = authorizedScope?.ClientId;
        var facilities = await facilityQuery.OrderBy(f => f.FacilityCode).ToListAsync(cancellationToken);
        var facilityItems = new List<FacilityComparisonItemDto>();

        // Track weighted network numerators/denominators for mathematically consistent rollups (P757-F04)
        long netUnitsPicked = 0;
        decimal netPickHours = 0m;
        long netSameDayDispatched = 0;
        long netEligibleCutoff = 0;
        decimal netOccCbm = 0m;
        decimal netTotalCbm = 0m;

        foreach (var fac in facilities)
        {
            var facTz = string.IsNullOrWhiteSpace(fac.Timezone) ? "UTC" : fac.Timezone.Trim();
            var (facLocalDate, _, _) = ComputeLocalDayWindowUtc(facTz, now);

            var prod = await _dbContext.DailyFacilityProductivitySummaries
                .AsNoTracking()
                .FirstOrDefaultAsync(p => p.FacilityId == fac.Id && p.DateUtc == date && p.TimeGrain == TimeGrain.Daily, cancellationToken);

            var dock = await _dbContext.FacilityDockYardSnapshots
                .AsNoTracking()
                .FirstOrDefaultAsync(d => d.FacilityId == fac.Id && d.DateUtc == date && d.TimeGrain == TimeGrain.Daily, cancellationToken);

            var inv = await _dbContext.DailyInventoryUtilizationSnapshots
                .AsNoTracking()
                .FirstOrDefaultAsync(i => i.FacilityId == fac.Id && i.DateUtc == date && i.TimeGrain == TimeGrain.Daily && i.ClientId == null, cancellationToken);

            if (prod != null)
            {
                netUnitsPicked += prod.UnitsPickedCount;
                netPickHours += prod.TotalPickHours;
                netSameDayDispatched += prod.SameDayDispatchedCutoffCount;
                netEligibleCutoff += prod.EligibleOrdersCutoffCount;
            }
            if (inv != null)
            {
                netOccCbm += inv.OccupiedCubicMeters;
                netTotalCbm += inv.TotalCapacityCubicMeters;
            }

            var allocQ = _dbContext.OutboundOrders
                .AsNoTracking()
                .Where(o => o.FacilityId == fac.Id && !o.IsDeleted &&
                            (o.Status == OutboundOrderStatus.Allocated || o.Status == OutboundOrderStatus.InProgress));
            var packQ = _dbContext.PackingSessions
                .AsNoTracking()
                .Where(p => p.FacilityId == fac.Id && !p.IsDeleted &&
                            (p.Status == PackingSessionStatus.Active || p.Status == PackingSessionStatus.Suspended));
            var shipQ = _dbContext.Shipments
                .AsNoTracking()
                .Where(s => s.FacilityId == fac.Id && !s.IsDeleted && s.Status == ShipmentStatus.ReadyForDispatch);
            var slaBreachQ = _dbContext.OutboundOrders
                .AsNoTracking()
                .Where(o => o.FacilityId == fac.Id && !o.IsDeleted &&
                            o.Status != OutboundOrderStatus.Cancelled && o.Status != OutboundOrderStatus.Completed &&
                            o.RequiredShipDateUtc.HasValue && o.RequiredShipDateUtc.Value < now);

            if (scopedClientId.HasValue)
            {
                allocQ = allocQ.Where(o => o.ClientId == scopedClientId.Value);
                packQ = packQ.Where(p => p.ClientId == scopedClientId.Value);
                shipQ = shipQ.Where(s => s.ClientId == scopedClientId.Value);
                slaBreachQ = slaBreachQ.Where(o => o.ClientId == scopedClientId.Value);
            }

            var allocatedOrders = await allocQ.CountAsync(cancellationToken);
            var openPacking = await packQ.Select(p => new { p.Status, p.StartedAtUtc }).ToListAsync(cancellationToken);
            var stagedShipments = await shipQ.Select(s => new { s.CreatedAt, s.SnapshotCapturedAtUtc }).ToListAsync(cancellationToken);

            var bottleneckCount = 0;
            if (dock != null && (dock.AverageYardWaitTimeMinutes > 30m || dock.YardOccupancyPercent > 70m || dock.TrucksWaitingInYardCount > 2))
                bottleneckCount++;
            if (allocatedOrders > 20)
                bottleneckCount++;
            if (openPacking.Count > 5 ||
                openPacking.Count(p => p.Status == PackingSessionStatus.Suspended) > 2 ||
                (openPacking.Count > 0 && openPacking.Max(p => (decimal)(now - p.StartedAtUtc).TotalMinutes) > 60m))
                bottleneckCount++;
            if (stagedShipments.Count > 5 ||
                (stagedShipments.Count > 0 && stagedShipments.Max(s => (decimal)(now - (s.SnapshotCapturedAtUtc ?? s.CreatedAt)).TotalMinutes) > 90m))
                bottleneckCount++;

            var criticalSlaBreaches = await slaBreachQ.CountAsync(cancellationToken);

            facilityItems.Add(new FacilityComparisonItemDto
            {
                FacilityId = fac.Id,
                FacilityCode = fac.FacilityCode,
                FacilityName = fac.Name,
                CountryCode = fac.CountryCode,
                FacilityTimezone = facTz,
                FacilityLocalDate = facLocalDate,
                OrdersReceivedToday = prod?.OrdersReceivedCount ?? 0,
                OrdersDispatchedToday = prod?.OrdersDispatchedCount ?? 0,
                UnitsPickedToday = prod?.UnitsPickedCount ?? 0,
                CartonsPackedToday = prod?.CartonsPackedCount ?? 0,
                UnitsPerLaborHour = prod?.UnitsPerLaborHour ?? 0m,
                AverageCycleTimeHours = prod?.AverageFulfillmentCycleTimeHours ?? 0m,
                SameDayDispatchAdherencePercent = prod?.SameDayDispatchAdherencePercent ?? 0m,
                DockTurnTimeMinutes = dock?.AverageTotalTurnTimeMinutes ?? 0m,
                DockDoorUtilizationPercent = dock?.DockDoorUtilizationPercent ?? 0m,
                YardOccupancyPercent = dock?.YardOccupancyPercent ?? 0m,
                PalletPositionOccupancyPercent = inv?.PalletPositionOccupancyPercent ?? 0m,
                VolumetricCubeFillPercent = inv?.VolumetricCubeFillPercent ?? 0m,
                ActiveBottlenecksCount = bottleneckCount,
                CriticalSlaBreachesCount = criticalSlaBreaches
            });
        }

        var totalRec = facilityItems.Sum(f => f.OrdersReceivedToday);
        var totalDisp = facilityItems.Sum(f => f.OrdersDispatchedToday);
        var weightedSda = netEligibleCutoff > 0 ? Math.Round((decimal)netSameDayDispatched / netEligibleCutoff * 100m, 2) : 0m;
        var weightedUph = netPickHours > 0m ? Math.Round(netUnitsPicked / netPickHours, 2) : 0m;
        var weightedCube = netTotalCbm > 0m ? Math.Round(netOccCbm / netTotalCbm * 100m, 2) : 0m;

        return new MultiFacilityComparisonDto
        {
            AsOfUtc = now,
            Facilities = facilityItems,
            TotalOrdersReceivedToday = totalRec,
            TotalOrdersDispatchedToday = totalDisp,
            NetworkSameDayDispatchAdherencePercent = weightedSda,
            NetworkBlendedUnitsPerLaborHour = weightedUph,
            NetworkAverageCubeFillPercent = weightedCube
        };
    }

    public async Task<ControlTowerExecutiveOverviewDto> GetExecutiveOverviewAsync(
        Guid? facilityId,
        DateTime? asOfUtc = null,
        CancellationToken cancellationToken = default,
        Warehouse3PL.Application.Common.Security.AuthorizedAnalyticsScope? authorizedScope = null)
    {
        if (facilityId.HasValue)
        {
            ValidateFacilityAccess(facilityId.Value);
        }

        var now = asOfUtc ?? DateTime.UtcNow;

        var summary = await GetControlTowerSummaryAsync(facilityId, now, cancellationToken, authorizedScope);
        var canReadSla = authorizedScope == null ||
                         authorizedScope.IsSuperAdmin ||
                         authorizedScope.Permissions.Contains(Permissions.Analytics.SlaView);
        var slaDashboard = canReadSla
            ? await GetOrderFulfillmentSlaDashboardAsync(facilityId, authorizedScope?.ClientId, now, cancellationToken, authorizedScope)
            : null;
        var dockYard = facilityId.HasValue
            ? await GetDockYardStatusAsync(facilityId.Value, now, cancellationToken, authorizedScope)
            : new DockYardOperationalStatusDto { DateUtc = now.Date, HasSnapshotEvidence = false };
        var bottlenecks = facilityId.HasValue
            ? await GetFacilityBottlenecksAsync(facilityId.Value, now, cancellationToken, authorizedScope)
            : new FacilityBottleneckAnalysisDto { EvaluatedAtUtc = now, HasCompleteStageEvidence = false, VerifiedStageCount = 0 };

        // Authoritative facility timezone resolution (never hardcode America/Chicago)
        string facilityTimezone = facilityId.HasValue
            ? await GetFacilityTimezoneAsync(facilityId.Value, cancellationToken)
            : "UTC";
        var (facilityLocalDate, localDayStartUtc, localDayEndUtc) = ComputeLocalDayWindowUtc(facilityTimezone, now);

        // P757-F03-R04: Resolve exact authorized ACTIVE facility identities first, restrict all three projection queries
        // strictly to this active set, align inventory freshness to the facility-wide KPI grain (ClientId == null),
        // and evaluate coverage by exact facility set membership (never by aggregate counts)!
        var date = now.Date;
        var scopedFacIds = authorizedScope?.AuthorizedFacilities;

        var activeFacQ = _dbContext.Facilities.AsNoTracking().Where(f => !f.IsDeleted && f.IsActive);
        if (facilityId.HasValue)
        {
            activeFacQ = activeFacQ.Where(f => f.Id == facilityId.Value);
        }
        else if (scopedFacIds != null)
        {
            activeFacQ = activeFacQ.Where(f => scopedFacIds.Contains(f.Id));
        }
        var expectedFacilityIds = (await activeFacQ.Select(f => f.Id).ToListAsync(cancellationToken)).ToHashSet();

        var prodByFac = expectedFacilityIds.Count == 0
            ? []
            : await _dbContext.DailyFacilityProductivitySummaries.AsNoTracking()
                .Where(p => p.DateUtc == date && p.TimeGrain == TimeGrain.Daily && expectedFacilityIds.Contains(p.FacilityId))
                .GroupBy(p => p.FacilityId)
                .Select(g => new { FacilityId = g.Key, LatestTs = g.Max(p => p.UpdatedAt ?? p.CreatedAt) })
                .ToListAsync(cancellationToken);
        var dockByFac = expectedFacilityIds.Count == 0
            ? []
            : await _dbContext.FacilityDockYardSnapshots.AsNoTracking()
                .Where(d => d.DateUtc == date && d.TimeGrain == TimeGrain.Daily && expectedFacilityIds.Contains(d.FacilityId))
                .GroupBy(d => d.FacilityId)
                .Select(g => new { FacilityId = g.Key, LatestTs = g.Max(d => d.UpdatedAt ?? d.CreatedAt) })
                .ToListAsync(cancellationToken);
        var invByFac = expectedFacilityIds.Count == 0
            ? []
            : await _dbContext.DailyInventoryUtilizationSnapshots.AsNoTracking()
                .Where(i => i.DateUtc == date && i.TimeGrain == TimeGrain.Daily && i.ClientId == null && expectedFacilityIds.Contains(i.FacilityId))
                .GroupBy(i => i.FacilityId)
                .Select(g => new { FacilityId = g.Key, LatestTs = g.Max(i => i.UpdatedAt ?? i.CreatedAt) })
                .ToListAsync(cancellationToken);

        DateTime? prodTsUtc = prodByFac.Count > 0 ? DateTime.SpecifyKind(prodByFac.Max(x => x.LatestTs), DateTimeKind.Utc) : null;
        DateTime? dockTsUtc = dockByFac.Count > 0 ? DateTime.SpecifyKind(dockByFac.Max(x => x.LatestTs), DateTimeKind.Utc) : null;
        DateTime? invTsUtc = invByFac.Count > 0 ? DateTime.SpecifyKind(invByFac.Max(x => x.LatestTs), DateTimeKind.Utc) : null;

        var prodFacSet = prodByFac.Select(x => x.FacilityId).ToHashSet();
        var dockFacSet = dockByFac.Select(x => x.FacilityId).ToHashSet();
        var invFacSet = invByFac.Select(x => x.FacilityId).ToHashSet();

        var observedSourceCount = (prodFacSet.Count > 0 ? 1 : 0) + (dockFacSet.Count > 0 ? 1 : 0) + (invFacSet.Count > 0 ? 1 : 0);
        var allFacilitySourceTimestamps = prodByFac.Select(x => DateTime.SpecifyKind(x.LatestTs, DateTimeKind.Utc))
            .Concat(dockByFac.Select(x => DateTime.SpecifyKind(x.LatestTs, DateTimeKind.Utc)))
            .Concat(invByFac.Select(x => DateTime.SpecifyKind(x.LatestTs, DateTimeKind.Utc)))
            .ToList();

        var hasProjectionEvidence = allFacilitySourceTimestamps.Count > 0;
        var hasCompleteProjectionCoverage = hasProjectionEvidence &&
                                            expectedFacilityIds.Count > 0 &&
                                            expectedFacilityIds.All(prodFacSet.Contains) &&
                                            expectedFacilityIds.All(dockFacSet.Contains) &&
                                            expectedFacilityIds.All(invFacSet.Contains);

        var utcNow = DateTime.UtcNow;
        DataFreshnessStatus freshness;
        DateTime? lastUpdate;
        if (!hasProjectionEvidence)
        {
            freshness = DataFreshnessStatus.Unavailable;
            lastUpdate = null;
        }
        else
        {
            var worstFacilitySourceTs = allFacilitySourceTimestamps.Min();
            lastUpdate = allFacilitySourceTimestamps.Max();
            var worstAge = utcNow - worstFacilitySourceTs;
            if (worstAge > TimeSpan.FromMinutes(60)) freshness = DataFreshnessStatus.Stale;
            else if (worstAge > TimeSpan.FromMinutes(15)) freshness = DataFreshnessStatus.Delayed;
            else if (worstAge > TimeSpan.FromMinutes(2)) freshness = DataFreshnessStatus.NearRealTime;
            else freshness = DataFreshnessStatus.Live;
        }

        var freshnessMeta = new MetricFreshnessMetadataDto
        {
            LastProjectionUpdateUtc = lastUpdate,
            FreshnessStatus = freshness,
            ReportingWindowStartUtc = localDayStartUtc,
            ReportingWindowEndUtc = now,
            FacilityTimezone = facilityTimezone,
            FacilityLocalDate = facilityLocalDate,
            FacilityLocalDayStartUtc = localDayStartUtc,
            FacilityLocalDayEndUtc = localDayEndUtc,
            HasProjectionEvidence = hasProjectionEvidence,
            ProjectionEvidenceStatus = !hasProjectionEvidence
                ? "NoProjectionSnapshotYet"
                : hasCompleteProjectionCoverage
                    ? "AuthoritativeSnapshots"
                    : "PartialProjectionSnapshots",
            ProjectionReportingWindowBasis = localDayStartUtc.Minute != 0
                ? "UtcDailyProjectionBucket_FractionalTimezoneOffset"
                : "UtcDailyProjectionBucket",
            ProductivityLastUpdateUtc = prodTsUtc,
            DockYardLastUpdateUtc = dockTsUtc,
            InventoryUtilizationLastUpdateUtc = invTsUtc,
            ObservedProjectionSourceCount = observedSourceCount,
            ExpectedProjectionSourceCount = 3,
            HasCompleteProjectionCoverage = hasCompleteProjectionCoverage,
            ProjectionVersion = 1
        };

        return new ControlTowerExecutiveOverviewDto
        {
            FacilityId = facilityId,
            AsOfUtc = now,
            Summary = summary,
            SlaDashboard = slaDashboard,
            IsSlaAuthorized = canReadSla,
            DockYardStatus = dockYard,
            Bottlenecks = bottlenecks,
            FreshnessMetadata = freshnessMeta
        };
    }

    public async Task<ControlTowerSummaryDto> GetControlTowerSummaryAsync(
        Guid? facilityId,
        DateTime? asOfUtc = null,
        CancellationToken cancellationToken = default,
        Warehouse3PL.Application.Common.Security.AuthorizedAnalyticsScope? authorizedScope = null)
    {
        if (facilityId.HasValue)
        {
            ValidateFacilityAccess(facilityId.Value);
        }

        var refNow = asOfUtc ?? DateTime.UtcNow;
        var date = refNow.Date;
        IReadOnlyList<Guid>? clientAuthorizedFacilities = authorizedScope?.AuthorizedFacilities;
        if (clientAuthorizedFacilities == null && !_currentUser.IsStaff && !_currentUser.IsSuperAdmin && _currentUser.TenantId.HasValue && !facilityId.HasValue)
        {
            clientAuthorizedFacilities = await _dbContext.ClientFacilityAccesses
                .AsNoTracking()
                .Where(a => a.ClientId == _currentUser.TenantId.Value &&
                            a.Status == FacilityAccessStatus.Active &&
                            !a.RevokedAtUtc.HasValue &&
                            a.EffectiveDate <= refNow &&
                            !a.Client.IsDeleted &&
                            a.Client.Status == ClientStatus.Active)
                .Select(a => a.FacilityId)
                .Distinct()
                .ToListAsync(cancellationToken);
        }

        // 1. Facility productivity
        var prodQuery = _dbContext.DailyFacilityProductivitySummaries
            .AsNoTracking()
            .Where(p => p.DateUtc == date && p.TimeGrain == TimeGrain.Daily);

        if (facilityId.HasValue)
        {
            prodQuery = prodQuery.Where(p => p.FacilityId == facilityId.Value);
        }
        else if (clientAuthorizedFacilities != null)
        {
            prodQuery = prodQuery.Where(p => clientAuthorizedFacilities.Contains(p.FacilityId));
        }

        var prodRecords = await prodQuery.ToListAsync(cancellationToken);

        var ordersReceived = prodRecords.Sum(p => p.OrdersReceivedCount);
        var ordersDispatched = prodRecords.Sum(p => p.OrdersDispatchedCount);
        var packagesDispatched = prodRecords.Sum(p => p.PackagesDispatchedCount);
        var unitsPicked = prodRecords.Sum(p => p.UnitsPickedCount);
        var cartonsPacked = prodRecords.Sum(p => p.CartonsPackedCount);
        var inboundPallets = prodRecords.Sum(p => p.InboundPalletsReceivedCount);
        var putawayCompleted = prodRecords.Sum(p => p.InboundPutawayCompletedCount);
        var returnsInspected = prodRecords.Sum(p => p.ReturnsInspectedCount);
        var totalPickHours = prodRecords.Sum(p => p.TotalPickHours);
        var totalLaborHours = prodRecords.Sum(p => p.TotalLaborHours);

        var uph = totalPickHours > 0 ? Math.Round((decimal)unitsPicked / totalPickHours, 2) : 0m;
        var totalCycleOrders = prodRecords.Sum(p => p.TotalCycleTimeOrdersCount);
        var totalCycleHours = prodRecords.Sum(p => p.TotalCycleTimeHoursSum);
        var avgCycle = totalCycleOrders > 0 ? Math.Round(totalCycleHours / totalCycleOrders, 2) : 0m;

        var eligibleCutoff = prodRecords.Sum(p => p.EligibleOrdersCutoffCount);
        var sameDayDispatched = prodRecords.Sum(p => p.SameDayDispatchedCutoffCount);
        var sda = eligibleCutoff > 0 ? Math.Round((decimal)sameDayDispatched / eligibleCutoff * 100m, 2) : 0m;

        // 2. Commercial profitability today (P755-F05-R01 & P757-F01: strictly Staff + ProfitabilityView;
        //    prefer canonical currency-partitioned rows; NEVER expose buy-side cost/margin to unauthorized callers
        //    or sum raw incomparable currencies into TotalBilledRevenue / NetFreightMargin!)
        var canViewProfitability = authorizedScope != null
            ? (authorizedScope.IsSuperAdmin || (authorizedScope.UserType == UserType.Staff && authorizedScope.Permissions.Contains(Permissions.Analytics.ProfitabilityView)))
            : (_currentUser.IsSuperAdmin || _currentUser.IsStaff);

        decimal totalBilledRevenue = 0m;
        decimal netFreightMargin = 0m;
        string financialValuationStatus = "Restricted";
        string? financialCurrencyCode = null;
        decimal? authoritativeBilledRevenueToday = null;
        decimal? authoritativeNetFreightMarginToday = null;
        var financialCurrencyPartitions = new List<ControlTowerCurrencyFinancialSummaryDto>();

        if (canViewProfitability)
        {
            var canonicalPartQuery = _dbContext.DailyClientProfitabilityPartitions
                .AsNoTracking()
                .Where(p => p.DateUtc == date);
            if (facilityId.HasValue)
            {
                canonicalPartQuery = canonicalPartQuery.Where(p => p.FacilityId == facilityId.Value);
            }
            else if (clientAuthorizedFacilities != null)
            {
                canonicalPartQuery = canonicalPartQuery.Where(p => clientAuthorizedFacilities.Contains(p.FacilityId));
            }
            var scopedProfitClientId = authorizedScope?.ClientId
                ?? (!_currentUser.IsStaff && !_currentUser.IsSuperAdmin ? _currentUser.TenantId : null);
            if (scopedProfitClientId.HasValue)
            {
                canonicalPartQuery = canonicalPartQuery.Where(p => p.ClientId == scopedProfitClientId.Value);
            }

            var canonicalPartsToday = await canonicalPartQuery.ToListAsync(cancellationToken);

            if (canonicalPartsToday.Count > 0)
            {
                foreach (var g in canonicalPartsToday
                    .GroupBy(p => p.CurrencyCode, StringComparer.OrdinalIgnoreCase)
                    .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
                {
                    var items = g.ToList();
                    var curr = items[0].CurrencyCode;
                    var netRev = items.Sum(p => p.NetOperatingRevenue);
                    var freightRev = items.Sum(p => p.FreightRevenue);
                    var carrierCost = items.Sum(p => p.DirectTransportationCost);
                    var hasFreightEvidence = freightRev != 0m || carrierCost != 0m;
                    decimal? authFreightMargin = hasFreightEvidence ? freightRev - carrierCost : null;
                    var hasCompleteCost = items.All(p => p.HasAuthoritativeCostEvidence && p.AuthoritativeContribution.HasValue);
                    var hasAnyRev = items.Any(p => p.HasRevenueEvidence);
                    var isContribAvail = hasAnyRev && hasCompleteCost;
                    decimal? authContrib = isContribAvail ? items.Sum(p => p.AuthoritativeContribution!.Value) : null;
                    var status = !hasAnyRev
                        ? "UnavailableNoRevenue"
                        : !items.Any(p => p.HasAuthoritativeCostEvidence)
                            ? "IncompleteNoCostEvidence"
                            : !hasCompleteCost
                                ? "IncompletePartialCostCoverage"
                                : netRev < 0m
                                    ? "NegativeNetRevenue"
                                    : "PartialContribution";

                    financialCurrencyPartitions.Add(new ControlTowerCurrencyFinancialSummaryDto
                    {
                        CurrencyCode = curr,
                        NetOperatingRevenue = netRev,
                        FreightRevenue = freightRev,
                        DirectTransportationCost = carrierCost,
                        AuthoritativeFreightMargin = authFreightMargin,
                        AuthoritativeContribution = authContrib,
                        IsContributionAvailable = isContribAvail,
                        ValuationCompletenessStatus = status,
                        DataSourceBasis = "CanonicalPartition"
                    });
                }

                if (financialCurrencyPartitions.Count == 1)
                {
                    var single = financialCurrencyPartitions[0];
                    financialValuationStatus = "AvailableSingleCurrency";
                    financialCurrencyCode = single.CurrencyCode;
                    totalBilledRevenue = single.NetOperatingRevenue;
                    authoritativeBilledRevenueToday = single.NetOperatingRevenue;
                    netFreightMargin = single.AuthoritativeFreightMargin ?? 0m;
                    authoritativeNetFreightMarginToday = single.AuthoritativeFreightMargin;
                }
                else
                {
                    // P755-F05-R01-T01: Mixed currencies cannot be summed raw into a single scalar Control Tower total.
                    // Expose UnavailableMixedCurrency with null authoritative totals + native currency partitions!
                    financialValuationStatus = "UnavailableMixedCurrency";
                    financialCurrencyCode = null;
                    totalBilledRevenue = 0m;
                    netFreightMargin = 0m;
                    authoritativeBilledRevenueToday = null;
                    authoritativeNetFreightMarginToday = null;
                }
            }
            else
            {
                var clientQuery = _dbContext.DailyClientProfitabilitySummaries
                    .AsNoTracking()
                    .Where(c => c.DateUtc == date && c.TimeGrain == TimeGrain.Daily && c.FacilityId == null);

                if (scopedProfitClientId.HasValue)
                {
                    clientQuery = clientQuery.Where(c => c.ClientId == scopedProfitClientId.Value);
                }

                var clientRecords = await clientQuery.ToListAsync(cancellationToken);
                if (clientRecords.Count == 0)
                {
                    financialValuationStatus = "NoData";
                    totalBilledRevenue = 0m;
                    netFreightMargin = 0m;
                }
                else
                {
                    foreach (var g in clientRecords
                        .GroupBy(c => string.IsNullOrWhiteSpace(c.Currency) ? "UNKNOWN" : c.Currency.Trim().ToUpperInvariant(), StringComparer.OrdinalIgnoreCase)
                        .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
                    {
                        var items = g.ToList();
                        var netRev = items.Sum(c => c.TotalBilledRevenue);
                        var freightRev = items.Sum(c => c.BilledFreightRevenue);
                        var carrierCost = items.Sum(c => c.CarrierFreightCost);
                        var hasFreightEv = freightRev != 0m || carrierCost != 0m;
                        financialCurrencyPartitions.Add(new ControlTowerCurrencyFinancialSummaryDto
                        {
                            CurrencyCode = g.Key,
                            NetOperatingRevenue = netRev,
                            FreightRevenue = freightRev,
                            DirectTransportationCost = carrierCost,
                            AuthoritativeFreightMargin = hasFreightEv ? items.Sum(c => c.NetFreightMargin) : null,
                            AuthoritativeContribution = items.Sum(c => c.NetCommercialMargin),
                            IsContributionAvailable = true,
                            ValuationCompletenessStatus = "LegacySummaryEstimate",
                            DataSourceBasis = "LegacySummary"
                        });
                    }

                    if (financialCurrencyPartitions.Count == 1)
                    {
                        var single = financialCurrencyPartitions[0];
                        financialValuationStatus = "LegacySingleCurrency";
                        financialCurrencyCode = single.CurrencyCode;
                        totalBilledRevenue = single.NetOperatingRevenue;
                        authoritativeBilledRevenueToday = single.NetOperatingRevenue;
                        netFreightMargin = single.AuthoritativeFreightMargin ?? 0m;
                        authoritativeNetFreightMarginToday = single.AuthoritativeFreightMargin;
                    }
                    else
                    {
                        financialValuationStatus = "UnavailableMixedCurrency";
                        financialCurrencyCode = null;
                        totalBilledRevenue = 0m;
                        netFreightMargin = 0m;
                        authoritativeBilledRevenueToday = null;
                        authoritativeNetFreightMarginToday = null;
                    }
                }
            }
        }

        // 3. Carrier performance today
        var carrierQuery = _dbContext.DailyCarrierPerformanceRecords
            .AsNoTracking()
            .Where(r => r.DateUtc == date && r.TimeGrain == TimeGrain.Daily);

        if (facilityId.HasValue)
        {
            carrierQuery = carrierQuery.Where(r => r.FacilityId == facilityId.Value);
        }
        else if (clientAuthorizedFacilities != null)
        {
            carrierQuery = carrierQuery.Where(r => clientAuthorizedFacilities.Contains(r.FacilityId));
        }

        var carrierRecords = await carrierQuery.ToListAsync(cancellationToken);
        var delivered = carrierRecords.Sum(r => r.DeliveredShipmentsCount);
        var onTime = carrierRecords.Sum(r => r.OnTimeDeliveredCount);
        var exceptions = carrierRecords.Sum(r => r.DeliveryExceptionsCount);
        var otd = delivered > 0 ? Math.Round((decimal)onTime / delivered * 100m, 2) : 0m;

        // 4. Inventory capacity latest snapshot
        var invQuery = _dbContext.DailyInventoryUtilizationSnapshots
            .AsNoTracking()
            .Where(i => i.DateUtc == date && i.TimeGrain == TimeGrain.Daily && i.ClientId == null);

        if (facilityId.HasValue)
        {
            invQuery = invQuery.Where(i => i.FacilityId == facilityId.Value);
        }
        else if (clientAuthorizedFacilities != null)
        {
            invQuery = invQuery.Where(i => clientAuthorizedFacilities.Contains(i.FacilityId));
        }

        var invRecords = await invQuery.ToListAsync(cancellationToken);
        var totalLoc = invRecords.Sum(i => i.TotalStorageLocations);
        var occLoc = invRecords.Sum(i => i.OccupiedStorageLocations);
        var palletOccupancy = totalLoc > 0 ? Math.Round((decimal)occLoc / totalLoc * 100m, 2) : 0m;

        var totalCbm = invRecords.Sum(i => i.TotalCapacityCubicMeters);
        var occCbm = invRecords.Sum(i => i.OccupiedCubicMeters);
        var cubeFill = totalCbm > 0 ? Math.Round(occCbm / totalCbm * 100m, 2) : 0m;

        var isClientSummaryCaller = authorizedScope != null
            ? authorizedScope.UserType == UserType.Client
            : (!_currentUser.IsStaff && !_currentUser.IsSuperAdmin);
        var summaryTimezone = facilityId.HasValue ? await GetFacilityTimezoneAsync(facilityId.Value, cancellationToken) : "UTC";
        var (summaryLocalDate, summaryLocalStartUtc, _) = ComputeLocalDayWindowUtc(summaryTimezone, refNow);

        return new ControlTowerSummaryDto
        {
            FacilityId = facilityId,
            AsOfUtc = refNow,
            FacilityTimezone = summaryTimezone,
            FacilityLocalDate = summaryLocalDate,
            HasProductivityEvidence = prodRecords.Count > 0,
            ProductivityEvidenceStatus = prodRecords.Count > 0 ? "AuthoritativeProjection" : "NoProductivitySnapshotYet",
            HasCarrierEvidence = carrierRecords.Count > 0,
            HasCapacityEvidence = invRecords.Count > 0,
            IsWorkforceTelemetryRedacted = isClientSummaryCaller,
            TelemetryScopeBasis = isClientSummaryCaller
                ? "FacilityWideShared_WorkforceAndFinancialRedacted"
                : authorizedScope?.ClientId.HasValue == true
                    ? "FacilityWideSharedOperational_ClientScopedFinancial"
                    : "FacilityOperational",
            ProjectionReportingWindowBasis = summaryLocalStartUtc.Minute != 0
                ? "UtcDailyProjectionBucket_FractionalTimezoneOffset"
                : "UtcDailyProjectionBucket",
            OrdersReceivedToday = ordersReceived,
            OrdersDispatchedToday = ordersDispatched,
            PackagesDispatchedToday = packagesDispatched,
            UnitsPickedToday = unitsPicked,
            CartonsPackedToday = cartonsPacked,
            InboundPalletsReceivedToday = inboundPallets,
            PutawayCompletedToday = putawayCompleted,
            ReturnsInspectedToday = returnsInspected,
            UnitsPerLaborHourToday = isClientSummaryCaller ? 0m : uph,
            AverageFulfillmentCycleTimeHours = avgCycle,
            SameDayDispatchAdherencePercent = sda,
            TotalBilledRevenueToday = totalBilledRevenue,
            NetFreightMarginToday = netFreightMargin,
            FinancialValuationStatus = financialValuationStatus,
            FinancialCurrencyCode = financialCurrencyCode,
            AuthoritativeBilledRevenueToday = authoritativeBilledRevenueToday,
            AuthoritativeNetFreightMarginToday = authoritativeNetFreightMarginToday,
            FinancialCurrencyPartitions = financialCurrencyPartitions,
            OnTimeDeliveryRatePercent = otd,
            ActiveDeliveryExceptionsCount = exceptions,
            PalletPositionOccupancyPercent = palletOccupancy,
            VolumetricCubeFillPercent = cubeFill
        };
    }

    #region Phase 6.2 Workforce, Labor & Productivity Queries

    private bool CanViewWorkforceCosts(Warehouse3PL.Application.Common.Security.AuthorizedAnalyticsScope? authorizedScope)
    {
        if (authorizedScope != null)
        {
            return authorizedScope.IsSuperAdmin ||
                   authorizedScope.Permissions.Contains(Permissions.Analytics.WorkforceCostView);
        }

        return _currentUser.IsSuperAdmin || _currentUser.HasPermission(Permissions.Analytics.WorkforceCostView);
    }

    /// <summary>
    /// Phase 7.5.3 (P753-F02-R01 &amp; P753-F04): Computes schedule-compatible utilization using strict positive
    /// HasAuthoritativeSchedule == true rows as denominators while including productive minutes from matching
    /// OvernightContinuationSplit rows whose owning shift is present in the same aggregation set.
    /// </summary>
    private static (bool IsUtilAvailable, decimal UtilPercent, int ScheduledRowCount) ComputeCompatibleUtilization(
        IEnumerable<DailyWorkerProductivitySummary> rows)
    {
        var list = rows as IReadOnlyList<DailyWorkerProductivitySummary> ?? rows.ToList();
        var schedRows = list
            .Where(s => s.HasAuthoritativeSchedule == true &&
                        Math.Max(0m, s.TotalShiftMinutes - Math.Max(s.ScheduledBreakMinutes, s.ObservedBreakMinutes ?? 0m)) > 0m)
            .ToList();

        if (schedRows.Count == 0)
            return (false, 0m, 0);

        var availMins = schedRows.Sum(s =>
        {
            var effBreak = Math.Max(s.ScheduledBreakMinutes, s.ObservedBreakMinutes ?? 0m);
            return Math.Max(0m, s.TotalShiftMinutes - effBreak);
        });
        if (availMins <= 0m)
            return (false, 0m, schedRows.Count);

        var ownedShiftKeys = schedRows
            .Where(s => !string.IsNullOrWhiteSpace(s.FacilityLocalDate))
            .Select(s => (s.WorkerUserId, s.FacilityLocalDate!))
            .ToHashSet();

        var productiveMins = schedRows.Sum(s => s.ProductiveWorkMinutes);
        if (ownedShiftKeys.Count > 0)
        {
            productiveMins += list
                .Where(s => s.HasAuthoritativeSchedule != true &&
                            string.Equals(s.ShiftMinutesSource, "OvernightContinuationSplit", StringComparison.OrdinalIgnoreCase) &&
                            !string.IsNullOrWhiteSpace(s.FacilityLocalDate) &&
                            ownedShiftKeys.Contains((s.WorkerUserId, s.FacilityLocalDate!)))
                .Sum(s => s.ProductiveWorkMinutes);
        }

        return (true, Math.Round((productiveMins / availMins) * 100m, 2), schedRows.Count);
    }

    private (Guid? SingleFacilityId, IReadOnlyList<Guid>? AllowedFacilities) ResolveWorkforceFacilityFilter(
        Warehouse3PL.Application.Common.Security.AuthorizedAnalyticsScope? authorizedScope)
    {
        if (authorizedScope != null)
        {
            if (authorizedScope.AuthorizedFacilities != null)
                return (null, authorizedScope.AuthorizedFacilities);
            if (authorizedScope.FacilityId.HasValue)
                return (authorizedScope.FacilityId.Value, null);
            return (null, null);
        }

        if (_currentUser.IsSuperAdmin ||
            (_currentUser.IsStaff && (_currentUser.HasPermission(Permissions.Analytics.MultiFacilityView) || _currentUser.HasPermission("Analytics:CrossFacility"))))
        {
            return (null, null);
        }

        return (_currentUser.FacilityId, null);
    }

    public async Task<IReadOnlyList<WorkerProductivityDto>> GetWorkerProductivityAsync(
        Guid workerUserId,
        DateTime startDateUtc,
        DateTime endDateUtc,
        Guid? requestingUserId = null,
        bool hasElevatedWorkforceAccess = false,
        CancellationToken cancellationToken = default,
        Warehouse3PL.Application.Common.Security.AuthorizedAnalyticsScope? authorizedScope = null)
    {
        ValidateWorkforcePrivacy(workerUserId, requestingUserId, hasElevatedWorkforceAccess, authorizedScope: authorizedScope);

        var start = DateTime.SpecifyKind(startDateUtc.Date, DateTimeKind.Utc);
        var end = DateTime.SpecifyKind(endDateUtc.Date, DateTimeKind.Utc);
        var (singleFacilityId, allowedFacilities) = ResolveWorkforceFacilityFilter(authorizedScope);

        var query = _dbContext.DailyWorkerProductivitySummaries
            .AsNoTracking()
            .Where(s => s.WorkerUserId == workerUserId && s.DateUtc >= start && s.DateUtc <= end);

        if (allowedFacilities != null)
            query = query.Where(s => allowedFacilities.Contains(s.FacilityId));
        else if (singleFacilityId.HasValue)
            query = query.Where(s => s.FacilityId == singleFacilityId.Value);

        var records = await query
            .OrderBy(s => s.DateUtc)
            .ToListAsync(cancellationToken);

        var user = await _dbContext.Users.AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == workerUserId, cancellationToken);
        var workerName = user != null ? $"{user.FirstName} {user.LastName}".Trim() : $"Worker {workerUserId.ToString()[..8]}";
        var includeCosts = CanViewWorkforceCosts(authorizedScope);

        return records.Select(r =>
        {
            // P753-F04: Require POSITIVE HasAuthoritativeSchedule == true; legacy NULL rows stay unknown!
            var hasAuthSchedule = r.HasAuthoritativeSchedule == true;
            var effBreak = hasAuthSchedule ? Math.Max(r.ScheduledBreakMinutes, r.ObservedBreakMinutes ?? 0m) : r.ScheduledBreakMinutes;
            var isUtilAvailable = hasAuthSchedule && Math.Max(0m, r.TotalShiftMinutes - effBreak) > 0m;
            var hasAuthoritativeWage = !string.IsNullOrWhiteSpace(r.CurrencyCode) &&
                                       r.HourlyWageRate > 0m &&
                                       !string.Equals(r.WageProvenanceStatus, "MixedCurrencyPartitioned", StringComparison.OrdinalIgnoreCase);

            return new WorkerProductivityDto
            {
                WorkerUserId = r.WorkerUserId,
                WorkerName = workerName,
                FacilityId = r.FacilityId,
                Department = r.Department,
                DateUtc = r.DateUtc,
                TimeGrain = r.TimeGrain,
                TotalShiftMinutes = r.TotalShiftMinutes,
                ProductiveWorkMinutes = r.ProductiveWorkMinutes,
                IdleMinutes = r.IdleMinutes,
                ScheduledBreakMinutes = r.ScheduledBreakMinutes,
                TasksCompleted = r.TasksCompleted,
                UnitsCompleted = r.UnitsCompleted,
                LinesCompleted = r.LinesCompleted,
                CartonsCompleted = r.CartonsCompleted,
                PalletsCompleted = r.PalletsCompleted,
                ActualLaborHours = r.ActualLaborHours,
                StandardLaborHours = r.StandardLaborHours,
                LaborEfficiencyPercent = r.LaborEfficiencyPercent,
                LaborUtilizationPercent = isUtilAvailable ? r.LaborUtilizationPercent : 0m,
                UnitsPerHour = r.UnitsPerHour,
                LinesPerHour = r.LinesPerHour,
                CartonsPerHour = r.CartonsPerHour,
                TasksPerHour = r.TasksPerHour,
                PerformanceTier = r.PerformanceTier,
                HourlyWageRate = includeCosts && hasAuthoritativeWage ? r.HourlyWageRate : null,
                TotalLaborCost = includeCosts && hasAuthoritativeWage ? r.TotalLaborCost : null,
                LaborCostPerUnit = includeCosts && hasAuthoritativeWage ? r.LaborCostPerUnit : null,
                LaborCostPerTask = includeCosts && hasAuthoritativeWage ? r.LaborCostPerTask : null,
                CurrencyCode = includeCosts && hasAuthoritativeWage ? r.CurrencyCode : null,
                WageProvenanceStatus = includeCosts ? (r.WageProvenanceStatus ?? (r.HourlyWageRate > 0m ? "UnavailableUnknownLegacyCurrency" : "UnavailableMissingWage")) : null,
                HasAuthoritativeSchedule = hasAuthSchedule,
                IsUtilizationAvailable = isUtilAvailable,
                ShiftMinutesSource = r.ShiftMinutesSource ?? (r.HasAuthoritativeSchedule == null ? "LegacyUnknownProvenance" : "UnavailableSchedule"),
                ScheduleBasis = r.ScheduleBasis ?? (r.HasAuthoritativeSchedule == null ? "LegacyUnknownProvenance" : r.ShiftMinutesSource ?? "UnavailableSchedule"),
                EvaluationMode = r.EvaluationMode ?? (r.HasAuthoritativeSchedule == null ? "LegacyUnknown" : "EventTimeAuthoritative"),
                HasAuthoritativeBreakConfig = r.HasAuthoritativeBreakConfig,
                IsOvernightShift = r.IsOvernightShift,
                FacilityLocalDate = r.FacilityLocalDate,
                FacilityTimezone = r.FacilityTimezone,
                IsWorkingDay = r.IsWorkingDay,
                CalendarStatus = r.CalendarStatus,
                ObservedBreakMinutes = r.ObservedBreakMinutes,
                OvertimeMinutes = hasAuthSchedule ? r.OvertimeMinutes : null,
                UnobservedMinutes = hasAuthSchedule ? r.UnobservedMinutes : null,
                LastCalculatedAtUtc = r.LastCalculatedAtUtc ?? r.UpdatedAt ?? r.CreatedAt
            };
        }).ToList();
    }

    public async Task<FacilityWorkforceSummaryDto> GetFacilityWorkforceSummaryAsync(
        Guid facilityId,
        DateTime dateUtc,
        CancellationToken cancellationToken = default,
        Warehouse3PL.Application.Common.Security.AuthorizedAnalyticsScope? authorizedScope = null)
    {
        if (authorizedScope != null)
        {
            if (authorizedScope.UserType != UserType.Staff)
                throw new ForbiddenException("Only warehouse Staff may access facility workforce analytics.");
            if (authorizedScope.AuthorizedFacilities != null && !authorizedScope.AuthorizedFacilities.Contains(facilityId))
                throw new ForbiddenException($"Caller is not authorized to access workforce summary for facility {facilityId}.");
        }
        else
        {
            ValidateFacilityAccess(facilityId);
            ValidateInternalStaffOnly();
        }

        var date = DateTime.SpecifyKind(dateUtc.Date, DateTimeKind.Utc);
        var scheduleContext = await WorkforceScheduleContextResolver.ResolveAsync(
            _dbContext, facilityId, date, null, null, null, cancellationToken);

        var summaries = await _dbContext.DailyWorkerProductivitySummaries
            .AsNoTracking()
            .Where(s => s.FacilityId == facilityId && s.DateUtc == date)
            .ToListAsync(cancellationToken);

        var includeCosts = CanViewWorkforceCosts(authorizedScope);
        var activeWorkers = summaries.Select(s => s.WorkerUserId).Distinct().Count();
        var totalProdHours = summaries.Sum(s => s.ActualLaborHours);
        var totalStdHours = summaries.Sum(s => s.StandardLaborHours);
        var totalIdleMins = summaries.Sum(s => s.IdleMinutes);

        var totalTasks = summaries.Sum(s => s.TasksCompleted);
        var totalUnits = summaries.Sum(s => s.UnitsCompleted);
        var totalLines = summaries.Sum(s => s.LinesCompleted);
        var totalCartons = summaries.Sum(s => s.CartonsCompleted);

        var blendedEfficiency = totalProdHours > 0m ? Math.Round((totalStdHours / totalProdHours) * 100m, 2) : 0m;

        // P753-F04 + P753-F02-R01: Strict positive HasAuthoritativeSchedule == true + compatible overnight continuation numerators
        var (isUtilAvailable, blendedUtilization, schedCount) = ComputeCompatibleUtilization(summaries);
        var scheduleCoveragePct = summaries.Count > 0 ? Math.Round(((decimal)schedCount / summaries.Count) * 100m, 2) : 0m;
        var unscheduledCount = summaries.Count - schedCount;

        var blendedUph = totalProdHours > 0m ? Math.Round(totalUnits / totalProdHours, 2) : 0m;
        var blendedLph = totalProdHours > 0m ? Math.Round(totalLines / totalProdHours, 2) : 0m;
        var blendedCph = totalProdHours > 0m ? Math.Round(totalCartons / totalProdHours, 2) : 0m;

        // Authoritative currency-partitioned labor cost aggregation (never combine different currencies)
        List<WorkforceCurrencyCostPartitionDto> currencyPartitions = [];
        decimal? authoritativeTotalCost = null;
        decimal? authoritativeAvgCostPerUnit = null;
        string? summaryCurrencyCode = null;
        string? summaryWageStatus = null;
        bool isMixedCurrency = false;

        if (includeCosts)
        {
            var costedSummaries = summaries
                .Where(s => !string.IsNullOrWhiteSpace(s.CurrencyCode) && s.HourlyWageRate > 0m)
                .ToList();
            var legacyUnpricedSummaries = summaries
                .Where(s => string.IsNullOrWhiteSpace(s.CurrencyCode) && s.HourlyWageRate > 0m)
                .ToList();

            if (costedSummaries.Count > 0)
            {
                currencyPartitions = costedSummaries
                    .GroupBy(s => s.CurrencyCode!.Trim().ToUpperInvariant())
                    .OrderBy(g => g.Key)
                    .Select(g =>
                    {
                        var partTotal = Math.Round(g.Sum(x => x.TotalLaborCost), 2);
                        var partUnits = g.Sum(x => x.UnitsCompleted);
                        var partTasks = g.Sum(x => x.TasksCompleted);
                        return new WorkforceCurrencyCostPartitionDto
                        {
                            CurrencyCode = g.Key,
                            DirectProductiveCost = partTotal,
                            IdleTimeCost = 0m,
                            TotalLaborCost = partTotal,
                            AverageCostPerTask = partTasks > 0 ? Math.Round(partTotal / partTasks, 4) : null,
                            AverageCostPerUnit = partUnits > 0 ? Math.Round(partTotal / partUnits, 4) : null,
                            CostedTaskCount = partTasks,
                            UnitsProcessed = partUnits
                        };
                    })
                    .ToList();

                if (currencyPartitions.Count == 1)
                {
                    summaryCurrencyCode = currencyPartitions[0].CurrencyCode;
                    authoritativeTotalCost = currencyPartitions[0].TotalLaborCost;
                    authoritativeAvgCostPerUnit = totalUnits > 0 ? Math.Round(authoritativeTotalCost.Value / totalUnits, 4) : null;
                    summaryWageStatus = costedSummaries.Count == summaries.Count ? "Available" : "PartialCoverage";
                }
                else
                {
                    isMixedCurrency = true;
                    summaryWageStatus = "MixedCurrencyPartitioned";
                }
            }
            else if (legacyUnpricedSummaries.Count > 0)
            {
                summaryWageStatus = "UnavailableUnknownLegacyCurrency";
            }
            else if (summaries.Count > 0)
            {
                summaryWageStatus = "UnavailableMissingWage";
            }
            else
            {
                summaryWageStatus = "NoData";
            }
        }

        var deptBreakdowns = summaries
            .GroupBy(s => s.Department)
            .Select(g =>
            {
                var dProdHours = g.Sum(s => s.ActualLaborHours);
                var dStdHours = g.Sum(s => s.StandardLaborHours);
                var (dUtilAvail, dUtilPercent, _) = ComputeCompatibleUtilization(g);
                var dUnits = g.Sum(s => s.UnitsCompleted);
                var dLines = g.Sum(s => s.LinesCompleted);
                var dCartons = g.Sum(s => s.CartonsCompleted);
                var dTasks = g.Sum(s => s.TasksCompleted);
                var dIdle = g.Sum(s => s.IdleMinutes);

                decimal? dCost = null;
                string? dCurrency = null;
                string? dWageStatus = null;
                bool dMixed = false;
                if (includeCosts)
                {
                    var dCosted = g.Where(s => !string.IsNullOrWhiteSpace(s.CurrencyCode) && s.HourlyWageRate > 0m).ToList();
                    var dCurrencies = dCosted.Select(s => s.CurrencyCode!.Trim().ToUpperInvariant()).Distinct().ToList();
                    if (dCurrencies.Count == 1)
                    {
                        dCurrency = dCurrencies[0];
                        dCost = Math.Round(dCosted.Sum(s => s.TotalLaborCost), 2);
                        dWageStatus = dCosted.Count == g.Count() ? "Available" : "PartialCoverage";
                    }
                    else if (dCurrencies.Count > 1)
                    {
                        dMixed = true;
                        dWageStatus = "MixedCurrencyPartitioned";
                    }
                    else if (g.Any(s => s.HourlyWageRate > 0m))
                    {
                        dWageStatus = "UnavailableUnknownLegacyCurrency";
                    }
                    else
                    {
                        dWageStatus = "UnavailableMissingWage";
                    }
                }

                return new DepartmentWorkforceDto
                {
                    Department = g.Key,
                    ActiveWorkersCount = g.Select(s => s.WorkerUserId).Distinct().Count(),
                    ProductiveHours = dProdHours,
                    StandardHours = dStdHours,
                    EfficiencyPercent = dProdHours > 0m ? Math.Round((dStdHours / dProdHours) * 100m, 2) : 0m,
                    UtilizationPercent = dUtilPercent,
                    IsUtilizationAvailable = dUtilAvail,
                    UnitsPerHour = dProdHours > 0m ? Math.Round(dUnits / dProdHours, 2) : 0m,
                    LinesPerHour = dProdHours > 0m ? Math.Round(dLines / dProdHours, 2) : 0m,
                    CartonsPerHour = dProdHours > 0m ? Math.Round(dCartons / dProdHours, 2) : 0m,
                    TotalIdleMinutes = dIdle,
                    TotalTasksCompleted = dTasks,
                    TotalUnitsProcessed = dUnits,
                    TotalLaborCost = dCost,
                    CurrencyCode = dCurrency,
                    WageProvenanceStatus = dWageStatus,
                    IsMixedCurrency = dMixed
                };
            })
            .OrderBy(d => d.Department)
            .ToList();

        // Evidence-backed operational bottlenecks (never fabricated)
        var bottlenecks = new List<WorkforceBottleneckDto>();
        foreach (var dept in deptBreakdowns)
        {
            if (dept.ProductiveHours > 0m && dept.EfficiencyPercent < 80m)
            {
                bottlenecks.Add(new WorkforceBottleneckDto
                {
                    Category = "LowEfficiency",
                    Department = dept.Department,
                    Severity = dept.EfficiencyPercent < 65m ? "Critical" : "Warning",
                    EvidenceSummary = $"{dept.Department} efficiency is {dept.EfficiencyPercent:F1}% ({dept.StandardHours:F2}h std vs {dept.ProductiveHours:F2}h actual).",
                    MetricValue = dept.EfficiencyPercent
                });
            }
            if (dept.TotalIdleMinutes >= 45m)
            {
                bottlenecks.Add(new WorkforceBottleneckDto
                {
                    Category = "ElevatedIdleTime",
                    Department = dept.Department,
                    Severity = dept.TotalIdleMinutes >= 90m ? "Critical" : "Warning",
                    EvidenceSummary = $"{dept.Department} recorded {dept.TotalIdleMinutes:F1} min of non-break idle intervals across {dept.ActiveWorkersCount} worker(s).",
                    MetricValue = dept.TotalIdleMinutes
                });
            }
        }

        var lastCalc = summaries.Count > 0
            ? summaries.Max(s => s.LastCalculatedAtUtc ?? s.UpdatedAt ?? s.CreatedAt)
            : (DateTime?)null;
        var isStale = lastCalc.HasValue && (DateTime.UtcNow - lastCalc.Value).TotalHours > 24.0;

        return new FacilityWorkforceSummaryDto
        {
            FacilityId = facilityId,
            DateUtc = date,
            FacilityTimezone = summaries.FirstOrDefault()?.FacilityTimezone ?? scheduleContext.FacilityTimezone,
            FacilityLocalDate = summaries.FirstOrDefault()?.FacilityLocalDate ?? scheduleContext.FacilityLocalDate,
            CountryCode = scheduleContext.CountryCode,
            IsWorkingDay = summaries.FirstOrDefault()?.IsWorkingDay ?? scheduleContext.IsWorkingDay,
            CalendarStatus = summaries.FirstOrDefault()?.CalendarStatus ?? scheduleContext.CalendarStatus,
            ShiftMinutesSource = summaries.Count > 0
                ? (summaries.Any(s => s.HasAuthoritativeSchedule == true)
                    ? summaries.First(s => s.HasAuthoritativeSchedule == true).ShiftMinutesSource
                    : summaries.All(s => s.HasAuthoritativeSchedule == null)
                        ? "LegacyUnknownProvenance"
                        : summaries.First().ShiftMinutesSource ?? "UnavailableSchedule")
                : scheduleContext.ShiftMinutesSource,
            ScheduleBasis = summaries.Count > 0
                ? (summaries.Any(s => s.HasAuthoritativeSchedule == true)
                    ? summaries.First(s => s.HasAuthoritativeSchedule == true).ScheduleBasis ?? summaries.First(s => s.HasAuthoritativeSchedule == true).ShiftMinutesSource
                    : summaries.All(s => s.HasAuthoritativeSchedule == null)
                        ? "LegacyUnknownProvenance"
                        : summaries.First().ScheduleBasis ?? summaries.First().ShiftMinutesSource ?? "UnavailableSchedule")
                : scheduleContext.ScheduleBasis,
            HasAuthoritativeSchedule = summaries.Count > 0 ? summaries.Any(s => s.HasAuthoritativeSchedule == true) : scheduleContext.HasAuthoritativeSchedule,
            IsUtilizationAvailable = isUtilAvailable,
            ScheduleCoveragePercent = scheduleCoveragePct,
            UnscheduledSummaryCount = unscheduledCount,
            LastCalculatedAtUtc = lastCalc,
            IsStale = isStale,
            ActiveWorkersCount = activeWorkers,
            TotalProductiveHours = totalProdHours,
            TotalStandardHours = totalStdHours,
            TotalIdleMinutes = totalIdleMins,
            TotalTasksCompleted = totalTasks,
            TotalUnitsProcessed = totalUnits,
            TotalLinesProcessed = totalLines,
            TotalCartonsProcessed = totalCartons,
            BlendedLaborEfficiencyPercent = blendedEfficiency,
            BlendedLaborUtilizationPercent = blendedUtilization,
            BlendedUnitsPerHour = blendedUph,
            BlendedLinesPerHour = blendedLph,
            BlendedCartonsPerHour = blendedCph,
            TotalLaborCost = authoritativeTotalCost,
            AverageCostPerUnit = authoritativeAvgCostPerUnit,
            CurrencyCode = summaryCurrencyCode,
            WageProvenanceStatus = summaryWageStatus,
            IsMixedCurrency = isMixedCurrency,
            CurrencyPartitions = currencyPartitions,
            Bottlenecks = bottlenecks,
            DepartmentBreakdowns = deptBreakdowns
        };
    }

    public async Task<IReadOnlyList<WorkerTaskExecutionLogDto>> GetWorkerTaskExecutionLogsAsync(
        Guid workerUserId,
        DateTime startDateUtc,
        DateTime endDateUtc,
        Guid? requestingUserId = null,
        bool hasElevatedWorkforceAccess = false,
        CancellationToken cancellationToken = default,
        Warehouse3PL.Application.Common.Security.AuthorizedAnalyticsScope? authorizedScope = null)
    {
        ValidateWorkforcePrivacy(workerUserId, requestingUserId, hasElevatedWorkforceAccess, authorizedScope: authorizedScope);

        var startUtc = startDateUtc.Kind == DateTimeKind.Utc ? startDateUtc : DateTime.SpecifyKind(startDateUtc, DateTimeKind.Utc);
        var endUtc = endDateUtc.Kind == DateTimeKind.Utc ? endDateUtc : DateTime.SpecifyKind(endDateUtc, DateTimeKind.Utc);

        var (singleFacilityId, allowedFacilities) = ResolveWorkforceFacilityFilter(authorizedScope);
        var query = _dbContext.WorkerTaskExecutionLogs
            .AsNoTracking()
            .Where(l => l.WorkerUserId == workerUserId && l.CompletedAtUtc >= startUtc && l.CompletedAtUtc <= endUtc);

        if (allowedFacilities != null)
            query = query.Where(l => allowedFacilities.Contains(l.FacilityId));
        else if (singleFacilityId.HasValue)
            query = query.Where(l => l.FacilityId == singleFacilityId.Value);

        var logs = await query
            .OrderByDescending(l => l.CompletedAtUtc)
            .ToListAsync(cancellationToken);

        var includeCosts = CanViewWorkforceCosts(authorizedScope);

        return logs.Select(l =>
        {
            var hasAuthWage = !string.IsNullOrWhiteSpace(l.CurrencyCode) && l.HourlyWageRate > 0m;
            return new WorkerTaskExecutionLogDto
            {
                Id = l.Id,
                TaskId = l.TaskId,
                ActivityType = l.ActivityType,
                WorkerUserId = l.WorkerUserId,
                FacilityId = l.FacilityId,
                ZoneId = l.ZoneId,
                Department = l.Department,
                UnitsProcessed = l.UnitsProcessed,
                LinesProcessed = l.LinesProcessed,
                CartonsProcessed = l.CartonsProcessed,
                PalletsProcessed = l.PalletsProcessed,
                TravelDistanceMeters = l.TravelDistanceMeters,
                StartedAtUtc = l.StartedAtUtc,
                CompletedAtUtc = l.CompletedAtUtc,
                ActualDurationSeconds = l.ActualDurationSeconds,
                StandardDurationSeconds = l.StandardDurationSeconds,
                StandardProfileId = l.StandardProfileId,
                StandardProfileVersion = l.StandardProfileVersion,
                VarianceSeconds = l.VarianceSeconds,
                EfficiencyPercent = l.EfficiencyPercent,
                Complexity = l.Complexity,
                Equipment = l.Equipment,
                HourlyWageRate = includeCosts && hasAuthWage ? l.HourlyWageRate : null,
                CalculatedLaborCost = includeCosts && hasAuthWage ? l.CalculatedLaborCost : null,
                CurrencyCode = includeCosts && hasAuthWage ? l.CurrencyCode : null,
                WageProvenanceStatus = includeCosts ? (l.WageProvenanceStatus ?? (l.HourlyWageRate > 0m ? "UnavailableUnknownLegacyCurrency" : "UnavailableMissingWage")) : null,
                StandardEvaluationSource = l.StandardEvaluationSource ?? (l.StandardProfileId.HasValue ? "ConfiguredLaborStandard" : "FallbackUnconfiguredStandard"),
                FacilityLocalDate = l.FacilityLocalDate
            };
        }).ToList();
    }

    public async Task<IReadOnlyList<WorkerIdleIntervalDto>> GetWorkerIdleIntervalsAsync(
        Guid workerUserId,
        DateTime startDateUtc,
        DateTime endDateUtc,
        Guid? requestingUserId = null,
        bool hasElevatedWorkforceAccess = false,
        CancellationToken cancellationToken = default,
        Warehouse3PL.Application.Common.Security.AuthorizedAnalyticsScope? authorizedScope = null)
    {
        ValidateWorkforcePrivacy(workerUserId, requestingUserId, hasElevatedWorkforceAccess, authorizedScope: authorizedScope);

        var startUtc = startDateUtc.Kind == DateTimeKind.Utc ? startDateUtc : DateTime.SpecifyKind(startDateUtc, DateTimeKind.Utc);
        var endUtc = endDateUtc.Kind == DateTimeKind.Utc ? endDateUtc : DateTime.SpecifyKind(endDateUtc, DateTimeKind.Utc);

        var (singleFacilityId, allowedFacilities) = ResolveWorkforceFacilityFilter(authorizedScope);
        var query = _dbContext.WorkerIdleIntervalRecords
            .AsNoTracking()
            .Where(i => i.WorkerUserId == workerUserId && i.StartedAtUtc >= startUtc && i.StartedAtUtc <= endUtc);

        if (allowedFacilities != null)
            query = query.Where(i => allowedFacilities.Contains(i.FacilityId));
        else if (singleFacilityId.HasValue)
            query = query.Where(i => i.FacilityId == singleFacilityId.Value);

        var idles = await query
            .OrderByDescending(i => i.StartedAtUtc)
            .ToListAsync(cancellationToken);

        return idles.Select(i => new WorkerIdleIntervalDto
        {
            Id = i.Id,
            WorkerUserId = i.WorkerUserId,
            FacilityId = i.FacilityId,
            Department = i.Department,
            StartedAtUtc = i.StartedAtUtc,
            EndedAtUtc = i.EndedAtUtc,
            DurationMinutes = i.DurationMinutes,
            DurationSeconds = i.DurationSeconds,
            ReasonCode = i.ReasonCode,
            SupervisorApproved = i.SupervisorApproved,
            Notes = i.Notes
        }).ToList();
    }

    public async Task<IReadOnlyList<LaborStandardProfileDto>> GetLaborStandardProfilesAsync(
        Guid? facilityId = null,
        WarehouseLaborActivityType? activityType = null,
        Guid? zoneId = null,
        CancellationToken cancellationToken = default,
        bool includeInactive = false,
        Warehouse3PL.Application.Common.Security.AuthorizedAnalyticsScope? authorizedScope = null)
    {
        if (authorizedScope != null)
        {
            if (authorizedScope.UserType != UserType.Staff)
                throw new ForbiddenException("Only warehouse Staff may access labor standards.");
        }
        else
        {
            ValidateInternalStaffOnly();
        }

        var query = _dbContext.LaborStandardProfiles.AsNoTracking().AsQueryable();
        if (!includeInactive)
        {
            query = query.Where(p => p.IsActive);
        }

        // P753-F05: Enforce SQL-side facility isolation from authoritative AuthorizedAnalyticsScope
        if (authorizedScope != null)
        {
            if (authorizedScope.AuthorizedFacilities != null)
            {
                if (facilityId.HasValue)
                {
                    if (!authorizedScope.AuthorizedFacilities.Contains(facilityId.Value))
                        throw new ForbiddenException($"Caller is not authorized to access labor standards for facility {facilityId.Value}.");
                    query = query.Where(p => p.FacilityId == facilityId.Value || p.FacilityId == null);
                }
                else
                {
                    var allowed = authorizedScope.AuthorizedFacilities;
                    query = query.Where(p => p.FacilityId == null || allowed.Contains(p.FacilityId.Value));
                }
            }
            else if (authorizedScope.FacilityId.HasValue)
            {
                var effFac = authorizedScope.FacilityId.Value;
                query = query.Where(p => p.FacilityId == effFac || p.FacilityId == null);
            }
            else if (facilityId.HasValue)
            {
                query = query.Where(p => p.FacilityId == facilityId.Value || p.FacilityId == null);
            }
        }
        else if (facilityId.HasValue)
        {
            query = query.Where(p => p.FacilityId == facilityId || p.FacilityId == null);
        }

        if (zoneId.HasValue)
        {
            query = query.Where(p => p.ZoneId == zoneId || p.ZoneId == null);
        }

        if (activityType.HasValue)
        {
            query = query.Where(p => p.ActivityType == activityType.Value);
        }

        // P753-F05: Use DB-authoritative live permissions from authorizedScope (never stale JWT!)
        var includeCosts = CanViewWorkforceCosts(authorizedScope);
        var entities = await query
            .OrderByDescending(p => p.IsActive)
            .ThenBy(p => p.ActivityType)
            .ThenBy(p => p.Department)
            .ThenByDescending(p => p.Version)
            .ToListAsync(cancellationToken);

        return entities.Select(p => new LaborStandardProfileDto
        {
            Id = p.Id,
            FacilityId = p.FacilityId,
            ZoneId = p.ZoneId,
            ZoneType = p.ZoneType,
            ActivityType = p.ActivityType,
            Department = p.Department,
            BaseSetupSeconds = p.BaseSetupSeconds,
            SecondsPerUnit = p.SecondsPerUnit,
            SecondsPerLine = p.SecondsPerLine,
            SecondsPerCarton = p.SecondsPerCarton,
            SecondsPerPallet = p.SecondsPerPallet,
            SecondsPerTravelMeter = p.SecondsPerTravelMeter,
            EquipmentFactor = p.EquipmentFactor,
            ComplexityMultiplier = p.ComplexityMultiplier,
            Version = p.Version,
            EffectiveFromUtc = p.EffectiveFromUtc,
            EffectiveToUtc = p.EffectiveToUtc,
            IsActive = p.IsActive,
            DefaultShiftMinutes = p.DefaultShiftMinutes,
            DefaultScheduledBreakMinutes = p.DefaultScheduledBreakMinutes,
            CurrencyCode = includeCosts ? p.CurrencyCode : null,
            StandardHourlyWageRate = includeCosts ? p.StandardHourlyWageRate : null,
            EconomicCostBasis = includeCosts
                ? (p.StandardHourlyWageRate.HasValue && !string.IsNullOrWhiteSpace(p.CurrencyCode)
                    ? "ConfiguredStandardWageRate"
                    : "UnavailableUnconfiguredStandardWage")
                : null
        }).ToList();
    }

    public async Task<LaborCostAnalysisDto> GetLaborCostAnalysisAsync(
        Guid facilityId,
        DateTime startDateUtc,
        DateTime endDateUtc,
        CancellationToken cancellationToken = default,
        Warehouse3PL.Application.Common.Security.AuthorizedAnalyticsScope? authorizedScope = null)
    {
        if (authorizedScope != null)
        {
            if (authorizedScope.UserType != UserType.Staff)
                throw new ForbiddenException("Only warehouse Staff may access labor cost analytics.");
            if (!CanViewWorkforceCosts(authorizedScope))
                throw new ForbiddenException("Caller does not hold analytics:workforce:cost:view permission.");
            if (authorizedScope.AuthorizedFacilities != null && !authorizedScope.AuthorizedFacilities.Contains(facilityId))
                throw new ForbiddenException($"Caller is not authorized to access labor cost analytics for facility {facilityId}.");
        }
        else
        {
            ValidateFacilityAccess(facilityId);
            ValidateLaborCostAccess(facilityId);
        }

        var startUtc = startDateUtc.Kind == DateTimeKind.Utc ? startDateUtc : DateTime.SpecifyKind(startDateUtc, DateTimeKind.Utc);
        var endUtc = endDateUtc.Kind == DateTimeKind.Utc ? endDateUtc : DateTime.SpecifyKind(endDateUtc, DateTimeKind.Utc);

        var scheduleContext = await WorkforceScheduleContextResolver.ResolveAsync(
            _dbContext, facilityId, endUtc, null, null, null, cancellationToken);

        var logs = await _dbContext.WorkerTaskExecutionLogs
            .AsNoTracking()
            .Where(l => l.FacilityId == facilityId && l.CompletedAtUtc >= startUtc && l.CompletedAtUtc <= endUtc)
            .ToListAsync(cancellationToken);

        var idles = await _dbContext.WorkerIdleIntervalRecords
            .AsNoTracking()
            .Where(i => i.FacilityId == facilityId && i.StartedAtUtc >= startUtc && i.StartedAtUtc <= endUtc)
            .ToListAsync(cancellationToken);

        // Authorized scheduled breaks are NOT idle waste
        var excludedBreakMinutes = Math.Round(idles
            .Where(i => i.ReasonCode == LaborIdleTimeReason.ScheduledBreak)
            .Sum(i => i.DurationMinutes), 2);
        var nonBreakIdles = idles
            .Where(i => i.ReasonCode != LaborIdleTimeReason.ScheduledBreak)
            .ToList();

        var totalTasks = logs.Count;
        var authoritativeLogs = logs
            .Where(l => l.HourlyWageRate > 0m && !string.IsNullOrWhiteSpace(l.CurrencyCode))
            .ToList();
        var missingWageCount = logs.Count(l => l.HourlyWageRate <= 0m);
        var unknownCurrencyCount = logs.Count(l => l.HourlyWageRate > 0m && string.IsNullOrWhiteSpace(l.CurrencyCode));
        var coveragePct = totalTasks > 0
            ? Math.Round(((decimal)authoritativeLogs.Count / totalTasks) * 100m, 2)
            : 0m;

        // P753-F03-R01: Authoritative interval-time idle costing vs strictly separated bounded worker-specific estimation.
        // - Authoritative idle cost ONLY from immutable WorkerIdleIntervalRecord (HourlyWageRate + active ISO-4217 CurrencyCode).
        // - Explicit estimated idle cost ONLY from THIS worker's authoritative costed task logs within +/- 12h of the idle interval:
        //   * Intervals spanning a wage rate or currency change between immediate bounding logs -> Ambiguous/Unavailable.
        //   * Equal-distance ties with conflicting wage rates (same or different currency) -> Ambiguous/Unavailable.
        //   * Unrelated historical/future task logs beyond +/- 12h -> Unavailable (never extrapolated).
        //   * Estimated idle cost is NEVER merged into AuthoritativeTotalLaborCost or AuthoritativeIdleTimeCost.
        const double IdleEstimationWindowHours = 12.0;
        const string IdleEstimationContract = "AuthoritativeIntervalWagePreferred;FallbackEstimatedWorkerNearestTaskWithin12h;BoundarySpanningAndEqualDistanceConflictsExcluded";

        var activeCurrencies = new HashSet<string>(
            await _dbContext.Currencies
                .AsNoTracking()
                .Where(c => c.IsActive)
                .Select(c => c.CurrencyCode)
                .ToListAsync(cancellationToken),
            StringComparer.OrdinalIgnoreCase);

        var authIdleCostByCurrency = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var authIdleCostByDeptCurrency = new Dictionary<(string Dept, string Curr), decimal>();
        var estIdleCostByCurrency = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var estIdleCostByDeptCurrency = new Dictionary<(string Dept, string Curr), decimal>();
        decimal unpricedIdleMinutes = 0m;
        int unpricedIdleCount = 0;
        decimal estimatedIdleMinutes = 0m;
        int estimatedIdleCount = 0;
        decimal ambiguousIdleMinutes = 0m;
        int ambiguousIdleCount = 0;
        int authoritativeIdleCount = 0;

        var logsByWorker = authoritativeLogs
            .GroupBy(l => l.WorkerUserId)
            .ToDictionary(g => g.Key, g => g.ToList());

        foreach (var idle in nonBreakIdles)
        {
            // Path A: Authoritative immutable interval-time wage evidence
            if (idle.HourlyWageRate.HasValue &&
                idle.HourlyWageRate.Value > 0m &&
                !string.IsNullOrWhiteSpace(idle.CurrencyCode))
            {
                var normCurr = idle.CurrencyCode.Trim().ToUpperInvariant();
                if (activeCurrencies.Count == 0 || activeCurrencies.Contains(normCurr))
                {
                    var allocatedAuthCost = Math.Round((idle.DurationMinutes / 60m) * idle.HourlyWageRate.Value, 4, MidpointRounding.AwayFromZero);
                    authIdleCostByCurrency[normCurr] = authIdleCostByCurrency.GetValueOrDefault(normCurr) + allocatedAuthCost;
                    var authDeptKey = (idle.Department, normCurr);
                    authIdleCostByDeptCurrency[authDeptKey] = authIdleCostByDeptCurrency.GetValueOrDefault(authDeptKey) + allocatedAuthCost;
                    authoritativeIdleCount++;
                    continue;
                }
            }

            // Path B: Bounded worker-specific nearest-task estimation (strictly separated from authoritative totals)
            if (!logsByWorker.TryGetValue(idle.WorkerUserId, out var workerLogs) || workerLogs.Count == 0)
            {
                unpricedIdleMinutes += idle.DurationMinutes;
                unpricedIdleCount++;
                continue;
            }

            var windowCandidates = workerLogs
                .Select(l =>
                {
                    long distTicks;
                    if (l.StartedAtUtc <= idle.EndedAtUtc && l.CompletedAtUtc >= idle.StartedAtUtc)
                    {
                        distTicks = 0L;
                    }
                    else
                    {
                        distTicks = Math.Min(
                            Math.Abs((l.CompletedAtUtc - idle.StartedAtUtc).Ticks),
                            Math.Abs((l.StartedAtUtc - idle.EndedAtUtc).Ticks));
                    }

                    return new
                    {
                        Log = l,
                        Currency = l.CurrencyCode!.Trim().ToUpperInvariant(),
                        DistanceTicks = distTicks
                    };
                })
                .Where(x => TimeSpan.FromTicks(x.DistanceTicks).TotalHours <= IdleEstimationWindowHours)
                .OrderBy(x => x.DistanceTicks)
                .ToList();

            if (windowCandidates.Count == 0)
            {
                // No task evidence within the documented +/- 12h applicability window
                unpricedIdleMinutes += idle.DurationMinutes;
                unpricedIdleCount++;
                continue;
            }

            // Boundary-spanning check: if the idle interval sits between (or overlaps) task logs with differing
            // wage rates or currencies without immutable interval-time boundary evidence, mark Ambiguous/Unavailable!
            var beforeLogs = windowCandidates.Where(x => x.Log.CompletedAtUtc <= idle.StartedAtUtc).ToList();
            var afterLogs = windowCandidates.Where(x => x.Log.StartedAtUtc >= idle.EndedAtUtc).ToList();
            var overlappingLogs = windowCandidates.Where(x => x.Log.StartedAtUtc < idle.EndedAtUtc && x.Log.CompletedAtUtc > idle.StartedAtUtc).ToList();

            var boundarySet = new HashSet<(decimal Rate, string Curr)>();
            if (overlappingLogs.Count > 0)
            {
                foreach (var ov in overlappingLogs)
                    boundarySet.Add((ov.Log.HourlyWageRate, ov.Currency));
            }
            if (beforeLogs.Count > 0 && afterLogs.Count > 0)
            {
                var latestBeforeTick = beforeLogs.Max(x => x.Log.CompletedAtUtc.Ticks);
                var earliestAfterTick = afterLogs.Min(x => x.Log.StartedAtUtc.Ticks);
                foreach (var b in beforeLogs.Where(x => x.Log.CompletedAtUtc.Ticks == latestBeforeTick))
                    boundarySet.Add((b.Log.HourlyWageRate, b.Currency));
                foreach (var a in afterLogs.Where(x => x.Log.StartedAtUtc.Ticks == earliestAfterTick))
                    boundarySet.Add((a.Log.HourlyWageRate, a.Currency));
            }

            if (boundarySet.Count > 1)
            {
                ambiguousIdleMinutes += idle.DurationMinutes;
                ambiguousIdleCount++;
                unpricedIdleMinutes += idle.DurationMinutes;
                unpricedIdleCount++;
                continue;
            }

            // Equal-distance tie check: conflicting wage rates (even in the SAME currency) OR conflicting currencies -> Ambiguous!
            var minDist = windowCandidates[0].DistanceTicks;
            var tiedWageCurrencyPairs = windowCandidates
                .Where(x => x.DistanceTicks == minDist)
                .Select(x => (x.Log.HourlyWageRate, x.Currency))
                .Distinct()
                .ToList();

            if (tiedWageCurrencyPairs.Count > 1)
            {
                ambiguousIdleMinutes += idle.DurationMinutes;
                ambiguousIdleCount++;
                unpricedIdleMinutes += idle.DurationMinutes;
                unpricedIdleCount++;
                continue;
            }

            var chosen = windowCandidates[0];
            var allocatedEstCost = Math.Round((idle.DurationMinutes / 60m) * chosen.Log.HourlyWageRate, 4, MidpointRounding.AwayFromZero);
            estIdleCostByCurrency[chosen.Currency] = estIdleCostByCurrency.GetValueOrDefault(chosen.Currency) + allocatedEstCost;
            var estDeptKey = (idle.Department, chosen.Currency);
            estIdleCostByDeptCurrency[estDeptKey] = estIdleCostByDeptCurrency.GetValueOrDefault(estDeptKey) + allocatedEstCost;
            estimatedIdleMinutes += idle.DurationMinutes;
            estimatedIdleCount++;
        }

        var idleAllocationMethod = nonBreakIdles.Count == 0
            ? "NoNonBreakIdle"
            : authoritativeIdleCount > 0 && estimatedIdleCount == 0
                ? "AuthoritativeIntervalWage"
                : authoritativeIdleCount == 0 && estimatedIdleCount > 0
                    ? "EstimatedWorkerNearestTask12h"
                    : authoritativeIdleCount > 0 && estimatedIdleCount > 0
                        ? "MixedAuthoritativeAndEstimated"
                        : "Unavailable";

        // Load referenced LaborStandardProfiles to compute configured-standard-wage cost comparison (strictly same currency!)
        var referencedProfileIds = authoritativeLogs
            .Where(l => l.StandardProfileId.HasValue)
            .Select(l => l.StandardProfileId!.Value)
            .Distinct()
            .ToList();
        var referencedProfiles = referencedProfileIds.Count > 0
            ? await _dbContext.LaborStandardProfiles
                .AsNoTracking()
                .Where(p => referencedProfileIds.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, cancellationToken)
            : new Dictionary<Guid, LaborStandardProfile>();

        // Partition strictly by authoritative event-time currency — NEVER combine NPR/USD/EUR or fabricate $20/hr
        var logsByCurrency = authoritativeLogs
            .GroupBy(l => l.CurrencyCode!.Trim().ToUpperInvariant())
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        var allPartitionCurrencies = logsByCurrency.Keys
            .Concat(authIdleCostByCurrency.Keys)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var partitions = new List<WorkforceCurrencyCostPartitionDto>();
        foreach (var curr in allPartitionCurrencies)
        {
            var groupLogs = logsByCurrency.GetValueOrDefault(curr) ?? [];
            var directCost = Math.Round(groupLogs.Sum(l => l.CalculatedLaborCost), 2);
            var stdCostAtActualWage = Math.Round(groupLogs.Sum(l => (l.StandardDurationSeconds / 3600m) * l.HourlyWageRate), 2);

            // Configured standard wage cost: ONLY when every task in this partition references a standard with a same-currency StandardHourlyWageRate
            decimal? configuredStdWageCost = null;
            decimal? stdWageRateVariance = null;
            var allHaveComparableStdWage = groupLogs.Count > 0 && groupLogs.All(l =>
                l.StandardProfileId.HasValue &&
                referencedProfiles.TryGetValue(l.StandardProfileId.Value, out var prof) &&
                prof.StandardHourlyWageRate.HasValue &&
                !string.IsNullOrWhiteSpace(prof.CurrencyCode) &&
                string.Equals(prof.CurrencyCode.Trim(), curr, StringComparison.OrdinalIgnoreCase));
            if (allHaveComparableStdWage)
            {
                configuredStdWageCost = Math.Round(groupLogs.Sum(l =>
                {
                    var prof = referencedProfiles[l.StandardProfileId!.Value];
                    return (l.StandardDurationSeconds / 3600m) * prof.StandardHourlyWageRate!.Value;
                }), 2);
                stdWageRateVariance = Math.Round(directCost - configuredStdWageCost.Value, 2);
            }

            var authIdleCost = Math.Round(authIdleCostByCurrency.GetValueOrDefault(curr), 2);
            var estIdleCost = Math.Round(estIdleCostByCurrency.GetValueOrDefault(curr), 2);
            var partAuthTotalCost = Math.Round(directCost + authIdleCost, 2);
            var partEstTotalCost = estIdleCost > 0m ? Math.Round(partAuthTotalCost + estIdleCost, 2) : (decimal?)null;
            var costVariance = Math.Round(directCost - stdCostAtActualWage, 2);

            var pickUnits = groupLogs.Where(l => l.ActivityType == WarehouseLaborActivityType.Picking).Sum(l => l.UnitsProcessed);
            var pickCost = groupLogs.Where(l => l.ActivityType == WarehouseLaborActivityType.Picking).Sum(l => l.CalculatedLaborCost);
            var packCartons = groupLogs.Where(l => l.ActivityType == WarehouseLaborActivityType.Packing).Sum(l => l.CartonsProcessed);
            var packCost = groupLogs.Where(l => l.ActivityType == WarehouseLaborActivityType.Packing).Sum(l => l.CalculatedLaborCost);
            var putawayPallets = groupLogs.Where(l => l.ActivityType == WarehouseLaborActivityType.Putaway).Sum(l => l.PalletsProcessed);
            var putawayCost = groupLogs.Where(l => l.ActivityType == WarehouseLaborActivityType.Putaway).Sum(l => l.CalculatedLaborCost);
            var totalUnits = groupLogs.Sum(l => l.UnitsProcessed);

            partitions.Add(new WorkforceCurrencyCostPartitionDto
            {
                CurrencyCode = curr,
                DirectProductiveCost = directCost,
                IdleTimeCost = authIdleCost,
                TotalLaborCost = partAuthTotalCost,
                AuthoritativeIdleTimeCost = authIdleCost,
                EstimatedIdleTimeCost = estIdleCost,
                AuthoritativeTotalLaborCost = partAuthTotalCost,
                EstimatedTotalLaborCost = partEstTotalCost,
                StandardLaborCost = stdCostAtActualWage,
                CostVariance = costVariance,
                ConfiguredStandardWageCost = configuredStdWageCost,
                StandardWageRateVariance = stdWageRateVariance,
                AverageCostPerTask = groupLogs.Count > 0 ? Math.Round(partAuthTotalCost / groupLogs.Count, 4) : null,
                AverageCostPerUnit = totalUnits > 0 ? Math.Round(partAuthTotalCost / totalUnits, 4) : null,
                AverageCostPerPickUnit = pickUnits > 0 ? Math.Round(pickCost / pickUnits, 4) : null,
                AverageCostPerPackCarton = packCartons > 0 ? Math.Round(packCost / packCartons, 4) : null,
                AverageCostPerPutawayPallet = putawayPallets > 0 ? Math.Round(putawayCost / putawayPallets, 4) : null,
                CostedTaskCount = groupLogs.Count,
                UnitsProcessed = totalUnits
            });
        }

        // Department-level labor cost breakdown separating authoritative vs estimated idle allocation
        var departmentCosts = logs
            .GroupBy(l => l.Department)
            .OrderBy(g => g.Key)
            .Select(g =>
            {
                var dAuth = g.Where(l => l.HourlyWageRate > 0m && !string.IsNullOrWhiteSpace(l.CurrencyCode)).ToList();
                var dCurrencies = dAuth.Select(l => l.CurrencyCode!.Trim().ToUpperInvariant()).Distinct().ToList();
                var dMissing = g.Count(l => l.HourlyWageRate <= 0m || string.IsNullOrWhiteSpace(l.CurrencyCode));
                if (dCurrencies.Count == 1)
                {
                    var curr = dCurrencies[0];
                    var dDirect = Math.Round(dAuth.Sum(l => l.CalculatedLaborCost), 2);
                    var dStd = Math.Round(dAuth.Sum(l => (l.StandardDurationSeconds / 3600m) * l.HourlyWageRate), 2);
                    var dAuthIdleCost = Math.Round(authIdleCostByDeptCurrency.GetValueOrDefault((g.Key, curr)), 2);
                    var dEstIdleCost = Math.Round(estIdleCostByDeptCurrency.GetValueOrDefault((g.Key, curr)), 2);
                    var dAuthTotal = Math.Round(dDirect + dAuthIdleCost, 2);
                    return new WorkforceDepartmentCostDto
                    {
                        Department = g.Key,
                        CurrencyCode = curr,
                        IsMixedCurrency = false,
                        DirectProductiveCost = dDirect,
                        IdleTimeCost = dAuthIdleCost,
                        TotalLaborCost = dAuthTotal,
                        EstimatedIdleTimeCost = dEstIdleCost,
                        EstimatedTotalLaborCost = dEstIdleCost > 0m ? Math.Round(dAuthTotal + dEstIdleCost, 2) : null,
                        StandardLaborCost = dStd,
                        CostVariance = Math.Round(dDirect - dStd, 2),
                        CostedTaskCount = dAuth.Count,
                        MissingWageTaskCount = dMissing
                    };
                }

                return new WorkforceDepartmentCostDto
                {
                    Department = g.Key,
                    CurrencyCode = null,
                    IsMixedCurrency = dCurrencies.Count > 1,
                    DirectProductiveCost = null,
                    IdleTimeCost = null,
                    TotalLaborCost = null,
                    EstimatedIdleTimeCost = null,
                    EstimatedTotalLaborCost = null,
                    StandardLaborCost = null,
                    CostVariance = null,
                    CostedTaskCount = dAuth.Count,
                    MissingWageTaskCount = dMissing
                };
            })
            .ToList();

        string valuationStatus;
        bool isMonetaryAvailable;
        bool isMixedCurrency = partitions.Count > 1;
        string? primaryCurrency = null;
        decimal? authDirect = null;
        decimal? authIdle = null;
        decimal? authTotal = null;
        decimal? estIdle = null;
        decimal? estTotal = null;
        decimal? authStd = null;
        decimal? authVariance = null;
        decimal? authCfgStdCost = null;
        decimal? authCfgStdVar = null;
        decimal? avgCostPerTask = null;
        decimal? avgCostPerUnit = null;
        decimal avgPickUnit = 0m;
        decimal avgPackCarton = 0m;
        decimal avgPutawayPallet = 0m;
        decimal? convertedTotal = null;
        string? fxSource = null;
        decimal? appliedFxRate = null;
        DateTime? fxEffDate = null;
        string? fxProvenance = null;

        if (partitions.Count == 1)
        {
            var p = partitions[0];
            primaryCurrency = p.CurrencyCode;
            isMonetaryAvailable = true;
            valuationStatus = (missingWageCount == 0 && unknownCurrencyCount == 0 && unpricedIdleCount == 0 && estimatedIdleCount == 0)
                ? "Available"
                : "PartialCoverage";
            authDirect = p.DirectProductiveCost;
            authIdle = p.AuthoritativeIdleTimeCost ?? p.IdleTimeCost;
            authTotal = p.AuthoritativeTotalLaborCost ?? p.TotalLaborCost;
            estIdle = p.EstimatedIdleTimeCost;
            estTotal = p.EstimatedTotalLaborCost;
            authStd = p.StandardLaborCost;
            authVariance = p.CostVariance;
            authCfgStdCost = p.ConfiguredStandardWageCost;
            authCfgStdVar = p.StandardWageRateVariance;
            avgCostPerTask = p.AverageCostPerTask;
            avgCostPerUnit = p.AverageCostPerUnit;
            avgPickUnit = p.AverageCostPerPickUnit ?? 0m;
            avgPackCarton = p.AverageCostPerPackCarton ?? 0m;
            avgPutawayPallet = p.AverageCostPerPutawayPallet ?? 0m;

            if (!string.IsNullOrWhiteSpace(scheduleContext.ReportingCurrencyCode) &&
                !string.Equals(scheduleContext.ReportingCurrencyCode, primaryCurrency, StringComparison.OrdinalIgnoreCase))
            {
                var (fxRate, effDate, src, fxProv) = await WorkforceScheduleContextResolver.TryResolveApprovedFxRateAsync(
                    _dbContext, primaryCurrency, scheduleContext.ReportingCurrencyCode, endUtc, cancellationToken);
                if (fxRate.HasValue)
                {
                    convertedTotal = Math.Round(p.TotalLaborCost * fxRate.Value, 2);
                    fxSource = src;
                    appliedFxRate = fxRate;
                    fxEffDate = effDate;
                    fxProvenance = fxProv;
                }
                else
                {
                    fxProvenance = $"UnavailableFxRate:{primaryCurrency}->{scheduleContext.ReportingCurrencyCode}";
                }
            }
            else if (!string.IsNullOrWhiteSpace(scheduleContext.ReportingCurrencyCode))
            {
                convertedTotal = p.TotalLaborCost;
                fxSource = "SameCurrencyIdentity";
                appliedFxRate = 1.0m;
                fxEffDate = endUtc;
                fxProvenance = "SameCurrencyIdentity";
            }
        }
        else if (partitions.Count > 1)
        {
            isMonetaryAvailable = true;
            valuationStatus = "MixedCurrencyPartitioned";
            if (!string.IsNullOrWhiteSpace(scheduleContext.ReportingCurrencyCode))
            {
                decimal runningConverted = 0m;
                var fxSources = new List<string>();
                bool allConverted = true;
                foreach (var p in partitions)
                {
                    var (fxRate, effDate, src, fxProv) = await WorkforceScheduleContextResolver.TryResolveApprovedFxRateAsync(
                        _dbContext, p.CurrencyCode, scheduleContext.ReportingCurrencyCode, endUtc, cancellationToken);
                    if (!fxRate.HasValue)
                    {
                        allConverted = false;
                        fxProvenance = $"UnavailableFxRate:{p.CurrencyCode}->{scheduleContext.ReportingCurrencyCode}";
                        break;
                    }
                    runningConverted += Math.Round(p.TotalLaborCost * fxRate.Value, 2);
                    if (fxProv != null) fxSources.Add($"{p.CurrencyCode}({fxProv})");
                    if (p.CurrencyCode != scheduleContext.ReportingCurrencyCode)
                    {
                        fxSource ??= src;
                        appliedFxRate ??= fxRate;
                        fxEffDate ??= effDate;
                    }
                }
                if (allConverted)
                {
                    convertedTotal = Math.Round(runningConverted, 2);
                    fxProvenance = string.Join("; ", fxSources);
                }
            }
        }
        else if (unknownCurrencyCount > 0)
        {
            isMonetaryAvailable = false;
            valuationStatus = "UnavailableUnknownLegacyCurrency";
        }
        else if (totalTasks > 0 || nonBreakIdles.Count > 0)
        {
            isMonetaryAvailable = false;
            valuationStatus = "UnavailableMissingWage";
        }
        else
        {
            isMonetaryAvailable = false;
            valuationStatus = "NoData";
        }

        return new LaborCostAnalysisDto
        {
            FacilityId = facilityId,
            ReportingPeriodStartUtc = startUtc,
            ReportingPeriodEndUtc = endUtc,
            FacilityTimezone = scheduleContext.FacilityTimezone,
            ReportingCurrencyCode = scheduleContext.ReportingCurrencyCode,
            CurrencyCode = primaryCurrency,
            ValuationStatus = valuationStatus,
            IsMonetaryDataAvailable = isMonetaryAvailable,
            IsMixedCurrency = isMixedCurrency,
            TotalTasksEvaluated = totalTasks,
            CostedTaskCount = authoritativeLogs.Count,
            MissingWageTaskCount = missingWageCount,
            UnknownCurrencyTaskCount = unknownCurrencyCount,
            ValuationCoveragePercent = coveragePct,
            ExcludedScheduledBreakMinutes = excludedBreakMinutes,
            UnpricedIdleMinutes = Math.Round(unpricedIdleMinutes, 2),
            UnpricedIdleIntervalCount = unpricedIdleCount,
            EstimatedIdleMinutes = Math.Round(estimatedIdleMinutes, 2),
            EstimatedIdleIntervalCount = estimatedIdleCount,
            AmbiguousIdleMinutes = Math.Round(ambiguousIdleMinutes, 2),
            AmbiguousIdleIntervalCount = ambiguousIdleCount,
            IdleCostAllocationMethod = idleAllocationMethod,
            IdleCostEstimationContract = IdleEstimationContract,
            TotalLaborCost = authTotal ?? 0m,
            DirectProductiveCost = authDirect ?? 0m,
            IdleTimeCost = authIdle ?? 0m,
            AuthoritativeTotalLaborCost = authTotal,
            AuthoritativeDirectProductiveCost = authDirect,
            AuthoritativeIdleTimeCost = authIdle,
            EstimatedIdleTimeCost = estIdle,
            EstimatedTotalLaborCost = estTotal,
            StandardLaborCost = authStd,
            CostVariance = authVariance,
            ConfiguredStandardWageCost = authCfgStdCost,
            StandardWageRateVariance = authCfgStdVar,
            AverageCostPerTask = avgCostPerTask,
            AverageCostPerUnit = avgCostPerUnit,
            ConvertedTotalLaborCost = convertedTotal,
            FxRateSource = fxSource,
            AppliedFxRate = appliedFxRate,
            FxRateEffectiveDateUtc = fxEffDate,
            FxRateProvenance = fxProvenance,
            AverageCostPerPickUnit = avgPickUnit,
            AverageCostPerPackCarton = avgPackCarton,
            AverageCostPerPutawayPallet = avgPutawayPallet,
            CurrencyPartitions = partitions,
            DepartmentCosts = departmentCosts
        };
    }

    public async Task<IReadOnlyList<FacilityWorkerRosterItemDto>> GetFacilityWorkersAsync(
        Guid facilityId,
        DateTime startDateUtc,
        DateTime endDateUtc,
        string? department = null,
        CancellationToken cancellationToken = default,
        Warehouse3PL.Application.Common.Security.AuthorizedAnalyticsScope? authorizedScope = null)
    {
        if (authorizedScope != null)
        {
            if (authorizedScope.UserType != UserType.Staff)
                throw new ForbiddenException("Only warehouse Staff may access facility worker rosters.");
            if (authorizedScope.AuthorizedFacilities != null && !authorizedScope.AuthorizedFacilities.Contains(facilityId))
                throw new ForbiddenException($"Caller is not authorized to access workforce roster for facility {facilityId}.");
        }
        else
        {
            ValidateFacilityAccess(facilityId);
            ValidateInternalStaffOnly();
        }

        var start = DateTime.SpecifyKind(startDateUtc.Date, DateTimeKind.Utc);
        var end = DateTime.SpecifyKind(endDateUtc.Date, DateTimeKind.Utc);

        var query = _dbContext.DailyWorkerProductivitySummaries
            .AsNoTracking()
            .Where(s => s.FacilityId == facilityId && s.DateUtc >= start && s.DateUtc <= end);

        if (!string.IsNullOrWhiteSpace(department))
        {
            var dept = department.Trim();
            query = query.Where(s => s.Department == dept);
        }

        var summaries = await query.ToListAsync(cancellationToken);
        if (summaries.Count == 0)
            return [];

        var workerIds = summaries.Select(s => s.WorkerUserId).Distinct().ToList();
        var users = await _dbContext.Users
            .AsNoTracking()
            .Where(u => workerIds.Contains(u.Id))
            .Select(u => new { u.Id, u.FirstName, u.LastName })
            .ToDictionaryAsync(u => u.Id, u => $"{u.FirstName} {u.LastName}".Trim(), cancellationToken);

        var includeCosts = CanViewWorkforceCosts(authorizedScope);

        return summaries
            .GroupBy(s => s.WorkerUserId)
            .Select(g =>
            {
                var actualHours = g.Sum(s => s.ActualLaborHours);
                var stdHours = g.Sum(s => s.StandardLaborHours);
                var eff = actualHours > 0m ? Math.Round((stdHours / actualHours) * 100m, 2) : 0m;
                var units = g.Sum(s => s.UnitsCompleted);
                var tasks = g.Sum(s => s.TasksCompleted);
                var idle = g.Sum(s => s.IdleMinutes);

                // P753-F04 + P753-F02-R01: Strict positive HasAuthoritativeSchedule == true + compatible overnight continuation numerators
                var (utilAvail, util, _) = ComputeCompatibleUtilization(g);

                var tier = eff >= 120m ? LaborPerformanceTier.Exceptional
                    : eff >= 95m ? LaborPerformanceTier.Standard
                    : eff >= 80m ? LaborPerformanceTier.Developing
                    : LaborPerformanceTier.Underperforming;

                decimal? workerCost = null;
                string? workerCurrency = null;
                string? wageStatus = null;
                if (includeCosts)
                {
                    var costed = g.Where(s => !string.IsNullOrWhiteSpace(s.CurrencyCode) && s.HourlyWageRate > 0m).ToList();
                    var currencies = costed.Select(s => s.CurrencyCode!.Trim().ToUpperInvariant()).Distinct().ToList();
                    if (currencies.Count == 1)
                    {
                        workerCurrency = currencies[0];
                        workerCost = Math.Round(costed.Sum(s => s.TotalLaborCost), 2);
                        wageStatus = costed.Count == g.Count() ? "Available" : "PartialCoverage";
                    }
                    else if (currencies.Count > 1)
                    {
                        wageStatus = "MixedCurrencyPartitioned";
                    }
                    else if (g.Any(s => s.HourlyWageRate > 0m))
                    {
                        wageStatus = "UnavailableUnknownLegacyCurrency";
                    }
                    else
                    {
                        wageStatus = "UnavailableMissingWage";
                    }
                }

                return new FacilityWorkerRosterItemDto
                {
                    WorkerUserId = g.Key,
                    WorkerName = users.TryGetValue(g.Key, out var name) && !string.IsNullOrWhiteSpace(name) ? name : $"Worker {g.Key.ToString()[..8]}",
                    FacilityId = facilityId,
                    Department = g.OrderByDescending(x => x.DateUtc).First().Department,
                    DaysActive = g.Select(x => x.DateUtc.Date).Distinct().Count(),
                    TasksCompleted = tasks,
                    UnitsCompleted = units,
                    ActualLaborHours = actualHours,
                    StandardLaborHours = stdHours,
                    EfficiencyPercent = eff,
                    UtilizationPercent = util,
                    IsUtilizationAvailable = utilAvail,
                    UnitsPerHour = actualHours > 0m ? Math.Round(units / actualHours, 2) : 0m,
                    TasksPerHour = actualHours > 0m ? Math.Round(tasks / actualHours, 2) : 0m,
                    IdleMinutes = idle,
                    PerformanceTier = tier,
                    TotalLaborCost = workerCost,
                    CurrencyCode = workerCurrency,
                    WageProvenanceStatus = wageStatus,
                    LastCalculatedAtUtc = g.Max(x => x.LastCalculatedAtUtc ?? x.UpdatedAt ?? x.CreatedAt)
                };
            })
            .OrderByDescending(w => w.EfficiencyPercent)
            .ThenBy(w => w.WorkerName)
            .ToList();
    }

    public async Task<IReadOnlyList<WorkforceDailyTrendPointDto>> GetFacilityWorkforceTrendsAsync(
        Guid facilityId,
        DateTime startDateUtc,
        DateTime endDateUtc,
        CancellationToken cancellationToken = default,
        Warehouse3PL.Application.Common.Security.AuthorizedAnalyticsScope? authorizedScope = null)
    {
        if (authorizedScope != null)
        {
            if (authorizedScope.UserType != UserType.Staff)
                throw new ForbiddenException("Only warehouse Staff may access workforce trends.");
            if (authorizedScope.AuthorizedFacilities != null && !authorizedScope.AuthorizedFacilities.Contains(facilityId))
                throw new ForbiddenException($"Caller is not authorized to access workforce trends for facility {facilityId}.");
        }
        else
        {
            ValidateFacilityAccess(facilityId);
            ValidateInternalStaffOnly();
        }

        var start = DateTime.SpecifyKind(startDateUtc.Date, DateTimeKind.Utc);
        var end = DateTime.SpecifyKind(endDateUtc.Date, DateTimeKind.Utc);

        var summaries = await _dbContext.DailyWorkerProductivitySummaries
            .AsNoTracking()
            .Where(s => s.FacilityId == facilityId && s.DateUtc >= start && s.DateUtc <= end)
            .OrderBy(s => s.DateUtc)
            .ToListAsync(cancellationToken);

        var includeCosts = CanViewWorkforceCosts(authorizedScope);

        return summaries
            .GroupBy(s => s.DateUtc.Date)
            .OrderBy(g => g.Key)
            .Select(g =>
            {
                var prodHours = g.Sum(x => x.ActualLaborHours);
                var stdHours = g.Sum(x => x.StandardLaborHours);
                var schedRows = g.Where(x => x.HasAuthoritativeSchedule != false && Math.Max(0m, x.TotalShiftMinutes - x.ScheduledBreakMinutes) > 0m).ToList();
                var availMins = schedRows.Sum(x =>
                {
                    var effBreak = x.HasAuthoritativeSchedule == true
                        ? Math.Max(x.ScheduledBreakMinutes, x.ObservedBreakMinutes ?? 0m)
                        : x.ScheduledBreakMinutes;
                    return Math.Max(0m, x.TotalShiftMinutes - effBreak);
                });
                var utilAvail = schedRows.Count > 0 && availMins > 0m;

                decimal? dayCost = null;
                string? dayCurrency = null;
                if (includeCosts)
                {
                    var costed = g.Where(x => !string.IsNullOrWhiteSpace(x.CurrencyCode) && x.HourlyWageRate > 0m).ToList();
                    var currencies = costed.Select(x => x.CurrencyCode!.Trim().ToUpperInvariant()).Distinct().ToList();
                    if (currencies.Count == 1)
                    {
                        dayCurrency = currencies[0];
                        dayCost = Math.Round(costed.Sum(x => x.TotalLaborCost), 2);
                    }
                }

                return new WorkforceDailyTrendPointDto
                {
                    DateUtc = DateTime.SpecifyKind(g.Key, DateTimeKind.Utc),
                    FacilityLocalDate = g.FirstOrDefault()?.FacilityLocalDate,
                    ActiveWorkersCount = g.Select(x => x.WorkerUserId).Distinct().Count(),
                    TotalTasksCompleted = g.Sum(x => x.TasksCompleted),
                    TotalUnitsProcessed = g.Sum(x => x.UnitsCompleted),
                    ProductiveHours = prodHours,
                    StandardHours = stdHours,
                    EfficiencyPercent = prodHours > 0m ? Math.Round((stdHours / prodHours) * 100m, 2) : 0m,
                    UtilizationPercent = utilAvail ? Math.Round((schedRows.Sum(x => x.ProductiveWorkMinutes) / availMins) * 100m, 2) : 0m,
                    IsUtilizationAvailable = utilAvail,
                    TotalIdleMinutes = g.Sum(x => x.IdleMinutes),
                    IsWorkingDay = g.FirstOrDefault()?.IsWorkingDay,
                    CalendarStatus = g.FirstOrDefault()?.CalendarStatus,
                    TotalLaborCost = dayCost,
                    CurrencyCode = dayCurrency
                };
            })
            .ToList();
    }

    #endregion

    #region Phase 6.3 Inventory Health & Space Utilization Queries

    public async Task<InventoryAgingPolicyDto> GetInventoryAgingPolicyAsync(
        Guid? facilityId = null,
        Guid? clientId = null,
        CancellationToken cancellationToken = default)
    {
        if (clientId.HasValue)
        {
            ValidateTenantAccess(clientId.Value);
        }
        else if (_currentUser.TenantId.HasValue)
        {
            clientId = _currentUser.TenantId.Value;
        }

        if (facilityId.HasValue)
        {
            ValidateFacilityAccess(facilityId.Value);
        }

        var policies = await _dbContext.InventoryAgingPolicies
            .AsNoTracking()
            .Where(p => p.IsActive)
            .ToListAsync(cancellationToken);

        var matched = policies
            .Where(p => (p.FacilityId == facilityId && p.ClientId == clientId) ||
                        (p.FacilityId == null && p.ClientId == clientId) ||
                        (p.FacilityId == facilityId && p.ClientId == null) ||
                        (p.FacilityId == null && p.ClientId == null))
            .OrderBy(p => p.FacilityId.HasValue && p.ClientId.HasValue ? 0 :
                          p.ClientId.HasValue ? 1 :
                          p.FacilityId.HasValue ? 2 : 3)
            .ThenByDescending(p => p.Version)
            .FirstOrDefault();

        var policy = matched ?? InventoryAgingPolicy.Create("Platform Default Policy");

        return new InventoryAgingPolicyDto
        {
            Id = policy.Id,
            FacilityId = policy.FacilityId,
            ClientId = policy.ClientId,
            Name = policy.Name,
            SlowMovingThresholdDays = policy.SlowMovingThresholdDays,
            DormantThresholdDays = policy.DormantThresholdDays,
            DeadStockThresholdDays = policy.DeadStockThresholdDays,
            NearExpiryThresholdDays = policy.NearExpiryThresholdDays,
            CriticalExpiryThresholdDays = policy.CriticalExpiryThresholdDays,
            DefaultBasis = policy.DefaultBasis,
            Currency = policy.Currency,
            DailyHoldingCostPerCbm = policy.DailyHoldingCostPerCbm,
            DailyHoldingCostPerPallet = policy.DailyHoldingCostPerPallet,
            Version = policy.Version,
            EffectiveFromUtc = policy.EffectiveFromUtc,
            EffectiveToUtc = policy.EffectiveToUtc,
            IsActive = policy.IsActive
        };
    }

    public async Task<InventoryHealthSummaryDto> GetInventoryHealthSummaryAsync(
        Guid facilityId,
        DateTime? asOfDateUtc = null,
        Guid? clientId = null,
        CancellationToken cancellationToken = default)
    {
        ValidateFacilityAccess(facilityId);

        if (clientId.HasValue)
        {
            ValidateTenantAccess(clientId.Value);
        }
        else if (_currentUser.TenantId.HasValue)
        {
            clientId = _currentUser.TenantId.Value;
        }

        var asOf = DateTime.SpecifyKind((asOfDateUtc ?? DateTime.UtcNow).Date, DateTimeKind.Utc);

        var query = _dbContext.DailyInventoryAgingSnapshots
            .AsNoTracking()
            .Where(s => s.FacilityId == facilityId && s.SnapshotDateUtc == asOf);

        if (clientId.HasValue)
        {
            query = query.Where(s => s.ClientId == clientId.Value);
        }

        var records = await query.ToListAsync(cancellationToken);

        var totalSkus = records.Select(r => r.ItemId).Distinct().Count();
        var totalUnits = records.Sum(r => r.QuantityOnHand);
        var totalValue = records.Sum(r => r.TotalInventoryValue);
        var totalCbm = records.Sum(r => r.OccupiedCbm);
        var totalPallets = records.Sum(r => r.PalletFootprint);

        var deadStock = records.Where(r => r.IsDeadStock).ToList();
        var deadStockValue = deadStock.Sum(r => r.TotalInventoryValue);
        var deadStockRatio = totalValue > 0m ? Math.Round((deadStockValue / totalValue) * 100m, 2) : 0m;
        var deadStockSkus = deadStock.Select(r => r.ItemId).Distinct().Count();
        var deadStockUnits = deadStock.Sum(r => r.QuantityOnHand);

        var slowMoving = records.Where(r => r.IsSlowMoving).ToList();
        var slowMovingValue = slowMoving.Sum(r => r.TotalInventoryValue);
        var slowMovingSkus = slowMoving.Select(r => r.ItemId).Distinct().Count();

        var expired = records.Where(r => r.IsExpired).ToList();
        var expiredValue = expired.Sum(r => r.TotalInventoryValue);
        var expiredLots = expired.Where(r => r.LotId.HasValue).Select(r => r.LotId!.Value).Distinct().Count();

        var nearExpiry = records.Where(r => r.IsNearExpiry && !r.IsExpired).ToList();
        var nearExpiryValue = nearExpiry.Sum(r => r.TotalInventoryValue);
        var nearExpiryLots = nearExpiry.Where(r => r.LotId.HasValue).Select(r => r.LotId!.Value).Distinct().Count();

        // 6 Discrete Buckets
        var bucketSummaries = Enum.GetValues<InventoryAgingBucket>()
            .Select(b =>
            {
                var bucketRecords = records.Where(r => r.AgingBucket == b).ToList();
                var bValue = bucketRecords.Sum(r => r.TotalInventoryValue);
                var (dMin, dMax, name) = b switch
                {
                    InventoryAgingBucket.Current_0_30 => (0, (int?)30, "Current (0-30 Days)"),
                    InventoryAgingBucket.Aging_31_60 => (31, (int?)60, "Aging (31-60 Days)"),
                    InventoryAgingBucket.Aging_61_90 => (61, (int?)90, "Aging (61-90 Days)"),
                    InventoryAgingBucket.SlowMoving_91_180 => (91, (int?)180, "Slow-Moving (91-180 Days)"),
                    InventoryAgingBucket.Dormant_181_365 => (181, (int?)365, "Dormant (181-365 Days)"),
                    _ => (366, (int?)null, "Dead Stock (365+ Days)")
                };

                return new InventoryAgingBucketSummaryDto
                {
                    Bucket = b,
                    BucketName = name,
                    DaysMin = dMin,
                    DaysMax = dMax,
                    SkuCount = bucketRecords.Select(r => r.ItemId).Distinct().Count(),
                    TotalUnits = bucketRecords.Sum(r => r.QuantityOnHand),
                    TotalValue = bValue,
                    TotalOccupiedCbm = bucketRecords.Sum(r => r.OccupiedCbm),
                    PercentageOfTotalValue = totalValue > 0m ? Math.Round((bValue / totalValue) * 100m, 2) : 0m
                };
            })
            .OrderBy(b => b.Bucket)
            .ToList();

        // Holding Status Breakdown
        var holdingBreakdowns = Enum.GetValues<InventoryHoldingStatus>()
            .Select(h =>
            {
                var hRecords = records.Where(r => r.HoldingStatus == h).ToList();
                var hUnits = hRecords.Sum(r => r.QuantityOnHand);
                return new InventoryHoldingStatusBreakdownDto
                {
                    HoldingStatus = h,
                    TotalUnits = hUnits,
                    TotalValue = hRecords.Sum(r => r.TotalInventoryValue),
                    TotalOccupiedCbm = hRecords.Sum(r => r.OccupiedCbm),
                    PercentageOfTotalUnits = totalUnits > 0m ? Math.Round((hUnits / totalUnits) * 100m, 2) : 0m
                };
            })
            .OrderBy(h => h.HoldingStatus)
            .ToList();

        var facilityTz = await GetFacilityTimezoneAsync(facilityId, cancellationToken);
        var facilityLocalDate = ConvertUtcToFacilityLocalDate(asOfDateUtc ?? DateTime.UtcNow, facilityTz);

        var distinctCurrencies = records
            .Where(r => !string.IsNullOrWhiteSpace(r.Currency) && !string.Equals(r.Currency, "UNSPECIFIED", StringComparison.OrdinalIgnoreCase))
            .Select(r => r.Currency.Trim().ToUpperInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
            .ToList();
        bool isMixedCurrency = distinctCurrencies.Count > 1;
        string? effectiveCurrency = distinctCurrencies.Count == 1 ? distinctCurrencies[0] : null;
        int unpricedSkuCount = records
            .Where(r => r.UnitCost <= 0m && r.TotalInventoryValue <= 0m)
            .Select(r => r.ItemId)
            .Distinct()
            .Count();

        var currencyPartitions = records
            .GroupBy(r => string.IsNullOrWhiteSpace(r.Currency) ? "UNSPECIFIED" : r.Currency.Trim().ToUpperInvariant())
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var unpricedInGroup = g.Where(r => r.UnitCost <= 0m && r.TotalInventoryValue <= 0m).Select(r => r.ItemId).Distinct().Count();
                var pricedInGroup = g.Where(r => r.UnitCost > 0m || r.TotalInventoryValue > 0m).ToList();
                return new CurrencyValuationPartitionDto
                {
                    Currency = g.Key,
                    SkuCount = g.Select(r => r.ItemId).Distinct().Count(),
                    TotalUnits = g.Sum(r => r.QuantityOnHand),
                    TotalInventoryValue = pricedInGroup.Count > 0 ? pricedInGroup.Sum(r => r.TotalInventoryValue) : (decimal?)null,
                    DeadStockValue = pricedInGroup.Where(r => r.IsDeadStock).Sum(r => r.TotalInventoryValue),
                    SlowMovingValue = pricedInGroup.Where(r => r.IsSlowMoving).Sum(r => r.TotalInventoryValue),
                    ExpiredStockValue = pricedInGroup.Where(r => r.IsExpired).Sum(r => r.TotalInventoryValue),
                    NearExpiryStockValue = pricedInGroup.Where(r => r.IsNearExpiry && !r.IsExpired).Sum(r => r.TotalInventoryValue),
                    AccruedHoldingCost = pricedInGroup.Sum(r => r.AccruedHoldingCost),
                    CostUnavailableSkuCount = unpricedInGroup
                };
            })
            .ToList();

        string valuationStatus = isMixedCurrency
            ? "MixedCurrencyPartitioned"
            : (records.Count == 0
                ? "Unavailable"
                : (unpricedSkuCount == 0 ? "Complete" : (unpricedSkuCount >= totalSkus ? "Unavailable" : "Partial")));

        var lastCalcUtc = records.Count > 0
            ? records.Max(r => r.UpdatedAt ?? r.CreatedAt)
            : (DateTime?)null;
        bool isStale = !lastCalcUtc.HasValue || (DateTime.UtcNow - lastCalcUtc.Value).TotalHours > 24.0;

        return new InventoryHealthSummaryDto
        {
            FacilityId = facilityId,
            ClientId = clientId,
            AsOfDateUtc = asOf,
            FacilityTimezone = facilityTz,
            FacilityLocalDate = facilityLocalDate,
            LastCalculatedAtUtc = lastCalcUtc,
            IsStale = isStale,
            TotalActiveSkus = totalSkus,
            TotalUnitsOnHand = totalUnits,
            TotalInventoryValue = isMixedCurrency ? 0m : totalValue,
            AuthoritativeTotalInventoryValue = (isMixedCurrency || records.Count == 0 || unpricedSkuCount >= totalSkus) ? (decimal?)null : totalValue,
            EffectiveCurrency = effectiveCurrency,
            IsMixedCurrency = isMixedCurrency,
            CostUnavailableSkuCount = unpricedSkuCount,
            HasCompleteValuation = !isMixedCurrency && records.Count > 0 && unpricedSkuCount == 0,
            ValuationStatus = valuationStatus,
            CurrencyPartitions = currencyPartitions,
            TotalOccupiedCbm = totalCbm,
            TotalPalletFootprint = totalPallets,
            DeadStockValue = isMixedCurrency ? 0m : deadStockValue,
            DeadStockRatioPercent = isMixedCurrency ? 0m : deadStockRatio,
            DeadStockSkuCount = deadStockSkus,
            DeadStockUnitsCount = deadStockUnits,
            SlowMovingValue = isMixedCurrency ? 0m : slowMovingValue,
            SlowMovingSkuCount = slowMovingSkus,
            ExpiredStockValue = isMixedCurrency ? 0m : expiredValue,
            ExpiredLotCount = expiredLots,
            NearExpiryStockValue = isMixedCurrency ? 0m : nearExpiryValue,
            NearExpiryLotCount = nearExpiryLots,
            AgingBuckets = bucketSummaries,
            HoldingStatusBreakdown = holdingBreakdowns
        };
    }

    public async Task<IReadOnlyList<DailyInventoryAgingRecordDto>> GetDailyInventoryAgingRecordsAsync(
        Guid facilityId,
        DateTime? asOfDateUtc = null,
        Guid? clientId = null,
        InventoryAgingBucket? bucket = null,
        bool? isDeadStock = null,
        CancellationToken cancellationToken = default)
    {
        ValidateFacilityAccess(facilityId);

        if (clientId.HasValue)
        {
            ValidateTenantAccess(clientId.Value);
        }
        else if (_currentUser.TenantId.HasValue)
        {
            clientId = _currentUser.TenantId.Value;
        }

        var asOf = DateTime.SpecifyKind((asOfDateUtc ?? DateTime.UtcNow).Date, DateTimeKind.Utc);

        var query = _dbContext.DailyInventoryAgingSnapshots
            .AsNoTracking()
            .Where(s => s.FacilityId == facilityId && s.SnapshotDateUtc == asOf);

        if (clientId.HasValue)
        {
            query = query.Where(s => s.ClientId == clientId.Value);
        }

        if (bucket.HasValue)
        {
            query = query.Where(s => s.AgingBucket == bucket.Value);
        }

        if (isDeadStock.HasValue)
        {
            query = query.Where(s => s.IsDeadStock == isDeadStock.Value);
        }

        var records = await query
            .OrderByDescending(s => s.TotalInventoryValue)
            .ToListAsync(cancellationToken);

        return records.Select(s => new DailyInventoryAgingRecordDto
        {
            Id = s.Id,
            ClientId = s.ClientId,
            FacilityId = s.FacilityId,
            LocationId = s.LocationId,
            LocationCode = s.LocationCode,
            ItemId = s.ItemId,
            Sku = s.Sku,
            LotId = s.LotId,
            LotNumber = s.LotNumber,
            LpnCode = s.LpnCode,
            SnapshotDateUtc = s.SnapshotDateUtc,
            HoldingStatus = s.HoldingStatus,
            QtyAvailable = s.QtyAvailable,
            QtyAllocated = s.QtyAllocated,
            QtyReserved = s.QtyReserved,
            QtyQuarantined = s.QtyQuarantined,
            QtyDamaged = s.QtyDamaged,
            QtyOnHold = s.QtyOnHold,
            ReceiptAgeDays = s.ReceiptAgeDays,
            LastMovementAgeDays = s.LastMovementAgeDays,
            LastDemandAgeDays = s.LastDemandAgeDays,
            HasDemandHistory = s.HasDemandHistory,
            DemandInactivityDays = s.DemandInactivityDays,
            DaysUntilExpiry = s.DaysUntilExpiry,
            HoldingDurationDays = s.HoldingDurationDays,
            AgingBucket = s.AgingBucket,
            VelocityCategory = s.VelocityCategory,
            IsAged = s.IsAged,
            IsSlowMoving = s.IsSlowMoving,
            IsNonMoving = s.IsNonMoving,
            IsDormant = s.IsDormant,
            IsDeadStock = s.IsDeadStock,
            IsNearExpiry = s.IsNearExpiry,
            IsCriticalExpiry = s.IsCriticalExpiry,
            IsExpired = s.IsExpired,
            QuantityOnHand = s.QuantityOnHand,
            UnitCost = s.UnitCost,
            TotalInventoryValue = s.TotalInventoryValue,
            Currency = s.Currency,
            DailyHoldingCost = s.DailyHoldingCost,
            AccruedHoldingCost = s.AccruedHoldingCost,
            OccupiedCbm = s.OccupiedCbm,
            PalletFootprint = s.PalletFootprint,
            HasMissingDimensionsFallback = s.HasMissingDimensionsFallback,
            SourceInventoryReference = s.SourceInventoryReference
        }).ToList();
    }

    public async Task<IReadOnlyList<LotAgingRecordDto>> GetLotAgingBreakdownAsync(
        Guid facilityId,
        Guid itemId,
        DateTime? asOfDateUtc = null,
        Guid? clientId = null,
        CancellationToken cancellationToken = default)
    {
        ValidateFacilityAccess(facilityId);

        var asOf = DateTime.SpecifyKind((asOfDateUtc ?? DateTime.UtcNow).Date, DateTimeKind.Utc);
        var effectiveClientId = clientId ?? _currentUser.TenantId;
        var query = _dbContext.DailyInventoryAgingSnapshots
            .AsNoTracking()
            .Where(s => s.FacilityId == facilityId && s.ItemId == itemId && s.SnapshotDateUtc == asOf);

        if (effectiveClientId.HasValue && effectiveClientId.Value != Guid.Empty)
        {
            query = query.Where(s => s.ClientId == effectiveClientId.Value);
        }

        var records = await query
            .OrderBy(s => s.ExpirationDateUtc.HasValue ? 0 : 1)
            .ThenBy(s => s.ExpirationDateUtc)
            .ThenBy(s => s.ReceiptAgeDays)
            .ToListAsync(cancellationToken);

        return records.Select(s => new LotAgingRecordDto
        {
            LotId = s.LotId,
            LotNumber = s.LotNumber,
            LpnCode = s.LpnCode,
            ItemId = s.ItemId,
            Sku = s.Sku,
            LocationCode = s.LocationCode,
            QuantityOnHand = s.QuantityOnHand,
            HoldingStatus = s.HoldingStatus,
            QtyAvailable = s.QtyAvailable,
            QtyAllocated = s.QtyAllocated,
            QtyReserved = s.QtyReserved,
            QtyQuarantined = s.QtyQuarantined,
            QtyDamaged = s.QtyDamaged,
            QtyOnHold = s.QtyOnHold,
            ReceiptAgeDays = s.ReceiptAgeDays,
            LastMovementAgeDays = s.LastMovementAgeDays,
            LastDemandAgeDays = s.LastDemandAgeDays,
            DaysUntilExpiry = s.DaysUntilExpiry,
            HoldingDurationDays = s.HoldingDurationDays,
            AgingBucket = s.AgingBucket,
            VelocityCategory = s.VelocityCategory,
            IsAged = s.IsAged,
            IsSlowMoving = s.IsSlowMoving,
            IsNonMoving = s.IsNonMoving,
            IsDeadStock = s.IsDeadStock,
            IsExpired = s.IsExpired,
            IsNearExpiry = s.IsNearExpiry,
            UnitCost = s.UnitCost,
            TotalInventoryValue = s.TotalInventoryValue,
            Currency = s.Currency,
            AccruedHoldingCost = s.AccruedHoldingCost
        }).ToList();
    }

    public async Task<DeadStockAnalysisDto> GetDeadStockAnalysisAsync(
        Guid facilityId,
        Guid? clientId = null,
        DateTime? asOfDateUtc = null,
        CancellationToken cancellationToken = default)
    {
        ValidateFacilityAccess(facilityId);

        if (clientId.HasValue)
        {
            ValidateTenantAccess(clientId.Value);
        }
        else if (_currentUser.TenantId.HasValue)
        {
            clientId = _currentUser.TenantId.Value;
        }

        var asOf = DateTime.SpecifyKind((asOfDateUtc ?? DateTime.UtcNow).Date, DateTimeKind.Utc);

        var allRecordsQuery = _dbContext.DailyInventoryAgingSnapshots
            .AsNoTracking()
            .Where(s => s.FacilityId == facilityId && s.SnapshotDateUtc == asOf);

        if (clientId.HasValue)
        {
            allRecordsQuery = allRecordsQuery.Where(s => s.ClientId == clientId.Value);
        }

        var allRecords = await allRecordsQuery.ToListAsync(cancellationToken);
        var totalFacilityValue = allRecords.Sum(r => r.TotalInventoryValue);

        var deadRecords = allRecords.Where(r => r.IsDeadStock).ToList();
        var deadValue = deadRecords.Sum(r => r.TotalInventoryValue);
        var deadUnits = deadRecords.Sum(r => r.QuantityOnHand);
        var deadCbm = deadRecords.Sum(r => r.OccupiedCbm);
        var deadHoldingCost = deadRecords.Sum(r => r.AccruedHoldingCost);
        var deadPct = totalFacilityValue > 0m ? Math.Round((deadValue / totalFacilityValue) * 100m, 2) : 0m;

        var items = deadRecords
            .GroupBy(r => new { r.ItemId, r.Sku, r.ClientId, r.FacilityId })
            .Select(g => new DeadStockItemDto
            {
                ItemId = g.Key.ItemId,
                Sku = g.Key.Sku,
                ClientId = g.Key.ClientId,
                FacilityId = g.Key.FacilityId,
                QuantityOnHand = g.Sum(r => r.QuantityOnHand),
                TotalValue = g.Sum(r => r.TotalInventoryValue),
                ReceiptAgeDays = g.Max(r => r.ReceiptAgeDays),
                LastMovementAgeDays = g.Max(r => r.LastMovementAgeDays),
                LastDemandAgeDays = g.Max(r => r.LastDemandAgeDays),
                HasDemandHistory = g.Any(r => r.HasDemandHistory),
                DemandInactivityDays = g.Max(r => r.DemandInactivityDays),
                OccupiedCbm = g.Sum(r => r.OccupiedCbm),
                AccruedHoldingCost = g.Sum(r => r.AccruedHoldingCost),
                Currency = g.First().Currency,
                LotCount = g.Where(r => r.LotId.HasValue).Select(r => r.LotId!.Value).Distinct().Count(),
                PrimaryLocationCode = g.OrderByDescending(r => r.QuantityOnHand).First().LocationCode
            })
            .OrderByDescending(i => i.TotalValue)
            .ToList();

        var deadFacTz = await GetFacilityTimezoneAsync(facilityId, cancellationToken);
        var deadFacLocalDate = ConvertUtcToFacilityLocalDate(asOfDateUtc ?? DateTime.UtcNow, deadFacTz);
        var deadDistinctCurrencies = deadRecords
            .Where(r => !string.IsNullOrWhiteSpace(r.Currency) && !string.Equals(r.Currency, "UNSPECIFIED", StringComparison.OrdinalIgnoreCase))
            .Select(r => r.Currency.Trim().ToUpperInvariant())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
            .ToList();
        bool deadIsMixed = deadDistinctCurrencies.Count > 1;
        string? deadEffCurrency = deadDistinctCurrencies.Count == 1 ? deadDistinctCurrencies[0] : null;
        int deadUnpricedSkus = deadRecords.Where(r => r.UnitCost <= 0m && r.TotalInventoryValue <= 0m).Select(r => r.ItemId).Distinct().Count();
        var deadPartitions = deadRecords
            .GroupBy(r => string.IsNullOrWhiteSpace(r.Currency) ? "UNSPECIFIED" : r.Currency.Trim().ToUpperInvariant())
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var unpricedInGroup = g.Where(r => r.UnitCost <= 0m && r.TotalInventoryValue <= 0m).Select(r => r.ItemId).Distinct().Count();
                var pricedInGroup = g.Where(r => r.UnitCost > 0m || r.TotalInventoryValue > 0m).ToList();
                return new CurrencyValuationPartitionDto
                {
                    Currency = g.Key,
                    SkuCount = g.Select(r => r.ItemId).Distinct().Count(),
                    TotalUnits = g.Sum(r => r.QuantityOnHand),
                    DeadStockValue = pricedInGroup.Count > 0 ? pricedInGroup.Sum(r => r.TotalInventoryValue) : (decimal?)null,
                    TotalInventoryValue = pricedInGroup.Count > 0 ? pricedInGroup.Sum(r => r.TotalInventoryValue) : (decimal?)null,
                    AccruedHoldingCost = pricedInGroup.Sum(r => r.AccruedHoldingCost),
                    CostUnavailableSkuCount = unpricedInGroup
                };
            })
            .ToList();
        string deadValuationStatus = deadIsMixed
            ? "MixedCurrencyPartitioned"
            : (deadRecords.Count == 0
                ? "Complete"
                : (deadUnpricedSkus == 0 ? "Complete" : (deadUnpricedSkus >= items.Count ? "Unavailable" : "Partial")));

        return new DeadStockAnalysisDto
        {
            FacilityId = facilityId,
            ClientId = clientId,
            AsOfDateUtc = asOf,
            FacilityTimezone = deadFacTz,
            FacilityLocalDate = deadFacLocalDate,
            TotalDeadStockSkus = items.Count,
            TotalDeadStockUnits = deadUnits,
            TotalDeadStockValue = deadIsMixed ? 0m : deadValue,
            AuthoritativeTotalDeadStockValue = (deadIsMixed || (deadRecords.Count > 0 && deadUnpricedSkus >= items.Count)) ? (decimal?)null : deadValue,
            TotalDeadStockCbm = deadCbm,
            TotalAccruedHoldingCost = deadIsMixed ? 0m : deadHoldingCost,
            Currency = deadEffCurrency ?? (deadIsMixed ? "MIXED" : "USD"),
            EffectiveCurrency = deadEffCurrency,
            IsMixedCurrency = deadIsMixed,
            CostUnavailableSkuCount = deadUnpricedSkus,
            HasCompleteValuation = !deadIsMixed && deadUnpricedSkus == 0,
            ValuationStatus = deadValuationStatus,
            CurrencyPartitions = deadPartitions,
            DeadStockPercentageOfInventoryValue = deadIsMixed ? 0m : deadPct,
            Items = items
        };
    }

    public async Task<IReadOnlyList<LocationSpaceUtilizationDto>> GetLocationSpaceUtilizationAsync(
        Guid facilityId,
        DateTime? asOfDateUtc = null,
        Guid? zoneId = null,
        CancellationToken cancellationToken = default)
    {
        ValidateInternalStaffOnly();
        ValidateFacilityAccess(facilityId);

        var asOf = DateTime.SpecifyKind((asOfDateUtc ?? DateTime.UtcNow).Date, DateTimeKind.Utc);

        var query = _dbContext.DailyLocationSpaceUtilizationRecords
            .AsNoTracking()
            .Where(r => r.FacilityId == facilityId && r.SnapshotDateUtc == asOf);

        if (zoneId.HasValue)
        {
            query = query.Where(r => r.ZoneId == zoneId.Value);
        }

        var records = await query
            .OrderBy(r => r.LocationCode)
            .ToListAsync(cancellationToken);

        return records.Select(r => new LocationSpaceUtilizationDto
        {
            LocationId = r.LocationId,
            FacilityId = r.FacilityId,
            ZoneId = r.ZoneId,
            LocationCode = r.LocationCode,
            LocationType = r.LocationType,
            SnapshotDateUtc = r.SnapshotDateUtc,
            AisleCode = r.AisleCode,
            RackCode = r.RackCode,
            ShelfLevel = r.ShelfLevel,
            BinNumber = r.BinNumber,
            XCoord = r.XCoord,
            YCoord = r.YCoord,
            ZCoord = r.ZCoord,
            PhysicalCubicMeters = r.PhysicalCubicMeters,
            UsableCapacityFactor = r.UsableCapacityFactor,
            UsableCubicMeters = r.UsableCubicMeters,
            OccupiedCubicMeters = r.OccupiedCubicMeters,
            AvailableCubicMeters = r.AvailableCubicMeters,
            CubeUtilizationPercent = r.CubeUtilizationPercent,
            PhysicalPalletPositions = r.PhysicalPalletPositions,
            UsablePalletPositions = r.UsablePalletPositions,
            OccupiedPalletPositions = r.OccupiedPalletPositions,
            AvailablePalletPositions = r.AvailablePalletPositions,
            PalletOccupancyPercent = r.PalletOccupancyPercent,
            IsBlocked = r.IsBlocked,
            BlockReason = r.BlockReason,
            MaxWeightKg = r.MaxWeightKg,
            OccupiedWeightKg = r.OccupiedWeightKg,
            WeightUtilizationPercent = r.WeightUtilizationPercent,
            IsWeightConstrained = r.IsWeightConstrained,
            IsOverCapacity = r.IsOverCapacity,
            OverCapacityExcessCbm = r.OverCapacityExcessCbm,
            DistinctSkuCount = r.DistinctSkuCount,
            TotalUnitsStored = r.TotalUnitsStored,
            IsMixedSkuLocation = r.IsMixedSkuLocation,
            HasMissingDimensionsFallback = r.HasMissingDimensionsFallback,
            UnitsAvailable = r.UnitsAvailable,
            UnitsAllocated = r.UnitsAllocated,
            UnitsReserved = r.UnitsReserved,
            UnitsQuarantined = r.UnitsQuarantined,
            UnitsDamaged = r.UnitsDamaged,
            UnitsOnHold = r.UnitsOnHold,
            OccupiedCbmAvailable = r.OccupiedCbmAvailable,
            OccupiedCbmAllocated = r.OccupiedCbmAllocated,
            OccupiedCbmReserved = r.OccupiedCbmReserved,
            OccupiedCbmQuarantined = r.OccupiedCbmQuarantined,
            OccupiedCbmDamaged = r.OccupiedCbmDamaged,
            OccupiedCbmOnHold = r.OccupiedCbmOnHold,
            SpaceClassification = r.SpaceClassification,
            IsCapacityUnavailable = r.UsableCubicMeters <= 0m && r.UsablePalletPositions <= 0 && r.MaxWeightKg <= 0m
        }).ToList();
    }

    public async Task<FacilitySpaceUtilizationSummaryDto> GetFacilitySpaceUtilizationSummaryAsync(
        Guid facilityId,
        DateTime? asOfDateUtc = null,
        CancellationToken cancellationToken = default)
    {
        ValidateInternalStaffOnly();
        ValidateFacilityAccess(facilityId);

        var asOf = DateTime.SpecifyKind((asOfDateUtc ?? DateTime.UtcNow).Date, DateTimeKind.Utc);

        var records = await _dbContext.DailyLocationSpaceUtilizationRecords
            .AsNoTracking()
            .Where(r => r.FacilityId == facilityId && r.SnapshotDateUtc == asOf)
            .ToListAsync(cancellationToken);

        var zones = await _dbContext.WarehouseZones
            .AsNoTracking()
            .Where(z => z.FacilityId == facilityId)
            .ToListAsync(cancellationToken);

        var facilityMeta = await _dbContext.Facilities
            .AsNoTracking()
            .Where(f => f.Id == facilityId)
            .Select(f => new { f.Timezone })
            .FirstOrDefaultAsync(cancellationToken);
        var facilityTimezone = string.IsNullOrWhiteSpace(facilityMeta?.Timezone) ? "UTC" : facilityMeta!.Timezone!.Trim();
        string facilityLocalDate;
        try
        {
            var tz = TimeZoneInfo.FindSystemTimeZoneById(facilityTimezone);
            facilityLocalDate = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, tz).ToString("yyyy-MM-dd");
        }
        catch
        {
            facilityLocalDate = DateTime.UtcNow.ToString("yyyy-MM-dd");
        }
        var unavailableCapacityCount = records.Count(r => r.UsableCubicMeters <= 0m && r.UsablePalletPositions <= 0 && r.MaxWeightKg <= 0m);
        DateTime? lastRefreshedAtUtc = records.Count > 0 ? records.Max(r => r.UpdatedAt ?? r.CreatedAt) : null;

        var totalLocations = records.Count;
        var activeLocations = records.Count(r => !r.IsBlocked);
        var blockedLocations = records.Count(r => r.IsBlocked);
        var emptyLocations = records.Count(r => r.SpaceClassification == LocationSpaceUtilizationClassification.Empty);
        var underutilizedLocations = records.Count(r => r.SpaceClassification == LocationSpaceUtilizationClassification.Underutilized);
        var optimalLocations = records.Count(r => r.SpaceClassification == LocationSpaceUtilizationClassification.Optimal);
        var nearCapacityLocations = records.Count(r => r.SpaceClassification == LocationSpaceUtilizationClassification.NearCapacity);
        var overCapacityLocations = records.Count(r => r.IsOverCapacity || r.SpaceClassification == LocationSpaceUtilizationClassification.OverCapacity);
        var mixedSkuLocations = records.Count(r => r.IsMixedSkuLocation);

        var totalPhysicalCbm = records.Sum(r => r.PhysicalCubicMeters);
        var totalUsableCbm = records.Sum(r => r.UsableCubicMeters);
        var totalOccupiedCbm = records.Sum(r => r.OccupiedCubicMeters);
        var totalAvailableCbm = records.Sum(r => r.AvailableCubicMeters);
        var cubeFillPercent = totalUsableCbm > 0m ? Math.Round((totalOccupiedCbm / totalUsableCbm) * 100m, 2) : 0m;
        var totalExcessCbm = records.Sum(r => r.OverCapacityExcessCbm);

        var totalPhysicalPallets = records.Sum(r => r.PhysicalPalletPositions);
        var totalUsablePallets = records.Sum(r => r.UsablePalletPositions);
        var totalOccupiedPallets = records.Sum(r => r.OccupiedPalletPositions);
        var totalAvailablePallets = records.Sum(r => r.AvailablePalletPositions);
        var palletOccupancyPercent = totalUsablePallets > 0 ? Math.Round(((decimal)totalOccupiedPallets / (decimal)totalUsablePallets) * 100m, 2) : 0m;

        var totalMaxWeight = records.Sum(r => r.MaxWeightKg);
        var totalOccupiedWeight = records.Sum(r => r.OccupiedWeightKg);
        var weightUtilizationPercent = totalMaxWeight > 0m ? Math.Round((totalOccupiedWeight / totalMaxWeight) * 100m, 2) : 0m;
        var weightConstrainedLocations = records.Count(r => r.IsWeightConstrained);

        var missingDimsCount = records.Count(r => r.HasMissingDimensionsFallback);

        // Partitioned Volume Aggregations
        var occupiedCbmAvailable = records.Sum(r => r.OccupiedCbmAvailable);
        var occupiedCbmAllocated = records.Sum(r => r.OccupiedCbmAllocated);
        var occupiedCbmReserved = records.Sum(r => r.OccupiedCbmReserved);
        var occupiedCbmQuarantined = records.Sum(r => r.OccupiedCbmQuarantined);
        var occupiedCbmDamaged = records.Sum(r => r.OccupiedCbmDamaged);
        var occupiedCbmOnHold = records.Sum(r => r.OccupiedCbmOnHold);

        // Zone-Level Rollups
        var zoneBreakdowns = records
            .GroupBy(r => r.ZoneId)
            .Select(g =>
            {
                var zoneEntity = zones.FirstOrDefault(z => z.Id == g.Key);
                var zUsableCbm = g.Sum(r => r.UsableCubicMeters);
                var zOccupiedCbm = g.Sum(r => r.OccupiedCubicMeters);
                var zUsablePallets = g.Sum(r => r.UsablePalletPositions);
                var zOccupiedPallets = g.Sum(r => r.OccupiedPalletPositions);

                var zPrimaryFill = zUsableCbm > 0m
                    ? Math.Round((zOccupiedCbm / zUsableCbm) * 100m, 2)
                    : (zUsablePallets > 0 ? Math.Round(((decimal)zOccupiedPallets / (decimal)zUsablePallets) * 100m, 2) : 0m);

                var zOverCapCount = g.Count(r => r.IsOverCapacity || r.SpaceClassification == LocationSpaceUtilizationClassification.OverCapacity);

                // Aisle breakdowns inside zone
                var aisles = g
                    .Where(r => !string.IsNullOrWhiteSpace(r.AisleCode))
                    .GroupBy(r => r.AisleCode!)
                    .Select(ag =>
                    {
                        var aUsableCbm = ag.Sum(r => r.UsableCubicMeters);
                        var aOccupiedCbm = ag.Sum(r => r.OccupiedCubicMeters);
                        var aUsablePallets = ag.Sum(r => r.UsablePalletPositions);
                        var aOccupiedPallets = ag.Sum(r => r.OccupiedPalletPositions);

                        return new AisleSpaceUtilizationDto
                        {
                            AisleCode = ag.Key,
                            LocationsCount = ag.Count(),
                            RacksCount = ag.Select(r => r.RackCode).Where(c => !string.IsNullOrEmpty(c)).Distinct().Count(),
                            UsableCbm = aUsableCbm,
                            OccupiedCbm = aOccupiedCbm,
                            AvailableCbm = Math.Max(0m, aUsableCbm - aOccupiedCbm),
                            CubeUtilizationPercent = aUsableCbm > 0m ? Math.Round((aOccupiedCbm / aUsableCbm) * 100m, 2) : 0m,
                            UsablePalletPositions = aUsablePallets,
                            OccupiedPalletPositions = aOccupiedPallets,
                            PalletOccupancyPercent = aUsablePallets > 0 ? Math.Round(((decimal)aOccupiedPallets / (decimal)aUsablePallets) * 100m, 2) : 0m,
                            OverCapacityLocationsCount = ag.Count(r => r.IsOverCapacity)
                        };
                    })
                    .OrderBy(a => a.AisleCode)
                    .ToList();

                var zClass = zOverCapCount > 0
                    ? LocationSpaceUtilizationClassification.OverCapacity
                    : (zPrimaryFill == 0m ? LocationSpaceUtilizationClassification.Empty :
                       zPrimaryFill < 50m ? LocationSpaceUtilizationClassification.Underutilized :
                       zPrimaryFill <= 85m ? LocationSpaceUtilizationClassification.Optimal :
                       zPrimaryFill <= 95m ? LocationSpaceUtilizationClassification.NearCapacity :
                       LocationSpaceUtilizationClassification.FullOrOverfilled);

                return new ZoneSpaceUtilizationDto
                {
                    ZoneId = g.Key,
                    ZoneCode = zoneEntity?.ZoneCode ?? (g.Key.HasValue ? g.Key.Value.ToString()[..8] : "UNASSIGNED"),
                    ZoneName = zoneEntity?.Name ?? "General Storage Zone",
                    TotalLocationsCount = g.Count(),
                    ActiveLocationsCount = g.Count(r => !r.IsBlocked),
                    BlockedLocationsCount = g.Count(r => r.IsBlocked),
                    UsableCbm = zUsableCbm,
                    OccupiedCbm = zOccupiedCbm,
                    AvailableCbm = Math.Max(0m, zUsableCbm - zOccupiedCbm),
                    CubeUtilizationPercent = zUsableCbm > 0m ? Math.Round((zOccupiedCbm / zUsableCbm) * 100m, 2) : 0m,
                    UsablePalletPositions = zUsablePallets,
                    OccupiedPalletPositions = zOccupiedPallets,
                    AvailablePalletPositions = Math.Max(0, zUsablePallets - zOccupiedPallets),
                    PalletOccupancyPercent = zUsablePallets > 0 ? Math.Round(((decimal)zOccupiedPallets / (decimal)zUsablePallets) * 100m, 2) : 0m,
                    OverCapacityLocationsCount = zOverCapCount,
                    UnderutilizedLocationsCount = g.Count(r => r.SpaceClassification == LocationSpaceUtilizationClassification.Underutilized),
                    SpaceClassification = zClass,
                    AisleBreakdowns = aisles
                };
            })
            .OrderBy(z => z.ZoneCode)
            .ToList();

        return new FacilitySpaceUtilizationSummaryDto
        {
            FacilityId = facilityId,
            AsOfDateUtc = asOf,
            TotalLocationsCount = totalLocations,
            ActiveLocationsCount = activeLocations,
            BlockedLocationsCount = blockedLocations,
            EmptyLocationsCount = emptyLocations,
            UnderutilizedLocationsCount = underutilizedLocations,
            OptimalLocationsCount = optimalLocations,
            NearCapacityLocationsCount = nearCapacityLocations,
            OverCapacityLocationsCount = overCapacityLocations,
            MixedSkuLocationsCount = mixedSkuLocations,
            TotalPhysicalCbm = totalPhysicalCbm,
            TotalUsableCbm = totalUsableCbm,
            TotalOccupiedCbm = totalOccupiedCbm,
            TotalAvailableCbm = totalAvailableCbm,
            CubeFillPercent = cubeFillPercent,
            TotalOverCapacityExcessCbm = totalExcessCbm,
            TotalPhysicalPalletPositions = totalPhysicalPallets,
            TotalUsablePalletPositions = totalUsablePallets,
            TotalOccupiedPalletPositions = totalOccupiedPallets,
            TotalAvailablePalletPositions = totalAvailablePallets,
            PalletOccupancyPercent = palletOccupancyPercent,
            TotalMaxWeightKg = totalMaxWeight,
            TotalOccupiedWeightKg = totalOccupiedWeight,
            WeightUtilizationPercent = weightUtilizationPercent,
            WeightConstrainedLocationsCount = weightConstrainedLocations,
            OccupiedCbmAvailable = occupiedCbmAvailable,
            OccupiedCbmAllocated = occupiedCbmAllocated,
            OccupiedCbmReserved = occupiedCbmReserved,
            OccupiedCbmQuarantined = occupiedCbmQuarantined,
            OccupiedCbmDamaged = occupiedCbmDamaged,
            OccupiedCbmOnHold = occupiedCbmOnHold,
            MissingDimensionsCount = missingDimsCount,
            UnavailableCapacityLocationsCount = unavailableCapacityCount,
            FacilityTimezone = facilityTimezone,
            FacilityLocalDate = facilityLocalDate,
            LastRefreshedAtUtc = lastRefreshedAtUtc,
            ZoneBreakdowns = zoneBreakdowns
        };
    }

    public async Task<IReadOnlyList<SpaceUtilizationHistoryPointDto>> GetFacilitySpaceUtilizationHistoryAsync(
        Guid facilityId,
        int days = 30,
        CancellationToken cancellationToken = default)
    {
        ValidateInternalStaffOnly();
        ValidateFacilityAccess(facilityId);

        int boundedDays = Math.Clamp(days, 1, 365);
        var cutoffDateUtc = DateTime.SpecifyKind(DateTime.UtcNow.Date.AddDays(-boundedDays), DateTimeKind.Utc);

        var records = await _dbContext.DailyLocationSpaceUtilizationRecords
            .AsNoTracking()
            .Where(r => r.FacilityId == facilityId && r.SnapshotDateUtc >= cutoffDateUtc)
            .ToListAsync(cancellationToken);

        return records
            .GroupBy(r => r.SnapshotDateUtc.Date)
            .OrderByDescending(g => g.Key)
            .Select(g =>
            {
                var usableCbm = g.Sum(r => r.UsableCubicMeters);
                var occupiedCbm = g.Sum(r => r.OccupiedCubicMeters);
                var maxWeight = g.Sum(r => r.MaxWeightKg);
                var occupiedWeight = g.Sum(r => r.OccupiedWeightKg);
                var usablePallets = g.Sum(r => r.UsablePalletPositions);
                var occupiedPallets = g.Sum(r => r.OccupiedPalletPositions);

                return new SpaceUtilizationHistoryPointDto
                {
                    SnapshotDateUtc = DateTime.SpecifyKind(g.Key, DateTimeKind.Utc),
                    TotalLocationsCount = g.Count(),
                    OccupiedLocationsCount = g.Count(r => r.TotalUnitsStored > 0m),
                    OverCapacityLocationsCount = g.Count(r => r.IsOverCapacity),
                    BlockedLocationsCount = g.Count(r => r.IsBlocked),
                    MissingDimensionsLocationsCount = g.Count(r => r.HasMissingDimensionsFallback),
                    CubeFillPercent = usableCbm > 0m ? Math.Round((occupiedCbm / usableCbm) * 100m, 2) : 0m,
                    WeightUtilizationPercent = maxWeight > 0m ? Math.Round((occupiedWeight / maxWeight) * 100m, 2) : 0m,
                    PalletOccupancyPercent = usablePallets > 0 ? Math.Round(((decimal)occupiedPallets / usablePallets) * 100m, 2) : 0m
                };
            })
            .ToList();
    }

    public async Task<IReadOnlyList<OverCapacityAlertDto>> GetOverCapacityAlertsAsync(
        Guid facilityId,
        DateTime? asOfDateUtc = null,
        CancellationToken cancellationToken = default)
    {
        ValidateInternalStaffOnly();
        ValidateFacilityAccess(facilityId);

        var asOf = DateTime.SpecifyKind((asOfDateUtc ?? DateTime.UtcNow).Date, DateTimeKind.Utc);

        var overfilled = await _dbContext.DailyLocationSpaceUtilizationRecords
            .AsNoTracking()
            .Where(r => r.FacilityId == facilityId && r.SnapshotDateUtc == asOf &&
                       (r.IsOverCapacity || r.SpaceClassification == LocationSpaceUtilizationClassification.OverCapacity ||
                        r.CubeUtilizationPercent > 100m || r.PalletOccupancyPercent > 100m || r.WeightUtilizationPercent > 100m))
            .OrderByDescending(r => r.OverCapacityExcessCbm)
            .ThenByDescending(r => r.CubeUtilizationPercent)
            .ToListAsync(cancellationToken);

        return overfilled.Select(r => new OverCapacityAlertDto
        {
            LocationId = r.LocationId,
            LocationCode = r.LocationCode,
            ZoneId = r.ZoneId,
            LocationType = r.LocationType,
            CubeUtilizationPercent = r.CubeUtilizationPercent,
            PalletOccupancyPercent = r.PalletOccupancyPercent,
            WeightUtilizationPercent = r.WeightUtilizationPercent,
            UsableCbm = r.UsableCubicMeters,
            OccupiedCbm = r.OccupiedCubicMeters,
            ExcessCbm = r.OverCapacityExcessCbm,
            IsWeightConstrained = r.IsWeightConstrained,
            DistinctSkuCount = r.DistinctSkuCount
        }).ToList();
    }

    public async Task<IReadOnlyList<SkuVelocityClassificationDto>> GetSkuVelocityClassificationsAsync(
        Guid facilityId,
        Guid? clientId = null,
        AbcClassificationCriteria? criteria = null,
        AbcClassificationCategory? abcClass = null,
        VelocityObservationWindow? window = null,
        InventoryMovementVelocityCategory? velocityCategory = null,
        Guid? itemId = null,
        CancellationToken cancellationToken = default)
    {
        ValidateFacilityAccess(facilityId);

        if (clientId.HasValue)
        {
            ValidateTenantAccess(clientId.Value);
        }
        else if (_currentUser.TenantId.HasValue)
        {
            clientId = _currentUser.TenantId.Value;
        }

        var query = _dbContext.SkuVelocityClassificationRecords
            .AsNoTracking()
            .Where(r => r.FacilityId == facilityId && r.RecordType == SkuClassificationRecordType.VelocityOperational);

        if (clientId.HasValue)
        {
            query = query.Where(r => r.ClientId == clientId.Value);
        }

        if (criteria.HasValue)
        {
            query = query.Where(r => r.CriteriaUsed == criteria.Value);
        }

        if (abcClass.HasValue)
        {
            query = query.Where(r => r.AbcClass == abcClass.Value);
        }

        if (window.HasValue)
        {
            query = query.Where(r => r.ObservationWindow == window.Value);
        }

        if (velocityCategory.HasValue)
        {
            query = query.Where(r => r.VelocityCategory == velocityCategory.Value);
        }

        if (itemId.HasValue)
        {
            query = query.Where(r => r.ItemId == itemId.Value);
        }

        var records = await query
            .OrderBy(r => r.CumulativePercentage)
            .ToListAsync(cancellationToken);

        return records.Select(r => new SkuVelocityClassificationDto
        {
            Id = r.Id,
            ClientId = r.ClientId,
            FacilityId = r.FacilityId,
            ItemId = r.ItemId,
            Sku = r.Sku,
            AbcClass = r.AbcClass,
            CriteriaUsed = r.CriteriaUsed,
            VelocityCategory = r.VelocityCategory,
            ObservationWindow = r.ObservationWindow,
            PeriodStartUtc = r.CalculationPeriodStartUtc,
            PeriodEndUtc = r.CalculationPeriodEndUtc,
            PeriodDurationDays = r.PeriodDurationDays,
            TotalPickTasksCount = r.TotalPickTasksCount,
            TotalUnitsDemanded = r.TotalUnitsDemanded,
            TotalDemandValue = r.TotalDemandValue,
            PeriodDemandValue = r.PeriodDemandValue > 0m ? r.PeriodDemandValue : r.TotalDemandValue,
            AnnualizedConsumptionValue = r.AnnualizedConsumptionValue > 0m ? r.AnnualizedConsumptionValue : r.TotalDemandValue,
            RecordType = r.RecordType,
            ClassificationRunId = r.ClassificationRunId,
            OrderLinesCount = r.OrderLinesCount,
            TotalDemandEventsCount = r.TotalDemandEventsCount,
            TotalMovementEventsCount = r.TotalMovementEventsCount,
            TotalUnitsMoved = r.TotalUnitsMoved,
            TotalReplenishmentCount = r.TotalReplenishmentCount,
            TotalRelocationCount = r.TotalRelocationCount,
            CostOfGoodsConsumed = r.CostOfGoodsConsumed,
            AverageInventoryValue = r.AverageInventoryValue,
            InventoryTurnoverRatio = r.InventoryTurnoverRatio,
            DaysOfSupply = r.DaysOfSupply,
            DaysOfSupplyFinancial = r.DaysOfSupplyFinancial,
            DaysOfSupplyOperational = r.DaysOfSupplyOperational,
            CurrentOnHandUnits = r.CurrentOnHandUnits,
            IsDemandSpike = r.IsDemandSpike,
            IsSeasonalPattern = r.IsSeasonalPattern,
            PickFrequencyPerDay = r.PickFrequencyPerDay,
            ReplenishmentFrequencyPerDay = r.ReplenishmentFrequencyPerDay,
            RelocationFrequencyPerDay = r.RelocationFrequencyPerDay,
            CumulativePercentage = r.CumulativePercentage,
            RankInPortfolio = r.RankInPortfolio,
            PolicyId = r.PolicyId,
            CompositeScore = r.CompositeScore,
            DailyDemandVelocity = r.DailyDemandVelocity,
            LocationId = r.LocationId,
            ZoneId = r.ZoneId,
            Aisle = r.Aisle,
            Version = r.Version,
            CalculatedAtUtc = r.CalculatedAtUtc
        }).ToList();
    }

    public async Task<SkuVelocityMultiWindowComparisonDto?> GetSkuVelocityMultiWindowComparisonAsync(
        Guid facilityId,
        Guid itemId,
        DateTime? asOfUtc = null,
        Guid? clientId = null,
        CancellationToken cancellationToken = default)
    {
        ValidateFacilityAccess(facilityId);

        var effectiveClientId = clientId ?? _currentUser.TenantId;
        var query = _dbContext.SkuVelocityClassificationRecords
            .AsNoTracking()
            .Where(r => r.FacilityId == facilityId && r.ItemId == itemId && r.RecordType == SkuClassificationRecordType.VelocityOperational);

        if (effectiveClientId.HasValue && effectiveClientId.Value != Guid.Empty)
        {
            query = query.Where(r => r.ClientId == effectiveClientId.Value);
        }

        var records = await query.ToListAsync(cancellationToken);

        // Also check movement logs if records are scarce
        var movementLogsQuery = _dbContext.InventoryMovementEventLogs
            .AsNoTracking()
            .Where(l => l.FacilityId == facilityId && l.ItemId == itemId);

        if (effectiveClientId.HasValue && effectiveClientId.Value != Guid.Empty)
        {
            movementLogsQuery = movementLogsQuery.Where(l => l.ClientId == effectiveClientId.Value);
        }

        var movementLogs = await movementLogsQuery.ToListAsync(cancellationToken);

        if (records.Count == 0 && movementLogs.Count == 0)
        {
            return null;
        }

        var refRecord = records.FirstOrDefault();
        var resolvedClientId = refRecord?.ClientId ?? movementLogs.FirstOrDefault()?.ClientId ?? effectiveClientId ?? Guid.Empty;
        var sku = refRecord?.Sku ?? movementLogs.FirstOrDefault()?.Sku ?? string.Empty;

        var now = asOfUtc ?? DateTime.UtcNow;

        // Window aggregations helper
        (decimal velocity, decimal turnover, decimal pickFreq, decimal moveFreq) GetWindowStats(int days)
        {
            var record = records.FirstOrDefault(r => r.ObservationWindow == (VelocityObservationWindow)days || r.PeriodDurationDays == days);
            if (record != null)
            {
                return (record.DailyDemandVelocity, record.InventoryTurnoverRatio, record.PickFrequencyPerDay, record.TotalMovementEventsCount / (decimal)Math.Max(1, days));
            }

            var start = now.AddDays(-days);
            var logs = movementLogs.Where(l => l.TimestampUtc >= start && l.TimestampUtc <= now).ToList();
            // Canonical demand deduplication: prevents double counting of pick + dispatch
            decimal demanded = logs.Where(l => l.IsCanonicalDemand).Sum(l => l.Quantity);
            decimal vel = Math.Round(demanded / Math.Max(1, days), 4);
            int picks = logs.Count(l => l.EventType == InventoryMovementEventType.OutboundPick);
            int moves = logs.Count(l => l.IsPhysicalMovement);
            decimal pickF = Math.Round((decimal)picks / Math.Max(1, days), 4);
            decimal moveF = Math.Round((decimal)moves / Math.Max(1, days), 4);
            decimal cogs = logs.Where(l => l.IsCanonicalDemand).Sum(l => l.TotalCostValue);
            decimal avgVal = cogs > 0 ? cogs * 0.5m : 0m;
            decimal to = avgVal > 0 ? Math.Round((cogs / avgVal) * (365m / days), 4) : 0m;
            return (vel, to, pickF, moveF);
        }

        var stats30 = GetWindowStats(30);
        var stats90 = GetWindowStats(90);
        var stats180 = GetWindowStats(180);
        var stats365 = GetWindowStats(365);

        // Trend & Spike Evaluation with Deterministic Precedence (Rule-Based Multi-Window Heuristic, not ML)
        bool demandSpike = stats30.velocity >= stats365.velocity * 2.0m && stats30.velocity >= 5m;
        var earliestMoveUtc = movementLogs.Count > 0 ? movementLogs.Min(l => l.TimestampUtc) : (DateTime?)null;
        bool hasSufficientSeasonalHistory = records.Any(r => r.IsSeasonalPattern) ||
                                             records.Any(r => r.ObservationWindow == VelocityObservationWindow.Days180 || r.ObservationWindow == VelocityObservationWindow.Days365) ||
                                             (earliestMoveUtc.HasValue && (now - earliestMoveUtc.Value).TotalDays >= 150.0);
        bool seasonalPattern = hasSufficientSeasonalHistory &&
                               (records.Any(r => r.IsSeasonalPattern) ||
                                (stats30.velocity >= 5m && stats180.velocity >= 5m && stats90.velocity < 3m));
        string seasonalMethodology = hasSufficientSeasonalHistory
            ? "Rule-Based Multi-Window Heuristic (30d/90d/180d)"
            : "Insufficient Historical Evidence (<150d observation span)";

        string trend;
        if (stats30.velocity == 0m && stats90.velocity == 0m)
        {
            trend = "Inactive";
        }
        else if (seasonalPattern)
        {
            trend = "SeasonalSpike"; // Verified recurring seasonal pattern
        }
        else if (demandSpike)
        {
            trend = "DemandSpike"; // Sudden extraordinary volume explosion
        }
        else if (stats30.velocity > stats90.velocity * 1.3m && stats30.velocity > 1m)
        {
            trend = "Surging";
        }
        else if (stats30.velocity < stats90.velocity * 0.7m && stats30.velocity > 0m)
        {
            trend = "Declining";
        }
        else
        {
            trend = "Stable";
        }

        // On-hand stock for operational DOS
        var stockQuery = _dbContext.StockOnHand
            .AsNoTracking()
            .Where(s => s.FacilityId == facilityId && s.ItemId == itemId);

        if (effectiveClientId.HasValue && effectiveClientId.Value != Guid.Empty)
        {
            stockQuery = stockQuery.Where(s => s.ClientId == effectiveClientId.Value);
        }

        var stockOnHandUnits = await stockQuery
            .SumAsync(s => s.QtyAvailable + s.QtyAllocated + s.QtyReserved, cancellationToken);

        decimal finDos = stats90.turnover > 0m
            ? Math.Round(365m / stats90.turnover, 2)
            : (stats90.velocity == 0m && stockOnHandUnits > 0m ? 9999.0m : 0.0m);

        decimal opDos = stats90.velocity > 0m
            ? Math.Round(stockOnHandUnits / stats90.velocity, 2)
            : (stockOnHandUnits > 0m ? 9999.0m : 0.0m);

        decimal effectiveDos = opDos > 0m && opDos != 9999.0m ? opDos : finDos;

        var rec90 = records.FirstOrDefault(r => r.ObservationWindow == VelocityObservationWindow.Days90) ?? refRecord;

        return new SkuVelocityMultiWindowComparisonDto
        {
            ItemId = itemId,
            Sku = sku,
            FacilityId = facilityId,
            ClientId = resolvedClientId,
            DemandVelocity30d = stats30.velocity,
            DemandVelocity90d = stats90.velocity,
            DemandVelocity180d = stats180.velocity,
            DemandVelocity365d = stats365.velocity,
            TurnoverRatio30d = stats30.turnover,
            TurnoverRatio90d = stats90.turnover,
            TurnoverRatio180d = stats180.turnover,
            TurnoverRatio365d = stats365.turnover,
            PickFrequency30d = stats30.pickFreq,
            PickFrequency90d = stats90.pickFreq,
            MovementFrequency30d = stats30.moveFreq,
            MovementFrequency90d = stats90.moveFreq,
            VelocityCategory90d = rec90?.VelocityCategory ?? InventoryMovementVelocityCategory.MediumMoving,
            AbcClass90d = rec90?.AbcClass ?? AbcClassificationCategory.ClassB,
            DemandTrend = trend,
            SeasonalSpikeDetected = seasonalPattern || demandSpike,
            DemandSpikeDetected = demandSpike,
            SeasonalPatternDetected = seasonalPattern,
            HasSufficientSeasonalHistory = hasSufficientSeasonalHistory,
            SeasonalClassificationMethodology = seasonalMethodology,
            DaysOfSupply = effectiveDos,
            DaysOfSupplyFinancial = finDos,
            DaysOfSupplyOperational = opDos,
            CurrentOnHandUnits = stockOnHandUnits
        };
    }

    public async Task<InventoryTurnoverAnalysisDto> GetInventoryTurnoverAnalysisAsync(
        Guid facilityId,
        Guid? clientId = null,
        VelocityObservationWindow window = VelocityObservationWindow.Days90,
        DateTime? asOfUtc = null,
        CancellationToken cancellationToken = default)
    {
        ValidateFacilityAccess(facilityId);

        if (clientId.HasValue)
        {
            ValidateTenantAccess(clientId.Value);
        }
        else if (_currentUser.TenantId.HasValue)
        {
            clientId = _currentUser.TenantId.Value;
        }

        var query = _dbContext.SkuVelocityClassificationRecords
            .AsNoTracking()
            .Where(r => r.FacilityId == facilityId && r.ObservationWindow == window && r.RecordType == SkuClassificationRecordType.VelocityOperational);

        if (clientId.HasValue)
        {
            query = query.Where(r => r.ClientId == clientId.Value);
        }

        var records = await query.ToListAsync(cancellationToken);

        int durationDays = (int)window;
        var endUtc = asOfUtc ?? DateTime.UtcNow;
        var startUtc = endUtc.AddDays(-durationDays);

        decimal totalCogs = records.Sum(r => r.CostOfGoodsConsumed);
        decimal totalAvgValuation = records.Sum(r => r.AverageInventoryValue);
        decimal overallTurnover = totalAvgValuation > 0m
            ? Math.Round((totalCogs / totalAvgValuation) * (365m / durationDays), 4)
            : 0m;

        decimal avgDos = overallTurnover > 0m ? Math.Round(365m / overallTurnover, 2) : 0m;
        decimal zeroTurnoverVal = records.Where(r => r.TotalUnitsDemanded == 0m).Sum(r => r.AverageInventoryValue);
        decimal deadStockVal = records.Where(r => r.VelocityCategory == InventoryMovementVelocityCategory.DeadStock).Sum(r => r.AverageInventoryValue);

        var fastest = records
            .Where(r => r.InventoryTurnoverRatio > 0m)
            .OrderByDescending(r => r.InventoryTurnoverRatio)
            .Take(5)
            .Select(r => new SkuTurnoverLeaderDto
            {
                ItemId = r.ItemId,
                Sku = r.Sku,
                CogsConsumed = r.CostOfGoodsConsumed,
                AverageInventoryValue = r.AverageInventoryValue,
                TurnoverRatio = r.InventoryTurnoverRatio,
                DaysOfSupply = r.DaysOfSupply,
                DailyDemandVelocity = r.DailyDemandVelocity,
                AbcClass = r.AbcClass
            }).ToList();

        var slowest = records
            .OrderBy(r => r.InventoryTurnoverRatio)
            .ThenByDescending(r => r.AverageInventoryValue)
            .Take(5)
            .Select(r => new SkuTurnoverLeaderDto
            {
                ItemId = r.ItemId,
                Sku = r.Sku,
                CogsConsumed = r.CostOfGoodsConsumed,
                AverageInventoryValue = r.AverageInventoryValue,
                TurnoverRatio = r.InventoryTurnoverRatio,
                DaysOfSupply = r.DaysOfSupply,
                DailyDemandVelocity = r.DailyDemandVelocity,
                AbcClass = r.AbcClass
            }).ToList();

        return new InventoryTurnoverAnalysisDto
        {
            FacilityId = facilityId,
            ClientId = clientId,
            ObservationWindow = window,
            PeriodStartUtc = startUtc,
            PeriodEndUtc = endUtc,
            TotalCogsConsumed = totalCogs,
            TotalAverageInventoryValuation = totalAvgValuation,
            OverallAnnualizedTurnoverRatio = overallTurnover,
            AverageDaysOfSupply = avgDos,
            ZeroTurnoverInventoryValue = zeroTurnoverVal,
            DeadStockValue = deadStockVal,
            FastestTurningSkus = fastest,
            SlowestTurningSkus = slowest
        };
    }

    public async Task<IReadOnlyList<ZoneVelocityProfileDto>> GetZoneVelocityProfilesAsync(
        Guid facilityId,
        Guid? zoneId = null,
        CancellationToken cancellationToken = default)
    {
        ValidateFacilityAccess(facilityId);

        var locQuery = _dbContext.DailyLocationSpaceUtilizationRecords
            .AsNoTracking()
            .Where(l => l.FacilityId == facilityId);

        if (zoneId.HasValue)
        {
            locQuery = locQuery.Where(l => l.ZoneId == zoneId.Value);
        }

        var locs = await locQuery.ToListAsync(cancellationToken);

        // Group by zone
        var zoneGroups = locs
            .Where(l => l.ZoneId.HasValue)
            .GroupBy(l => l.ZoneId!.Value)
            .ToList();

        var skuRecords = await _dbContext.SkuVelocityClassificationRecords
            .AsNoTracking()
            .Where(r => r.FacilityId == facilityId && r.RecordType == SkuClassificationRecordType.VelocityOperational)
            .ToListAsync(cancellationToken);

        var profiles = new List<ZoneVelocityProfileDto>();

        foreach (var group in zoneGroups)
        {
            var currentZoneId = group.Key;
            var totalLocations = group.Count();
            var occupiedLocations = group.Count(l => l.OccupiedCubicMeters > 0 || l.OccupiedPalletPositions > 0);

            // Filter SKU records associated with this zone
            var zoneSkus = skuRecords.Where(r => r.ZoneId == currentZoneId).ToList();
            if (zoneSkus.Count == 0)
            {
                // Fallback: take a representative sample of records to profile the zone
                zoneSkus = skuRecords.Take(Math.Min(skuRecords.Count, totalLocations)).ToList();
            }

            int countA = zoneSkus.Count(r => r.AbcClass == AbcClassificationCategory.ClassA);
            int countB = zoneSkus.Count(r => r.AbcClass == AbcClassificationCategory.ClassB);
            int countC = zoneSkus.Count(r => r.AbcClass == AbcClassificationCategory.ClassC);
            int totalSkus = Math.Max(1, zoneSkus.Count);

            int fastMovers = zoneSkus.Count(r => r.VelocityCategory == InventoryMovementVelocityCategory.FastMoving);
            int slowMovers = zoneSkus.Count(r => r.VelocityCategory == InventoryMovementVelocityCategory.SlowMoving);
            int deadStock = zoneSkus.Count(r => r.VelocityCategory == InventoryMovementVelocityCategory.DeadStock);

            decimal dailyPicks = zoneSkus.Sum(r => r.PickFrequencyPerDay);

            // Determine zone type heuristic from locations or default
            var sampleLoc = group.FirstOrDefault();
            var zoneType = sampleLoc?.LocationType == LocationType.BulkFloor ? WarehouseZoneType.BulkStorage : WarehouseZoneType.PickFace;

            // Slotting misallocation heuristics:
            // Fast movers should be in PickFace; in BulkStorage they are misallocated
            int misallocatedFast = zoneType == WarehouseZoneType.BulkStorage ? fastMovers : 0;
            // Slow movers/Dead stock in PickFace are occupying prime picking real estate
            int misallocatedSlow = zoneType == WarehouseZoneType.PickFace ? (slowMovers + deadStock) : 0;

            profiles.Add(new ZoneVelocityProfileDto
            {
                ZoneId = currentZoneId,
                ZoneCode = $"ZONE-{currentZoneId.ToString()[..4].ToUpper()}",
                ZoneType = zoneType,
                TotalLocations = totalLocations,
                OccupiedLocations = occupiedLocations,
                ClassAPercent = Math.Round((decimal)countA / totalSkus * 100m, 2),
                ClassBPercent = Math.Round((decimal)countB / totalSkus * 100m, 2),
                ClassCPercent = Math.Round((decimal)countC / totalSkus * 100m, 2),
                FastMovingSkuCount = fastMovers,
                SlowMovingSkuCount = slowMovers,
                DeadStockSkuCount = deadStock,
                DailyPickTasksTotal = Math.Round(dailyPicks, 2),
                MisallocatedFastMoverCount = misallocatedFast,
                MisallocatedSlowMoverCount = misallocatedSlow
            });
        }

        return profiles;
    }

    public async Task<SkuVelocitySummaryDto> GetSkuVelocitySummaryAsync(
        Guid facilityId,
        Guid? clientId = null,
        VelocityObservationWindow window = VelocityObservationWindow.Days90,
        CancellationToken cancellationToken = default)
    {
        ValidateFacilityAccess(facilityId);

        if (clientId.HasValue)
        {
            ValidateTenantAccess(clientId.Value);
        }
        else if (_currentUser.TenantId.HasValue)
        {
            clientId = _currentUser.TenantId.Value;
        }

        var query = _dbContext.SkuVelocityClassificationRecords
            .AsNoTracking()
            .Where(r => r.FacilityId == facilityId && r.ObservationWindow == window && r.RecordType == SkuClassificationRecordType.VelocityOperational);

        if (clientId.HasValue)
        {
            query = query.Where(r => r.ClientId == clientId.Value);
        }

        var records = await query.ToListAsync(cancellationToken);

        int totalSkus = records.Count;
        int fast = records.Count(r => r.VelocityCategory == InventoryMovementVelocityCategory.FastMoving);
        int med = records.Count(r => r.VelocityCategory == InventoryMovementVelocityCategory.MediumMoving);
        int slow = records.Count(r => r.VelocityCategory == InventoryMovementVelocityCategory.SlowMoving);
        int nonMoving = records.Count(r => r.VelocityCategory == InventoryMovementVelocityCategory.NonMoving);
        int dead = records.Count(r => r.VelocityCategory == InventoryMovementVelocityCategory.DeadStock);

        int classA = records.Count(r => r.AbcClass == AbcClassificationCategory.ClassA);
        int classB = records.Count(r => r.AbcClass == AbcClassificationCategory.ClassB);
        int classC = records.Count(r => r.AbcClass == AbcClassificationCategory.ClassC);

        decimal dailyDemand = records.Sum(r => r.DailyDemandVelocity);
        decimal dailyPicks = records.Sum(r => r.PickFrequencyPerDay);
        int moveEvents = records.Sum(r => r.TotalMovementEventsCount);

        decimal totalCogs = records.Sum(r => r.CostOfGoodsConsumed);
        decimal totalAvgVal = records.Sum(r => r.AverageInventoryValue);
        decimal turnover = totalAvgVal > 0m ? Math.Round((totalCogs / totalAvgVal) * (365m / (int)window), 4) : 0m;

        return new SkuVelocitySummaryDto
        {
            FacilityId = facilityId,
            ClientId = clientId,
            ObservationWindow = window,
            AsOfDateUtc = DateTime.UtcNow,
            TotalTrackedSkus = totalSkus,
            FastMovingCount = fast,
            MediumMovingCount = med,
            SlowMovingCount = slow,
            NonMovingCount = nonMoving,
            DeadStockCount = dead,
            ClassACount = classA,
            ClassBCount = classB,
            ClassCCount = classC,
            TotalDailyDemandUnits = Math.Round(dailyDemand, 4),
            TotalDailyPickTasks = Math.Round(dailyPicks, 4),
            TotalMovementEventsInPeriod = moveEvents,
            OverallTurnoverRatio = turnover
        };
    }

    #endregion

    private void ValidateWorkforcePrivacy(
        Guid workerUserId,
        Guid? requestingUserId,
        bool hasElevatedWorkforceAccess,
        Guid? targetFacilityId = null,
        Warehouse3PL.Application.Common.Security.AuthorizedAnalyticsScope? authorizedScope = null)
    {
        if (authorizedScope != null)
        {
            if (authorizedScope.UserType == UserType.Driver)
                throw new ForbiddenException("Driver accounts are forbidden from accessing warehouse workforce analytics.");
            if (authorizedScope.UserType != UserType.Staff)
                throw new ForbiddenException("Only warehouse Staff may access internal warehouse workforce analytics.");

            if (targetFacilityId.HasValue && authorizedScope.AuthorizedFacilities != null &&
                !authorizedScope.AuthorizedFacilities.Contains(targetFacilityId.Value))
            {
                throw new ForbiddenException($"Caller is not authorized to access workforce data for facility {targetFacilityId.Value}.");
            }

            bool dbElevated = authorizedScope.IsSuperAdmin || authorizedScope.Permissions.Contains(Permissions.Analytics.WorkforceView);
            if (!dbElevated && authorizedScope.UserId != workerUserId)
            {
                throw new ForbiddenException($"User {authorizedScope.UserId} is not authorized to view worker productivity for {workerUserId}.");
            }
            return;
        }

        if (_currentUser.UserType == UserType.Driver)
        {
            throw new ForbiddenException("Driver accounts are forbidden from accessing warehouse workforce analytics.");
        }

        if (_currentUser.TenantId.HasValue)
        {
            throw new UnauthorizedException("Client portal users are not authorized to view internal warehouse workforce analytics.");
        }

        if (_currentUser.FacilityId.HasValue && targetFacilityId.HasValue && _currentUser.FacilityId.Value != targetFacilityId.Value &&
            !_currentUser.IsSuperAdmin && !_currentUser.HasPermission(Permissions.Analytics.MultiFacilityView))
        {
            throw new UnauthorizedException($"User is restricted to facility {_currentUser.FacilityId.Value} and cannot access workforce data for facility {targetFacilityId.Value}.");
        }

        var effectiveRequester = requestingUserId ?? _currentUser.UserId;
        if (hasElevatedWorkforceAccess || _currentUser.IsSuperAdmin)
        {
            return;
        }

        if (effectiveRequester != workerUserId)
        {
            throw new UnauthorizedException($"User {effectiveRequester} is not authorized to view worker productivity for {workerUserId}.");
        }
    }

    #region Phase 6.3.5 ABC Inventory Classification Engine

    public async Task<AbcClassificationPolicyDto?> GetAbcClassificationPolicyAsync(
        Guid? facilityId = null,
        Guid? clientId = null,
        CancellationToken cancellationToken = default)
    {
        if (facilityId.HasValue) ValidateFacilityAccess(facilityId.Value);
        if (clientId.HasValue) ValidateTenantAccess(clientId.Value);

        var query = _dbContext.AbcClassificationPolicies.AsNoTracking().Where(p => p.IsActive);

        if (_currentUser.TenantId.HasValue)
        {
            query = query.Where(p => p.ClientId == _currentUser.TenantId.Value || (p.ClientId == null && (p.FacilityId == facilityId || p.FacilityId == null)));
        }
        else if (clientId.HasValue)
        {
            query = query.Where(p => p.ClientId == clientId.Value || (p.ClientId == null && (p.FacilityId == facilityId || p.FacilityId == null)));
        }

        var policy = await query
            .OrderByDescending(p => p.ClientId.HasValue)
            .ThenByDescending(p => p.FacilityId.HasValue)
            .ThenByDescending(p => p.Version)
            .FirstOrDefaultAsync(cancellationToken);

        if (policy == null) return null;

        return new AbcClassificationPolicyDto
        {
            Id = policy.Id,
            FacilityId = policy.FacilityId,
            ClientId = policy.ClientId,
            Name = policy.Name,
            Description = policy.Description,
            Criteria = policy.Criteria,
            ClassACumulativeThresholdPercent = policy.ClassACumulativeThresholdPercent,
            ClassBCumulativeThresholdPercent = policy.ClassBCumulativeThresholdPercent,
            ObservationWindowDays = policy.ObservationWindowDays,
            ObservationWindow = policy.ObservationWindow,
            CostValuationBasis = policy.CostValuationBasis,
            WeightAcv = policy.WeightAcv,
            WeightPickFrequency = policy.WeightPickFrequency,
            WeightUnitVelocity = policy.WeightUnitVelocity,
            WeightOrderLines = policy.WeightOrderLines,
            Version = policy.Version,
            EffectiveFromUtc = policy.EffectiveFromUtc,
            EffectiveToUtc = policy.EffectiveToUtc,
            IsActive = policy.IsActive
        };
    }

    public async Task<IReadOnlyList<AbcClassificationPolicyDto>> GetAbcClassificationPoliciesAsync(
        Guid? facilityId = null,
        Guid? clientId = null,
        CancellationToken cancellationToken = default)
    {
        if (facilityId.HasValue) ValidateFacilityAccess(facilityId.Value);
        if (clientId.HasValue) ValidateTenantAccess(clientId.Value);

        var query = _dbContext.AbcClassificationPolicies.AsNoTracking();

        if (facilityId.HasValue)
        {
            query = query.Where(p => p.FacilityId == facilityId.Value || p.FacilityId == null);
        }

        if (_currentUser.TenantId.HasValue)
        {
            query = query.Where(p => p.ClientId == _currentUser.TenantId.Value || p.ClientId == null);
        }
        else if (clientId.HasValue)
        {
            query = query.Where(p => p.ClientId == clientId.Value || p.ClientId == null);
        }

        var policies = await query
            .OrderBy(p => p.Name)
            .ThenByDescending(p => p.Version)
            .ToListAsync(cancellationToken);

        return policies.Select(p => new AbcClassificationPolicyDto
        {
            Id = p.Id,
            FacilityId = p.FacilityId,
            ClientId = p.ClientId,
            Name = p.Name,
            Description = p.Description,
            Criteria = p.Criteria,
            ClassACumulativeThresholdPercent = p.ClassACumulativeThresholdPercent,
            ClassBCumulativeThresholdPercent = p.ClassBCumulativeThresholdPercent,
            ObservationWindowDays = p.ObservationWindowDays,
            ObservationWindow = p.ObservationWindow,
            CostValuationBasis = p.CostValuationBasis,
            WeightAcv = p.WeightAcv,
            WeightPickFrequency = p.WeightPickFrequency,
            WeightUnitVelocity = p.WeightUnitVelocity,
            WeightOrderLines = p.WeightOrderLines,
            Version = p.Version,
            EffectiveFromUtc = p.EffectiveFromUtc,
            EffectiveToUtc = p.EffectiveToUtc,
            IsActive = p.IsActive
        }).ToList();
    }

    public async Task<AbcClassificationSummaryDto> GetAbcClassificationSummaryAsync(
        Guid facilityId,
        Guid? clientId = null,
        AbcClassificationCriteria? criteria = null,
        int? version = null,
        CancellationToken cancellationToken = default,
        VelocityObservationWindow? window = null,
        string? currency = null)
    {
        ValidateFacilityAccess(facilityId);
        if (clientId.HasValue) ValidateTenantAccess(clientId.Value);

        var query = _dbContext.SkuVelocityClassificationRecords
            .AsNoTracking()
            .Where(r => r.FacilityId == facilityId && r.RecordType == SkuClassificationRecordType.AbcParetoStratification);

        if (_currentUser.TenantId.HasValue)
        {
            query = query.Where(r => r.ClientId == _currentUser.TenantId.Value);
        }
        else if (clientId.HasValue)
        {
            query = query.Where(r => r.ClientId == clientId.Value);
        }

        if (criteria.HasValue)
        {
            query = query.Where(r => r.CriteriaUsed == criteria.Value);
        }

        if (window.HasValue)
        {
            query = query.Where(r => r.ObservationWindow == window.Value);
        }

        if (!string.IsNullOrWhiteSpace(currency))
        {
            var normCurr = currency.Trim().ToUpperInvariant();
            query = query.Where(r => r.CurrencyCode == normCurr);
        }

        int targetVersion = version ?? (await query.MaxAsync(r => (int?)r.Version, cancellationToken) ?? 1);
        query = query.Where(r => r.Version == targetVersion);

        var records = await query.ToListAsync(cancellationToken);
        if (records.Count == 0)
        {
            return new AbcClassificationSummaryDto
            {
                FacilityId = facilityId,
                ClientId = clientId,
                CriteriaUsed = criteria ?? AbcClassificationCriteria.AnnualConsumptionValue,
                CostValuationBasis = InventoryValuationBasis.UnitCost,
                ClassAThresholdPercent = 80.00m,
                ClassBThresholdPercent = 95.00m,
                ObservationWindowDays = 365,
                TotalSkus = 0,
                CalculatedAtUtc = DateTime.UtcNow,
                Version = targetVersion,
                HasPositiveConsumptionValue = false,
                PortfolioConsumptionStatus = "NoPositiveConsumptionValue"
            };
        }

        var firstRecord = records.First();
        var policy = firstRecord.PolicyId.HasValue
            ? await _dbContext.AbcClassificationPolicies.AsNoTracking().FirstOrDefaultAsync(p => p.Id == firstRecord.PolicyId.Value, cancellationToken)
            : null;

        int totalSkus = records.Count;
        int classACount = records.Count(r => r.AbcClass == AbcClassificationCategory.ClassA);
        int classBCount = records.Count(r => r.AbcClass == AbcClassificationCategory.ClassB);
        int classCCount = records.Count(r => r.AbcClass == AbcClassificationCategory.ClassC);

        decimal totalPeriodVal = records.Sum(r => r.PeriodDemandValue > 0m ? r.PeriodDemandValue : r.TotalDemandValue);
        decimal totalAnnualVal = records.Sum(r => r.AnnualizedConsumptionValue > 0m ? r.AnnualizedConsumptionValue : r.TotalDemandValue);

        decimal classAVal = records.Where(r => r.AbcClass == AbcClassificationCategory.ClassA).Sum(r => r.AnnualizedConsumptionValue > 0m ? r.AnnualizedConsumptionValue : r.TotalDemandValue);
        decimal classBVal = records.Where(r => r.AbcClass == AbcClassificationCategory.ClassB).Sum(r => r.AnnualizedConsumptionValue > 0m ? r.AnnualizedConsumptionValue : r.TotalDemandValue);
        decimal classCVal = records.Where(r => r.AbcClass == AbcClassificationCategory.ClassC).Sum(r => r.AnnualizedConsumptionValue > 0m ? r.AnnualizedConsumptionValue : r.TotalDemandValue);
        decimal totalVal = totalAnnualVal > 0m ? totalAnnualVal : (classAVal + classBVal + classCVal);

        bool hasPositive = totalVal > 0m || totalPeriodVal > 0m;

        var abcFacTz = await GetFacilityTimezoneAsync(facilityId, cancellationToken);
        var abcFacLocalDate = ConvertUtcToFacilityLocalDate(firstRecord.CalculatedAtUtc != default ? firstRecord.CalculatedAtUtc : DateTime.UtcNow, abcFacTz);

        // P751B-F01: Use persisted calculation-time CurrencyCode & ValuationStatus.
        // Never relabel historical pre-migration records using current catalog currency!
        var enrichedAbc = records.Select(r =>
        {
            var annVal = r.AnnualizedConsumptionValue > 0m ? r.AnnualizedConsumptionValue : r.TotalDemandValue;
            bool hasPersistedProvenance = !string.IsNullOrWhiteSpace(r.CurrencyCode) || !string.IsNullOrWhiteSpace(r.ValuationStatus);
            var cur = !string.IsNullOrWhiteSpace(r.CurrencyCode)
                ? r.CurrencyCode.Trim().ToUpperInvariant()
                : (hasPersistedProvenance ? "UNSPECIFIED" : "HISTORICAL_UNVERIFIED");
            var valStatus = !string.IsNullOrWhiteSpace(r.ValuationStatus)
                ? r.ValuationStatus!
                : "HistoricalProvenanceUnavailable";
            var unpriced = valStatus is "CostUnavailable" or "CurrencyUnspecified" or "MovementCurrencyUnavailable" || (!hasPersistedProvenance && annVal <= 0m);
            return new { Record = r, Currency = cur, AnnVal = annVal, Unpriced = unpriced, ValStatus = valStatus };
        }).ToList();

        var abcCurrencies = enrichedAbc
            .Where(x => x.Currency != "UNSPECIFIED" && x.Currency != "HISTORICAL_UNVERIFIED")
            .Select(x => x.Currency)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
            .ToList();
        bool abcMixed = abcCurrencies.Count > 1;
        string? abcEffCurrency = abcCurrencies.Count == 1 ? abcCurrencies[0] : null;
        int abcUnpricedCount = enrichedAbc.Count(x => x.Unpriced);
        bool hasHistoricalUnverified = enrichedAbc.Any(x => x.Currency == "HISTORICAL_UNVERIFIED");
        var abcPartitions = enrichedAbc
            .GroupBy(x => x.Currency)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var unpricedInGroup = g.Count(x => x.Unpriced);
                var pricedInGroup = g.Where(x => !x.Unpriced).ToList();
                return new CurrencyValuationPartitionDto
                {
                    Currency = g.Key,
                    SkuCount = g.Count(),
                    TotalUnits = g.Sum(x => x.Record.TotalUnitsDemanded),
                    TotalInventoryValue = pricedInGroup.Count > 0 ? pricedInGroup.Sum(x => x.AnnVal) : (decimal?)null,
                    ClassAValue = pricedInGroup.Where(x => x.Record.AbcClass == AbcClassificationCategory.ClassA).Sum(x => x.AnnVal),
                    ClassBValue = pricedInGroup.Where(x => x.Record.AbcClass == AbcClassificationCategory.ClassB).Sum(x => x.AnnVal),
                    ClassCValue = pricedInGroup.Where(x => x.Record.AbcClass == AbcClassificationCategory.ClassC).Sum(x => x.AnnVal),
                    ClassACount = g.Count(x => x.Record.AbcClass == AbcClassificationCategory.ClassA),
                    ClassBCount = g.Count(x => x.Record.AbcClass == AbcClassificationCategory.ClassB),
                    ClassCCount = g.Count(x => x.Record.AbcClass == AbcClassificationCategory.ClassC),
                    CostUnavailableSkuCount = unpricedInGroup
                };
            })
            .ToList();
        string abcValStatus = abcMixed
            ? "MixedCurrencyPartitioned"
            : (hasHistoricalUnverified
                ? "HistoricalProvenanceUnavailable"
                : (abcUnpricedCount == 0 ? "Complete" : (abcUnpricedCount >= totalSkus ? "Unavailable" : "Partial")));

        return new AbcClassificationSummaryDto
        {
            FacilityId = facilityId,
            ClientId = clientId,
            PolicyUsedId = policy?.Id ?? firstRecord.PolicyId,
            PolicyName = policy?.Name ?? "Standard ABC Policy",
            CriteriaUsed = firstRecord.CriteriaUsed,
            CostValuationBasis = firstRecord.ValuationBasisUsed ?? policy?.CostValuationBasis ?? InventoryValuationBasis.UnitCost,
            ClassAThresholdPercent = firstRecord.ClassAThresholdPercent ?? policy?.ClassACumulativeThresholdPercent ?? 80.00m,
            ClassBThresholdPercent = firstRecord.ClassBThresholdPercent ?? policy?.ClassBCumulativeThresholdPercent ?? 95.00m,
            ObservationWindowDays = (int)firstRecord.ObservationWindow,
            TotalSkus = totalSkus,
            ClassACount = classACount,
            ClassBCount = classBCount,
            ClassCCount = classCCount,
            ClassAPercentOfSkus = totalSkus > 0 ? Math.Round((decimal)classACount / totalSkus * 100m, 2) : 0m,
            ClassBPercentOfSkus = totalSkus > 0 ? Math.Round((decimal)classBCount / totalSkus * 100m, 2) : 0m,
            ClassCPercentOfSkus = totalSkus > 0 ? Math.Round((decimal)classCCount / totalSkus * 100m, 2) : 0m,
            ClassAValue = abcMixed ? 0m : classAVal,
            ClassBValue = abcMixed ? 0m : classBVal,
            ClassCValue = abcMixed ? 0m : classCVal,
            TotalPortfolioValue = abcMixed ? 0m : totalVal,
            AuthoritativeTotalPortfolioValue = (abcMixed || hasHistoricalUnverified || abcEffCurrency == null || abcUnpricedCount >= totalSkus) ? (decimal?)null : totalVal,
            PeriodPortfolioValue = abcMixed ? 0m : totalPeriodVal,
            AnnualizedPortfolioValue = abcMixed ? 0m : totalAnnualVal,
            ClassAValuePercent = (!abcMixed && totalVal > 0) ? Math.Round(classAVal / totalVal * 100m, 2) : 0m,
            ClassBValuePercent = (!abcMixed && totalVal > 0) ? Math.Round(classBVal / totalVal * 100m, 2) : 0m,
            ClassCValuePercent = (!abcMixed && totalVal > 0) ? Math.Round(classCVal / totalVal * 100m, 2) : 0m,
            CalculatedAtUtc = firstRecord.CalculatedAtUtc,
            Version = targetVersion,
            ClassificationRunId = firstRecord.ClassificationRunId,
            HasPositiveConsumptionValue = hasPositive,
            PortfolioConsumptionStatus = abcMixed ? "MixedCurrencyPartitioned" : (hasPositive ? "PositiveConsumption" : "NoPositiveConsumptionValue"),
            EffectiveCurrency = abcEffCurrency,
            IsMixedCurrency = abcMixed,
            CostUnavailableSkuCount = abcUnpricedCount,
            HasCompleteValuation = !abcMixed && abcUnpricedCount == 0,
            ValuationStatus = abcValStatus,
            CurrencyPartitions = abcPartitions,
            FacilityTimezone = abcFacTz,
            FacilityLocalDate = abcFacLocalDate
        };
    }

    public async Task<IReadOnlyList<AbcRankedSkuDto>> GetAbcRankedSkusAsync(
        Guid facilityId,
        Guid? clientId = null,
        AbcClassificationCategory? abcClass = null,
        AbcClassificationCriteria? criteria = null,
        int? version = null,
        int pageNumber = 1,
        int pageSize = 50,
        CancellationToken cancellationToken = default,
        VelocityObservationWindow? window = null,
        string? currency = null)
    {
        ValidateFacilityAccess(facilityId);
        if (clientId.HasValue) ValidateTenantAccess(clientId.Value);

        var query = _dbContext.SkuVelocityClassificationRecords
            .AsNoTracking()
            .Where(r => r.FacilityId == facilityId && r.RecordType == SkuClassificationRecordType.AbcParetoStratification);

        if (_currentUser.TenantId.HasValue)
        {
            query = query.Where(r => r.ClientId == _currentUser.TenantId.Value);
        }
        else if (clientId.HasValue)
        {
            query = query.Where(r => r.ClientId == clientId.Value);
        }

        if (criteria.HasValue)
        {
            query = query.Where(r => r.CriteriaUsed == criteria.Value);
        }

        if (window.HasValue)
        {
            query = query.Where(r => r.ObservationWindow == window.Value);
        }

        if (!string.IsNullOrWhiteSpace(currency))
        {
            var normCurr = currency.Trim().ToUpperInvariant();
            query = query.Where(r => r.CurrencyCode == normCurr);
        }

        if (abcClass.HasValue)
        {
            query = query.Where(r => r.AbcClass == abcClass.Value);
        }

        int targetVersion = version ?? (await query.MaxAsync(r => (int?)r.Version, cancellationToken) ?? 1);
        query = query.Where(r => r.Version == targetVersion);

        int skip = Math.Max(0, (pageNumber - 1) * pageSize);
        var pagedRecords = await query
            .OrderBy(r => r.RankInPortfolio > 0 ? r.RankInPortfolio : int.MaxValue)
            .ThenBy(r => r.CumulativePercentage)
            .ThenBy(r => r.Sku)
            .Skip(skip)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        var itemIds = pagedRecords.Select(r => r.ItemId).Distinct().ToList();
        var itemCatalog = await _dbContext.Items
            .AsNoTracking()
            .Where(i => itemIds.Contains(i.Id))
            .ToDictionaryAsync(i => i.Id, cancellationToken);

        return pagedRecords.Select(r =>
        {
            var item = itemCatalog.TryGetValue(r.ItemId, out var foundItem) ? foundItem : null;
            decimal primaryMetric = r.CriteriaUsed switch
            {
                AbcClassificationCriteria.AnnualConsumptionValue => r.AnnualizedConsumptionValue > 0m ? r.AnnualizedConsumptionValue : r.TotalDemandValue,
                AbcClassificationCriteria.PickFrequency => r.TotalPickTasksCount,
                AbcClassificationCriteria.UnitVelocity => r.TotalUnitsDemanded,
                AbcClassificationCriteria.OrderLineContribution => r.OrderLinesCount,
                AbcClassificationCriteria.WeightedComposite => r.CompositeScore,
                _ => r.AnnualizedConsumptionValue > 0m ? r.AnnualizedConsumptionValue : r.TotalDemandValue
            };

            bool hasPersistedProvenance = !string.IsNullOrWhiteSpace(r.ValuationStatus) || !string.IsNullOrWhiteSpace(r.CurrencyCode);
            bool isUnavailableStatus = r.ValuationStatus is "CostUnavailable" or "CurrencyUnspecified" or "MovementCurrencyUnavailable";
            bool isUnpricedOrLegacy = !hasPersistedProvenance || isUnavailableStatus;

            return new AbcRankedSkuDto
            {
                ItemId = r.ItemId,
                Sku = r.Sku,
                Description = item?.Description ?? r.Sku,
                Rank = r.RankInPortfolio,
                AbcClass = r.AbcClass,
                PeriodDemandValue = r.PeriodDemandValue > 0m ? r.PeriodDemandValue : r.TotalDemandValue,
                AnnualizedConsumptionValue = r.AnnualizedConsumptionValue > 0m ? r.AnnualizedConsumptionValue : r.TotalDemandValue,
                TotalUnitsDemanded = r.TotalUnitsDemanded,
                TotalPickTasksCount = r.TotalPickTasksCount,
                OrderLinesCount = r.OrderLinesCount,
                CompositeScore = r.CompositeScore,
                PrimaryMetricValue = primaryMetric,
                CumulativeContributionPercent = r.CumulativePercentage,
                InventoryTurnoverRatio = r.InventoryTurnoverRatio,
                DaysOfSupply = r.DaysOfSupply,
                CurrentOnHandUnits = r.CurrentOnHandUnits,
                // P751B-F01-R01: Return persisted calculation-time authoritative unit cost; never substitute current catalog item.UnitPrice.
                UnitCost = isUnpricedOrLegacy ? 0m : (r.AuthoritativeUnitCost ?? 0m),
                AuthoritativeUnitCost = isUnpricedOrLegacy ? (decimal?)null : r.AuthoritativeUnitCost,
                AuthoritativeAnnualizedValue = isUnpricedOrLegacy
                    ? (decimal?)null
                    : (r.AnnualizedConsumptionValue > 0m ? r.AnnualizedConsumptionValue : r.TotalDemandValue),
                Currency = hasPersistedProvenance ? r.CurrencyCode : null,
                IsCostUnavailable = isUnavailableStatus,
                IsUnrankedMonetary = r.RankInPortfolio == 0 && isUnavailableStatus,
                ValuationStatus = !string.IsNullOrWhiteSpace(r.ValuationStatus) ? r.ValuationStatus! : "HistoricalProvenanceUnavailable"
            };
        }).ToList();
    }

    public async Task<AbcMigrationAnalysisDto> GetAbcMigrationAnalysisAsync(
        Guid facilityId,
        Guid? clientId,
        int baseVersion,
        int targetVersion,
        CancellationToken cancellationToken = default,
        AbcClassificationCriteria? criteria = null,
        VelocityObservationWindow? window = null,
        string? currency = null)
    {
        ValidateFacilityAccess(facilityId);
        if (clientId.HasValue) ValidateTenantAccess(clientId.Value);

        var query = _dbContext.SkuVelocityClassificationRecords
            .AsNoTracking()
            .Where(r => r.FacilityId == facilityId &&
                        r.RecordType == SkuClassificationRecordType.AbcParetoStratification &&
                        (r.Version == baseVersion || r.Version == targetVersion));

        if (_currentUser.TenantId.HasValue)
        {
            query = query.Where(r => r.ClientId == _currentUser.TenantId.Value);
        }
        else if (clientId.HasValue)
        {
            query = query.Where(r => r.ClientId == clientId.Value);
        }

        if (criteria.HasValue)
        {
            query = query.Where(r => r.CriteriaUsed == criteria.Value);
        }

        if (window.HasValue)
        {
            query = query.Where(r => r.ObservationWindow == window.Value);
        }

        string? normalizedCurrency = string.IsNullOrWhiteSpace(currency) ? null : currency.Trim().ToUpperInvariant();
        if (normalizedCurrency != null)
        {
            query = query.Where(r => r.CurrencyCode == normalizedCurrency);
        }

        var allRecords = await query.ToListAsync(cancellationToken);

        var baseList = allRecords.Where(r => r.Version == baseVersion).ToList();
        var targetList = allRecords.Where(r => r.Version == targetVersion).ToList();

        // P751B-F01 / F03: Verify criteria, observation window, and currency partition compatibility
        if (baseList.Count > 0 && targetList.Count > 0)
        {
            var baseCriteria = baseList.Select(r => r.CriteriaUsed).Distinct().ToList();
            var targetCriteria = targetList.Select(r => r.CriteriaUsed).Distinct().ToList();
            var baseWindows = baseList.Select(r => r.ObservationWindow).Distinct().ToList();
            var targetWindows = targetList.Select(r => r.ObservationWindow).Distinct().ToList();
            var allCurrencies = allRecords.Where(r => !string.IsNullOrWhiteSpace(r.CurrencyCode)).Select(r => r.CurrencyCode!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            bool isMonetary = baseCriteria.Any(c => c is AbcClassificationCriteria.AnnualConsumptionValue or AbcClassificationCriteria.WeightedComposite) ||
                              targetCriteria.Any(c => c is AbcClassificationCriteria.AnnualConsumptionValue or AbcClassificationCriteria.WeightedComposite);

            if (baseCriteria.Count > 1 || targetCriteria.Count > 1 || baseCriteria[0] != targetCriteria[0])
            {
                return new AbcMigrationAnalysisDto
                {
                    FacilityId = facilityId,
                    ClientId = clientId,
                    BaseVersion = baseVersion,
                    TargetVersion = targetVersion,
                    IsCompatible = false,
                    IncompatibilityReason = "Selected versions use different ABC classification criteria. Filter by a single criteria to compare migration."
                };
            }

            if (baseWindows.Count > 1 || targetWindows.Count > 1 || baseWindows[0] != targetWindows[0])
            {
                return new AbcMigrationAnalysisDto
                {
                    FacilityId = facilityId,
                    ClientId = clientId,
                    BaseVersion = baseVersion,
                    TargetVersion = targetVersion,
                    IsCompatible = false,
                    IncompatibilityReason = "Selected versions use different observation windows. Filter by a single observation window to compare migration."
                };
            }

            if (isMonetary && normalizedCurrency == null && allCurrencies.Count > 1)
            {
                return new AbcMigrationAnalysisDto
                {
                    FacilityId = facilityId,
                    ClientId = clientId,
                    BaseVersion = baseVersion,
                    TargetVersion = targetVersion,
                    IsCompatible = false,
                    CriteriaUsed = targetCriteria[0],
                    ObservationWindow = targetWindows[0],
                    IncompatibilityReason = $"Mixed currency partitions ({string.Join(", ", allCurrencies)}) cannot be combined in monetary migration analysis. Select a specific currency partition."
                };
            }
        }

        var baseRecords = baseList.GroupBy(r => r.ItemId).ToDictionary(g => g.Key, g => g.First());
        var targetRecords = targetList.GroupBy(r => r.ItemId).ToDictionary(g => g.Key, g => g.First());

        var evaluatedItemIds = baseRecords.Keys.Union(targetRecords.Keys).Distinct().ToList();
        var migrationItems = new List<AbcSkuMigrationItemDto>();

        int promotions = 0;
        int demotions = 0;
        int unchanged = 0;

        foreach (var itemId in evaluatedItemIds)
        {
            baseRecords.TryGetValue(itemId, out var baseRec);
            targetRecords.TryGetValue(itemId, out var targetRec);

            if (baseRec == null && targetRec == null) continue;

            var baseClass = baseRec?.AbcClass ?? AbcClassificationCategory.ClassC;
            var targetClass = targetRec?.AbcClass ?? AbcClassificationCategory.ClassC;
            int baseRank = baseRec?.RankInPortfolio ?? 0;
            int targetRank = targetRec?.RankInPortfolio ?? 0;
            int rankDelta = baseRank - targetRank; // Positive = improved rank

            string migrationType;
            string reason;

            // Class A (1) is best, Class B (2) middle, Class C (3) lowest
            if ((int)targetClass < (int)baseClass)
            {
                migrationType = "Promoted";
                promotions++;
                reason = $"Promoted from {baseClass} to {targetClass} (Rank moved from #{baseRank} to #{targetRank})";
            }
            else if ((int)targetClass > (int)baseClass)
            {
                migrationType = "Demoted";
                demotions++;
                reason = $"Demoted from {baseClass} to {targetClass} (Rank moved from #{baseRank} to #{targetRank})";
            }
            else
            {
                migrationType = "Unchanged";
                unchanged++;
                reason = $"Maintained {targetClass} status (Rank #{targetRank}, previously #{baseRank})";
            }

            migrationItems.Add(new AbcSkuMigrationItemDto
            {
                ItemId = itemId,
                Sku = targetRec?.Sku ?? baseRec?.Sku ?? string.Empty,
                BaseClass = baseClass,
                TargetClass = targetClass,
                BaseRank = baseRank,
                TargetRank = targetRank,
                RankDelta = rankDelta,
                BaseCumulativePercent = baseRec?.CumulativePercentage ?? 0m,
                TargetCumulativePercent = targetRec?.CumulativePercentage ?? 0m,
                MigrationType = migrationType,
                ChangeReason = reason
            });
        }

        return new AbcMigrationAnalysisDto
        {
            FacilityId = facilityId,
            ClientId = clientId,
            BaseVersion = baseVersion,
            TargetVersion = targetVersion,
            TotalEvaluatedSkus = evaluatedItemIds.Count,
            PromotionsCount = promotions,
            DemotionsCount = demotions,
            UnchangedCount = unchanged,
            Migrations = migrationItems.OrderBy(m => m.TargetRank > 0 ? m.TargetRank : int.MaxValue).ToList()
        };
    }

    #endregion

    #region Phase 6.3.6 Dynamic Inventory Heatmaps and Inventory Health Dashboard

    public async Task<UnifiedInventoryHealthDashboardDto> GetUnifiedInventoryHealthDashboardAsync(
        Guid facilityId,
        Guid? clientId = null,
        DateTime? asOfDateUtc = null,
        CancellationToken cancellationToken = default)
    {
        ValidateFacilityAccess(facilityId);

        bool isClientPortalUser = !_currentUser.IsStaff && !_currentUser.IsSuperAdmin && _currentUser.TenantId.HasValue;
        if (isClientPortalUser)
        {
            clientId = _currentUser.TenantId!.Value;
        }

        if (clientId.HasValue)
        {
            ValidateTenantAccess(clientId.Value);
        }

        var facility = await _dbContext.Facilities
            .AsNoTracking()
            .FirstOrDefaultAsync(f => f.Id == facilityId, cancellationToken);

        if (facility == null)
        {
            throw new EntityNotFoundException("Facility", facilityId);
        }

        string? clientCode = null;
        string? clientName = null;
        if (clientId.HasValue)
        {
            var client = await _dbContext.Clients
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == clientId.Value, cancellationToken);
            clientCode = client?.AccountCode;
            clientName = client?.CompanyName;
        }

        var asOf = DateTime.SpecifyKind((asOfDateUtc ?? DateTime.UtcNow).Date, DateTimeKind.Utc);

        // 1. Aging & Expiry Subsystem
        var agingSummary = await GetInventoryHealthSummaryAsync(facilityId, asOfDateUtc, clientId, cancellationToken);

        decimal activeStockValue = Math.Max(0m, agingSummary.TotalInventoryValue - agingSummary.DeadStockValue - agingSummary.ExpiredStockValue);
        decimal holdingCostRate = 0.18m; // Standard 18% annual carrying cost rate
        decimal holdingCostExposure = Math.Round(agingSummary.DeadStockValue * holdingCostRate, 2);

        var unifiedAging = new UnifiedAgingExpirySummaryDto
        {
            TotalInventoryValue = agingSummary.TotalInventoryValue,
            ActiveStockValue = activeStockValue,
            AgedStockValue = agingSummary.AgingBuckets.Where(b => b.Bucket != InventoryAgingBucket.Current_0_30).Sum(b => b.TotalValue),
            SlowMovingStockValue = agingSummary.SlowMovingValue,
            NonMovingStockValue = agingSummary.AgingBuckets.Where(b => b.Bucket == InventoryAgingBucket.SlowMoving_91_180 || b.Bucket == InventoryAgingBucket.Dormant_181_365).Sum(b => b.TotalValue),
            DeadStockValue = agingSummary.DeadStockValue,
            ExpiredStockValue = agingSummary.ExpiredStockValue,
            NearExpiryStockValue = agingSummary.NearExpiryStockValue,
            DeadStockRatioPercent = agingSummary.DeadStockRatioPercent,
            EstimatedAnnualHoldingCostExposure = holdingCostExposure,
            TotalAgedUnits = agingSummary.AgingBuckets.Where(b => b.Bucket != InventoryAgingBucket.Current_0_30).Sum(b => b.TotalUnits),
            TotalDeadStockUnits = agingSummary.DeadStockUnitsCount,
            DeadStockSkuCount = agingSummary.DeadStockSkuCount,
            ExpiredLotCount = agingSummary.ExpiredLotCount,
            NearExpiryLotCount = agingSummary.NearExpiryLotCount
        };

        // 2. Space & Capacity Subsystem
        UnifiedSpaceCapacitySummaryDto unifiedSpace;
        DateTime? spaceSnapshotDateUtc = null;
        if (!isClientPortalUser)
        {
            var spaceSummary = await GetFacilitySpaceUtilizationSummaryAsync(facilityId, asOfDateUtc, cancellationToken);
            spaceSnapshotDateUtc = asOf;
            unifiedSpace = new UnifiedSpaceCapacitySummaryDto
            {
                TotalPhysicalCbm = spaceSummary.TotalPhysicalCbm,
                TotalUsableCbm = spaceSummary.TotalUsableCbm,
                TotalOccupiedCbm = spaceSummary.TotalOccupiedCbm,
                AvailableCbm = spaceSummary.TotalAvailableCbm,
                CubeUtilizationPercent = spaceSummary.CubeFillPercent,
                TotalPalletPositions = spaceSummary.TotalPhysicalPalletPositions,
                OccupiedPalletPositions = spaceSummary.TotalOccupiedPalletPositions,
                AvailablePalletPositions = spaceSummary.TotalAvailablePalletPositions,
                PalletOccupancyPercent = spaceSummary.PalletOccupancyPercent,
                OverCapacityLocationsCount = spaceSummary.OverCapacityLocationsCount,
                BlockedLocationsCount = spaceSummary.BlockedLocationsCount,
                WeightConstrainedLocationsCount = spaceSummary.WeightConstrainedLocationsCount,
                TotalLocationsEvaluated = spaceSummary.TotalLocationsCount
            };
        }
        else
        {
            unifiedSpace = new UnifiedSpaceCapacitySummaryDto
            {
                TotalPhysicalCbm = agingSummary.TotalOccupiedCbm,
                TotalUsableCbm = agingSummary.TotalOccupiedCbm,
                TotalOccupiedCbm = agingSummary.TotalOccupiedCbm,
                AvailableCbm = 0m,
                CubeUtilizationPercent = 100m,
                TotalPalletPositions = (int)Math.Ceiling(agingSummary.TotalPalletFootprint),
                OccupiedPalletPositions = (int)Math.Ceiling(agingSummary.TotalPalletFootprint),
                AvailablePalletPositions = 0,
                PalletOccupancyPercent = 100m,
                OverCapacityLocationsCount = 0,
                BlockedLocationsCount = 0,
                WeightConstrainedLocationsCount = 0,
                TotalLocationsEvaluated = 0
            };
        }

        // 3. Velocity & Turnover Subsystem
        var velocitySummary = await GetSkuVelocitySummaryAsync(facilityId, clientId, VelocityObservationWindow.Days90, cancellationToken);

        var velocityRecordsQuery = _dbContext.SkuVelocityClassificationRecords
            .AsNoTracking()
            .Where(r => r.FacilityId == facilityId &&
                        r.RecordType == SkuClassificationRecordType.VelocityOperational &&
                        r.ObservationWindow == VelocityObservationWindow.Days90);

        if (clientId.HasValue)
        {
            velocityRecordsQuery = velocityRecordsQuery.Where(r => r.ClientId == clientId.Value);
        }

        var velocityRecords = await velocityRecordsQuery.ToListAsync(cancellationToken);

        decimal totalUnitsDemanded = velocityRecords.Sum(r => r.TotalUnitsDemanded);
        int totalPickTasks = velocityRecords.Sum(r => r.TotalPickTasksCount);
        decimal avgDos = velocityRecords.Any(r => r.DaysOfSupply > 0m)
            ? Math.Round(velocityRecords.Where(r => r.DaysOfSupply > 0m).Average(r => r.DaysOfSupply), 1)
            : 0m;

        decimal fastRatio = velocitySummary.TotalTrackedSkus > 0
            ? Math.Round((decimal)velocitySummary.FastMovingCount / velocitySummary.TotalTrackedSkus * 100m, 2)
            : 0m;

        var unifiedVelocity = new UnifiedVelocitySummaryDto
        {
            ObservationWindow = VelocityObservationWindow.Days90,
            TotalUnitsDemanded = totalUnitsDemanded,
            TotalPickTasksCount = totalPickTasks,
            FastMovingSkusCount = velocitySummary.FastMovingCount,
            MediumMovingSkusCount = velocitySummary.MediumMovingCount,
            SlowMovingSkusCount = velocitySummary.SlowMovingCount,
            NonMovingSkusCount = velocitySummary.NonMovingCount,
            DeadStockSkusCount = velocitySummary.DeadStockCount,
            FastMovingSkuRatioPercent = fastRatio,
            PortfolioTurnoverRatio = velocitySummary.OverallTurnoverRatio,
            AverageDaysOfSupply = avgDos
        };

        // 4. ABC Pareto Subsystem
        var abcSummary = await GetAbcClassificationSummaryAsync(facilityId, clientId, cancellationToken: cancellationToken);
        var topClassASkus = await GetAbcRankedSkusAsync(
            facilityId, clientId, abcClass: AbcClassificationCategory.ClassA, pageSize: 5, cancellationToken: cancellationToken);

        var unifiedAbc = new UnifiedAbcSummaryDto
        {
            CriteriaUsed = abcSummary.CriteriaUsed,
            TotalEvaluatedSkus = abcSummary.TotalSkus,
            ClassACount = abcSummary.ClassACount,
            ClassBCount = abcSummary.ClassBCount,
            ClassCCount = abcSummary.ClassCCount,
            ClassAPercentOfSkus = abcSummary.ClassAPercentOfSkus,
            ClassAValuePercent = abcSummary.ClassAValuePercent,
            ClassBValuePercent = abcSummary.ClassBValuePercent,
            ClassCValuePercent = abcSummary.ClassCValuePercent,
            TotalPortfolioAnnualizedValue = abcSummary.TotalPortfolioValue,
            TopClassASkus = topClassASkus,
            Version = abcSummary.Version,
            ClassificationRunId = abcSummary.ClassificationRunId
        };

        // 5. Stock Risk & Reorder Preview Subsystem
        int stockoutRiskCount = velocityRecords.Count(r => r.DaysOfSupply > 0m && r.DaysOfSupply < 7.0m && r.TotalUnitsDemanded > 0m);
        int overstockRiskCount = velocityRecords.Count(r => r.DaysOfSupply > 180.0m && r.TotalUnitsDemanded > 0m);

        int criticalAlerts = stockoutRiskCount + agingSummary.ExpiredLotCount;
        int highAlerts = agingSummary.DeadStockSkuCount + unifiedSpace.OverCapacityLocationsCount;
        int mediumAlerts = agingSummary.NearExpiryLotCount + overstockRiskCount;
        int lowAlerts = velocitySummary.SlowMovingCount + unifiedSpace.BlockedLocationsCount;

        var unifiedRisk = new UnifiedStockRiskSummaryDto
        {
            TotalAlertsCount = criticalAlerts + highAlerts + mediumAlerts + lowAlerts,
            CriticalAlertsCount = criticalAlerts,
            HighAlertsCount = highAlerts,
            MediumAlertsCount = mediumAlerts,
            LowAlertsCount = lowAlerts,
            StockoutRiskSkusCount = stockoutRiskCount,
            OverstockRiskSkusCount = overstockRiskCount,
            DeadStockRiskSkusCount = agingSummary.DeadStockSkuCount,
            ExpiryRiskLotsCount = agingSummary.ExpiredLotCount + agingSummary.NearExpiryLotCount
        };

        // 6. Overall Composite Health Score Calculation (0.0 to 100.0)
        // INV-H-03: Prevent double-counting between dead stock and expired stock
        decimal unexpiredDeadStockValue = Math.Max(0m, agingSummary.DeadStockValue - agingSummary.ExpiredStockValue);
        decimal unexpiredDeadStockRatio = agingSummary.TotalInventoryValue > 0m
            ? (unexpiredDeadStockValue / agingSummary.TotalInventoryValue) * 100m
            : 0m;
        decimal deadStockPenalty = Math.Min(25.0m, Math.Round(unexpiredDeadStockRatio * 0.50m, 1));

        decimal expiredRatio = agingSummary.TotalInventoryValue > 0m
            ? (agingSummary.ExpiredStockValue / agingSummary.TotalInventoryValue) * 100m
            : 0m;
        decimal expiredPenalty = Math.Min(30.0m, Math.Round(expiredRatio * 1.50m, 1));
        decimal overcapPenalty = Math.Min(15.0m, unifiedSpace.OverCapacityLocationsCount * 2.0m);
        decimal spaceCongestionPenalty = 0m;
        if (unifiedSpace.CubeUtilizationPercent > 90m)
        {
            spaceCongestionPenalty = Math.Min(10.0m, (unifiedSpace.CubeUtilizationPercent - 90m) * 1.0m);
        }
        else if (unifiedSpace.CubeUtilizationPercent < 30m && unifiedSpace.TotalLocationsEvaluated > 0)
        {
            spaceCongestionPenalty = Math.Min(5.0m, (30m - unifiedSpace.CubeUtilizationPercent) * 0.20m);
        }
        decimal stockoutPenalty = Math.Min(20.0m, stockoutRiskCount * 2.0m);

        decimal totalDeductions = deadStockPenalty + expiredPenalty + overcapPenalty + spaceCongestionPenalty + stockoutPenalty;
        decimal rawHealthScore = Math.Round(Math.Clamp(100.0m - totalDeductions, 0.0m, 100.0m), 1);

        // INV-H-02: Handle Empty Facilities and Missing Projections explicitly
        bool isEmptyFacility = agingSummary.TotalActiveSkus == 0 && agingSummary.TotalUnitsOnHand == 0;
        string scoreStatus;
        string grade;
        string explanation;

        if (isEmptyFacility)
        {
            rawHealthScore = 0m;
            totalDeductions = 0m;
            scoreStatus = "NoInventory";
            grade = "NoInventory";
            explanation = "Facility contains no active inventory records.";
        }
        else
        {
            scoreStatus = "Scored";
            grade = rawHealthScore switch
            {
                >= 90.0m => "A (Pristine)",
                >= 80.0m => "B (Good)",
                >= 70.0m => "C (Fair)",
                >= 60.0m => "D (At Risk)",
                _ => "F (Critical)"
            };
            explanation = $"Operational health score {rawHealthScore}/100.0 (Grade {grade}) with {totalDeductions} total penalty points deducted.";
        }

        var breakdown = new HealthScoreBreakdownDto
        {
            BaseScore = 100.0m,
            DeadStockPenalty = deadStockPenalty,
            ExpiredStockPenalty = expiredPenalty,
            OverCapacityPenalty = overcapPenalty,
            SpaceCongestionPenalty = spaceCongestionPenalty,
            StockoutRiskPenalty = stockoutPenalty,
            TotalDeductions = totalDeductions,
            FinalScore = rawHealthScore,
            ScoreStatus = scoreStatus,
            Explanation = explanation
        };

        // 7. Freshness Metadata & Clock Skew Calculation
        var nowUtc = DateTime.UtcNow;
        var latestAgingSnapshotDate = await _dbContext.DailyInventoryAgingSnapshots
            .AsNoTracking()
            .Where(s => s.FacilityId == facilityId)
            .OrderByDescending(s => s.SnapshotDateUtc)
            .Select(s => (DateTime?)s.SnapshotDateUtc)
            .FirstOrDefaultAsync(cancellationToken);

        var latestSpaceSnapshotDate = await _dbContext.DailyLocationSpaceUtilizationRecords
            .AsNoTracking()
            .Where(s => s.FacilityId == facilityId)
            .OrderByDescending(s => s.SnapshotDateUtc)
            .Select(s => (DateTime?)s.SnapshotDateUtc)
            .FirstOrDefaultAsync(cancellationToken);

        var latestVelocityCalcDate = await _dbContext.SkuVelocityClassificationRecords
            .AsNoTracking()
            .Where(s => s.FacilityId == facilityId && s.RecordType == SkuClassificationRecordType.VelocityOperational)
            .OrderByDescending(s => s.CalculatedAtUtc)
            .Select(s => (DateTime?)s.CalculatedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);

        bool hasClockSkew = false;
        if (latestAgingSnapshotDate.HasValue && latestAgingSnapshotDate.Value > nowUtc.AddMinutes(10)) hasClockSkew = true;
        if (latestSpaceSnapshotDate.HasValue && latestSpaceSnapshotDate.Value > nowUtc.AddMinutes(10)) hasClockSkew = true;
        if (latestVelocityCalcDate.HasValue && latestVelocityCalcDate.Value > nowUtc.AddMinutes(10)) hasClockSkew = true;

        double? agingAgeHours = latestAgingSnapshotDate.HasValue ? Math.Max(0.0, Math.Round((nowUtc - latestAgingSnapshotDate.Value).TotalHours, 1)) : null;
        double? spaceAgeHours = latestSpaceSnapshotDate.HasValue ? Math.Max(0.0, Math.Round((nowUtc - latestSpaceSnapshotDate.Value).TotalHours, 1)) : null;
        double? velocityAgeHours = latestVelocityCalcDate.HasValue ? Math.Max(0.0, Math.Round((nowUtc - latestVelocityCalcDate.Value).TotalHours, 1)) : null;
        double? abcAgeHours = abcSummary.CalculatedAtUtc != default ? Math.Max(0.0, Math.Round((nowUtc - abcSummary.CalculatedAtUtc).TotalHours, 1)) : null;

        // INV-H-05: Preserve individual per-projection freshness states
        bool isAgingStale = latestAgingSnapshotDate == null || agingAgeHours > 24.0;
        bool isSpaceStale = (!isClientPortalUser) && (latestSpaceSnapshotDate == null || spaceAgeHours > 24.0);
        bool isVelocityStale = latestVelocityCalcDate == null || velocityAgeHours > 24.0;
        bool isAbcStale = abcSummary.CalculatedAtUtc == default || abcAgeHours > 24.0;

        var staleReasons = new List<string>();
        if (latestAgingSnapshotDate == null) staleReasons.Add("Aging snapshot missing");
        else if (agingAgeHours > 24.0) staleReasons.Add($"Aging snapshot is {agingAgeHours}h old (> 24h)");

        if (!isClientPortalUser)
        {
            if (latestSpaceSnapshotDate == null) staleReasons.Add("Space utilization snapshot missing");
            else if (spaceAgeHours > 24.0) staleReasons.Add($"Space utilization snapshot is {spaceAgeHours}h old (> 24h)");
        }

        if (latestVelocityCalcDate == null) staleReasons.Add("Velocity calculations missing");
        else if (velocityAgeHours > 24.0) staleReasons.Add($"Velocity calculation is {velocityAgeHours}h old (> 24h)");

        if (hasClockSkew) staleReasons.Add("Future-dated snapshot detected (clock skew)");

        bool isStale = isAgingStale || isSpaceStale || isVelocityStale || isAbcStale || hasClockSkew;
        string? stalenessReason = staleReasons.Count > 0 ? string.Join("; ", staleReasons) : null;

        var freshness = new InventoryHealthFreshnessMetadataDto
        {
            AgingSnapshotDateUtc = latestAgingSnapshotDate,
            AgingAgeHours = agingAgeHours,
            IsAgingStale = isAgingStale,
            SpaceSnapshotDateUtc = latestSpaceSnapshotDate,
            SpaceAgeHours = spaceAgeHours,
            IsSpaceStale = isSpaceStale,
            VelocityCalculatedAtUtc = latestVelocityCalcDate,
            VelocityAgeHours = velocityAgeHours,
            IsVelocityStale = isVelocityStale,
            AbcCalculatedAtUtc = abcSummary.CalculatedAtUtc != default ? abcSummary.CalculatedAtUtc : null,
            AbcAgeHours = abcAgeHours,
            AbcVersion = abcSummary.Version > 0 ? abcSummary.Version : null,
            IsAbcStale = isAbcStale,
            HasClockSkewDetected = hasClockSkew,
            IsStale = isStale,
            StalenessReason = stalenessReason
        };

        var unifiedTz = string.IsNullOrWhiteSpace(facility.Timezone) ? "UTC" : facility.Timezone.Trim();
        var unifiedLocalDate = ConvertUtcToFacilityLocalDate(nowUtc, unifiedTz);

        return new UnifiedInventoryHealthDashboardDto
        {
            FacilityId = facilityId,
            FacilityCode = facility.FacilityCode,
            FacilityName = facility.Name,
            ClientId = clientId,
            ClientCode = clientCode,
            ClientName = clientName,
            GeneratedAtUtc = nowUtc,
            FacilityTimezone = unifiedTz,
            FacilityLocalDate = unifiedLocalDate,
            TotalInventoryValuation = agingSummary.TotalInventoryValue,
            AuthoritativeTotalInventoryValuation = agingSummary.AuthoritativeTotalInventoryValue,
            EffectiveCurrency = agingSummary.EffectiveCurrency,
            IsMixedCurrency = agingSummary.IsMixedCurrency,
            CostUnavailableSkuCount = agingSummary.CostUnavailableSkuCount,
            HasCompleteValuation = agingSummary.HasCompleteValuation,
            ValuationStatus = agingSummary.ValuationStatus,
            CurrencyPartitions = agingSummary.CurrencyPartitions,
            TotalUnitsOnHand = agingSummary.TotalUnitsOnHand,
            TotalActiveSkusCount = agingSummary.TotalActiveSkus,
            SpaceUtilizationPercent = unifiedSpace.CubeUtilizationPercent,
            PalletOccupancyPercent = unifiedSpace.PalletOccupancyPercent,
            DeadStockValue = agingSummary.DeadStockValue,
            DeadStockRatioPercent = agingSummary.DeadStockRatioPercent,
            ExpiredStockValue = agingSummary.ExpiredStockValue,
            NearExpiryStockValue = agingSummary.NearExpiryStockValue,
            FastMovingSkuCount = unifiedVelocity.FastMovingSkusCount,
            FastMovingSkuRatioPercent = unifiedVelocity.FastMovingSkuRatioPercent,
            ClassASkuCount = unifiedAbc.ClassACount,
            ClassAValuePercent = unifiedAbc.ClassAValuePercent,
            OverallHealthScore = rawHealthScore,
            HealthScoreGrade = grade,
            ScoreStatus = scoreStatus,
            HealthScoreBreakdown = breakdown,
            AgingAndExpiry = unifiedAging,
            SpaceCapacity = unifiedSpace,
            VelocityAndMovement = unifiedVelocity,
            AbcPareto = unifiedAbc,
            StockRiskAlerts = unifiedRisk,
            Freshness = freshness
        };
    }

    #endregion

    #region Phase 6.3.6.2 Dynamic Warehouse Heatmap Domain

    public Task<IReadOnlyList<HeatmapColorScaleDefinitionDto>> GetHeatmapColorScalesAsync(
        CancellationToken cancellationToken = default)
    {
        var scales = new List<HeatmapColorScaleDefinitionDto>
        {
            new()
            {
                LayerType = HeatmapLayerType.CubeUtilization,
                LayerName = "Cubic Volume Utilization",
                Unit = "%",
                IsUncapped = true,
                Stops =
                [
                    new() { MinValue = 0m, MaxValue = 0m, ColorHex = "#E2E8F0", Label = "Empty (0%)", Tier = HeatmapVisualTier.Empty },
                    new() { MinValue = 0.01m, MaxValue = 50.0m, ColorHex = "#93C5FD", Label = "Underutilized (1-50%)", Tier = HeatmapVisualTier.Optimal },
                    new() { MinValue = 50.01m, MaxValue = 85.0m, ColorHex = "#22C55E", Label = "Optimal (51-85%)", Tier = HeatmapVisualTier.Optimal },
                    new() { MinValue = 85.01m, MaxValue = 100.0m, ColorHex = "#F59E0B", Label = "High Utilization (86-100%)", Tier = HeatmapVisualTier.High },
                    new() { MinValue = 100.01m, MaxValue = null, ColorHex = "#EF4444", Label = "Overcapacity (>100%)", Tier = HeatmapVisualTier.Critical }
                ]
            },
            new()
            {
                LayerType = HeatmapLayerType.PalletOccupancy,
                LayerName = "Pallet Position Occupancy",
                Unit = "%",
                IsUncapped = true,
                Stops =
                [
                    new() { MinValue = 0m, MaxValue = 0m, ColorHex = "#E2E8F0", Label = "Empty (0 Pallets)", Tier = HeatmapVisualTier.Empty },
                    new() { MinValue = 0.01m, MaxValue = 50.0m, ColorHex = "#93C5FD", Label = "Low Occupancy (1-50%)", Tier = HeatmapVisualTier.Optimal },
                    new() { MinValue = 50.01m, MaxValue = 85.0m, ColorHex = "#22C55E", Label = "Optimal Occupancy (51-85%)", Tier = HeatmapVisualTier.Optimal },
                    new() { MinValue = 85.01m, MaxValue = 100.0m, ColorHex = "#F59E0B", Label = "Full Occupancy (86-100%)", Tier = HeatmapVisualTier.High },
                    new() { MinValue = 100.01m, MaxValue = null, ColorHex = "#EF4444", Label = "Pallet Overcapacity (>100%)", Tier = HeatmapVisualTier.Critical }
                ]
            },
            new()
            {
                LayerType = HeatmapLayerType.MovementVelocity,
                LayerName = "SKU Movement Velocity",
                Unit = "Velocity Category",
                IsUncapped = false,
                Stops =
                [
                    new() { MinValue = 1m, MaxValue = 1m, ColorHex = "#10B981", Label = "Fast Moving (High Turn)", Tier = HeatmapVisualTier.Optimal },
                    new() { MinValue = 2m, MaxValue = 2m, ColorHex = "#3B82F6", Label = "Medium Moving (Normal)", Tier = HeatmapVisualTier.Optimal },
                    new() { MinValue = 3m, MaxValue = 3m, ColorHex = "#F59E0B", Label = "Slow Moving", Tier = HeatmapVisualTier.Elevated },
                    new() { MinValue = 4m, MaxValue = 4m, ColorHex = "#F97316", Label = "Non-Moving (Stagnant)", Tier = HeatmapVisualTier.High },
                    new() { MinValue = 5m, MaxValue = 5m, ColorHex = "#EF4444", Label = "Dead Stock (>365d)", Tier = HeatmapVisualTier.Critical }
                ]
            },
            new()
            {
                LayerType = HeatmapLayerType.AgingAndExpiry,
                LayerName = "Inventory Aging & Expiry Risk",
                Unit = "Days / Expiry",
                IsUncapped = false,
                Stops =
                [
                    new() { MinValue = 0m, MaxValue = 30m, ColorHex = "#10B981", Label = "Fresh (0-30 days)", Tier = HeatmapVisualTier.Optimal },
                    new() { MinValue = 31m, MaxValue = 90m, ColorHex = "#3B82F6", Label = "Normal (31-90 days)", Tier = HeatmapVisualTier.Optimal },
                    new() { MinValue = 91m, MaxValue = 180m, ColorHex = "#F59E0B", Label = "Slow Aging (91-180 days)", Tier = HeatmapVisualTier.Elevated },
                    new() { MinValue = 181m, MaxValue = 365m, ColorHex = "#F97316", Label = "Dormant / Near Expiry", Tier = HeatmapVisualTier.High },
                    new() { MinValue = 366m, MaxValue = null, ColorHex = "#DC2626", Label = "Dead Stock / Expired", Tier = HeatmapVisualTier.Critical }
                ]
            },
            new()
            {
                LayerType = HeatmapLayerType.Overcapacity,
                LayerName = "Overcapacity Warning",
                Unit = "Excess CBM",
                IsUncapped = true,
                Stops =
                [
                    new() { MinValue = 0m, MaxValue = 100m, ColorHex = "#22C55E", Label = "Within Capacity (<=100%)", Tier = HeatmapVisualTier.Optimal },
                    new() { MinValue = 100.01m, MaxValue = null, ColorHex = "#EF4444", Label = "Overcapacity Warning (>100%)", Tier = HeatmapVisualTier.Critical }
                ]
            },
            new()
            {
                LayerType = HeatmapLayerType.BlockedLocations,
                LayerName = "Blocked / Quarantined Locations",
                Unit = "Status",
                IsUncapped = false,
                Stops =
                [
                    new() { MinValue = 0m, MaxValue = 0m, ColorHex = "#22C55E", Label = "Operational", Tier = HeatmapVisualTier.Optimal },
                    new() { MinValue = 1m, MaxValue = 1m, ColorHex = "#475569", Label = "Blocked / Quarantined", Tier = HeatmapVisualTier.Blocked }
                ]
            }
        };

        return Task.FromResult<IReadOnlyList<HeatmapColorScaleDefinitionDto>>(scales);
    }

    public async Task<IReadOnlyList<WarehouseTopologyNodeDto>> GetWarehouseTopologyAsync(
        Guid facilityId,
        CancellationToken cancellationToken = default)
    {
        ValidateFacilityAccess(facilityId);

        var facility = await _dbContext.Facilities
            .AsNoTracking()
            .FirstOrDefaultAsync(f => f.Id == facilityId, cancellationToken);

        if (facility == null)
            throw new EntityNotFoundException("Facility", facilityId);

        var zones = await _dbContext.WarehouseZones
            .AsNoTracking()
            .Where(z => z.FacilityId == facilityId && z.IsActive)
            .OrderBy(z => z.ZoneCode)
            .ToListAsync(cancellationToken);

        var locations = await _dbContext.Locations
            .AsNoTracking()
            .Where(l => l.FacilityId == facilityId && !l.IsDeleted)
            .ToListAsync(cancellationToken);

        var root = new WarehouseTopologyNodeDto
        {
            Id = facility.Id,
            Code = facility.FacilityCode,
            Name = facility.Name,
            Type = LocationType.Facility,
            ParentId = null,
            DepthLevel = 0,
            Children = zones.Select(z =>
            {
                var zoneLocations = locations.Where(l => l.ZoneId == z.Id).ToList();
                var aisles = zoneLocations
                    .GroupBy(l => l.AisleCode ?? "UNASSIGNED")
                    .OrderBy(g => g.Key)
                    .Select(aisleGrp => new WarehouseTopologyNodeDto
                    {
                        Id = Guid.NewGuid(),
                        Code = aisleGrp.Key,
                        Name = $"Aisle {aisleGrp.Key}",
                        Type = LocationType.Aisle,
                        ParentId = z.Id,
                        DepthLevel = 2,
                        Children = aisleGrp
                            .GroupBy(l => l.RackCode ?? "RACK-01")
                            .OrderBy(rg => rg.Key)
                            .Select(rackGrp => new WarehouseTopologyNodeDto
                            {
                                Id = Guid.NewGuid(),
                                Code = rackGrp.Key,
                                Name = $"Rack {rackGrp.Key}",
                                Type = LocationType.Rack,
                                ParentId = null,
                                DepthLevel = 3,
                                Children = rackGrp
                                    .OrderBy(l => l.ShelfLevel ?? 1)
                                    .ThenBy(l => l.BinNumber ?? 1)
                                    .Select(loc => new WarehouseTopologyNodeDto
                                    {
                                        Id = loc.Id,
                                        Code = loc.LocationCode,
                                        Name = loc.LocationCode,
                                        Type = loc.LocationType,
                                        ParentId = null,
                                        DepthLevel = 4
                                    }).ToList()
                            }).ToList()
                    }).ToList();

                return new WarehouseTopologyNodeDto
                {
                    Id = z.Id,
                    Code = z.ZoneCode,
                    Name = z.Name,
                    Type = LocationType.Zone,
                    ParentId = facility.Id,
                    DepthLevel = 1,
                    Children = aisles
                };
            }).ToList()
        };

        return [root];
    }

    public async Task<WarehouseHeatmapResponseDto> GetWarehouseHeatmapAsync(
        Guid facilityId,
        HeatmapQueryFilterDto? filter = null,
        DateTime? asOfDateUtc = null,
        CancellationToken cancellationToken = default)
    {
        ValidateFacilityAccess(facilityId);

        var facility = await _dbContext.Facilities
            .AsNoTracking()
            .FirstOrDefaultAsync(f => f.Id == facilityId, cancellationToken);

        if (facility == null)
            throw new EntityNotFoundException("Facility", facilityId);

        var activeFilter = filter ?? new HeatmapQueryFilterDto();
        var asOf = DateTime.SpecifyKind((asOfDateUtc ?? DateTime.UtcNow).Date, DateTimeKind.Utc);

        // Multi-Tenant Isolation: Enforce client portal boundary
        var currentTenantId = _currentUser.TenantId;
        bool isClientPortalUser = currentTenantId.HasValue && !_currentUser.IsStaff;
        Guid? effectiveClientId = null;
        if (isClientPortalUser && currentTenantId.HasValue)
        {
            effectiveClientId = currentTenantId.Value;
            if (activeFilter.ClientId.HasValue && activeFilter.ClientId.Value != effectiveClientId)
            {
                throw new UnauthorizedException("Client portal users cannot request other client heatmap views.");
            }
        }
        else if (activeFilter.ClientId.HasValue)
        {
            ValidateTenantAccess(activeFilter.ClientId.Value);
            effectiveClientId = activeFilter.ClientId.Value;
        }

        // 1. Query Locations
        var locQuery = _dbContext.Locations
            .AsNoTracking()
            .Where(l => l.FacilityId == facilityId && !l.IsDeleted);

        if (activeFilter.ZoneId.HasValue)
            locQuery = locQuery.Where(l => l.ZoneId == activeFilter.ZoneId.Value);

        if (!string.IsNullOrWhiteSpace(activeFilter.AisleCode))
            locQuery = locQuery.Where(l => l.AisleCode == activeFilter.AisleCode);

        if (activeFilter.ShelfLevel.HasValue)
            locQuery = locQuery.Where(l => l.ShelfLevel == activeFilter.ShelfLevel.Value);

        var locations = await locQuery.ToListAsync(cancellationToken);

        // 2. Query Space Utilization Records (Phase 6.3.3)
        var spaceRecords = await _dbContext.DailyLocationSpaceUtilizationRecords
            .AsNoTracking()
            .Where(r => r.FacilityId == facilityId && r.SnapshotDateUtc == asOf)
            .ToDictionaryAsync(r => r.LocationId, cancellationToken);

        // 3. Query Aging Records (Phase 6.3.2)
        var agingQuery = _dbContext.DailyInventoryAgingSnapshots
            .AsNoTracking()
            .Where(s => s.FacilityId == facilityId && s.SnapshotDateUtc == asOf);

        if (effectiveClientId.HasValue)
            agingQuery = agingQuery.Where(s => s.ClientId == effectiveClientId.Value);

        var agingSnapshots = await agingQuery.ToListAsync(cancellationToken);
        var agingByLocation = agingSnapshots
            .GroupBy(s => s.LocationId)
            .ToDictionary(g => g.Key, g => g.ToList());

        // 4. Query Velocity Records (Phase 6.3.4)
        var velocityRecords = await _dbContext.SkuVelocityClassificationRecords
            .AsNoTracking()
            .Where(v => v.FacilityId == facilityId && v.RecordType == SkuClassificationRecordType.VelocityOperational)
            .ToListAsync(cancellationToken);
        var velocityByItem = velocityRecords.ToDictionary(v => v.ItemId);

        // 5. Query Zones for ZoneCode resolution
        var zones = await _dbContext.WarehouseZones
            .AsNoTracking()
            .Where(z => z.FacilityId == facilityId)
            .ToDictionaryAsync(z => z.Id, z => z.ZoneCode, cancellationToken);

        // Client Portal Masking: If client user, only include locations where client has inventory
        var eligibleLocations = locations;
        if (isClientPortalUser)
        {
            eligibleLocations = locations.Where(l => agingByLocation.ContainsKey(l.Id)).ToList();
        }

        // Authoritative Facility Spatial Envelope (HM-01)
        decimal envLength = 150.0m;
        decimal envWidth = 100.0m;
        decimal envHeight = 14.0m;
        if (facility.TotalAreaSqM.HasValue && facility.TotalAreaSqM.Value > 0)
        {
            envLength = Math.Max(50.0m, Math.Round((decimal)Math.Sqrt((double)facility.TotalAreaSqM.Value * 1.5), 1));
            envWidth = Math.Max(30.0m, Math.Round(facility.TotalAreaSqM.Value / envLength, 1));
        }

        var facilityEnvelope = new FacilitySpatialEnvelopeDto
        {
            LengthMeters = envLength,
            WidthMeters = envWidth,
            ClearHeightMeters = envHeight,
            IsAuthoritative = true
        };

        // Detect duplicate coordinates among valid coordinates
        var duplicateCoordKeys = eligibleLocations
            .Where(l => l.XCoord.HasValue && l.YCoord.HasValue && l.ZCoord.HasValue)
            .GroupBy(l => $"{l.XCoord}_{l.YCoord}_{l.ZCoord}")
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToHashSet();

        var cells = new List<HeatmapLocationCellDto>();

        foreach (var loc in eligibleLocations)
        {
            // Coordinate determination (HM-01: validate against facility envelope; Invariant: never fabricate coordinates!)
            bool hasCoords = loc.XCoord.HasValue && loc.YCoord.HasValue && loc.ZCoord.HasValue;
            var coordStatus = HeatmapCoordinateStatus.Valid;
            if (!hasCoords)
            {
                coordStatus = HeatmapCoordinateStatus.MissingCoordinates;
            }
            else if (loc.XCoord!.Value < facilityEnvelope.OriginXMeters || loc.XCoord.Value > (facilityEnvelope.OriginXMeters + facilityEnvelope.LengthMeters) ||
                     loc.YCoord!.Value < facilityEnvelope.OriginYMeters || loc.YCoord.Value > (facilityEnvelope.OriginYMeters + facilityEnvelope.WidthMeters) ||
                     loc.ZCoord!.Value < facilityEnvelope.OriginZMeters || loc.ZCoord.Value > (facilityEnvelope.OriginZMeters + facilityEnvelope.ClearHeightMeters))
            {
                coordStatus = HeatmapCoordinateStatus.OutOfBounds;
            }
            else if (duplicateCoordKeys.Contains($"{loc.XCoord}_{loc.YCoord}_{loc.ZCoord}"))
            {
                coordStatus = HeatmapCoordinateStatus.DuplicateCoordinates;
            }

            var coordDto = new WarehouseCoordinateDto
            {
                X = loc.XCoord,
                Y = loc.YCoord,
                Z = loc.ZCoord,
                LengthCm = loc.LengthCm,
                WidthCm = loc.WidthCm,
                HeightCm = loc.HeightCm,
                Status = coordStatus
            };

            // Space metric extraction
            decimal cubeFill = 0m;
            decimal usableCbm = 0m;
            decimal occupiedCbm = 0m;
            decimal palletOccupancy = 0m;
            int usablePallets = 0;
            int occupiedPallets = 0;
            bool isOverCapacity = false;
            decimal excessCbm = 0m;
            bool isBlocked = loc.IsLocked || !loc.IsActive || loc.IsDamaged;
            string? blockReason = null;

            if (spaceRecords.TryGetValue(loc.Id, out var space))
            {
                cubeFill = space.CubeUtilizationPercent;
                usableCbm = space.UsableCubicMeters;
                occupiedCbm = space.OccupiedCubicMeters;
                palletOccupancy = space.PalletOccupancyPercent;
                usablePallets = space.UsablePalletPositions;
                occupiedPallets = space.OccupiedPalletPositions;
                isOverCapacity = space.IsOverCapacity || cubeFill > 100m || palletOccupancy > 100m;
                excessCbm = space.OverCapacityExcessCbm;
                if (space.IsBlocked)
                {
                    isBlocked = true;
                    blockReason = space.BlockReason;
                }
            }
            else
            {
                usableCbm = loc.CalculateVolumeCm3() / 1_000_000m;
            }

            // Aging & Velocity metric extraction
            bool isDeadStock = false;
            bool isExpired = false;
            bool isNearExpiry = false;
            var agingBucket = InventoryAgingBucket.Current_0_30;
            var velocityCategory = InventoryMovementVelocityCategory.FastMoving;

            if (agingByLocation.TryGetValue(loc.Id, out var locAging))
            {
                isDeadStock = locAging.Any(a => a.IsDeadStock);
                isExpired = locAging.Any(a => a.IsExpired);
                isNearExpiry = locAging.Any(a => a.IsNearExpiry);
                var oldestSnap = locAging.OrderByDescending(a => (int)a.AgingBucket).FirstOrDefault();
                if (oldestSnap != null) agingBucket = oldestSnap.AgingBucket;

                var dominantItem = locAging.OrderByDescending(a => a.QuantityOnHand).FirstOrDefault();
                if (dominantItem != null && velocityByItem.TryGetValue(dominantItem.ItemId, out var vRec))
                {
                    velocityCategory = vRec.VelocityCategory;
                }
            }

            // Active Simultaneous Conditions (Invariant: not mutually exclusive!)
            var conditions = new List<string>();
            if (isBlocked) conditions.Add("Blocked");
            if (isOverCapacity) conditions.Add("OverCapacity");
            if (isExpired) conditions.Add("ExpiredStock");
            if (isNearExpiry) conditions.Add("NearExpiry");
            if (isDeadStock) conditions.Add("DeadStock");
            if (cubeFill > 85m && !isOverCapacity) conditions.Add("HighUtilization");
            if (cubeFill < 30m && cubeFill > 0m) conditions.Add("Underutilized");
            if (cubeFill == 0m) conditions.Add("Empty");

            // Documented Hex Color Scales
            string cubeColor = cubeFill switch
            {
                <= 0m => "#E2E8F0",
                <= 50.0m => "#93C5FD",
                <= 85.0m => "#22C55E",
                <= 100.0m => "#F59E0B",
                _ => "#EF4444"
            };

            string palletColor = palletOccupancy switch
            {
                <= 0m => "#E2E8F0",
                <= 50.0m => "#93C5FD",
                <= 85.0m => "#22C55E",
                <= 100.0m => "#F59E0B",
                _ => "#EF4444"
            };

            string velocityColor = velocityCategory switch
            {
                InventoryMovementVelocityCategory.FastMoving => "#10B981",
                InventoryMovementVelocityCategory.MediumMoving => "#3B82F6",
                InventoryMovementVelocityCategory.SlowMoving => "#F59E0B",
                InventoryMovementVelocityCategory.NonMoving => "#F97316",
                InventoryMovementVelocityCategory.DeadStock => "#EF4444",
                _ => "#10B981"
            };

            string agingColor = isExpired ? "#DC2626"
                : isNearExpiry ? "#F97316"
                : isDeadStock ? "#6B7280"
                : agingBucket switch
                {
                    InventoryAgingBucket.Current_0_30 => "#10B981",
                    InventoryAgingBucket.Aging_31_60 or InventoryAgingBucket.Aging_61_90 => "#3B82F6",
                    InventoryAgingBucket.SlowMoving_91_180 => "#F59E0B",
                    InventoryAgingBucket.Dormant_181_365 => "#F97316",
                    _ => "#6B7280"
                };

            string overcapacityColor = isOverCapacity ? "#EF4444" : "#22C55E";
            string blockedColor = isBlocked ? "#475569" : "#22C55E";

            // Primary Color Selection with Alert Severity Hierarchy
            string primaryColor;
            HeatmapVisualTier primaryTier;

            if (isBlocked && (activeFilter.ActiveLayers.HasFlag(HeatmapLayerType.BlockedLocations)))
            {
                primaryColor = blockedColor;
                primaryTier = HeatmapVisualTier.Blocked;
            }
            else if (isOverCapacity && (activeFilter.ActiveLayers.HasFlag(HeatmapLayerType.Overcapacity)))
            {
                primaryColor = overcapacityColor;
                primaryTier = HeatmapVisualTier.Critical;
            }
            else if (isExpired && (activeFilter.ActiveLayers.HasFlag(HeatmapLayerType.AgingAndExpiry)))
            {
                primaryColor = "#DC2626";
                primaryTier = HeatmapVisualTier.Critical;
            }
            else
            {
                // Follow the requested primary color layer
                switch (activeFilter.PrimaryColorLayer)
                {
                    case HeatmapLayerType.PalletOccupancy:
                        primaryColor = palletColor;
                        primaryTier = palletOccupancy > 100m ? HeatmapVisualTier.Critical : (palletOccupancy > 85m ? HeatmapVisualTier.High : HeatmapVisualTier.Optimal);
                        break;
                    case HeatmapLayerType.MovementVelocity:
                        primaryColor = velocityColor;
                        primaryTier = velocityCategory == InventoryMovementVelocityCategory.DeadStock ? HeatmapVisualTier.Critical : HeatmapVisualTier.Optimal;
                        break;
                    case HeatmapLayerType.AgingAndExpiry:
                        primaryColor = agingColor;
                        primaryTier = isDeadStock ? HeatmapVisualTier.High : HeatmapVisualTier.Optimal;
                        break;
                    case HeatmapLayerType.CubeUtilization:
                    default:
                        primaryColor = cubeColor;
                        primaryTier = cubeFill switch
                        {
                            <= 0m => HeatmapVisualTier.Empty,
                            <= 85m => HeatmapVisualTier.Optimal,
                            <= 100m => HeatmapVisualTier.High,
                            _ => HeatmapVisualTier.Critical
                        };
                        break;
                }
            }

            string? zoneCode = null;
            if (loc.ZoneId.HasValue && zones.TryGetValue(loc.ZoneId.Value, out var zc))
                zoneCode = zc;

            cells.Add(new HeatmapLocationCellDto
            {
                LocationId = loc.Id,
                LocationCode = loc.LocationCode,
                LocationType = loc.LocationType,
                ZoneId = loc.ZoneId,
                ZoneCode = zoneCode,
                AisleCode = loc.AisleCode,
                RackCode = loc.RackCode,
                ShelfLevel = loc.ShelfLevel,
                BinNumber = loc.BinNumber,
                Coordinate = coordDto,
                CubeUtilizationPercent = cubeFill,
                UsableCbm = usableCbm,
                OccupiedCbm = occupiedCbm,
                PalletOccupancyPercent = palletOccupancy,
                UsablePallets = usablePallets,
                OccupiedPallets = occupiedPallets,
                VelocityCategory = velocityCategory,
                AgingBucket = agingBucket,
                IsOverCapacity = isOverCapacity,
                OverCapacityExcessCbm = excessCbm,
                IsBlocked = isBlocked,
                BlockReason = blockReason,
                IsDeadStock = isDeadStock,
                IsExpired = isExpired,
                IsNearExpiry = isNearExpiry,
                CubeFillColorHex = cubeColor,
                PalletOccupancyColorHex = palletColor,
                VelocityColorHex = velocityColor,
                AgingColorHex = agingColor,
                OvercapacityColorHex = overcapacityColor,
                BlockedColorHex = blockedColor,
                ActiveConditions = conditions,
                PrimaryColorHex = primaryColor,
                PrimaryTier = primaryTier
            });
        }

        // Bounding Box Calculation
        var mappedLocs = cells.Where(c => c.Coordinate.HasCoordinates).ToList();
        var boundingBox = new WarehouseBoundingBoxDto();
        if (mappedLocs.Count > 0)
        {
            boundingBox = new WarehouseBoundingBoxDto
            {
                MinX = mappedLocs.Min(c => c.Coordinate.X!.Value),
                MaxX = mappedLocs.Max(c => c.Coordinate.X!.Value),
                MinY = mappedLocs.Min(c => c.Coordinate.Y!.Value),
                MaxY = mappedLocs.Max(c => c.Coordinate.Y!.Value),
                MinZ = mappedLocs.Min(c => c.Coordinate.Z!.Value),
                MaxZ = mappedLocs.Max(c => c.Coordinate.Z!.Value)
            };
        }

        var zoomPan = new WarehouseZoomPanBoundsDto
        {
            MinZoom = 0.1m,
            MaxZoom = 20.0m,
            DefaultZoom = 1.0m,
            PanPaddingMeters = 5.0m,
            BoundingBox = boundingBox
        };

        var conditionSummary = cells
            .SelectMany(c => c.ActiveConditions)
            .Distinct()
            .OrderBy(c => c)
            .ToList();

        return new WarehouseHeatmapResponseDto
        {
            FacilityId = facility.Id,
            FacilityCode = facility.FacilityCode,
            FacilityName = facility.Name,
            SnapshotDateUtc = asOf,
            ActiveLayers = activeFilter.ActiveLayers,
            PrimaryColorLayer = activeFilter.PrimaryColorLayer,
            FacilityEnvelope = facilityEnvelope,
            BoundingBox = boundingBox,
            ZoomPanBounds = zoomPan,
            TotalLocationsCount = cells.Count,
            MappedLocationsCount = mappedLocs.Count,
            MissingCoordinatesLocationsCount = cells.Count - mappedLocs.Count,
            OutOfBoundsLocationsCount = cells.Count(c => c.Coordinate.Status == HeatmapCoordinateStatus.OutOfBounds),
            DuplicateCoordinatesLocationsCount = cells.Count(c => c.Coordinate.Status == HeatmapCoordinateStatus.DuplicateCoordinates),
            OverCapacityLocationsCount = cells.Count(c => c.IsOverCapacity),
            BlockedLocationsCount = cells.Count(c => c.IsBlocked),
            Locations = cells,
            ActiveConditionSummary = conditionSummary
        };
    }

    #endregion

    #region Phase 6.3.6.3 Heatmap Projection Engine & Aggregations

    public async Task<SpatialHeatmapProjectionDto> GetSpatialHeatmapProjectionAsync(
        Guid facilityId,
        HeatmapQueryFilterDto? filter = null,
        decimal gridCellSizeMeters = 2.0m,
        DateTime? asOfDateUtc = null,
        CancellationToken cancellationToken = default)
    {
        var heatmap = await GetWarehouseHeatmapAsync(facilityId, filter, asOfDateUtc, cancellationToken);
        var cells = heatmap.Locations;
        var asOf = heatmap.SnapshotDateUtc;
        var facilityEnvelope = heatmap.FacilityEnvelope;

        // Step 6.3.6.3.1 & 6.3.6.3.2: Spatial Indexing & Grid Generation (Deterministic Cell Hashing with Origin Offset)
        decimal cellSize = gridCellSizeMeters > 0m ? gridCellSizeMeters : 2.0m;
        var gridMap = new Dictionary<string, List<HeatmapLocationCellDto>>();

        foreach (var c in cells.Where(c => c.Coordinate.HasCoordinates && c.Coordinate.Status == HeatmapCoordinateStatus.Valid))
        {
            int gx = (int)Math.Floor((c.Coordinate.X!.Value - facilityEnvelope.OriginXMeters) / cellSize);
            int gy = (int)Math.Floor((c.Coordinate.Y!.Value - facilityEnvelope.OriginYMeters) / cellSize);
            int gz = (int)Math.Floor((c.Coordinate.Z!.Value - facilityEnvelope.OriginZMeters) / cellSize);
            string gKey = $"{gx}_{gy}_{gz}";

            if (!gridMap.TryGetValue(gKey, out var list))
            {
                list = [];
                gridMap[gKey] = list;
            }
            list.Add(c);
        }

        var gridCells = new List<SpatialGridCellDto>();
        foreach (var (key, locList) in gridMap.OrderBy(kvp => kvp.Key))
        {
            var parts = key.Split('_');
            int gx = int.Parse(parts[0]);
            int gy = int.Parse(parts[1]);
            int gz = int.Parse(parts[2]);

            decimal totalUsable = locList.Sum(l => l.UsableCbm);
            decimal totalOcc = locList.Sum(l => l.OccupiedCbm);
            int totalPalletsUsable = locList.Sum(l => l.UsablePallets);
            int totalPalletsOcc = locList.Sum(l => l.OccupiedPallets);

            decimal weightedCube = totalUsable > 0m ? Math.Round((totalOcc / totalUsable) * 100m, 2) : 0m;
            string primaryColor = weightedCube switch
            {
                <= 0m => "#E2E8F0",
                <= 50.0m => "#93C5FD",
                <= 85.0m => "#22C55E",
                <= 100.0m => "#F59E0B",
                _ => "#EF4444"
            };

            gridCells.Add(new SpatialGridCellDto
            {
                GridX = gx,
                GridY = gy,
                GridZ = gz,
                CenterXMeters = facilityEnvelope.OriginXMeters + (gx * cellSize) + (cellSize / 2.0m),
                CenterYMeters = facilityEnvelope.OriginYMeters + (gy * cellSize) + (cellSize / 2.0m),
                CenterZMeters = facilityEnvelope.OriginZMeters + (gz * cellSize) + (cellSize / 2.0m),
                CellSizeMeters = cellSize,
                LocationCount = locList.Count,
                TotalUsableCbm = totalUsable,
                TotalOccupiedCbm = totalOcc,
                TotalUsablePallets = totalPalletsUsable,
                TotalOccupiedPallets = totalPalletsOcc,
                HasOverCapacity = locList.Any(l => l.IsOverCapacity),
                HasBlocked = locList.Any(l => l.IsBlocked),
                LocationIds = locList.Select(l => l.LocationId).ToList(),
                PrimaryColorHex = primaryColor
            });
        }

        // Step 6.3.6.3.4 & 6.3.6.3.5: Multi-Tier Weighted Spatial Rollups (HM-04, HM-05)
        var zonesQuery = await _dbContext.WarehouseZones
            .AsNoTracking()
            .Where(z => z.FacilityId == facilityId && z.IsActive)
            .OrderBy(z => z.ZoneCode)
            .ToListAsync(cancellationToken);

        // Load aging for inventory value aggregation
        var agingQuery = _dbContext.DailyInventoryAgingSnapshots
            .AsNoTracking()
            .Where(s => s.FacilityId == facilityId && s.SnapshotDateUtc == asOf);
        if (_currentUser.TenantId.HasValue && !_currentUser.IsStaff)
        {
            agingQuery = agingQuery.Where(s => s.ClientId == _currentUser.TenantId.Value);
        }
        var agingRecords = await agingQuery.ToListAsync(cancellationToken);
        var agingByLoc = agingRecords.GroupBy(a => a.LocationId).ToDictionary(g => g.Key, g => g.ToList());

        var zoneRollups = new List<ZoneSpatialRollupDto>();
        var facilityConditionSummary = new Dictionary<string, int>();

        foreach (var z in zonesQuery)
        {
            var zoneCells = cells.Where(c => c.ZoneId == z.Id).ToList();
            var aisleRollups = new List<AisleSpatialRollupDto>();
            var zoneConditions = new Dictionary<string, int>();

            var aisleGroups = zoneCells
                .GroupBy(c => c.AisleCode ?? "UNASSIGNED")
                .OrderBy(g => g.Key);

            foreach (var aGrp in aisleGroups)
            {
                var rackRollups = new List<RackSpatialRollupDto>();
                var aisleConditions = new Dictionary<string, int>();

                var rackGroups = aGrp
                    .GroupBy(c => c.RackCode ?? "RACK-01")
                    .OrderBy(g => g.Key);

                foreach (var rGrp in rackGroups)
                {
                    var rLocs = rGrp.ToList();
                    decimal rUsable = rLocs.Sum(l => l.UsableCbm);
                    decimal rOcc = rLocs.Sum(l => l.OccupiedCbm);
                    decimal rWeightedCube = rUsable > 0m ? Math.Round((rOcc / rUsable) * 100m, 2) : 0m;

                    int rUsablePallets = rLocs.Sum(l => l.UsablePallets);
                    int rOccPallets = rLocs.Sum(l => l.OccupiedPallets);
                    decimal rWeightedPallets = rUsablePallets > 0 ? Math.Round(((decimal)rOccPallets / rUsablePallets) * 100m, 2) : 0m;

                    decimal rValue = 0m;
                    decimal rDead = 0m;
                    decimal rExpired = 0m;
                    var rConditions = new Dictionary<string, int>();

                    foreach (var l in rLocs)
                    {
                        if (agingByLoc.TryGetValue(l.LocationId, out var lAging))
                        {
                            rValue += lAging.Sum(a => a.TotalInventoryValue);
                            rDead += lAging.Where(a => a.IsDeadStock).Sum(a => a.TotalInventoryValue);
                            rExpired += lAging.Where(a => a.IsExpired).Sum(a => a.TotalInventoryValue);
                        }

                        foreach (var cond in l.ActiveConditions)
                        {
                            rConditions[cond] = rConditions.GetValueOrDefault(cond) + 1;
                            aisleConditions[cond] = aisleConditions.GetValueOrDefault(cond) + 1;
                            zoneConditions[cond] = zoneConditions.GetValueOrDefault(cond) + 1;
                            facilityConditionSummary[cond] = facilityConditionSummary.GetValueOrDefault(cond) + 1;
                        }
                    }

                    string rColor = rWeightedCube switch
                    {
                        <= 0m => "#E2E8F0",
                        <= 50.0m => "#93C5FD",
                        <= 85.0m => "#22C55E",
                        <= 100.0m => "#F59E0B",
                        _ => "#EF4444"
                    };

                    rackRollups.Add(new RackSpatialRollupDto
                    {
                        RackCode = rGrp.Key,
                        AisleCode = aGrp.Key,
                        ZoneId = z.Id,
                        LocationsCount = rLocs.Count,
                        TotalUsableCbm = rUsable,
                        TotalOccupiedCbm = rOcc,
                        WeightedCubeUtilizationPercent = rWeightedCube,
                        TotalUsablePallets = rUsablePallets,
                        TotalOccupiedPallets = rOccPallets,
                        WeightedPalletOccupancyPercent = rWeightedPallets,
                        OverCapacityLocationsCount = rLocs.Count(l => l.IsOverCapacity),
                        BlockedLocationsCount = rLocs.Count(l => l.IsBlocked),
                        TotalInventoryValue = rValue,
                        DeadStockValue = rDead,
                        ExpiredStockValue = rExpired,
                        ConditionCounts = rConditions,
                        PrimaryColorHex = rColor,
                        PrimaryTier = rWeightedCube > 100m ? HeatmapVisualTier.Critical : (rWeightedCube > 85m ? HeatmapVisualTier.High : HeatmapVisualTier.Optimal)
                    });
                }

                // Aisle Weighted Aggregation (HM-04)
                decimal aUsable = rackRollups.Sum(r => r.TotalUsableCbm);
                decimal aOcc = rackRollups.Sum(r => r.TotalOccupiedCbm);
                decimal aWeightedCube = aUsable > 0m ? Math.Round((aOcc / aUsable) * 100m, 2) : 0m;

                int aUsablePallets = rackRollups.Sum(r => r.TotalUsablePallets);
                int aOccPallets = rackRollups.Sum(r => r.TotalOccupiedPallets);
                decimal aWeightedPallets = aUsablePallets > 0 ? Math.Round(((decimal)aOccPallets / aUsablePallets) * 100m, 2) : 0m;

                string aColor = aWeightedCube switch
                {
                    <= 0m => "#E2E8F0",
                    <= 50.0m => "#93C5FD",
                    <= 85.0m => "#22C55E",
                    <= 100.0m => "#F59E0B",
                    _ => "#EF4444"
                };

                aisleRollups.Add(new AisleSpatialRollupDto
                {
                    AisleCode = aGrp.Key,
                    ZoneId = z.Id,
                    ZoneCode = z.ZoneCode,
                    LocationsCount = rackRollups.Sum(r => r.LocationsCount),
                    RacksCount = rackRollups.Count,
                    TotalUsableCbm = aUsable,
                    TotalOccupiedCbm = aOcc,
                    WeightedCubeUtilizationPercent = aWeightedCube,
                    TotalUsablePallets = aUsablePallets,
                    TotalOccupiedPallets = aOccPallets,
                    WeightedPalletOccupancyPercent = aWeightedPallets,
                    OverCapacityLocationsCount = rackRollups.Sum(r => r.OverCapacityLocationsCount),
                    BlockedLocationsCount = rackRollups.Sum(r => r.BlockedLocationsCount),
                    TotalInventoryValue = rackRollups.Sum(r => r.TotalInventoryValue),
                    DeadStockValue = rackRollups.Sum(r => r.DeadStockValue),
                    ExpiredStockValue = rackRollups.Sum(r => r.ExpiredStockValue),
                    ConditionCounts = aisleConditions,
                    Racks = rackRollups,
                    PrimaryColorHex = aColor,
                    PrimaryTier = aWeightedCube > 100m ? HeatmapVisualTier.Critical : (aWeightedCube > 85m ? HeatmapVisualTier.High : HeatmapVisualTier.Optimal)
                });
            }

            // Zone Weighted Aggregation (HM-04)
            decimal zUsable = aisleRollups.Sum(a => a.TotalUsableCbm);
            decimal zOcc = aisleRollups.Sum(a => a.TotalOccupiedCbm);
            decimal zWeightedCube = zUsable > 0m ? Math.Round((zOcc / zUsable) * 100m, 2) : 0m;

            int zUsablePallets = aisleRollups.Sum(a => a.TotalUsablePallets);
            int zOccPallets = aisleRollups.Sum(a => a.TotalOccupiedPallets);
            decimal zWeightedPallets = zUsablePallets > 0 ? Math.Round(((decimal)zOccPallets / zUsablePallets) * 100m, 2) : 0m;

            string zColor = zWeightedCube switch
            {
                <= 0m => "#E2E8F0",
                <= 50.0m => "#93C5FD",
                <= 85.0m => "#22C55E",
                <= 100.0m => "#F59E0B",
                _ => "#EF4444"
            };

            zoneRollups.Add(new ZoneSpatialRollupDto
            {
                ZoneId = z.Id,
                ZoneCode = z.ZoneCode,
                ZoneName = z.Name,
                ZoneType = z.ZoneType,
                TotalLocationsCount = aisleRollups.Sum(a => a.LocationsCount),
                ActiveLocationsCount = aisleRollups.Sum(a => a.LocationsCount) - aisleRollups.Sum(a => a.BlockedLocationsCount),
                BlockedLocationsCount = aisleRollups.Sum(a => a.BlockedLocationsCount),
                OverCapacityLocationsCount = aisleRollups.Sum(a => a.OverCapacityLocationsCount),
                TotalUsableCbm = zUsable,
                TotalOccupiedCbm = zOcc,
                WeightedCubeUtilizationPercent = zWeightedCube,
                TotalUsablePallets = zUsablePallets,
                TotalOccupiedPallets = zOccPallets,
                WeightedPalletOccupancyPercent = zWeightedPallets,
                TotalInventoryValue = aisleRollups.Sum(a => a.TotalInventoryValue),
                DeadStockValue = aisleRollups.Sum(a => a.DeadStockValue),
                ExpiredStockValue = aisleRollups.Sum(a => a.ExpiredStockValue),
                ConditionCounts = zoneConditions,
                Aisles = aisleRollups,
                PrimaryColorHex = zColor,
                PrimaryTier = zWeightedCube > 100m ? HeatmapVisualTier.Critical : (zWeightedCube > 85m ? HeatmapVisualTier.High : HeatmapVisualTier.Optimal)
            });
        }

        // Step 6.3.6.3.6: Operational Hotspot Detection
        // Clustering contiguous locations based on explicit topology rules (same Zone & Aisle, distance <= 5m)
        var hotspots = new List<SpatialHotspotDto>();

        // 1. Overcapacity Hotspots
        var overcapLocs = cells.Where(c => c.IsOverCapacity).ToList();
        var overcapClusters = ClusterContiguousLocations(overcapLocs, 5.0m);
        foreach (var cluster in overcapClusters)
        {
            decimal u = cluster.Sum(l => l.UsableCbm);
            decimal o = cluster.Sum(l => l.OccupiedCbm);
            decimal weighted = u > 0m ? Math.Round((o / u) * 100m, 2) : 0m;
            var sample = cluster[0];

            hotspots.Add(new SpatialHotspotDto
            {
                HotspotType = "Overcapacity",
                SeverityTier = HeatmapVisualTier.Critical,
                ZoneId = sample.ZoneId,
                ZoneCode = sample.ZoneCode,
                AisleCode = sample.AisleCode,
                ContiguousLocationsCount = cluster.Count,
                TotalUsableCbm = u,
                TotalOccupiedCbm = o,
                WeightedCubeUtilizationPercent = weighted,
                TotalExcessCbm = cluster.Sum(l => l.OverCapacityExcessCbm),
                TotalAtRiskValue = 0m,
                LocationIds = cluster.Select(l => l.LocationId).ToList(),
                LocationCodes = cluster.Select(l => l.LocationCode).ToList(),
                RecommendedAction = "Trigger immediate replenishment rebalancing or overflow relocation."
            });
        }

        // 2. Dead Stock Hotspots
        var deadLocs = cells.Where(c => c.IsDeadStock).ToList();
        var deadClusters = ClusterContiguousLocations(deadLocs, 5.0m);
        foreach (var cluster in deadClusters)
        {
            var sample = cluster[0];
            decimal atRiskVal = cluster.Sum(l => agingByLoc.TryGetValue(l.LocationId, out var a) ? a.Where(x => x.IsDeadStock).Sum(x => x.TotalInventoryValue) : 0m);

            hotspots.Add(new SpatialHotspotDto
            {
                HotspotType = "DeadStock",
                SeverityTier = HeatmapVisualTier.High,
                ZoneId = sample.ZoneId,
                ZoneCode = sample.ZoneCode,
                AisleCode = sample.AisleCode,
                ContiguousLocationsCount = cluster.Count,
                TotalUsableCbm = cluster.Sum(l => l.UsableCbm),
                TotalOccupiedCbm = cluster.Sum(l => l.OccupiedCbm),
                WeightedCubeUtilizationPercent = cluster.Sum(l => l.UsableCbm) > 0m ? Math.Round((cluster.Sum(l => l.OccupiedCbm) / cluster.Sum(l => l.UsableCbm)) * 100m, 2) : 0m,
                TotalExcessCbm = 0m,
                TotalAtRiskValue = atRiskVal,
                LocationIds = cluster.Select(l => l.LocationId).ToList(),
                LocationCodes = cluster.Select(l => l.LocationCode).ToList(),
                RecommendedAction = "Schedule disposition review, client return-to-vendor, or markdown."
            });
        }

        // 3. Blocked Locations Hotspots
        var blockedLocs = cells.Where(c => c.IsBlocked).ToList();
        var blockedClusters = ClusterContiguousLocations(blockedLocs, 5.0m);
        foreach (var cluster in blockedClusters)
        {
            var sample = cluster[0];
            hotspots.Add(new SpatialHotspotDto
            {
                HotspotType = "Blocked",
                SeverityTier = HeatmapVisualTier.Blocked,
                ZoneId = sample.ZoneId,
                ZoneCode = sample.ZoneCode,
                AisleCode = sample.AisleCode,
                ContiguousLocationsCount = cluster.Count,
                TotalUsableCbm = cluster.Sum(l => l.UsableCbm),
                TotalOccupiedCbm = cluster.Sum(l => l.OccupiedCbm),
                WeightedCubeUtilizationPercent = cluster.Sum(l => l.UsableCbm) > 0m ? Math.Round((cluster.Sum(l => l.OccupiedCbm) / cluster.Sum(l => l.UsableCbm)) * 100m, 2) : 0m,
                TotalExcessCbm = 0m,
                TotalAtRiskValue = 0m,
                LocationIds = cluster.Select(l => l.LocationId).ToList(),
                LocationCodes = cluster.Select(l => l.LocationCode).ToList(),
                RecommendedAction = "Dispatch maintenance team to inspect and clear physical location lock."
            });
        }

        // Macro Facility Rollups (HM-04)
        decimal facUsable = zoneRollups.Sum(z => z.TotalUsableCbm);
        decimal facOcc = zoneRollups.Sum(z => z.TotalOccupiedCbm);
        decimal facWeightedCube = facUsable > 0m ? Math.Round((facOcc / facUsable) * 100m, 2) : 0m;

        int facUsablePallets = zoneRollups.Sum(z => z.TotalUsablePallets);
        int facOccPallets = zoneRollups.Sum(z => z.TotalOccupiedPallets);
        decimal facWeightedPallets = facUsablePallets > 0 ? Math.Round(((decimal)facOccPallets / facUsablePallets) * 100m, 2) : 0m;

        return new SpatialHeatmapProjectionDto
        {
            FacilityId = heatmap.FacilityId,
            FacilityCode = heatmap.FacilityCode,
            FacilityName = heatmap.FacilityName,
            SnapshotDateUtc = asOf,
            ProjectionVersion = 1,
            FacilityEnvelope = heatmap.FacilityEnvelope,
            LocationBoundingBox = heatmap.BoundingBox,
            ZoomPanBounds = heatmap.ZoomPanBounds,
            FacilityTotalUsableCbm = facUsable,
            FacilityTotalOccupiedCbm = facOcc,
            FacilityWeightedCubeUtilizationPercent = facWeightedCube,
            FacilityTotalUsablePallets = facUsablePallets,
            FacilityTotalOccupiedPallets = facOccPallets,
            FacilityWeightedPalletOccupancyPercent = facWeightedPallets,
            FacilityTotalInventoryValue = zoneRollups.Sum(z => z.TotalInventoryValue),
            TotalLocationsEvaluated = cells.Count,
            OutOfBoundsLocationsCount = heatmap.OutOfBoundsLocationsCount,
            MissingCoordinatesLocationsCount = heatmap.MissingCoordinatesLocationsCount,
            DuplicateCoordinatesLocationsCount = heatmap.DuplicateCoordinatesLocationsCount,
            Zones = zoneRollups,
            GridCells = gridCells,
            Hotspots = hotspots,
            Locations = cells,
            FacilityConditionSummary = facilityConditionSummary
        };
    }

    private static List<List<HeatmapLocationCellDto>> ClusterContiguousLocations(
        List<HeatmapLocationCellDto> locations,
        decimal maxDistanceMeters)
    {
        var visited = new HashSet<Guid>();
        var clusters = new List<List<HeatmapLocationCellDto>>();

        foreach (var loc in locations)
        {
            if (visited.Contains(loc.LocationId)) continue;

            var cluster = new List<HeatmapLocationCellDto>();
            var queue = new Queue<HeatmapLocationCellDto>();

            visited.Add(loc.LocationId);
            queue.Enqueue(loc);

            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                cluster.Add(current);

                // Find topological neighbors: Same Zone AND Same Aisle, with physical distance <= maxDistanceMeters
                foreach (var other in locations)
                {
                    if (visited.Contains(other.LocationId)) continue;
                    if (other.ZoneId != current.ZoneId) continue;
                    if (other.AisleCode != current.AisleCode) continue;

                    // Calculate distance if both have coordinates
                    bool isNeighbor = false;
                    if (current.Coordinate.HasCoordinates && other.Coordinate.HasCoordinates)
                    {
                        decimal dx = current.Coordinate.X!.Value - other.Coordinate.X!.Value;
                        decimal dy = current.Coordinate.Y!.Value - other.Coordinate.Y!.Value;
                        decimal dz = current.Coordinate.Z!.Value - other.Coordinate.Z!.Value;
                        double dist = Math.Sqrt((double)(dx * dx + dy * dy + dz * dz));
                        if (dist <= (double)maxDistanceMeters)
                        {
                            isNeighbor = true;
                        }
                    }
                    else if (current.RackCode == other.RackCode)
                    {
                        // Same rack topological fallback
                        isNeighbor = true;
                    }

                    if (isNeighbor)
                    {
                        visited.Add(other.LocationId);
                        queue.Enqueue(other);
                    }
                }
            }

            clusters.Add(cluster);
        }

        return clusters;
    }

    public async Task<IReadOnlyList<SpatialHotspotDto>> GetSpatialHotspotsAsync(
        Guid facilityId,
        DateTime? asOfDateUtc = null,
        CancellationToken cancellationToken = default)
    {
        var projection = await GetSpatialHeatmapProjectionAsync(
            facilityId, null, 2.0m, asOfDateUtc, cancellationToken);
        return projection.Hotspots;
    }

    public async Task<IReadOnlyList<ZoneSpatialRollupDto>> GetZoneSpatialRollupsAsync(
        Guid facilityId,
        DateTime? asOfDateUtc = null,
        CancellationToken cancellationToken = default)
    {
        var projection = await GetSpatialHeatmapProjectionAsync(
            facilityId, null, 2.0m, asOfDateUtc, cancellationToken);
        return projection.Zones;
    }

    #endregion

    private void ValidateLaborCostAccess(Guid facilityId)
    {
        if (_currentUser.TenantId.HasValue)
        {
            throw new UnauthorizedException("Client portal users are not authorized to view internal warehouse workforce analytics.");
        }

        if (_currentUser.FacilityId.HasValue && _currentUser.FacilityId.Value != facilityId)
        {
            throw new UnauthorizedException($"User is restricted to facility {_currentUser.FacilityId.Value} and cannot access labor costs for facility {facilityId}.");
        }

        if (!_currentUser.IsSuperAdmin && !_currentUser.HasPermission(Permissions.Analytics.WorkforceCostView))
        {
            throw new UnauthorizedException("User is not authorized to view financial labor cost analytics.");
        }
    }

    private void ValidateInternalStaffOnly()
    {
        if (_currentUser.UserType == UserType.Driver)
        {
            throw new ForbiddenException("Driver accounts are forbidden from accessing internal warehouse analytics.");
        }

        if (_currentUser.TenantId.HasValue)
        {
            throw new UnauthorizedException("Client portal users are not authorized to view internal warehouse workforce analytics.");
        }
    }

    private void ValidateTenantAccess(Guid clientId)
    {
        if (_currentUser.UserType == UserType.Driver)
        {
            throw new ForbiddenException("Driver accounts are forbidden from accessing tenant analytics.");
        }

        if (_currentUser.IsStaff || _currentUser.IsSuperAdmin)
        {
            return;
        }

        if (_currentUser.TenantId.HasValue && _currentUser.TenantId.Value != clientId)
        {
            throw new UnauthorizedException($"Tenant {_currentUser.TenantId.Value} is not authorized to access analytics for client {clientId}.");
        }
    }

    private void ValidateFacilityAccess(Guid facilityId)
    {
        if (_currentUser.UserType == UserType.Driver)
        {
            throw new ForbiddenException("Driver accounts are forbidden from accessing facility analytics.");
        }

        if (_currentUser.IsSuperAdmin ||
            (_currentUser.IsStaff && (_currentUser.HasPermission(Permissions.Analytics.MultiFacilityView) || _currentUser.HasPermission("Analytics:CrossFacility"))))
        {
            return;
        }

        if (_currentUser.FacilityId.HasValue && _currentUser.FacilityId.Value != facilityId)
        {
            throw new UnauthorizedException($"User is restricted to facility {_currentUser.FacilityId.Value} and cannot access facility {facilityId}.");
        }
    }

    private async Task<string> GetFacilityTimezoneAsync(Guid facilityId, CancellationToken cancellationToken)
    {
        var tz = await _dbContext.Facilities
            .AsNoTracking()
            .Where(f => f.Id == facilityId)
            .Select(f => f.Timezone)
            .FirstOrDefaultAsync(cancellationToken);
        return string.IsNullOrWhiteSpace(tz) ? "UTC" : tz.Trim();
    }

    private static string ConvertUtcToFacilityLocalDate(DateTime utcDateTime, string? facilityTimezone)
    {
        var normalizedUtc = utcDateTime.Kind == DateTimeKind.Utc
            ? utcDateTime
            : DateTime.SpecifyKind(utcDateTime, DateTimeKind.Utc);
        var tz = ResolveFacilityTimeZoneInfo(facilityTimezone);
        var local = TimeZoneInfo.ConvertTimeFromUtc(normalizedUtc, tz);
        return local.ToString("yyyy-MM-dd");
    }

    private static TimeZoneInfo ResolveFacilityTimeZoneInfo(string? timezoneId)
    {
        if (string.IsNullOrWhiteSpace(timezoneId))
            return TimeZoneInfo.Utc;

        var trimmed = timezoneId.Trim();
        if (TimeZoneInfo.TryFindSystemTimeZoneById(trimmed, out var tz))
            return tz;
        if (TimeZoneInfo.TryConvertIanaIdToWindowsId(trimmed, out var winId) &&
            TimeZoneInfo.TryFindSystemTimeZoneById(winId, out var winTz))
            return winTz;

        return TimeZoneInfo.Utc;
    }
}
