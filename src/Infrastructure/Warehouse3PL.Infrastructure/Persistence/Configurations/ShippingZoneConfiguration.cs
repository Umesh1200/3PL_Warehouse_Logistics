using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Warehouse3PL.Domain.Entities.Transportation;

namespace Warehouse3PL.Infrastructure.Persistence.Configurations;

public class ShippingZoneConfiguration : IEntityTypeConfiguration<ShippingZone>
{
    public void Configure(EntityTypeBuilder<ShippingZone> builder)
    {
        builder.ToTable("shipping_zones");
        builder.HasKey(z => z.Id);

        builder.Property(z => z.Id).HasColumnName("id");
        builder.Property(z => z.ZoneCode).HasColumnName("zone_code").HasMaxLength(50).IsRequired();
        builder.Property(z => z.Name).HasColumnName("name").HasMaxLength(150).IsRequired();
        builder.Property(z => z.CarrierMasterId).HasColumnName("carrier_master_id");
        builder.Property(z => z.CountryCode).HasColumnName("country_code").HasMaxLength(2).IsRequired();
        builder.Property(z => z.OriginFacilityId).HasColumnName("origin_facility_id");
        builder.Property(z => z.ZoneType).HasColumnName("zone_type").HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(z => z.DefaultTransitDays).HasColumnName("default_transit_days");
        builder.Property(z => z.IsActive).HasColumnName("is_active").IsRequired();

        builder.Property(z => z.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(z => z.CreatedBy).HasColumnName("created_by");
        builder.Property(z => z.UpdatedAt).HasColumnName("updated_at");
        builder.Property(z => z.UpdatedBy).HasColumnName("updated_by");
        builder.Property(z => z.IsDeleted).HasColumnName("is_deleted").IsRequired();
        builder.Property(z => z.DeletedAt).HasColumnName("deleted_at");
        builder.Property(z => z.DeletedBy).HasColumnName("deleted_by");

        builder.HasOne(z => z.OriginFacility).WithMany().HasForeignKey(z => z.OriginFacilityId).OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(z => z.Rules)
            .WithOne(r => r.ShippingZone)
            .HasForeignKey(r => r.ShippingZoneId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(z => new { z.ZoneCode, z.CountryCode, z.CarrierMasterId, z.OriginFacilityId })
            .HasDatabaseName("ix_shipping_zones_scope_unique")
            .IsUnique()
            .HasFilter("is_deleted = false");
    }
}
