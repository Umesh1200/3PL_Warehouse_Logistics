using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Warehouse3PL.Domain.Entities.Analytics;

namespace Warehouse3PL.Infrastructure.Persistence.Configurations;

public class DailyClientProfitabilityPartitionConfiguration : IEntityTypeConfiguration<DailyClientProfitabilityPartition>
{
    public void Configure(EntityTypeBuilder<DailyClientProfitabilityPartition> builder)
    {
        builder.ToTable("daily_client_profitability_partitions");

        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id)
            .HasColumnName("partition_id")
            .ValueGeneratedNever();

        builder.Property(p => p.ClientId).HasColumnName("client_id").IsRequired();
        builder.Property(p => p.FacilityId).HasColumnName("facility_id").IsRequired();
        builder.Property(p => p.DateUtc).HasColumnName("date_utc").IsRequired();
        builder.Property(p => p.CurrencyCode).HasColumnName("currency_code").HasMaxLength(3).IsRequired();

        builder.Property(p => p.AllocationPolicyIdentity).HasColumnName("allocation_policy_identity").HasMaxLength(80).IsRequired();
        builder.Property(p => p.AllocationPolicyVersion).HasColumnName("allocation_policy_version").IsRequired();
        builder.Property(p => p.AllocationDriverUnit).HasColumnName("allocation_driver_unit").HasMaxLength(64).IsRequired();
        builder.Property(p => p.DriverQuantity).HasColumnName("driver_quantity").HasPrecision(18, 4).IsRequired();
        builder.Property(p => p.AllocationDenominator).HasColumnName("allocation_denominator").HasPrecision(18, 4).IsRequired();

        builder.Property(p => p.IssuedInvoiceCount).HasColumnName("issued_invoice_count").IsRequired();
        builder.Property(p => p.CreditNoteCount).HasColumnName("credit_note_count").IsRequired();
        builder.Property(p => p.UnresolvedTaxCreditNotesCount).HasColumnName("unresolved_tax_credit_notes_count").IsRequired();
        builder.Property(p => p.PostedInvoiceSubtotal).HasColumnName("posted_invoice_subtotal").HasPrecision(18, 4).IsRequired();
        builder.Property(p => p.CreditNotesRevenueDeducted).HasColumnName("credit_notes_revenue_deducted").HasPrecision(18, 4).IsRequired();
        builder.Property(p => p.CreditNotesTaxReversed).HasColumnName("credit_notes_tax_reversed").HasPrecision(18, 4).IsRequired();
        builder.Property(p => p.UnresolvedTaxCreditNotesAmount).HasColumnName("unresolved_tax_credit_notes_amount").HasPrecision(18, 4).IsRequired();
        builder.Property(p => p.NetOperatingRevenue).HasColumnName("net_operating_revenue").HasPrecision(18, 4).IsRequired();
        builder.Property(p => p.TaxCollectedExcluded).HasColumnName("tax_collected_excluded").HasPrecision(18, 4).IsRequired();
        builder.Property(p => p.UnbilledRatedRevenue).HasColumnName("unbilled_rated_revenue").HasPrecision(18, 4).IsRequired();
        builder.Property(p => p.DraftInvoiceSubtotalExcluded).HasColumnName("draft_invoice_subtotal_excluded").HasPrecision(18, 4).IsRequired();
        builder.Property(p => p.VoidedInvoiceSubtotalExcluded).HasColumnName("voided_invoice_subtotal_excluded").HasPrecision(18, 4).IsRequired();
        builder.Property(p => p.DisputedInvoiceSubtotal).HasColumnName("disputed_invoice_subtotal").HasPrecision(18, 4).IsRequired();
        builder.Property(p => p.PaymentsReceivedNotNewRevenue).HasColumnName("payments_received_not_new_revenue").HasPrecision(18, 4).IsRequired();
        builder.Property(p => p.OutstandingReceivablesBalance).HasColumnName("outstanding_receivables_balance").HasPrecision(18, 4).IsRequired();

        builder.Property(p => p.StorageRevenue).HasColumnName("storage_revenue").HasPrecision(18, 4).IsRequired();
        builder.Property(p => p.HandlingRevenue).HasColumnName("handling_revenue").HasPrecision(18, 4).IsRequired();
        builder.Property(p => p.FreightRevenue).HasColumnName("freight_revenue").HasPrecision(18, 4).IsRequired();
        builder.Property(p => p.VasRevenue).HasColumnName("vas_revenue").HasPrecision(18, 4).IsRequired();
        builder.Property(p => p.UnattributedInvoiceRevenue).HasColumnName("unattributed_invoice_revenue").HasPrecision(18, 4).IsRequired();
        builder.Property(p => p.UnattributedRevenueAdjustment).HasColumnName("unattributed_revenue_adjustment").HasPrecision(18, 4).IsRequired();

        builder.Property(p => p.DirectTransportationCost).HasColumnName("direct_transportation_cost").HasPrecision(18, 4).IsRequired();
        builder.Property(p => p.AllocatedAuthoritativeLaborCost).HasColumnName("allocated_authoritative_labor_cost").HasPrecision(18, 4).IsRequired();
        builder.Property(p => p.AllocatedAuthoritativeIdleCost).HasColumnName("allocated_authoritative_idle_cost").HasPrecision(18, 4).IsRequired();
        builder.Property(p => p.TotalAuthoritativeCost).HasColumnName("total_authoritative_cost").HasPrecision(18, 4).IsRequired();

        builder.Property(p => p.EstimatedUninvoicedFreightCost).HasColumnName("estimated_uninvoiced_freight_cost").HasPrecision(18, 4).IsRequired();
        builder.Property(p => p.EstimatedIdleLaborCost).HasColumnName("estimated_idle_labor_cost").HasPrecision(18, 4).IsRequired();
        builder.Property(p => p.TotalSeparatelyTrackedEstimatedCost).HasColumnName("total_separately_tracked_estimated_cost").HasPrecision(18, 4).IsRequired();

        builder.Property(p => p.AuthoritativeContribution).HasColumnName("authoritative_contribution").HasPrecision(18, 4);
        builder.Property(p => p.PartialContributionMarginPercent).HasColumnName("partial_contribution_margin_percent").HasPrecision(18, 2);
        builder.Property(p => p.HasRevenueEvidence).HasColumnName("has_revenue_evidence").IsRequired();
        builder.Property(p => p.HasAuthoritativeCostEvidence).HasColumnName("has_authoritative_cost_evidence").IsRequired();
        builder.Property(p => p.HasEstimatedCostEvidence).HasColumnName("has_estimated_cost_evidence").IsRequired();
        builder.Property(p => p.ValuationCompletenessStatus).HasColumnName("valuation_completeness_status").HasMaxLength(64).IsRequired();
        builder.Property(p => p.CalculatedAtUtc).HasColumnName("calculated_at_utc").IsRequired();

        builder.Property(p => p.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(p => p.CreatedBy).HasColumnName("created_by");
        builder.Property(p => p.UpdatedAt).HasColumnName("updated_at");
        builder.Property(p => p.UpdatedBy).HasColumnName("updated_by");

        builder.HasIndex(p => new { p.ClientId, p.FacilityId, p.DateUtc, p.CurrencyCode, p.AllocationPolicyIdentity })
            .HasDatabaseName("uq_daily_client_prof_part_cli_fac_dt_curr_pol")
            .IsUnique();

        builder.HasIndex(p => new { p.FacilityId, p.DateUtc, p.CurrencyCode })
            .HasDatabaseName("ix_daily_client_prof_part_fac_dt_curr");
    }
}
