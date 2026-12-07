using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Warehouse3PL.Domain.Entities.Transportation;

namespace Warehouse3PL.Infrastructure.Persistence.Configurations;

public class VehicleFleetConfiguration : IEntityTypeConfiguration<VehicleFleet>
{
    public void Configure(EntityTypeBuilder<VehicleFleet> builder)
    {
        builder.ToTable("vehicle_fleets");
        builder.HasKey(v => v.Id);

        builder.Property(v => v.Id).HasColumnName("id");
        builder.Property(v => v.VehicleCode).HasColumnName("vehicle_code").HasMaxLength(40).IsRequired();
        builder.Property(v => v.RegistrationNumber).HasColumnName("registration_number").HasMaxLength(50).IsRequired();
        builder.Property(v => v.VehicleType).HasColumnName("vehicle_type").HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(v => v.MakeModel).HasColumnName("make_model").HasMaxLength(100);

        builder.Property(v => v.FacilityId).HasColumnName("facility_id");
        builder.Property(v => v.CarrierMasterId).HasColumnName("carrier_master_id");
        builder.Property(v => v.DefaultDriverProfileId).HasColumnName("default_driver_profile_id");

        builder.Property(v => v.MaxWeightCapacityKg).HasColumnName("max_weight_capacity_kg").HasPrecision(12, 3).IsRequired();
        builder.Property(v => v.MaxVolumeCapacityCm3).HasColumnName("max_volume_capacity_cm3").HasPrecision(14, 3).IsRequired();
        builder.Property(v => v.MaxPackageCount).HasColumnName("max_package_count");

        builder.Property(v => v.RegistrationExpiryUtc).HasColumnName("registration_expiry_utc");
        builder.Property(v => v.InsuranceExpiryUtc).HasColumnName("insurance_expiry_utc");

        builder.Property(v => v.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(v => v.IsActive).HasColumnName("is_active").IsRequired();
        builder.Property(v => v.ConfigRevision).HasColumnName("config_revision").IsRequired().IsConcurrencyToken();
        builder.Property(v => v.Notes).HasColumnName("notes").HasMaxLength(500);

        builder.Property(v => v.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(v => v.CreatedBy).HasColumnName("created_by");
        builder.Property(v => v.UpdatedAt).HasColumnName("updated_at");
        builder.Property(v => v.UpdatedBy).HasColumnName("updated_by");
        builder.Property(v => v.IsDeleted).HasColumnName("is_deleted").IsRequired();
        builder.Property(v => v.DeletedAt).HasColumnName("deleted_at");
        builder.Property(v => v.DeletedBy).HasColumnName("deleted_by");

        builder.HasOne(v => v.Facility).WithMany().HasForeignKey(v => v.FacilityId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(v => v.CarrierMaster).WithMany().HasForeignKey(v => v.CarrierMasterId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(v => v.DefaultDriverProfile).WithMany().HasForeignKey(v => v.DefaultDriverProfileId).OnDelete(DeleteBehavior.SetNull);

        builder.HasIndex(v => new { v.VehicleCode, v.FacilityId })
            .HasDatabaseName("ix_vehicle_fleets_code_facility_unique")
            .IsUnique()
            .AreNullsDistinct(false)
            .HasFilter("is_deleted = false");

        builder.HasIndex(v => v.RegistrationNumber)
            .HasDatabaseName("ix_vehicle_fleets_registration_unique")
            .IsUnique()
            .HasFilter("is_deleted = false");

        builder.HasIndex(v => new { v.FacilityId, v.IsActive, v.Status })
            .HasDatabaseName("ix_vehicle_fleets_facility_active");
    }
}
