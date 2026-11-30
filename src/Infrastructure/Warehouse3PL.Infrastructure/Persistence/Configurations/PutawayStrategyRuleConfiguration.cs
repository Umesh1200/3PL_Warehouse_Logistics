using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Warehouse3PL.Domain.Entities.Inventory;

namespace Warehouse3PL.Infrastructure.Persistence.Configurations;

public class PutawayStrategyRuleConfiguration : IEntityTypeConfiguration<PutawayStrategyRule>
{
    public void Configure(EntityTypeBuilder<PutawayStrategyRule> builder)
    {
        builder.ToTable("putaway_strategy_rules", t =>
        {
            t.HasCheckConstraint(
                "ck_putaway_strategy_rules_scope_client",
                "(policy_scope = 'FacilityDefault' AND client_id IS NULL) OR (policy_scope = 'ClientOverride' AND client_id IS NOT NULL)");
            t.HasCheckConstraint("ck_putaway_strategy_rules_sequence_pos", "sequence >= 1");
            t.HasCheckConstraint(
                "ck_putaway_strategy_rules_effective_dates",
                "effective_to_utc IS NULL OR effective_to_utc > effective_from_utc");
        });

        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id)
            .HasColumnName("rule_id")
            .ValueGeneratedNever();

        builder.Property(r => r.ClientId)
            .HasColumnName("client_id");

        builder.Property(r => r.FacilityId)
            .HasColumnName("facility_id")
            .IsRequired();

        builder.Property(r => r.PolicyScope)
            .HasColumnName("policy_scope")
            .HasConversion<string>()
            .HasMaxLength(30)
            .HasDefaultValue(Domain.Enums.PolicyScope.ClientOverride)
            .IsRequired();

        builder.Property(r => r.ItemCategoryId)
            .HasColumnName("item_category_id");

        builder.Property(r => r.PreferredZoneId)
            .HasColumnName("preferred_zone_id");

        builder.Property(r => r.PreferredLocationType)
            .HasColumnName("preferred_location_type")
            .HasConversion<string>()
            .HasMaxLength(30);

        builder.Property(r => r.Sequence)
            .HasColumnName("sequence")
            .IsRequired();

        builder.Property(r => r.RuleName)
            .HasColumnName("rule_name")
            .HasMaxLength(150)
            .IsRequired();

        builder.Property(r => r.TempClassRequirement)
            .HasColumnName("temp_class_requirement")
            .HasConversion<string>()
            .HasMaxLength(30)
            .IsRequired();

        builder.Property(r => r.TargetVelocity)
            .HasColumnName("target_velocity")
            .HasConversion<string>()
            .HasMaxLength(10);

        builder.Property(r => r.PreferConsolidation)
            .HasColumnName("prefer_consolidation")
            .IsRequired();

        builder.Property(r => r.AllowDynamicOverflow)
            .HasColumnName("allow_dynamic_overflow")
            .IsRequired();

        builder.Property(r => r.EffectiveFromUtc)
            .HasColumnName("effective_from_utc")
            .IsRequired();

        builder.Property(r => r.EffectiveToUtc)
            .HasColumnName("effective_to_utc");

        builder.Property(r => r.IsActive)
            .HasColumnName("is_active")
            .IsRequired();

        builder.Property(r => r.ConfigRevision)
            .HasColumnName("config_revision")
            .HasDefaultValue(1)
            .IsRequired();

        builder.Property(r => r.Version)
            .HasColumnName("version")
            .IsConcurrencyToken();

        // Auditing
        builder.Property(r => r.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(r => r.CreatedBy).HasColumnName("created_by");
        builder.Property(r => r.UpdatedAt).HasColumnName("updated_at");
        builder.Property(r => r.UpdatedBy).HasColumnName("updated_by");

        // Soft delete
        builder.Property(r => r.IsDeleted).HasColumnName("is_deleted").IsRequired();
        builder.Property(r => r.DeletedAt).HasColumnName("deleted_at");
        builder.Property(r => r.DeletedBy).HasColumnName("deleted_by");
        builder.HasQueryFilter(r => !r.IsDeleted);

        // Indexes
        builder.HasIndex(r => new { r.FacilityId, r.Sequence })
            .HasDatabaseName("ux_putaway_rules_facility_default_seq")
            .IsUnique()
            .HasFilter("client_id IS NULL AND is_deleted = FALSE AND is_active = TRUE");
        builder.HasIndex(r => new { r.FacilityId, r.ClientId, r.Sequence })
            .HasDatabaseName("ux_putaway_rules_client_override_seq")
            .IsUnique()
            .HasFilter("client_id IS NOT NULL AND is_deleted = FALSE AND is_active = TRUE");
        builder.HasIndex(r => new { r.ClientId, r.FacilityId });

        // Relationships
        builder.HasOne(r => r.Client)
            .WithMany()
            .HasForeignKey(r => r.ClientId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(r => r.Facility)
            .WithMany()
            .HasForeignKey(r => r.FacilityId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(r => r.ItemCategory)
            .WithMany()
            .HasForeignKey(r => r.ItemCategoryId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasOne(r => r.PreferredZone)
            .WithMany()
            .HasForeignKey(r => r.PreferredZoneId)
            .OnDelete(DeleteBehavior.SetNull);
    }
}

