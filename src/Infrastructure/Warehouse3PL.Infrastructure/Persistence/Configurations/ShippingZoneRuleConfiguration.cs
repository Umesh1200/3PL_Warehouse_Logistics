using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Warehouse3PL.Domain.Entities.Transportation;

namespace Warehouse3PL.Infrastructure.Persistence.Configurations;

public class ShippingZoneRuleConfiguration : IEntityTypeConfiguration<ShippingZoneRule>
{
    public void Configure(EntityTypeBuilder<ShippingZoneRule> builder)
    {
        builder.ToTable("shipping_zone_rules");
        builder.HasKey(r => r.Id);

        builder.Property(r => r.Id).HasColumnName("id");
        builder.Property(r => r.ShippingZoneId).HasColumnName("shipping_zone_id").IsRequired();
        builder.Property(r => r.DestinationCountryCode).HasColumnName("destination_country_code").HasMaxLength(2).IsRequired();
        builder.Property(r => r.DestinationStateOrProvince).HasColumnName("destination_state_or_province").HasMaxLength(100);
        builder.Property(r => r.PostalCodePrefix).HasColumnName("postal_code_prefix").HasMaxLength(20);
        builder.Property(r => r.PostalCodeRangeStart).HasColumnName("postal_code_range_start").HasMaxLength(20);
        builder.Property(r => r.PostalCodeRangeEnd).HasColumnName("postal_code_range_end").HasMaxLength(20);
        builder.Property(r => r.DestinationCity).HasColumnName("destination_city").HasMaxLength(100);
        builder.Property(r => r.Priority).HasColumnName("priority").IsRequired();
        builder.Property(r => r.IsActive).HasColumnName("is_active").IsRequired();

        builder.Property(r => r.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(r => r.CreatedBy).HasColumnName("created_by");
        builder.Property(r => r.UpdatedAt).HasColumnName("updated_at");
        builder.Property(r => r.UpdatedBy).HasColumnName("updated_by");
        builder.Property(r => r.IsDeleted).HasColumnName("is_deleted").IsRequired();
        builder.Property(r => r.DeletedAt).HasColumnName("deleted_at");
        builder.Property(r => r.DeletedBy).HasColumnName("deleted_by");

        builder.HasIndex(r => new { r.ShippingZoneId, r.DestinationCountryCode, r.IsActive })
            .HasDatabaseName("ix_shipping_zone_rules_lookup");
    }
}
