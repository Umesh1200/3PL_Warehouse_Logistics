using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Warehouse3PL.Domain.Entities.Inventory;

namespace Warehouse3PL.Infrastructure.Persistence.Configurations;

public class CycleCountPolicyConfiguration : IEntityTypeConfiguration<CycleCountPolicy>
{
    public void Configure(EntityTypeBuilder<CycleCountPolicy> builder)
    {
        builder.ToTable("cycle_count_policies", t =>
        {
            t.HasCheckConstraint(
                "ck_cycle_count_policies_scope_client",
                "(policy_scope = 'FacilityDefault' AND client_id IS NULL) OR (policy_scope = 'ClientOverride' AND client_id IS NOT NULL)");
            t.HasCheckConstraint(
                "ck_cycle_count_policies_effective_dates",
                "effective_to_utc IS NULL OR effective_to_utc >= effective_from_utc");
            t.HasCheckConstraint(
                "ck_cycle_count_policies_tolerances",
                "abc_class_a_count_interval_days > 0 AND abc_class_b_count_interval_days > 0 AND abc_class_c_count_interval_days > 0 AND absolute_qty_tolerance >= 0 AND percentage_tolerance >= 0 AND percentage_tolerance <= 100 AND (recount_threshold_qty IS NULL OR recount_threshold_qty >= 0) AND max_recount_attempts >= 0");
        });

        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).HasColumnName("policy_id").ValueGeneratedNever();
        builder.Property(p => p.ClientId).HasColumnName("client_id");
        builder.Property(p => p.FacilityId).HasColumnName("facility_id").IsRequired();
        builder.Property(p => p.PolicyScope).HasColumnName("policy_scope").HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(p => p.ZoneId).HasColumnName("zone_id");
        builder.Property(p => p.ItemCategoryId).HasColumnName("item_category_id");
        builder.Property(p => p.ItemId).HasColumnName("item_id");
        builder.Property(p => p.Name).HasColumnName("name").HasMaxLength(150).IsRequired();
        builder.Property(p => p.CountType).HasColumnName("count_type").HasConversion<string>().HasMaxLength(30);
        builder.Property(p => p.AbcClassACountIntervalDays).HasColumnName("abc_class_a_count_interval_days").HasDefaultValue(30).IsRequired();
        builder.Property(p => p.AbcClassBCountIntervalDays).HasColumnName("abc_class_b_count_interval_days").HasDefaultValue(90).IsRequired();
        builder.Property(p => p.AbcClassCCountIntervalDays).HasColumnName("abc_class_c_count_interval_days").HasDefaultValue(180).IsRequired();
        builder.Property(p => p.RequireBlindCount).HasColumnName("require_blind_count").IsRequired();
        builder.Property(p => p.AbsoluteQtyTolerance).HasColumnName("absolute_qty_tolerance").HasPrecision(18, 4).IsRequired();
        builder.Property(p => p.PercentageTolerance).HasColumnName("percentage_tolerance").HasPrecision(9, 4).IsRequired();
        builder.Property(p => p.ToleranceCombinationMode).HasColumnName("tolerance_combination_mode").HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(p => p.RecountThresholdQty).HasColumnName("recount_threshold_qty").HasPrecision(18, 4);
        builder.Property(p => p.MaxRecountAttempts).HasColumnName("max_recount_attempts").HasDefaultValue(2).IsRequired();
        builder.Property(p => p.RequireSupervisorApproval).HasColumnName("require_supervisor_approval").IsRequired();
        builder.Property(p => p.AllowAutoReconcileWithinTolerance).HasColumnName("allow_auto_reconcile_within_tolerance").IsRequired();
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

        builder.HasIndex(p => new { p.FacilityId, p.ClientId, p.ZoneId, p.ItemCategoryId, p.ItemId })
            .HasDatabaseName("ux_cycle_count_policies_scope_active")
            .IsUnique()
            .HasFilter("is_active = TRUE AND is_deleted = FALSE");

        builder.HasOne(p => p.Client).WithMany().HasForeignKey(p => p.ClientId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(p => p.Facility).WithMany().HasForeignKey(p => p.FacilityId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(p => p.Zone).WithMany().HasForeignKey(p => p.ZoneId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(p => p.ItemCategory).WithMany().HasForeignKey(p => p.ItemCategoryId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne(p => p.Item).WithMany().HasForeignKey(p => p.ItemId).OnDelete(DeleteBehavior.Restrict);
    }
}
