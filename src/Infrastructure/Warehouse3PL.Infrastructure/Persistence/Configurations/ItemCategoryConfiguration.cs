using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Warehouse3PL.Domain.Entities.Catalog;

namespace Warehouse3PL.Infrastructure.Persistence.Configurations;

public class ItemCategoryConfiguration : IEntityTypeConfiguration<ItemCategory>
{
    public void Configure(EntityTypeBuilder<ItemCategory> builder)
    {
        builder.ToTable("item_categories");

        builder.HasKey(c => c.Id);
        builder.Property(c => c.Id)
            .HasColumnName("category_id")
            .ValueGeneratedOnAdd();

        builder.Property(c => c.ParentCategoryId)
            .HasColumnName("parent_category_id");

        builder.Property(c => c.CategoryCode)
            .HasColumnName("category_code")
            .HasMaxLength(50)
            .IsRequired();

        builder.Property(c => c.NormalizedCategoryCode)
            .HasColumnName("normalized_category_code")
            .HasMaxLength(50)
            .IsRequired();

        builder.Property(c => c.CategoryName)
            .HasColumnName("category_name")
            .HasMaxLength(150)
            .IsRequired();

        builder.Property(c => c.NormalizedCategoryName)
            .HasColumnName("normalized_category_name")
            .HasMaxLength(150)
            .IsRequired();

        builder.Property(c => c.Description)
            .HasColumnName("description")
            .HasMaxLength(500);

        builder.Property(c => c.TaxCode)
            .HasColumnName("tax_code")
            .HasMaxLength(50);

        builder.Property(c => c.StorageAttributeFlag)
            .HasColumnName("storage_attribute_flag")
            .HasDefaultValue(false);

        builder.Property(c => c.IsActive)
            .HasColumnName("is_active")
            .HasDefaultValue(true);

        builder.Property(c => c.ConfigRevision)
            .HasColumnName("config_revision")
            .HasDefaultValue(1);

        builder.Property(c => c.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(c => c.CreatedBy).HasColumnName("created_by");
        builder.Property(c => c.UpdatedAt).HasColumnName("updated_at");
        builder.Property(c => c.UpdatedBy).HasColumnName("updated_by");

        builder.HasIndex(c => c.NormalizedCategoryCode).IsUnique();
        builder.HasIndex(c => new { c.ParentCategoryId, c.NormalizedCategoryName })
            .IsUnique()
            .AreNullsDistinct(false);

        // Self-referencing relationship
        builder.HasOne(c => c.ParentCategory)
            .WithMany(p => p.ChildCategories)
            .HasForeignKey(c => c.ParentCategoryId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

