using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Domain.Entities.Analytics;
using Warehouse3PL.Domain.Entities.Billing;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Infrastructure.Services.Analytics;

/// <summary>
/// Phase 7.5.5 (P755-F01..F06): Unified Canonical Multi-Country Profitability &amp; Cost-to-Serve Analytics Service.
/// Shared single calculation engine for BOTH live analytical queries AND persisted DailyClientProfitabilityPartitions:
/// - P755-F01: Tax-exclusive net billed operating revenue; authoritative credit-note tax breakdown (ZeroTax /
///   FullInvoiceReversal / UnresolvedTaxSplit without fabricating splits); negative net revenue preserved;
///   service-category attribution via OriginalInvoiceLine linkage or UnattributedRevenueAdjustment / UnattributedInvoiceRevenue.
/// - P755-F02: CarrierCostRecord lifecycle deduplication (preserving independent additive packages/carrier invoices,
///   cross-period actual-vs-estimated exclusion); Phase 7.5.3 workforce monetary contract (WorkerTaskExecutionLogs for
///   MixedCurrencyPartitioned preservation, ScheduledBreak exclusion, authoritative idle vs bounded ±12h EstimatedWorkerNearestTask12h).
/// - P755-F03: Policy-authoritative daily-grain shared-cost allocation (SHARED_LABOR_ACTIVITY_COUNT_V2) with compatible
///   driver units, ClientFacilityAccess ownership/revocation checks, CurrencyMaster.MinorUnits precision largest-remainder
///   conservation (zero residual), unallocated pool preservation when no valid driver exists, and client-filtered privacy.
/// - P755-F04: Truthful Partial Operational Contribution terminology and completeness states (never classifying
///   incomplete partial contribution as guaranteed accounting Profitable).
/// - P755-F05/F06: Currency-partitioned persistence with 100% live-vs-persisted parity, explicit ReportingMode +
///   FxValuationAsOfUtc, and shared PostgreSQL facility advisory locking coordinated with AnalyticsProjectionService.
/// </summary>
public class ProfitabilityAnalyticsService : IProfitabilityAnalyticsService
{
    public const string CanonicalAllocationPolicyId = "SHARED_LABOR_ACTIVITY_COUNT_V2";
    public const int CanonicalAllocationPolicyVersion = 2;
    public static readonly DateTime CanonicalAllocationPolicyEffectiveUtc = new(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private const double IdleEstimationWindowHours = 12.0;

    private static readonly string[] DefaultMissingCostCategories =
    [
        "Facility Overhead / Lease & Utilities (No GL Cost Pool)",
        "Equipment Depreciation & Capital Overhead (No GL Cost Pool)"
    ];

    private static readonly string[] DefaultExcludedNonOperatingItems =
    [
        "Collected VAT / Sales Tax (Pass-Through Liability, Excluded from Revenue)",
        "Customer Payments Received (AR Settlement, Never Counted as New Revenue)",
        "Inventory Asset Value (Balance Sheet Asset, Excluded from Incurred Operating Costs)",
        "Advisory Slotting Savings (Non-Realized Advisory Estimate, Excluded from Contribution)",
        "Scheduled Worker Breaks (LaborIdleTimeReason.ScheduledBreak, Excluded from Idle Cost)"
    ];

    private static readonly IReadOnlyDictionary<string, string> StandardMetricDefinitions = new Dictionary<string, string>
    {
        ["PartialOperationalContribution"] = "Net Billed Operating Revenue (tax-excluded) minus Authoritative Direct & Allocated Shared Operating Costs. Excludes unmodeled facility lease/depreciation; not equivalent to audited Gross, Operating, or Net Profit.",
        ["NetOperatingRevenue"] = "Posted/Issued Invoice SubtotalAmount (excluding VAT/Sales Tax, Draft, and Voided invoices) minus authoritative tax-exclusive Credit Note revenue deductions. Negative net billed revenue is preserved.",
        ["CreditNoteTaxTreatment"] = "Zero-tax original invoices deduct full credit amount; full invoice reversals deduct OriginalInvoice.SubtotalAmount and separately record OriginalInvoice.TaxAmount reversal; partial credits against taxable invoices without authoritative tax breakdown are reported as UnresolvedTaxCreditNotes rather than fabricating historical tax splits.",
        ["DirectAttributableCost"] = "Lifecycle-deduplicated authoritative buy-side CarrierCostRecords (Reconciled > Disputed > Invoiced > ActualConfirmed) plus deduplicated adjustments, preserving independent additive packages/carrier invoices.",
        ["AllocatedSharedCost"] = "Authoritative facility workforce task wages (from WorkerTaskExecutionLogs preserving MixedCurrencyPartitioned worker-days) and authoritative non-break idle wages allocated daily by policy SHARED_LABOR_ACTIVITY_COUNT_V2 with exact currency minor-unit conservation.",
        ["SeparatelyTrackedEstimatedCost"] = "Estimated-only uninvoiced carrier quotes (when no authoritative carrier cost exists in any period) and bounded ±12h EstimatedWorkerNearestTask12h non-break idle estimates. Disclosed separately and NEVER folded into Authoritative Operational Contribution.",
        ["ReportingMode"] = "CurrentStatePeriodWithFxValuationAsOf: evaluates current authoritative records in [StartDateUtc, EndDateUtc]; FxValuationAsOfUtc governs effective-dated VerifiedApproved FX conversion only."
    };

    private readonly IApplicationDbContext _dbContext;

    public ProfitabilityAnalyticsService(IApplicationDbContext dbContext)
    {
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
    }

    public async Task<ProfitabilityOverviewDto> GetProfitabilityOverviewAsync(
        DateTime startDateUtc,
        DateTime endDateUtc,
        Guid? facilityId = null,
        Guid? clientId = null,
        string? requestedReportingCurrency = null,
        DateTime? asOfUtc = null,
        CancellationToken cancellationToken = default)
    {
        var (start, end, endExclusive) = NormalizeAndValidateWindow(startDateUtc, endDateUtc);
        var nowUtc = DateTime.UtcNow;
        var fxValuationAsOf = asOfUtc.HasValue
            ? DateTime.SpecifyKind(asOfUtc.Value, DateTimeKind.Utc)
            : endExclusive.AddTicks(-1);

        var activeCurrencies = await LoadActiveCurrenciesWithMinorUnitsAsync(cancellationToken);

        string? targetReportingCurrency = null;
        if (!string.IsNullOrWhiteSpace(requestedReportingCurrency))
        {
            targetReportingCurrency = requestedReportingCurrency.Trim().ToUpperInvariant();
            if (!IsValidActiveCurrency(targetReportingCurrency, activeCurrencies))
                throw new ValidationException("ReportingCurrency", $"Requested reporting currency '{requestedReportingCurrency}' is not an active CurrencyMaster code.");
        }

        var (facilityTz, facilityLocalDate, countryCode, facilityReportingCurrency) =
            await LoadFacilityMetadataAsync(facilityId, nowUtc, activeCurrencies, cancellationToken);

        var ledger = await ComputeCanonicalLedgerAsync(start, endExclusive, facilityId, clientId, activeCurrencies, nowUtc, cancellationToken);

        var partitions = new List<ProfitabilityCurrencyPartitionDto>();
        foreach (var curr in ledger.Currencies.OrderBy(c => c, StringComparer.OrdinalIgnoreCase))
        {
            var minorUnits = activeCurrencies.GetValueOrDefault(curr, 2);
            var rev = ledger.CurrencyRevenue.GetValueOrDefault(curr) ?? new CurrencyRevenueBucket();
            var cost = ledger.CurrencyCosts.GetValueOrDefault(curr) ?? new CurrencyCostBucket();

            var hasRev = rev.HasRevenueEvidence;
            decimal? opRev = hasRev ? RoundCurrency(rev.NetOperatingRevenue, minorUnits) : null;
            decimal? unbilledRev = rev.UnbilledRatedActivityCount > 0 ? RoundCurrency(rev.UnbilledRatedActivityRevenue, minorUnits) : null;
            decimal? credits = rev.CreditNoteCount > 0 ? RoundCurrency(rev.CreditNotesRevenueDeducted, minorUnits) : null;
            decimal? creditsTaxRev = rev.CreditNotesTaxReversed > 0m ? RoundCurrency(rev.CreditNotesTaxReversed, minorUnits) : null;
            decimal? unresolvedCnAmt = rev.UnresolvedTaxCreditNotesCount > 0 ? RoundCurrency(rev.UnresolvedTaxCreditNotesAmount, minorUnits) : null;
            decimal? taxExcl = rev.IssuedInvoiceCount > 0 ? RoundCurrency(rev.TaxCollectedExcluded, minorUnits) : null;

            var hasDirect = cost.DirectTransportCount > 0;
            var hasAllocated = cost.AllocatedLaborCount > 0 || cost.AllocatedIdleCount > 0;
            var hasUnallocated = cost.UnallocatedSharedCost > 0m;
            var hasAnyAuthCost = hasDirect || hasAllocated;

            decimal? directTransport = hasDirect ? RoundCurrency(cost.DirectTransportationCost, minorUnits) : null;
            decimal? directTotal = directTransport;
            decimal? allocShared = hasAllocated ? RoundCurrency(cost.AllocatedSharedCost, minorUnits) : null;
            decimal? unallocShared = hasUnallocated ? RoundCurrency(cost.UnallocatedSharedCost, minorUnits) : null;
            decimal? totalAuthCost = hasAnyAuthCost
                ? RoundCurrency(cost.DirectTransportationCost + cost.AllocatedSharedCost, minorUnits)
                : null;

            var hasEstIdle = cost.EstimatedIdleCount > 0;
            var hasEstFreight = cost.EstimatedFreightCount > 0;
            decimal? estIdle = hasEstIdle ? RoundCurrency(cost.EstimatedIdleLaborCost, minorUnits) : null;
            decimal? estFreight = hasEstFreight ? RoundCurrency(cost.EstimatedUninvoicedFreightCost, minorUnits) : null;
            decimal? totalEst = (hasEstIdle || hasEstFreight)
                ? RoundCurrency(cost.EstimatedIdleLaborCost + cost.EstimatedUninvoicedFreightCost, minorUnits)
                : null;

            var (completeness, authContribution, partialMarginPct, costToServeRatio, estAdjContribution, estAdjMarginPct) =
                EvaluateContributionCompleteness(hasRev, opRev, hasAnyAuthCost, totalAuthCost, totalEst, minorUnits);

            // Optional VerifiedApproved FX conversion governed strictly by fxValuationAsOf
            string fxStatus = "NotRequested";
            string? convCurr = null;
            decimal? convRev = null;
            decimal? convCost = null;
            decimal? convContrib = null;
            decimal? fxRate = null;
            DateTime? fxEff = null;
            string? fxSrc = null;
            string? fxProv = null;

            if (!string.IsNullOrWhiteSpace(targetReportingCurrency))
            {
                var targetMinorUnits = activeCurrencies.GetValueOrDefault(targetReportingCurrency, 2);
                convCurr = targetReportingCurrency;
                if (string.Equals(curr, targetReportingCurrency, StringComparison.OrdinalIgnoreCase))
                {
                    fxStatus = "SameCurrency";
                    convRev = opRev;
                    convCost = totalAuthCost;
                    convContrib = authContribution;
                    fxRate = 1.0m;
                    fxEff = fxValuationAsOf;
                    fxSrc = "SameCurrencyIdentity";
                    fxProv = "SameCurrencyIdentity";
                }
                else
                {
                    var (rate, effDate, src, prov) = await WorkforceScheduleContextResolver.TryResolveApprovedFxRateAsync(
                        _dbContext, curr, targetReportingCurrency, fxValuationAsOf, cancellationToken);
                    if (rate.HasValue)
                    {
                        fxStatus = "ConvertedApprovedFx";
                        fxRate = rate.Value;
                        fxEff = effDate;
                        fxSrc = src;
                        fxProv = prov;
                        convRev = opRev.HasValue ? RoundCurrency(opRev.Value * rate.Value, targetMinorUnits) : null;
                        convCost = totalAuthCost.HasValue ? RoundCurrency(totalAuthCost.Value * rate.Value, targetMinorUnits) : null;
                        convContrib = authContribution.HasValue ? RoundCurrency(authContribution.Value * rate.Value, targetMinorUnits) : null;
                    }
                    else
                    {
                        fxStatus = "FxUnavailable";
                        fxProv = $"UnavailableApprovedFxRate:{curr}->{targetReportingCurrency}";
                    }
                }
            }

            partitions.Add(new ProfitabilityCurrencyPartitionDto
            {
                CurrencyCode = curr,
                CurrencyMinorUnits = minorUnits,
                ClientCount = ledger.ClientRows.Count(r => string.Equals(r.CurrencyCode, curr, StringComparison.OrdinalIgnoreCase)),
                InvoiceCount = rev.IssuedInvoiceCount,
                HasRevenueEvidence = hasRev,
                HasAuthoritativeCostEvidence = hasAnyAuthCost,
                OperatingRevenue = opRev,
                UnbilledRatedRevenue = unbilledRev,
                CreditNotesApplied = credits,
                CreditNotesTaxReversed = creditsTaxRev,
                UnresolvedTaxCreditNotesCount = rev.UnresolvedTaxCreditNotesCount,
                UnresolvedTaxCreditNotesAmount = unresolvedCnAmt,
                TaxCollectedExcluded = taxExcl,
                DirectAttributableCost = directTotal,
                DirectTransportationCost = directTransport,
                DirectLaborCost = null,
                AllocatedSharedCost = allocShared,
                UnallocatedSharedCost = unallocShared,
                TotalAuthoritativeCost = totalAuthCost,
                SeparatelyTrackedEstimatedCost = totalEst,
                EstimatedIdleLaborCost = estIdle,
                EstimatedUninvoicedFreightCost = estFreight,
                AuthoritativeContribution = authContribution,
                AuthoritativeContributionMarginPercent = null, // Withheld because facility overhead/depreciation is unmodeled
                PartialContributionMarginPercent = partialMarginPct,
                EstimatedAdjustedContribution = estAdjContribution,
                EstimatedAdjustedMarginPercent = estAdjMarginPct,
                CostToServeRatioPercent = costToServeRatio,
                CompletenessStatus = completeness,
                FxStatus = fxStatus,
                ConvertedReportingCurrencyCode = convCurr,
                ConvertedOperatingRevenue = convRev,
                ConvertedAuthoritativeCost = convCost,
                ConvertedAuthoritativeContribution = convContrib,
                AppliedFxRate = fxRate,
                FxRateEffectiveDateUtc = fxEff,
                FxRateSource = fxSrc,
                FxRateProvenance = fxProv
            });
        }

        // P755-F04: Never classify partial operational contribution as guaranteed accounting Profitable!
        var partialPosCount = ledger.ClientRows.Count(c => c.SegmentClassification == "PartialPositiveContribution");
        var partialNegCount = ledger.ClientRows.Count(c => c.SegmentClassification == "PartialNegativeContribution");
        var incompleteCount = ledger.ClientRows.Count(c => c.SegmentClassification == "Incomplete");
        var totalSegments = ledger.ClientRows.Count;
        var withRevCount = ledger.ClientRows.Count(c => c.HasRevenueEvidence);
        var withCostCount = ledger.ClientRows.Count(c => c.HasAuthoritativeCostEvidence);

        var revCoverage = totalSegments > 0 ? Math.Round((decimal)withRevCount / totalSegments * 100m, 2, MidpointRounding.AwayFromZero) : 0m;
        var costCoverage = totalSegments > 0 ? Math.Round((decimal)withCostCount / totalSegments * 100m, 2, MidpointRounding.AwayFromZero) : 0m;

        var overallCompleteness = partitions.Count == 0
            ? "NoData"
            : partitions.All(p => p.CompletenessStatus == "IncompleteNoCostEvidence")
                ? "IncompleteNoCostEvidence"
                : partitions.All(p => p.CompletenessStatus == "MissingRevenue")
                    ? "MissingRevenue"
                    : partitions.All(p => p.CompletenessStatus == "ExplicitZeroRevenue")
                        ? "ExplicitZeroRevenue"
                        : partitions.All(p => p.CompletenessStatus == "NegativeNetRevenue")
                            ? "NegativeNetRevenue"
                            : partitions.All(p => p.CompletenessStatus == "EstimatedOnly")
                                ? "EstimatedOnly"
                                : "PartialContribution";

        return new ProfitabilityOverviewDto
        {
            FacilityId = facilityId,
            ClientId = clientId,
            FacilityTimezone = facilityTz,
            FacilityLocalDate = facilityLocalDate,
            CountryCode = countryCode,
            ReportingCurrencyCode = facilityReportingCurrency,
            RequestedReportingCurrency = targetReportingCurrency,
            StartDateUtc = start,
            EndDateUtc = end,
            AsOfUtc = fxValuationAsOf,
            FxValuationAsOfUtc = fxValuationAsOf,
            ReportingMode = "CurrentStatePeriodWithFxValuationAsOf",
            CalculatedAtUtc = nowUtc,
            DataFreshnessStatus = "Fresh",
            MetricLabel = "Partial Operational Contribution",
            RevenueRecognitionBasis = "NetBilledOperatingRevenue_TaxExcluded",
            ValuationCompletenessStatus = overallCompleteness,
            IsMonetaryDataAvailable = partitions.Count > 0,
            IsMixedCurrency = partitions.Count > 1,
            RevenueCoveragePercent = revCoverage,
            CostCoveragePercent = costCoverage,
            MissingCostCategories = DefaultMissingCostCategories,
            ExcludedNonOperatingItems = DefaultExcludedNonOperatingItems,
            ActiveClientsEvaluated = ledger.ClientRows.Select(c => c.ClientId).Distinct().Count(),
            ProfitableClientSegmentsCount = 0, // Explicitly 0 until full facility overhead/depreciation GL is modeled
            LossMakingClientSegmentsCount = partialNegCount,
            PartialPositiveClientSegmentsCount = partialPosCount,
            PartialNegativeClientSegmentsCount = partialNegCount,
            IncompleteClientSegmentsCount = incompleteCount,
            CurrencyPartitions = partitions,
            DailyTrends = ledger.DailyTrends,
            MetricDefinitions = StandardMetricDefinitions
        };
    }

    public async Task<ClientServiceProfitabilityDto> GetClientServiceProfitabilityAsync(
        DateTime startDateUtc,
        DateTime endDateUtc,
        Guid? facilityId = null,
        Guid? clientId = null,
        CancellationToken cancellationToken = default)
    {
        var (start, end, endExclusive) = NormalizeAndValidateWindow(startDateUtc, endDateUtc);
        var activeCurrencies = await LoadActiveCurrenciesWithMinorUnitsAsync(cancellationToken);
        var ledger = await ComputeCanonicalLedgerAsync(start, endExclusive, facilityId, clientId, activeCurrencies, DateTime.UtcNow, cancellationToken);

        var groups = ledger.ClientRows
            .GroupBy(r => r.CurrencyCode, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var ranked = g
                    .OrderByDescending(c => c.AuthoritativeContribution.HasValue ? 1 : 0)
                    .ThenByDescending(c => c.AuthoritativeContribution ?? decimal.MinValue)
                    .ThenByDescending(c => c.OperatingRevenue ?? decimal.MinValue)
                    .ThenBy(c => c.ClientCode, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(c => c.ClientId)
                    .Select((c, idx) => c with { RankWithinCurrency = idx + 1 })
                    .ToList();

                return new ClientProfitabilityCurrencyGroupDto
                {
                    CurrencyCode = g.Key.ToUpperInvariant(),
                    ClientCount = ranked.Count,
                    Clients = ranked
                };
            })
            .ToList();

        return new ClientServiceProfitabilityDto
        {
            FacilityId = facilityId,
            ClientId = clientId,
            StartDateUtc = start,
            EndDateUtc = end,
            CalculatedAtUtc = DateTime.UtcNow,
            IsMixedCurrency = groups.Count > 1,
            CurrencyGroups = groups,
            ServiceBreakdowns = ledger.ServiceBreakdowns
        };
    }

    public async Task<CostToServeAnalysisDto> GetCostToServeAnalysisAsync(
        DateTime startDateUtc,
        DateTime endDateUtc,
        Guid? facilityId = null,
        Guid? clientId = null,
        CancellationToken cancellationToken = default)
    {
        var (start, end, endExclusive) = NormalizeAndValidateWindow(startDateUtc, endDateUtc);
        var activeCurrencies = await LoadActiveCurrenciesWithMinorUnitsAsync(cancellationToken);
        var ledger = await ComputeCanonicalLedgerAsync(start, endExclusive, facilityId, clientId, activeCurrencies, DateTime.UtcNow, cancellationToken);

        var components = new List<CostDriverComponentDto>();

        foreach (var curr in ledger.Currencies.OrderBy(c => c, StringComparer.OrdinalIgnoreCase))
        {
            var minorUnits = activeCurrencies.GetValueOrDefault(curr, 2);
            var cost = ledger.CurrencyCosts.GetValueOrDefault(curr) ?? new CurrencyCostBucket();
            if (cost.DirectTransportCount > 0)
            {
                components.Add(new CostDriverComponentDto
                {
                    ActivityCategory = "Transportation",
                    CostType = "DirectAttributable",
                    ValuationBasis = "Authoritative",
                    CurrencyCode = curr,
                    Amount = RoundCurrency(cost.DirectTransportationCost, minorUnits),
                    RecordCount = cost.DirectTransportCount,
                    SourceEvidence = "CarrierCostRecords (Lifecycle-deduplicated Reconciled > Disputed > Invoiced > ActualConfirmed + adjustments)"
                });
            }

            if (cost.AllocatedLaborCount > 0 || cost.UnallocatedLaborCost > 0m)
            {
                components.Add(new CostDriverComponentDto
                {
                    ActivityCategory = "Handling & Warehouse Labor",
                    CostType = "AllocatedShared",
                    ValuationBasis = "Authoritative",
                    CurrencyCode = curr,
                    Amount = RoundCurrency(cost.AllocatedLaborCost + cost.UnallocatedLaborCost, minorUnits),
                    RecordCount = cost.AllocatedLaborCount,
                    SourceEvidence = "WorkerTaskExecutionLogs (Phase 7.5.3 authoritative wages preserving MixedCurrencyPartitioned worker-days; daily-grain policy SHARED_LABOR_ACTIVITY_COUNT_V2)"
                });
            }

            if (cost.AllocatedIdleCount > 0 || cost.UnallocatedIdleCost > 0m)
            {
                components.Add(new CostDriverComponentDto
                {
                    ActivityCategory = "WorkforceIdle",
                    CostType = "AllocatedShared",
                    ValuationBasis = "Authoritative",
                    CurrencyCode = curr,
                    Amount = RoundCurrency(cost.AllocatedIdleCost + cost.UnallocatedIdleCost, minorUnits),
                    RecordCount = cost.AllocatedIdleCount,
                    SourceEvidence = "WorkerIdleIntervalRecords (Authoritative interval-time wages; ScheduledBreak excluded)"
                });
            }

            if (cost.EstimatedFreightCount > 0)
            {
                components.Add(new CostDriverComponentDto
                {
                    ActivityCategory = "Transportation (Uninvoiced Estimates)",
                    CostType = "Estimated",
                    ValuationBasis = "Estimated",
                    CurrencyCode = curr,
                    Amount = RoundCurrency(cost.EstimatedUninvoicedFreightCost, minorUnits),
                    RecordCount = cost.EstimatedFreightCount,
                    SourceEvidence = "CarrierCostRecords (Estimated only for shipments with zero authoritative cost in any period; excluded from Authoritative Contribution)"
                });
            }

            if (cost.EstimatedIdleCount > 0)
            {
                components.Add(new CostDriverComponentDto
                {
                    ActivityCategory = "WorkforceIdle (EstimatedWorkerNearestTask12h)",
                    CostType = "Estimated",
                    ValuationBasis = "Estimated",
                    CurrencyCode = curr,
                    Amount = RoundCurrency(cost.EstimatedIdleLaborCost, minorUnits),
                    RecordCount = cost.EstimatedIdleCount,
                    SourceEvidence = "WorkerIdleIntervalRecords (Phase 7.5.3 bounded ±12h nearest-task estimate; ScheduledBreak and ambiguous/unpriced intervals excluded; never folded into Authoritative Contribution)"
                });
            }
        }

        components.Add(new CostDriverComponentDto
        {
            ActivityCategory = "FacilityOverhead",
            CostType = "Unavailable",
            ValuationBasis = "Unavailable",
            CurrencyCode = null,
            Amount = null,
            RecordCount = 0,
            SourceEvidence = "Facility lease, utilities, and fixed rent overhead are not yet captured in an operational GL cost ledger."
        });

        components.Add(new CostDriverComponentDto
        {
            ActivityCategory = "Storage & Equipment Depreciation",
            CostType = "Unavailable",
            ValuationBasis = "Unavailable",
            CurrencyCode = null,
            Amount = null,
            RecordCount = 0,
            SourceEvidence = "Warehouse racking, MHE depreciation, and capital overhead are unavailable; storage revenue is reported without fabricated overhead deductions."
        });

        return new CostToServeAnalysisDto
        {
            FacilityId = facilityId,
            ClientId = clientId,
            StartDateUtc = start,
            EndDateUtc = end,
            CalculatedAtUtc = DateTime.UtcNow,
            CostComponents = components,
            AllocationPools = ledger.AllocationPools,
            ExcludedNonCostNotes = DefaultExcludedNonOperatingItems
        };
    }

    public async Task<ProfitabilityReconciliationDto> GetProfitabilityReconciliationAsync(
        DateTime startDateUtc,
        DateTime endDateUtc,
        Guid? facilityId = null,
        Guid? clientId = null,
        CancellationToken cancellationToken = default)
    {
        var (start, end, endExclusive) = NormalizeAndValidateWindow(startDateUtc, endDateUtc);
        var activeCurrencies = await LoadActiveCurrenciesWithMinorUnitsAsync(cancellationToken);
        var ledger = await ComputeCanonicalLedgerAsync(start, endExclusive, facilityId, clientId, activeCurrencies, DateTime.UtcNow, cancellationToken);

        var rows = ledger.Currencies
            .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
            .Select(curr =>
            {
                var minorUnits = activeCurrencies.GetValueOrDefault(curr, 2);
                var r = ledger.CurrencyRevenue.GetValueOrDefault(curr) ?? new CurrencyRevenueBucket();
                return new RevenueReconciliationCurrencyRowDto
                {
                    CurrencyCode = curr,
                    IssuedInvoiceCount = r.IssuedInvoiceCount,
                    DraftInvoiceCount = r.DraftInvoiceCount,
                    VoidedInvoiceCount = r.VoidedInvoiceCount,
                    CreditNoteCount = r.CreditNoteCount,
                    UnresolvedTaxCreditNotesCount = r.UnresolvedTaxCreditNotesCount,
                    UnbilledRatedActivityCount = r.UnbilledRatedActivityCount,
                    InvoicedActivityExcludedFromUnbilledCount = r.InvoicedActivityExcludedFromUnbilledCount,
                    PostedInvoiceSubtotalRevenue = RoundCurrency(r.PostedInvoiceSubtotal, minorUnits),
                    CreditNotesDeducted = RoundCurrency(r.CreditNotesRevenueDeducted, minorUnits),
                    CreditNotesTaxReversed = RoundCurrency(r.CreditNotesTaxReversed, minorUnits),
                    UnresolvedTaxCreditNotesAmount = RoundCurrency(r.UnresolvedTaxCreditNotesAmount, minorUnits),
                    NetOperatingRevenue = RoundCurrency(r.NetOperatingRevenue, minorUnits),
                    TaxCollectedExcluded = RoundCurrency(r.TaxCollectedExcluded, minorUnits),
                    GrossInvoicedTotalWithTax = RoundCurrency(r.GrossInvoicedTotalWithTax, minorUnits),
                    UnbilledRatedActivityRevenue = RoundCurrency(r.UnbilledRatedActivityRevenue, minorUnits),
                    DraftInvoiceSubtotalExcluded = RoundCurrency(r.DraftInvoiceSubtotalExcluded, minorUnits),
                    VoidedInvoiceSubtotalExcluded = RoundCurrency(r.VoidedInvoiceSubtotalExcluded, minorUnits),
                    DisputedInvoiceSubtotal = RoundCurrency(r.DisputedInvoiceSubtotal, minorUnits),
                    PaymentsReceivedNotNewRevenue = RoundCurrency(r.PaymentsReceivedNotNewRevenue, minorUnits),
                    OutstandingReceivablesBalance = RoundCurrency(r.OutstandingReceivablesBalance, minorUnits)
                };
            })
            .ToList();

        return new ProfitabilityReconciliationDto
        {
            FacilityId = facilityId,
            ClientId = clientId,
            StartDateUtc = start,
            EndDateUtc = end,
            CalculatedAtUtc = DateTime.UtcNow,
            RevenueRecognitionBasis = "NetBilledOperatingRevenue_TaxExcluded",
            CurrencyReconciliations = rows,
            CoverageMatrix = ledger.CoverageMatrix
        };
    }

    public async Task<ProfitabilityRecalculationResultDto> RecalculateProfitabilityAsync(
        Guid facilityId,
        DateTime startDateUtc,
        DateTime endDateUtc,
        CancellationToken cancellationToken = default)
    {
        if (facilityId == Guid.Empty)
            throw new ValidationException("FacilityId", "A valid FacilityId is required for scoped profitability recalculation.");

        var (start, end, endExclusive) = NormalizeAndValidateWindow(startDateUtc, endDateUtc);
        if (end > DateTime.UtcNow.Date)
            throw new ValidationException("EndDateUtc", "Cannot recalculate profitability analytics for future UTC dates.");

        var nowUtc = DateTime.UtcNow;

        async Task<ProfitabilityRecalculationResultDto> ExecuteCoreAsync()
        {
            var activeCurrencies = await LoadActiveCurrenciesWithMinorUnitsAsync(cancellationToken);

            // P755-F05: Run the EXACT SAME canonical engine as live queries — zero divergent financial logic!
            var ledger = await ComputeCanonicalLedgerAsync(start, endExclusive, facilityId, clientId: null, activeCurrencies, nowUtc, cancellationToken);

            // 1. Replace currency-partitioned persisted projections strictly for this facility & date window
            var existingPartitions = await _dbContext.DailyClientProfitabilityPartitions
                .Where(p => p.FacilityId == facilityId &&
                            p.DateUtc >= start &&
                            p.DateUtc < endExclusive &&
                            p.AllocationPolicyIdentity == CanonicalAllocationPolicyId)
                .ToListAsync(cancellationToken);

            if (existingPartitions.Count > 0)
            {
                _dbContext.DailyClientProfitabilityPartitions.RemoveRange(existingPartitions);
            }

            foreach (var part in ledger.PersistedDailyPartitions)
            {
                _dbContext.DailyClientProfitabilityPartitions.Add(part);
            }

            // 2. Synchronize backward-compatible legacy DailyClientProfitabilitySummaries strictly for this facility & window
            //    (preserves ControlTower / legacy consumers; NEVER clamps negative net billed revenue to 0!)
            var existingLegacy = await _dbContext.DailyClientProfitabilitySummaries
                .Where(d => d.FacilityId == facilityId &&
                            d.TimeGrain == TimeGrain.Daily &&
                            d.DateUtc >= start &&
                            d.DateUtc < endExclusive)
                .ToListAsync(cancellationToken);

            if (existingLegacy.Count > 0)
            {
                _dbContext.DailyClientProfitabilitySummaries.RemoveRange(existingLegacy);
            }

            var legacyBuilt = 0;
            foreach (var group in ledger.PersistedDailyPartitions
                .GroupBy(p => (p.ClientId, p.DateUtc))
                .OrderBy(g => g.Key.DateUtc)
                .ThenBy(g => g.Key.ClientId))
            {
                // P755-F05-R01: NEVER select an arbitrary representative currency by raw monetary magnitude
                // (Math.Abs(Rev) + Cost) when multiple currencies exist on the same client/facility/day!
                // Full multi-currency fidelity lives in DailyClientProfitabilityPartitions.
                // Legacy DailyClientProfitabilitySummary only mirrors unambiguous single-currency client-days.
                var currencyGroup = group.ToList();
                if (currencyGroup.Count != 1)
                    continue;

                var rep = currencyGroup[0];
                var legacy = DailyClientProfitabilitySummary.Create(rep.ClientId, rep.DateUtc, TimeGrain.Daily, facilityId, rep.CurrencyCode);
                legacy.InvoicesIssuedCount = rep.IssuedInvoiceCount;
                legacy.TotalInvoicedAmount = rep.PostedInvoiceSubtotal + rep.TaxCollectedExcluded;
                legacy.TotalTaxAmount = rep.TaxCollectedExcluded;
                legacy.PaymentsCollectedAmount = rep.PaymentsReceivedNotNewRevenue;
                legacy.CreditsAppliedAmount = rep.CreditNotesRevenueDeducted;
                legacy.OutstandingArBalance = rep.OutstandingReceivablesBalance;
                legacy.BilledStorageRevenue = rep.StorageRevenue;
                legacy.BilledHandlingRevenue = rep.HandlingRevenue;
                legacy.BilledFreightRevenue = rep.FreightRevenue;
                legacy.BilledVasRevenue = rep.VasRevenue;
                legacy.TotalBilledRevenue = rep.NetOperatingRevenue; // Preserves negative net revenue!
                legacy.CarrierFreightCost = rep.DirectTransportationCost;
                legacy.DirectLaborEstimatedCost = rep.AllocatedAuthoritativeLaborCost + rep.AllocatedAuthoritativeIdleCost;
                legacy.NetFreightMargin = rep.FreightRevenue - rep.DirectTransportationCost;
                legacy.FreightMarginPercent = rep.FreightRevenue > 0m
                    ? Math.Round(legacy.NetFreightMargin / rep.FreightRevenue * 100m, 2, MidpointRounding.AwayFromZero)
                    : 0m;
                // Do NOT fabricate numerical margin when canonical AuthoritativeContribution is unavailable (null)
                legacy.NetCommercialMargin = rep.AuthoritativeContribution ?? 0m;
                legacy.CommercialMarginPercent = rep.AuthoritativeContribution.HasValue
                    ? (rep.PartialContributionMarginPercent ?? 0m)
                    : 0m;

                _dbContext.DailyClientProfitabilitySummaries.Add(legacy);
                legacyBuilt++;
            }

            await _dbContext.SaveChangesAsync(cancellationToken);

            return new ProfitabilityRecalculationResultDto
            {
                FacilityId = facilityId,
                StartDateUtc = start,
                EndDateUtc = end,
                CalculatedAtUtc = nowUtc,
                AllocationPolicyIdentity = CanonicalAllocationPolicyId,
                AllocationPolicyVersion = CanonicalAllocationPolicyVersion,
                InvoicesEvaluated = ledger.TotalInvoicesEvaluated,
                CreditNotesEvaluated = ledger.TotalCreditNotesEvaluated,
                CarrierCostRecordsEvaluated = ledger.TotalCarrierCostsEvaluated,
                WorkforceSummariesEvaluated = ledger.TotalWorkforceRecordsEvaluated,
                DailySummariesRebuilt = legacyBuilt,
                CurrencyPartitionsRebuilt = ledger.PersistedDailyPartitions.Count,
                Status = "Completed"
            };
        }

        if (_dbContext is DbContext efDb && efDb.Database.IsNpgsql())
        {
            var strategy = efDb.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(async () =>
            {
                await using var tx = await efDb.Database.BeginTransactionAsync(cancellationToken);
                // P755-F06: Shared facility advisory lock coordinated with AnalyticsProjectionService!
                var lockKey = $"profitability_proj:{facilityId:N}";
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

    // ═══════════════════════════════════════════════════════════════════════════
    // Single Canonical Profitability Calculation Engine (P755-F01..F06)
    // ═══════════════════════════════════════════════════════════════════════════

    private sealed class CurrencyRevenueBucket
    {
        public bool HasRevenueEvidence => IssuedInvoiceCount > 0 || CreditNoteCount > 0;
        public int IssuedInvoiceCount;
        public int DraftInvoiceCount;
        public int VoidedInvoiceCount;
        public int CreditNoteCount;
        public int UnresolvedTaxCreditNotesCount;
        public int UnbilledRatedActivityCount;
        public int InvoicedActivityExcludedFromUnbilledCount;
        public decimal PostedInvoiceSubtotal;
        public decimal CreditNotesRevenueDeducted;
        public decimal CreditNotesTaxReversed;
        public decimal UnresolvedTaxCreditNotesAmount;
        public decimal NetOperatingRevenue => PostedInvoiceSubtotal - CreditNotesRevenueDeducted;
        public decimal TaxCollectedExcluded;
        public decimal GrossInvoicedTotalWithTax;
        public decimal UnbilledRatedActivityRevenue;
        public decimal DraftInvoiceSubtotalExcluded;
        public decimal VoidedInvoiceSubtotalExcluded;
        public decimal DisputedInvoiceSubtotal;
        public decimal PaymentsReceivedNotNewRevenue;
        public decimal OutstandingReceivablesBalance;
    }

    private sealed class CurrencyCostBucket
    {
        public int DirectTransportCount;
        public decimal DirectTransportationCost;
        public int AllocatedLaborCount;
        public decimal AllocatedLaborCost;
        public decimal UnallocatedLaborCost;
        public int AllocatedIdleCount;
        public decimal AllocatedIdleCost;
        public decimal UnallocatedIdleCost;
        public decimal AllocatedSharedCost => AllocatedLaborCost + AllocatedIdleCost;
        public decimal UnallocatedSharedCost => UnallocatedLaborCost + UnallocatedIdleCost;
        public int EstimatedFreightCount;
        public decimal EstimatedUninvoicedFreightCost;
        public int EstimatedIdleCount;
        public decimal EstimatedIdleLaborCost;
    }

    private sealed class DailyClientCurrencyAccumulator
    {
        public Guid ClientId;
        public Guid FacilityId;
        public DateTime DateUtc;
        public string CurrencyCode = string.Empty;
        public int IssuedInvoiceCount;
        public int CreditNoteCount;
        public int UnresolvedTaxCreditNotesCount;
        public decimal PostedInvoiceSubtotal;
        public decimal CreditNotesRevenueDeducted;
        public decimal CreditNotesTaxReversed;
        public decimal UnresolvedTaxCreditNotesAmount;
        public decimal TaxCollectedExcluded;
        public decimal UnbilledRatedRevenue;
        public decimal DraftInvoiceSubtotalExcluded;
        public decimal VoidedInvoiceSubtotalExcluded;
        public decimal DisputedInvoiceSubtotal;
        public decimal PaymentsReceivedNotNewRevenue;
        public decimal OutstandingReceivablesBalance;
        public decimal StorageRevenue;
        public decimal HandlingRevenue;
        public decimal FreightRevenue;
        public decimal VasRevenue;
        public decimal UnattributedInvoiceRevenue;
        public decimal UnattributedRevenueAdjustment;
        public bool HasDirectCost;
        public decimal DirectTransportationCost;
        public bool HasAllocatedLabor;
        public decimal AllocatedAuthoritativeLaborCost;
        public bool HasAllocatedIdle;
        public decimal AllocatedAuthoritativeIdleCost;
        public bool HasEstimatedFreight;
        public decimal EstimatedUninvoicedFreightCost;
        public bool HasEstimatedIdle;
        public decimal EstimatedIdleLaborCost;
        public string AllocationDriverUnit = "NormalizedBillableActivityCount";
        public decimal DriverQuantity;
        public decimal AllocationDenominator;

        public bool HasRevenueEvidence => IssuedInvoiceCount > 0 || CreditNoteCount > 0;
        public decimal NetOperatingRevenue => PostedInvoiceSubtotal - CreditNotesRevenueDeducted;
        public bool HasAuthoritativeCostEvidence => HasDirectCost || HasAllocatedLabor || HasAllocatedIdle;
        public decimal TotalAuthoritativeCost => DirectTransportationCost + AllocatedAuthoritativeLaborCost + AllocatedAuthoritativeIdleCost;
        public bool HasEstimatedCostEvidence => HasEstimatedFreight || HasEstimatedIdle;
        public decimal TotalEstimatedCost => EstimatedUninvoicedFreightCost + EstimatedIdleLaborCost;
    }

    private sealed class CanonicalLedgerResult
    {
        public HashSet<string> Currencies { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, CurrencyRevenueBucket> CurrencyRevenue { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, CurrencyCostBucket> CurrencyCosts { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<ClientProfitabilityRowDto> ClientRows { get; } = [];
        public List<ServiceCategoryProfitabilityRowDto> ServiceBreakdowns { get; } = [];
        public List<SharedCostAllocationPoolDto> AllocationPools { get; } = [];
        public List<ProfitabilityDailyTrendPointDto> DailyTrends { get; } = [];
        public List<ValuationCoverageCategoryDto> CoverageMatrix { get; } = [];
        public List<DailyClientProfitabilityPartition> PersistedDailyPartitions { get; } = [];
        public int TotalInvoicesEvaluated;
        public int TotalCreditNotesEvaluated;
        public int TotalCarrierCostsEvaluated;
        public int TotalWorkforceRecordsEvaluated;
    }

    private async Task<CanonicalLedgerResult> ComputeCanonicalLedgerAsync(
        DateTime start,
        DateTime endExclusive,
        Guid? facilityId,
        Guid? clientId,
        Dictionary<string, int> activeCurrencies,
        DateTime calculatedAtUtc,
        CancellationToken cancellationToken)
    {
        var result = new CanonicalLedgerResult();

        CurrencyRevenueBucket GetRev(string curr)
        {
            result.Currencies.Add(curr);
            if (!result.CurrencyRevenue.TryGetValue(curr, out var b))
            {
                b = new CurrencyRevenueBucket();
                result.CurrencyRevenue[curr] = b;
            }
            return b;
        }

        CurrencyCostBucket GetCost(string curr)
        {
            result.Currencies.Add(curr);
            if (!result.CurrencyCosts.TryGetValue(curr, out var b))
            {
                b = new CurrencyCostBucket();
                result.CurrencyCosts[curr] = b;
            }
            return b;
        }

        var dailyClientMap = new Dictionary<(Guid ClientId, Guid FacId, DateTime DateUtc, string Currency), DailyClientCurrencyAccumulator>();
        DailyClientCurrencyAccumulator GetDailyClient(Guid cId, Guid fId, DateTime dt, string curr)
        {
            var dateKey = DateTime.SpecifyKind(dt.Date, DateTimeKind.Utc);
            var normCurr = curr.ToUpperInvariant();
            var key = (cId, fId, dateKey, normCurr);
            if (!dailyClientMap.TryGetValue(key, out var acc))
            {
                acc = new DailyClientCurrencyAccumulator
                {
                    ClientId = cId,
                    FacilityId = fId,
                    DateUtc = dateKey,
                    CurrencyCode = normCurr
                };
                dailyClientMap[key] = acc;
            }
            return acc;
        }

        var serviceMap = new Dictionary<(string Category, string Currency), (int Count, decimal Rev, decimal Direct, decimal Alloc)>();
        void AddService(string cat, string curr, int countDelta, decimal revDelta, decimal directDelta, decimal allocDelta)
        {
            var key = (cat, curr.ToUpperInvariant());
            serviceMap.TryGetValue(key, out var cur);
            serviceMap[key] = (cur.Count + countDelta, cur.Rev + revDelta, cur.Direct + directDelta, cur.Alloc + allocDelta);
        }

        // ─────────────────────────────────────────────────────────────────────────
        // 1. Invoices (P755-F01: Tax-Excluded Subtotal; No-Line -> UnattributedInvoiceRevenue)
        // ─────────────────────────────────────────────────────────────────────────
        var invQuery = _dbContext.Invoices
            .AsNoTracking()
            .Include(i => i.Lines)
            .Where(i => i.InvoiceDate >= start && i.InvoiceDate < endExclusive);
        if (facilityId.HasValue) invQuery = invQuery.Where(i => i.FacilityId == facilityId.Value);
        if (clientId.HasValue) invQuery = invQuery.Where(i => i.ClientId == clientId.Value);
        var invoices = await invQuery.ToListAsync(cancellationToken);
        result.TotalInvoicesEvaluated = invoices.Count;

        int authInvoices = 0, invalidCurrencyInvoices = 0;
        foreach (var inv in invoices)
        {
            var curr = inv.Currency?.Trim().ToUpperInvariant();
            if (!IsValidActiveCurrency(curr, activeCurrencies))
            {
                invalidCurrencyInvoices++;
                continue;
            }

            var rev = GetRev(curr!);
            var facId = inv.FacilityId ?? Guid.Empty;

            if (inv.Status == InvoiceStatus.Draft)
            {
                rev.DraftInvoiceCount++;
                rev.DraftInvoiceSubtotalExcluded += inv.SubtotalAmount;
                if (facId != Guid.Empty)
                    GetDailyClient(inv.ClientId, facId, inv.InvoiceDate, curr!).DraftInvoiceSubtotalExcluded += inv.SubtotalAmount;
                continue;
            }

            if (inv.Status == InvoiceStatus.Voided)
            {
                rev.VoidedInvoiceCount++;
                rev.VoidedInvoiceSubtotalExcluded += inv.SubtotalAmount;
                if (facId != Guid.Empty)
                    GetDailyClient(inv.ClientId, facId, inv.InvoiceDate, curr!).VoidedInvoiceSubtotalExcluded += inv.SubtotalAmount;
                continue;
            }

            authInvoices++;
            rev.IssuedInvoiceCount++;
            rev.PostedInvoiceSubtotal += inv.SubtotalAmount;
            rev.TaxCollectedExcluded += inv.TaxAmount;
            rev.GrossInvoicedTotalWithTax += inv.TotalAmount;
            rev.PaymentsReceivedNotNewRevenue += inv.PaidAmount;
            rev.OutstandingReceivablesBalance += inv.OutstandingBalance;
            if (inv.Status == InvoiceStatus.Disputed)
            {
                rev.DisputedInvoiceSubtotal += inv.SubtotalAmount;
            }

            var dc = GetDailyClient(inv.ClientId, facId, inv.InvoiceDate, curr!);
            dc.IssuedInvoiceCount++;
            dc.PostedInvoiceSubtotal += inv.SubtotalAmount;
            dc.TaxCollectedExcluded += inv.TaxAmount;
            dc.PaymentsReceivedNotNewRevenue += inv.PaidAmount;
            dc.OutstandingReceivablesBalance += inv.OutstandingBalance;
            if (inv.Status == InvoiceStatus.Disputed)
            {
                dc.DisputedInvoiceSubtotal += inv.SubtotalAmount;
            }

            if (inv.Lines.Count > 0)
            {
                foreach (var line in inv.Lines)
                {
                    var cat = line.ChargeCategory.ToString();
                    AddService(cat, curr!, 1, line.TotalAmount, 0m, 0m);
                    switch (line.ChargeCategory)
                    {
                        case InvoiceChargeCategory.Storage: dc.StorageRevenue += line.TotalAmount; break;
                        case InvoiceChargeCategory.Handling: dc.HandlingRevenue += line.TotalAmount; break;
                        case InvoiceChargeCategory.Freight: dc.FreightRevenue += line.TotalAmount; break;
                        case InvoiceChargeCategory.Vas: dc.VasRevenue += line.TotalAmount; break;
                        default: dc.UnattributedRevenueAdjustment += line.TotalAmount; break;
                    }
                }
            }
            else
            {
                // P755-F01: NEVER arbitrarily assign invoice revenue without line evidence to Handling!
                dc.UnattributedInvoiceRevenue += inv.SubtotalAmount;
                AddService("UnattributedInvoiceRevenue", curr!, 1, inv.SubtotalAmount, 0m, 0m);
            }
        }

        // ─────────────────────────────────────────────────────────────────────────
        // 2. Credit Notes (P755-F01: Authoritative Tax Breakdown & Service Linkage)
        // ─────────────────────────────────────────────────────────────────────────
        var cnQuery = _dbContext.CreditNotes
            .AsNoTracking()
            .Include(cn => cn.OriginalInvoice)
            .Include(cn => cn.Lines)
                .ThenInclude(l => l.OriginalInvoiceLine)
            .Where(cn => cn.IssueDate >= start && cn.IssueDate < endExclusive &&
                         (cn.Status == CreditNoteStatus.Issued || cn.Status == CreditNoteStatus.Applied));
        if (facilityId.HasValue) cnQuery = cnQuery.Where(cn => cn.OriginalInvoice != null && cn.OriginalInvoice.FacilityId == facilityId.Value);
        if (clientId.HasValue) cnQuery = cnQuery.Where(cn => cn.ClientId == clientId.Value);
        var creditNotes = await cnQuery.ToListAsync(cancellationToken);
        result.TotalCreditNotesEvaluated = creditNotes.Count;

        int authCredits = 0, invalidCurrencyCredits = 0, unresolvedTaxCredits = 0;
        foreach (var cn in creditNotes)
        {
            var curr = cn.Currency?.Trim().ToUpperInvariant();
            if (!IsValidActiveCurrency(curr, activeCurrencies))
            {
                invalidCurrencyCredits++;
                continue;
            }

            // Prevent duplicate deductions against already-voided or draft invoices
            if (cn.OriginalInvoice == null ||
                cn.OriginalInvoice.Status == InvoiceStatus.Voided ||
                cn.OriginalInvoice.Status == InvoiceStatus.Draft)
            {
                continue;
            }

            var rev = GetRev(curr!);
            var facId = cn.OriginalInvoice.FacilityId ?? Guid.Empty;
            var dc = GetDailyClient(cn.ClientId, facId, cn.IssueDate, curr!);

            // Authoritative tax breakdown matching accepted CbmsQueueService.ResolveCreditNoteTaxBreakdown:
            // - Zero-tax original invoice -> full credit is tax-exclusive revenue deduction.
            // - Full invoice reversal (cn.TotalAmount == OriginalInvoice.TotalAmount) -> deduct OriginalInvoice.SubtotalAmount
            //   and separately preserve OriginalInvoice.TaxAmount reversal.
            // - Partial credit against taxable invoice -> UNRESOLVED (do NOT fabricate historical tax split!).
            var (isTaxResolved, revenueDeduction, taxReversal) = ResolveCreditNoteTaxSplit(cn, cn.OriginalInvoice);

            if (!isTaxResolved)
            {
                unresolvedTaxCredits++;
                rev.UnresolvedTaxCreditNotesCount++;
                rev.UnresolvedTaxCreditNotesAmount += cn.TotalAmount;
                dc.UnresolvedTaxCreditNotesCount++;
                dc.UnresolvedTaxCreditNotesAmount += cn.TotalAmount;
                continue;
            }

            authCredits++;
            rev.CreditNoteCount++;
            rev.CreditNotesRevenueDeducted += revenueDeduction;
            rev.CreditNotesTaxReversed += taxReversal;

            dc.CreditNoteCount++;
            dc.CreditNotesRevenueDeducted += revenueDeduction;
            dc.CreditNotesTaxReversed += taxReversal;

            // Service-category attribution via authoritative CreditNoteLine.OriginalInvoiceLine linkage
            var linkedLines = cn.Lines
                .Where(l => l.OriginalInvoiceLine != null && l.TotalAmount > 0m)
                .ToList();

            if (linkedLines.Count > 0 && cn.TotalAmount > 0m)
            {
                var linkedTotal = linkedLines.Sum(l => l.TotalAmount);
                var unlinkedPortion = Math.Max(0m, cn.TotalAmount - linkedTotal);
                var scale = revenueDeduction / cn.TotalAmount;

                foreach (var line in linkedLines)
                {
                    var lineDeduct = line.TotalAmount * scale;
                    var cat = line.OriginalInvoiceLine!.ChargeCategory;
                    AddService(cat.ToString(), curr!, 0, -lineDeduct, 0m, 0m);
                    switch (cat)
                    {
                        case InvoiceChargeCategory.Storage: dc.StorageRevenue -= lineDeduct; break;
                        case InvoiceChargeCategory.Handling: dc.HandlingRevenue -= lineDeduct; break;
                        case InvoiceChargeCategory.Freight: dc.FreightRevenue -= lineDeduct; break;
                        case InvoiceChargeCategory.Vas: dc.VasRevenue -= lineDeduct; break;
                        default: dc.UnattributedRevenueAdjustment -= lineDeduct; break;
                    }
                }

                if (unlinkedPortion > 0m)
                {
                    var unlinkedDeduct = unlinkedPortion * scale;
                    dc.UnattributedRevenueAdjustment -= unlinkedDeduct;
                    AddService("UnattributedRevenueAdjustment", curr!, 0, -unlinkedDeduct, 0m, 0m);
                }
            }
            else
            {
                dc.UnattributedRevenueAdjustment -= revenueDeduction;
                AddService("UnattributedRevenueAdjustment", curr!, 0, -revenueDeduction, 0m, 0m);
            }
        }

        // ─────────────────────────────────────────────────────────────────────────
        // 3. BillableActivities (Anti-Double-Counting + Daily Allocation Drivers)
        // ─────────────────────────────────────────────────────────────────────────
        var actQuery = _dbContext.BillableActivities
            .AsNoTracking()
            .Where(a => a.OccurredAtUtc >= start && a.OccurredAtUtc < endExclusive &&
                        a.Status != BillableActivityStatus.Cancelled &&
                        a.Status != BillableActivityStatus.Waived);
        if (facilityId.HasValue) actQuery = actQuery.Where(a => a.FacilityId == facilityId.Value);
        var allFacilityActivities = await actQuery.ToListAsync(cancellationToken);

        foreach (var act in allFacilityActivities)
        {
            if (clientId.HasValue && act.ClientId != clientId.Value) continue;
            var curr = act.Currency?.Trim().ToUpperInvariant();
            if (!IsValidActiveCurrency(curr, activeCurrencies)) continue;

            var rev = GetRev(curr!);
            if (act.InvoiceId.HasValue || act.Status == BillableActivityStatus.Invoiced)
            {
                rev.InvoicedActivityExcludedFromUnbilledCount++;
            }
            else if (act.Status == BillableActivityStatus.Rated && act.TotalAmount.HasValue)
            {
                rev.UnbilledRatedActivityCount++;
                rev.UnbilledRatedActivityRevenue += act.TotalAmount.Value;
                GetDailyClient(act.ClientId, act.FacilityId, act.OccurredAtUtc, curr!).UnbilledRatedRevenue += act.TotalAmount.Value;
            }
        }

        // ─────────────────────────────────────────────────────────────────────────
        // 4. CarrierCostRecords (P755-F02-R01: Date-Range-Independent Lifecycle Resolution)
        // ─────────────────────────────────────────────────────────────────────────
        var windowCcQuery = _dbContext.CarrierCostRecords
            .AsNoTracking()
            .Where(c => c.CostAssessedAtUtc >= start && c.CostAssessedAtUtc < endExclusive);
        if (facilityId.HasValue) windowCcQuery = windowCcQuery.Where(c => c.FacilityId == facilityId.Value);
        if (clientId.HasValue) windowCcQuery = windowCcQuery.Where(c => c.ClientId == clientId.Value);

        var candidateShipmentIds = await windowCcQuery
            .Select(c => c.ShipmentId)
            .Distinct()
            .ToListAsync(cancellationToken);

        // Load COMPLETE lifecycle history across ALL dates for candidate shipments BEFORE deduplication
        // so that Day 1 ActualConfirmed + Day 2 Reconciled resolves identically regardless of reporting range!
        var fullHistoryQuery = candidateShipmentIds.Count > 0
            ? _dbContext.CarrierCostRecords
                .AsNoTracking()
                .Include(c => c.Adjustments)
                .Where(c => candidateShipmentIds.Contains(c.ShipmentId))
            : _dbContext.CarrierCostRecords.AsNoTracking().Where(_ => false);
        if (facilityId.HasValue) fullHistoryQuery = fullHistoryQuery.Where(c => c.FacilityId == facilityId.Value);
        if (clientId.HasValue) fullHistoryQuery = fullHistoryQuery.Where(c => c.ClientId == clientId.Value);

        var allShipmentCarrierCosts = await fullHistoryQuery.ToListAsync(cancellationToken);
        result.TotalCarrierCostsEvaluated = allShipmentCarrierCosts.Count;

        var shipmentsWithAnyAuthoritativeCost = allShipmentCarrierCosts
            .Where(c => c.Status != CarrierCostStatus.Estimated)
            .Select(c => c.ShipmentId)
            .ToHashSet();

        var (allCanonicalAuthCharges, allCanonicalEstCharges, invalidCurrencyTransport) =
            DeduplicateCarrierCostRecords(allShipmentCarrierCosts, shipmentsWithAnyAuthoritativeCost, activeCurrencies);

        // Attribute each canonical charge strictly to its winning record's CostAssessedAtUtc date within [start, endExclusive)
        var authoritativeCarrierCharges = allCanonicalAuthCharges
            .Where(ch => ch.AssessedAtUtc >= start && ch.AssessedAtUtc < endExclusive)
            .ToList();
        var estimatedCarrierCharges = allCanonicalEstCharges
            .Where(est => est.AssessedAtUtc >= start && est.AssessedAtUtc < endExclusive)
            .ToList();

        int authTransportCount = 0, estTransportCount = 0;
        foreach (var ch in authoritativeCarrierCharges)
        {
            authTransportCount++;
            var costBucket = GetCost(ch.Currency);
            costBucket.DirectTransportCount++;
            costBucket.DirectTransportationCost += ch.TotalAmount;

            var dc = GetDailyClient(ch.ClientId, ch.FacilityId, ch.AssessedAtUtc, ch.Currency);
            dc.HasDirectCost = true;
            dc.DirectTransportationCost += ch.TotalAmount;
            AddService("Freight", ch.Currency, 0, 0m, ch.TotalAmount, 0m);
        }

        foreach (var est in estimatedCarrierCharges)
        {
            estTransportCount++;
            var costBucket = GetCost(est.Currency);
            costBucket.EstimatedFreightCount++;
            costBucket.EstimatedUninvoicedFreightCost += est.TotalAmount;

            var dc = GetDailyClient(est.ClientId, est.FacilityId, est.AssessedAtUtc, est.Currency);
            dc.HasEstimatedFreight = true;
            dc.EstimatedUninvoicedFreightCost += est.TotalAmount;
        }

        // ─────────────────────────────────────────────────────────────────────────
        // 5. Workforce & Idle Costs (P755-F02: Exact Phase 7.5.3 Monetary Contract)
        // ─────────────────────────────────────────────────────────────────────────
        // Load WorkerTaskExecutionLogs with ±12h padding for bounded EstimatedWorkerNearestTask12h lookup
        var paddedStart = start.AddHours(-IdleEstimationWindowHours);
        var paddedEnd = endExclusive.AddHours(IdleEstimationWindowHours);

        var taskLogQuery = _dbContext.WorkerTaskExecutionLogs
            .AsNoTracking()
            .Where(l => l.CompletedAtUtc >= paddedStart && l.CompletedAtUtc < paddedEnd);
        if (facilityId.HasValue) taskLogQuery = taskLogQuery.Where(l => l.FacilityId == facilityId.Value);
        var paddedTaskLogs = await taskLogQuery.ToListAsync(cancellationToken);

        var windowTaskLogs = paddedTaskLogs
            .Where(l => l.CompletedAtUtc >= start && l.CompletedAtUtc < endExclusive)
            .ToList();

        var wfSummaryQuery = _dbContext.DailyWorkerProductivitySummaries
            .AsNoTracking()
            .Where(w => w.DateUtc >= start && w.DateUtc < endExclusive);
        if (facilityId.HasValue) wfSummaryQuery = wfSummaryQuery.Where(w => w.FacilityId == facilityId.Value);
        var wfSummaries = await wfSummaryQuery.ToListAsync(cancellationToken);

        result.TotalWorkforceRecordsEvaluated = windowTaskLogs.Count + wfSummaries.Count;

        // Track daily authoritative labor pools per (FacilityId, DateUtc, CurrencyCode)
        var authLaborDailyPools = new Dictionary<(Guid FacId, DateTime DateUtc, string Curr), (decimal Pool, int Count)>();
        var workerDaysWithTaskLogs = new HashSet<(Guid WorkerId, Guid FacId, DateTime DateUtc)>();
        int authLaborCount = 0, missingLaborCurrencyCount = 0;

        foreach (var log in windowTaskLogs)
        {
            var dt = DateTime.SpecifyKind(log.CompletedAtUtc.Date, DateTimeKind.Utc);
            workerDaysWithTaskLogs.Add((log.WorkerUserId, log.FacilityId, dt));

            if (log.HourlyWageRate <= 0m ||
                string.Equals(log.WageProvenanceStatus, "UnavailableInvalidCurrency", StringComparison.OrdinalIgnoreCase) ||
                !IsValidActiveCurrency(log.CurrencyCode, activeCurrencies))
            {
                if (log.HourlyWageRate > 0m || log.ActualDurationSeconds > 0m)
                    missingLaborCurrencyCount++;
                continue;
            }

            authLaborCount++;
            var curr = log.CurrencyCode!.Trim().ToUpperInvariant();
            var key = (log.FacilityId, dt, curr);
            authLaborDailyPools.TryGetValue(key, out var cur);
            authLaborDailyPools[key] = (cur.Pool + log.CalculatedLaborCost, cur.Count + 1);
        }

        // Fallback to DailyWorkerProductivitySummaries ONLY for worker-days that have ZERO task logs
        // (never double-counting task logs and summaries for the same worker-day!)
        foreach (var wf in wfSummaries)
        {
            var dt = DateTime.SpecifyKind(wf.DateUtc.Date, DateTimeKind.Utc);
            if (workerDaysWithTaskLogs.Contains((wf.WorkerUserId, wf.FacilityId, dt)))
                continue;

            var isAuthStatus =
                string.Equals(wf.WageProvenanceStatus, "Authoritative", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(wf.WageProvenanceStatus, "AuthoritativeEventWage", StringComparison.OrdinalIgnoreCase);

            if (!isAuthStatus || !IsValidActiveCurrency(wf.CurrencyCode, activeCurrencies) || wf.TotalLaborCost < 0m)
            {
                if (wf.TotalLaborCost > 0m || wf.ActualLaborHours > 0m)
                    missingLaborCurrencyCount++;
                continue;
            }

            authLaborCount++;
            var curr = wf.CurrencyCode!.Trim().ToUpperInvariant();
            var key = (wf.FacilityId, dt, curr);
            authLaborDailyPools.TryGetValue(key, out var cur);
            authLaborDailyPools[key] = (cur.Pool + wf.TotalLaborCost, cur.Count + 1);
        }

        // Idle intervals: Exclude ScheduledBreak; authoritative interval-time wage vs bounded ±12h EstimatedWorkerNearestTask12h
        var idleQuery = _dbContext.WorkerIdleIntervalRecords
            .AsNoTracking()
            .Where(i => i.StartedAtUtc >= start && i.StartedAtUtc < endExclusive);
        if (facilityId.HasValue) idleQuery = idleQuery.Where(i => i.FacilityId == facilityId.Value);
        var idleRecords = await idleQuery.ToListAsync(cancellationToken);

        var authoritativeTaskLogsByWorker = paddedTaskLogs
            .Where(l => l.HourlyWageRate > 0m &&
                        !string.Equals(l.WageProvenanceStatus, "UnavailableInvalidCurrency", StringComparison.OrdinalIgnoreCase) &&
                        IsValidActiveCurrency(l.CurrencyCode, activeCurrencies))
            .GroupBy(l => (l.WorkerUserId, l.FacilityId))
            .ToDictionary(g => g.Key, g => g.ToList());

        var authIdleDailyPools = new Dictionary<(Guid FacId, DateTime DateUtc, string Curr), (decimal Pool, int Count)>();
        var estIdleDailyPools = new Dictionary<(Guid FacId, DateTime DateUtc, string Curr), (decimal Pool, int Count)>();
        int authIdleCount = 0, estIdleCount = 0, unpricedOrAmbiguousIdleCount = 0;

        foreach (var idle in idleRecords)
        {
            // P755-F02: NEVER include ScheduledBreak in idle cost!
            if (idle.ReasonCode == LaborIdleTimeReason.ScheduledBreak)
                continue;

            var dt = DateTime.SpecifyKind(idle.StartedAtUtc.Date, DateTimeKind.Utc);

            // Path A: Authoritative interval-time wage
            var isAuthIdle =
                idle.HourlyWageRate.HasValue && idle.HourlyWageRate.Value > 0m &&
                IsValidActiveCurrency(idle.CurrencyCode, activeCurrencies) &&
                (string.IsNullOrWhiteSpace(idle.WageProvenanceStatus) ||
                 idle.WageProvenanceStatus.StartsWith("Authoritative", StringComparison.OrdinalIgnoreCase));

            if (isAuthIdle)
            {
                authIdleCount++;
                var curr = idle.CurrencyCode!.Trim().ToUpperInvariant();
                var amt = Math.Round((idle.DurationMinutes / 60m) * idle.HourlyWageRate!.Value, 4, MidpointRounding.AwayFromZero);
                var key = (idle.FacilityId, dt, curr);
                authIdleDailyPools.TryGetValue(key, out var cur);
                authIdleDailyPools[key] = (cur.Pool + amt, cur.Count + 1);
                continue;
            }

            // Path B: Bounded ±12h EstimatedWorkerNearestTask12h (rejects boundary-spanning & equal-distance conflicts!)
            if (authoritativeTaskLogsByWorker.TryGetValue((idle.WorkerUserId, idle.FacilityId), out var workerLogs))
            {
                var (estRate, estCurr) = TryResolveBoundedNearestTaskWage(idle, workerLogs);
                if (estRate.HasValue && !string.IsNullOrWhiteSpace(estCurr))
                {
                    estIdleCount++;
                    var amt = Math.Round((idle.DurationMinutes / 60m) * estRate.Value, 4, MidpointRounding.AwayFromZero);
                    var key = (idle.FacilityId, dt, estCurr);
                    estIdleDailyPools.TryGetValue(key, out var cur);
                    estIdleDailyPools[key] = (cur.Pool + amt, cur.Count + 1);
                    continue;
                }
            }

            // Non-authoritative intervals without valid ±12h unambiguous task evidence remain Unpriced/Ambiguous (never blindly treated as valid estimates!)
            unpricedOrAmbiguousIdleCount++;
        }

        // ─────────────────────────────────────────────────────────────────────────
        // 6. ClientFacilityAccess Ownership & Client Metadata
        // ─────────────────────────────────────────────────────────────────────────
        var allFacilityIds = authLaborDailyPools.Keys.Select(k => k.FacId)
            .Concat(authIdleDailyPools.Keys.Select(k => k.FacId))
            .Concat(estIdleDailyPools.Keys.Select(k => k.FacId))
            .Distinct()
            .ToList();

        var accessRows = allFacilityIds.Count > 0
            ? await _dbContext.ClientFacilityAccesses
                .AsNoTracking()
                .Where(a => allFacilityIds.Contains(a.FacilityId))
                .ToListAsync(cancellationToken)
            : [];

        // P755-F03-R01: FAIL CLOSED! Never authorize clients when ClientFacilityAccess is empty or missing!
        // Require activity to occur on/after EffectiveDate and before RevokedAtUtc (or Active with no earlier revocation).
        bool IsClientAuthorizedAtFacilityOnDate(Guid cId, Guid fId, DateTime occurredAtUtc)
        {
            return accessRows.Any(a =>
                a.FacilityId == fId &&
                a.ClientId == cId &&
                occurredAtUtc >= a.EffectiveDate &&
                ((a.Status == FacilityAccessStatus.Active && (!a.RevokedAtUtc.HasValue || occurredAtUtc <= a.RevokedAtUtc.Value)) ||
                 (a.RevokedAtUtc.HasValue && occurredAtUtc <= a.RevokedAtUtc.Value)));
        }

        var allClientIds = dailyClientMap.Keys.Select(k => k.ClientId)
            .Concat(allFacilityActivities.Select(a => a.ClientId))
            .Distinct()
            .ToList();

        var clientInfoMap = allClientIds.Count > 0
            ? await _dbContext.Clients
                .AsNoTracking()
                .Where(c => allClientIds.Contains(c.Id))
                .ToDictionaryAsync(c => c.Id, c => (Code: c.AccountCode, Name: c.CompanyName), cancellationToken)
            : new Dictionary<Guid, (string Code, string Name)>();

        // ─────────────────────────────────────────────────────────────────────────
        // 7. Policy-Authoritative Daily-Grain Shared-Cost Allocation (P755-F03)
        // ─────────────────────────────────────────────────────────────────────────
        void AllocateDailyPools(
            string poolName,
            string allocationBasis,
            Dictionary<(Guid FacId, DateTime DateUtc, string Curr), (decimal Pool, int Count)> pools,
            bool isIdlePool,
            bool isEstimated)
        {
            foreach (var ((facId, dt, curr), (rawPool, recCount)) in pools
                .OrderBy(kv => kv.Key.DateUtc)
                .ThenBy(kv => kv.Key.Curr, StringComparer.OrdinalIgnoreCase)
                .ThenBy(kv => kv.Key.FacId))
            {
                var minorUnits = activeCurrencies.GetValueOrDefault(curr, 2);
                var roundedPool = RoundCurrency(rawPool, minorUnits);
                var costBucket = GetCost(curr);

                // Select strictly valid (Quantity > 0), access-authorized activities for THIS exact facility & day
                var dayActs = allFacilityActivities
                    .Where(a => a.FacilityId == facId &&
                                a.OccurredAtUtc.Date == dt.Date &&
                                a.Quantity > 0m &&
                                IsClientAuthorizedAtFacilityOnDate(a.ClientId, facId, a.OccurredAtUtc))
                    .ToList();

                // Compatible driver units: homogeneous UOM if all activities share 1 UOM; otherwise NormalizedBillableActivityCount
                // (NEVER summing incompatible physical UOMs like PALLET + UNIT + KG, NEVER substituting 1 for Quantity <= 0, NEVER invoice-count fallback!)
                var hasMissingUom = dayActs.Any(a => string.IsNullOrWhiteSpace(a.UnitOfMeasure));
                var distinctUoms = dayActs
                    .Select(a => a.UnitOfMeasure?.Trim().ToUpperInvariant() ?? "")
                    .Where(u => !string.IsNullOrWhiteSpace(u))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                string driverUnit;
                string driverBasis;
                var weights = new Dictionary<Guid, decimal>();
                if (dayActs.Count == 0)
                {
                    driverUnit = "None";
                    driverBasis = "UnallocatedNoAuthorizedDriver";
                }
                else if (!hasMissingUom && distinctUoms.Count == 1)
                {
                    driverUnit = distinctUoms[0];
                    driverBasis = "HomogeneousActivityUom";
                    foreach (var act in dayActs)
                    {
                        weights.TryGetValue(act.ClientId, out var q);
                        weights[act.ClientId] = q + act.Quantity;
                    }
                }
                else
                {
                    driverUnit = "NormalizedBillableActivityCount";
                    driverBasis = "AnalyticalFallbackNormalizedActivityCount";
                    foreach (var act in dayActs)
                    {
                        weights.TryGetValue(act.ClientId, out var q);
                        weights[act.ClientId] = q + 1m;
                    }
                }

                var denominator = weights.Values.Sum();
                var allocations = AllocateWithConservation(roundedPool, weights, minorUnits);
                var totalAllocated = RoundCurrency(allocations.Values.Sum(), minorUnits);
                var unallocated = RoundCurrency(roundedPool - totalAllocated, minorUnits);
                var residual = RoundCurrency(roundedPool - (totalAllocated + unallocated), minorUnits);

                var lines = new List<SharedCostClientAllocationLineDto>();
                foreach (var (cId, assigned) in allocations.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key))
                {
                    var driverQty = weights.GetValueOrDefault(cId);
                    var sharePct = denominator > 0m ? Math.Round(driverQty / denominator * 100m, 2, MidpointRounding.AwayFromZero) : 0m;

                    // P755-F03: Client-filtered response must ONLY include the filtered client's line (zero cross-client disclosure!)
                    if (!clientId.HasValue || cId == clientId.Value)
                    {
                        var hasInfo = clientInfoMap.TryGetValue(cId, out var info);
                        lines.Add(new SharedCostClientAllocationLineDto
                        {
                            ClientId = cId,
                            ClientCode = hasInfo ? info.Code : cId.ToString()[..8],
                            ClientName = hasInfo ? info.Name : "Client",
                            DriverQuantity = Math.Round(driverQty, 4, MidpointRounding.AwayFromZero),
                            SharePercent = sharePct,
                            AssignedAmount = assigned
                        });

                        var dc = GetDailyClient(cId, facId, dt, curr);
                        dc.AllocationDriverUnit = driverUnit;
                        dc.DriverQuantity = Math.Round(driverQty, 4, MidpointRounding.AwayFromZero);
                        dc.AllocationDenominator = Math.Round(denominator, 4, MidpointRounding.AwayFromZero);

                        if (isEstimated)
                        {
                            dc.HasEstimatedIdle = true;
                            dc.EstimatedIdleLaborCost += assigned;
                            costBucket.EstimatedIdleCount += recCount;
                            costBucket.EstimatedIdleLaborCost += assigned;
                        }
                        else if (isIdlePool)
                        {
                            dc.HasAllocatedIdle = true;
                            dc.AllocatedAuthoritativeIdleCost += assigned;
                            costBucket.AllocatedIdleCount += recCount;
                            costBucket.AllocatedIdleCost += assigned;
                        }
                        else
                        {
                            dc.HasAllocatedLabor = true;
                            dc.AllocatedAuthoritativeLaborCost += assigned;
                            costBucket.AllocatedLaborCount += recCount;
                            costBucket.AllocatedLaborCost += assigned;
                            AddService("Handling", curr, 0, 0m, 0m, assigned);
                        }
                    }
                }

                if (!clientId.HasValue && unallocated > 0m)
                {
                    if (isEstimated)
                    {
                        costBucket.EstimatedIdleCount += recCount;
                        costBucket.EstimatedIdleLaborCost += unallocated;
                    }
                    else if (isIdlePool)
                    {
                        costBucket.UnallocatedIdleCost += unallocated;
                    }
                    else
                    {
                        costBucket.UnallocatedLaborCost += unallocated;
                    }
                }

                // When filtering to a single client, only surface pools where that client participated
                if (!clientId.HasValue || lines.Count > 0)
                {
                    result.AllocationPools.Add(new SharedCostAllocationPoolDto
                    {
                        SourceCostPool = poolName,
                        PolicyIdentity = CanonicalAllocationPolicyId,
                        PolicyVersion = CanonicalAllocationPolicyVersion,
                        PolicyAuthority = "BuiltInAnalyticalConvention",
                        PolicyEffectiveFromUtc = null,
                        AllocationBasis = allocationBasis,
                        AllocationDriver = "FacilityDailyClientActivity",
                        DriverBasis = driverBasis,
                        DriverUnit = driverUnit,
                        CurrencyCode = curr,
                        CurrencyMinorUnits = minorUnits,
                        DateUtc = dt,
                        TotalPoolAmount = roundedPool,
                        TotalAllocatedAmount = totalAllocated,
                        UnallocatedAmount = unallocated,
                        ConservationResidual = residual,
                        IsConservationVerified = residual == 0m,
                        AllocationDenominator = Math.Round(denominator, 4, MidpointRounding.AwayFromZero),
                        CalculationPeriod = $"{dt:yyyy-MM-dd}",
                        ClientAllocations = lines
                    });
                }
            }
        }

        AllocateDailyPools("Authoritative Facility Direct Labor", "Authoritative", authLaborDailyPools, isIdlePool: false, isEstimated: false);
        AllocateDailyPools("Authoritative Facility Workforce Idle Cost", "Authoritative", authIdleDailyPools, isIdlePool: true, isEstimated: false);
        AllocateDailyPools("Estimated Facility Workforce Idle Cost (EstimatedWorkerNearestTask12h)", "Estimated", estIdleDailyPools, isIdlePool: true, isEstimated: true);

        // ─────────────────────────────────────────────────────────────────────────
        // 8. Build Canonical Persisted DailyClientProfitabilityPartition Rows
        // ─────────────────────────────────────────────────────────────────────────
        foreach (var dc in dailyClientMap.Values
            .OrderBy(x => x.DateUtc)
            .ThenBy(x => x.CurrencyCode, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.ClientId))
        {
            if (clientId.HasValue && dc.ClientId != clientId.Value) continue;
            if (dc.FacilityId == Guid.Empty) continue;

            var minorUnits = activeCurrencies.GetValueOrDefault(dc.CurrencyCode, 2);
            decimal? opRev = dc.HasRevenueEvidence ? RoundCurrency(dc.NetOperatingRevenue, minorUnits) : null;
            decimal? authCost = dc.HasAuthoritativeCostEvidence ? RoundCurrency(dc.TotalAuthoritativeCost, minorUnits) : null;
            decimal? estCost = dc.HasEstimatedCostEvidence ? RoundCurrency(dc.TotalEstimatedCost, minorUnits) : null;

            var (comp, contrib, partialMargin, _, _, _) =
                EvaluateContributionCompleteness(dc.HasRevenueEvidence, opRev, dc.HasAuthoritativeCostEvidence, authCost, estCost, minorUnits);

            var part = DailyClientProfitabilityPartition.Create(
                dc.ClientId, dc.FacilityId, dc.DateUtc, dc.CurrencyCode,
                CanonicalAllocationPolicyId, CanonicalAllocationPolicyVersion, calculatedAtUtc);
            part.AllocationDriverUnit = dc.AllocationDriverUnit;
            part.DriverQuantity = dc.DriverQuantity;
            part.AllocationDenominator = dc.AllocationDenominator;
            part.IssuedInvoiceCount = dc.IssuedInvoiceCount;
            part.CreditNoteCount = dc.CreditNoteCount;
            part.UnresolvedTaxCreditNotesCount = dc.UnresolvedTaxCreditNotesCount;
            part.PostedInvoiceSubtotal = RoundCurrency(dc.PostedInvoiceSubtotal, minorUnits);
            part.CreditNotesRevenueDeducted = RoundCurrency(dc.CreditNotesRevenueDeducted, minorUnits);
            part.CreditNotesTaxReversed = RoundCurrency(dc.CreditNotesTaxReversed, minorUnits);
            part.UnresolvedTaxCreditNotesAmount = RoundCurrency(dc.UnresolvedTaxCreditNotesAmount, minorUnits);
            part.NetOperatingRevenue = RoundCurrency(dc.NetOperatingRevenue, minorUnits);
            part.TaxCollectedExcluded = RoundCurrency(dc.TaxCollectedExcluded, minorUnits);
            part.UnbilledRatedRevenue = RoundCurrency(dc.UnbilledRatedRevenue, minorUnits);
            part.DraftInvoiceSubtotalExcluded = RoundCurrency(dc.DraftInvoiceSubtotalExcluded, minorUnits);
            part.VoidedInvoiceSubtotalExcluded = RoundCurrency(dc.VoidedInvoiceSubtotalExcluded, minorUnits);
            part.DisputedInvoiceSubtotal = RoundCurrency(dc.DisputedInvoiceSubtotal, minorUnits);
            part.PaymentsReceivedNotNewRevenue = RoundCurrency(dc.PaymentsReceivedNotNewRevenue, minorUnits);
            part.OutstandingReceivablesBalance = RoundCurrency(dc.OutstandingReceivablesBalance, minorUnits);
            part.StorageRevenue = RoundCurrency(dc.StorageRevenue, minorUnits);
            part.HandlingRevenue = RoundCurrency(dc.HandlingRevenue, minorUnits);
            part.FreightRevenue = RoundCurrency(dc.FreightRevenue, minorUnits);
            part.VasRevenue = RoundCurrency(dc.VasRevenue, minorUnits);
            part.UnattributedInvoiceRevenue = RoundCurrency(dc.UnattributedInvoiceRevenue, minorUnits);
            part.UnattributedRevenueAdjustment = RoundCurrency(dc.UnattributedRevenueAdjustment, minorUnits);
            part.DirectTransportationCost = RoundCurrency(dc.DirectTransportationCost, minorUnits);
            part.AllocatedAuthoritativeLaborCost = RoundCurrency(dc.AllocatedAuthoritativeLaborCost, minorUnits);
            part.AllocatedAuthoritativeIdleCost = RoundCurrency(dc.AllocatedAuthoritativeIdleCost, minorUnits);
            part.TotalAuthoritativeCost = RoundCurrency(dc.TotalAuthoritativeCost, minorUnits);
            part.EstimatedUninvoicedFreightCost = RoundCurrency(dc.EstimatedUninvoicedFreightCost, minorUnits);
            part.EstimatedIdleLaborCost = RoundCurrency(dc.EstimatedIdleLaborCost, minorUnits);
            part.TotalSeparatelyTrackedEstimatedCost = RoundCurrency(dc.TotalEstimatedCost, minorUnits);
            part.AuthoritativeContribution = contrib;
            part.PartialContributionMarginPercent = partialMargin;
            part.HasRevenueEvidence = dc.HasRevenueEvidence;
            part.HasAuthoritativeCostEvidence = dc.HasAuthoritativeCostEvidence;
            part.HasEstimatedCostEvidence = dc.HasEstimatedCostEvidence;
            part.ValuationCompletenessStatus = comp;
            result.PersistedDailyPartitions.Add(part);
        }

        // ─────────────────────────────────────────────────────────────────────────
        // 9. Aggregate Client Rows strictly from Canonical Daily Client-Currency Accumulators
        // ─────────────────────────────────────────────────────────────────────────
        foreach (var grp in dailyClientMap.Values
            .Where(x => !clientId.HasValue || x.ClientId == clientId.Value)
            .GroupBy(x => (x.ClientId, x.CurrencyCode)))
        {
            var (cId, curr) = grp.Key;
            var minorUnits = activeCurrencies.GetValueOrDefault(curr, 2);
            var hasInfo = clientInfoMap.TryGetValue(cId, out var info);

            var hasRev = grp.Any(x => x.HasRevenueEvidence);
            var hasDirect = grp.Any(x => x.HasDirectCost);
            var hasAlloc = grp.Any(x => x.HasAllocatedLabor || x.HasAllocatedIdle);
            var hasAnyAuthCost = hasDirect || hasAlloc;
            var hasEst = grp.Any(x => x.HasEstimatedCostEvidence);

            decimal? opRev = hasRev ? RoundCurrency(grp.Sum(x => x.NetOperatingRevenue), minorUnits) : null;
            decimal? directCost = hasDirect ? RoundCurrency(grp.Sum(x => x.DirectTransportationCost), minorUnits) : null;
            decimal? allocCost = hasAlloc ? RoundCurrency(grp.Sum(x => x.AllocatedAuthoritativeLaborCost + x.AllocatedAuthoritativeIdleCost), minorUnits) : null;
            decimal? totalAuthCost = hasAnyAuthCost ? RoundCurrency(grp.Sum(x => x.TotalAuthoritativeCost), minorUnits) : null;
            decimal? estCost = hasEst ? RoundCurrency(grp.Sum(x => x.TotalEstimatedCost), minorUnits) : null;

            var (completeness, contrib, partialMargin, _, _, _) =
                EvaluateContributionCompleteness(hasRev, opRev, hasAnyAuthCost, totalAuthCost, estCost, minorUnits);

            var notes = new List<string>();
            string segment;
            if (completeness == "IncompleteNoCostEvidence")
            {
                segment = "Incomplete";
                notes.Add("No authoritative direct or allocated operating cost evidence recorded; contribution cannot be verified.");
            }
            else if (completeness == "MissingRevenue" || completeness == "ExplicitZeroRevenue" || completeness == "EstimatedOnly")
            {
                segment = "Incomplete";
                notes.Add("Missing or zero net billed operating revenue; margin percentage is unavailable.");
            }
            else if (completeness == "NegativeNetRevenue")
            {
                segment = "PartialNegativeContribution";
                notes.Add("Negative net billed operating revenue due to credit notes; margin percentage is unavailable.");
            }
            else if (contrib.HasValue)
            {
                segment = contrib.Value > 0m
                    ? "PartialPositiveContribution"
                    : contrib.Value < 0m
                        ? "PartialNegativeContribution"
                        : "PartialBreakEven";
                notes.Add("Partial operational contribution only; excludes unmodeled facility lease and depreciation overhead.");
            }
            else
            {
                segment = "Incomplete";
            }

            var stRev = RoundCurrency(grp.Sum(x => x.StorageRevenue), minorUnits);
            var haRev = RoundCurrency(grp.Sum(x => x.HandlingRevenue), minorUnits);
            var frRev = RoundCurrency(grp.Sum(x => x.FreightRevenue), minorUnits);
            var vaRev = RoundCurrency(grp.Sum(x => x.VasRevenue), minorUnits);
            var unattInv = RoundCurrency(grp.Sum(x => x.UnattributedInvoiceRevenue), minorUnits);
            var unattAdj = RoundCurrency(grp.Sum(x => x.UnattributedRevenueAdjustment), minorUnits);

            result.ClientRows.Add(new ClientProfitabilityRowDto
            {
                ClientId = cId,
                ClientCode = hasInfo ? info.Code : cId.ToString()[..8],
                ClientName = hasInfo ? info.Name : "Client",
                CurrencyCode = curr,
                HasRevenueEvidence = hasRev,
                HasAuthoritativeCostEvidence = hasAnyAuthCost,
                OperatingRevenue = opRev,
                StorageRevenue = stRev != 0m ? stRev : null,
                HandlingRevenue = haRev != 0m ? haRev : null,
                FreightRevenue = frRev != 0m ? frRev : null,
                VasRevenue = vaRev != 0m ? vaRev : null,
                UnattributedInvoiceRevenue = unattInv != 0m ? unattInv : null,
                UnattributedRevenueAdjustment = unattAdj != 0m ? unattAdj : null,
                DirectAttributableCost = directCost,
                AllocatedSharedCost = allocCost,
                TotalAuthoritativeCost = totalAuthCost,
                SeparatelyTrackedEstimatedCost = estCost,
                AuthoritativeContribution = contrib,
                ContributionMarginPercent = null, // Withheld until full overhead GL exists
                PartialContributionMarginPercent = partialMargin,
                SegmentClassification = segment,
                ValuationCompleteness = completeness,
                MissingEvidenceNotes = notes
            });
        }

        // ─────────────────────────────────────────────────────────────────────────
        // 10. Service Category Breakdowns & Truthful Daily Trends (No Zero-Fill Fabrication)
        // ─────────────────────────────────────────────────────────────────────────
        foreach (var ((cat, curr), v) in serviceMap.OrderBy(kv => kv.Key.Currency).ThenBy(kv => kv.Key.Category))
        {
            var minorUnits = activeCurrencies.GetValueOrDefault(curr, 2);
            var hasCost = v.Direct > 0m || v.Alloc > 0m;
            var hasRev = v.Count > 0 || v.Rev != 0m;
            decimal? revAmt = hasRev ? RoundCurrency(v.Rev, minorUnits) : null;
            decimal? contrib = (hasRev && hasCost) ? RoundCurrency(v.Rev - v.Direct - v.Alloc, minorUnits) : null;
            decimal? partialMargin = (revAmt.HasValue && revAmt.Value > 0m && contrib.HasValue)
                ? Math.Round(contrib.Value / revAmt.Value * 100m, 2, MidpointRounding.AwayFromZero)
                : null;
            var prov = hasCost
                ? (v.Direct > 0m && v.Alloc > 0m ? "DirectAndAllocated" : v.Direct > 0m ? "DirectAuthoritative" : "AllocatedShared")
                : "Unavailable";

            result.ServiceBreakdowns.Add(new ServiceCategoryProfitabilityRowDto
            {
                ServiceCategory = cat,
                CurrencyCode = curr,
                ActivityCount = v.Count,
                OperatingRevenue = revAmt,
                DirectCost = v.Direct > 0m ? RoundCurrency(v.Direct, minorUnits) : null,
                AllocatedCost = v.Alloc > 0m ? RoundCurrency(v.Alloc, minorUnits) : null,
                Contribution = contrib,
                ContributionMarginPercent = null,
                PartialContributionMarginPercent = partialMargin,
                CostProvenance = prov
            });
        }

        foreach (var dayGrp in dailyClientMap.Values
            .Where(x => !clientId.HasValue || x.ClientId == clientId.Value)
            .GroupBy(x => (x.DateUtc, x.CurrencyCode))
            .OrderBy(g => g.Key.DateUtc)
            .ThenBy(g => g.Key.CurrencyCode, StringComparer.OrdinalIgnoreCase))
        {
            var minorUnits = activeCurrencies.GetValueOrDefault(dayGrp.Key.CurrencyCode, 2);
            var hasRev = dayGrp.Any(x => x.HasRevenueEvidence);
            var hasCost = dayGrp.Any(x => x.HasAuthoritativeCostEvidence);
            var hasEst = dayGrp.Any(x => x.HasEstimatedCostEvidence);
            decimal? dRev = hasRev ? RoundCurrency(dayGrp.Sum(x => x.NetOperatingRevenue), minorUnits) : null;
            decimal? dCost = hasCost ? RoundCurrency(dayGrp.Sum(x => x.TotalAuthoritativeCost), minorUnits) : null;
            decimal? dEst = hasEst ? RoundCurrency(dayGrp.Sum(x => x.TotalEstimatedCost), minorUnits) : null;

            var (comp, contrib, _, _, _, _) =
                EvaluateContributionCompleteness(hasRev, dRev, hasCost, dCost, dEst, minorUnits);

            result.DailyTrends.Add(new ProfitabilityDailyTrendPointDto
            {
                DateUtc = dayGrp.Key.DateUtc,
                CurrencyCode = dayGrp.Key.CurrencyCode,
                HasRevenueEvidence = hasRev,
                HasAuthoritativeCostEvidence = hasCost,
                HasEstimatedCostEvidence = hasEst,
                CompletenessStatus = comp,
                OperatingRevenue = dRev,
                AuthoritativeCost = dCost,
                AuthoritativeContribution = contrib,
                EstimatedCost = dEst
            });
        }

        // ─────────────────────────────────────────────────────────────────────────
        // 11. Valuation Coverage Matrix
        // ─────────────────────────────────────────────────────────────────────────
        result.CoverageMatrix.Add(new ValuationCoverageCategoryDto
        {
            Category = "Commercial Operating Revenue (Invoices & Credit Notes)",
            Status = authInvoices + authCredits > 0 ? "Authoritative" : "Unavailable",
            AuthoritativeRecordCount = authInvoices + authCredits,
            EstimatedRecordCount = unresolvedTaxCredits,
            MissingOrInvalidCurrencyCount = invalidCurrencyInvoices + invalidCurrencyCredits,
            Notes = "Tax-excluded SubtotalAmount on Issued/Posted invoices less resolved credit-note revenue deductions. Partial credits on taxable invoices without tax split are disclosed as UnresolvedTaxCreditNotes."
        });

        result.CoverageMatrix.Add(new ValuationCoverageCategoryDto
        {
            Category = "Direct Buy-Side Transportation Costs",
            Status = authTransportCount > 0 ? "Authoritative" : estTransportCount > 0 ? "EstimatedOnly" : "Unavailable",
            AuthoritativeRecordCount = authTransportCount,
            EstimatedRecordCount = estTransportCount,
            MissingOrInvalidCurrencyCount = invalidCurrencyTransport,
            Notes = "Lifecycle-deduplicated ActualConfirmed/Invoiced/Reconciled/Disputed carrier charges + adjustments; Estimated quotes excluded whenever any authoritative charge exists in any period."
        });

        result.CoverageMatrix.Add(new ValuationCoverageCategoryDto
        {
            Category = "Facility Workforce Labor Costs (Shared Pool)",
            Status = authLaborCount > 0 ? "Authoritative" : "Unavailable",
            AuthoritativeRecordCount = authLaborCount,
            EstimatedRecordCount = 0,
            MissingOrInvalidCurrencyCount = missingLaborCurrencyCount,
            Notes = "Authoritative WorkerTaskExecutionLogs (preserving MixedCurrencyPartitioned worker-days) allocated daily via SHARED_LABOR_ACTIVITY_COUNT_V2 with exact currency minor-unit conservation."
        });

        result.CoverageMatrix.Add(new ValuationCoverageCategoryDto
        {
            Category = "Workforce Idle Time Costs",
            Status = authIdleCount > 0 ? "Authoritative" : estIdleCount > 0 ? "EstimatedOnly" : "Unavailable",
            AuthoritativeRecordCount = authIdleCount,
            EstimatedRecordCount = estIdleCount,
            MissingOrInvalidCurrencyCount = unpricedOrAmbiguousIdleCount,
            Notes = "ScheduledBreak excluded. Authoritative interval-time wages separated from bounded ±12h EstimatedWorkerNearestTask12h; boundary-spanning/equal-distance ambiguous intervals excluded."
        });

        result.CoverageMatrix.Add(new ValuationCoverageCategoryDto
        {
            Category = "Facility Overhead, Rent & Depreciation",
            Status = "Unavailable",
            AuthoritativeRecordCount = 0,
            EstimatedRecordCount = 0,
            MissingOrInvalidCurrencyCount = 0,
            Notes = "Not yet captured in an operational GL cost ledger; disclosed transparently rather than fabricated as zero."
        });

        return result;
    }

    // ═══════════════════════════════════════════════════════════════════════════
    // Canonical Accounting & Allocation Helpers (Internal for Exact Unit Testing)
    // ═══════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// P755-F01: Authoritative credit-note tax breakdown aligned with CbmsQueueService.ResolveCreditNoteTaxBreakdown.
    /// Never fabricates historical tax splits on partial credits against taxable invoices.
    /// </summary>
    internal static (bool IsResolved, decimal RevenueDeduction, decimal TaxReversal) ResolveCreditNoteTaxSplit(
        CreditNote creditNote,
        Invoice originalInvoice)
    {
        if (originalInvoice.TaxRate == 0m && originalInvoice.TaxAmount == 0m)
        {
            return (true, creditNote.TotalAmount, 0m);
        }

        if (Math.Abs(creditNote.TotalAmount - originalInvoice.TotalAmount) <= 0.0001m)
        {
            return (true, originalInvoice.SubtotalAmount, originalInvoice.TaxAmount);
        }

        // Partial credit note against a taxable invoice without persisted subtotal/tax fields -> UNRESOLVED
        return (false, 0m, 0m);
    }

    private sealed record CanonicalCarrierCharge(
        Guid ClientId,
        Guid FacilityId,
        Guid ShipmentId,
        DateTime AssessedAtUtc,
        string Currency,
        decimal TotalAmount);

    /// <summary>
    /// P755-F02: Deduplicates CarrierCostRecord lifecycle replacements (ActualConfirmed -> Invoiced -> Reconciled)
    /// while preserving independent additive charge components (distinct PackageId or distinct non-empty CarrierInvoiceNumber)
    /// and including deduplicated CarrierCostAdjustments.
    /// </summary>
    private static (List<CanonicalCarrierCharge> Authoritative, List<CanonicalCarrierCharge> Estimated, int InvalidCurrencyCount)
        DeduplicateCarrierCostRecords(
            List<CarrierCostRecord> records,
            HashSet<Guid> shipmentsWithAnyAuthoritativeCost,
            Dictionary<string, int> activeCurrencies)
    {
        var authoritative = new List<CanonicalCarrierCharge>();
        var estimated = new List<CanonicalCarrierCharge>();
        int invalidCurr = 0;

        static int LifecyclePrecedence(CarrierCostStatus status) => status switch
        {
            CarrierCostStatus.Reconciled => 5,
            CarrierCostStatus.Disputed => 4,
            CarrierCostStatus.Invoiced => 3,
            CarrierCostStatus.ActualConfirmed => 2,
            CarrierCostStatus.Estimated => 1,
            _ => 0
        };

        var validRecords = new List<CarrierCostRecord>();
        foreach (var r in records)
        {
            if (!IsValidActiveCurrency(r.Currency, activeCurrencies))
            {
                invalidCurr++;
                continue;
            }
            validRecords.Add(r);
        }

        // Group authoritative records by (ShipmentId, PackageId, CarrierCode) first;
        // if multiple distinct non-empty CarrierInvoiceNumbers exist within that slot, treat each invoice as an independent additive charge.
        var authByShipPkg = validRecords
            .Where(r => r.Status != CarrierCostStatus.Estimated)
            .GroupBy(r => (r.ShipmentId, r.PackageId, Carrier: r.CarrierCode.Trim().ToUpperInvariant()));

        foreach (var slot in authByShipPkg)
        {
            var distinctInvoices = slot
                .Where(r => !string.IsNullOrWhiteSpace(r.CarrierInvoiceNumber))
                .Select(r => r.CarrierInvoiceNumber!.Trim().ToUpperInvariant())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            IEnumerable<IGrouping<string, CarrierCostRecord>> componentGroups = distinctInvoices.Count > 1
                // Multiple distinct carrier invoices on same shipment/package -> preserve independent additive charges (exclude uninvoiced ActualConfirmed superseded by invoices)
                ? slot.Where(r => !string.IsNullOrWhiteSpace(r.CarrierInvoiceNumber))
                      .GroupBy(r => r.CarrierInvoiceNumber!.Trim().ToUpperInvariant(), StringComparer.OrdinalIgnoreCase)
                // Single lifecycle chain -> collapse ActualConfirmed -> Invoiced -> Reconciled to 1 authoritative winner!
                : slot.GroupBy(_ => "SINGLE_LIFECYCLE");

            foreach (var comp in componentGroups)
            {
                var winner = comp
                    .OrderByDescending(r => LifecyclePrecedence(r.Status))
                    .ThenByDescending(r => r.CostAssessedAtUtc)
                    .ThenBy(r => r.Id)
                    .First();

                // P755-F02-R01: Prevent duplicate adjustment recognition!
                // If winner.TotalCarrierCost already equals the latest adjustment's AdjustedCarrierCost, do NOT add CarrierCostDelta again.
                var dedupAdjs = winner.Adjustments
                    .GroupBy(a => a.Id)
                    .Select(g => g.First())
                    .OrderBy(a => a.AdjustedAtUtc)
                    .ThenBy(a => a.Id)
                    .ToList();

                decimal adjSum = 0m;
                if (dedupAdjs.Count > 0)
                {
                    var latestAdj = dedupAdjs[^1];
                    if (Math.Abs(winner.TotalCarrierCost - latestAdj.AdjustedCarrierCost) > 0.0001m)
                    {
                        adjSum = dedupAdjs.Sum(a => a.CarrierCostDelta);
                    }
                }

                authoritative.Add(new CanonicalCarrierCharge(
                    winner.ClientId,
                    winner.FacilityId,
                    winner.ShipmentId,
                    winner.CostAssessedAtUtc,
                    winner.Currency.Trim().ToUpperInvariant(),
                    winner.TotalCarrierCost + adjSum));
            }
        }

        // Estimated records: ONLY for shipments with ZERO authoritative cost in ANY period; take latest per (ShipmentId, PackageId)
        var estGroups = validRecords
            .Where(r => r.Status == CarrierCostStatus.Estimated && !shipmentsWithAnyAuthoritativeCost.Contains(r.ShipmentId))
            .GroupBy(r => (r.ShipmentId, r.PackageId));

        foreach (var grp in estGroups)
        {
            var winner = grp
                .OrderByDescending(r => r.CostAssessedAtUtc)
                .ThenBy(r => r.Id)
                .First();

            estimated.Add(new CanonicalCarrierCharge(
                winner.ClientId,
                winner.FacilityId,
                winner.ShipmentId,
                winner.CostAssessedAtUtc,
                winner.Currency.Trim().ToUpperInvariant(),
                winner.TotalCarrierCost));
        }

        return (authoritative, estimated, invalidCurr);
    }

    /// <summary>
    /// P755-F02: Exact Phase 7.5.3 bounded ±12h worker-specific nearest-task wage estimator.
    /// Excludes boundary-spanning wage/currency conflicts and equal-distance ties.
    /// </summary>
    private static (decimal? HourlyWageRate, string? CurrencyCode) TryResolveBoundedNearestTaskWage(
        WorkerIdleIntervalRecord idle,
        List<WorkerTaskExecutionLog> workerAuthoritativeLogs)
    {
        if (workerAuthoritativeLogs.Count == 0)
            return (null, null);

        var candidates = workerAuthoritativeLogs
            .Select(l =>
            {
                long distTicks = (l.StartedAtUtc <= idle.EndedAtUtc && l.CompletedAtUtc >= idle.StartedAtUtc)
                    ? 0L
                    : Math.Min(
                        Math.Abs((l.CompletedAtUtc - idle.StartedAtUtc).Ticks),
                        Math.Abs((l.StartedAtUtc - idle.EndedAtUtc).Ticks));
                return (Log: l, DistanceTicks: distTicks);
            })
            .Where(x => TimeSpan.FromTicks(x.DistanceTicks).TotalHours <= IdleEstimationWindowHours)
            .OrderBy(x => x.DistanceTicks)
            .ToList();

        if (candidates.Count == 0)
            return (null, null);

        // Boundary-spanning check (overlapping + immediately bounding before/after)
        var boundarySet = new HashSet<(decimal Wage, string Curr)>();
        foreach (var l in workerAuthoritativeLogs.Where(l => l.StartedAtUtc < idle.EndedAtUtc && l.CompletedAtUtc > idle.StartedAtUtc))
            boundarySet.Add((l.HourlyWageRate, l.CurrencyCode!.Trim().ToUpperInvariant()));

        var latestBefore = workerAuthoritativeLogs
            .Where(l => l.CompletedAtUtc <= idle.StartedAtUtc &&
                        TimeSpan.FromTicks(Math.Abs((idle.StartedAtUtc - l.CompletedAtUtc).Ticks)).TotalHours <= IdleEstimationWindowHours)
            .OrderByDescending(l => l.CompletedAtUtc)
            .FirstOrDefault();
        var earliestAfter = workerAuthoritativeLogs
            .Where(l => l.StartedAtUtc >= idle.EndedAtUtc &&
                        TimeSpan.FromTicks(Math.Abs((l.StartedAtUtc - idle.EndedAtUtc).Ticks)).TotalHours <= IdleEstimationWindowHours)
            .OrderBy(l => l.StartedAtUtc)
            .FirstOrDefault();

        if (latestBefore != null && earliestAfter != null)
        {
            boundarySet.Add((latestBefore.HourlyWageRate, latestBefore.CurrencyCode!.Trim().ToUpperInvariant()));
            boundarySet.Add((earliestAfter.HourlyWageRate, earliestAfter.CurrencyCode!.Trim().ToUpperInvariant()));
        }

        if (boundarySet.Count > 1)
            return (null, null); // Ambiguous boundary-spanning wage/currency conflict

        // Equal-distance tie check
        var minDist = candidates[0].DistanceTicks;
        var tiedDistinct = candidates
            .Where(c => c.DistanceTicks == minDist)
            .Select(c => (c.Log.HourlyWageRate, c.Log.CurrencyCode!.Trim().ToUpperInvariant()))
            .Distinct()
            .ToList();

        if (tiedDistinct.Count > 1)
            return (null, null); // Ambiguous equal-distance tie

        var chosen = candidates[0].Log;
        return (chosen.HourlyWageRate, chosen.CurrencyCode!.Trim().ToUpperInvariant());
    }

    private static (
        string CompletenessStatus,
        decimal? AuthoritativeContribution,
        decimal? PartialMarginPercent,
        decimal? CostToServeRatioPercent,
        decimal? EstimatedAdjustedContribution,
        decimal? EstimatedAdjustedMarginPercent)
        EvaluateContributionCompleteness(
            bool hasRevenue,
            decimal? opRev,
            bool hasAuthCost,
            decimal? authCost,
            decimal? estCost,
            int minorUnits)
    {
        if (!hasRevenue && !hasAuthCost && !estCost.HasValue)
            return ("NoData", null, null, null, null, null);

        if (!hasRevenue)
        {
            if (hasAuthCost)
            {
                var c = RoundCurrency(-authCost!.Value, minorUnits);
                var ec = estCost.HasValue ? RoundCurrency(c - estCost.Value, minorUnits) : (decimal?)null;
                return ("MissingRevenue", c, null, null, ec, null);
            }
            return ("EstimatedOnly", null, null, null, estCost.HasValue ? RoundCurrency(-estCost.Value, minorUnits) : null, null);
        }

        var revVal = opRev!.Value;
        if (revVal < 0m)
        {
            decimal? c = hasAuthCost ? RoundCurrency(revVal - authCost!.Value, minorUnits) : revVal;
            decimal? ec = estCost.HasValue ? RoundCurrency(c.Value - estCost.Value, minorUnits) : null;
            return ("NegativeNetRevenue", c, null, null, ec, null);
        }

        if (revVal == 0m)
        {
            decimal? c = hasAuthCost ? RoundCurrency(-authCost!.Value, minorUnits) : 0m;
            decimal? ec = estCost.HasValue ? RoundCurrency(c.Value - estCost.Value, minorUnits) : null;
            return ("ExplicitZeroRevenue", c, null, null, ec, null);
        }

        if (!hasAuthCost)
        {
            decimal? ec = estCost.HasValue ? RoundCurrency(revVal - estCost.Value, minorUnits) : null;
            decimal? em = ec.HasValue ? Math.Round(ec.Value / revVal * 100m, 2, MidpointRounding.AwayFromZero) : null;
            return ("IncompleteNoCostEvidence", null, null, null, ec, em);
        }

        var contrib = RoundCurrency(revVal - authCost!.Value, minorUnits);
        var partialMargin = Math.Round(contrib / revVal * 100m, 2, MidpointRounding.AwayFromZero);
        var ctsRatio = Math.Round(authCost.Value / revVal * 100m, 2, MidpointRounding.AwayFromZero);
        decimal? estAdj = estCost.HasValue ? RoundCurrency(contrib - estCost.Value, minorUnits) : null;
        decimal? estAdjMargin = estAdj.HasValue ? Math.Round(estAdj.Value / revVal * 100m, 2, MidpointRounding.AwayFromZero) : null;

        return ("PartialContribution", contrib, partialMargin, ctsRatio, estAdj, estAdjMargin);
    }

    /// <summary>
    /// P755-F03: Allocates <paramref name="totalPool"/> across <paramref name="weights"/> using deterministic
    /// largest-remainder rounding at exact currency <paramref name="minorUnits"/> precision (e.g. 0 for JPY, 2 for NPR/USD/EUR, 3 for KWD)
    /// so that Sum(Allocated) == totalPool exactly whenever totalWeight &gt; 0 (zero residual).
    /// </summary>
    internal static Dictionary<Guid, decimal> AllocateWithConservation(
        decimal totalPool,
        Dictionary<Guid, decimal> weights,
        int minorUnits = 2)
    {
        var allocated = new Dictionary<Guid, decimal>();
        if (totalPool <= 0m || weights.Count == 0)
            return allocated;

        var positiveWeights = weights
            .Where(kv => kv.Value > 0m)
            .OrderBy(kv => kv.Key)
            .ToList();

        var totalWeight = positiveWeights.Sum(kv => kv.Value);
        if (totalWeight <= 0m)
            return allocated;

        var scale = (decimal)Math.Pow(10, Math.Clamp(minorUnits, 0, 4));
        var totalMinorUnits = (long)Math.Round(totalPool * scale, 0, MidpointRounding.AwayFromZero);
        var entries = new List<(Guid ClientId, long FloorUnits, decimal Remainder)>(positiveWeights.Count);
        long assignedUnits = 0;

        foreach (var (clientId, weight) in positiveWeights)
        {
            var exactUnits = totalMinorUnits * (weight / totalWeight);
            var floorUnits = (long)Math.Floor(exactUnits);
            var remainder = exactUnits - floorUnits;
            entries.Add((clientId, floorUnits, remainder));
            assignedUnits += floorUnits;
        }

        var leftoverUnits = totalMinorUnits - assignedUnits;
        var orderedForRemainder = entries
            .OrderByDescending(e => e.Remainder)
            .ThenBy(e => e.ClientId)
            .ToList();

        var finalUnits = entries.ToDictionary(e => e.ClientId, e => e.FloorUnits);
        for (int i = 0; i < leftoverUnits && i < orderedForRemainder.Count; i++)
        {
            finalUnits[orderedForRemainder[i].ClientId] += 1;
        }

        foreach (var (clientId, units) in finalUnits)
        {
            allocated[clientId] = units / scale;
        }

        return allocated;
    }

    private static decimal RoundCurrency(decimal value, int minorUnits)
        => Math.Round(value, Math.Clamp(minorUnits, 0, 4), MidpointRounding.AwayFromZero);

    private async Task<Dictionary<string, int>> LoadActiveCurrenciesWithMinorUnitsAsync(CancellationToken cancellationToken)
    {
        var list = await _dbContext.Currencies
            .AsNoTracking()
            .Where(c => c.IsActive)
            .Select(c => new { c.CurrencyCode, c.MinorUnits })
            .ToListAsync(cancellationToken);

        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in list)
        {
            if (!string.IsNullOrWhiteSpace(c.CurrencyCode))
                map[c.CurrencyCode.Trim().ToUpperInvariant()] = Math.Clamp(c.MinorUnits, 0, 4);
        }
        return map;
    }

    private static bool IsValidActiveCurrency(string? currencyCode, Dictionary<string, int> activeCurrencies)
    {
        if (string.IsNullOrWhiteSpace(currencyCode)) return false;
        var trimmed = currencyCode.Trim().ToUpperInvariant();
        if (trimmed.Length != 3 || !trimmed.All(char.IsLetter)) return false;
        return activeCurrencies.ContainsKey(trimmed);
    }

    private async Task<(string? Tz, string? LocalDate, string? Country, string? DefaultCurrency)> LoadFacilityMetadataAsync(
        Guid? facilityId,
        DateTime nowUtc,
        Dictionary<string, int> activeCurrencies,
        CancellationToken cancellationToken)
    {
        if (!facilityId.HasValue) return (null, null, null, null);
        var fac = await _dbContext.Facilities
            .AsNoTracking()
            .FirstOrDefaultAsync(f => f.Id == facilityId.Value, cancellationToken);
        if (fac == null) return (null, null, null, null);

        string? localDate = null;
        var (tzInfo, isTzValid, _) = WorkforceScheduleContextResolver.TryResolveTimeZoneInfo(fac.Timezone);
        if (isTzValid && tzInfo != null)
        {
            localDate = TimeZoneInfo.ConvertTimeFromUtc(nowUtc, tzInfo).ToString("yyyy-MM-dd");
        }

        var resolvedCurrency = await WorkforceScheduleContextResolver.ResolveFacilityReportingCurrencyAsync(
            _dbContext, facilityId.Value, cancellationToken);
        if (resolvedCurrency == null && IsValidActiveCurrency(fac.DefaultCurrencyCode, activeCurrencies))
            resolvedCurrency = fac.DefaultCurrencyCode!.Trim().ToUpperInvariant();

        return (fac.Timezone, localDate, fac.CountryCode, resolvedCurrency);
    }

    private static (DateTime Start, DateTime End, DateTime EndExclusive) NormalizeAndValidateWindow(
        DateTime startDateUtc,
        DateTime endDateUtc)
    {
        var start = DateTime.SpecifyKind(startDateUtc.Date, DateTimeKind.Utc);
        var end = DateTime.SpecifyKind(endDateUtc.Date, DateTimeKind.Utc);
        if (end < start)
            throw new ValidationException("EndDateUtc", "EndDateUtc cannot be earlier than StartDateUtc.");
        if ((end - start).TotalDays > 366)
            throw new ValidationException("DateRange", "Reporting period cannot exceed 366 days.");
        return (start, end, end.AddDays(1));
    }
}
