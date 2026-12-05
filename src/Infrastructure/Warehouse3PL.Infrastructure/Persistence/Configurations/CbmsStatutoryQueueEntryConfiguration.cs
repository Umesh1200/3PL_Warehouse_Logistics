using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Warehouse3PL.Domain.Entities.Billing;

namespace Warehouse3PL.Infrastructure.Persistence.Configurations;

public class CbmsStatutoryQueueEntryConfiguration : IEntityTypeConfiguration<CbmsStatutoryQueueEntry>
{
    public void Configure(EntityTypeBuilder<CbmsStatutoryQueueEntry> builder)
    {
        builder.ToTable("cbms_statutory_queue_entries");

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("queue_entry_id").ValueGeneratedNever();
        builder.Property(e => e.ClientId).HasColumnName("client_id").IsRequired();
        builder.Property(e => e.FacilityId).HasColumnName("facility_id");
        builder.Property(e => e.LegalEntityId).HasColumnName("legal_entity_id").IsRequired();
        builder.Property(e => e.DocumentType).HasColumnName("document_type").HasConversion<string>().HasMaxLength(32).IsRequired();
        builder.Property(e => e.DocumentId).HasColumnName("document_id").IsRequired();
        builder.Property(e => e.DocumentNumber).HasColumnName("document_number").HasMaxLength(64).IsRequired();
        builder.Property(e => e.FiscalYearLabel).HasColumnName("fiscal_year_label").HasMaxLength(16).IsRequired();
        builder.Property(e => e.SellerPanSnapshot).HasColumnName("seller_pan_snapshot").HasMaxLength(64).IsRequired();
        builder.Property(e => e.IroSoftwarePermitRefSnapshot).HasColumnName("iro_software_permit_ref_snapshot").HasMaxLength(128).IsRequired();
        builder.Property(e => e.BuyerNameSnapshot).HasColumnName("buyer_name_snapshot").HasMaxLength(200).IsRequired();
        builder.Property(e => e.BuyerTaxNumberSnapshot).HasColumnName("buyer_tax_number_snapshot").HasMaxLength(64);
        builder.Property(e => e.Currency).HasColumnName("currency").HasMaxLength(3).IsRequired();
        builder.Property(e => e.SubtotalAmount).HasColumnName("subtotal_amount").HasPrecision(18, 4);
        builder.Property(e => e.TaxAmount).HasColumnName("tax_amount").HasPrecision(18, 4);
        builder.Property(e => e.TotalAmount).HasColumnName("total_amount").HasPrecision(18, 4).IsRequired();
        builder.Property(e => e.IsTaxBreakdownResolved).HasColumnName("is_tax_breakdown_resolved").HasDefaultValue(true).IsRequired();
        builder.Property(e => e.TaxBreakdownStatus).HasColumnName("tax_breakdown_status").HasMaxLength(64).HasDefaultValue("RESOLVED").IsRequired();
        builder.Property(e => e.PayloadHashSha256).HasColumnName("payload_hash_sha256").HasMaxLength(64).IsRequired();
        builder.Property(e => e.CanonicalPayloadJson).HasColumnName("canonical_payload_json").IsRequired();
        builder.Property(e => e.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(40).IsRequired();
        builder.Property(e => e.StatusReason).HasColumnName("status_reason").HasMaxLength(500);
        builder.Property(e => e.QueuedAtUtc).HasColumnName("queued_at_utc").IsRequired();
        builder.Property(e => e.QueuedByUserId).HasColumnName("queued_by_user_id").IsRequired();
        builder.Property(e => e.LastTransitionAtUtc).HasColumnName("last_transition_at_utc").IsRequired();
        builder.Property(e => e.LastTransitionByUserId).HasColumnName("last_transition_by_user_id").IsRequired();

        // Auditing
        builder.Property(e => e.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(e => e.CreatedBy).HasColumnName("created_by");
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at");
        builder.Property(e => e.UpdatedBy).HasColumnName("updated_by");

        // Idempotent queue entry uniqueness per document
        builder.HasIndex(e => new { e.DocumentType, e.DocumentId })
            .HasDatabaseName("ix_cbms_queue_entries_doc_unique")
            .IsUnique();

        builder.HasIndex(e => new { e.ClientId, e.FacilityId, e.Status, e.QueuedAtUtc })
            .HasDatabaseName("ix_cbms_queue_entries_client_fac_status");

        builder.HasOne(e => e.Client)
            .WithMany()
            .HasForeignKey(e => e.ClientId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(e => e.AuditLogs)
            .WithOne(a => a.QueueEntry)
            .HasForeignKey(a => a.QueueEntryId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
