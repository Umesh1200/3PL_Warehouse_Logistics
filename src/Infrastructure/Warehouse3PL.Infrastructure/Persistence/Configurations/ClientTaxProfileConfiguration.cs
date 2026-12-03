using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Warehouse3PL.Domain.Entities.Billing;

namespace Warehouse3PL.Infrastructure.Persistence.Configurations;

public class ClientTaxProfileConfiguration : IEntityTypeConfiguration<ClientTaxProfile>
{
    public void Configure(EntityTypeBuilder<ClientTaxProfile> builder)
    {
        builder.ToTable("client_tax_profiles", t =>
        {
            t.HasCheckConstraint(
                "ck_client_tax_profiles_effective_window",
                "effective_to_utc IS NULL OR effective_to_utc > effective_from_utc");
        });

        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).HasColumnName("client_tax_profile_id");

        builder.Property(p => p.ClientId)
            .HasColumnName("client_id")
            .IsRequired();

        builder.Property(p => p.TaxJurisdictionId)
            .HasColumnName("tax_jurisdiction_id")
            .IsRequired();

        builder.Property(p => p.CountryCode)
            .HasColumnName("country_code")
            .HasMaxLength(2)
            .IsRequired();

        builder.Property(p => p.TaxIdentifierType)
            .HasColumnName("tax_identifier_type")
            .HasConversion<string>()
            .HasMaxLength(30)
            .IsRequired();

        builder.Property(p => p.TaxRegistrationNumber)
            .HasColumnName("tax_registration_number")
            .HasMaxLength(50);

        builder.Property(p => p.ExemptionStatus)
            .HasColumnName("exemption_status")
            .HasConversion<string>()
            .HasMaxLength(30)
            .IsRequired();

        builder.Property(p => p.ExemptionCertificateNumber)
            .HasColumnName("exemption_certificate_number")
            .HasMaxLength(80);

        builder.Property(p => p.ExemptionCertificateExpiresAtUtc)
            .HasColumnName("exemption_certificate_expires_at_utc");

        builder.Property(p => p.EffectiveFromUtc)
            .HasColumnName("effective_from_utc")
            .IsRequired();

        builder.Property(p => p.EffectiveToUtc)
            .HasColumnName("effective_to_utc");

        builder.Property(p => p.IsDefaultForJurisdiction)
            .HasColumnName("is_default_for_jurisdiction")
            .HasDefaultValue(true)
            .IsRequired();

        builder.Property(p => p.ConfigRevision)
            .HasColumnName("config_revision")
            .HasDefaultValue(1L)
            .IsConcurrencyToken()
            .IsRequired();

        builder.Property(p => p.IsActive)
            .HasColumnName("is_active")
            .HasDefaultValue(true)
            .IsRequired();

        builder.Property(p => p.IsDeleted)
            .HasColumnName("is_deleted")
            .HasDefaultValue(false)
            .IsRequired();

        builder.Property(p => p.DeletedAt).HasColumnName("deleted_at");
        builder.Property(p => p.DeletedBy).HasColumnName("deleted_by");

        builder.HasIndex(p => new { p.ClientId, p.TaxJurisdictionId, p.IsActive, p.EffectiveFromUtc })
            .HasFilter("is_deleted = false");

        builder.HasOne(p => p.Client)
            .WithMany()
            .HasForeignKey(p => p.ClientId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(p => p.TaxJurisdiction)
            .WithMany(j => j.ClientTaxProfiles)
            .HasForeignKey(p => p.TaxJurisdictionId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(p => p.CountryProfile)
            .WithMany()
            .HasForeignKey(p => p.CountryCode)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
