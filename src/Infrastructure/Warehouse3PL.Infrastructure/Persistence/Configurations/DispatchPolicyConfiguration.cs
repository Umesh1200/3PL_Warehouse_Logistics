using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Warehouse3PL.Domain.Entities.Transportation;

namespace Warehouse3PL.Infrastructure.Persistence.Configurations;

public class DispatchPolicyConfiguration : IEntityTypeConfiguration<DispatchPolicy>
{
    public void Configure(EntityTypeBuilder<DispatchPolicy> builder)
    {
        builder.ToTable("dispatch_policies");
        builder.HasKey(p => p.Id);

        builder.Property(p => p.Id).HasColumnName("id");
        builder.Property(p => p.PolicyCode).HasColumnName("policy_code").HasMaxLength(50).IsRequired();
        builder.Property(p => p.Name).HasColumnName("name").HasMaxLength(150).IsRequired();
        builder.Property(p => p.CountryCode).HasColumnName("country_code").HasMaxLength(2);
        builder.Property(p => p.FacilityId).HasColumnName("facility_id");
        builder.Property(p => p.ClientId).HasColumnName("client_id");
        builder.Property(p => p.CarrierMasterId).HasColumnName("carrier_master_id");

        builder.Property(p => p.RequireDriverProfile).HasColumnName("require_driver_profile").IsRequired();
        builder.Property(p => p.RequireVehicleAssignment).HasColumnName("require_vehicle_assignment").IsRequired();
        builder.Property(p => p.EnforceVehicleCapacity).HasColumnName("enforce_vehicle_capacity").IsRequired();
        builder.Property(p => p.RequireBillOfLadingBeforeDispatch).HasColumnName("require_bill_of_lading_before_dispatch").IsRequired();
        builder.Property(p => p.RequireCustodyAcknowledgment).HasColumnName("require_custody_acknowledgment").IsRequired();

        builder.Property(p => p.EnableConditionalVcts).HasColumnName("enable_conditional_vcts").IsRequired();
        builder.Property(p => p.BlockDispatchOnMissingVctsData).HasColumnName("block_dispatch_on_missing_vcts_data").IsRequired();
        builder.Property(p => p.VctsConsignmentThresholdAmount).HasColumnName("vcts_consignment_threshold_amount").HasPrecision(14, 2);

        builder.Property(p => p.EffectiveFromUtc).HasColumnName("effective_from_utc").IsRequired();
        builder.Property(p => p.EffectiveToUtc).HasColumnName("effective_to_utc");

        builder.Property(p => p.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(p => p.IsActive).HasColumnName("is_active").IsRequired();
        builder.Property(p => p.Version).HasColumnName("version").IsRequired().IsConcurrencyToken();
        builder.Property(p => p.ConfigRevision).HasColumnName("config_revision").IsRequired().IsConcurrencyToken();
        builder.Property(p => p.Notes).HasColumnName("notes").HasMaxLength(500);

        builder.Property(p => p.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(p => p.CreatedBy).HasColumnName("created_by");
        builder.Property(p => p.UpdatedAt).HasColumnName("updated_at");
        builder.Property(p => p.UpdatedBy).HasColumnName("updated_by");
        builder.Property(p => p.IsDeleted).HasColumnName("is_deleted").IsRequired();
        builder.Property(p => p.DeletedAt).HasColumnName("deleted_at");
        builder.Property(p => p.DeletedBy).HasColumnName("deleted_by");

        builder.HasOne(p => p.Facility).WithMany().HasForeignKey(p => p.FacilityId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(p => p.Client).WithMany().HasForeignKey(p => p.ClientId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(p => p.CarrierMaster).WithMany().HasForeignKey(p => p.CarrierMasterId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(p => new { p.PolicyCode, p.CountryCode, p.FacilityId, p.ClientId, p.CarrierMasterId, p.Version })
            .HasDatabaseName("ix_dispatch_policies_scope_unique")
            .IsUnique()
            .AreNullsDistinct(false)
            .HasFilter("is_deleted = false");

        builder.HasIndex(p => new { p.IsActive, p.Status, p.CountryCode, p.FacilityId })
            .HasDatabaseName("ix_dispatch_policies_active_scope");
    }
}
