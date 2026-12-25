using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Warehouse3PL.Domain.Entities.Transportation;

namespace Warehouse3PL.Infrastructure.Persistence.Configurations;

public class CarrierServiceConfiguration : IEntityTypeConfiguration<CarrierService>
{
    public void Configure(EntityTypeBuilder<CarrierService> builder)
    {
        builder.ToTable("carrier_services");
        builder.HasKey(s => s.Id);

        builder.Property(s => s.Id).HasColumnName("id");
        builder.Property(s => s.CarrierMasterId).HasColumnName("carrier_master_id").IsRequired();
        builder.Property(s => s.ServiceCode).HasColumnName("service_code").HasMaxLength(50).IsRequired();
        builder.Property(s => s.ServiceName).HasColumnName("service_name").HasMaxLength(150).IsRequired();
        builder.Property(s => s.ServiceLevel).HasColumnName("service_level").HasConversion<string>().HasMaxLength(40).IsRequired();
        builder.Property(s => s.TransitDaysMin).HasColumnName("transit_days_min").IsRequired();
        builder.Property(s => s.TransitDaysMax).HasColumnName("transit_days_max").IsRequired();
        builder.Property(s => s.IsGuaranteed).HasColumnName("is_guaranteed").IsRequired();
        builder.Property(s => s.MaxPackageWeightKg).HasColumnName("max_package_weight_kg").HasPrecision(18, 4);
        builder.Property(s => s.MaxPackageLengthCm).HasColumnName("max_package_length_cm").HasPrecision(18, 4);
        builder.Property(s => s.CutoffTimeLocal).HasColumnName("cutoff_time_local").HasMaxLength(16);
        builder.Property(s => s.IsActive).HasColumnName("is_active").IsRequired();

        builder.Property(s => s.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(s => s.CreatedBy).HasColumnName("created_by");
        builder.Property(s => s.UpdatedAt).HasColumnName("updated_at");
        builder.Property(s => s.UpdatedBy).HasColumnName("updated_by");
        builder.Property(s => s.IsDeleted).HasColumnName("is_deleted").IsRequired();
        builder.Property(s => s.DeletedAt).HasColumnName("deleted_at");
        builder.Property(s => s.DeletedBy).HasColumnName("deleted_by");

        builder.HasIndex(s => new { s.CarrierMasterId, s.ServiceCode })
            .HasDatabaseName("ix_carrier_services_master_code_unique")
            .IsUnique()
            .HasFilter("is_deleted = false");
    }
}
