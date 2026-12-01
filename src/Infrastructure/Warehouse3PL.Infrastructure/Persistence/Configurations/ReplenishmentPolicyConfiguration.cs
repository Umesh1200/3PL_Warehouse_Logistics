using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Warehouse3PL.Domain.Entities.Inventory;

namespace Warehouse3PL.Infrastructure.Persistence.Configurations;

public class ReplenishmentPolicyConfiguration : IEntityTypeConfiguration<ReplenishmentPolicy>
{
    public void Configure(EntityTypeBuilder<ReplenishmentPolicy> builder)
    {
        builder.ToTable("replenishment_policies", t =>
        {
            t.HasCheckConstraint(
                "ck_replenishment_policies_scope_client",
                "(policy_scope = 'FacilityDefault' AND client_id IS NULL) OR (policy_scope = 'ClientOverride' AND client_id IS NOT NULL)");
            t.HasCheckConstraint(
                "ck_replenishment_policies_effective_dates",
                "effective_to_utc IS NULL OR effective_to_utc >= effective_from_utc");
            t.HasCheckConstraint(
                "ck_replenishment_policies_thresholds",
                "min_forward_pick_qty >= 0 AND max_forward_pick_qty > 0 AND max_forward_pick_qty >= min_forward_pick_qty AND trigger_threshold_qty >= min_forward_pick_qty AND trigger_threshold_qty <= max_forward_pick_qty AND (replenishment_qty IS NULL OR replenishment_qty > 0)");
        });

        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).HasColumnName("policy_id").ValueGeneratedNever();
        builder.Property(p => p.ClientId).HasColumnName("client_id");
        builder.Property(p => p.FacilityId).HasColumnName("facility_id").IsRequired();
        builder.Property(p => p.PolicyScope).HasColumnName("policy_scope").HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(p => p.ItemCategoryId).HasColumnName("item_category_id");
        builder.Property(p => p.ItemId).HasColumnName("item_id");
        builder.Property(p => p.SourceZoneId).HasColumnName("source_zone_id");
        builder.Property(p => p.DestinationZoneId).HasColumnName("destination_zone_id");
        builder.Property(p => p.Name).HasColumnName("name").HasMaxLength(150).IsRequired();
        builder.Property(p => p.MinForwardPickQty).HasColumnName("min_forward_pick_qty").HasPrecision(18, 4).IsRequired();
        builder.Property(p => p.MaxForwardPickQty).HasColumnName("max_forward_pick_qty").HasPrecision(18, 4).IsRequired();
        builder.Property(p => p.TriggerThresholdQty).HasColumnName("trigger_threshold_qty").HasPrecision(18, 4).IsRequired();
        builder.Property(p => p.ReplenishmentQty).HasColumnName("replenishment_qty").HasPrecision(18, 4);
        builder.Property(p => p.RoundingStrategy).HasColumnName("rounding_strategy").HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(p => p.ExecutionMode).HasColumnName("execution_mode").HasConversion<string>().HasMaxLength(30).IsRequired();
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

        builder.HasIndex(p => new { p.FacilityId, p.ClientId, p.ItemCategoryId, p.ItemId })
            .HasDatabaseName("ux_replenishment_policies_scope_active")
            .IsUnique()
            .HasFilter("is_active = TRUE AND is_deleted = FALSE");

        builder.HasOne(p => p.Client).WithMany().HasForeignKey(p => p.ClientId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(p => p.Facility).WithMany().HasForeignKey(p => p.FacilityId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(p => p.ItemCategory).WithMany().HasForeignKey(p => p.ItemCategoryId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne(p => p.Item).WithMany().HasForeignKey(p => p.ItemId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(p => p.SourceZone).WithMany().HasForeignKey(p => p.SourceZoneId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(p => p.DestinationZone).WithMany().HasForeignKey(p => p.DestinationZoneId).OnDelete(DeleteBehavior.Restrict);
    }
}
