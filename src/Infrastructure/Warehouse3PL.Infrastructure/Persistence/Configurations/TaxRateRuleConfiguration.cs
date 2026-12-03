using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Warehouse3PL.Domain.Entities.Billing;

namespace Warehouse3PL.Infrastructure.Persistence.Configurations;

public class TaxRateRuleConfiguration : IEntityTypeConfiguration<TaxRateRule>
{
    public void Configure(EntityTypeBuilder<TaxRateRule> builder)
    {
        builder.ToTable("tax_rate_rules", t =>
        {
            t.HasCheckConstraint(
                "ck_tax_rate_rules_effective_window",
                "effective_to_utc IS NULL OR effective_to_utc > effective_from_utc");
            t.HasCheckConstraint(
                "ck_tax_rate_rules_rate_bounds",
                "rate_percentage >= 0 AND rate_percentage <= 100");
            t.HasCheckConstraint(
                "ck_tax_rate_rules_exempt_zero_rate",
                "exemption_treatment NOT IN ('ZeroRated', 'Exempt') OR rate_percentage = 0");
        });

        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).HasColumnName("tax_rate_rule_id");

        builder.Property(r => r.TaxJurisdictionId)
            .HasColumnName("tax_jurisdiction_id")
            .IsRequired();

        builder.Property(r => r.LegalEntityId)
            .HasColumnName("legal_entity_id");

        builder.Property(r => r.RuleCode)
            .HasColumnName("rule_code")
            .HasMaxLength(50)
            .IsRequired();

        builder.Property(r => r.RuleName)
            .HasColumnName("rule_name")
            .HasMaxLength(150)
            .IsRequired();

        // String-converted to match PostgreSQL EXCLUDE USING gist predicate directly.
        builder.Property(r => r.TaxType)
            .HasColumnName("tax_type")
            .HasConversion<string>()
            .HasMaxLength(40)
            .IsRequired();

        builder.Property(r => r.ExemptionTreatment)
            .HasColumnName("exemption_treatment")
            .HasConversion<string>()
            .HasMaxLength(30)
            .IsRequired();

        builder.Property(r => r.CalculationBasis)
            .HasColumnName("calculation_basis")
            .HasConversion<string>()
            .HasMaxLength(30)
            .IsRequired();

        builder.Property(r => r.RatePercentage)
            .HasColumnName("rate_percentage")
            .HasPrecision(9, 4)
            .IsRequired();

        builder.Property(r => r.ApplicableActivityCategory)
            .HasColumnName("applicable_activity_category")
            .HasMaxLength(60);

        builder.Property(r => r.EffectiveFromUtc)
            .HasColumnName("effective_from_utc")
            .IsRequired();

        builder.Property(r => r.EffectiveToUtc)
            .HasColumnName("effective_to_utc");

        builder.Property(r => r.StatutoryReference)
            .HasColumnName("statutory_reference")
            .HasMaxLength(200);

        builder.Property(r => r.ConfigRevision)
            .HasColumnName("config_revision")
            .HasDefaultValue(1L)
            .IsConcurrencyToken()
            .IsRequired();

        builder.Property(r => r.IsActive)
            .HasColumnName("is_active")
            .HasDefaultValue(true)
            .IsRequired();

        builder.Property(r => r.IsDeleted)
            .HasColumnName("is_deleted")
            .HasDefaultValue(false)
            .IsRequired();

        builder.Property(r => r.DeletedAt).HasColumnName("deleted_at");
        builder.Property(r => r.DeletedBy).HasColumnName("deleted_by");

        builder.HasIndex(r => new { r.TaxJurisdictionId, r.RuleCode })
            .IsUnique()
            .HasFilter("is_deleted = false");

        builder.HasIndex(r => new { r.TaxJurisdictionId, r.LegalEntityId, r.TaxType, r.IsActive, r.EffectiveFromUtc })
            .HasFilter("is_deleted = false");

        builder.HasOne(r => r.TaxJurisdiction)
            .WithMany(j => j.RateRules)
            .HasForeignKey(r => r.TaxJurisdictionId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(r => r.LegalEntity)
            .WithMany()
            .HasForeignKey(r => r.LegalEntityId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
