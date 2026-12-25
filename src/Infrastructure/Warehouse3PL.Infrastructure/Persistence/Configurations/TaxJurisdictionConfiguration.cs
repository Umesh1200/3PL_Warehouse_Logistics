using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Warehouse3PL.Domain.Entities.Billing;

namespace Warehouse3PL.Infrastructure.Persistence.Configurations;

public class TaxJurisdictionConfiguration : IEntityTypeConfiguration<TaxJurisdiction>
{
    public void Configure(EntityTypeBuilder<TaxJurisdiction> builder)
    {
        builder.ToTable("tax_jurisdictions");

        builder.HasKey(j => j.Id);
        builder.Property(j => j.Id).HasColumnName("tax_jurisdiction_id");

        builder.Property(j => j.JurisdictionCode)
            .HasColumnName("jurisdiction_code")
            .HasMaxLength(40)
            .IsRequired();

        builder.HasIndex(j => j.JurisdictionCode)
            .IsUnique()
            .HasFilter("is_deleted = false");

        builder.Property(j => j.Name)
            .HasColumnName("name")
            .HasMaxLength(150)
            .IsRequired();

        builder.Property(j => j.CountryCode)
            .HasColumnName("country_code")
            .HasMaxLength(2)
            .IsRequired();

        builder.Property(j => j.AdministrativeDivisionId)
            .HasColumnName("administrative_division_id");

        builder.Property(j => j.JurisdictionLevel)
            .HasColumnName("jurisdiction_level")
            .HasConversion<string>()
            .HasMaxLength(40)
            .IsRequired();

        builder.Property(j => j.TaxAuthorityName)
            .HasColumnName("tax_authority_name")
            .HasMaxLength(150);

        builder.Property(j => j.DefaultCurrencyCode)
            .HasColumnName("default_currency_code")
            .HasMaxLength(3)
            .IsRequired();

        builder.Property(j => j.ConfigRevision)
            .HasColumnName("config_revision")
            .HasDefaultValue(1L)
            .IsConcurrencyToken()
            .IsRequired();

        builder.Property(j => j.IsActive)
            .HasColumnName("is_active")
            .HasDefaultValue(true)
            .IsRequired();

        builder.Property(j => j.IsDeleted)
            .HasColumnName("is_deleted")
            .HasDefaultValue(false)
            .IsRequired();

        builder.Property(j => j.DeletedAt).HasColumnName("deleted_at");
        builder.Property(j => j.DeletedBy).HasColumnName("deleted_by");

        builder.HasIndex(j => new { j.CountryCode, j.AdministrativeDivisionId, j.IsActive })
            .HasFilter("is_deleted = false");

        builder.HasOne(j => j.CountryProfile)
            .WithMany()
            .HasForeignKey(j => j.CountryCode)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(j => j.AdministrativeDivision)
            .WithMany()
            .HasForeignKey(j => j.AdministrativeDivisionId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
