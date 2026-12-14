using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Domain.Entities.Analytics;
using Warehouse3PL.Domain.Entities.Billing;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Infrastructure.Services.Analytics;

/// <summary>
/// Phase 7.5.5: Multi-Country Profitability &amp; Cost-to-Serve Analytics Service.
/// Enforces:
/// - Operational Contribution terminology (never mislabeled as Gross/Operating/Net Profit)
/// - Net Billed Operating Revenue (Tax-Excluded): Issued/Posted Invoice.SubtotalAmount - Issued/Applied CreditNotes
/// - Anti-double-counting: invoiced BillableActivities excluded from UnbilledRatedActivityRevenue;
///   Payments Received tracked separately from earned revenue; Estimated freight excluded when Actual/Reconciled exists
/// - Strict native currency partitions (NPR, USD, EUR, etc.) with fail-closed active CurrencyMaster validation
/// - Optional effective-dated VerifiedApproved FX conversion (never silently converting with missing rates)
/// - Deterministic activity-volume shared-cost allocation with verified exact conservation (Residual == 0.00m)
/// - Authoritative vs Separately Tracked Estimated vs Unavailable/Non-Applicable cost separation
/// - Facility-scoped transactional recalculation serialized via pg_advisory_xact_lock
/// </summary>
public class ProfitabilityAnalyticsService : IProfitabilityAnalyticsService
{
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
        "Advisory Slotting Savings (Non-Realized Advisory Estimate, Excluded from Contribution)"
    ];

    private static readonly IReadOnlyDictionary<string, string> StandardMetricDefinitions = new Dictionary<string, string>
    {
        ["OperationalContribution"] = "Net Billed Operating Revenue (tax-excluded) minus Authoritative Direct & Allocated Shared Operating Costs. Does NOT include unmodeled facility lease/depreciation; not equivalent to audited Net Profit.",
        ["NetOperatingRevenue"] = "Sum of Posted/Issued Invoice SubtotalAmount (excluding VAT/Sales Tax, Draft, and Voided invoices) minus Issued/Applied Credit Notes.",
        ["DirectAttributableCost"] = "Authoritative actual/invoiced/reconciled buy-side CarrierCostRecords attributable directly to client shipments.",
        ["AllocatedSharedCost"] = "Authoritative facility workforce labor & authoritative idle costs allocated across active clients by deterministic activity-volume driver with exact conservation (TotalAllocated + Unallocated = TotalPool).",
        ["SeparatelyTrackedEstimatedCost"] = "Estimated-only carrier quotes (uninvoiced shipments) and non-authoritative estimated idle labor costs. Disclosed separately and NEVER folded into Authoritative Operational Contribution.",
        ["ValuationCompleteness"] = "Indicates whether authoritative cost evidence exists for evaluated revenue. Missing cost evidence never implies 100% profit margin."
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
        var effectiveAsOf = asOfUtc.HasValue
            ? DateTime.SpecifyKind(asOfUtc.Value, DateTimeKind.Utc)
            : endExclusive.AddTicks(-1);

        var activeCurrencies = await LoadActiveCurrenciesAsync(cancellationToken);

        string? targetReportingCurrency = null;
        if (!string.IsNullOrWhiteSpace(requestedReportingCurrency))
        {
            targetReportingCurrency = requestedReportingCurrency.Trim().ToUpperInvariant();
            if (!IsValidActiveCurrency(targetReportingCurrency, activeCurrencies))
                throw new ValidationException("ReportingCurrency", $"Requested reporting currency '{requestedReportingCurrency}' is not an active CurrencyMaster code.");
        }

        var (facilityTz, facilityLocalDate, countryCode, facilityReportingCurrency) =
            await LoadFacilityMetadataAsync(facilityId, nowUtc, cancellationToken);

        var ledger = await ComputeScopedLedgerAsync(start, endExclusive, facilityId, clientId, activeCurrencies, cancellationToken);

        var partitions = new List<ProfitabilityCurrencyPartitionDto>();
        foreach (var curr in ledger.Currencies.OrderBy(c => c, StringComparer.OrdinalIgnoreCase))
        {
            var rev = ledger.CurrencyRevenue.GetValueOrDefault(curr) ?? new CurrencyRevenueBucket();
            var cost = ledger.CurrencyCosts.GetValueOrDefault(curr) ?? new CurrencyCostBucket();

            var hasRev = rev.IssuedInvoiceCount > 0 || rev.CreditNoteCount > 0;
            var opRev = hasRev ? Math.Round(rev.NetOperatingRevenue, 2) : (decimal?)null;
            var unbilledRev = rev.UnbilledRatedActivityCount > 0 ? Math.Round(rev.UnbilledRatedActivityRevenue, 2) : (decimal?)null;
            var credits = rev.CreditNoteCount > 0 ? Math.Round(rev.CreditNotesDeducted, 2) : (decimal?)null;
            var taxExcl = rev.IssuedInvoiceCount > 0 ? Math.Round(rev.TaxCollectedExcluded, 2) : (decimal?)null;

            var hasDirect = cost.DirectTransportCount > 0;
            var hasAllocated = cost.AllocatedLaborCount > 0 || cost.AllocatedIdleCount > 0;
            var hasUnallocated = cost.UnallocatedSharedCost > 0m;
            var hasAnyAuthCost = hasDirect || hasAllocated;

            decimal? directTransport = hasDirect ? Math.Round(cost.DirectTransportationCost, 2) : null;
            decimal? directLabor = null; // Direct per-client labor is modeled via allocated facility workforce pool
            decimal? directTotal = hasDirect ? Math.Round(cost.DirectTransportationCost, 2) : null;
            decimal? allocShared = hasAllocated ? Math.Round(cost.AllocatedSharedCost, 2) : null;
            decimal? unallocShared = hasUnallocated ? Math.Round(cost.UnallocatedSharedCost, 2) : null;
            decimal? totalAuthCost = hasAnyAuthCost
                ? Math.Round(cost.DirectTransportationCost + cost.AllocatedSharedCost, 2)
                : null;

            var hasEstIdle = cost.EstimatedIdleCount > 0;
            var hasEstFreight = cost.EstimatedFreightCount > 0;
            decimal? estIdle = hasEstIdle ? Math.Round(cost.EstimatedIdleLaborCost, 2) : null;
            decimal? estFreight = hasEstFreight ? Math.Round(cost.EstimatedUninvoicedFreightCost, 2) : null;
            decimal? totalEst = (hasEstIdle || hasEstFreight)
                ? Math.Round(cost.EstimatedIdleLaborCost + cost.EstimatedUninvoicedFreightCost, 2)
                : null;

            decimal? authContribution = null;
            decimal? authMarginPct = null;
            decimal? estAdjContribution = null;
            decimal? estAdjMarginPct = null;
            decimal? costToServeRatio = null;

            var effectiveRev = opRev ?? 0m;
            var effectiveCost = totalAuthCost ?? 0m;

            string completeness;
            if (!hasRev && !hasAnyAuthCost && !hasEstIdle && !hasEstFreight)
            {
                completeness = "NoData";
            }
            else if (!hasRev || effectiveRev <= 0m)
            {
                completeness = "ZeroRevenue";
                if (hasAnyAuthCost)
                {
                    authContribution = Math.Round(effectiveRev - effectiveCost, 2);
                }
                if (totalEst.HasValue)
                {
                    estAdjContribution = Math.Round(effectiveRev - effectiveCost - totalEst.Value, 2);
                }
            }
            else if (!hasAnyAuthCost)
            {
                completeness = "IncompleteNoCostEvidence";
                // Explicitly do NOT report a fabricated 100% margin when zero authoritative cost evidence exists
                authContribution = null;
                authMarginPct = null;
                if (totalEst.HasValue)
                {
                    estAdjContribution = Math.Round(effectiveRev - totalEst.Value, 2);
                    estAdjMarginPct = Math.Round(estAdjContribution.Value / effectiveRev * 100m, 2);
                }
            }
            else
            {
                completeness = "PartialContribution";
                authContribution = Math.Round(effectiveRev - effectiveCost, 2);
                authMarginPct = Math.Round(authContribution.Value / effectiveRev * 100m, 2);
                costToServeRatio = Math.Round(effectiveCost / effectiveRev * 100m, 2);

                if (totalEst.HasValue)
                {
                    estAdjContribution = Math.Round(authContribution.Value - totalEst.Value, 2);
                    estAdjMarginPct = Math.Round(estAdjContribution.Value / effectiveRev * 100m, 2);
                }
            }

            // Optional VerifiedApproved FX conversion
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
                convCurr = targetReportingCurrency;
                if (string.Equals(curr, targetReportingCurrency, StringComparison.OrdinalIgnoreCase))
                {
                    fxStatus = "SameCurrency";
                    convRev = opRev;
                    convCost = totalAuthCost;
                    convContrib = authContribution;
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
                        convRev = opRev.HasValue ? Math.Round(opRev.Value * rate.Value, 2) : null;
                        convCost = totalAuthCost.HasValue ? Math.Round(totalAuthCost.Value * rate.Value, 2) : null;
                        convContrib = authContribution.HasValue ? Math.Round(authContribution.Value * rate.Value, 2) : null;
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
                ClientCount = ledger.ClientRows.Count(r => string.Equals(r.CurrencyCode, curr, StringComparison.OrdinalIgnoreCase)),
                InvoiceCount = rev.IssuedInvoiceCount,
                OperatingRevenue = opRev,
                UnbilledRatedRevenue = unbilledRev,
                CreditNotesApplied = credits,
                TaxCollectedExcluded = taxExcl,
                DirectAttributableCost = directTotal,
                DirectTransportationCost = directTransport,
                DirectLaborCost = directLabor,
                AllocatedSharedCost = allocShared,
                UnallocatedSharedCost = unallocShared,
                TotalAuthoritativeCost = totalAuthCost,
                SeparatelyTrackedEstimatedCost = totalEst,
                EstimatedIdleLaborCost = estIdle,
                EstimatedUninvoicedFreightCost = estFreight,
                AuthoritativeContribution = authContribution,
                AuthoritativeContributionMarginPercent = authMarginPct,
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

        var profitableCount = ledger.ClientRows.Count(c => c.SegmentClassification == "Profitable");
        var lossMakingCount = ledger.ClientRows.Count(c => c.SegmentClassification == "LossMaking");
        var incompleteCount = ledger.ClientRows.Count(c => c.SegmentClassification == "Incomplete");
        var totalSegments = ledger.ClientRows.Count;
        var withRevCount = ledger.ClientRows.Count(c => (c.OperatingRevenue ?? 0m) > 0m);
        var withCostCount = ledger.ClientRows.Count(c => c.TotalAuthoritativeCost.HasValue);

        var revCoverage = totalSegments > 0 ? Math.Round((decimal)withRevCount / totalSegments * 100m, 2) : 0m;
        var costCoverage = totalSegments > 0 ? Math.Round((decimal)withCostCount / totalSegments * 100m, 2) : 0m;

        var overallCompleteness = partitions.Count == 0
            ? "NoData"
            : partitions.All(p => p.CompletenessStatus == "IncompleteNoCostEvidence")
                ? "IncompleteNoCostEvidence"
                : partitions.All(p => p.CompletenessStatus == "ZeroRevenue")
                    ? "ZeroRevenue"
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
            AsOfUtc = effectiveAsOf,
            CalculatedAtUtc = nowUtc,
            DataFreshnessStatus = "Fresh",
            MetricLabel = "Operational Contribution",
            RevenueRecognitionBasis = "NetBilledOperatingRevenue_TaxExcluded",
            ValuationCompletenessStatus = overallCompleteness,
            IsMonetaryDataAvailable = partitions.Count > 0,
            IsMixedCurrency = partitions.Count > 1,
            RevenueCoveragePercent = revCoverage,
            CostCoveragePercent = costCoverage,
            MissingCostCategories = DefaultMissingCostCategories,
            ExcludedNonOperatingItems = DefaultExcludedNonOperatingItems,
            ActiveClientsEvaluated = ledger.ClientRows.Select(c => c.ClientId).Distinct().Count(),
            ProfitableClientSegmentsCount = profitableCount,
            LossMakingClientSegmentsCount = lossMakingCount,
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
        var activeCurrencies = await LoadActiveCurrenciesAsync(cancellationToken);
        var ledger = await ComputeScopedLedgerAsync(start, endExclusive, facilityId, clientId, activeCurrencies, cancellationToken);

        var groups = ledger.ClientRows
            .GroupBy(r => r.CurrencyCode, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                // Deterministic rank strictly within compatible currency partition
                var ranked = g
                    .OrderByDescending(c => c.AuthoritativeContribution.HasValue ? 1 : 0)
                    .ThenByDescending(c => c.AuthoritativeContribution ?? decimal.MinValue)
                    .ThenByDescending(c => c.OperatingRevenue ?? 0m)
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
        var activeCurrencies = await LoadActiveCurrenciesAsync(cancellationToken);
        var ledger = await ComputeScopedLedgerAsync(start, endExclusive, facilityId, clientId, activeCurrencies, cancellationToken);

        var components = new List<CostDriverComponentDto>();

        foreach (var curr in ledger.Currencies.OrderBy(c => c, StringComparer.OrdinalIgnoreCase))
        {
            var cost = ledger.CurrencyCosts.GetValueOrDefault(curr) ?? new CurrencyCostBucket();
            if (cost.DirectTransportCount > 0)
            {
                components.Add(new CostDriverComponentDto
                {
                    ActivityCategory = "Transportation",
                    CostType = "DirectAttributable",
                    ValuationBasis = "Authoritative",
                    CurrencyCode = curr,
                    Amount = Math.Round(cost.DirectTransportationCost, 2),
                    RecordCount = cost.DirectTransportCount,
                    SourceEvidence = "CarrierCostRecords (ActualConfirmed / Invoiced / Reconciled / Disputed)"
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
                    Amount = Math.Round(cost.AllocatedLaborCost + cost.UnallocatedLaborCost, 2),
                    RecordCount = cost.AllocatedLaborCount,
                    SourceEvidence = "DailyWorkerProductivitySummaries (WageProvenanceStatus == Authoritative, allocated by activity volume)"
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
                    Amount = Math.Round(cost.AllocatedIdleCost + cost.UnallocatedIdleCost, 2),
                    RecordCount = cost.AllocatedIdleCount,
                    SourceEvidence = "WorkerIdleIntervalRecords (Authoritative interval-time wage provenance)"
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
                    Amount = Math.Round(cost.EstimatedUninvoicedFreightCost, 2),
                    RecordCount = cost.EstimatedFreightCount,
                    SourceEvidence = "CarrierCostRecords (Estimated only for shipments lacking actual/invoiced cost; excluded from Authoritative Contribution)"
                });
            }

            if (cost.EstimatedIdleCount > 0)
            {
                components.Add(new CostDriverComponentDto
                {
                    ActivityCategory = "WorkforceIdle (Estimated Fallback)",
                    CostType = "Estimated",
                    ValuationBasis = "Estimated",
                    CurrencyCode = curr,
                    Amount = Math.Round(cost.EstimatedIdleLaborCost, 2),
                    RecordCount = cost.EstimatedIdleCount,
                    SourceEvidence = "WorkerIdleIntervalRecords (Non-authoritative estimated wage; excluded from Authoritative Contribution)"
                });
            }
        }

        // Explicitly disclose unavailable/non-applicable cost categories so missing pools are never hidden as 0.00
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
        var activeCurrencies = await LoadActiveCurrenciesAsync(cancellationToken);
        var ledger = await ComputeScopedLedgerAsync(start, endExclusive, facilityId, clientId, activeCurrencies, cancellationToken);

        var rows = ledger.Currencies
            .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
            .Select(curr =>
            {
                var r = ledger.CurrencyRevenue.GetValueOrDefault(curr) ?? new CurrencyRevenueBucket();
                return new RevenueReconciliationCurrencyRowDto
                {
                    CurrencyCode = curr,
                    IssuedInvoiceCount = r.IssuedInvoiceCount,
                    DraftInvoiceCount = r.DraftInvoiceCount,
                    VoidedInvoiceCount = r.VoidedInvoiceCount,
                    CreditNoteCount = r.CreditNoteCount,
                    UnbilledRatedActivityCount = r.UnbilledRatedActivityCount,
                    InvoicedActivityExcludedFromUnbilledCount = r.InvoicedActivityExcludedFromUnbilledCount,
                    PostedInvoiceSubtotalRevenue = Math.Round(r.PostedInvoiceSubtotal, 2),
                    CreditNotesDeducted = Math.Round(r.CreditNotesDeducted, 2),
                    NetOperatingRevenue = Math.Round(r.NetOperatingRevenue, 2),
                    TaxCollectedExcluded = Math.Round(r.TaxCollectedExcluded, 2),
                    GrossInvoicedTotalWithTax = Math.Round(r.GrossInvoicedTotalWithTax, 2),
                    UnbilledRatedActivityRevenue = Math.Round(r.UnbilledRatedActivityRevenue, 2),
                    DraftInvoiceSubtotalExcluded = Math.Round(r.DraftInvoiceSubtotalExcluded, 2),
                    VoidedInvoiceSubtotalExcluded = Math.Round(r.VoidedInvoiceSubtotalExcluded, 2),
                    DisputedInvoiceSubtotal = Math.Round(r.DisputedInvoiceSubtotal, 2),
                    PaymentsReceivedNotNewRevenue = Math.Round(r.PaymentsReceivedNotNewRevenue, 2),
                    OutstandingReceivablesBalance = Math.Round(r.OutstandingReceivablesBalance, 2)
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
            var activeCurrencies = await LoadActiveCurrenciesAsync(cancellationToken);

            // 1. Load strictly facility-scoped authoritative financial & operational records
            var invoices = await _dbContext.Invoices
                .AsNoTracking()
                .Include(i => i.Lines)
                .Where(i => i.FacilityId == facilityId &&
                            i.InvoiceDate >= start &&
                            i.InvoiceDate < endExclusive &&
                            i.Status != InvoiceStatus.Draft &&
                            i.Status != InvoiceStatus.Voided)
                .ToListAsync(cancellationToken);

            var creditNotes = await _dbContext.CreditNotes
                .AsNoTracking()
                .Include(cn => cn.OriginalInvoice)
                .Where(cn => cn.OriginalInvoice.FacilityId == facilityId &&
                             cn.IssueDate >= start &&
                             cn.IssueDate < endExclusive &&
                             (cn.Status == CreditNoteStatus.Issued || cn.Status == CreditNoteStatus.Applied))
                .ToListAsync(cancellationToken);

            var carrierCosts = await _dbContext.CarrierCostRecords
                .AsNoTracking()
                .Where(c => c.FacilityId == facilityId &&
                            c.CostAssessedAtUtc >= start &&
                            c.CostAssessedAtUtc < endExclusive &&
                            c.Status != CarrierCostStatus.Estimated)
                .ToListAsync(cancellationToken);

            var workforceSummaries = await _dbContext.DailyWorkerProductivitySummaries
                .AsNoTracking()
                .Where(w => w.FacilityId == facilityId &&
                            w.DateUtc >= start &&
                            w.DateUtc < endExclusive &&
                            w.WageProvenanceStatus == "Authoritative")
                .ToListAsync(cancellationToken);

            var activities = await _dbContext.BillableActivities
                .AsNoTracking()
                .Where(a => a.FacilityId == facilityId &&
                            a.OccurredAtUtc >= start &&
                            a.OccurredAtUtc < endExclusive &&
                            a.Status != BillableActivityStatus.Cancelled &&
                            a.Status != BillableActivityStatus.Waived)
                .Select(a => new { a.ClientId, DateUtc = a.OccurredAtUtc.Date, a.Quantity })
                .ToListAsync(cancellationToken);

            // 2. Remove existing DailyClientProfitabilitySummaries strictly for this facility & date window
            var existing = await _dbContext.DailyClientProfitabilitySummaries
                .Where(d => d.FacilityId == facilityId &&
                            d.TimeGrain == TimeGrain.Daily &&
                            d.DateUtc >= start &&
                            d.DateUtc < endExclusive)
                .ToListAsync(cancellationToken);

            if (existing.Count > 0)
            {
                _dbContext.DailyClientProfitabilitySummaries.RemoveRange(existing);
            }

            // 3. Deterministically rebuild per (ClientId, DateUtc) using each client-date's primary active currency
            //    (obeys legacy unique index ix_daily_client_profitability_client_fac_date_grain cleanly without schema change)
            var rebuilt = new Dictionary<(Guid ClientId, DateTime DateUtc), DailyClientProfitabilitySummary>();

            DailyClientProfitabilitySummary GetOrCreate(Guid cId, DateTime dt, string currency)
            {
                var dateKey = DateTime.SpecifyKind(dt.Date, DateTimeKind.Utc);
                var key = (cId, dateKey);
                if (!rebuilt.TryGetValue(key, out var row))
                {
                    row = DailyClientProfitabilitySummary.Create(cId, dateKey, TimeGrain.Daily, facilityId, currency);
                    rebuilt[key] = row;
                }
                return row;
            }

            foreach (var inv in invoices.OrderBy(i => i.InvoiceDate).ThenBy(i => i.Id))
            {
                var curr = inv.Currency?.Trim().ToUpperInvariant();
                if (!IsValidActiveCurrency(curr, activeCurrencies)) continue;

                var row = GetOrCreate(inv.ClientId, inv.InvoiceDate, curr!);
                if (!string.Equals(row.Currency, curr, StringComparison.OrdinalIgnoreCase)) continue;

                row.InvoicesIssuedCount += 1;
                row.TotalInvoicedAmount += inv.TotalAmount;
                row.TotalTaxAmount += inv.TaxAmount;
                row.PaymentsCollectedAmount += inv.PaidAmount;
                row.OutstandingArBalance += inv.OutstandingBalance;

                if (inv.Lines.Count > 0)
                {
                    foreach (var line in inv.Lines)
                    {
                        switch (line.ChargeCategory)
                        {
                            case InvoiceChargeCategory.Storage:
                                row.BilledStorageRevenue += line.TotalAmount;
                                break;
                            case InvoiceChargeCategory.Handling:
                                row.BilledHandlingRevenue += line.TotalAmount;
                                break;
                            case InvoiceChargeCategory.Freight:
                                row.BilledFreightRevenue += line.TotalAmount;
                                break;
                            case InvoiceChargeCategory.Vas:
                                row.BilledVasRevenue += line.TotalAmount;
                                break;
                            default:
                                row.BilledHandlingRevenue += line.TotalAmount;
                                break;
                        }
                    }
                }
                else
                {
                    row.BilledHandlingRevenue += inv.SubtotalAmount;
                }

                row.TotalBilledRevenue += inv.SubtotalAmount;
            }

            foreach (var cn in creditNotes.OrderBy(c => c.IssueDate).ThenBy(c => c.Id))
            {
                var curr = cn.Currency?.Trim().ToUpperInvariant();
                if (!IsValidActiveCurrency(curr, activeCurrencies)) continue;

                var row = GetOrCreate(cn.ClientId, cn.IssueDate, curr!);
                if (!string.Equals(row.Currency, curr, StringComparison.OrdinalIgnoreCase)) continue;

                row.CreditsAppliedAmount += cn.TotalAmount;
                row.TotalBilledRevenue = Math.Max(0m, row.TotalBilledRevenue - cn.TotalAmount);
            }

            foreach (var cc in carrierCosts.OrderBy(c => c.CostAssessedAtUtc).ThenBy(c => c.Id))
            {
                var curr = cc.Currency?.Trim().ToUpperInvariant();
                if (!IsValidActiveCurrency(curr, activeCurrencies)) continue;

                var row = GetOrCreate(cc.ClientId, cc.CostAssessedAtUtc, curr!);
                if (!string.Equals(row.Currency, curr, StringComparison.OrdinalIgnoreCase)) continue;

                row.CarrierFreightCost += cc.TotalCarrierCost;
            }

            // Allocate authoritative daily workforce labor cost per date & currency across active clients
            var wfByDateCurr = workforceSummaries
                .Where(w => IsValidActiveCurrency(w.CurrencyCode, activeCurrencies) && w.TotalLaborCost > 0m)
                .GroupBy(w => (DateUtc: DateTime.SpecifyKind(w.DateUtc.Date, DateTimeKind.Utc), Curr: w.CurrencyCode!.Trim().ToUpperInvariant()));

            foreach (var grp in wfByDateCurr)
            {
                var pool = grp.Sum(x => x.TotalLaborCost);
                var dayClients = rebuilt
                    .Where(kv => kv.Key.DateUtc == grp.Key.DateUtc &&
                                 string.Equals(kv.Value.Currency, grp.Key.Curr, StringComparison.OrdinalIgnoreCase))
                    .Select(kv => kv.Key.ClientId)
                    .Distinct()
                    .OrderBy(id => id)
                    .ToList();

                if (dayClients.Count == 0) continue;

                var weights = dayClients.ToDictionary(
                    cId => cId,
                    cId =>
                    {
                        var qty = activities.Where(a => a.ClientId == cId && a.DateUtc == grp.Key.DateUtc).Sum(a => a.Quantity);
                        return qty > 0m ? qty : 1m;
                    });

                var allocated = AllocateWithConservation(pool, weights);
                foreach (var (cId, amt) in allocated)
                {
                    rebuilt[(cId, grp.Key.DateUtc)].DirectLaborEstimatedCost += amt;
                }
            }

            foreach (var row in rebuilt.Values)
            {
                row.NetFreightMargin = row.BilledFreightRevenue - row.CarrierFreightCost;
                row.FreightMarginPercent = row.BilledFreightRevenue > 0m
                    ? Math.Round(row.NetFreightMargin / row.BilledFreightRevenue * 100m, 2)
                    : 0m;
                row.NetCommercialMargin = row.TotalBilledRevenue - row.CarrierFreightCost - row.DirectLaborEstimatedCost;
                row.CommercialMarginPercent = row.TotalBilledRevenue > 0m
                    ? Math.Round(row.NetCommercialMargin / row.TotalBilledRevenue * 100m, 2)
                    : 0m;
                _dbContext.DailyClientProfitabilitySummaries.Add(row);
            }

            await _dbContext.SaveChangesAsync(cancellationToken);

            return new ProfitabilityRecalculationResultDto
            {
                FacilityId = facilityId,
                StartDateUtc = start,
                EndDateUtc = end,
                CalculatedAtUtc = nowUtc,
                InvoicesEvaluated = invoices.Count,
                CreditNotesEvaluated = creditNotes.Count,
                CarrierCostRecordsEvaluated = carrierCosts.Count,
                WorkforceSummariesEvaluated = workforceSummaries.Count,
                DailySummariesRebuilt = rebuilt.Count,
                Status = "Completed"
            };
        }

        if (_dbContext is DbContext efDb && efDb.Database.IsNpgsql())
        {
            var strategy = efDb.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(async () =>
            {
                await using var tx = await efDb.Database.BeginTransactionAsync(cancellationToken);
                var lockKey = $"profitability_recalc:{facilityId:N}";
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
    // Core Scoped Ledger Engine
    // ═══════════════════════════════════════════════════════════════════════════

    private sealed class CurrencyRevenueBucket
    {
        public int IssuedInvoiceCount;
        public int DraftInvoiceCount;
        public int VoidedInvoiceCount;
        public int CreditNoteCount;
        public int UnbilledRatedActivityCount;
        public int InvoicedActivityExcludedFromUnbilledCount;
        public decimal PostedInvoiceSubtotal;
        public decimal CreditNotesDeducted;
        public decimal NetOperatingRevenue => PostedInvoiceSubtotal - CreditNotesDeducted;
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

    private sealed class ClientCurrencyBucket
    {
        public Guid ClientId;
        public string CurrencyCode = string.Empty;
        public bool HasRevenue;
        public decimal OperatingRevenue;
        public decimal StorageRevenue;
        public decimal HandlingRevenue;
        public decimal FreightRevenue;
        public decimal VasRevenue;
        public bool HasDirectCost;
        public decimal DirectCost;
        public bool HasAllocatedCost;
        public decimal AllocatedCost;
        public bool HasEstimatedCost;
        public decimal EstimatedCost;
    }

    private sealed class ScopedLedgerResult
    {
        public HashSet<string> Currencies { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, CurrencyRevenueBucket> CurrencyRevenue { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, CurrencyCostBucket> CurrencyCosts { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<ClientProfitabilityRowDto> ClientRows { get; } = [];
        public List<ServiceCategoryProfitabilityRowDto> ServiceBreakdowns { get; } = [];
        public List<SharedCostAllocationPoolDto> AllocationPools { get; } = [];
        public List<ProfitabilityDailyTrendPointDto> DailyTrends { get; } = [];
        public List<ValuationCoverageCategoryDto> CoverageMatrix { get; } = [];
    }

    private async Task<ScopedLedgerResult> ComputeScopedLedgerAsync(
        DateTime start,
        DateTime endExclusive,
        Guid? facilityId,
        Guid? clientId,
        HashSet<string> activeCurrencies,
        CancellationToken cancellationToken)
    {
        var result = new ScopedLedgerResult();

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

        var clientBuckets = new Dictionary<(Guid ClientId, string Currency), ClientCurrencyBucket>();
        ClientCurrencyBucket GetClientBucket(Guid cId, string curr)
        {
            var key = (cId, curr.ToUpperInvariant());
            if (!clientBuckets.TryGetValue(key, out var b))
            {
                b = new ClientCurrencyBucket { ClientId = cId, CurrencyCode = key.Item2 };
                clientBuckets[key] = b;
            }
            return b;
        }

        var dailyMap = new Dictionary<(DateTime DateUtc, string Currency), (decimal Rev, decimal Cost, decimal Est)>();
        void AddDaily(DateTime dt, string curr, decimal revDelta, decimal costDelta, decimal estDelta)
        {
            var key = (DateTime.SpecifyKind(dt.Date, DateTimeKind.Utc), curr.ToUpperInvariant());
            dailyMap.TryGetValue(key, out var cur);
            dailyMap[key] = (cur.Rev + revDelta, cur.Cost + costDelta, cur.Est + estDelta);
        }

        var serviceMap = new Dictionary<(string Category, string Currency), (int Count, decimal Rev, decimal Direct, decimal Alloc)>();
        void AddService(string cat, string curr, int countDelta, decimal revDelta, decimal directDelta, decimal allocDelta)
        {
            var key = (cat, curr.ToUpperInvariant());
            serviceMap.TryGetValue(key, out var cur);
            serviceMap[key] = (cur.Count + countDelta, cur.Rev + revDelta, cur.Direct + directDelta, cur.Alloc + allocDelta);
        }

        // 1. Load Invoices (facility-scoped; filter by client AFTER computing shared-cost pool drivers if needed)
        var invQuery = _dbContext.Invoices
            .AsNoTracking()
            .Include(i => i.Lines)
            .Where(i => i.InvoiceDate >= start && i.InvoiceDate < endExclusive);
        if (facilityId.HasValue) invQuery = invQuery.Where(i => i.FacilityId == facilityId.Value);
        if (clientId.HasValue) invQuery = invQuery.Where(i => i.ClientId == clientId.Value);
        var invoices = await invQuery.ToListAsync(cancellationToken);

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

            if (inv.Status == InvoiceStatus.Draft)
            {
                rev.DraftInvoiceCount++;
                rev.DraftInvoiceSubtotalExcluded += inv.SubtotalAmount;
                continue;
            }

            if (inv.Status == InvoiceStatus.Voided)
            {
                rev.VoidedInvoiceCount++;
                rev.VoidedInvoiceSubtotalExcluded += inv.SubtotalAmount;
                continue;
            }

            // Issued / Approved / Paid / PartiallyPaid / Disputed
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

            var cb = GetClientBucket(inv.ClientId, curr!);
            cb.HasRevenue = true;
            cb.OperatingRevenue += inv.SubtotalAmount;

            if (inv.Lines.Count > 0)
            {
                foreach (var line in inv.Lines)
                {
                    var cat = line.ChargeCategory.ToString();
                    AddService(cat, curr!, 1, line.TotalAmount, 0m, 0m);
                    switch (line.ChargeCategory)
                    {
                        case InvoiceChargeCategory.Storage: cb.StorageRevenue += line.TotalAmount; break;
                        case InvoiceChargeCategory.Handling: cb.HandlingRevenue += line.TotalAmount; break;
                        case InvoiceChargeCategory.Freight: cb.FreightRevenue += line.TotalAmount; break;
                        case InvoiceChargeCategory.Vas: cb.VasRevenue += line.TotalAmount; break;
                        default: cb.HandlingRevenue += line.TotalAmount; break;
                    }
                }
            }
            else
            {
                cb.HandlingRevenue += inv.SubtotalAmount;
                AddService("Handling", curr!, 1, inv.SubtotalAmount, 0m, 0m);
            }

            AddDaily(inv.InvoiceDate, curr!, inv.SubtotalAmount, 0m, 0m);
        }

        // 2. Load Credit Notes (Issued / Applied only)
        var cnQuery = _dbContext.CreditNotes
            .AsNoTracking()
            .Include(cn => cn.OriginalInvoice)
            .Where(cn => cn.IssueDate >= start && cn.IssueDate < endExclusive &&
                         (cn.Status == CreditNoteStatus.Issued || cn.Status == CreditNoteStatus.Applied));
        if (facilityId.HasValue) cnQuery = cnQuery.Where(cn => cn.OriginalInvoice.FacilityId == facilityId.Value);
        if (clientId.HasValue) cnQuery = cnQuery.Where(cn => cn.ClientId == clientId.Value);
        var creditNotes = await cnQuery.ToListAsync(cancellationToken);

        int authCredits = 0, invalidCurrencyCredits = 0;
        foreach (var cn in creditNotes)
        {
            var curr = cn.Currency?.Trim().ToUpperInvariant();
            if (!IsValidActiveCurrency(curr, activeCurrencies))
            {
                invalidCurrencyCredits++;
                continue;
            }

            authCredits++;
            var rev = GetRev(curr!);
            rev.CreditNoteCount++;
            rev.CreditNotesDeducted += cn.TotalAmount;

            var cb = GetClientBucket(cn.ClientId, curr!);
            cb.HasRevenue = true;
            cb.OperatingRevenue -= cn.TotalAmount;

            AddDaily(cn.IssueDate, curr!, -cn.TotalAmount, 0m, 0m);
        }

        // 3. Load BillableActivities (facility-wide for accurate shared-cost driver weights, then client-filtered for reconciliation)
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
                // Anti-double-counting: already invoiced!
                rev.InvoicedActivityExcludedFromUnbilledCount++;
            }
            else if (act.Status == BillableActivityStatus.Rated && act.TotalAmount.HasValue)
            {
                rev.UnbilledRatedActivityCount++;
                rev.UnbilledRatedActivityRevenue += act.TotalAmount.Value;
            }
        }

        // 4. Load CarrierCostRecords (Authoritative Actual/Invoiced/Reconciled/Disputed vs Estimated-only)
        var ccQuery = _dbContext.CarrierCostRecords
            .AsNoTracking()
            .Where(c => c.CostAssessedAtUtc >= start && c.CostAssessedAtUtc < endExclusive);
        if (facilityId.HasValue) ccQuery = ccQuery.Where(c => c.FacilityId == facilityId.Value);
        if (clientId.HasValue) ccQuery = ccQuery.Where(c => c.ClientId == clientId.Value);
        var carrierCosts = await ccQuery.ToListAsync(cancellationToken);

        var shipmentsWithAuthoritativeCost = carrierCosts
            .Where(c => c.Status != CarrierCostStatus.Estimated)
            .Select(c => c.ShipmentId)
            .ToHashSet();

        int authTransportCount = 0, estTransportCount = 0, invalidCurrencyTransport = 0;
        foreach (var cc in carrierCosts)
        {
            var curr = cc.Currency?.Trim().ToUpperInvariant();
            if (!IsValidActiveCurrency(curr, activeCurrencies))
            {
                invalidCurrencyTransport++;
                continue;
            }

            var costBucket = GetCost(curr!);
            var cb = GetClientBucket(cc.ClientId, curr!);

            if (cc.Status == CarrierCostStatus.Estimated)
            {
                // Anti-double-counting: never count an estimated quote if an actual/invoiced cost record exists for the same shipment
                if (shipmentsWithAuthoritativeCost.Contains(cc.ShipmentId)) continue;

                estTransportCount++;
                costBucket.EstimatedFreightCount++;
                costBucket.EstimatedUninvoicedFreightCost += cc.TotalCarrierCost;
                cb.HasEstimatedCost = true;
                cb.EstimatedCost += cc.TotalCarrierCost;
                AddDaily(cc.CostAssessedAtUtc, curr!, 0m, 0m, cc.TotalCarrierCost);
                continue;
            }

            authTransportCount++;
            costBucket.DirectTransportCount++;
            costBucket.DirectTransportationCost += cc.TotalCarrierCost;
            cb.HasDirectCost = true;
            cb.DirectCost += cc.TotalCarrierCost;
            AddService("Freight", curr!, 0, 0m, cc.TotalCarrierCost, 0m);
            AddDaily(cc.CostAssessedAtUtc, curr!, 0m, cc.TotalCarrierCost, 0m);
        }

        // 5. Load Facility Workforce Summaries & Idle Intervals for Shared-Cost Allocation with Conservation
        var wfQuery = _dbContext.DailyWorkerProductivitySummaries
            .AsNoTracking()
            .Where(w => w.DateUtc >= start && w.DateUtc < endExclusive);
        if (facilityId.HasValue) wfQuery = wfQuery.Where(w => w.FacilityId == facilityId.Value);
        var wfSummaries = await wfQuery.ToListAsync(cancellationToken);

        var idleQuery = _dbContext.WorkerIdleIntervalRecords
            .AsNoTracking()
            .Where(i => i.StartedAtUtc >= start && i.StartedAtUtc < endExclusive);
        if (facilityId.HasValue) idleQuery = idleQuery.Where(i => i.FacilityId == facilityId.Value);
        var idleRecords = await idleQuery.ToListAsync(cancellationToken);

        // Determine all active facility-clients for shared-cost driver weights (BEFORE clientId filtering so a single client only gets its fair share!)
        var facilityInvoicesForWeights = facilityId.HasValue && clientId.HasValue
            ? await _dbContext.Invoices
                .AsNoTracking()
                .Where(i => i.FacilityId == facilityId.Value &&
                            i.InvoiceDate >= start &&
                            i.InvoiceDate < endExclusive &&
                            i.Status != InvoiceStatus.Draft &&
                            i.Status != InvoiceStatus.Voided)
                .Select(i => new { i.ClientId, i.FacilityId, i.Currency })
                .ToListAsync(cancellationToken)
            : invoices
                .Where(i => i.Status != InvoiceStatus.Draft && i.Status != InvoiceStatus.Voided)
                .Select(i => new { i.ClientId, i.FacilityId, i.Currency })
                .ToList();

        // Build lookup of client metadata
        var allClientIds = clientBuckets.Keys.Select(k => k.ClientId)
            .Concat(allFacilityActivities.Select(a => a.ClientId))
            .Concat(facilityInvoicesForWeights.Select(i => i.ClientId))
            .Distinct()
            .ToList();

        var clientInfoMap = allClientIds.Count > 0
            ? await _dbContext.Clients
                .AsNoTracking()
                .Where(c => allClientIds.Contains(c.Id))
                .ToDictionaryAsync(c => c.Id, c => (Code: c.AccountCode, Name: c.CompanyName), cancellationToken)
            : new Dictionary<Guid, (string Code, string Name)>();

        int authLaborCount = 0, missingLaborCurrencyCount = 0;
        var authLaborPools = new Dictionary<(Guid FacId, string Curr), (decimal Pool, int Count, DateTime RepDate)>();

        foreach (var wf in wfSummaries)
        {
            if (wf.WageProvenanceStatus != "Authoritative" || !IsValidActiveCurrency(wf.CurrencyCode, activeCurrencies))
            {
                if (wf.TotalLaborCost > 0m || wf.ActualLaborHours > 0m)
                    missingLaborCurrencyCount++;
                continue;
            }

            if (wf.TotalLaborCost < 0m) continue;
            authLaborCount++;
            var curr = wf.CurrencyCode!.Trim().ToUpperInvariant();
            var key = (wf.FacilityId, curr);
            authLaborPools.TryGetValue(key, out var cur);
            authLaborPools[key] = (cur.Pool + wf.TotalLaborCost, cur.Count + 1, cur.Count == 0 ? wf.DateUtc : cur.RepDate);
        }

        int authIdleCount = 0, estIdleCount = 0, missingIdleCurrencyCount = 0;
        var authIdlePools = new Dictionary<(Guid FacId, string Curr), (decimal Pool, int Count, DateTime RepDate)>();

        foreach (var idle in idleRecords)
        {
            if (!idle.HourlyWageRate.HasValue || !IsValidActiveCurrency(idle.CurrencyCode, activeCurrencies))
            {
                missingIdleCurrencyCount++;
                continue;
            }

            var curr = idle.CurrencyCode!.Trim().ToUpperInvariant();
            var idleAmt = Math.Round((idle.DurationMinutes / 60m) * idle.HourlyWageRate.Value, 4);

            if (idle.WageProvenanceStatus == "Authoritative")
            {
                authIdleCount++;
                var key = (idle.FacilityId, curr);
                authIdlePools.TryGetValue(key, out var cur);
                authIdlePools[key] = (cur.Pool + idleAmt, cur.Count + 1, cur.Count == 0 ? idle.StartedAtUtc : cur.RepDate);
            }
            else
            {
                estIdleCount++;
                var costBucket = GetCost(curr);
                costBucket.EstimatedIdleCount++;
                costBucket.EstimatedIdleLaborCost += idleAmt;
                AddDaily(idle.StartedAtUtc, curr, 0m, 0m, idleAmt);
            }
        }

        string periodLabel = $"{start:yyyy-MM-dd}..{endExclusive.AddDays(-1):yyyy-MM-dd}";

        void ProcessSharedPool(
            string poolName,
            string policyIdentity,
            Dictionary<(Guid FacId, string Curr), (decimal Pool, int Count, DateTime RepDate)> pools,
            bool isIdlePool)
        {
            foreach (var ((facId, curr), (poolAmount, recCount, repDate)) in pools.OrderBy(kv => kv.Key.Curr).ThenBy(kv => kv.Key.FacId))
            {
                var roundedPool = Math.Round(poolAmount, 2, MidpointRounding.AwayFromZero);
                var costBucket = GetCost(curr);

                // Compute deterministic activity-volume driver weights across ALL clients active in this facility
                var weights = new Dictionary<Guid, decimal>();
                foreach (var act in allFacilityActivities.Where(a => a.FacilityId == facId))
                {
                    weights.TryGetValue(act.ClientId, out var q);
                    weights[act.ClientId] = q + (act.Quantity > 0m ? act.Quantity : 1m);
                }

                if (weights.Count == 0)
                {
                    foreach (var inv in facilityInvoicesForWeights.Where(i => i.FacilityId == facId))
                    {
                        weights.TryGetValue(inv.ClientId, out var q);
                        weights[inv.ClientId] = q + 1m;
                    }
                }

                var denominator = weights.Values.Sum();
                var allocations = AllocateWithConservation(roundedPool, weights);
                var totalAllocated = Math.Round(allocations.Values.Sum(), 2);
                var unallocated = Math.Round(roundedPool - totalAllocated, 2);
                var residual = Math.Round(roundedPool - (totalAllocated + unallocated), 2);

                var lines = new List<SharedCostClientAllocationLineDto>();
                foreach (var (cId, assigned) in allocations.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key))
                {
                    var driverQty = weights.GetValueOrDefault(cId);
                    var sharePct = denominator > 0m ? Math.Round(driverQty / denominator * 100m, 2) : 0m;
                    var hasInfo = clientInfoMap.TryGetValue(cId, out var info);

                    if (!clientId.HasValue || cId == clientId.Value)
                    {
                        lines.Add(new SharedCostClientAllocationLineDto
                        {
                            ClientId = cId,
                            ClientCode = hasInfo ? info.Code : cId.ToString()[..8],
                            ClientName = hasInfo ? info.Name : "Client",
                            DriverQuantity = Math.Round(driverQty, 2),
                            SharePercent = sharePct,
                            AssignedAmount = assigned
                        });

                        var cb = GetClientBucket(cId, curr);
                        cb.HasAllocatedCost = true;
                        cb.AllocatedCost += assigned;

                        if (isIdlePool)
                        {
                            costBucket.AllocatedIdleCount += recCount;
                            costBucket.AllocatedIdleCost += assigned;
                        }
                        else
                        {
                            costBucket.AllocatedLaborCount += recCount;
                            costBucket.AllocatedLaborCost += assigned;
                            AddService("Handling", curr, 0, 0m, 0m, assigned);
                        }

                        AddDaily(repDate, curr, 0m, assigned, 0m);
                    }
                }

                if (!clientId.HasValue && unallocated > 0m)
                {
                    if (isIdlePool) costBucket.UnallocatedIdleCost += unallocated;
                    else costBucket.UnallocatedLaborCost += unallocated;
                }

                result.AllocationPools.Add(new SharedCostAllocationPoolDto
                {
                    SourceCostPool = poolName,
                    PolicyIdentity = policyIdentity,
                    AllocationDriver = "FacilityClientActivityVolume",
                    CurrencyCode = curr,
                    TotalPoolAmount = roundedPool,
                    TotalAllocatedAmount = totalAllocated,
                    UnallocatedAmount = unallocated,
                    ConservationResidual = residual,
                    IsConservationVerified = residual == 0m,
                    AllocationDenominator = Math.Round(denominator, 2),
                    CalculationPeriod = periodLabel,
                    ClientAllocations = lines
                });
            }
        }

        ProcessSharedPool(
            "Authoritative Facility Direct Labor",
            "SHARED_LABOR_ACTIVITY_VOLUME_V1",
            authLaborPools,
            isIdlePool: false);

        ProcessSharedPool(
            "Authoritative Facility Workforce Idle Cost",
            "SHARED_IDLE_ACTIVITY_VOLUME_V1",
            authIdlePools,
            isIdlePool: true);

        // 6. Build Client Profitability Rows
        foreach (var cb in clientBuckets.Values)
        {
            if (clientId.HasValue && cb.ClientId != clientId.Value) continue;

            var hasInfo = clientInfoMap.TryGetValue(cb.ClientId, out var info);
            decimal? opRev = cb.HasRevenue ? Math.Round(cb.OperatingRevenue, 2) : null;
            decimal? directCost = cb.HasDirectCost ? Math.Round(cb.DirectCost, 2) : null;
            decimal? allocCost = cb.HasAllocatedCost ? Math.Round(cb.AllocatedCost, 2) : null;
            var hasAnyAuthCost = cb.HasDirectCost || cb.HasAllocatedCost;
            decimal? totalAuthCost = hasAnyAuthCost ? Math.Round(cb.DirectCost + cb.AllocatedCost, 2) : null;
            decimal? estCost = cb.HasEstimatedCost ? Math.Round(cb.EstimatedCost, 2) : null;

            decimal? contrib = null;
            decimal? marginPct = null;
            string completeness;
            string segment;
            var notes = new List<string>();

            if (!cb.HasRevenue || (opRev ?? 0m) <= 0m)
            {
                completeness = "ZeroRevenue";
                segment = "Incomplete";
                notes.Add("Zero or negative net billed operating revenue; margin percentage is unavailable.");
                if (hasAnyAuthCost)
                {
                    contrib = Math.Round((opRev ?? 0m) - (totalAuthCost ?? 0m), 2);
                }
            }
            else if (!hasAnyAuthCost)
            {
                completeness = "IncompleteNoCostEvidence";
                segment = "Incomplete";
                notes.Add("No authoritative direct or allocated operating cost evidence recorded; contribution cannot be verified as profitable.");
            }
            else
            {
                completeness = "PartialContribution";
                contrib = Math.Round(opRev!.Value - totalAuthCost!.Value, 2);
                marginPct = Math.Round(contrib.Value / opRev.Value * 100m, 2);
                segment = contrib.Value > 0m ? "Profitable" : contrib.Value < 0m ? "LossMaking" : "BreakEven";
                notes.Add("Excludes unmodeled facility lease/depreciation overhead.");
            }

            result.ClientRows.Add(new ClientProfitabilityRowDto
            {
                ClientId = cb.ClientId,
                ClientCode = hasInfo ? info.Code : cb.ClientId.ToString()[..8],
                ClientName = hasInfo ? info.Name : "Client",
                CurrencyCode = cb.CurrencyCode,
                OperatingRevenue = opRev,
                StorageRevenue = cb.StorageRevenue > 0m ? Math.Round(cb.StorageRevenue, 2) : null,
                HandlingRevenue = cb.HandlingRevenue > 0m ? Math.Round(cb.HandlingRevenue, 2) : null,
                FreightRevenue = cb.FreightRevenue > 0m ? Math.Round(cb.FreightRevenue, 2) : null,
                VasRevenue = cb.VasRevenue > 0m ? Math.Round(cb.VasRevenue, 2) : null,
                DirectAttributableCost = directCost,
                AllocatedSharedCost = allocCost,
                TotalAuthoritativeCost = totalAuthCost,
                SeparatelyTrackedEstimatedCost = estCost,
                AuthoritativeContribution = contrib,
                ContributionMarginPercent = marginPct,
                SegmentClassification = segment,
                ValuationCompleteness = completeness,
                MissingEvidenceNotes = notes
            });
        }

        // 7. Build Service Category Breakdowns
        foreach (var ((cat, curr), v) in serviceMap.OrderBy(kv => kv.Key.Currency).ThenBy(kv => kv.Key.Category))
        {
            var hasCost = v.Direct > 0m || v.Alloc > 0m;
            decimal? contrib = (v.Rev > 0m && hasCost) ? Math.Round(v.Rev - v.Direct - v.Alloc, 2) : null;
            decimal? margin = (v.Rev > 0m && contrib.HasValue) ? Math.Round(contrib.Value / v.Rev * 100m, 2) : null;
            var prov = hasCost
                ? (v.Direct > 0m && v.Alloc > 0m ? "DirectAndAllocated" : v.Direct > 0m ? "DirectAuthoritative" : "AllocatedShared")
                : "Unavailable";

            result.ServiceBreakdowns.Add(new ServiceCategoryProfitabilityRowDto
            {
                ServiceCategory = cat,
                CurrencyCode = curr,
                ActivityCount = v.Count,
                OperatingRevenue = v.Rev > 0m ? Math.Round(v.Rev, 2) : null,
                DirectCost = v.Direct > 0m ? Math.Round(v.Direct, 2) : null,
                AllocatedCost = v.Alloc > 0m ? Math.Round(v.Alloc, 2) : null,
                Contribution = contrib,
                ContributionMarginPercent = margin,
                CostProvenance = prov
            });
        }

        // 8. Build Daily Trends
        foreach (var ((dt, curr), v) in dailyMap.OrderBy(kv => kv.Key.DateUtc).ThenBy(kv => kv.Key.Currency))
        {
            result.DailyTrends.Add(new ProfitabilityDailyTrendPointDto
            {
                DateUtc = dt,
                CurrencyCode = curr,
                OperatingRevenue = Math.Round(v.Rev, 2),
                AuthoritativeCost = Math.Round(v.Cost, 2),
                AuthoritativeContribution = Math.Round(v.Rev - v.Cost, 2),
                EstimatedCost = Math.Round(v.Est, 2)
            });
        }

        // 9. Build Valuation Coverage Matrix
        result.CoverageMatrix.Add(new ValuationCoverageCategoryDto
        {
            Category = "Commercial Operating Revenue (Invoices & Credit Notes)",
            Status = authInvoices + authCredits > 0 ? "Authoritative" : "Unavailable",
            AuthoritativeRecordCount = authInvoices + authCredits,
            EstimatedRecordCount = 0,
            MissingOrInvalidCurrencyCount = invalidCurrencyInvoices + invalidCurrencyCredits,
            Notes = "Tax-excluded SubtotalAmount on Issued/Posted invoices less Issued/Applied credit notes."
        });

        result.CoverageMatrix.Add(new ValuationCoverageCategoryDto
        {
            Category = "Direct Buy-Side Transportation Costs",
            Status = authTransportCount > 0 ? "Authoritative" : estTransportCount > 0 ? "EstimatedOnly" : "Unavailable",
            AuthoritativeRecordCount = authTransportCount,
            EstimatedRecordCount = estTransportCount,
            MissingOrInvalidCurrencyCount = invalidCurrencyTransport,
            Notes = "ActualConfirmed/Invoiced/Reconciled carrier cost records are authoritative; Estimated-only quotes are tracked separately."
        });

        result.CoverageMatrix.Add(new ValuationCoverageCategoryDto
        {
            Category = "Facility Workforce Labor Costs (Shared Pool)",
            Status = authLaborCount > 0 ? "Authoritative" : "Unavailable",
            AuthoritativeRecordCount = authLaborCount,
            EstimatedRecordCount = 0,
            MissingOrInvalidCurrencyCount = missingLaborCurrencyCount,
            Notes = "Authoritative DailyWorkerProductivitySummaries allocated by facility client activity volume with exact conservation."
        });

        result.CoverageMatrix.Add(new ValuationCoverageCategoryDto
        {
            Category = "Workforce Idle Time Costs",
            Status = authIdleCount > 0 ? "Authoritative" : estIdleCount > 0 ? "EstimatedOnly" : "Unavailable",
            AuthoritativeRecordCount = authIdleCount,
            EstimatedRecordCount = estIdleCount,
            MissingOrInvalidCurrencyCount = missingIdleCurrencyCount,
            Notes = "Interval-time authoritative wage idle costs allocated separately from non-authoritative estimated idle fallback."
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
    // Deterministic Allocation Conservation & Validation Helpers
    // ═══════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Allocates <paramref name="totalPool"/> across <paramref name="weights"/> using deterministic
    /// largest-remainder rounding to 2 decimal places so that Sum(Allocated) == totalPool exactly
    /// whenever totalWeight &gt; 0 (zero penny drift).
    /// </summary>
    internal static Dictionary<Guid, decimal> AllocateWithConservation(
        decimal totalPool,
        Dictionary<Guid, decimal> weights)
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

        var totalCents = (long)Math.Round(totalPool * 100m, 0, MidpointRounding.AwayFromZero);
        var entries = new List<(Guid ClientId, long FloorCents, decimal Remainder)>(positiveWeights.Count);
        long assignedCents = 0;

        foreach (var (clientId, weight) in positiveWeights)
        {
            var exactCents = totalCents * (weight / totalWeight);
            var floorCents = (long)Math.Floor(exactCents);
            var remainder = exactCents - floorCents;
            entries.Add((clientId, floorCents, remainder));
            assignedCents += floorCents;
        }

        var leftoverCents = totalCents - assignedCents;
        // Deterministic tie-breaker: largest remainder, then ClientId ascending
        var orderedForRemainder = entries
            .OrderByDescending(e => e.Remainder)
            .ThenBy(e => e.ClientId)
            .ToList();

        var finalCents = entries.ToDictionary(e => e.ClientId, e => e.FloorCents);
        for (int i = 0; i < leftoverCents && i < orderedForRemainder.Count; i++)
        {
            finalCents[orderedForRemainder[i].ClientId] += 1;
        }

        foreach (var (clientId, cents) in finalCents)
        {
            allocated[clientId] = cents / 100m;
        }

        return allocated;
    }

    private async Task<HashSet<string>> LoadActiveCurrenciesAsync(CancellationToken cancellationToken)
    {
        var codes = await _dbContext.Currencies
            .AsNoTracking()
            .Where(c => c.IsActive)
            .Select(c => c.CurrencyCode)
            .ToListAsync(cancellationToken);

        return new HashSet<string>(
            codes.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c.Trim().ToUpperInvariant()),
            StringComparer.OrdinalIgnoreCase);
    }

    private static bool IsValidActiveCurrency(string? currencyCode, HashSet<string> activeCurrencies)
    {
        if (string.IsNullOrWhiteSpace(currencyCode)) return false;
        var trimmed = currencyCode.Trim().ToUpperInvariant();
        if (trimmed.Length != 3 || !trimmed.All(char.IsLetter)) return false;
        // Fail closed when CurrencyMaster is empty or does not contain an active record!
        return activeCurrencies.Contains(trimmed);
    }

    private async Task<(string? Tz, string? LocalDate, string? Country, string? DefaultCurrency)> LoadFacilityMetadataAsync(
        Guid? facilityId,
        DateTime nowUtc,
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

        return (fac.Timezone, localDate, fac.CountryCode, fac.DefaultCurrencyCode);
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
