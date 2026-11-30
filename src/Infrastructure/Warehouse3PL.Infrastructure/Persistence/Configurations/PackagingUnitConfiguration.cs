using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Warehouse3PL.Domain.Entities.Catalog;

namespace Warehouse3PL.Infrastructure.Persistence.Configurations;

public class PackagingUnitConfiguration : IEntityTypeConfiguration<PackagingUnit>
{
    public void Configure(EntityTypeBuilder<PackagingUnit> builder)
    {
        builder.ToTable("packaging_units", t =>
        {
            t.HasCheckConstraint("ck_packaging_units_conversion_qty", "conversion_qty > 0");
            t.HasCheckConstraint("ck_packaging_units_nonneg_dims",
                "weight_kg >= 0 AND length_cm >= 0 AND width_cm >= 0 AND height_cm >= 0 AND volume_cm3 >= 0");
        });

        builder.HasKey(pu => pu.Id);
        builder.Property(pu => pu.Id)
            .HasColumnName("unit_id")
            .ValueGeneratedNever();

        builder.Property(pu => pu.ItemId)
            .HasColumnName("item_id")
            .IsRequired();

        builder.Property(pu => pu.UnitLevel)
            .HasColumnName("unit_level")
            .HasConversion<string>()
            .HasMaxLength(30)
            .IsRequired();

        builder.Property(pu => pu.UnitName)
            .HasColumnName("unit_name")
            .HasMaxLength(50)
            .IsRequired();

        builder.Property(pu => pu.UomCode)
            .HasColumnName("uom_code")
            .HasMaxLength(16)
            .HasDefaultValue("EA")
            .IsRequired();

        builder.Property(pu => pu.ConversionQty)
            .HasColumnName("conversion_qty")
            .HasPrecision(12, 4)
            .IsRequired();

        builder.Property(pu => pu.WeightKg)
            .HasColumnName("weight_kg")
            .HasPrecision(10, 3);

        builder.Property(pu => pu.LengthCm)
            .HasColumnName("length_cm")
            .HasPrecision(10, 2);

        builder.Property(pu => pu.WidthCm)
            .HasColumnName("width_cm")
            .HasPrecision(10, 2);

        builder.Property(pu => pu.HeightCm)
            .HasColumnName("height_cm")
            .HasPrecision(10, 2);

        builder.Property(pu => pu.VolumeCm3)
            .HasColumnName("volume_cm3")
            .HasPrecision(14, 2);

        builder.Property(pu => pu.Barcode)
            .HasColumnName("barcode")
            .HasMaxLength(100);

        builder.Property(pu => pu.NormalizedBarcode)
            .HasColumnName("normalized_barcode")
            .HasMaxLength(100);

        builder.Property(pu => pu.IsActive)
            .HasColumnName("is_active")
            .HasDefaultValue(true);

        builder.Property(pu => pu.ConfigRevision)
            .HasColumnName("config_revision")
            .HasDefaultValue(1);

        builder.Property(pu => pu.ClientId)
            .HasColumnName("client_id")
            .IsRequired();

        builder.Property(pu => pu.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(pu => pu.CreatedBy).HasColumnName("created_by");
        builder.Property(pu => pu.UpdatedAt).HasColumnName("updated_at");
        builder.Property(pu => pu.UpdatedBy).HasColumnName("updated_by");

        // Indexes
        builder.HasIndex(pu => pu.ItemId);
        builder.HasIndex(pu => pu.Barcode);
        builder.HasIndex(pu => new { pu.ItemId, pu.UnitLevel })
            .IsUnique()
            .HasFilter("is_active = TRUE");
        builder.HasIndex(pu => new { pu.ClientId, pu.NormalizedBarcode })
            .IsUnique()
            .HasFilter("normalized_barcode IS NOT NULL");

        // Composite tenant-safe FK to items(client_id, item_id)
        builder.HasOne(pu => pu.Item)
            .WithMany(i => i.PackagingUnits)
            .HasForeignKey(pu => new { pu.ClientId, pu.ItemId })
            .HasPrincipalKey(i => new { i.ClientId, i.Id })
            .OnDelete(DeleteBehavior.Cascade);

        builder.Ignore(pu => pu.UomDefinition);
    }
}

