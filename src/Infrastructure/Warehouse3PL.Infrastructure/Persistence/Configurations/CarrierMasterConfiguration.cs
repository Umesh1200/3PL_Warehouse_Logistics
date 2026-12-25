using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Warehouse3PL.Domain.Entities.Transportation;

namespace Warehouse3PL.Infrastructure.Persistence.Configurations;

public class CarrierMasterConfiguration : IEntityTypeConfiguration<CarrierMaster>
{
    public void Configure(EntityTypeBuilder<CarrierMaster> builder)
    {
        builder.ToTable("carrier_masters");
        builder.HasKey(c => c.Id);

        builder.Property(c => c.Id).HasColumnName("id");
        builder.Property(c => c.CarrierCode).HasColumnName("carrier_code").HasMaxLength(50).IsRequired();
        builder.Property(c => c.Name).HasColumnName("name").HasMaxLength(150).IsRequired();
        builder.Property(c => c.CountryCode).HasColumnName("country_code").HasMaxLength(2);
        builder.Property(c => c.FacilityId).HasColumnName("facility_id");
        builder.Property(c => c.ClientId).HasColumnName("client_id");
        builder.Property(c => c.Mode).HasColumnName("mode").HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(c => c.IntegrationMode).HasColumnName("integration_mode").HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(c => c.DefaultCurrencyCode).HasColumnName("default_currency_code").HasMaxLength(3).IsRequired();
        builder.Property(c => c.ScacCode).HasColumnName("scac_code").HasMaxLength(20);
        builder.Property(c => c.AccountNumber).HasColumnName("account_number").HasMaxLength(60);
        builder.Property(c => c.TrackingUrlTemplate).HasColumnName("tracking_url_template").HasMaxLength(300);
        builder.Property(c => c.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(c => c.IsActive).HasColumnName("is_active").IsRequired();
        builder.Property(c => c.SupportsLabelGeneration).HasColumnName("supports_label_generation").IsRequired();
        builder.Property(c => c.SupportsRateShopping).HasColumnName("supports_rate_shopping").IsRequired();
        builder.Property(c => c.SupportsTrackingWebhooks).HasColumnName("supports_tracking_webhooks").IsRequired();
        builder.Property(c => c.ConfigRevision).HasColumnName("config_revision").IsRequired();
        builder.Property(c => c.Notes).HasColumnName("notes").HasMaxLength(500);

        builder.Property(c => c.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(c => c.CreatedBy).HasColumnName("created_by");
        builder.Property(c => c.UpdatedAt).HasColumnName("updated_at");
        builder.Property(c => c.UpdatedBy).HasColumnName("updated_by");
        builder.Property(c => c.IsDeleted).HasColumnName("is_deleted").IsRequired();
        builder.Property(c => c.DeletedAt).HasColumnName("deleted_at");
        builder.Property(c => c.DeletedBy).HasColumnName("deleted_by");

        builder.HasOne(c => c.Facility).WithMany().HasForeignKey(c => c.FacilityId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(c => c.Client).WithMany().HasForeignKey(c => c.ClientId).OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(c => c.Services)
            .WithOne(s => s.CarrierMaster)
            .HasForeignKey(s => s.CarrierMasterId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(c => c.Zones)
            .WithOne(z => z.CarrierMaster)
            .HasForeignKey(z => z.CarrierMasterId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(c => new { c.CarrierCode, c.CountryCode, c.FacilityId, c.ClientId })
            .HasDatabaseName("ix_carrier_masters_scope_unique")
            .IsUnique()
            .HasFilter("is_deleted = false");

        builder.HasIndex(c => new { c.IsActive, c.Status, c.CountryCode })
            .HasDatabaseName("ix_carrier_masters_active_country");
    }
}
