namespace Warehouse3PL.Application.Common.Models;

/// <summary>
/// Phase 7.5.5: Comprehensive Profitability &amp; Cost-to-Serve Overview DTO.
/// Strictly distinguishes Operational Contribution (Net Billed Operating Revenue less Authoritative Direct &amp; Allocated Costs)
/// from Gross/Operating/Net Profit, preserves native currency partitions (never mixing NPR/USD/EUR raw),
/// separates authoritative costs from estimated costs, and discloses valuation completeness explicitly.
/// </summary>
public record ProfitabilityOverviewDto
{
    public Guid? FacilityId { get; init; }
    public Guid? ClientId { get; init; }
    public string? FacilityTimezone { get; init; }
    public string? FacilityLocalDate { get; init; }
    public string? CountryCode { get; init; }
    public string? ReportingCurrencyCode { get; init; }
    public string? RequestedReportingCurrency { get; init; }
    public DateTime StartDateUtc { get; init; }
    public DateTime EndDateUtc { get; init; }
    public DateTime AsOfUtc { get; init; }
    public DateTime CalculatedAtUtc { get; init; }
    public string DataFreshnessStatus { get; init; } = "Fresh";

    // Explicit Accounting & Completeness Disclosures
    public string MetricLabel { get; init; } = "Operational Contribution";
    public string RevenueRecognitionBasis { get; init; } = "NetBilledOperatingRevenue_TaxExcluded";
    public string ValuationCompletenessStatus { get; init; } = "NoData";
    public bool IsMonetaryDataAvailable { get; init; }
    public bool IsMixedCurrency { get; init; }
    public decimal RevenueCoveragePercent { get; init; }
    public decimal CostCoveragePercent { get; init; }
    public IReadOnlyList<string> MissingCostCategories { get; init; } = [];
    public IReadOnlyList<string> ExcludedNonOperatingItems { get; init; } = [];

    public int ActiveClientsEvaluated { get; init; }
    public int ProfitableClientSegmentsCount { get; init; }
    public int LossMakingClientSegmentsCount { get; init; }
    public int IncompleteClientSegmentsCount { get; init; }

    public IReadOnlyList<ProfitabilityCurrencyPartitionDto> CurrencyPartitions { get; init; } = [];
    public IReadOnlyList<ProfitabilityDailyTrendPointDto> DailyTrends { get; init; } = [];
    public IReadOnlyDictionary<string, string> MetricDefinitions { get; init; } = new Dictionary<string, string>();
}

public record ProfitabilityCurrencyPartitionDto
{
    public string CurrencyCode { get; init; } = string.Empty;
    public int ClientCount { get; init; }
    public int InvoiceCount { get; init; }

    // Revenue (Tax-Excluded Net Billed Operating Revenue)
    public decimal? OperatingRevenue { get; init; }
    public decimal? UnbilledRatedRevenue { get; init; }
    public decimal? CreditNotesApplied { get; init; }
    public decimal? TaxCollectedExcluded { get; init; }

    // Authoritative Costs (Direct + Allocated Shared)
    public decimal? DirectAttributableCost { get; init; }
    public decimal? DirectTransportationCost { get; init; }
    public decimal? DirectLaborCost { get; init; }
    public decimal? AllocatedSharedCost { get; init; }
    public decimal? UnallocatedSharedCost { get; init; }
    public decimal? TotalAuthoritativeCost { get; init; }

    // Separately Tracked Estimated Costs (NEVER folded into Authoritative Contribution!)
    public decimal? SeparatelyTrackedEstimatedCost { get; init; }
    public decimal? EstimatedIdleLaborCost { get; init; }
    public decimal? EstimatedUninvoicedFreightCost { get; init; }

    // Contribution & Margin (null when revenue <= 0 or unavailable)
    public decimal? AuthoritativeContribution { get; init; }
    public decimal? AuthoritativeContributionMarginPercent { get; init; }
    public decimal? EstimatedAdjustedContribution { get; init; }
    public decimal? EstimatedAdjustedMarginPercent { get; init; }
    public decimal? CostToServeRatioPercent { get; init; }
    public string CompletenessStatus { get; init; } = "NoData";

    // Optional VerifiedApproved FX Conversion
    public string FxStatus { get; init; } = "NotRequested";
    public string? ConvertedReportingCurrencyCode { get; init; }
    public decimal? ConvertedOperatingRevenue { get; init; }
    public decimal? ConvertedAuthoritativeCost { get; init; }
    public decimal? ConvertedAuthoritativeContribution { get; init; }
    public decimal? AppliedFxRate { get; init; }
    public DateTime? FxRateEffectiveDateUtc { get; init; }
    public string? FxRateSource { get; init; }
    public string? FxRateProvenance { get; init; }
}

public record ProfitabilityDailyTrendPointDto
{
    public DateTime DateUtc { get; init; }
    public string CurrencyCode { get; init; } = string.Empty;
    public decimal OperatingRevenue { get; init; }
    public decimal AuthoritativeCost { get; init; }
    public decimal AuthoritativeContribution { get; init; }
    public decimal EstimatedCost { get; init; }
}

/// <summary>
/// Client &amp; Service Profitability Ranking (strictly partitioned by compatible currency).
/// Never ranks raw NPR, USD, or EUR together.
/// </summary>
public record ClientServiceProfitabilityDto
{
    public Guid? FacilityId { get; init; }
    public Guid? ClientId { get; init; }
    public DateTime StartDateUtc { get; init; }
    public DateTime EndDateUtc { get; init; }
    public DateTime CalculatedAtUtc { get; init; }
    public bool IsMixedCurrency { get; init; }
    public IReadOnlyList<ClientProfitabilityCurrencyGroupDto> CurrencyGroups { get; init; } = [];
    public IReadOnlyList<ServiceCategoryProfitabilityRowDto> ServiceBreakdowns { get; init; } = [];
}

public record ClientProfitabilityCurrencyGroupDto
{
    public string CurrencyCode { get; init; } = string.Empty;
    public int ClientCount { get; init; }
    public IReadOnlyList<ClientProfitabilityRowDto> Clients { get; init; } = [];
}

public record ClientProfitabilityRowDto
{
    public int RankWithinCurrency { get; init; }
    public Guid ClientId { get; init; }
    public string ClientCode { get; init; } = string.Empty;
    public string ClientName { get; init; } = string.Empty;
    public string CurrencyCode { get; init; } = string.Empty;
    public decimal? OperatingRevenue { get; init; }
    public decimal? StorageRevenue { get; init; }
    public decimal? HandlingRevenue { get; init; }
    public decimal? FreightRevenue { get; init; }
    public decimal? VasRevenue { get; init; }
    public decimal? DirectAttributableCost { get; init; }
    public decimal? AllocatedSharedCost { get; init; }
    public decimal? TotalAuthoritativeCost { get; init; }
    public decimal? SeparatelyTrackedEstimatedCost { get; init; }
    public decimal? AuthoritativeContribution { get; init; }
    public decimal? ContributionMarginPercent { get; init; }
    public string SegmentClassification { get; init; } = "Incomplete"; // Profitable | LossMaking | BreakEven | Incomplete
    public string ValuationCompleteness { get; init; } = "PartialContribution";
    public IReadOnlyList<string> MissingEvidenceNotes { get; init; } = [];
}

public record ServiceCategoryProfitabilityRowDto
{
    public string ServiceCategory { get; init; } = string.Empty;
    public string CurrencyCode { get; init; } = string.Empty;
    public int ActivityCount { get; init; }
    public decimal? OperatingRevenue { get; init; }
    public decimal? DirectCost { get; init; }
    public decimal? AllocatedCost { get; init; }
    public decimal? Contribution { get; init; }
    public decimal? ContributionMarginPercent { get; init; }
    public string CostProvenance { get; init; } = "Unavailable";
}

/// <summary>
/// Cost-to-Serve &amp; Activity Cost Drivers DTO with explicit Shared-Cost Allocation Conservation.
/// </summary>
public record CostToServeAnalysisDto
{
    public Guid? FacilityId { get; init; }
    public Guid? ClientId { get; init; }
    public DateTime StartDateUtc { get; init; }
    public DateTime EndDateUtc { get; init; }
    public DateTime CalculatedAtUtc { get; init; }
    public IReadOnlyList<CostDriverComponentDto> CostComponents { get; init; } = [];
    public IReadOnlyList<SharedCostAllocationPoolDto> AllocationPools { get; init; } = [];
    public IReadOnlyList<string> ExcludedNonCostNotes { get; init; } = [];
}

public record CostDriverComponentDto
{
    public string ActivityCategory { get; init; } = string.Empty; // Receiving | Putaway | Storage | Picking | Packing | Dispatch | Transportation | WorkforceIdle | Returns | Vas | FacilityOverhead
    public string CostType { get; init; } = "DirectAttributable"; // DirectAttributable | AllocatedShared | Estimated | Unavailable | NonApplicable
    public string ValuationBasis { get; init; } = "Authoritative"; // Authoritative | Estimated | Unavailable | NonApplicable
    public string? CurrencyCode { get; init; }
    public decimal? Amount { get; init; }
    public int RecordCount { get; init; }
    public string SourceEvidence { get; init; } = string.Empty;
}

public record SharedCostAllocationPoolDto
{
    public string SourceCostPool { get; init; } = string.Empty;
    public string PolicyIdentity { get; init; } = string.Empty;
    public string AllocationDriver { get; init; } = string.Empty;
    public string CurrencyCode { get; init; } = string.Empty;
    public decimal TotalPoolAmount { get; init; }
    public decimal TotalAllocatedAmount { get; init; }
    public decimal UnallocatedAmount { get; init; }
    public decimal ConservationResidual { get; init; }
    public bool IsConservationVerified { get; init; }
    public decimal AllocationDenominator { get; init; }
    public string CalculationPeriod { get; init; } = string.Empty;
    public IReadOnlyList<SharedCostClientAllocationLineDto> ClientAllocations { get; init; } = [];
}

public record SharedCostClientAllocationLineDto
{
    public Guid ClientId { get; init; }
    public string ClientCode { get; init; } = string.Empty;
    public string ClientName { get; init; } = string.Empty;
    public decimal DriverQuantity { get; init; }
    public decimal SharePercent { get; init; }
    public decimal AssignedAmount { get; init; }
}

/// <summary>
/// Revenue, Cost Reconciliation &amp; Valuation Coverage DTO.
/// Explicitly prevents double-counting rated activities and resulting invoice lines,
/// excludes collected tax from operating revenue, and separates payments received from earned revenue.
/// </summary>
public record ProfitabilityReconciliationDto
{
    public Guid? FacilityId { get; init; }
    public Guid? ClientId { get; init; }
    public DateTime StartDateUtc { get; init; }
    public DateTime EndDateUtc { get; init; }
    public DateTime CalculatedAtUtc { get; init; }
    public string RevenueRecognitionBasis { get; init; } = "NetBilledOperatingRevenue_TaxExcluded";
    public IReadOnlyList<RevenueReconciliationCurrencyRowDto> CurrencyReconciliations { get; init; } = [];
    public IReadOnlyList<ValuationCoverageCategoryDto> CoverageMatrix { get; init; } = [];
    public string AntiDoubleCountingNote { get; init; } = "Invoiced BillableActivities (InvoiceId != null) are excluded from UnbilledRatedRevenue so activities are never counted twice alongside Issued Invoice lines. Payments received reduce AR and are never counted as new revenue. Tax collected is excluded from Operating Revenue.";
}

public record RevenueReconciliationCurrencyRowDto
{
    public string CurrencyCode { get; init; } = string.Empty;
    public int IssuedInvoiceCount { get; init; }
    public int DraftInvoiceCount { get; init; }
    public int VoidedInvoiceCount { get; init; }
    public int CreditNoteCount { get; init; }
    public int UnbilledRatedActivityCount { get; init; }
    public int InvoicedActivityExcludedFromUnbilledCount { get; init; }

    public decimal PostedInvoiceSubtotalRevenue { get; init; }
    public decimal CreditNotesDeducted { get; init; }
    public decimal NetOperatingRevenue { get; init; }
    public decimal TaxCollectedExcluded { get; init; }
    public decimal GrossInvoicedTotalWithTax { get; init; }
    public decimal UnbilledRatedActivityRevenue { get; init; }
    public decimal DraftInvoiceSubtotalExcluded { get; init; }
    public decimal VoidedInvoiceSubtotalExcluded { get; init; }
    public decimal DisputedInvoiceSubtotal { get; init; }
    public decimal PaymentsReceivedNotNewRevenue { get; init; }
    public decimal OutstandingReceivablesBalance { get; init; }
}

public record ValuationCoverageCategoryDto
{
    public string Category { get; init; } = string.Empty;
    public string Status { get; init; } = "Unavailable"; // Authoritative | Partial | EstimatedOnly | Unavailable
    public int AuthoritativeRecordCount { get; init; }
    public int EstimatedRecordCount { get; init; }
    public int MissingOrInvalidCurrencyCount { get; init; }
    public string Notes { get; init; } = string.Empty;
}

public record ProfitabilityRecalculationResultDto
{
    public Guid FacilityId { get; init; }
    public DateTime StartDateUtc { get; init; }
    public DateTime EndDateUtc { get; init; }
    public DateTime CalculatedAtUtc { get; init; }
    public int InvoicesEvaluated { get; init; }
    public int CreditNotesEvaluated { get; init; }
    public int CarrierCostRecordsEvaluated { get; init; }
    public int WorkforceSummariesEvaluated { get; init; }
    public int DailySummariesRebuilt { get; init; }
    public string Status { get; init; } = "Completed";
}
