using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Warehouse3PL.Domain.Entities.Integrations;

namespace Warehouse3PL.Infrastructure.Persistence.Configurations;

public class ExternalCodeMappingConfiguration : IEntityTypeConfiguration<ExternalCodeMapping>
{
    public void Configure(EntityTypeBuilder<ExternalCodeMapping> builder)
    {
        builder.ToTable("external_code_mappings");
        builder.HasKey(m => m.Id);

        builder.Property(m => m.Id).HasColumnName("id");
        builder.Property(m => m.IntegrationConnectionId).HasColumnName("integration_connection_id").IsRequired();
        builder.Property(m => m.Namespace).HasColumnName("namespace").HasConversion<string>().HasMaxLength(40).IsRequired();
        builder.Property(m => m.InternalEntityType).HasColumnName("internal_entity_type").HasMaxLength(80).IsRequired();
        builder.Property(m => m.InternalCode).HasColumnName("internal_code").HasMaxLength(120).IsRequired();
        builder.Property(m => m.ExternalCode).HasColumnName("external_code").HasMaxLength(120).IsRequired();
        builder.Property(m => m.Direction).HasColumnName("direction").HasConversion<string>().HasMaxLength(20).IsRequired();

        builder.Property(m => m.EffectiveFromUtc).HasColumnName("effective_from_utc").IsRequired();
        builder.Property(m => m.EffectiveToUtc).HasColumnName("effective_to_utc");
        builder.Property(m => m.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(25).IsRequired();
        builder.Property(m => m.IsActive).HasColumnName("is_active").IsRequired();
        builder.Property(m => m.ConfigRevision).HasColumnName("config_revision").IsRequired().IsConcurrencyToken();
        builder.Property(m => m.Notes).HasColumnName("notes").HasMaxLength(500);

        builder.Property(m => m.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(m => m.CreatedBy).HasColumnName("created_by");
        builder.Property(m => m.UpdatedAt).HasColumnName("updated_at");
        builder.Property(m => m.UpdatedBy).HasColumnName("updated_by");
        builder.Property(m => m.IsDeleted).HasColumnName("is_deleted").IsRequired();
        builder.Property(m => m.DeletedAt).HasColumnName("deleted_at");
        builder.Property(m => m.DeletedBy).HasColumnName("deleted_by");

        builder.HasOne(m => m.IntegrationConnection)
            .WithMany(c => c.CodeMappings)
            .HasForeignKey(m => m.IntegrationConnectionId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(m => new { m.IntegrationConnectionId, m.Namespace, m.InternalCode, m.ExternalCode, m.Direction })
            .IsUnique()
            .HasFilter("is_deleted = false AND is_active = true")
            .HasDatabaseName("uq_external_code_mappings_active_tuple");

        builder.HasIndex(m => new { m.IntegrationConnectionId, m.Namespace, m.InternalCode, m.Status })
            .HasDatabaseName("ix_external_code_mappings_outbound");

        builder.HasIndex(m => new { m.IntegrationConnectionId, m.Namespace, m.ExternalCode, m.Status })
            .HasDatabaseName("ix_external_code_mappings_inbound");
    }
}
