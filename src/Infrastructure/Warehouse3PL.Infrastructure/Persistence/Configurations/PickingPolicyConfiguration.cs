using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Infrastructure.Persistence.Configurations;

public class PickingPolicyConfiguration : IEntityTypeConfiguration<PickingPolicy>
{
    public void Configure(EntityTypeBuilder<PickingPolicy> builder)
    {
        builder.ToTable("picking_policies", t =>
        {
            t.HasCheckConstraint(
                "ck_picking_policies_scope_client",
                "(policy_scope = 'FacilityDefault' AND client_id IS NULL) OR (policy_scope = 'ClientOverride' AND client_id IS NOT NULL)");
            t.HasCheckConstraint("ck_picking_policies_short_pick_nonneg", "short_pick_auto_lock_threshold >= 0");
            t.HasCheckConstraint(
                "ck_picking_policies_effective_dates",
                "effective_to_utc IS NULL OR effective_to_utc > effective_from_utc");
        });

        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).HasColumnName("policy_id").ValueGeneratedNever();

        builder.Property(p => p.FacilityId).HasColumnName("facility_id").IsRequired();
        builder.Property(p => p.ClientId).HasColumnName("client_id");
        builder.Property(p => p.PolicyScope).HasColumnName("policy_scope").HasConversion<string>().HasMaxLength(30).HasDefaultValue(PolicyScope.FacilityDefault).IsRequired();
        builder.Property(p => p.ItemCategoryId).HasColumnName("item_category_id");
        builder.Property(p => p.Priority).HasColumnName("priority").HasDefaultValue(100).IsRequired();
        builder.Property(p => p.Name).HasColumnName("name").HasMaxLength(150).IsRequired();

        builder.Property(p => p.RouteMode).HasColumnName("route_mode").HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(p => p.PickingMethod).HasColumnName("picking_method").HasConversion<string>().HasMaxLength(30).IsRequired();

        builder.Property(p => p.RequireItemScanVerification).HasColumnName("require_item_scan_verification").IsRequired();
        builder.Property(p => p.RequireLocationScanVerification).HasColumnName("require_location_scan_verification").IsRequired();
        builder.Property(p => p.RequireLotScanVerification).HasColumnName("require_lot_scan_verification").IsRequired();
        builder.Property(p => p.EnforceFefoForExpiringLots).HasColumnName("enforce_fefo_for_expiring_lots").IsRequired();
        builder.Property(p => p.AllowShortPick).HasColumnName("allow_short_pick").IsRequired();
        builder.Property(p => p.ShortPickAutoLockThreshold).HasColumnName("short_pick_auto_lock_threshold").HasPrecision(14, 4).HasDefaultValue(10m).IsRequired();
        builder.Property(p => p.AllowSupervisorOverride).HasColumnName("allow_supervisor_override").IsRequired();
        builder.Property(p => p.RequireSupervisorOverrideReason).HasColumnName("require_supervisor_override_reason").IsRequired();

        builder.Property(p => p.EffectiveFromUtc).HasColumnName("effective_from_utc").IsRequired();
        builder.Property(p => p.EffectiveToUtc).HasColumnName("effective_to_utc");
        builder.Property(p => p.IsActive).HasColumnName("is_active").IsRequired();
        builder.Property(p => p.ConfigRevision).HasColumnName("config_revision").HasDefaultValue(1).IsRequired();
        builder.Property(p => p.Version).HasColumnName("version").IsConcurrencyToken().HasDefaultValue(1u);

        builder.Property(p => p.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(p => p.CreatedBy).HasColumnName("created_by");
        builder.Property(p => p.UpdatedAt).HasColumnName("updated_at");
        builder.Property(p => p.UpdatedBy).HasColumnName("updated_by");

        builder.Property(p => p.IsDeleted).HasColumnName("is_deleted").IsRequired();
        builder.Property(p => p.DeletedAt).HasColumnName("deleted_at");
        builder.Property(p => p.DeletedBy).HasColumnName("deleted_by");

        builder.HasIndex(p => new { p.FacilityId, p.ClientId, p.ItemCategoryId })
            .HasDatabaseName("ux_picking_policies_scope_active")
            .IsUnique()
            .HasFilter("is_deleted = FALSE AND is_active = TRUE");

        builder.HasOne(p => p.Facility).WithMany().HasForeignKey(p => p.FacilityId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(p => p.Client).WithMany().HasForeignKey(p => p.ClientId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(p => p.ItemCategory).WithMany().HasForeignKey(p => p.ItemCategoryId).OnDelete(DeleteBehavior.SetNull);
    }
}
