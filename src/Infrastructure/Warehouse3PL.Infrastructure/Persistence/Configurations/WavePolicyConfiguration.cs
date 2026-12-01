using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Warehouse3PL.Domain.Entities.Outbound;

namespace Warehouse3PL.Infrastructure.Persistence.Configurations;

public class WavePolicyConfiguration : IEntityTypeConfiguration<WavePolicy>
{
    public void Configure(EntityTypeBuilder<WavePolicy> builder)
    {
        builder.ToTable("wave_policies", t =>
        {
            t.HasCheckConstraint(
                "ck_wave_policies_scope_client",
                "(policy_scope = 'FacilityDefault' AND client_id IS NULL) OR (policy_scope = 'ClientOverride' AND client_id IS NOT NULL)");
            t.HasCheckConstraint(
                "ck_wave_policies_effective_dates",
                "effective_to_utc IS NULL OR effective_to_utc >= effective_from_utc");
            t.HasCheckConstraint(
                "ck_wave_policies_limits",
                "max_orders_per_wave > 0 AND (max_order_lines_per_wave IS NULL OR max_order_lines_per_wave > 0) AND (max_units_per_wave IS NULL OR max_units_per_wave > 0)");
        });

        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).HasColumnName("policy_id").ValueGeneratedNever();
        builder.Property(p => p.ClientId).HasColumnName("client_id");
        builder.Property(p => p.FacilityId).HasColumnName("facility_id").IsRequired();
        builder.Property(p => p.PolicyScope).HasColumnName("policy_scope").HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(p => p.Name).HasColumnName("name").HasMaxLength(150).IsRequired();
        builder.Property(p => p.DefaultWaveType).HasColumnName("default_wave_type").HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(p => p.AllowedWaveType).HasColumnName("allowed_wave_type").HasConversion<string>().HasMaxLength(30);
        builder.Property(p => p.MaxOrdersPerWave).HasColumnName("max_orders_per_wave").HasDefaultValue(20).IsRequired();
        builder.Property(p => p.MaxOrderLinesPerWave).HasColumnName("max_order_lines_per_wave");
        builder.Property(p => p.MaxUnitsPerWave).HasColumnName("max_units_per_wave").HasPrecision(18, 4);
        builder.Property(p => p.GroupingCriteria).HasColumnName("grouping_criteria").HasConversion<string>().HasMaxLength(40).IsRequired();
        builder.Property(p => p.AllowPartialAllocatedOrders).HasColumnName("allow_partial_allocated_orders").IsRequired();
        builder.Property(p => p.AutoReleaseOnCreate).HasColumnName("auto_release_on_create").IsRequired();
        builder.Property(p => p.ShippingCutoffTimeUtc).HasColumnName("shipping_cutoff_time_utc");
        builder.Property(p => p.PickingMethod).HasColumnName("picking_method").HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(p => p.Priority).HasColumnName("priority").HasDefaultValue(100).IsRequired();
        builder.Property(p => p.EffectiveFromUtc).HasColumnName("effective_from_utc").IsRequired();
        builder.Property(p => p.EffectiveToUtc).HasColumnName("effective_to_utc");
        builder.Property(p => p.ConfigRevision).HasColumnName("config_revision").HasDefaultValue(1).IsRequired();
        builder.Property(p => p.IsActive).HasColumnName("is_active").IsRequired();
        builder.Property(p => p.Version).HasColumnName("version").IsConcurrencyToken().HasDefaultValue(1u);
        builder.Property(p => p.IsDeleted).HasColumnName("is_deleted").IsRequired();
        builder.Property(p => p.DeletedAt).HasColumnName("deleted_at");
        builder.Property(p => p.DeletedBy).HasColumnName("deleted_by");
        builder.Property(p => p.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(p => p.CreatedBy).HasColumnName("created_by");
        builder.Property(p => p.UpdatedAt).HasColumnName("updated_at");
        builder.Property(p => p.UpdatedBy).HasColumnName("updated_by");

        builder.HasIndex(p => new { p.FacilityId, p.ClientId })
            .HasDatabaseName("ux_wave_policies_scope_active")
            .IsUnique()
            .HasFilter("is_active = TRUE AND is_deleted = FALSE");

        builder.HasOne(p => p.Client).WithMany().HasForeignKey(p => p.ClientId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(p => p.Facility).WithMany().HasForeignKey(p => p.FacilityId).OnDelete(DeleteBehavior.Restrict);
    }
}
