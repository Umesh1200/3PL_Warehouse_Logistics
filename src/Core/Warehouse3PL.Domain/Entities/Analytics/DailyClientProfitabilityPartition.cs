using Warehouse3PL.Domain.Common;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Domain.Entities.Analytics;

/// <summary>
/// Phase 7.5.5 (P755-F05): Canonical currency-partitioned daily client profitability projection.
/// Uniquely keyed by (ClientId, FacilityId, DateUtc, CurrencyCode, AllocationPolicyIdentity) so that:
/// - Multi-currency activity for the same client/facility/day is preserved without silently discarding any currency.
/// - Negative net billed revenue is preserved without Math.Max(0, ...) clamping.
/// - Authoritative vs separately tracked estimated costs, tax exclusions, credit-note splits,
///   and valuation completeness evidence flags remain exact and identical to live canonical calculations.
/// </summary>
public class DailyClientProfitabilityPartition : AuditableEntity<Guid>, ITenantEntity
{
    public Guid ClientId { get; set; }
    public Guid FacilityId { get; set; }
    public DateTime DateUtc { get; set; }
    public string CurrencyCode { get; set; } = string.Empty;

    // Allocation policy provenance
    public string AllocationPolicyIdentity { get; set; } = "SHARED_LABOR_ACTIVITY_COUNT_V2";
    public int AllocationPolicyVersion { get; set; } = 2;
    public string AllocationDriverUnit { get; set; } = "NormalizedBillableActivityCount";
    public decimal DriverQuantity { get; set; }
    public decimal AllocationDenominator { get; set; }

    // Revenue & Tax-Excluded Commercial Reconciliation (negative net revenue explicitly allowed)
    public int IssuedInvoiceCount { get; set; }
    public int CreditNoteCount { get; set; }
    public int UnresolvedTaxCreditNotesCount { get; set; }
    public decimal PostedInvoiceSubtotal { get; set; }
    public decimal CreditNotesRevenueDeducted { get; set; }
    public decimal CreditNotesTaxReversed { get; set; }
    public decimal UnresolvedTaxCreditNotesAmount { get; set; }
    public decimal NetOperatingRevenue { get; set; }
    public decimal TaxCollectedExcluded { get; set; }
    public decimal UnbilledRatedRevenue { get; set; }
    public decimal DraftInvoiceSubtotalExcluded { get; set; }
    public decimal VoidedInvoiceSubtotalExcluded { get; set; }
    public decimal DisputedInvoiceSubtotal { get; set; }
    public decimal PaymentsReceivedNotNewRevenue { get; set; }
    public decimal OutstandingReceivablesBalance { get; set; }

    // Service-Category Revenue Attribution
    public decimal StorageRevenue { get; set; }
    public decimal HandlingRevenue { get; set; }
    public decimal FreightRevenue { get; set; }
    public decimal VasRevenue { get; set; }
    public decimal UnattributedInvoiceRevenue { get; set; }
    public decimal UnattributedRevenueAdjustment { get; set; }

    // Authoritative Operating Costs
    public decimal DirectTransportationCost { get; set; }
    public decimal AllocatedAuthoritativeLaborCost { get; set; }
    public decimal AllocatedAuthoritativeIdleCost { get; set; }
    public decimal TotalAuthoritativeCost { get; set; }

    // Separately Tracked Estimated Costs (NEVER folded into AuthoritativeContribution)
    public decimal EstimatedUninvoicedFreightCost { get; set; }
    public decimal EstimatedIdleLaborCost { get; set; }
    public decimal TotalSeparatelyTrackedEstimatedCost { get; set; }

    // Contribution & Completeness Evidence Flags
    public decimal? AuthoritativeContribution { get; set; }
    public decimal? PartialContributionMarginPercent { get; set; }
    public bool HasRevenueEvidence { get; set; }
    public bool HasAuthoritativeCostEvidence { get; set; }
    public bool HasEstimatedCostEvidence { get; set; }
    public string ValuationCompletenessStatus { get; set; } = "NoData";
    public DateTime CalculatedAtUtc { get; set; }

    public DailyClientProfitabilityPartition()
    {
        Id = Guid.NewGuid();
    }

    public static DailyClientProfitabilityPartition Create(
        Guid clientId,
        Guid facilityId,
        DateTime dateUtc,
        string currencyCode,
        string allocationPolicyIdentity,
        int allocationPolicyVersion,
        DateTime calculatedAtUtc)
    {
        if (clientId == Guid.Empty)
            throw new ValidationException(nameof(clientId), "ClientId is required.");
        if (facilityId == Guid.Empty)
            throw new ValidationException(nameof(facilityId), "FacilityId is required.");
        if (string.IsNullOrWhiteSpace(currencyCode) || currencyCode.Trim().Length != 3)
            throw new ValidationException(nameof(currencyCode), "A valid 3-letter ISO currency code is required.");

        return new DailyClientProfitabilityPartition
        {
            Id = Guid.NewGuid(),
            ClientId = clientId,
            FacilityId = facilityId,
            DateUtc = DateTime.SpecifyKind(dateUtc.Date, DateTimeKind.Utc),
            CurrencyCode = currencyCode.Trim().ToUpperInvariant(),
            AllocationPolicyIdentity = string.IsNullOrWhiteSpace(allocationPolicyIdentity)
                ? "SHARED_LABOR_ACTIVITY_COUNT_V2"
                : allocationPolicyIdentity.Trim(),
            AllocationPolicyVersion = allocationPolicyVersion,
            CalculatedAtUtc = DateTime.SpecifyKind(calculatedAtUtc, DateTimeKind.Utc)
        };
    }
}
