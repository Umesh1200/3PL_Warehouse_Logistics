using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Warehouse3PL.Domain.Entities.Catalog;

namespace Warehouse3PL.Infrastructure.Persistence.Configurations;

public class ItemBarcodeConfiguration : IEntityTypeConfiguration<ItemBarcode>
{
    public void Configure(EntityTypeBuilder<ItemBarcode> builder)
    {
        builder.ToTable("item_barcodes");

        builder.HasKey(ib => ib.Id);
        builder.Property(ib => ib.Id)
            .HasColumnName("barcode_id")
            .ValueGeneratedNever();

        builder.Property(ib => ib.ClientId)
            .HasColumnName("client_id")
            .IsRequired();

        builder.Property(ib => ib.ItemId)
            .HasColumnName("item_id")
            .IsRequired();

        builder.Property(ib => ib.BarcodeValue)
            .HasColumnName("barcode_value")
            .HasMaxLength(100)
            .IsRequired();

        builder.Property(ib => ib.NormalizedBarcodeValue)
            .HasColumnName("normalized_barcode_value")
            .HasMaxLength(100)
            .IsRequired();

        builder.Property(ib => ib.Symbology)
            .HasColumnName("barcode_symbology")
            .HasConversion<string>()
            .HasMaxLength(30)
            .IsRequired();

        builder.Property(ib => ib.PackagingUnitId)
            .HasColumnName("packaging_unit_id");

        builder.Property(ib => ib.IsPrimary)
            .HasColumnName("is_primary")
            .HasDefaultValue(false);

        builder.Property(ib => ib.IsActive)
            .HasColumnName("is_active")
            .HasDefaultValue(true);

        builder.Property(ib => ib.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(ib => ib.CreatedBy).HasColumnName("created_by");
        builder.Property(ib => ib.UpdatedAt).HasColumnName("updated_at");
        builder.Property(ib => ib.UpdatedBy).HasColumnName("updated_by");

        // Indexes
        builder.HasIndex(ib => ib.ItemId);
        builder.HasIndex(ib => ib.BarcodeValue);
        builder.HasIndex(ib => new { ib.ClientId, ib.NormalizedBarcodeValue })
            .IsUnique()
            .HasFilter("is_active = TRUE");
        builder.HasIndex(ib => ib.ItemId)
            .HasDatabaseName("ix_item_barcodes_item_id_primary")
            .IsUnique()
            .HasFilter("is_primary = TRUE AND is_active = TRUE");

        // Composite tenant-safe FK to items(client_id, item_id)
        builder.HasOne(ib => ib.Item)
            .WithMany(i => i.Barcodes)
            .HasForeignKey(ib => new { ib.ClientId, ib.ItemId })
            .HasPrincipalKey(i => new { i.ClientId, i.Id })
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(ib => ib.PackagingUnit)
            .WithMany()
            .HasForeignKey(ib => ib.PackagingUnitId)
            .OnDelete(DeleteBehavior.SetNull);
    }
}

