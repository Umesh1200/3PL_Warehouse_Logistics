using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Warehouse3PL.Domain.Entities.Transportation;

namespace Warehouse3PL.Infrastructure.Persistence.Configurations;

public class DriverProfileConfiguration : IEntityTypeConfiguration<DriverProfile>
{
    public void Configure(EntityTypeBuilder<DriverProfile> builder)
    {
        builder.ToTable("driver_profiles");
        builder.HasKey(d => d.Id);

        builder.Property(d => d.Id).HasColumnName("id");
        builder.Property(d => d.DriverCode).HasColumnName("driver_code").HasMaxLength(40).IsRequired();
        builder.Property(d => d.FullName).HasColumnName("full_name").HasMaxLength(150).IsRequired();
        builder.Property(d => d.PhoneNumber).HasColumnName("phone_number").HasMaxLength(40);
        builder.Property(d => d.Email).HasColumnName("email").HasMaxLength(150);
        builder.Property(d => d.LicenseNumber).HasColumnName("license_number").HasMaxLength(60).IsRequired();
        builder.Property(d => d.LicenseCountryCode).HasColumnName("license_country_code").HasMaxLength(2);
        builder.Property(d => d.LicenseExpiryUtc).HasColumnName("license_expiry_utc").IsRequired();
        builder.Property(d => d.NationalIdNumber).HasColumnName("national_id_number").HasMaxLength(60);

        builder.Property(d => d.UserId).HasColumnName("user_id");
        builder.Property(d => d.FacilityId).HasColumnName("facility_id");
        builder.Property(d => d.ClientId).HasColumnName("client_id");
        builder.Property(d => d.CarrierMasterId).HasColumnName("carrier_master_id");

        builder.Property(d => d.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(d => d.IsActive).HasColumnName("is_active").IsRequired();
        builder.Property(d => d.ConfigRevision).HasColumnName("config_revision").IsRequired().IsConcurrencyToken();
        builder.Property(d => d.Notes).HasColumnName("notes").HasMaxLength(500);

        builder.Property(d => d.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(d => d.CreatedBy).HasColumnName("created_by");
        builder.Property(d => d.UpdatedAt).HasColumnName("updated_at");
        builder.Property(d => d.UpdatedBy).HasColumnName("updated_by");
        builder.Property(d => d.IsDeleted).HasColumnName("is_deleted").IsRequired();
        builder.Property(d => d.DeletedAt).HasColumnName("deleted_at");
        builder.Property(d => d.DeletedBy).HasColumnName("deleted_by");

        builder.HasOne(d => d.User).WithMany().HasForeignKey(d => d.UserId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(d => d.Facility).WithMany().HasForeignKey(d => d.FacilityId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(d => d.Client).WithMany().HasForeignKey(d => d.ClientId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(d => d.CarrierMaster).WithMany().HasForeignKey(d => d.CarrierMasterId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(d => new { d.DriverCode, d.FacilityId })
            .HasDatabaseName("ix_driver_profiles_code_facility_unique")
            .IsUnique()
            .AreNullsDistinct(false)
            .HasFilter("is_deleted = false");

        builder.HasIndex(d => d.UserId)
            .HasDatabaseName("ix_driver_profiles_user_unique")
            .IsUnique()
            .HasFilter("user_id IS NOT NULL AND is_deleted = false");

        builder.HasIndex(d => new { d.FacilityId, d.IsActive, d.Status })
            .HasDatabaseName("ix_driver_profiles_facility_active");
    }
}
