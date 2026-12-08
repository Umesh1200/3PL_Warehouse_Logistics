using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Warehouse3PL.Domain.Entities.Integrations;

namespace Warehouse3PL.Infrastructure.Persistence.Configurations;

public class IntegrationConnectionConfiguration : IEntityTypeConfiguration<IntegrationConnection>
{
    public void Configure(EntityTypeBuilder<IntegrationConnection> builder)
    {
        builder.ToTable("integration_connections");
        builder.HasKey(c => c.Id);

        builder.Property(c => c.Id).HasColumnName("id");
        builder.Property(c => c.ConnectionCode).HasColumnName("connection_code").HasMaxLength(60).IsRequired();
        builder.Property(c => c.Name).HasColumnName("name").HasMaxLength(150).IsRequired();
        builder.Property(c => c.Category).HasColumnName("category").HasConversion<string>().HasMaxLength(40).IsRequired();
        builder.Property(c => c.ProviderCode).HasColumnName("provider_code").HasMaxLength(60).IsRequired();
        builder.Property(c => c.Environment).HasColumnName("environment").HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(c => c.AuthType).HasColumnName("auth_type").HasConversion<string>().HasMaxLength(40).IsRequired();

        builder.Property(c => c.CountryCode).HasColumnName("country_code").HasMaxLength(2);
        builder.Property(c => c.FacilityId).HasColumnName("facility_id");
        builder.Property(c => c.ClientId).HasColumnName("client_id");

        builder.Property(c => c.BaseEndpointUrl).HasColumnName("base_endpoint_url").HasMaxLength(500);
        builder.Property(c => c.CapabilitiesJson).HasColumnName("capabilities_json");
        builder.Property(c => c.ConfigurationJson).HasColumnName("configuration_json");
        builder.Property(c => c.TimeoutSeconds).HasColumnName("timeout_seconds").IsRequired();
        builder.Property(c => c.MaxRetryAttempts).HasColumnName("max_retry_attempts").IsRequired();
        builder.Property(c => c.BaseBackoffSeconds).HasColumnName("base_backoff_seconds").IsRequired();

        builder.Property(c => c.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(25).IsRequired();
        builder.Property(c => c.IsActive).HasColumnName("is_active").IsRequired();
        builder.Property(c => c.ConfigRevision).HasColumnName("config_revision").IsRequired().IsConcurrencyToken();
        builder.Property(c => c.Notes).HasColumnName("notes").HasMaxLength(1000);

        builder.Property(c => c.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(c => c.CreatedBy).HasColumnName("created_by");
        builder.Property(c => c.UpdatedAt).HasColumnName("updated_at");
        builder.Property(c => c.UpdatedBy).HasColumnName("updated_by");
        builder.Property(c => c.IsDeleted).HasColumnName("is_deleted").IsRequired();
        builder.Property(c => c.DeletedAt).HasColumnName("deleted_at");
        builder.Property(c => c.DeletedBy).HasColumnName("deleted_by");

        builder.HasOne(c => c.Facility).WithMany().HasForeignKey(c => c.FacilityId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(c => c.Client).WithMany().HasForeignKey(c => c.ClientId).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(c => new { c.ConnectionCode, c.Environment, c.CountryCode, c.FacilityId, c.ClientId })
            .IsUnique()
            .AreNullsDistinct(false)
            .HasFilter("is_deleted = false")
            .HasDatabaseName("uq_integration_connections_code_env_scope");

        builder.HasIndex(c => new { c.Category, c.Environment, c.Status, c.FacilityId, c.ClientId })
            .HasDatabaseName("ix_integration_connections_lookup");
    }
}
