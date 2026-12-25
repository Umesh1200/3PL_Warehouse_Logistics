using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Domain.Entities.Analytics;
using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Infrastructure.Services.Analytics;

/// <summary>
/// Service managing read-model projection processing, checkpoint recovery, idempotency deduplication, and replay.
/// Decouples analytical intelligence from operational OLTP tables.
/// DB-SPEC-3PL-2026 Phase 6.0 Analytics Foundation &amp; Phase 6.1 Executive Control Tower.
/// </summary>
public partial class AnalyticsProjectionService : IAnalyticsProjectionService
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ILogger<AnalyticsProjectionService> _logger;
    private readonly Func<DateTime> _utcNowProvider;

    public const string FacilityProductivityProjection = "FacilityProductivity";
    public const string HourlyThroughputProjection = "HourlyThroughput";
    public const string ClientProfitabilityProjection = "ClientProfitability";
    public const string InventoryUtilizationProjection = "InventoryUtilization";
    public const string CarrierPerformanceProjection = "CarrierPerformance";
    public const string DockYardProjection = "DockYard";
    public const string WorkforceProductivityProjection = "WorkforceProductivity";
    public const string InventoryAgingProjection = "InventoryAging";
    public const string LocationSpaceUtilizationProjection = "LocationSpaceUtilization";
    public const string SkuVelocityProjection = "SkuVelocity";

    public AnalyticsProjectionService(
        IApplicationDbContext dbContext,
        ILogger<AnalyticsProjectionService> logger,
        Func<DateTime>? utcNowProvider = null)
    {
        _dbContext = dbContext;
        _logger = logger;
        _utcNowProvider = utcNowProvider ?? (() => DateTime.UtcNow);
    }

    #region Checkpoint & Deduplication

    public Task<ProjectionCheckpoint> GetOrCreateCheckpointAsync(
        string projectionName,
        CancellationToken cancellationToken = default)
    {
        return GetOrCreateCheckpointAsync(projectionName, "default", cancellationToken);
    }

    public async Task<ProjectionCheckpoint> GetOrCreateCheckpointAsync(
        string projectionName,
        string sourceStreamId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(projectionName))
        {
            throw new ValidationException(nameof(projectionName), "Projection name is required.");
        }

        var normalizedName = projectionName.Trim();
        var normalizedStream = string.IsNullOrWhiteSpace(sourceStreamId) ? "default" : sourceStreamId.Trim();
        var checkpoint = await _dbContext.ProjectionCheckpoints
            .FirstOrDefaultAsync(c => c.ProjectionName == normalizedName && c.SourceStreamId == normalizedStream, cancellationToken);

        if (checkpoint == null)
        {
            checkpoint = ProjectionCheckpoint.Create(normalizedName, normalizedStream);
            await _dbContext.ProjectionCheckpoints.AddAsync(checkpoint, cancellationToken);
            await _dbContext.SaveChangesAsync(cancellationToken);
        }

        return checkpoint;
    }

    public async Task<bool> HasEventBeenProcessedAsync(
        string projectionName,
        Guid eventId,
        CancellationToken cancellationToken = default)
    {
        var normalizedName = projectionName.Trim();
        return await _dbContext.AnalyticsEventDeduplicationRecords
            .AnyAsync(d => d.ProjectionName == normalizedName && d.EventId == eventId, cancellationToken);
    }

    public async Task RecordEventDeduplicationAsync(
        string projectionName,
        Guid eventId,
        string eventName,
        CancellationToken cancellationToken = default)
    {
        var record = AnalyticsEventDeduplicationRecord.Create(projectionName, eventId, eventName);
        await _dbContext.AnalyticsEventDeduplicationRecords.AddAsync(record, cancellationToken);
    }

    public Task UpdateCheckpointWatermarkAsync(
        string projectionName,
        Guid eventId,
        long sequenceNumber,
        DateTime timestampUtc,
        CancellationToken cancellationToken = default)
    {
        return UpdateCheckpointWatermarkAsync(projectionName, "default", eventId, sequenceNumber, timestampUtc, cancellationToken);
    }

    public async Task UpdateCheckpointWatermarkAsync(
        string projectionName,
        string sourceStreamId,
        Guid eventId,
        long sequenceNumber,
        DateTime timestampUtc,
        CancellationToken cancellationToken = default)
    {
        var checkpoint = await GetOrCreateCheckpointAsync(projectionName, sourceStreamId, cancellationToken);
        checkpoint.UpdateWatermark(eventId, sequenceNumber, timestampUtc);
    }

    public Task ResetProjectionCheckpointAsync(
        string projectionName,
        ProjectionReplayMode replayMode,
        DateTime? fromDateUtc = null,
        CancellationToken cancellationToken = default)
    {
        return ResetProjectionCheckpointAsync(projectionName, "default", replayMode, fromDateUtc, cancellationToken);
    }

    public async Task ResetProjectionCheckpointAsync(
        string projectionName,
        string sourceStreamId,
        ProjectionReplayMode replayMode,
        DateTime? fromDateUtc = null,
        CancellationToken cancellationToken = default)
    {
        var checkpoint = await GetOrCreateCheckpointAsync(projectionName, sourceStreamId, cancellationToken);

        if (replayMode == ProjectionReplayMode.FromBeginning)
        {
            checkpoint.ResetToBeginning();
        }
        else
        {
            checkpoint.MarkReplaying();
            if (fromDateUtc.HasValue)
            {
                checkpoint.LastProcessedTimestampUtc = fromDateUtc.Value;
            }
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    #endregion

    #region Operational Throughput Projections (Daily & Hourly)

    private async Task ProcessOrderReceivedAsyncCore(
        Guid eventId,
        long sequenceNumber,
        Guid facilityId,
        Guid clientId,
        DateTime timestampUtc,
        int orderCount = 1,
        CancellationToken cancellationToken = default)
    {
        if (await HasEventBeenProcessedAsync(FacilityProductivityProjection, eventId, cancellationToken))
        {
            return;
        }

        var dateUtc = timestampUtc.Date;
        var summary = await GetOrCreateFacilitySummaryAsync(facilityId, dateUtc, TimeGrain.Daily, cancellationToken);
        summary.RecordOrderReceived(orderCount);

        var hourly = await GetOrCreateHourlySnapshotAsync(facilityId, timestampUtc, cancellationToken);
        hourly.RecordOrderReceived(orderCount);

        await RecordEventDeduplicationAsync(FacilityProductivityProjection, eventId, nameof(ProcessOrderReceivedAsync), cancellationToken);
        await UpdateCheckpointWatermarkAsync(FacilityProductivityProjection, eventId, sequenceNumber, timestampUtc, cancellationToken);

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task ProcessOrderAllocatedAsyncCore(
        Guid eventId,
        long sequenceNumber,
        Guid facilityId,
        Guid clientId,
        DateTime timestampUtc,
        int orderCount = 1,
        CancellationToken cancellationToken = default)
    {
        if (await HasEventBeenProcessedAsync(FacilityProductivityProjection, eventId, cancellationToken))
        {
            return;
        }

        var dateUtc = timestampUtc.Date;
        var summary = await GetOrCreateFacilitySummaryAsync(facilityId, dateUtc, TimeGrain.Daily, cancellationToken);
        summary.RecordOrderAllocated(orderCount);

        var hourly = await GetOrCreateHourlySnapshotAsync(facilityId, timestampUtc, cancellationToken);
        hourly.RecordOrderAllocated(orderCount);

        await RecordEventDeduplicationAsync(FacilityProductivityProjection, eventId, nameof(ProcessOrderAllocatedAsync), cancellationToken);
        await UpdateCheckpointWatermarkAsync(FacilityProductivityProjection, eventId, sequenceNumber, timestampUtc, cancellationToken);

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task ProcessPickCompletedAsyncCore(
        Guid eventId,
        long sequenceNumber,
        Guid facilityId,
        Guid clientId,
        DateTime timestampUtc,
        int lines,
        int units,
        decimal pickDurationHours = 0m,
        CancellationToken cancellationToken = default)
    {
        if (await HasEventBeenProcessedAsync(FacilityProductivityProjection, eventId, cancellationToken))
        {
            return;
        }

        var dateUtc = timestampUtc.Date;
        var summary = await GetOrCreateFacilitySummaryAsync(facilityId, dateUtc, TimeGrain.Daily, cancellationToken);
        summary.RecordPickCompleted(lines, units, pickDurationHours);

        var hourly = await GetOrCreateHourlySnapshotAsync(facilityId, timestampUtc, cancellationToken);
        hourly.RecordPickCompleted(lines, units, pickDurationHours);

        await RecordEventDeduplicationAsync(FacilityProductivityProjection, eventId, nameof(ProcessPickCompletedAsync), cancellationToken);
        await UpdateCheckpointWatermarkAsync(FacilityProductivityProjection, eventId, sequenceNumber, timestampUtc, cancellationToken);

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task ProcessPackCompletedAsyncCore(
        Guid eventId,
        long sequenceNumber,
        Guid facilityId,
        Guid clientId,
        DateTime timestampUtc,
        int cartons,
        CancellationToken cancellationToken = default)
    {
        if (await HasEventBeenProcessedAsync(FacilityProductivityProjection, eventId, cancellationToken))
        {
            return;
        }

        var dateUtc = timestampUtc.Date;
        var summary = await GetOrCreateFacilitySummaryAsync(facilityId, dateUtc, TimeGrain.Daily, cancellationToken);
        summary.RecordPackCompleted(cartons);

        var hourly = await GetOrCreateHourlySnapshotAsync(facilityId, timestampUtc, cancellationToken);
        hourly.RecordPackCompleted(cartons);

        await RecordEventDeduplicationAsync(FacilityProductivityProjection, eventId, nameof(ProcessPackCompletedAsync), cancellationToken);
        await UpdateCheckpointWatermarkAsync(FacilityProductivityProjection, eventId, sequenceNumber, timestampUtc, cancellationToken);

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task ProcessOrderDispatchedAsyncCore(
        Guid eventId,
        long sequenceNumber,
        Guid facilityId,
        Guid clientId,
        DateTime timestampUtc,
        int packages = 1,
        decimal cycleTimeHours = 0m,
        bool eligibleCutoff = false,
        bool sameDayDispatched = false,
        CancellationToken cancellationToken = default)
    {
        if (await HasEventBeenProcessedAsync(FacilityProductivityProjection, eventId, cancellationToken))
        {
            return;
        }

        var dateUtc = timestampUtc.Date;
        var summary = await GetOrCreateFacilitySummaryAsync(facilityId, dateUtc, TimeGrain.Daily, cancellationToken);
        summary.RecordOrderDispatched(packages, cycleTimeHours, eligibleCutoff, sameDayDispatched);

        var hourly = await GetOrCreateHourlySnapshotAsync(facilityId, timestampUtc, cancellationToken);
        hourly.RecordOrderDispatched(packages, cycleTimeHours, eligibleCutoff, sameDayDispatched);

        await RecordEventDeduplicationAsync(FacilityProductivityProjection, eventId, nameof(ProcessOrderDispatchedAsync), cancellationToken);
        await UpdateCheckpointWatermarkAsync(FacilityProductivityProjection, eventId, sequenceNumber, timestampUtc, cancellationToken);

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task ProcessInboundReceivedAsyncCore(
        Guid eventId,
        long sequenceNumber,
        Guid facilityId,
        Guid clientId,
        DateTime timestampUtc,
        int pallets = 1,
        CancellationToken cancellationToken = default)
    {
        if (await HasEventBeenProcessedAsync(FacilityProductivityProjection, eventId, cancellationToken))
        {
            return;
        }

        var dateUtc = timestampUtc.Date;
        var summary = await GetOrCreateFacilitySummaryAsync(facilityId, dateUtc, TimeGrain.Daily, cancellationToken);
        summary.RecordInboundReceived(pallets);

        var hourly = await GetOrCreateHourlySnapshotAsync(facilityId, timestampUtc, cancellationToken);
        hourly.RecordInboundReceived(pallets);

        await RecordEventDeduplicationAsync(FacilityProductivityProjection, eventId, nameof(ProcessInboundReceivedAsync), cancellationToken);
        await UpdateCheckpointWatermarkAsync(FacilityProductivityProjection, eventId, sequenceNumber, timestampUtc, cancellationToken);

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task ProcessPutawayCompletedAsyncCore(
        Guid eventId,
        long sequenceNumber,
        Guid facilityId,
        Guid clientId,
        DateTime timestampUtc,
        int pallets = 1,
        decimal putawayDurationHours = 0m,
        CancellationToken cancellationToken = default)
    {
        if (await HasEventBeenProcessedAsync(FacilityProductivityProjection, eventId, cancellationToken))
        {
            return;
        }

        var dateUtc = timestampUtc.Date;
        var summary = await GetOrCreateFacilitySummaryAsync(facilityId, dateUtc, TimeGrain.Daily, cancellationToken);
        summary.RecordPutawayCompleted(pallets, putawayDurationHours);

        var hourly = await GetOrCreateHourlySnapshotAsync(facilityId, timestampUtc, cancellationToken);
        hourly.RecordPutawayCompleted(pallets, putawayDurationHours);

        await RecordEventDeduplicationAsync(FacilityProductivityProjection, eventId, nameof(ProcessPutawayCompletedAsync), cancellationToken);
        await UpdateCheckpointWatermarkAsync(FacilityProductivityProjection, eventId, sequenceNumber, timestampUtc, cancellationToken);

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task ProcessReturnInspectedAsyncCore(
        Guid eventId,
        long sequenceNumber,
        Guid facilityId,
        Guid clientId,
        DateTime timestampUtc,
        int returnItems = 1,
        CancellationToken cancellationToken = default)
    {
        if (await HasEventBeenProcessedAsync(FacilityProductivityProjection, eventId, cancellationToken))
        {
            return;
        }

        var dateUtc = timestampUtc.Date;
        var summary = await GetOrCreateFacilitySummaryAsync(facilityId, dateUtc, TimeGrain.Daily, cancellationToken);
        summary.RecordReturnInspected(returnItems);

        var hourly = await GetOrCreateHourlySnapshotAsync(facilityId, timestampUtc, cancellationToken);
        hourly.RecordReturnInspected(returnItems);

        await RecordEventDeduplicationAsync(FacilityProductivityProjection, eventId, nameof(ProcessReturnInspectedAsync), cancellationToken);
        await UpdateCheckpointWatermarkAsync(FacilityProductivityProjection, eventId, sequenceNumber, timestampUtc, cancellationToken);

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    #endregion

    #region Commercial & Billing Projections

    private async Task ProcessCommercialActivityRatedAsyncCore(
        Guid eventId,
        long sequenceNumber,
        Guid clientId,
        Guid? facilityId,
        DateTime timestampUtc,
        BillableActivityType activityType,
        decimal amount,
        decimal directCost = 0m,
        CancellationToken cancellationToken = default)
    {
        if (await HasEventBeenProcessedAsync(ClientProfitabilityProjection, eventId, cancellationToken))
        {
            return;
        }

        var dateUtc = timestampUtc.Date;
        var summaries = await GetOrCreateClientSummariesAsync(clientId, facilityId, dateUtc, TimeGrain.Daily, cancellationToken);

        foreach (var summary in summaries)
        {
            switch (activityType)
            {
                case BillableActivityType.StoragePalletDay:
                case BillableActivityType.StorageCartonDay:
                case BillableActivityType.StorageCbmDay:
                    summary.AddStorageRevenue(amount);
                    break;
                case BillableActivityType.InboundReceiving:
                case BillableActivityType.InboundInspection:
                case BillableActivityType.Putaway:
                case BillableActivityType.CrossDock:
                case BillableActivityType.OrderProcessing:
                case BillableActivityType.PickLine:
                case BillableActivityType.PickUnit:
                case BillableActivityType.PackingCarton:
                case BillableActivityType.PackagingMaterial:
                case BillableActivityType.ShippingHandling:
                case BillableActivityType.ReturnProcessing:
                case BillableActivityType.ReturnInspection:
                case BillableActivityType.Restocking:
                    summary.AddHandlingRevenue(amount, directCost);
                    break;
                case BillableActivityType.CarrierFreight:
                    summary.AddFreightRevenue(amount, directCost);
                    break;
                case BillableActivityType.SpecialHandling:
                case BillableActivityType.KittingAndAssembly:
                case BillableActivityType.CustomVas:
                default:
                    summary.AddVasRevenue(amount, directCost);
                    break;
            }
        }

        await RecordEventDeduplicationAsync(ClientProfitabilityProjection, eventId, nameof(ProcessCommercialActivityRatedAsync), cancellationToken);
        await UpdateCheckpointWatermarkAsync(ClientProfitabilityProjection, eventId, sequenceNumber, timestampUtc, cancellationToken);

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task ProcessInvoiceIssuedAsyncCore(
        Guid eventId,
        long sequenceNumber,
        Guid clientId,
        Guid? facilityId,
        DateTime timestampUtc,
        decimal subtotal,
        decimal tax,
        CancellationToken cancellationToken = default)
    {
        if (await HasEventBeenProcessedAsync(ClientProfitabilityProjection, eventId, cancellationToken))
        {
            return;
        }

        var dateUtc = DateTime.SpecifyKind(timestampUtc.Date, DateTimeKind.Utc);

        // P755-F06-R01-T01: Acquire the shared PostgreSQL facility advisory lock BEFORE reading canonical
        // partitions or mutating legacy summaries so ordinary projection events and manual facility
        // recalculations serialize deterministically in BOTH execution orders without losing or
        // double-counting persisted invoices or fabricating single-currency rows for mixed-currency days.
        if (facilityId.HasValue &&
            _dbContext is DbContext efDb &&
            efDb.Database.IsNpgsql() &&
            efDb.Database.CurrentTransaction != null)
        {
            var lockKey = $"profitability_proj:{facilityId.Value:N}";
            await efDb.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0::bigint))",
                cancellationToken);
        }

        var canonicalFacilityPartitions = facilityId.HasValue
            ? await _dbContext.DailyClientProfitabilityPartitions
                .AsNoTracking()
                .Where(p => p.ClientId == clientId &&
                            p.FacilityId == facilityId.Value &&
                            p.DateUtc == dateUtc)
                .ToListAsync(cancellationToken)
            : [];

        // If canonical profitability already owns a mixed-currency client-facility-day (>1 currencies),
        // preserve P755-F05-R01 by NOT fabricating or mutating a single-currency facility legacy summary.
        var effectiveFacilityIdForLegacy = canonicalFacilityPartitions.Count > 1 ? null : facilityId;
        var summaries = await GetOrCreateClientSummariesAsync(clientId, effectiveFacilityIdForLegacy, dateUtc, TimeGrain.Daily, cancellationToken);

        foreach (var summary in summaries)
        {
            if (summary.FacilityId.HasValue && canonicalFacilityPartitions.Count == 1)
            {
                // Canonical single-currency partition already exists for this client-facility-day (e.g., manual
                // RecalculateProfitabilityAsync ran before this projection event). Reconcile idempotently against
                // authoritative durable non-draft/non-voided Invoices so the invoice is NEVER double-counted.
                var nextDayUtc = dateUtc.AddDays(1);
                var durableInvoices = await _dbContext.Invoices
                    .AsNoTracking()
                    .Where(i => i.ClientId == clientId &&
                                i.FacilityId == summary.FacilityId.Value &&
                                i.InvoiceDate >= dateUtc &&
                                i.InvoiceDate < nextDayUtc &&
                                i.Status != InvoiceStatus.Draft &&
                                i.Status != InvoiceStatus.Voided)
                    .ToListAsync(cancellationToken);

                if (durableInvoices.Count > 0)
                {
                    var distinctDurableCurrencies = durableInvoices
                        .Select(i => i.Currency)
                        .Where(c => !string.IsNullOrWhiteSpace(c))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();

                    if (distinctDurableCurrencies.Count == 1)
                    {
                        summary.Currency = distinctDurableCurrencies[0].Trim().ToUpperInvariant();
                        summary.InvoicesIssuedCount = durableInvoices.Count;
                        summary.TotalInvoicedAmount = durableInvoices.Sum(i => i.SubtotalAmount + i.TaxAmount);
                        summary.TotalTaxAmount = durableInvoices.Sum(i => i.TaxAmount);
                        summary.OutstandingArBalance = durableInvoices.Sum(i => i.OutstandingBalance);
                        continue;
                    }
                }
            }

            summary.RecordInvoiceIssued(subtotal, tax);
        }

        await RecordEventDeduplicationAsync(ClientProfitabilityProjection, eventId, nameof(ProcessInvoiceIssuedAsync), cancellationToken);
        await UpdateCheckpointWatermarkAsync(ClientProfitabilityProjection, eventId, sequenceNumber, timestampUtc, cancellationToken);

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task ProcessPaymentCollectedAsyncCore(
        Guid eventId,
        long sequenceNumber,
        Guid clientId,
        DateTime timestampUtc,
        decimal paymentAmount,
        CancellationToken cancellationToken = default)
    {
        if (await HasEventBeenProcessedAsync(ClientProfitabilityProjection, eventId, cancellationToken))
        {
            return;
        }

        var dateUtc = timestampUtc.Date;
        var summaries = await GetOrCreateClientSummariesAsync(clientId, null, dateUtc, TimeGrain.Daily, cancellationToken);

        foreach (var summary in summaries)
        {
            summary.RecordPaymentCollected(paymentAmount);
        }

        await RecordEventDeduplicationAsync(ClientProfitabilityProjection, eventId, nameof(ProcessPaymentCollectedAsync), cancellationToken);
        await UpdateCheckpointWatermarkAsync(ClientProfitabilityProjection, eventId, sequenceNumber, timestampUtc, cancellationToken);

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task ProcessCreditAppliedAsyncCore(
        Guid eventId,
        long sequenceNumber,
        Guid clientId,
        DateTime timestampUtc,
        decimal creditAmount,
        CancellationToken cancellationToken = default)
    {
        if (await HasEventBeenProcessedAsync(ClientProfitabilityProjection, eventId, cancellationToken))
        {
            return;
        }

        var dateUtc = timestampUtc.Date;
        var summaries = await GetOrCreateClientSummariesAsync(clientId, null, dateUtc, TimeGrain.Daily, cancellationToken);

        foreach (var summary in summaries)
        {
            summary.RecordCreditApplied(creditAmount);
        }

        await RecordEventDeduplicationAsync(ClientProfitabilityProjection, eventId, nameof(ProcessCreditAppliedAsync), cancellationToken);
        await UpdateCheckpointWatermarkAsync(ClientProfitabilityProjection, eventId, sequenceNumber, timestampUtc, cancellationToken);

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    #endregion

    #region Carrier Performance Projections

    private async Task ProcessCarrierDispatchedAsyncCore(
        Guid eventId,
        long sequenceNumber,
        string carrierCode,
        CarrierServiceLevel serviceLevel,
        Guid facilityId,
        DateTime timestampUtc,
        int count = 1,
        CancellationToken cancellationToken = default)
    {
        if (await HasEventBeenProcessedAsync(CarrierPerformanceProjection, eventId, cancellationToken))
        {
            return;
        }

        var dateUtc = timestampUtc.Date;
        var record = await GetOrCreateCarrierRecordAsync(carrierCode, serviceLevel, facilityId, dateUtc, TimeGrain.Daily, cancellationToken);
        record.RecordDispatch(count);

        await RecordEventDeduplicationAsync(CarrierPerformanceProjection, eventId, nameof(ProcessCarrierDispatchedAsync), cancellationToken);
        await UpdateCheckpointWatermarkAsync(CarrierPerformanceProjection, eventId, sequenceNumber, timestampUtc, cancellationToken);

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task ProcessCarrierDeliveredAsyncCore(
        Guid eventId,
        long sequenceNumber,
        string carrierCode,
        CarrierServiceLevel serviceLevel,
        Guid facilityId,
        DateTime timestampUtc,
        bool isOnTime,
        bool isFirstAttempt,
        decimal transitDays,
        CancellationToken cancellationToken = default)
    {
        if (await HasEventBeenProcessedAsync(CarrierPerformanceProjection, eventId, cancellationToken))
        {
            return;
        }

        var dateUtc = timestampUtc.Date;
        var record = await GetOrCreateCarrierRecordAsync(carrierCode, serviceLevel, facilityId, dateUtc, TimeGrain.Daily, cancellationToken);
        record.RecordDelivery(isOnTime, isFirstAttempt, transitDays);

        await RecordEventDeduplicationAsync(CarrierPerformanceProjection, eventId, nameof(ProcessCarrierDeliveredAsync), cancellationToken);
        await UpdateCheckpointWatermarkAsync(CarrierPerformanceProjection, eventId, sequenceNumber, timestampUtc, cancellationToken);

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task ProcessCarrierExceptionAsyncCore(
        Guid eventId,
        long sequenceNumber,
        string carrierCode,
        CarrierServiceLevel serviceLevel,
        Guid facilityId,
        DateTime timestampUtc,
        int count = 1,
        CancellationToken cancellationToken = default)
    {
        if (await HasEventBeenProcessedAsync(CarrierPerformanceProjection, eventId, cancellationToken))
        {
            return;
        }

        var dateUtc = timestampUtc.Date;
        var record = await GetOrCreateCarrierRecordAsync(carrierCode, serviceLevel, facilityId, dateUtc, TimeGrain.Daily, cancellationToken);
        record.RecordException(count);

        await RecordEventDeduplicationAsync(CarrierPerformanceProjection, eventId, nameof(ProcessCarrierExceptionAsync), cancellationToken);
        await UpdateCheckpointWatermarkAsync(CarrierPerformanceProjection, eventId, sequenceNumber, timestampUtc, cancellationToken);

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    #endregion

    #region Inventory Utilization Snapshot Ingestion

    private async Task ProcessInventorySnapshotAsyncCore(
        Guid eventId,
        long sequenceNumber,
        Guid facilityId,
        Guid? clientId,
        DateTime dateUtc,
        int totalLocations,
        int occupiedLocations,
        decimal totalCbm,
        decimal occupiedCbm,
        int activeSkus,
        int totalUnits,
        decimal totalValue,
        int deadSkus,
        int deadUnits,
        decimal deadValue,
        CancellationToken cancellationToken = default)
    {
        if (await HasEventBeenProcessedAsync(InventoryUtilizationProjection, eventId, cancellationToken))
        {
            return;
        }

        var normalizedDate = dateUtc.Date;
        var snapshot = await _dbContext.DailyInventoryUtilizationSnapshots
            .FirstOrDefaultAsync(s => s.FacilityId == facilityId && s.ClientId == clientId && s.DateUtc == normalizedDate && s.TimeGrain == TimeGrain.Daily, cancellationToken);

        if (snapshot == null)
        {
            snapshot = DailyInventoryUtilizationSnapshot.Create(facilityId, normalizedDate, TimeGrain.Daily, clientId);
            await _dbContext.DailyInventoryUtilizationSnapshots.AddAsync(snapshot, cancellationToken);
        }

        snapshot.UpdateCapacity(totalLocations, occupiedLocations, totalCbm, occupiedCbm);
        snapshot.UpdateInventoryComposition(activeSkus, totalUnits, totalValue, deadSkus, deadUnits, deadValue);

        await RecordEventDeduplicationAsync(InventoryUtilizationProjection, eventId, nameof(ProcessInventorySnapshotAsync), cancellationToken);
        await UpdateCheckpointWatermarkAsync(InventoryUtilizationProjection, eventId, sequenceNumber, dateUtc, cancellationToken);

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    #endregion

    #region Dock & Yard Operational Events Ingestion

    private async Task ProcessTruckCheckedInAsyncCore(
        Guid eventId,
        long sequenceNumber,
        Guid facilityId,
        DateTime timestampUtc,
        int count = 1,
        CancellationToken cancellationToken = default)
    {
        if (await HasEventBeenProcessedAsync(DockYardProjection, eventId, cancellationToken))
        {
            return;
        }

        var snapshot = await GetOrCreateDockYardSnapshotAsync(facilityId, timestampUtc, TimeGrain.Daily, cancellationToken);
        snapshot.RecordTruckCheckIn(count);

        await RecordEventDeduplicationAsync(DockYardProjection, eventId, nameof(ProcessTruckCheckedInAsync), cancellationToken);
        await UpdateCheckpointWatermarkAsync(DockYardProjection, eventId, sequenceNumber, timestampUtc, cancellationToken);

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task ProcessTruckSpottedAtDockAsyncCore(
        Guid eventId,
        long sequenceNumber,
        Guid facilityId,
        DateTime timestampUtc,
        decimal yardWaitMinutes,
        int count = 1,
        CancellationToken cancellationToken = default)
    {
        if (await HasEventBeenProcessedAsync(DockYardProjection, eventId, cancellationToken))
        {
            return;
        }

        var snapshot = await GetOrCreateDockYardSnapshotAsync(facilityId, timestampUtc, TimeGrain.Daily, cancellationToken);
        snapshot.RecordTruckSpottedAtDock(yardWaitMinutes, count);

        await RecordEventDeduplicationAsync(DockYardProjection, eventId, nameof(ProcessTruckSpottedAtDockAsync), cancellationToken);
        await UpdateCheckpointWatermarkAsync(DockYardProjection, eventId, sequenceNumber, timestampUtc, cancellationToken);

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task ProcessDockReleasedAsyncCore(
        Guid eventId,
        long sequenceNumber,
        Guid facilityId,
        DateTime timestampUtc,
        decimal dockServiceMinutes,
        int count = 1,
        CancellationToken cancellationToken = default)
    {
        if (await HasEventBeenProcessedAsync(DockYardProjection, eventId, cancellationToken))
        {
            return;
        }

        var snapshot = await GetOrCreateDockYardSnapshotAsync(facilityId, timestampUtc, TimeGrain.Daily, cancellationToken);
        snapshot.RecordDockReleased(dockServiceMinutes, count);

        await RecordEventDeduplicationAsync(DockYardProjection, eventId, nameof(ProcessDockReleasedAsync), cancellationToken);
        await UpdateCheckpointWatermarkAsync(DockYardProjection, eventId, sequenceNumber, timestampUtc, cancellationToken);

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task ProcessTruckDepartedAsyncCore(
        Guid eventId,
        long sequenceNumber,
        Guid facilityId,
        DateTime timestampUtc,
        decimal totalTurnTimeMinutes,
        int count = 1,
        CancellationToken cancellationToken = default)
    {
        if (await HasEventBeenProcessedAsync(DockYardProjection, eventId, cancellationToken))
        {
            return;
        }

        var snapshot = await GetOrCreateDockYardSnapshotAsync(facilityId, timestampUtc, TimeGrain.Daily, cancellationToken);
        snapshot.RecordTruckDeparture(totalTurnTimeMinutes, count);

        await RecordEventDeduplicationAsync(DockYardProjection, eventId, nameof(ProcessTruckDepartedAsync), cancellationToken);
        await UpdateCheckpointWatermarkAsync(DockYardProjection, eventId, sequenceNumber, timestampUtc, cancellationToken);

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task ProcessDockYardCapacityUpdatedAsyncCore(
        Guid eventId,
        long sequenceNumber,
        Guid facilityId,
        DateTime timestampUtc,
        int totalDoors,
        int occupiedDoors,
        int totalYardSpots,
        int occupiedYardSpots,
        CancellationToken cancellationToken = default)
    {
        if (await HasEventBeenProcessedAsync(DockYardProjection, eventId, cancellationToken))
        {
            return;
        }

        var snapshot = await GetOrCreateDockYardSnapshotAsync(facilityId, timestampUtc, TimeGrain.Daily, cancellationToken);
        snapshot.UpdateCapacity(totalDoors, occupiedDoors, totalYardSpots, occupiedYardSpots);

        await RecordEventDeduplicationAsync(DockYardProjection, eventId, nameof(ProcessDockYardCapacityUpdatedAsync), cancellationToken);
        await UpdateCheckpointWatermarkAsync(DockYardProjection, eventId, sequenceNumber, timestampUtc, cancellationToken);

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    #endregion

    #region Workforce & Labor Productivity Events Ingestion

    private async Task ProcessWorkerTaskExecutionAsyncCore(
        Guid eventId,
        long sequenceNumber,
        Guid taskId,
        WarehouseLaborActivityType activityType,
        Guid workerUserId,
        Guid facilityId,
        string department,
        int units,
        int lines,
        int cartons,
        int pallets,
        DateTime startedAtUtc,
        DateTime completedAtUtc,
        decimal? overrideStandardSeconds = null,
        decimal hourlyWageRate = 0m,
        LaborComplexityFactor complexity = LaborComplexityFactor.Standard,
        WarehouseEquipmentType equipment = WarehouseEquipmentType.ManualCart,
        Guid? zoneId = null,
        decimal travelDistanceMeters = 0m,
        CancellationToken cancellationToken = default,
        string? wageCurrencyCode = null)
    {
        if (await HasEventBeenProcessedAsync(WorkforceProductivityProjection, eventId, cancellationToken))
        {
            _logger.LogInformation("Workforce task execution event {EventId} has already been processed. Skipping.", eventId);
            return;
        }

        var completedUtc = completedAtUtc.Kind == DateTimeKind.Utc
            ? completedAtUtc
            : DateTime.SpecifyKind(completedAtUtc, DateTimeKind.Utc);
        var startedUtc = startedAtUtc.Kind == DateTimeKind.Utc
            ? startedAtUtc
            : DateTime.SpecifyKind(startedAtUtc, DateTimeKind.Utc);

        decimal standardSeconds;
        Guid? standardProfileId = null;
        int standardProfileVersion = 1;
        string standardEvaluationSource;

        if (overrideStandardSeconds.HasValue && overrideStandardSeconds.Value > 0m)
        {
            standardSeconds = overrideStandardSeconds.Value;
            standardEvaluationSource = "ExplicitOverrideStandard";
        }
        else
        {
            var equipMultiplier = GetEquipmentFactor(equipment);
            var compMultiplier = GetComplexityMultiplier(complexity);

            // Deterministic Precedence Resolution with Effective-Date Filtering:
            // Rank 1: Specific Facility + Specific Zone
            // Rank 2: Specific Facility + General Zone
            // Rank 3: Platform Default + Specific Zone
            // Rank 4: Platform Default + General Zone
            var profilesQuery = _dbContext.LaborStandardProfiles
                .Where(p => p.IsActive &&
                            p.ActivityType == activityType &&
                            (p.FacilityId == facilityId || p.FacilityId == null) &&
                            p.EffectiveFromUtc <= completedUtc &&
                            (p.EffectiveToUtc == null || completedUtc < p.EffectiveToUtc));

            if (zoneId.HasValue)
            {
                profilesQuery = profilesQuery.Where(p => p.ZoneId == zoneId || p.ZoneId == null);
            }
            else
            {
                profilesQuery = profilesQuery.Where(p => p.ZoneId == null);
            }

            var profile = await profilesQuery
                .OrderBy(p => p.FacilityId.HasValue && p.ZoneId.HasValue ? 0 :
                               p.FacilityId.HasValue ? 1 :
                               p.ZoneId.HasValue ? 2 : 3)
                .ThenByDescending(p => p.Version)
                .ThenByDescending(p => p.EffectiveFromUtc)
                .FirstOrDefaultAsync(cancellationToken);

            if (profile != null)
            {
                standardSeconds = profile.CalculateStandardDurationSeconds(
                    units, lines, cartons, pallets, travelDistanceMeters, equipMultiplier, compMultiplier);
                standardProfileId = profile.Id;
                standardProfileVersion = profile.Version;
                standardEvaluationSource = "ConfiguredLaborStandard";
            }
            else
            {
                // Default engineered baseline fallback (explicitly tagged as unconfigured standard)
                var baseSetup = 30.0m;
                var raw = baseSetup + (units * 5.0m) + (lines * 10.0m) + (cartons * 15.0m) + (pallets * 60.0m) + (travelDistanceMeters * 0.5m);
                standardSeconds = Math.Max(1.0m, Math.Round(raw * equipMultiplier * compMultiplier, 2, MidpointRounding.AwayFromZero));
                standardEvaluationSource = "FallbackUnconfiguredStandard";
            }
        }

        // Resolve authoritative facility schedule, timezone, and working calendar context
        var scheduleContext = await WorkforceScheduleContextResolver.ResolveAsync(
            _dbContext, facilityId, completedUtc, department, activityType, zoneId, cancellationToken);

        // Validate explicitly supplied event-time wage currency (never infer from mutable facility config)
        string? validatedCurrency = null;
        string wageProvenanceStatus;
        if (hourlyWageRate <= 0m)
        {
            wageProvenanceStatus = "UnavailableMissingWage";
        }
        else if (!string.IsNullOrWhiteSpace(wageCurrencyCode))
        {
            var isValidCurrency = await WorkforceScheduleContextResolver.IsCurrencyActiveInMasterAsync(
                _dbContext, wageCurrencyCode, cancellationToken);
            if (isValidCurrency)
            {
                validatedCurrency = wageCurrencyCode.Trim().ToUpperInvariant();
                wageProvenanceStatus = "AuthoritativeEventWage";
            }
            else
            {
                wageProvenanceStatus = "UnavailableInvalidCurrency";
            }
        }
        else
        {
            wageProvenanceStatus = "UnavailableUnknownLegacyCurrency";
        }

        var executionLog = WorkerTaskExecutionLog.Create(
            taskId,
            activityType,
            workerUserId,
            facilityId,
            department,
            units,
            lines,
            cartons,
            pallets,
            startedUtc,
            completedUtc,
            standardSeconds,
            hourlyWageRate,
            complexity,
            equipment,
            zoneId,
            travelDistanceMeters,
            standardProfileId,
            standardProfileVersion,
            validatedCurrency,
            wageProvenanceStatus,
            standardEvaluationSource,
            scheduleContext.FacilityLocalDate,
            eventShiftMinutes: scheduleContext.HasAuthoritativeSchedule ? scheduleContext.TotalShiftMinutes : null,
            eventScheduledBreakMinutes: scheduleContext.HasAuthoritativeBreakConfig ? scheduleContext.ScheduledBreakMinutes : null,
            eventHasAuthoritativeSchedule: scheduleContext.HasAuthoritativeSchedule,
            eventShiftMinutesSource: scheduleContext.ShiftMinutesSource,
            eventFacilityTimezone: scheduleContext.FacilityTimezone,
            eventIsWorkingDay: scheduleContext.IsWorkingDay,
            eventCalendarStatus: scheduleContext.CalendarStatus,
            eventIsOvernightShift: scheduleContext.IsOvernightShift);

        await _dbContext.WorkerTaskExecutionLogs.AddAsync(executionLog, cancellationToken);

        var summary = await GetOrCreateWorkerSummaryAsync(
            workerUserId, facilityId, department, completedUtc, scheduleContext, cancellationToken);
        summary.RecordTaskExecution(
            units, lines, cartons, pallets,
            executionLog.ActualDurationSeconds, executionLog.StandardDurationSeconds,
            hourlyWageRate, startedUtc, completedUtc,
            validatedCurrency, wageProvenanceStatus, DateTime.UtcNow);

        await RecordEventDeduplicationAsync(WorkforceProductivityProjection, eventId, nameof(ProcessWorkerTaskExecutionAsync), cancellationToken);
        await UpdateCheckpointWatermarkAsync(WorkforceProductivityProjection, eventId, sequenceNumber, completedUtc, cancellationToken);

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task ProcessWorkerIdleIntervalAsyncCore(
        Guid eventId,
        long sequenceNumber,
        Guid workerUserId,
        Guid facilityId,
        string department,
        DateTime startedAtUtc,
        DateTime endedAtUtc,
        LaborIdleTimeReason reasonCode,
        bool supervisorApproved = false,
        string? notes = null,
        CancellationToken cancellationToken = default)
    {
        if (await HasEventBeenProcessedAsync(WorkforceProductivityProjection, eventId, cancellationToken))
        {
            _logger.LogInformation("Workforce idle interval event {EventId} has already been processed. Skipping.", eventId);
            return;
        }

        var startedUtc = startedAtUtc.Kind == DateTimeKind.Utc
            ? startedAtUtc
            : DateTime.SpecifyKind(startedAtUtc, DateTimeKind.Utc);
        var endedUtc = endedAtUtc.Kind == DateTimeKind.Utc
            ? endedAtUtc
            : DateTime.SpecifyKind(endedAtUtc, DateTimeKind.Utc);

        var idleRecord = WorkerIdleIntervalRecord.Create(
            workerUserId,
            facilityId,
            department,
            startedUtc,
            endedUtc,
            reasonCode,
            supervisorApproved,
            notes);

        await _dbContext.WorkerIdleIntervalRecords.AddAsync(idleRecord, cancellationToken);

        var scheduleContext = await WorkforceScheduleContextResolver.ResolveAsync(
            _dbContext, facilityId, startedUtc, department, null, null, cancellationToken);

        var summary = await GetOrCreateWorkerSummaryAsync(
            workerUserId, facilityId, department, startedUtc, scheduleContext, cancellationToken);
        summary.RecordIdleInterval(idleRecord.DurationMinutes, reasonCode);

        await RecordEventDeduplicationAsync(WorkforceProductivityProjection, eventId, nameof(ProcessWorkerIdleIntervalAsync), cancellationToken);
        await UpdateCheckpointWatermarkAsync(WorkforceProductivityProjection, eventId, sequenceNumber, endedUtc, cancellationToken);

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task UpsertLaborStandardProfileAsync(LaborStandardProfile profile, CancellationToken cancellationToken = default)
    {
        var existing = await _dbContext.LaborStandardProfiles
            .FirstOrDefaultAsync(p => p.Id == profile.Id, cancellationToken);

        if (existing != null)
        {
            existing.FacilityId = profile.FacilityId;
            existing.ZoneId = profile.ZoneId;
            existing.ZoneType = profile.ZoneType;
            existing.ActivityType = profile.ActivityType;
            existing.Department = profile.Department;
            existing.BaseSetupSeconds = profile.BaseSetupSeconds;
            existing.SecondsPerUnit = profile.SecondsPerUnit;
            existing.SecondsPerLine = profile.SecondsPerLine;
            existing.SecondsPerCarton = profile.SecondsPerCarton;
            existing.SecondsPerPallet = profile.SecondsPerPallet;
            existing.SecondsPerTravelMeter = profile.SecondsPerTravelMeter;
            existing.EquipmentFactor = profile.EquipmentFactor;
            existing.ComplexityMultiplier = profile.ComplexityMultiplier;
            existing.Version = profile.Version;
            existing.EffectiveFromUtc = profile.EffectiveFromUtc;
            existing.EffectiveToUtc = profile.EffectiveToUtc;
            existing.IsActive = profile.IsActive;
            existing.DefaultShiftMinutes = profile.DefaultShiftMinutes;
            existing.DefaultScheduledBreakMinutes = profile.DefaultScheduledBreakMinutes;
            existing.CurrencyCode = profile.CurrencyCode;
            existing.StandardHourlyWageRate = profile.StandardHourlyWageRate;
        }
        else
        {
            await _dbContext.LaborStandardProfiles.AddAsync(profile, cancellationToken);
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Phase 7.5.3 (P753-F02): Authorized analytical recalculation of DailyWorkerProductivitySummaries for a facility
    /// and UTC date range from persisted WorkerTaskExecutionLog and WorkerIdleIntervalRecord evidence.
    /// Default mode (allowEstimatedReevaluation = false) reconstructs strictly from persisted event-time provenance
    /// without reinterpreting history using newly edited calendars or labor standards.
    /// Overnight shifts spanning multiple UTC snapshot dates receive their shift denominator strictly once.
    /// </summary>
    public async Task<WorkforceRecalculationResultDto> RecalculateFacilityWorkforceSummariesAsync(
        Guid facilityId,
        DateTime startDateUtc,
        DateTime endDateUtc,
        CancellationToken cancellationToken = default,
        bool allowEstimatedReevaluation = false)
    {
        var startDay = DateTime.SpecifyKind(startDateUtc.Date, DateTimeKind.Utc);
        var endDay = DateTime.SpecifyKind(endDateUtc.Date, DateTimeKind.Utc);
        if (endDay < startDay)
            throw new Warehouse3PL.Domain.Exceptions.InvalidDomainStateException("EndDateUtc cannot be earlier than StartDateUtc.");
        if (endDay > DateTime.UtcNow.Date)
            throw new Warehouse3PL.Domain.Exceptions.ValidationException("EndDateUtc", "Cannot recalculate workforce summaries for future UTC dates (including tomorrow).");
        if ((endDay - startDay).TotalDays > 366)
            throw new Warehouse3PL.Domain.Exceptions.ValidationException("DateRange", "Recalculation window cannot exceed 366 days.");

        var endExclusive = endDay.AddDays(1);
        var nowUtc = DateTime.UtcNow;
        var evalMode = allowEstimatedReevaluation ? "EstimatedReevaluation" : "HistoricalReconstruction";

        async Task<WorkforceRecalculationResultDto> ExecuteCoreAsync()
        {
            var logs = await _dbContext.WorkerTaskExecutionLogs
                .AsNoTracking()
                .Where(l => l.FacilityId == facilityId && l.CompletedAtUtc >= startDay && l.CompletedAtUtc < endExclusive)
                .OrderBy(l => l.CompletedAtUtc)
                .ThenBy(l => l.Id)
                .ToListAsync(cancellationToken);

            var idles = await _dbContext.WorkerIdleIntervalRecords
                .AsNoTracking()
                .Where(i => i.FacilityId == facilityId && i.StartedAtUtc >= startDay && i.StartedAtUtc < endExclusive)
                .OrderBy(i => i.StartedAtUtc)
                .ThenBy(i => i.Id)
                .ToListAsync(cancellationToken);

            var existingSummaries = await _dbContext.DailyWorkerProductivitySummaries
                .Where(s => s.FacilityId == facilityId && s.DateUtc >= startDay && s.DateUtc <= endDay)
                .ToListAsync(cancellationToken);

            var workerDayKeys = logs.Select(l => (l.WorkerUserId, DateUtc: DateTime.SpecifyKind(l.CompletedAtUtc.Date, DateTimeKind.Utc)))
                .Concat(idles.Select(i => (i.WorkerUserId, DateUtc: DateTime.SpecifyKind(i.StartedAtUtc.Date, DateTimeKind.Utc))))
                .Distinct()
                .OrderBy(k => k.DateUtc)
                .ThenBy(k => k.WorkerUserId)
                .ToList();

            // P753-F02-R01: Date-range-independent canonical overnight shift denominator ownership.
            // Determine the earliest persisted UTC date across ALL WorkerTaskExecutionLogs for each
            // (WorkerUserId, FacilityLocalDate) so recalculating Day 1, Day 2, reverse order, or overlapping
            // ranges ALWAYS assigns the shift denominator strictly to the canonical owning UTC date.
            var workerIdsInRange = workerDayKeys.Select(k => k.WorkerUserId).Distinct().ToList();
            var candidateLocalDates = logs
                .Where(l => !string.IsNullOrWhiteSpace(l.FacilityLocalDate))
                .Select(l => l.FacilityLocalDate!)
                .Distinct()
                .ToList();

            var canonicalShiftOwnerUtcDate = new Dictionary<(Guid WorkerUserId, string LocalDate), DateTime>();
            if (workerIdsInRange.Count > 0 && candidateLocalDates.Count > 0)
            {
                var ownerCandidates = await _dbContext.WorkerTaskExecutionLogs
                    .AsNoTracking()
                    .Where(l => l.FacilityId == facilityId &&
                                workerIdsInRange.Contains(l.WorkerUserId) &&
                                l.FacilityLocalDate != null &&
                                candidateLocalDates.Contains(l.FacilityLocalDate))
                    .Select(l => new { l.WorkerUserId, LocalDate = l.FacilityLocalDate!, l.CompletedAtUtc })
                    .ToListAsync(cancellationToken);

                foreach (var grp in ownerCandidates.GroupBy(x => (x.WorkerUserId, x.LocalDate)))
                {
                    var minUtcDate = DateTime.SpecifyKind(grp.Min(x => x.CompletedAtUtc).Date, DateTimeKind.Utc);
                    canonicalShiftOwnerUtcDate[grp.Key] = minUtcDate;
                }
            }

            var recalculatedCount = 0;
            string? lastShiftSource = null;
            bool anyAuthSchedule = false;
            string? lastTimezone = null;

            foreach (var key in workerDayKeys)
            {
                var dayLogs = logs.Where(l => l.WorkerUserId == key.WorkerUserId && l.CompletedAtUtc.Date == key.DateUtc.Date).ToList();
                var dayIdles = idles.Where(i => i.WorkerUserId == key.WorkerUserId && i.StartedAtUtc.Date == key.DateUtc.Date).ToList();
                var dept = dayLogs.FirstOrDefault()?.Department ?? dayIdles.FirstOrDefault()?.Department ?? "General";
                var firstLog = dayLogs.FirstOrDefault();

                bool hasAuthSchedule;
                bool? hasAuthBreak;
                decimal shiftMins;
                decimal breakMins;
                string shiftSource;
                string scheduleBasis;
                string? localDate;
                string? tzId;
                bool? isWorkingDay;
                string? calStatus;
                bool isOvernight;

                if (!allowEstimatedReevaluation)
                {
                    // P753-F02: Strict historical reconstruction from persisted event-time log provenance
                    if (firstLog != null && firstLog.EventHasAuthoritativeSchedule.HasValue)
                    {
                        hasAuthSchedule = firstLog.EventHasAuthoritativeSchedule.Value;
                        hasAuthBreak = firstLog.EventScheduledBreakMinutes.HasValue;
                        shiftMins = hasAuthSchedule ? (firstLog.EventShiftMinutes ?? 0m) : 0m;
                        breakMins = hasAuthSchedule ? (firstLog.EventScheduledBreakMinutes ?? 0m) : 0m;
                        shiftSource = firstLog.EventShiftMinutesSource ?? (hasAuthSchedule ? "EventTimeAuthoritative" : "UnavailableSchedule");
                        scheduleBasis = shiftSource;
                        localDate = firstLog.FacilityLocalDate;
                        tzId = firstLog.EventFacilityTimezone;
                        isWorkingDay = firstLog.EventIsWorkingDay;
                        calStatus = firstLog.EventCalendarStatus;
                        isOvernight = firstLog.EventIsOvernightShift ?? false;
                    }
                    else
                    {
                        // Original event-time schedule provenance is missing -> mark unavailable, NEVER fabricate from current config
                        hasAuthSchedule = false;
                        hasAuthBreak = false;
                        shiftMins = 0m;
                        breakMins = 0m;
                        shiftSource = "UnavailableHistoricalScheduleProvenance";
                        scheduleBasis = "UnavailableHistoricalScheduleProvenance";
                        localDate = firstLog?.FacilityLocalDate;
                        tzId = firstLog?.EventFacilityTimezone;
                        isWorkingDay = firstLog?.EventIsWorkingDay;
                        calStatus = firstLog?.EventCalendarStatus ?? "HistoricalProvenanceUnavailable";
                        isOvernight = firstLog?.EventIsOvernightShift ?? false;
                    }
                }
                else
                {
                    var sampleTimestamp = firstLog?.CompletedAtUtc ?? dayIdles.FirstOrDefault()?.StartedAtUtc ?? key.DateUtc;
                    var schedule = await WorkforceScheduleContextResolver.ResolveAsync(
                        _dbContext, facilityId, sampleTimestamp, dept, firstLog?.ActivityType, firstLog?.ZoneId, cancellationToken);
                    hasAuthSchedule = schedule.HasAuthoritativeSchedule;
                    hasAuthBreak = schedule.HasAuthoritativeBreakConfig;
                    shiftMins = schedule.TotalShiftMinutes;
                    breakMins = schedule.ScheduledBreakMinutes;
                    shiftSource = schedule.ShiftMinutesSource;
                    scheduleBasis = schedule.ScheduleBasis;
                    localDate = schedule.FacilityLocalDate;
                    tzId = schedule.FacilityTimezone;
                    isWorkingDay = schedule.IsWorkingDay;
                    calStatus = schedule.CalendarStatus;
                    isOvernight = schedule.IsOvernightShift;
                }

                // P753-F02-R01: Date-range-independent canonical shift denominator ownership across UTC dates.
                // Applies to both local-overnight shifts AND non-UTC shifts crossing UTC midnight (e.g. America/New_York evening shifts).
                // - Missing shift identity (FacilityLocalDate) -> fail closed, never guess denominator.
                // - If an earlier UTC date in DB owns this (WorkerUserId, FacilityLocalDate), mark OvernightContinuationSplit.
                // - If this UTC date is the canonical owner, demote any later out-of-range summary that previously held the denominator.
                if (hasAuthSchedule)
                {
                    if (string.IsNullOrWhiteSpace(localDate))
                    {
                        if (isOvernight)
                        {
                            hasAuthSchedule = false;
                            shiftMins = 0m;
                            breakMins = 0m;
                            shiftSource = "UnavailableOvernightShiftProvenance";
                            scheduleBasis = "UnavailableOvernightShiftProvenance";
                        }
                    }
                    else
                    {
                        var shiftKey = (key.WorkerUserId, localDate);
                        DateTime ownerUtcDate;
                        if (canonicalShiftOwnerUtcDate.TryGetValue(shiftKey, out var cachedOwner))
                        {
                            ownerUtcDate = cachedOwner;
                        }
                        else
                        {
                            var earliestInDb = await _dbContext.WorkerTaskExecutionLogs
                                .AsNoTracking()
                                .Where(l => l.FacilityId == facilityId &&
                                            l.WorkerUserId == key.WorkerUserId &&
                                            l.FacilityLocalDate == localDate)
                                .OrderBy(l => l.CompletedAtUtc)
                                .Select(l => (DateTime?)l.CompletedAtUtc)
                                .FirstOrDefaultAsync(cancellationToken);
                            ownerUtcDate = earliestInDb.HasValue
                                ? DateTime.SpecifyKind(earliestInDb.Value.Date, DateTimeKind.Utc)
                                : key.DateUtc;
                            canonicalShiftOwnerUtcDate[shiftKey] = ownerUtcDate;
                        }

                        if (key.DateUtc.Date > ownerUtcDate.Date)
                        {
                            hasAuthSchedule = false;
                            shiftMins = 0m;
                            breakMins = 0m;
                            shiftSource = "OvernightContinuationSplit";
                            scheduleBasis = "OvernightContinuationSplit";
                            isOvernight = true;
                        }
                        else
                        {
                            // Demote any later out-of-range summary for this same shift that erroneously holds a denominator
                            var staleLaterSummaries = await _dbContext.DailyWorkerProductivitySummaries
                                .Where(s => s.FacilityId == facilityId &&
                                            s.WorkerUserId == key.WorkerUserId &&
                                            s.FacilityLocalDate == localDate &&
                                            s.DateUtc > key.DateUtc &&
                                            s.DateUtc > endDay &&
                                            s.HasAuthoritativeSchedule == true)
                                .ToListAsync(cancellationToken);
                            foreach (var staleLater in staleLaterSummaries)
                            {
                                staleLater.MarkAsOvernightContinuationSplit(nowUtc);
                            }
                        }
                    }
                }

                lastShiftSource = shiftSource;
                anyAuthSchedule |= hasAuthSchedule;
                lastTimezone ??= tzId;

                var existing = existingSummaries.FirstOrDefault(s => s.WorkerUserId == key.WorkerUserId && s.DateUtc.Date == key.DateUtc.Date);
                if (existing != null)
                {
                    _dbContext.DailyWorkerProductivitySummaries.Remove(existing);
                }

                var rebuilt = DailyWorkerProductivitySummary.CreateWithScheduleContext(
                    workerUserId: key.WorkerUserId,
                    facilityId: facilityId,
                    department: dept,
                    dateUtc: key.DateUtc,
                    hasAuthoritativeSchedule: hasAuthSchedule,
                    totalShiftMinutes: shiftMins,
                    scheduledBreakMinutes: breakMins,
                    shiftMinutesSource: shiftSource,
                    facilityLocalDate: localDate,
                    facilityTimezone: tzId,
                    isWorkingDay: isWorkingDay,
                    calendarStatus: calStatus,
                    hourlyWageRate: 0m,
                    currencyCode: null,
                    wageProvenanceStatus: "UnavailableMissingWage",
                    calculatedAtUtc: nowUtc,
                    evaluationMode: evalMode,
                    scheduleBasis: scheduleBasis,
                    hasAuthoritativeBreakConfig: hasAuthBreak,
                    isOvernightShift: isOvernight);

                foreach (var log in dayLogs)
                {
                    rebuilt.RecordTaskExecution(
                        log.UnitsProcessed,
                        log.LinesProcessed,
                        log.CartonsProcessed,
                        log.PalletsProcessed,
                        log.ActualDurationSeconds,
                        log.StandardDurationSeconds,
                        log.HourlyWageRate > 0m ? log.HourlyWageRate : null,
                        log.StartedAtUtc,
                        log.CompletedAtUtc,
                        log.CurrencyCode,
                        log.WageProvenanceStatus,
                        nowUtc);
                }

                foreach (var idle in dayIdles)
                {
                    rebuilt.RecordIdleInterval(idle.DurationMinutes, idle.ReasonCode);
                }

                await _dbContext.DailyWorkerProductivitySummaries.AddAsync(rebuilt, cancellationToken);
                recalculatedCount++;
            }

            await _dbContext.SaveChangesAsync(cancellationToken);

            return new WorkforceRecalculationResultDto
            {
                FacilityId = facilityId,
                StartDateUtc = startDay,
                EndDateUtc = endDay,
                SummariesRecalculated = recalculatedCount,
                TaskLogsProcessed = logs.Count,
                IdleIntervalsProcessed = idles.Count,
                CalculatedAtUtc = nowUtc,
                ShiftMinutesSource = lastShiftSource ?? "NoData",
                EvaluationMode = evalMode,
                HasAuthoritativeSchedule = anyAuthSchedule,
                FacilityTimezone = lastTimezone
            };
        }

        if (_dbContext is Microsoft.EntityFrameworkCore.DbContext efDb && efDb.Database.IsNpgsql())
        {
            var strategy = efDb.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(async () =>
            {
                await using var tx = await efDb.Database.BeginTransactionAsync(cancellationToken);
                var lockKey = $"workforce_recalc:{facilityId:N}";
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

    // Phase 6.3 Inventory Health & Space Utilization Projections
    private async Task<InventoryAgingPolicy> GetEffectiveInventoryAgingPolicyAsync(
        Guid facilityId,
        Guid clientId,
        CancellationToken cancellationToken)
    {
        var policies = await _dbContext.InventoryAgingPolicies
            .AsNoTracking()
            .Where(p => p.IsActive &&
                ((p.FacilityId == facilityId && p.ClientId == clientId) ||
                 (p.FacilityId == null && p.ClientId == clientId) ||
                 (p.FacilityId == facilityId && p.ClientId == null) ||
                 (p.FacilityId == null && p.ClientId == null)))
            .ToListAsync(cancellationToken);

        var matched = policies
            .OrderBy(p => p.FacilityId.HasValue && p.ClientId.HasValue ? 0 :
                          p.ClientId.HasValue ? 1 :
                          p.FacilityId.HasValue ? 2 : 3)
            .ThenByDescending(p => p.Version)
            .FirstOrDefault();

        return matched ?? InventoryAgingPolicy.Create("Platform Default Aging Policy");
    }

    public async Task UpsertInventoryAgingPolicyAsync(InventoryAgingPolicy policy, CancellationToken cancellationToken = default)
    {
        var existing = await _dbContext.InventoryAgingPolicies
            .FirstOrDefaultAsync(p => p.Id == policy.Id, cancellationToken);

        if (existing != null)
        {
            existing.FacilityId = policy.FacilityId;
            existing.ClientId = policy.ClientId;
            existing.Name = policy.Name;
            existing.SlowMovingThresholdDays = policy.SlowMovingThresholdDays;
            existing.DormantThresholdDays = policy.DormantThresholdDays;
            existing.DeadStockThresholdDays = policy.DeadStockThresholdDays;
            existing.NearExpiryThresholdDays = policy.NearExpiryThresholdDays;
            existing.CriticalExpiryThresholdDays = policy.CriticalExpiryThresholdDays;
            existing.DefaultBasis = policy.DefaultBasis;
            existing.Currency = policy.Currency;
            existing.DailyHoldingCostPerCbm = policy.DailyHoldingCostPerCbm;
            existing.DailyHoldingCostPerPallet = policy.DailyHoldingCostPerPallet;
            existing.Version = policy.Version;
            existing.EffectiveFromUtc = policy.EffectiveFromUtc;
            existing.EffectiveToUtc = policy.EffectiveToUtc;
            existing.IsActive = policy.IsActive;
        }
        else
        {
            await _dbContext.InventoryAgingPolicies.AddAsync(policy, cancellationToken);
        }

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task ProcessDailyInventoryAgingSnapshotAsyncCore(
        Guid eventId,
        long sequenceNumber,
        Guid clientId,
        Guid facilityId,
        Guid locationId,
        string locationCode,
        Guid itemId,
        string sku,
        DateTime snapshotDateUtc,
        decimal quantityOnHand,
        DateTime? receivedAtUtc,
        DateTime? lastMovedAtUtc,
        DateTime? lastDemandedAtUtc,
        DateTime? expirationDateUtc,
        decimal unitCost = 0m,
        decimal occupiedCbm = 0m,
        decimal palletFootprint = 0m,
        bool hasMissingDimensions = false,
        Guid? lotId = null,
        string? lotNumber = null,
        string? lpnCode = null,
        string sourceInventoryReference = "",
        InventoryHoldingStatus holdingStatus = InventoryHoldingStatus.Available,
        decimal qtyAvailable = 0m,
        decimal qtyAllocated = 0m,
        decimal qtyReserved = 0m,
        decimal qtyQuarantined = 0m,
        decimal qtyDamaged = 0m,
        decimal qtyOnHold = 0m,
        string currency = "USD",
        CancellationToken cancellationToken = default)
    {
        if (await HasEventBeenProcessedAsync(InventoryAgingProjection, eventId, cancellationToken))
        {
            _logger.LogInformation("Inventory aging event {EventId} has already been processed. Skipping.", eventId);
            return;
        }

        var policy = await GetEffectiveInventoryAgingPolicyAsync(facilityId, clientId, cancellationToken);

        var snapshot = DailyInventoryAgingSnapshot.Create(
            clientId,
            facilityId,
            locationId,
            locationCode,
            itemId,
            sku,
            snapshotDateUtc,
            quantityOnHand,
            receivedAtUtc,
            lastMovedAtUtc,
            lastDemandedAtUtc,
            expirationDateUtc,
            policy,
            unitCost,
            occupiedCbm,
            palletFootprint,
            hasMissingDimensions,
            lotId,
            lotNumber,
            lpnCode,
            sourceInventoryReference,
            holdingStatus,
            qtyAvailable,
            qtyAllocated,
            qtyReserved,
            qtyQuarantined,
            qtyDamaged,
            qtyOnHold,
            currency);

        await _dbContext.DailyInventoryAgingSnapshots.AddAsync(snapshot, cancellationToken);

        await RecordEventDeduplicationAsync(InventoryAgingProjection, eventId, nameof(ProcessDailyInventoryAgingSnapshotAsync), cancellationToken);
        await UpdateCheckpointWatermarkAsync(InventoryAgingProjection, eventId, sequenceNumber, snapshotDateUtc, cancellationToken);

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task ProcessLocationSpaceUtilizationAsyncCore(
        Guid eventId,
        long sequenceNumber,
        Guid facilityId,
        Guid locationId,
        string locationCode,
        DateTime snapshotDateUtc,
        decimal usableCbm,
        decimal occupiedCbm,
        int usablePalletPositions,
        int occupiedPalletPositions,
        Guid? zoneId = null,
        LocationType locationType = LocationType.Bin,
        string? aisleCode = null,
        string? rackCode = null,
        int? shelfLevel = null,
        int? binNumber = null,
        decimal? x = null,
        decimal? y = null,
        decimal? z = null,
        decimal maxWeightKg = 0m,
        decimal occupiedWeightKg = 0m,
        int distinctSkuCount = 0,
        decimal totalUnitsStored = 0m,
        bool hasMissingDimensions = false,
        decimal? physicalCbm = null,
        decimal usableCapacityFactor = 0.85m,
        int? physicalPalletPositions = null,
        bool isBlocked = false,
        string? blockReason = null,
        decimal unitsAvailable = 0m,
        decimal unitsAllocated = 0m,
        decimal unitsReserved = 0m,
        decimal unitsQuarantined = 0m,
        decimal unitsDamaged = 0m,
        decimal unitsOnHold = 0m,
        decimal occupiedCbmAvailable = 0m,
        decimal occupiedCbmAllocated = 0m,
        decimal occupiedCbmReserved = 0m,
        decimal occupiedCbmQuarantined = 0m,
        decimal occupiedCbmDamaged = 0m,
        decimal occupiedCbmOnHold = 0m,
        CancellationToken cancellationToken = default)
    {
        if (await HasEventBeenProcessedAsync(LocationSpaceUtilizationProjection, eventId, cancellationToken))
        {
            _logger.LogInformation("Location space utilization event {EventId} has already been processed. Skipping.", eventId);
            return;
        }

        var record = DailyLocationSpaceUtilizationRecord.Create(
            facilityId,
            locationId,
            locationCode,
            snapshotDateUtc,
            usableCbm,
            occupiedCbm,
            usablePalletPositions,
            occupiedPalletPositions,
            zoneId,
            locationType,
            aisleCode,
            rackCode,
            shelfLevel,
            binNumber,
            x, y, z,
            maxWeightKg,
            occupiedWeightKg,
            distinctSkuCount,
            totalUnitsStored,
            hasMissingDimensions,
            physicalCbm,
            usableCapacityFactor,
            physicalPalletPositions,
            isBlocked,
            blockReason,
            unitsAvailable,
            unitsAllocated,
            unitsReserved,
            unitsQuarantined,
            unitsDamaged,
            unitsOnHold,
            occupiedCbmAvailable,
            occupiedCbmAllocated,
            occupiedCbmReserved,
            occupiedCbmQuarantined,
            occupiedCbmDamaged,
            occupiedCbmOnHold);

        await _dbContext.DailyLocationSpaceUtilizationRecords.AddAsync(record, cancellationToken);

        await RecordEventDeduplicationAsync(LocationSpaceUtilizationProjection, eventId, nameof(ProcessLocationSpaceUtilizationAsync), cancellationToken);
        await UpdateCheckpointWatermarkAsync(LocationSpaceUtilizationProjection, eventId, sequenceNumber, snapshotDateUtc, cancellationToken);

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task ProcessInventoryMovementEventAsyncCore(
        Guid eventId,
        long sequenceNumber,
        Guid facilityId,
        Guid clientId,
        Guid itemId,
        string sku,
        InventoryMovementEventType eventType,
        decimal quantity,
        DateTime timestampUtc,
        Guid? sourceLocationId = null,
        Guid? destinationLocationId = null,
        Guid? zoneId = null,
        decimal unitCost = 0m,
        string referenceNumber = "",
        bool? isCanonicalDemand = null,
        CancellationToken cancellationToken = default,
        string? unitCostCurrencyCode = null)
    {
        if (await HasEventBeenProcessedAsync(SkuVelocityProjection, eventId, cancellationToken))
        {
            _logger.LogInformation("Inventory movement event {EventId} has already been processed. Skipping.", eventId);
            return;
        }

        bool canonical;
        if (isCanonicalDemand.HasValue)
        {
            canonical = isCanonicalDemand.Value;
        }
        else if (eventType == InventoryMovementEventType.OutboundPick)
        {
            canonical = true;
        }
        else if (eventType == InventoryMovementEventType.ShipmentDispatch)
        {
            // Lifecycle demand deduplication:
            // If an OutboundPick for the same reference number already exists in this facility/item,
            // the shipment dispatch represents the subsequent transport milestone and must NOT double-count demand.
            if (!string.IsNullOrWhiteSpace(referenceNumber))
            {
                var normalizedRef = referenceNumber.Trim();
                bool priorDemandExists = await _dbContext.InventoryMovementEventLogs
                    .AnyAsync(l => l.FacilityId == facilityId &&
                                   l.ItemId == itemId &&
                                   l.ReferenceNumber == normalizedRef &&
                                   l.IsCanonicalDemand,
                                   cancellationToken);
                canonical = !priorDemandExists;
            }
            else
            {
                canonical = false;
            }
        }
        else
        {
            canonical = false;
        }

        // P751B-F01-R01-T01: Preserve ONLY explicitly supplied event-time currency provenance.
        // Never derive missing movement currency from current mutable Item/Client/Facility configuration
        // during projection processing or replay; preserve null when provenance is absent.
        string? effectiveCostCurrency = string.IsNullOrWhiteSpace(unitCostCurrencyCode)
            ? null
            : unitCostCurrencyCode.Trim().ToUpperInvariant();

        var log = InventoryMovementEventLog.Create(
            eventId,
            facilityId,
            clientId,
            itemId,
            sku,
            eventType,
            quantity,
            timestampUtc,
            sourceLocationId,
            destinationLocationId,
            zoneId,
            unitCost,
            referenceNumber,
            canonical,
            sequenceNumber,
            effectiveCostCurrency);

        await _dbContext.InventoryMovementEventLogs.AddAsync(log, cancellationToken);

        await RecordEventDeduplicationAsync(SkuVelocityProjection, eventId, nameof(ProcessInventoryMovementEventAsync), cancellationToken);
        await UpdateCheckpointWatermarkAsync(SkuVelocityProjection, eventId, sequenceNumber, timestampUtc, cancellationToken);

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task ProcessSkuVelocityClassificationAsyncCore(
        Guid eventId,
        long sequenceNumber,
        Guid clientId,
        Guid facilityId,
        Guid itemId,
        string sku,
        AbcClassificationCategory abcClass,
        AbcClassificationCriteria criteriaUsed,
        InventoryMovementVelocityCategory velocityCategory,
        DateTime periodStartUtc,
        DateTime periodEndUtc,
        int pickTasksCount,
        decimal unitsDemanded,
        decimal demandValue,
        int orderLinesCount,
        decimal cumulativePercentage,
        int version = 1,
        VelocityObservationWindow observationWindow = VelocityObservationWindow.Days90,
        int demandEventsCount = 0,
        int movementEventsCount = 0,
        decimal unitsMoved = 0m,
        int replenishmentCount = 0,
        int relocationCount = 0,
        decimal cogsConsumed = 0m,
        decimal avgInventoryValue = 0m,
        decimal turnoverRatio = 0m,
        decimal daysOfSupply = 0m,
        Guid? locationId = null,
        Guid? zoneId = null,
        string? aisle = null,
        decimal daysOfSupplyFinancial = 0m,
        decimal daysOfSupplyOperational = 0m,
        decimal currentOnHandUnits = 0m,
        bool isDemandSpike = false,
        bool isSeasonalPattern = false,
        CancellationToken cancellationToken = default)
    {
        if (await HasEventBeenProcessedAsync(SkuVelocityProjection, eventId, cancellationToken))
        {
            _logger.LogInformation("SKU velocity classification event {EventId} has already been processed. Skipping.", eventId);
            return;
        }

        var record = SkuVelocityClassificationRecord.Create(
            clientId,
            facilityId,
            itemId,
            sku,
            abcClass,
            criteriaUsed,
            velocityCategory,
            periodStartUtc,
            periodEndUtc,
            pickTasksCount,
            unitsDemanded,
            demandValue,
            orderLinesCount,
            cumulativePercentage,
            version,
            observationWindow,
            demandEventsCount,
            movementEventsCount,
            unitsMoved,
            replenishmentCount,
            relocationCount,
            cogsConsumed,
            avgInventoryValue,
            turnoverRatio,
            daysOfSupply,
            locationId,
            zoneId,
            aisle,
            daysOfSupplyFinancial,
            daysOfSupplyOperational,
            currentOnHandUnits,
            isDemandSpike,
            isSeasonalPattern);

        await _dbContext.SkuVelocityClassificationRecords.AddAsync(record, cancellationToken);

        await RecordEventDeduplicationAsync(SkuVelocityProjection, eventId, nameof(ProcessSkuVelocityClassificationAsync), cancellationToken);
        await UpdateCheckpointWatermarkAsync(SkuVelocityProjection, eventId, sequenceNumber, periodEndUtc, cancellationToken);

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task<SkuVelocityClassificationRecord> CalculateSkuVelocityAsyncCore(
        Guid facilityId,
        Guid clientId,
        Guid itemId,
        string sku,
        VelocityObservationWindow window = VelocityObservationWindow.Days90,
        AbcClassificationCriteria criteria = AbcClassificationCriteria.PickFrequency,
        DateTime? asOfUtc = null,
        int version = 1,
        CancellationToken cancellationToken = default)
    {
        var endUtc = asOfUtc ?? DateTime.UtcNow;
        var startUtc = endUtc.AddDays(-(int)window);

        var logs = await _dbContext.InventoryMovementEventLogs
            .AsNoTracking()
            .Where(l => l.FacilityId == facilityId && l.ClientId == clientId && l.ItemId == itemId &&
                        l.TimestampUtc >= startUtc && l.TimestampUtc <= endUtc)
            .ToListAsync(cancellationToken);

        int pickTasksCount = logs.Count(l => l.EventType == InventoryMovementEventType.OutboundPick);
        // Canonical demand deduplication: only count canonical demand to avoid double-counting pick + dispatch
        decimal unitsDemanded = logs.Where(l => l.IsCanonicalDemand).Sum(l => l.Quantity);
        decimal demandValue = logs.Where(l => l.IsCanonicalDemand).Sum(l => l.TotalCostValue);
        int demandEventsCount = logs.Count(l => l.IsCanonicalDemand);
        int orderLinesCount = pickTasksCount > 0 ? pickTasksCount : demandEventsCount;

        int movementEventsCount = logs.Count(l => l.IsPhysicalMovement);
        decimal unitsMoved = logs.Where(l => l.IsPhysicalMovement).Sum(l => l.Quantity);
        int replenishmentCount = logs.Count(l => l.EventType == InventoryMovementEventType.Replenishment);
        int relocationCount = logs.Count(l => l.EventType == InventoryMovementEventType.InternalRelocation);

        // Daily demand velocity
        int durationDays = (int)window;
        decimal dailyDemand = durationDays > 0 ? unitsDemanded / durationDays : 0m;

        // Velocity Classification
        InventoryMovementVelocityCategory velocityCat;
        if (dailyDemand >= 10m || pickTasksCount >= 50)
        {
            velocityCat = InventoryMovementVelocityCategory.FastMoving;
        }
        else if (dailyDemand >= 2m || pickTasksCount >= 10)
        {
            velocityCat = InventoryMovementVelocityCategory.MediumMoving;
        }
        else if (dailyDemand > 0m || pickTasksCount > 0)
        {
            velocityCat = InventoryMovementVelocityCategory.SlowMoving;
        }
        else if (movementEventsCount > 0)
        {
            velocityCat = InventoryMovementVelocityCategory.NonMoving;
        }
        else
        {
            velocityCat = window == VelocityObservationWindow.Days365 ? InventoryMovementVelocityCategory.DeadStock : InventoryMovementVelocityCategory.NonMoving;
        }

        // ABC classification heuristic (will be calibrated across portfolio in batch, default here)
        AbcClassificationCategory abcClass = velocityCat switch
        {
            InventoryMovementVelocityCategory.FastMoving => AbcClassificationCategory.ClassA,
            InventoryMovementVelocityCategory.MediumMoving => AbcClassificationCategory.ClassB,
            _ => AbcClassificationCategory.ClassC
        };

        // Determine stock on hand from recent aging snapshot or StockOnHand table
        var recentSnapshot = await _dbContext.DailyInventoryAgingSnapshots
            .AsNoTracking()
            .Where(s => s.FacilityId == facilityId && s.ClientId == clientId && s.ItemId == itemId)
            .OrderByDescending(s => s.SnapshotDateUtc)
            .FirstOrDefaultAsync(cancellationToken);

        var currentStock = await _dbContext.StockOnHand
            .AsNoTracking()
            .Where(s => s.FacilityId == facilityId && s.ClientId == clientId && s.ItemId == itemId)
            .SumAsync(s => s.QtyAvailable + s.QtyAllocated + s.QtyReserved, cancellationToken);

        decimal currentOnHand = currentStock > 0m ? currentStock : (recentSnapshot?.QuantityOnHand ?? 0m);
        var itemCatalogPrice = await _dbContext.Items
            .AsNoTracking()
            .Where(i => i.Id == itemId)
            .Select(i => i.UnitPrice)
            .FirstOrDefaultAsync(cancellationToken);
        decimal? authoritativeUnitCost = logs.FirstOrDefault(l => l.UnitCost > 0m)?.UnitCost
            ?? (itemCatalogPrice > 0m ? itemCatalogPrice : (decimal?)null);
        // Phase 7.5.1B: Never fabricate a 10m unit-cost fallback when authoritative valuation inputs are unavailable.
        decimal avgInventoryValue = recentSnapshot != null
            ? recentSnapshot.TotalInventoryValue
            : (authoritativeUnitCost.HasValue ? Math.Round(currentOnHand * authoritativeUnitCost.Value, 4) : 0m);
        decimal cogsConsumed = demandValue;

        // Deterministic multi-window spike & seasonal heuristic (rule-based, not ML)
        bool isDemandSpike = false;
        bool isSeasonal = false;
        if (window == VelocityObservationWindow.Days30)
        {
            var annualStart = endUtc.AddDays(-365);
            var annualLogs = await _dbContext.InventoryMovementEventLogs
                .AsNoTracking()
                .Where(l => l.FacilityId == facilityId && l.ClientId == clientId && l.ItemId == itemId &&
                            l.TimestampUtc >= annualStart && l.TimestampUtc <= endUtc && l.IsCanonicalDemand)
                .ToListAsync(cancellationToken);

            decimal annualUnits = annualLogs.Sum(l => l.Quantity);
            decimal annualDaily = annualUnits / 365m;

            if (dailyDemand >= annualDaily * 2.0m && dailyDemand >= 5.0m)
            {
                isDemandSpike = true;
            }

            // Deterministic 30d/90d/180d seasonal heuristic aligned with GetSkuVelocityMultiWindowComparisonAsync:
            // requires at least 180 days of historical observation evidence before classifying as seasonal.
            var earliestLogUtc = annualLogs.Count > 0 ? annualLogs.Min(l => l.TimestampUtc) : (DateTime?)null;
            bool has180DayEvidence = earliestLogUtc.HasValue && (endUtc - earliestLogUtc.Value).TotalDays >= 150.0;
            if (has180DayEvidence)
            {
                var start90 = endUtc.AddDays(-90);
                var start180 = endUtc.AddDays(-180);
                decimal vel90 = Math.Round(annualLogs.Where(l => l.TimestampUtc >= start90).Sum(l => l.Quantity) / 90m, 4);
                decimal vel180 = Math.Round(annualLogs.Where(l => l.TimestampUtc >= start180).Sum(l => l.Quantity) / 180m, 4);
                isSeasonal = dailyDemand >= 5.0m && vel180 >= 5.0m && vel90 < 3.0m;
            }
        }

        var record = SkuVelocityClassificationRecord.Create(
            clientId,
            facilityId,
            itemId,
            sku,
            abcClass,
            criteria,
            velocityCat,
            startUtc,
            endUtc,
            pickTasksCount,
            unitsDemanded,
            demandValue,
            orderLinesCount,
            cumulativePercentage: 100m,
            version: version,
            observationWindow: window,
            demandEventsCount: demandEventsCount,
            movementEventsCount: movementEventsCount,
            unitsMoved: unitsMoved,
            replenishmentCount: replenishmentCount,
            relocationCount: relocationCount,
            cogsConsumed: cogsConsumed,
            avgInventoryValue: avgInventoryValue,
            currentOnHandUnits: currentOnHand,
            isDemandSpike: isDemandSpike,
            isSeasonalPattern: isSeasonal,
            recordType: SkuClassificationRecordType.VelocityOperational);

        await _dbContext.SkuVelocityClassificationRecords.AddAsync(record, cancellationToken);
        await _dbContext.SaveChangesAsync(cancellationToken);

        return record;
    }

    // Phase 6.3.5 ABC Inventory Classification Engine
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> _classificationLocks = new();

    private async Task<int> AllocateScopeVersionWithRetryAsync(
        Guid facilityId,
        Guid? clientId,
        Guid? policyId,
        AbcClassificationCriteria criteria,
        VelocityObservationWindow window,
        Guid runId,
        CancellationToken cancellationToken)
    {
        const int maxRetries = 5;
        for (int attempt = 0; attempt < maxRetries; attempt++)
        {
            try
            {
                _dbContext.ClearChangeTracker();
                var scopeRecord = await _dbContext.AbcClassificationScopeVersions
                    .FirstOrDefaultAsync(v => v.FacilityId == facilityId &&
                                              v.ClientId == clientId &&
                                              v.Criteria == criteria &&
                                              v.ObservationWindow == window,
                                         cancellationToken);

                if (scopeRecord == null)
                {
                    var existingQuery = _dbContext.SkuVelocityClassificationRecords
                        .Where(r => r.FacilityId == facilityId &&
                                    r.RecordType == SkuClassificationRecordType.AbcParetoStratification &&
                                    r.CriteriaUsed == criteria &&
                                    r.ObservationWindow == window);
                    if (clientId.HasValue)
                    {
                        existingQuery = existingQuery.Where(r => r.ClientId == clientId.Value);
                    }
                    int existingMax = await existingQuery.MaxAsync(r => (int?)r.Version, cancellationToken) ?? 0;

                    int nextVer = existingMax + 1;
                    var newScope = AbcClassificationScopeVersion.Create(
                        facilityId, clientId, criteria, window, nextVer, runId, policyId);
                    await _dbContext.AbcClassificationScopeVersions.AddAsync(newScope, cancellationToken);
                    await _dbContext.SaveChangesAsync(cancellationToken);
                    return nextVer;
                }
                else
                {
                    scopeRecord.IncrementVersion(runId, policyId);
                    await _dbContext.SaveChangesAsync(cancellationToken);
                    return scopeRecord.LatestVersion;
                }
            }
            catch (Exception ex) when (attempt < maxRetries - 1 &&
                (ex is DbUpdateConcurrencyException ||
                 ex is DbUpdateException ||
                 ex is InvalidOperationException ||
                 ex is ArgumentException ||
                 ex.InnerException is ArgumentException))
            {
                _dbContext.ClearChangeTracker();
                await Task.Delay(Random.Shared.Next(25, 75), cancellationToken);
            }
        }

        throw new ConcurrencyException("Failed to allocate sequential portfolio version due to persistent concurrent conflicts across application instances.");
    }

    public async Task<AbcClassificationPolicyDto> UpsertAbcClassificationPolicyAsync(
        UpsertAbcClassificationPolicyRequest request,
        CancellationToken cancellationToken = default)
    {
        AbcClassificationPolicy? entity = null;
        if (request.Id.HasValue && request.Id.Value != Guid.Empty)
        {
            entity = await _dbContext.AbcClassificationPolicies.FirstOrDefaultAsync(p => p.Id == request.Id.Value, cancellationToken);
        }
        else
        {
            entity = await _dbContext.AbcClassificationPolicies
                .FirstOrDefaultAsync(p => p.FacilityId == request.FacilityId && p.ClientId == request.ClientId && p.IsActive, cancellationToken);
        }

        if (entity != null)
        {
            entity.Name = request.Name.Trim();
            entity.Description = request.Description?.Trim();
            entity.Criteria = request.Criteria;
            entity.ClassACumulativeThresholdPercent = request.ClassACumulativeThresholdPercent;
            entity.ClassBCumulativeThresholdPercent = request.ClassBCumulativeThresholdPercent;
            entity.ObservationWindowDays = request.ObservationWindowDays;
            entity.ObservationWindow = request.ObservationWindow;
            entity.CostValuationBasis = request.CostValuationBasis;
            entity.WeightAcv = request.WeightAcv;
            entity.WeightPickFrequency = request.WeightPickFrequency;
            entity.WeightUnitVelocity = request.WeightUnitVelocity;
            entity.WeightOrderLines = request.WeightOrderLines;
            entity.IsActive = request.IsActive;
            entity.Version += 1;
            entity.EffectiveFromUtc = request.EffectiveFromUtc ?? entity.EffectiveFromUtc;
            entity.EffectiveToUtc = request.EffectiveToUtc;
            entity.UpdatedAt = DateTime.UtcNow;
        }
        else
        {
            entity = AbcClassificationPolicy.Create(
                request.Name,
                request.FacilityId,
                request.ClientId,
                request.Criteria,
                request.ClassACumulativeThresholdPercent,
                request.ClassBCumulativeThresholdPercent,
                request.ObservationWindowDays,
                request.ObservationWindow,
                request.CostValuationBasis,
                request.WeightAcv,
                request.WeightPickFrequency,
                request.WeightUnitVelocity,
                request.WeightOrderLines,
                request.Version,
                request.EffectiveFromUtc,
                request.Description);

            await _dbContext.AbcClassificationPolicies.AddAsync(entity, cancellationToken);
        }

        await _dbContext.SaveChangesAsync(cancellationToken);

        return new AbcClassificationPolicyDto
        {
            Id = entity.Id,
            FacilityId = entity.FacilityId,
            ClientId = entity.ClientId,
            Name = entity.Name,
            Description = entity.Description,
            Criteria = entity.Criteria,
            ClassACumulativeThresholdPercent = entity.ClassACumulativeThresholdPercent,
            ClassBCumulativeThresholdPercent = entity.ClassBCumulativeThresholdPercent,
            ObservationWindowDays = entity.ObservationWindowDays,
            ObservationWindow = entity.ObservationWindow,
            CostValuationBasis = entity.CostValuationBasis,
            WeightAcv = entity.WeightAcv,
            WeightPickFrequency = entity.WeightPickFrequency,
            WeightUnitVelocity = entity.WeightUnitVelocity,
            WeightOrderLines = entity.WeightOrderLines,
            Version = entity.Version,
            EffectiveFromUtc = entity.EffectiveFromUtc,
            EffectiveToUtc = entity.EffectiveToUtc,
            IsActive = entity.IsActive
        };
    }

    private async Task<AbcClassificationBatchResultDto> CalculateAbcClassificationBatchAsyncCore(
        Guid facilityId,
        Guid? clientId = null,
        Guid? policyId = null,
        AbcClassificationCriteria? criteriaOverride = null,
        VelocityObservationWindow? windowOverride = null,
        DateTime? asOfUtc = null,
        CancellationToken cancellationToken = default)
    {
        var policy = await GetEffectiveAbcClassificationPolicyAsync(facilityId, clientId, policyId, cancellationToken);
        var criteria = criteriaOverride ?? policy.Criteria;
        var window = windowOverride ?? policy.ObservationWindow;
        int durationDays = (int)window;
        var endUtc = asOfUtc ?? DateTime.UtcNow;
        var startUtc = endUtc.AddDays(-durationDays);

        var lockKey = $"{facilityId}_{clientId?.ToString() ?? "ALL"}_{criteria}_{window}";
        var semaphore = _classificationLocks.GetOrAdd(lockKey, _ => new SemaphoreSlim(1, 1));
        await semaphore.WaitAsync(cancellationToken);

        try
        {
            var classificationRunId = Guid.NewGuid();

            // Fetch candidate active items
            var itemsQuery = _dbContext.Items
                .AsNoTracking()
                .Where(i => !i.IsDeleted && i.Status == ItemStatus.Active);

            if (clientId.HasValue && clientId.Value != Guid.Empty)
            {
                itemsQuery = itemsQuery.Where(i => i.ClientId == clientId.Value);
            }
            else
            {
                var activeClientIds = await _dbContext.ClientFacilityAccesses
                    .AsNoTracking()
                    .Where(a => a.FacilityId == facilityId && a.Status == FacilityAccessStatus.Active && !a.RevokedAtUtc.HasValue)
                    .Select(a => a.ClientId)
                    .Distinct()
                    .ToListAsync(cancellationToken);

                if (activeClientIds.Count > 0)
                {
                    itemsQuery = itemsQuery.Where(i => activeClientIds.Contains(i.ClientId));
                }
            }

            var candidateItems = await itemsQuery.ToListAsync(cancellationToken);
            if (candidateItems.Count == 0)
            {
                return new AbcClassificationBatchResultDto
                {
                    Summary = new AbcClassificationSummaryDto
                    {
                        FacilityId = facilityId,
                        ClientId = clientId,
                        PolicyUsedId = policy.Id,
                        PolicyName = policy.Name,
                        CriteriaUsed = criteria,
                        CostValuationBasis = policy.CostValuationBasis,
                        ClassAThresholdPercent = policy.ClassACumulativeThresholdPercent,
                        ClassBThresholdPercent = policy.ClassBCumulativeThresholdPercent,
                        ObservationWindowDays = durationDays,
                        TotalSkus = 0,
                        CalculatedAtUtc = DateTime.UtcNow,
                        Version = 1,
                        ClassificationRunId = classificationRunId,
                        HasPositiveConsumptionValue = false,
                        PortfolioConsumptionStatus = "NoPositiveConsumptionValue",
                        PeriodPortfolioValue = 0m,
                        AnnualizedPortfolioValue = 0m,
                        TotalPortfolioValue = 0m
                    },
                    RankedSkus = []
                };
            }

            var itemIds = candidateItems.Select(i => i.Id).ToList();

            // Movement event logs for demand calculations
            var movementLogsQuery = _dbContext.InventoryMovementEventLogs
                .AsNoTracking()
                .Where(l => l.FacilityId == facilityId &&
                            itemIds.Contains(l.ItemId) &&
                            l.TimestampUtc >= startUtc &&
                            l.TimestampUtc <= endUtc);

            if (clientId.HasValue && clientId.Value != Guid.Empty)
            {
                movementLogsQuery = movementLogsQuery.Where(l => l.ClientId == clientId.Value);
            }

            var movementLogs = await movementLogsQuery.ToListAsync(cancellationToken);

            var logsByItem = movementLogs.GroupBy(l => l.ItemId).ToDictionary(g => g.Key, g => g.ToList());

            // Stock on hand
            var stockRecordsQuery = _dbContext.StockOnHand
                .AsNoTracking()
                .Where(s => s.FacilityId == facilityId && itemIds.Contains(s.ItemId));

            if (clientId.HasValue && clientId.Value != Guid.Empty)
            {
                stockRecordsQuery = stockRecordsQuery.Where(s => s.ClientId == clientId.Value);
            }

            var stockRecords = await stockRecordsQuery.ToListAsync(cancellationToken);

            var stockByItem = stockRecords
                .GroupBy(s => s.ItemId)
                .ToDictionary(g => g.Key, g => g.Sum(s => s.QtyAvailable + s.QtyAllocated + s.QtyReserved));

            // Recent aging snapshots
            var recentSnapshotsQuery = _dbContext.DailyInventoryAgingSnapshots
                .AsNoTracking()
                .Where(s => s.FacilityId == facilityId && itemIds.Contains(s.ItemId));

            if (clientId.HasValue && clientId.Value != Guid.Empty)
            {
                recentSnapshotsQuery = recentSnapshotsQuery.Where(s => s.ClientId == clientId.Value);
            }

            var recentSnapshots = await recentSnapshotsQuery
                .OrderByDescending(s => s.SnapshotDateUtc)
                .ToListAsync(cancellationToken);

            var snapshotByItem = recentSnapshots
                .GroupBy(s => s.ItemId)
                .ToDictionary(g => g.Key, g => g.First());

            var facilityInfo = await _dbContext.Facilities
                .AsNoTracking()
                .Where(f => f.Id == facilityId)
                .Select(f => new { f.Timezone, f.DefaultCurrencyCode })
                .FirstOrDefaultAsync(cancellationToken);
            var facilityTimezone = string.IsNullOrWhiteSpace(facilityInfo?.Timezone) ? "UTC" : facilityInfo!.Timezone.Trim();
            var facilityLocalDate = ConvertUtcToFacilityLocalDate(endUtc, facilityTimezone);

            var clientIdsForItems = candidateItems.Select(i => i.ClientId).Distinct().ToList();
            var clientCurrencies = await _dbContext.Clients
                .AsNoTracking()
                .Where(c => clientIdsForItems.Contains(c.Id))
                .ToDictionaryAsync(c => c.Id, c => c.Currency, cancellationToken);

            // Step 1: Pre-compute raw metrics per SKU (both PeriodDemandValue and AnnualizedAcv)
            var precalculatedList = new List<(
                Item Item,
                int PickTasksCount,
                decimal UnitsDemanded,
                decimal PeriodDemandValue,
                decimal AnnualizedAcv,
                int OrderLinesCount,
                int DemandEventsCount,
                int MovementEventsCount,
                decimal UnitsMoved,
                int ReplenishmentCount,
                int RelocationCount,
                decimal CurrentOnHand,
                decimal AvgInventoryValue,
                decimal UnitCost,
                decimal? AuthoritativeUnitCost,
                bool IsCostUnavailable,
                string Currency,
                string ValuationStatus
            )>();

            foreach (var item in candidateItems)
            {
                var logs = logsByItem.TryGetValue(item.Id, out var itemLogs) ? itemLogs : [];
                var canonicalDemandLogs = logs.Where(l => l.IsCanonicalDemand).ToList();
                int pickTasks = logs.Count(l => l.EventType == InventoryMovementEventType.OutboundPick);
                decimal unitsDemanded = canonicalDemandLogs.Sum(l => l.Quantity);

                string catalogCurrency = !string.IsNullOrWhiteSpace(item.UnitPriceCurrencyCode)
                    ? item.UnitPriceCurrencyCode.Trim().ToUpperInvariant()
                    : (clientCurrencies.TryGetValue(item.ClientId, out var cCur) && !string.IsNullOrWhiteSpace(cCur)
                        ? cCur.Trim().ToUpperInvariant()
                        : (!string.IsNullOrWhiteSpace(facilityInfo?.DefaultCurrencyCode)
                            ? facilityInfo!.DefaultCurrencyCode!.Trim().ToUpperInvariant()
                            : "UNSPECIFIED"));

                // P751B-F01-R01: Strict valuation input provenance separation.
                // 1) CatalogUnitPrice uses authoritative catalog prices strictly (never prefers historical movement TotalCostValue).
                // 2) Movement-cost bases require authoritative movement-level UnitCostCurrencyCode; never relabel historical
                //    movement costs using current item/client/facility currency configuration.
                decimal? authoritativeUnitCost;
                decimal unitCost;
                decimal periodDemandValue;
                bool isCostUnavailable;
                string resolvedCurrency;
                string itemValuationStatus;

                if (policy.CostValuationBasis == InventoryValuationBasis.CatalogUnitPrice)
                {
                    if (item.UnitPrice > 0m && catalogCurrency != "UNSPECIFIED")
                    {
                        authoritativeUnitCost = item.UnitPrice;
                        unitCost = item.UnitPrice;
                        resolvedCurrency = catalogCurrency;
                        periodDemandValue = Math.Round(unitsDemanded * item.UnitPrice, 4);
                        isCostUnavailable = false;
                        itemValuationStatus = "Complete";
                    }
                    else if (item.UnitPrice > 0m)
                    {
                        authoritativeUnitCost = null;
                        unitCost = 0m;
                        resolvedCurrency = "UNSPECIFIED";
                        periodDemandValue = 0m;
                        isCostUnavailable = true;
                        itemValuationStatus = "CurrencyUnspecified";
                    }
                    else
                    {
                        authoritativeUnitCost = null;
                        unitCost = 0m;
                        resolvedCurrency = catalogCurrency;
                        periodDemandValue = 0m;
                        isCostUnavailable = true;
                        itemValuationStatus = "CostUnavailable";
                    }
                }
                else
                {
                    var pricedDemandLogs = canonicalDemandLogs
                        .Where(l => l.UnitCost > 0m || l.TotalCostValue > 0m)
                        .ToList();

                    if (pricedDemandLogs.Count > 0)
                    {
                        bool anyMissingCurrency = pricedDemandLogs.Any(l => string.IsNullOrWhiteSpace(l.UnitCostCurrencyCode));
                        var distinctMovementCurrencies = pricedDemandLogs
                            .Where(l => !string.IsNullOrWhiteSpace(l.UnitCostCurrencyCode))
                            .Select(l => l.UnitCostCurrencyCode!.Trim().ToUpperInvariant())
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .ToList();

                        if (anyMissingCurrency || distinctMovementCurrencies.Count != 1)
                        {
                            // Historical movement costs lack unambiguous currency provenance — never relabel with current catalog currency.
                            authoritativeUnitCost = null;
                            unitCost = 0m;
                            resolvedCurrency = "UNSPECIFIED";
                            periodDemandValue = 0m;
                            isCostUnavailable = true;
                            itemValuationStatus = "MovementCurrencyUnavailable";
                        }
                        else
                        {
                            resolvedCurrency = distinctMovementCurrencies[0];
                            decimal pricedTotal = pricedDemandLogs.Sum(l => l.TotalCostValue > 0m ? l.TotalCostValue : Math.Round(l.Quantity * l.UnitCost, 4));
                            decimal pricedUnits = pricedDemandLogs.Sum(l => l.Quantity);
                            decimal weightedUnitCost = pricedUnits > 0m
                                ? Math.Round(pricedTotal / pricedUnits, 4)
                                : pricedDemandLogs.First(l => l.UnitCost > 0m).UnitCost;

                            authoritativeUnitCost = weightedUnitCost;
                            unitCost = weightedUnitCost;
                            periodDemandValue = canonicalDemandLogs.Sum(l =>
                                l.TotalCostValue > 0m ? l.TotalCostValue : Math.Round(l.Quantity * weightedUnitCost, 4));
                            isCostUnavailable = false;
                            itemValuationStatus = "Complete";
                        }
                    }
                    else if (item.UnitPrice > 0m && catalogCurrency != "UNSPECIFIED")
                    {
                        authoritativeUnitCost = item.UnitPrice;
                        unitCost = item.UnitPrice;
                        resolvedCurrency = catalogCurrency;
                        periodDemandValue = Math.Round(unitsDemanded * item.UnitPrice, 4);
                        isCostUnavailable = false;
                        itemValuationStatus = "Complete";
                    }
                    else if (item.UnitPrice > 0m)
                    {
                        authoritativeUnitCost = null;
                        unitCost = 0m;
                        resolvedCurrency = "UNSPECIFIED";
                        periodDemandValue = 0m;
                        isCostUnavailable = true;
                        itemValuationStatus = "CurrencyUnspecified";
                    }
                    else
                    {
                        authoritativeUnitCost = null;
                        unitCost = 0m;
                        resolvedCurrency = catalogCurrency;
                        periodDemandValue = 0m;
                        isCostUnavailable = true;
                        itemValuationStatus = "CostUnavailable";
                    }
                }

                decimal annualizedAcv = !isCostUnavailable && durationDays > 0
                    ? Math.Round(periodDemandValue * (365m / durationDays), 2)
                    : (isCostUnavailable ? 0m : periodDemandValue);

                int demandEvents = canonicalDemandLogs.Count;
                int orderLines = pickTasks > 0 ? pickTasks : demandEvents;

                int movementEvents = logs.Count(l => l.IsPhysicalMovement);
                decimal unitsMoved = logs.Where(l => l.IsPhysicalMovement).Sum(l => l.Quantity);
                int replenishments = logs.Count(l => l.EventType == InventoryMovementEventType.Replenishment);
                int relocations = logs.Count(l => l.EventType == InventoryMovementEventType.InternalRelocation);

                decimal currentOnHand = stockByItem.TryGetValue(item.Id, out var sQty) ? sQty : 0m;
                decimal avgInvValue = snapshotByItem.TryGetValue(item.Id, out var snap)
                    ? snap.TotalInventoryValue
                    : (authoritativeUnitCost.HasValue ? Math.Round(currentOnHand * authoritativeUnitCost.Value, 4) : 0m);

                precalculatedList.Add((
                    item,
                    pickTasks,
                    unitsDemanded,
                    periodDemandValue,
                    annualizedAcv,
                    orderLines,
                    demandEvents,
                    movementEvents,
                    unitsMoved,
                    replenishments,
                    relocations,
                    currentOnHand,
                    avgInvValue,
                    unitCost,
                    authoritativeUnitCost,
                    isCostUnavailable,
                    resolvedCurrency,
                    itemValuationStatus
                ));
            }

            // Step 2–4: Currency-Partitioned Monetary Ranking (P751B-F01) vs Currency-Independent Physical Ranking
            bool isMonetaryCriteria =
                criteria == AbcClassificationCriteria.AnnualConsumptionValue ||
                (criteria == AbcClassificationCriteria.WeightedComposite && policy.WeightAcv > 0m);

            int nextVersionQuery = await AllocateScopeVersionWithRetryAsync(
                facilityId, clientId, policy.Id, criteria, window, classificationRunId, cancellationToken);

            var rankedSkuDtos = new List<AbcRankedSkuDto>();
            var recordsToPersist = new List<SkuVelocityClassificationRecord>();
            bool anyPositiveConsumption = false;

            // Helper to rank a homogeneous group (either all SKUs for physical criteria, or one currency partition for monetary criteria)
            void ClassifyPartition(
                List<(
                    Item Item,
                    int PickTasksCount,
                    decimal UnitsDemanded,
                    decimal PeriodDemandValue,
                    decimal AnnualizedAcv,
                    int OrderLinesCount,
                    int DemandEventsCount,
                    int MovementEventsCount,
                    decimal UnitsMoved,
                    int ReplenishmentCount,
                    int RelocationCount,
                    decimal CurrentOnHand,
                    decimal AvgInventoryValue,
                    decimal UnitCost,
                    decimal? AuthoritativeUnitCost,
                    bool IsCostUnavailable,
                    string Currency,
                    string ValuationStatus
                )> partitionItems,
                bool isUnrankedMonetaryBucket)
            {
                if (partitionItems.Count == 0) return;

                decimal maxAcv = partitionItems.Max(x => x.AnnualizedAcv);
                decimal maxPicks = partitionItems.Max(x => (decimal)x.PickTasksCount);
                decimal maxUnits = partitionItems.Max(x => x.UnitsDemanded);
                decimal maxLines = partitionItems.Max(x => (decimal)x.OrderLinesCount);

                var ranked = partitionItems.Select(x =>
                {
                    decimal compositeScore = 0m;
                    if (!isUnrankedMonetaryBucket && criteria == AbcClassificationCriteria.WeightedComposite)
                    {
                        decimal acvScore = maxAcv > 0m ? (x.AnnualizedAcv / maxAcv) * 100m : 0m;
                        decimal pickScore = maxPicks > 0m ? ((decimal)x.PickTasksCount / maxPicks) * 100m : 0m;
                        decimal unitScore = maxUnits > 0m ? (x.UnitsDemanded / maxUnits) * 100m : 0m;
                        decimal lineScore = maxLines > 0m ? ((decimal)x.OrderLinesCount / maxLines) * 100m : 0m;

                        compositeScore = Math.Round(
                            (acvScore * policy.WeightAcv) +
                            (pickScore * policy.WeightPickFrequency) +
                            (unitScore * policy.WeightUnitVelocity) +
                            (lineScore * policy.WeightOrderLines),
                            2);
                    }

                    decimal primaryMetric = isUnrankedMonetaryBucket
                        ? 0m
                        : criteria switch
                        {
                            AbcClassificationCriteria.AnnualConsumptionValue => x.AnnualizedAcv,
                            AbcClassificationCriteria.PickFrequency => x.PickTasksCount,
                            AbcClassificationCriteria.UnitVelocity => x.UnitsDemanded,
                            AbcClassificationCriteria.OrderLineContribution => x.OrderLinesCount,
                            AbcClassificationCriteria.WeightedComposite => compositeScore,
                            _ => x.AnnualizedAcv
                        };

                    return (Data: x, PrimaryMetric: primaryMetric, CompositeScore: compositeScore);
                })
                .OrderByDescending(x => x.PrimaryMetric)
                .ThenBy(x => x.Data.Item.Sku)
                .ThenBy(x => x.Data.Item.Id)
                .ToList();

                decimal totalMetricSum = ranked.Sum(x => x.PrimaryMetric);
                bool hasPositiveInPartition = !isUnrankedMonetaryBucket && totalMetricSum > 0m;
                if (hasPositiveInPartition) anyPositiveConsumption = true;
                decimal runningSum = 0m;

                for (int i = 0; i < ranked.Count; i++)
                {
                    int rank = isUnrankedMonetaryBucket ? 0 : i + 1;
                    var entry = ranked[i];

                    decimal cumulativePercent;
                    AbcClassificationCategory assignedClass;

                    if (isUnrankedMonetaryBucket || !hasPositiveInPartition)
                    {
                        cumulativePercent = 0.00m;
                        assignedClass = AbcClassificationCategory.ClassC;
                    }
                    else
                    {
                        runningSum += entry.PrimaryMetric;
                        cumulativePercent = Math.Round((runningSum / totalMetricSum) * 100.00m, 2);

                        if (cumulativePercent <= policy.ClassACumulativeThresholdPercent || rank == 1)
                        {
                            assignedClass = AbcClassificationCategory.ClassA;
                        }
                        else if (cumulativePercent <= policy.ClassBCumulativeThresholdPercent)
                        {
                            assignedClass = AbcClassificationCategory.ClassB;
                        }
                        else
                        {
                            assignedClass = AbcClassificationCategory.ClassC;
                        }
                    }

                    decimal dailyDemand = durationDays > 0 ? entry.Data.UnitsDemanded / durationDays : 0m;
                    InventoryMovementVelocityCategory velocityCat;
                    if (dailyDemand >= 10m || entry.Data.PickTasksCount >= 50)
                        velocityCat = InventoryMovementVelocityCategory.FastMoving;
                    else if (dailyDemand >= 2m || entry.Data.PickTasksCount >= 10)
                        velocityCat = InventoryMovementVelocityCategory.MediumMoving;
                    else if (dailyDemand > 0m || entry.Data.PickTasksCount > 0)
                        velocityCat = InventoryMovementVelocityCategory.SlowMoving;
                    else if (entry.Data.MovementEventsCount > 0)
                        velocityCat = InventoryMovementVelocityCategory.NonMoving;
                    else
                        velocityCat = window == VelocityObservationWindow.Days365 ? InventoryMovementVelocityCategory.DeadStock : InventoryMovementVelocityCategory.NonMoving;

                    string persistedValStatus = entry.Data.ValuationStatus;
                    string? persistedCurrency = entry.Data.Currency == "UNSPECIFIED" ? null : entry.Data.Currency;

                    var record = SkuVelocityClassificationRecord.Create(
                        clientId: entry.Data.Item.ClientId,
                        facilityId: facilityId,
                        itemId: entry.Data.Item.Id,
                        sku: entry.Data.Item.Sku,
                        abcClass: assignedClass,
                        criteriaUsed: criteria,
                        velocityCategory: velocityCat,
                        periodStartUtc: startUtc,
                        periodEndUtc: endUtc,
                        pickTasksCount: entry.Data.PickTasksCount,
                        unitsDemanded: entry.Data.UnitsDemanded,
                        demandValue: entry.Data.PeriodDemandValue,
                        orderLinesCount: entry.Data.OrderLinesCount,
                        cumulativePercentage: cumulativePercent,
                        version: nextVersionQuery,
                        observationWindow: window,
                        demandEventsCount: entry.Data.DemandEventsCount,
                        movementEventsCount: entry.Data.MovementEventsCount,
                        unitsMoved: entry.Data.UnitsMoved,
                        replenishmentCount: entry.Data.ReplenishmentCount,
                        relocationCount: entry.Data.RelocationCount,
                        cogsConsumed: entry.Data.PeriodDemandValue,
                        avgInventoryValue: entry.Data.AvgInventoryValue,
                        currentOnHandUnits: entry.Data.CurrentOnHand,
                        rankInPortfolio: rank,
                        policyId: policy.Id,
                        compositeScore: entry.CompositeScore,
                        recordType: SkuClassificationRecordType.AbcParetoStratification,
                        classificationRunId: classificationRunId,
                        annualizedConsumptionValue: entry.Data.AnnualizedAcv,
                        classAThresholdPercent: policy.ClassACumulativeThresholdPercent,
                        classBThresholdPercent: policy.ClassBCumulativeThresholdPercent,
                        valuationBasisUsed: policy.CostValuationBasis,
                        currencyCode: persistedCurrency,
                        valuationStatus: persistedValStatus,
                        authoritativeUnitCost: entry.Data.AuthoritativeUnitCost);

                    recordsToPersist.Add(record);

                    rankedSkuDtos.Add(new AbcRankedSkuDto
                    {
                        ItemId = entry.Data.Item.Id,
                        Sku = entry.Data.Item.Sku,
                        Description = entry.Data.Item.Description,
                        Rank = rank,
                        AbcClass = assignedClass,
                        AnnualConsumptionValue = entry.Data.AnnualizedAcv,
                        PeriodDemandValue = entry.Data.PeriodDemandValue,
                        AnnualizedConsumptionValue = entry.Data.AnnualizedAcv,
                        TotalUnitsDemanded = entry.Data.UnitsDemanded,
                        TotalPickTasksCount = entry.Data.PickTasksCount,
                        OrderLinesCount = entry.Data.OrderLinesCount,
                        CompositeScore = entry.CompositeScore,
                        PrimaryMetricValue = entry.PrimaryMetric,
                        CumulativeContributionPercent = cumulativePercent,
                        InventoryTurnoverRatio = record.InventoryTurnoverRatio,
                        DaysOfSupply = record.DaysOfSupply,
                        CurrentOnHandUnits = entry.Data.CurrentOnHand,
                        UnitCost = entry.Data.UnitCost,
                        AuthoritativeUnitCost = entry.Data.AuthoritativeUnitCost,
                        AuthoritativeAnnualizedValue = entry.Data.IsCostUnavailable ? (decimal?)null : entry.Data.AnnualizedAcv,
                        Currency = persistedCurrency,
                        IsCostUnavailable = entry.Data.IsCostUnavailable,
                        IsUnrankedMonetary = isUnrankedMonetaryBucket,
                        ValuationStatus = persistedValStatus
                    });
                }
            }

            if (!isMonetaryCriteria)
            {
                ClassifyPartition(precalculatedList, isUnrankedMonetaryBucket: false);
            }
            else
            {
                var comparableByCurrency = precalculatedList
                    .Where(x => !x.IsCostUnavailable && x.Currency != "UNSPECIFIED")
                    .GroupBy(x => x.Currency, StringComparer.OrdinalIgnoreCase)
                    .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase);

                foreach (var currencyGroup in comparableByCurrency)
                {
                    ClassifyPartition(currencyGroup.ToList(), isUnrankedMonetaryBucket: false);
                }

                var insufficientValuationItems = precalculatedList
                    .Where(x => x.IsCostUnavailable || x.Currency == "UNSPECIFIED")
                    .ToList();
                ClassifyPartition(insufficientValuationItems, isUnrankedMonetaryBucket: true);
            }

            bool hasPositiveConsumption = anyPositiveConsumption;
            int totalSkus = rankedSkuDtos.Count;
            await _dbContext.SkuVelocityClassificationRecords.AddRangeAsync(recordsToPersist, cancellationToken);
            await _dbContext.SaveChangesAsync(cancellationToken);

            // Step 5: Summary Rollup with Multi-Currency Partitioning & Valuation Completeness
            int classACount = rankedSkuDtos.Count(s => s.AbcClass == AbcClassificationCategory.ClassA);
            int classBCount = rankedSkuDtos.Count(s => s.AbcClass == AbcClassificationCategory.ClassB);
            int classCCount = rankedSkuDtos.Count(s => s.AbcClass == AbcClassificationCategory.ClassC);

            int costUnavailableCount = rankedSkuDtos.Count(s => s.IsCostUnavailable);
            var distinctCurrencies = rankedSkuDtos
                .Where(s => !string.IsNullOrWhiteSpace(s.Currency) && s.Currency != "UNSPECIFIED")
                .Select(s => s.Currency!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
                .ToList();
            bool isMixedCurrency = distinctCurrencies.Count > 1;
            string? effectiveCurrency = distinctCurrencies.Count == 1 ? distinctCurrencies[0] : null;

            var currencyPartitions = rankedSkuDtos
                .GroupBy(s => string.IsNullOrWhiteSpace(s.Currency) ? "UNSPECIFIED" : s.Currency!)
                .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .Select(g =>
                {
                    var unpricedInGroup = g.Count(x => x.IsCostUnavailable);
                    var pricedInGroup = g.Where(x => !x.IsCostUnavailable).ToList();
                    return new CurrencyValuationPartitionDto
                    {
                        Currency = g.Key,
                        SkuCount = g.Count(),
                        TotalUnits = g.Sum(x => x.TotalUnitsDemanded),
                        TotalInventoryValue = pricedInGroup.Count > 0 ? pricedInGroup.Sum(x => x.AnnualizedConsumptionValue) : (decimal?)null,
                        ClassAValue = pricedInGroup.Where(x => x.AbcClass == AbcClassificationCategory.ClassA).Sum(x => x.AnnualizedConsumptionValue),
                        ClassBValue = pricedInGroup.Where(x => x.AbcClass == AbcClassificationCategory.ClassB).Sum(x => x.AnnualizedConsumptionValue),
                        ClassCValue = pricedInGroup.Where(x => x.AbcClass == AbcClassificationCategory.ClassC).Sum(x => x.AnnualizedConsumptionValue),
                        ClassACount = g.Count(x => x.AbcClass == AbcClassificationCategory.ClassA),
                        ClassBCount = g.Count(x => x.AbcClass == AbcClassificationCategory.ClassB),
                        ClassCCount = g.Count(x => x.AbcClass == AbcClassificationCategory.ClassC),
                        CostUnavailableSkuCount = unpricedInGroup
                    };
                })
                .ToList();

            decimal totalPeriodVal = isMixedCurrency ? 0m : rankedSkuDtos.Sum(s => s.PeriodDemandValue);
            decimal totalAnnualVal = isMixedCurrency ? 0m : rankedSkuDtos.Sum(s => s.AnnualizedConsumptionValue);

            decimal classAVal = isMixedCurrency ? 0m : rankedSkuDtos.Where(s => s.AbcClass == AbcClassificationCategory.ClassA).Sum(s => s.AnnualizedConsumptionValue);
            decimal classBVal = isMixedCurrency ? 0m : rankedSkuDtos.Where(s => s.AbcClass == AbcClassificationCategory.ClassB).Sum(s => s.AnnualizedConsumptionValue);
            decimal classCVal = isMixedCurrency ? 0m : rankedSkuDtos.Where(s => s.AbcClass == AbcClassificationCategory.ClassC).Sum(s => s.AnnualizedConsumptionValue);

            string valuationStatus = isMixedCurrency
                ? "MixedCurrencyPartitioned"
                : (costUnavailableCount == 0
                    ? "Complete"
                    : (costUnavailableCount == totalSkus ? "Unavailable" : "Partial"));

            string consumptionStatus = isMixedCurrency
                ? "MixedCurrencyPartitioned"
                : (hasPositiveConsumption ? "PositiveConsumption" : "NoPositiveConsumptionValue");

            var summary = new AbcClassificationSummaryDto
            {
                FacilityId = facilityId,
                ClientId = clientId,
                PolicyUsedId = policy.Id,
                PolicyName = policy.Name,
                CriteriaUsed = criteria,
                CostValuationBasis = policy.CostValuationBasis,
                ClassAThresholdPercent = policy.ClassACumulativeThresholdPercent,
                ClassBThresholdPercent = policy.ClassBCumulativeThresholdPercent,
                ObservationWindowDays = durationDays,
                TotalSkus = totalSkus,
                ClassACount = classACount,
                ClassBCount = classBCount,
                ClassCCount = classCCount,
                ClassAPercentOfSkus = totalSkus > 0 ? Math.Round((decimal)classACount / totalSkus * 100m, 2) : 0m,
                ClassBPercentOfSkus = totalSkus > 0 ? Math.Round((decimal)classBCount / totalSkus * 100m, 2) : 0m,
                ClassCPercentOfSkus = totalSkus > 0 ? Math.Round((decimal)classCCount / totalSkus * 100m, 2) : 0m,
                ClassAValue = classAVal,
                ClassBValue = classBVal,
                ClassCValue = classCVal,
                TotalPortfolioValue = totalAnnualVal,
                AuthoritativeTotalPortfolioValue = (isMixedCurrency || costUnavailableCount == totalSkus) ? (decimal?)null : totalAnnualVal,
                PeriodPortfolioValue = totalPeriodVal,
                AnnualizedPortfolioValue = totalAnnualVal,
                ClassAValuePercent = totalAnnualVal > 0 ? Math.Round(classAVal / totalAnnualVal * 100m, 2) : 0m,
                ClassBValuePercent = totalAnnualVal > 0 ? Math.Round(classBVal / totalAnnualVal * 100m, 2) : 0m,
                ClassCValuePercent = totalAnnualVal > 0 ? Math.Round(classCVal / totalAnnualVal * 100m, 2) : 0m,
                CalculatedAtUtc = DateTime.UtcNow,
                Version = nextVersionQuery,
                ClassificationRunId = classificationRunId,
                HasPositiveConsumptionValue = hasPositiveConsumption,
                PortfolioConsumptionStatus = consumptionStatus,
                EffectiveCurrency = effectiveCurrency,
                IsMixedCurrency = isMixedCurrency,
                CostUnavailableSkuCount = costUnavailableCount,
                HasCompleteValuation = costUnavailableCount == 0 && !isMixedCurrency,
                ValuationStatus = valuationStatus,
                CurrencyPartitions = currencyPartitions,
                FacilityTimezone = facilityTimezone,
                FacilityLocalDate = facilityLocalDate
            };

            return new AbcClassificationBatchResultDto
            {
                Summary = summary,
                RankedSkus = rankedSkuDtos
            };
        }
        finally
        {
            semaphore.Release();
        }
    }

    private async Task<AbcClassificationPolicy> GetEffectiveAbcClassificationPolicyAsync(
        Guid facilityId,
        Guid? clientId,
        Guid? policyId,
        CancellationToken cancellationToken)
    {
        if (policyId.HasValue && policyId.Value != Guid.Empty)
        {
            var policy = await _dbContext.AbcClassificationPolicies
                .FirstOrDefaultAsync(p => p.Id == policyId.Value && p.IsActive, cancellationToken);
            if (policy != null)
            {
                if (policy.FacilityId.HasValue && policy.FacilityId.Value != facilityId)
                {
                    throw new ForbiddenException(
                        $"AbcClassificationPolicy '{policyId.Value}' belongs to a different facility and cannot be applied to facility '{facilityId}'.");
                }

                if (policy.ClientId.HasValue && (!clientId.HasValue || clientId.Value == Guid.Empty || policy.ClientId.Value != clientId.Value))
                {
                    throw new ForbiddenException(
                        $"Client-specific AbcClassificationPolicy '{policyId.Value}' cannot be applied to incompatible or facility-wide ABC calculation scope.");
                }

                return policy;
            }
        }

        if (clientId.HasValue && clientId.Value != Guid.Empty)
        {
            var clientPolicy = await _dbContext.AbcClassificationPolicies
                .Where(p => p.ClientId == clientId.Value && (p.FacilityId == facilityId || p.FacilityId == null) && p.IsActive)
                .OrderByDescending(p => p.FacilityId.HasValue)
                .ThenByDescending(p => p.Version)
                .FirstOrDefaultAsync(cancellationToken);
            if (clientPolicy != null) return clientPolicy;
        }

        var facilityPolicy = await _dbContext.AbcClassificationPolicies
            .Where(p => p.FacilityId == facilityId && p.ClientId == null && p.IsActive)
            .OrderByDescending(p => p.Version)
            .FirstOrDefaultAsync(cancellationToken);
        if (facilityPolicy != null) return facilityPolicy;

        var globalPolicy = await _dbContext.AbcClassificationPolicies
            .Where(p => p.FacilityId == null && p.ClientId == null && p.IsActive)
            .OrderByDescending(p => p.Version)
            .FirstOrDefaultAsync(cancellationToken);
        if (globalPolicy != null) return globalPolicy;

        return AbcClassificationPolicy.Create(
            "Default Global Policy",
            facilityId: null,
            clientId: null,
            criteria: AbcClassificationCriteria.AnnualConsumptionValue,
            classAThresholdPercent: 80.00m,
            classBThresholdPercent: 95.00m,
            observationWindowDays: 365,
            observationWindow: VelocityObservationWindow.Days365,
            costBasis: InventoryValuationBasis.UnitCost);
    }

    #endregion

    #region Replay & Rebuild Engine

    public Task<int> ReplayProjectionsAsync(string projectionName, ProjectionReplayMode replayMode, DateTime? fromDateUtc=null, DateTime? toDateUtc=null, CancellationToken cancellationToken=default)
        => RestoreJournalAsync(projectionName,replayMode,fromDateUtc,toDateUtc,null,cancellationToken);
    public Task<int> ReplayInventoryAgingFromEventStreamAsync(Guid facilityId,DateTime? asOfDateUtc=null,DateTime? fromDateUtc=null,DateTime? toDateUtc=null,CancellationToken cancellationToken=default)
        => RestoreJournalAsync(InventoryAgingProjection,ProjectionReplayMode.DateRange,fromDateUtc,toDateUtc,facilityId,cancellationToken);

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, SemaphoreSlim> _agingRefreshLocks = new();

    public async Task<InventoryAgingSnapshotRefreshResultDto> RefreshDailyInventoryAgingSnapshotsAsync(
        Guid facilityId,
        Guid? clientId = null,
        DateTime? asOfDateUtc = null,
        CancellationToken cancellationToken = default)
    {
        var facility = await _dbContext.Facilities
            .AsNoTracking()
            .Where(f => f.Id == facilityId && !f.IsDeleted)
            .Select(f => new { f.Id, f.Timezone, f.DefaultCurrencyCode })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException("Facility", facilityId);

        var facilityTimezone = string.IsNullOrWhiteSpace(facility.Timezone) ? "UTC" : facility.Timezone.Trim();
        var nowUtc = _utcNowProvider();
        if (nowUtc.Kind != DateTimeKind.Utc)
            nowUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        var todayUtc = DateTime.SpecifyKind(nowUtc.Date, DateTimeKind.Utc);

        // P751B-F04-R01 / P751B-F05-R01: Canonical UTC Snapshot Date Identity.
        // DailyInventoryAgingSnapshot is keyed strictly by UTC calendar date (SnapshotDateUtc).
        // Facility-local reporting date is exposed separately as truthful metadata (FacilityLocalDate + FacilityTimezone).
        // Reject any requested date that does not match todayUtc so an alternate local date can NEVER overwrite
        // yesterday's UTC snapshot or create duplicate logical reporting periods.
        if (asOfDateUtc.HasValue)
        {
            var requestedDate = asOfDateUtc.Value.Date;
            if (requestedDate != todayUtc)
            {
                throw new ValidationException(
                    nameof(asOfDateUtc),
                    $"Aging snapshot refresh requires the canonical current UTC snapshot date ({todayUtc:yyyy-MM-dd} UTC; facility local date: {ConvertUtcToFacilityLocalDate(nowUtc, facilityTimezone)} {facilityTimezone}). Historical UTC snapshots cannot be overwritten and future snapshot dates are prohibited.");
            }
        }

        var referenceUtc = nowUtc;
        var snapshotDateUtc = todayUtc;
        var facilityLocalDate = ConvertUtcToFacilityLocalDate(referenceUtc, facilityTimezone);

        var facilityLock = _agingRefreshLocks.GetOrAdd(facilityId, _ => new SemaphoreSlim(1, 1));
        await facilityLock.WaitAsync(cancellationToken);
        try
        {
            async Task<InventoryAgingSnapshotRefreshResultDto> ExecuteCoreAsync()
            {
                var stockQuery = _dbContext.StockOnHand
                    .AsNoTracking()
                    .Where(s => s.FacilityId == facilityId &&
                                (s.QtyAvailable + s.QtyAllocated + s.QtyReserved + s.QtyQuarantined + s.QtyDamaged + s.QtyOnHold) > 0m);

                if (clientId.HasValue && clientId.Value != Guid.Empty)
                {
                    stockQuery = stockQuery.Where(s => s.ClientId == clientId.Value);
                }

                var stockRows = await stockQuery.ToListAsync(cancellationToken);

                var itemIds = stockRows.Select(s => s.ItemId).Distinct().ToList();
                var clientIds = stockRows.Select(s => s.ClientId).Distinct().ToList();
                var locationIds = stockRows.Select(s => s.LocationId).Distinct().ToList();
                var lotIds = stockRows.Where(s => s.LotId.HasValue).Select(s => s.LotId!.Value).Distinct().ToList();

                var itemsById = await _dbContext.Items
                    .AsNoTracking()
                    .Where(i => itemIds.Contains(i.Id) && !i.IsDeleted)
                    .ToDictionaryAsync(i => i.Id, cancellationToken);

                var clientsById = await _dbContext.Clients
                    .AsNoTracking()
                    .Where(c => clientIds.Contains(c.Id) && !c.IsDeleted && c.Status == ClientStatus.Active)
                    .ToDictionaryAsync(c => c.Id, cancellationToken);

                var locationsById = await _dbContext.Locations
                    .AsNoTracking()
                    .Where(l => locationIds.Contains(l.Id) && !l.IsDeleted && l.FacilityId == facilityId)
                    .ToDictionaryAsync(l => l.Id, cancellationToken);

                var lotsById = lotIds.Count > 0
                    ? await _dbContext.InventoryLots
                        .AsNoTracking()
                        .Where(l => lotIds.Contains(l.Id))
                        .ToDictionaryAsync(l => l.Id, cancellationToken)
                    : new Dictionary<Guid, Warehouse3PL.Domain.Entities.Inventory.InventoryLot>();

                // P751B-F05: Bound movement evidence by effective as-of timestamp
                var recentMovements = itemIds.Count > 0
                    ? await _dbContext.InventoryMovementEventLogs
                        .AsNoTracking()
                        .Where(m => m.FacilityId == facilityId &&
                                    itemIds.Contains(m.ItemId) &&
                                    m.TimestampUtc <= referenceUtc)
                        .GroupBy(m => m.ItemId)
                        .Select(g => new
                        {
                            ItemId = g.Key,
                            LastMovedAtUtc = (DateTime?)g.Max(x => x.TimestampUtc),
                            LastDemandedAtUtc = g.Where(x => x.IsCanonicalDemand).Max(x => (DateTime?)x.TimestampUtc)
                        })
                        .ToDictionaryAsync(x => x.ItemId, cancellationToken)
                    : [];

                // P751B-F05: Resolve effective aging policy independently for each applicable client
                var policiesByClient = new Dictionary<Guid, InventoryAgingPolicy>();
                foreach (var cid in clientIds)
                {
                    policiesByClient[cid] = await GetEffectiveInventoryAgingPolicyAsync(facilityId, cid, cancellationToken);
                }
                var fallbackPolicy = await GetEffectiveInventoryAgingPolicyAsync(facilityId, clientId ?? Guid.Empty, cancellationToken);

                // Idempotently replace existing snapshots ONLY for this exact current (facilityId, clientId, snapshotDateUtc) scope
                var existingQuery = _dbContext.DailyInventoryAgingSnapshots
                    .Where(s => s.FacilityId == facilityId && s.SnapshotDateUtc == snapshotDateUtc);
                if (clientId.HasValue && clientId.Value != Guid.Empty)
                {
                    existingQuery = existingQuery.Where(s => s.ClientId == clientId.Value);
                }
                var existingSnapshots = await existingQuery.ToListAsync(cancellationToken);
                if (existingSnapshots.Count > 0)
                {
                    _dbContext.DailyInventoryAgingSnapshots.RemoveRange(existingSnapshots);
                }

                var newSnapshots = new List<DailyInventoryAgingSnapshot>(stockRows.Count);
                var unpricedItemIds = new HashSet<Guid>();
                var detectedCurrencies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (var stock in stockRows)
                {
                    // P751B-F05: Validate item/client/facility relationships
                    if (!itemsById.TryGetValue(stock.ItemId, out var item) || item.ClientId != stock.ClientId)
                        continue;
                    if (!clientsById.TryGetValue(stock.ClientId, out var client))
                        continue;
                    if (!locationsById.TryGetValue(stock.LocationId, out var loc))
                        continue;

                    var policy = policiesByClient.TryGetValue(stock.ClientId, out var clientPolicy) ? clientPolicy : fallbackPolicy;
                    var lot = stock.LotId.HasValue && lotsById.TryGetValue(stock.LotId.Value, out var foundLot) ? foundLot : null;
                    var mov = recentMovements.TryGetValue(stock.ItemId, out var foundMov) ? foundMov : null;

                    decimal totalQty = stock.QtyAvailable + stock.QtyAllocated + stock.QtyReserved + stock.QtyQuarantined + stock.QtyDamaged + stock.QtyOnHold;

                    // Authoritative unit cost (NEVER fabricate 10m fallback)
                    decimal unitCost = item.UnitPrice > 0m ? item.UnitPrice : 0m;
                    if (unitCost <= 0m)
                    {
                        unpricedItemIds.Add(item.Id);
                    }

                    // Authoritative currency provenance: Item -> Client -> Facility -> UNSPECIFIED
                    var currency = !string.IsNullOrWhiteSpace(item.UnitPriceCurrencyCode)
                        ? item.UnitPriceCurrencyCode.Trim().ToUpperInvariant()
                        : (!string.IsNullOrWhiteSpace(client.Currency)
                            ? client.Currency.Trim().ToUpperInvariant()
                            : (!string.IsNullOrWhiteSpace(facility.DefaultCurrencyCode)
                                ? facility.DefaultCurrencyCode.Trim().ToUpperInvariant()
                                : "UNSPECIFIED"));

                    if (currency != "UNSPECIFIED")
                    {
                        detectedCurrencies.Add(currency);
                    }

                    decimal itemVolumeCbm = (item.LengthCm > 0m && item.WidthCm > 0m && item.HeightCm > 0m)
                        ? (item.LengthCm * item.WidthCm * item.HeightCm) / 1_000_000m
                        : 0m;
                    bool missingDims = itemVolumeCbm <= 0m;
                    decimal occupiedCbm = Math.Round(totalQty * itemVolumeCbm, 4);

                    var holdingStatus = stock.QtyQuarantined > 0m ? InventoryHoldingStatus.Quarantined
                        : stock.QtyDamaged > 0m ? InventoryHoldingStatus.Damaged
                        : stock.QtyOnHold > 0m ? InventoryHoldingStatus.OnHold
                        : (stock.QtyAllocated > 0m || stock.QtyReserved > 0m) ? InventoryHoldingStatus.Allocated
                        : InventoryHoldingStatus.Available;

                    var snap = DailyInventoryAgingSnapshot.Create(
                        clientId: stock.ClientId,
                        facilityId: facilityId,
                        locationId: stock.LocationId,
                        locationCode: loc.LocationCode,
                        itemId: item.Id,
                        sku: item.Sku,
                        snapshotDateUtc: snapshotDateUtc,
                        quantityOnHand: totalQty,
                        receivedAtUtc: stock.ReceivedAtUtc,
                        lastMovedAtUtc: mov?.LastMovedAtUtc ?? stock.UpdatedAt ?? stock.ReceivedAtUtc,
                        lastDemandedAtUtc: mov?.LastDemandedAtUtc,
                        expirationDateUtc: lot?.ExpirationDate,
                        policy: policy,
                        unitCost: unitCost,
                        occupiedCbm: occupiedCbm,
                        palletFootprint: 0m,
                        hasMissingDimensions: missingDims,
                        lotId: stock.LotId,
                        lotNumber: lot?.LotNumber,
                        lpnCode: null,
                        sourceInventoryReference: stock.Id.ToString(),
                        holdingStatus: holdingStatus,
                        qtyAvailable: stock.QtyAvailable,
                        qtyAllocated: stock.QtyAllocated,
                        qtyReserved: stock.QtyReserved,
                        qtyQuarantined: stock.QtyQuarantined,
                        qtyDamaged: stock.QtyDamaged,
                        qtyOnHold: stock.QtyOnHold,
                        currency: currency);

                    newSnapshots.Add(snap);
                }

                if (newSnapshots.Count > 0)
                {
                    await _dbContext.DailyInventoryAgingSnapshots.AddRangeAsync(newSnapshots, cancellationToken);
                }

                await _dbContext.SaveChangesAsync(cancellationToken);

                var policySummary = policiesByClient.Count > 1
                    ? $"Per-Client Effective Policies ({policiesByClient.Count} clients)"
                    : (policiesByClient.Values.FirstOrDefault()?.Name ?? fallbackPolicy.Name);

                return new InventoryAgingSnapshotRefreshResultDto
                {
                    FacilityId = facilityId,
                    ClientId = clientId,
                    SnapshotDateUtc = snapshotDateUtc,
                    FacilityTimezone = facilityTimezone,
                    FacilityLocalDate = facilityLocalDate,
                    SnapshotsCreated = newSnapshots.Count,
                    UnpricedSkuCount = unpricedItemIds.Count,
                    CurrenciesDetected = detectedCurrencies.OrderBy(c => c, StringComparer.OrdinalIgnoreCase).ToList(),
                    PolicyUsedName = policySummary,
                    RefreshedAtUtc = DateTime.UtcNow
                };
            }

            if (_dbContext is DbContext efCtx && efCtx.Database.IsRelational() && efCtx.Database.CurrentTransaction == null)
            {
                return await efCtx.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
                {
                    await using var tx = await efCtx.Database.BeginTransactionAsync(cancellationToken);
                    var lockKey = $"aging_snapshot_{facilityId:N}";
                    await efCtx.Database.ExecuteSqlInterpolatedAsync(
                        $"SELECT pg_advisory_xact_lock(hashtext({lockKey}))", cancellationToken);
                    var result = await ExecuteCoreAsync();
                    await tx.CommitAsync(cancellationToken);
                    return result;
                });
            }

            return await ExecuteCoreAsync();
        }
        finally
        {
            facilityLock.Release();
        }
    }

    public async Task<FacilitySkuVelocityBatchResultDto> CalculateFacilitySkuVelocityBatchAsync(
        Guid facilityId,
        Guid? clientId = null,
        VelocityObservationWindow window = VelocityObservationWindow.Days90,
        DateTime? asOfUtc = null,
        CancellationToken cancellationToken = default)
    {
        var itemsQuery = _dbContext.Items
            .AsNoTracking()
            .Where(i => !i.IsDeleted && i.Status == ItemStatus.Active);

        if (clientId.HasValue && clientId.Value != Guid.Empty)
        {
            itemsQuery = itemsQuery.Where(i => i.ClientId == clientId.Value);
        }
        else
        {
            var activeClientIds = await _dbContext.ClientFacilityAccesses
                .AsNoTracking()
                .Where(a => a.FacilityId == facilityId && a.Status == FacilityAccessStatus.Active && !a.RevokedAtUtc.HasValue)
                .Select(a => a.ClientId)
                .Distinct()
                .ToListAsync(cancellationToken);
            if (activeClientIds.Count > 0)
            {
                itemsQuery = itemsQuery.Where(i => activeClientIds.Contains(i.ClientId));
            }
        }

        var items = await itemsQuery
            .Select(i => new { i.Id, i.ClientId, i.Sku })
            .ToListAsync(cancellationToken);

        int calculated = 0;
        var calcTime = asOfUtc ?? DateTime.UtcNow;
        foreach (var item in items)
        {
            var nextVer = (await _dbContext.SkuVelocityClassificationRecords
                .AsNoTracking()
                .Where(r => r.FacilityId == facilityId &&
                            r.ClientId == item.ClientId &&
                            r.ItemId == item.Id &&
                            r.ObservationWindow == window &&
                            r.RecordType == SkuClassificationRecordType.VelocityOperational)
                .MaxAsync(r => (int?)r.Version, cancellationToken) ?? 0) + 1;

            await CalculateSkuVelocityAsync(
                facilityId,
                item.ClientId,
                item.Id,
                item.Sku,
                window,
                AbcClassificationCriteria.PickFrequency,
                calcTime,
                nextVer,
                cancellationToken);
            calculated++;
        }

        return new FacilitySkuVelocityBatchResultDto
        {
            FacilityId = facilityId,
            ClientId = clientId,
            Window = window,
            SkusCalculated = calculated,
            CalculatedAtUtc = DateTime.UtcNow
        };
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

    #endregion

    #region Private Helpers

    private async Task<DailyFacilityProductivitySummary> GetOrCreateFacilitySummaryAsync(
        Guid facilityId,
        DateTime dateUtc,
        TimeGrain timeGrain,
        CancellationToken cancellationToken)
    {
        var summary = await _dbContext.DailyFacilityProductivitySummaries
            .FirstOrDefaultAsync(s => s.FacilityId == facilityId && s.DateUtc == dateUtc && s.TimeGrain == timeGrain, cancellationToken);

        if (summary == null)
        {
            summary = DailyFacilityProductivitySummary.Create(facilityId, dateUtc, timeGrain);
            await _dbContext.DailyFacilityProductivitySummaries.AddAsync(summary, cancellationToken);
        }

        return summary;
    }

    private async Task<HourlyFacilityThroughputSnapshot> GetOrCreateHourlySnapshotAsync(
        Guid facilityId,
        DateTime timestampUtc,
        CancellationToken cancellationToken)
    {
        var normalizedUtc = timestampUtc.Kind == DateTimeKind.Utc ? timestampUtc : DateTime.SpecifyKind(timestampUtc, DateTimeKind.Utc);
        var hourBucket = new DateTime(normalizedUtc.Year, normalizedUtc.Month, normalizedUtc.Day, normalizedUtc.Hour, 0, 0, DateTimeKind.Utc);

        var snapshot = await _dbContext.HourlyFacilityThroughputSnapshots
            .FirstOrDefaultAsync(s => s.FacilityId == facilityId && s.HourTimestampUtc == hourBucket, cancellationToken);

        if (snapshot == null)
        {
            snapshot = HourlyFacilityThroughputSnapshot.Create(facilityId, hourBucket);
            await _dbContext.HourlyFacilityThroughputSnapshots.AddAsync(snapshot, cancellationToken);
        }

        return snapshot;
    }

    private async Task<FacilityDockYardSnapshot> GetOrCreateDockYardSnapshotAsync(
        Guid facilityId,
        DateTime timestampUtc,
        TimeGrain timeGrain,
        CancellationToken cancellationToken)
    {
        var dateUtc = timestampUtc.Date;
        var snapshot = await _dbContext.FacilityDockYardSnapshots
            .FirstOrDefaultAsync(s => s.FacilityId == facilityId && s.DateUtc == dateUtc && s.TimeGrain == timeGrain, cancellationToken);

        if (snapshot == null)
        {
            snapshot = FacilityDockYardSnapshot.Create(facilityId, dateUtc, timeGrain);
            await _dbContext.FacilityDockYardSnapshots.AddAsync(snapshot, cancellationToken);
        }

        return snapshot;
    }

    private async Task<List<DailyClientProfitabilitySummary>> GetOrCreateClientSummariesAsync(
        Guid clientId,
        Guid? facilityId,
        DateTime dateUtc,
        TimeGrain timeGrain,
        CancellationToken cancellationToken)
    {
        var summaries = new List<DailyClientProfitabilitySummary>();

        // 1. Consolidated Client-level summary (FacilityId = null)
        var clientAggregate = await _dbContext.DailyClientProfitabilitySummaries
            .FirstOrDefaultAsync(s => s.ClientId == clientId && s.FacilityId == null && s.DateUtc == dateUtc && s.TimeGrain == timeGrain, cancellationToken);

        if (clientAggregate == null)
        {
            clientAggregate = DailyClientProfitabilitySummary.Create(clientId, dateUtc, timeGrain, null);
            await _dbContext.DailyClientProfitabilitySummaries.AddAsync(clientAggregate, cancellationToken);
        }
        summaries.Add(clientAggregate);

        // 2. Facility-specific summary if facilityId provided
        if (facilityId.HasValue)
        {
            // P755-F06: Coordinate live profitability projection updates with manual facility recalculation
            // using the shared PostgreSQL facility advisory lock when executing inside an active transaction.
            if (_dbContext is DbContext efDb &&
                efDb.Database.IsNpgsql() &&
                efDb.Database.CurrentTransaction != null)
            {
                var lockKey = $"profitability_proj:{facilityId.Value:N}";
                await efDb.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0::bigint))",
                    cancellationToken);
            }

            var facilitySummary = await _dbContext.DailyClientProfitabilitySummaries
                .FirstOrDefaultAsync(s => s.ClientId == clientId && s.FacilityId == facilityId && s.DateUtc == dateUtc && s.TimeGrain == timeGrain, cancellationToken);

            if (facilitySummary == null)
            {
                facilitySummary = DailyClientProfitabilitySummary.Create(clientId, dateUtc, timeGrain, facilityId);
                await _dbContext.DailyClientProfitabilitySummaries.AddAsync(facilitySummary, cancellationToken);
            }
            summaries.Add(facilitySummary);
        }

        return summaries;
    }

    private async Task<DailyCarrierPerformanceRecord> GetOrCreateCarrierRecordAsync(
        string carrierCode,
        CarrierServiceLevel serviceLevel,
        Guid facilityId,
        DateTime dateUtc,
        TimeGrain timeGrain,
        CancellationToken cancellationToken)
    {
        var normalizedCarrier = carrierCode.Trim().ToUpperInvariant();
        var record = await _dbContext.DailyCarrierPerformanceRecords
            .FirstOrDefaultAsync(r => r.CarrierCode == normalizedCarrier && r.CarrierServiceLevel == serviceLevel && r.FacilityId == facilityId && r.DateUtc == dateUtc && r.TimeGrain == timeGrain, cancellationToken);

        if (record == null)
        {
            record = DailyCarrierPerformanceRecord.Create(normalizedCarrier, serviceLevel, facilityId, dateUtc, timeGrain);
            await _dbContext.DailyCarrierPerformanceRecords.AddAsync(record, cancellationToken);
        }

        return record;
    }

    private async Task<DailyWorkerProductivitySummary> GetOrCreateWorkerSummaryAsync(
        Guid workerUserId,
        Guid facilityId,
        string department,
        DateTime timestampUtc,
        ResolvedWorkforceScheduleContext scheduleContext,
        CancellationToken cancellationToken)
    {
        var dateUtc = DateTime.SpecifyKind(timestampUtc.Date, DateTimeKind.Utc);
        var summary = await _dbContext.DailyWorkerProductivitySummaries
            .FirstOrDefaultAsync(s => s.WorkerUserId == workerUserId && s.DateUtc == dateUtc, cancellationToken);

        if (summary == null)
        {
            var hasAuthSchedule = scheduleContext.HasAuthoritativeSchedule;
            var shiftMins = scheduleContext.TotalShiftMinutes;
            var breakMins = scheduleContext.ScheduledBreakMinutes;
            var shiftSource = scheduleContext.ShiftMinutesSource;
            var scheduleBasis = scheduleContext.ScheduleBasis;

            // P753-F02-R01: Deterministic, order-independent canonical shift denominator ownership across UTC dates.
            // Mirror historical reconstruction: earliest UTC date for (FacilityId, WorkerUserId, FacilityLocalDate) owns the denominator.
            var effectiveIsOvernight = scheduleContext.IsOvernightShift;
            if (hasAuthSchedule)
            {
                if (string.IsNullOrWhiteSpace(scheduleContext.FacilityLocalDate))
                {
                    if (effectiveIsOvernight)
                    {
                        hasAuthSchedule = false;
                        shiftMins = 0m;
                        breakMins = 0m;
                        shiftSource = "UnavailableOvernightShiftProvenance";
                        scheduleBasis = "UnavailableOvernightShiftProvenance";
                    }
                }
                else
                {
                    var priorSummaryExists = await _dbContext.DailyWorkerProductivitySummaries
                        .AsNoTracking()
                        .AnyAsync(s => s.WorkerUserId == workerUserId &&
                                       s.FacilityId == facilityId &&
                                       s.FacilityLocalDate == scheduleContext.FacilityLocalDate &&
                                       s.DateUtc < dateUtc &&
                                       s.HasAuthoritativeSchedule == true, cancellationToken);
                    var priorLogExists = priorSummaryExists || await _dbContext.WorkerTaskExecutionLogs
                        .AsNoTracking()
                        .AnyAsync(l => l.WorkerUserId == workerUserId &&
                                       l.FacilityId == facilityId &&
                                       l.FacilityLocalDate == scheduleContext.FacilityLocalDate &&
                                       l.CompletedAtUtc < dateUtc, cancellationToken);
                    if (priorLogExists)
                    {
                        hasAuthSchedule = false;
                        shiftMins = 0m;
                        breakMins = 0m;
                        shiftSource = "OvernightContinuationSplit";
                        scheduleBasis = "OvernightContinuationSplit";
                        effectiveIsOvernight = true;
                    }
                    else
                    {
                        // Out-of-order ingestion protection: if a later UTC date already took the denominator, demote it now
                        var laterOwners = await _dbContext.DailyWorkerProductivitySummaries
                            .Where(s => s.WorkerUserId == workerUserId &&
                                        s.FacilityId == facilityId &&
                                        s.FacilityLocalDate == scheduleContext.FacilityLocalDate &&
                                        s.DateUtc > dateUtc &&
                                        s.HasAuthoritativeSchedule == true)
                            .ToListAsync(cancellationToken);
                        foreach (var laterOwner in laterOwners)
                        {
                            laterOwner.MarkAsOvernightContinuationSplit(DateTime.UtcNow);
                        }
                    }
                }
            }

            summary = DailyWorkerProductivitySummary.CreateWithScheduleContext(
                workerUserId,
                facilityId,
                department,
                dateUtc,
                hasAuthSchedule,
                shiftMins,
                breakMins,
                shiftSource,
                scheduleContext.FacilityLocalDate,
                scheduleContext.FacilityTimezone,
                scheduleContext.IsWorkingDay,
                scheduleContext.CalendarStatus,
                hourlyWageRate: 0m,
                currencyCode: null,
                wageProvenanceStatus: "UnavailableMissingWage",
                calculatedAtUtc: DateTime.UtcNow,
                evaluationMode: "EventTimeAuthoritative",
                scheduleBasis: scheduleBasis,
                hasAuthoritativeBreakConfig: scheduleContext.HasAuthoritativeBreakConfig,
                isOvernightShift: effectiveIsOvernight);
            await _dbContext.DailyWorkerProductivitySummaries.AddAsync(summary, cancellationToken);
        }

        return summary;
    }

    private static decimal GetEquipmentFactor(WarehouseEquipmentType equipment) => equipment switch
    {
        WarehouseEquipmentType.ManualCart => 1.0m,
        WarehouseEquipmentType.Forklift => 1.10m,
        WarehouseEquipmentType.ReachTruck => 1.15m,
        WarehouseEquipmentType.OrderPicker => 1.25m,
        WarehouseEquipmentType.PalletJack => 1.05m,
        WarehouseEquipmentType.Conveyor => 0.90m,
        _ => 1.0m
    };

    private static decimal GetComplexityMultiplier(LaborComplexityFactor complexity) => complexity switch
    {
        LaborComplexityFactor.Standard => 1.0m,
        LaborComplexityFactor.Fragile => 1.25m,
        LaborComplexityFactor.Hazmat => 1.50m,
        LaborComplexityFactor.HeavyOverweight => 1.40m,
        LaborComplexityFactor.HighSecurity => 1.30m,
        _ => 1.0m
    };

    /// <summary>
    /// Phase 7.5.2: Authorized calculation/refresh of daily location space utilization snapshots
    /// from authoritative Location, StockOnHand, and Item master data.
    /// Preserves canonical UTC snapshot date identity and exposes facility-local civil date separately.
    /// </summary>
    public async Task<SpaceUtilizationSnapshotRefreshResultDto> RefreshFacilitySpaceUtilizationSnapshotsAsync(
        Guid facilityId,
        DateTime? asOfDateUtc = null,
        CancellationToken cancellationToken = default)
    {
        var facility = await _dbContext.Facilities
            .AsNoTracking()
            .Where(f => f.Id == facilityId && !f.IsDeleted)
            .Select(f => new { f.Id, f.Timezone })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException("Facility", facilityId);

        var facilityTimezone = string.IsNullOrWhiteSpace(facility.Timezone) ? "UTC" : facility.Timezone.Trim();
        var nowUtc = _utcNowProvider();
        if (nowUtc.Kind != DateTimeKind.Utc)
            nowUtc = DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc);
        var todayUtc = DateTime.SpecifyKind(nowUtc.Date, DateTimeKind.Utc);

        if (asOfDateUtc.HasValue)
        {
            var requestedDate = asOfDateUtc.Value.Date;
            if (requestedDate != todayUtc)
            {
                throw new ValidationException(
                    nameof(asOfDateUtc),
                    $"Space utilization snapshot refresh requires the canonical current UTC snapshot date ({todayUtc:yyyy-MM-dd} UTC; facility local date: {ConvertUtcToFacilityLocalDate(nowUtc, facilityTimezone)} {facilityTimezone}). Historical UTC snapshots cannot be overwritten and future snapshot dates are prohibited.");
            }
        }

        var snapshotDateUtc = todayUtc;
        var facilityLocalDate = ConvertUtcToFacilityLocalDate(nowUtc, facilityTimezone);

        var facilityLock = _agingRefreshLocks.GetOrAdd(facilityId, _ => new SemaphoreSlim(1, 1));
        await facilityLock.WaitAsync(cancellationToken);
        try
        {
            async Task<SpaceUtilizationSnapshotRefreshResultDto> ExecuteCoreAsync()
            {
                var locations = await _dbContext.Locations
                    .AsNoTracking()
                    .Where(l => l.FacilityId == facilityId && !l.IsDeleted)
                    .OrderBy(l => l.LocationCode)
                    .ToListAsync(cancellationToken);

                var stockRows = await _dbContext.StockOnHand
                    .AsNoTracking()
                    .Where(s => s.FacilityId == facilityId &&
                                (s.QtyAvailable + s.QtyAllocated + s.QtyReserved + s.QtyQuarantined + s.QtyDamaged + s.QtyOnHold) > 0m)
                    .ToListAsync(cancellationToken);

                var itemIds = stockRows.Select(s => s.ItemId).Distinct().ToList();
                var itemsById = itemIds.Count > 0
                    ? await _dbContext.Items
                        .AsNoTracking()
                        .Where(i => itemIds.Contains(i.Id) && !i.IsDeleted)
                        .ToDictionaryAsync(i => i.Id, cancellationToken)
                    : new Dictionary<Guid, Warehouse3PL.Domain.Entities.Catalog.Item>();

                var stockByLocation = stockRows
                    .GroupBy(s => s.LocationId)
                    .ToDictionary(g => g.Key, g => g.ToList());

                var existingRecords = await _dbContext.DailyLocationSpaceUtilizationRecords
                    .Where(r => r.FacilityId == facilityId && r.SnapshotDateUtc == snapshotDateUtc)
                    .ToListAsync(cancellationToken);

                if (existingRecords.Count > 0)
                {
                    _dbContext.DailyLocationSpaceUtilizationRecords.RemoveRange(existingRecords);
                }

                var newRecords = new List<DailyLocationSpaceUtilizationRecord>(locations.Count);

                foreach (var loc in locations)
                {
                    bool hasLocDims = loc.LengthCm.HasValue && loc.LengthCm.Value > 0m &&
                                      loc.WidthCm.HasValue && loc.WidthCm.Value > 0m &&
                                      loc.HeightCm.HasValue && loc.HeightCm.Value > 0m;
                    decimal physicalCbm = hasLocDims
                        ? Math.Round((loc.LengthCm!.Value * loc.WidthCm!.Value * loc.HeightCm!.Value) / 1_000_000m, 4)
                        : (loc.MaxVolumeCm3.HasValue && loc.MaxVolumeCm3.Value > 0m ? Math.Round(loc.MaxVolumeCm3.Value / 1_000_000m, 4) : 0m);

                    bool missingLocDims = physicalCbm <= 0m;
                    decimal usableFactor = 0.85m;
                    decimal maxWeightKg = loc.MaxWeightKg ?? 0m;
                    int physicalPallets = loc.LocationType == LocationType.BulkFloor || loc.LocationType == LocationType.Bin || loc.LocationType == LocationType.Rack ? 1 : 0;
                    int usablePallets = (loc.IsLocked || loc.IsDamaged || !loc.IsActive) ? 0 : physicalPallets;
                    bool isBlocked = !loc.IsActive || loc.IsLocked || loc.IsDamaged;
                    string? blockReason = !loc.IsActive ? "LocationInactive" : loc.IsDamaged ? "LocationDamaged" : loc.IsLocked ? "LocationLocked" : null;

                    var locStocks = stockByLocation.TryGetValue(loc.Id, out var list) ? list : [];
                    decimal occupiedCbm = 0m;
                    decimal occupiedWeight = 0m;
                    decimal unitsAvail = 0m, unitsAlloc = 0m, unitsRes = 0m, unitsQuar = 0m, unitsDmg = 0m, unitsHold = 0m;
                    decimal cbmAvail = 0m, cbmAlloc = 0m, cbmRes = 0m, cbmQuar = 0m, cbmDmg = 0m, cbmHold = 0m;
                    bool missingItemDims = false;
                    var distinctItems = new HashSet<Guid>();

                    foreach (var s in locStocks)
                    {
                        distinctItems.Add(s.ItemId);
                        itemsById.TryGetValue(s.ItemId, out var item);

                        decimal itemUnitCbm = 0m;
                        if (item != null)
                        {
                            if (item.LengthCm > 0m && item.WidthCm > 0m && item.HeightCm > 0m)
                                itemUnitCbm = (item.LengthCm * item.WidthCm * item.HeightCm) / 1_000_000m;
                            else if (item.VolumeCm3 > 0m)
                                itemUnitCbm = item.VolumeCm3 / 1_000_000m;
                            else
                                missingItemDims = true;
                        }
                        else
                        {
                            missingItemDims = true;
                        }

                        decimal unitWeight = item?.WeightKg ?? 0m;
                        decimal rowTotalQty = s.QtyAvailable + s.QtyAllocated + s.QtyReserved + s.QtyQuarantined + s.QtyDamaged + s.QtyOnHold;

                        unitsAvail += s.QtyAvailable;
                        unitsAlloc += s.QtyAllocated;
                        unitsRes += s.QtyReserved;
                        unitsQuar += s.QtyQuarantined;
                        unitsDmg += s.QtyDamaged;
                        unitsHold += s.QtyOnHold;

                        cbmAvail += s.QtyAvailable * itemUnitCbm;
                        cbmAlloc += s.QtyAllocated * itemUnitCbm;
                        cbmRes += s.QtyReserved * itemUnitCbm;
                        cbmQuar += s.QtyQuarantined * itemUnitCbm;
                        cbmDmg += s.QtyDamaged * itemUnitCbm;
                        cbmHold += s.QtyOnHold * itemUnitCbm;

                        occupiedCbm += rowTotalQty * itemUnitCbm;
                        occupiedWeight += rowTotalQty * unitWeight;
                    }

                    int occupiedPallets = locStocks.Count > 0 && physicalPallets > 0 ? 1 : 0;

                    decimal usableCbm = isBlocked ? 0m : Math.Round(physicalCbm * usableFactor, 4);

                    var rec = DailyLocationSpaceUtilizationRecord.Create(
                        facilityId: facilityId,
                        locationId: loc.Id,
                        locationCode: loc.LocationCode,
                        locationType: loc.LocationType,
                        snapshotDateUtc: snapshotDateUtc,
                        usableCbm: usableCbm,
                        occupiedCbm: Math.Round(occupiedCbm, 4),
                        usablePalletPositions: usablePallets,
                        occupiedPalletPositions: occupiedPallets,
                        maxWeightKg: maxWeightKg,
                        occupiedWeightKg: Math.Round(occupiedWeight, 2),
                        zoneId: loc.ZoneId,
                        aisleCode: loc.AisleCode,
                        rackCode: loc.RackCode,
                        shelfLevel: loc.ShelfLevel,
                        binNumber: loc.BinNumber,
                        x: loc.XCoord,
                        y: loc.YCoord,
                        z: loc.ZCoord,
                        physicalCbm: physicalCbm,
                        usableCapacityFactor: usableFactor,
                        physicalPalletPositions: physicalPallets,
                        isBlocked: isBlocked,
                        blockReason: blockReason,
                        distinctSkuCount: distinctItems.Count,
                        totalUnitsStored: unitsAvail + unitsAlloc + unitsRes + unitsQuar + unitsDmg + unitsHold,
                        hasMissingDimensions: missingLocDims || missingItemDims,
                        unitsAvailable: unitsAvail,
                        unitsAllocated: unitsAlloc,
                        unitsReserved: unitsRes,
                        unitsQuarantined: unitsQuar,
                        unitsDamaged: unitsDmg,
                        unitsOnHold: unitsHold,
                        occupiedCbmAvailable: Math.Round(cbmAvail, 4),
                        occupiedCbmAllocated: Math.Round(cbmAlloc, 4),
                        occupiedCbmReserved: Math.Round(cbmRes, 4),
                        occupiedCbmQuarantined: Math.Round(cbmQuar, 4),
                        occupiedCbmDamaged: Math.Round(cbmDmg, 4),
                        occupiedCbmOnHold: Math.Round(cbmHold, 4));

                    newRecords.Add(rec);
                }

                if (newRecords.Count > 0)
                {
                    await _dbContext.DailyLocationSpaceUtilizationRecords.AddRangeAsync(newRecords, cancellationToken);
                }

                await _dbContext.SaveChangesAsync(cancellationToken);

                return new SpaceUtilizationSnapshotRefreshResultDto
                {
                    FacilityId = facilityId,
                    SnapshotDateUtc = snapshotDateUtc,
                    FacilityTimezone = facilityTimezone,
                    FacilityLocalDate = facilityLocalDate,
                    LocationsProcessed = newRecords.Count,
                    OccupiedLocationsCount = newRecords.Count(r => r.TotalUnitsStored > 0m),
                    OverCapacityLocationsCount = newRecords.Count(r => r.IsOverCapacity),
                    BlockedLocationsCount = newRecords.Count(r => r.IsBlocked),
                    MissingDimensionsLocationsCount = newRecords.Count(r => r.HasMissingDimensionsFallback),
                    UnavailableCapacityLocationsCount = newRecords.Count(r => r.UsableCubicMeters <= 0m && r.UsablePalletPositions <= 0 && r.MaxWeightKg <= 0m),
                    RefreshedAtUtc = nowUtc
                };
            }

            if (_dbContext is DbContext efCtx && efCtx.Database.IsRelational())
            {
                var strategy = efCtx.Database.CreateExecutionStrategy();
                return await strategy.ExecuteAsync(async () =>
                {
                    await using var tx = await efCtx.Database.BeginTransactionAsync(cancellationToken);
                    if (efCtx.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true)
                    {
                        var lockKey = $"p752:space:{facilityId:N}:{snapshotDateUtc:yyyyMMdd}";
                        await efCtx.Database.ExecuteSqlInterpolatedAsync(
                            $"SELECT pg_advisory_xact_lock(hashtext({lockKey}))",
                            cancellationToken);
                    }
                    var result = await ExecuteCoreAsync();
                    await tx.CommitAsync(cancellationToken);
                    return result;
                });
            }

            return await ExecuteCoreAsync();
        }
        finally
        {
            facilityLock.Release();
        }
    }

    #endregion
}
