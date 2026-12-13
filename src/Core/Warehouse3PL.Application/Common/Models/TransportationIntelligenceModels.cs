using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Application.Common.Models;

/// <summary>
/// Phase 7.5.4: Facility/client-scoped Transportation Overview &amp; Shipment Performance DTO.
/// Every KPI numerator, denominator, and eligible population is explicitly disclosed.
/// Unavailable or insufficient evidence is returned as null — never fabricated as 0%.
/// </summary>
public record TransportationOverviewDto
{
    public Guid? FacilityId { get; init; }
    public Guid? ClientId { get; init; }
    public string? FacilityTimezone { get; init; }
    public string? FacilityLocalDate { get; init; }
    public string? CountryCode { get; init; }
    public string? ReportingCurrencyCode { get; init; }
    public DateTime StartDateUtc { get; init; }
    public DateTime EndDateUtc { get; init; }
    public DateTime CalculatedAtUtc { get; init; }
    public string DataFreshnessStatus { get; init; } = "Fresh";

    // Eligible lifecycle counts (undelivered shipments are never counted as completed deliveries)
    public int TotalShipments { get; init; }
    public int PendingCount { get; init; }
    public int InTransitCount { get; init; }
    public int DispatchedCount { get; init; }
    public int DeliveredCount { get; init; }
    public int OnTimeCount { get; init; }
    public int LateCount { get; init; }
    public int UnknownSlaOutcomeCount { get; init; }
    public int DeliveryExceptionCount { get; init; }
    public int FirstAttemptEligibleCount { get; init; }
    public int FirstAttemptSuccessCount { get; init; }
    public int FirstAttemptFailureCount { get; init; }
    public int FirstAttemptUnknownCount { get; init; }
    public int ExcludedInvalidTransitCount { get; init; }

    // Authoritative nullable KPIs (null when eligible denominator == 0)
    public decimal? OnTimeDeliveryRatePercent { get; init; }
    public decimal? FirstAttemptDeliveryRatePercent { get; init; }
    public decimal? DeliveryExceptionRatePercent { get; init; }
    public decimal? AverageTransitDays { get; init; }
    public decimal? MedianTransitDays { get; init; }
    public int TransitSampleSize { get; init; }
    public int MinimumSampleSize { get; init; } = 30;
    public bool IsStatisticallyReliable { get; init; }

    public IReadOnlyList<TransportationDailyTrendPointDto> DailyTrends { get; init; } = [];
    public IReadOnlyList<TransportationCarrierOverviewRowDto> CarrierScorecards { get; init; } = [];
    public IReadOnlyList<TransportationServiceLevelRowDto> ServiceLevelBreakdowns { get; init; } = [];
    public IReadOnlyDictionary<string, string> KpiDefinitions { get; init; } = new Dictionary<string, string>();
}

public record TransportationDailyTrendPointDto
{
    public DateTime DateUtc { get; init; }
    public int DispatchedCount { get; init; }
    public int DeliveredCount { get; init; }
    public int OnTimeCount { get; init; }
    public int LateCount { get; init; }
    public int ExceptionCount { get; init; }
}

public record TransportationCarrierOverviewRowDto
{
    public string CarrierCode { get; init; } = string.Empty;
    public string CarrierName { get; init; } = string.Empty;
    public IReadOnlyList<string> ServiceLevels { get; init; } = [];
    public int EligibleShipmentCount { get; init; }
    public int DeliveredCount { get; init; }
    public int OnTimeCount { get; init; }
    public int LateCount { get; init; }
    public int UnknownSlaCount { get; init; }
    public int FirstAttemptEligibleCount { get; init; }
    public int FirstAttemptSuccessCount { get; init; }
    public int FirstAttemptFailureCount { get; init; }
    public int FirstAttemptUnknownCount { get; init; }
    public int ExceptionCount { get; init; }
    public decimal? OnTimeDeliveryRatePercent { get; init; }
    public decimal? FirstAttemptDeliveryRatePercent { get; init; }
    public decimal? AverageTransitDays { get; init; }
    public decimal? MedianTransitDays { get; init; }
    public int SampleSize { get; init; }
    public bool IsStatisticallyReliable { get; init; }
    public bool HasConfiguredSlaPolicy { get; init; }
}

public record TransportationServiceLevelRowDto
{
    public string ServiceLevel { get; init; } = string.Empty;
    public int ShipmentCount { get; init; }
    public int DeliveredCount { get; init; }
    public decimal? OnTimeDeliveryRatePercent { get; init; }
    public decimal? AverageTransitDays { get; init; }
    public int ExceptionCount { get; init; }
}

/// <summary>
/// Phase 7.5.4: Multi-currency Freight Cost &amp; Reconciliation Summary DTO.
/// Preserves native source currency partitions (never summing NPR/USD/EUR raw) and applies
/// optional reporting-currency conversion strictly via effective-dated VerifiedApproved FX rates.
/// Distinguishes expected/estimated/actual/reconciled/zero/missing charges explicitly.
/// </summary>
public record TransportationFreightSummaryDto
{
    public Guid? FacilityId { get; init; }
    public Guid? ClientId { get; init; }
    public string? FacilityTimezone { get; init; }
    public string? CountryCode { get; init; }
    public string? ReportingCurrencyCode { get; init; }
    public string? RequestedReportingCurrency { get; init; }
    public string ValuationStatus { get; init; } = "NoData";
    public bool IsMonetaryDataAvailable { get; init; }
    public bool IsMixedCurrency { get; init; }
    public DateTime StartDateUtc { get; init; }
    public DateTime EndDateUtc { get; init; }
    public DateTime AsOfUtc { get; init; }
    public DateTime CalculatedAtUtc { get; init; }

    public int TotalShipmentsEvaluated { get; init; }
    public int ShipmentsWithExpectedCost { get; init; }
    public int ShipmentsWithEstimatedReevaluation { get; init; }
    public int ShipmentsWithActualCost { get; init; }
    public int ShipmentsWithReconciledCost { get; init; }
    public int ShipmentsWithMissingCost { get; init; }
    public int ShipmentsWithExplicitZeroCost { get; init; }
    public int UnreconciledShipmentCount { get; init; }
    public int DiscrepancyCount { get; init; }
    public int CurrencyMismatchCount { get; init; }
    public decimal CostCoveragePercent { get; init; }
    public decimal DisplayComparisonTolerance { get; init; } = 0.01m;
    public string ComparisonToleranceNote { get; init; } = "Analytical display indicator only (0.01); does not override authoritative billing or invoice reconciliation tolerances.";

    public IReadOnlyList<TransportationFreightCurrencyPartitionDto> CurrencyPartitions { get; init; } = [];
    public IReadOnlyList<TransportationCarrierFreightRowDto> CarrierBreakdowns { get; init; } = [];
    public IReadOnlyList<TransportationReconciliationRowDto> ReconciliationRecords { get; init; } = [];
}

public record TransportationFreightCurrencyPartitionDto
{
    public string CurrencyCode { get; init; } = string.Empty;
    public int ShipmentCount { get; init; }
    public int ActualCostedShipmentCount { get; init; }
    public int ExpectedCostedShipmentCount { get; init; }
    public int MonetaryComponentCount { get; init; }
    public int CostedRecordCount { get; init; }
    public decimal? ExpectedFreightCost { get; init; }
    public decimal? ReconstructedEstimatedFreightCost { get; init; }
    public decimal? EstimatedFreightCost { get; init; }
    public decimal? ActualRecordedFreightCost { get; init; }
    public decimal? ReconciledFreightCost { get; init; }
    public decimal? AccessorialCost { get; init; }
    public decimal? FreightVariance { get; init; }
    public decimal? EstimatedFreightVariance { get; init; }
    public decimal? CostPerShipment { get; init; }
    public decimal? CostPerKg { get; init; }
    public int UnreconciledCount { get; init; }
    public int DiscrepancyCount { get; init; }

    // Approved FX conversion to reporting currency (null when FxUnavailable or NotRequested)
    public string FxStatus { get; init; } = "NotRequested";
    public string? ConvertedReportingCurrencyCode { get; init; }
    public decimal? ConvertedActualFreightCost { get; init; }
    public decimal? ConvertedExpectedFreightCost { get; init; }
    public decimal? AppliedFxRate { get; init; }
    public DateTime? FxRateEffectiveDateUtc { get; init; }
    public string? FxRateSource { get; init; }
    public string? FxRateProvenance { get; init; }
}

public record TransportationCarrierFreightRowDto
{
    public string CarrierCode { get; init; } = string.Empty;
    public string ServiceLevel { get; init; } = string.Empty;
    public string CurrencyCode { get; init; } = string.Empty;
    public int ShipmentCount { get; init; }
    public int MonetaryComponentCount { get; init; }
    public decimal? ExpectedFreightCost { get; init; }
    public decimal? ActualRecordedFreightCost { get; init; }
    public decimal? AccessorialCost { get; init; }
    public decimal? FreightVariance { get; init; }
    public int DiscrepancyCount { get; init; }
}

public record TransportationReconciliationRowDto
{
    public Guid ShipmentId { get; init; }
    public Guid CarrierCostRecordId { get; init; }
    public string TrackingNumber { get; init; } = string.Empty;
    public string CarrierCode { get; init; } = string.Empty;
    public string ServiceLevel { get; init; } = string.Empty;
    public string CostStatus { get; init; } = string.Empty;
    public string? CarrierInvoiceNumber { get; init; }

    public decimal? ExpectedCharge { get; init; }
    public string? ExpectedCurrency { get; init; }
    public string ExpectedChargeBasis { get; init; } = "Unavailable";
    public string ExpectedChargeProvenance { get; init; } = "Unavailable";
    public string? AgreementCode { get; init; }
    public int? AgreementVersion { get; init; }

    public decimal? EstimatedReevaluatedCharge { get; init; }
    public string? EstimatedReevaluatedCurrency { get; init; }

    public decimal? ActualCharge { get; init; }
    public string? ActualCurrency { get; init; }
    public string ActualChargeProvenance { get; init; } = "Unavailable";

    public decimal? AccessorialCharge { get; init; }
    public string? AccessorialCurrency { get; init; }
    public decimal? VarianceAmount { get; init; }
    public string? VarianceCurrency { get; init; }
    public decimal? EstimatedVarianceAmount { get; init; }
    public string? EstimatedVarianceCurrency { get; init; }
    public bool HasCurrencyMismatch { get; init; }
    public string ReconciliationStatus { get; init; } = "Unreconciled";
    public string? ExceptionReason { get; init; }
    public DateTime AssessedAtUtc { get; init; }
    public DateTime? ReconciledAtUtc { get; init; }
}

public record TransportationRecalculationResultDto
{
    public Guid FacilityId { get; init; }
    public DateTime StartDateUtc { get; init; }
    public DateTime EndDateUtc { get; init; }
    public DateTime CalculatedAtUtc { get; init; }
    public int ComplianceRecordsProcessed { get; init; }
    public int DispatchedRecordsProcessed { get; init; }
    public int DeliveredRecordsProcessed { get; init; }
    public int ExceptionsAttributed { get; init; }
    public int UnattributedHistoricalExceptionsCount { get; init; }
    public int DailyPerformanceRecordsRebuilt { get; init; }
    public int LaneSummariesRebuilt { get; init; }
    public int CostRecordsEvaluated { get; init; }
    public string Status { get; init; } = "Completed";
}
