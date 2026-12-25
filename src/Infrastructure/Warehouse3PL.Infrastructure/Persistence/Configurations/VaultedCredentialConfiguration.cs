using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Warehouse3PL.Domain.Entities.Integrations;

namespace Warehouse3PL.Infrastructure.Persistence.Configurations;

public class VaultedCredentialConfiguration : IEntityTypeConfiguration<VaultedCredential>
{
    public void Configure(EntityTypeBuilder<VaultedCredential> builder)
    {
        builder.ToTable("vaulted_credentials");
        builder.HasKey(v => v.Id);

        builder.Property(v => v.Id).HasColumnName("id");
        builder.Property(v => v.IntegrationConnectionId).HasColumnName("integration_connection_id").IsRequired();
        builder.Property(v => v.CredentialName).HasColumnName("credential_name").HasMaxLength(80).IsRequired();
        builder.Property(v => v.Slot).HasColumnName("slot").HasConversion<string>().HasMaxLength(20).IsRequired();
        builder.Property(v => v.SecretVersion).HasColumnName("secret_version").IsRequired();
        builder.Property(v => v.VaultProvider).HasColumnName("vault_provider").HasConversion<string>().HasMaxLength(40).IsRequired();
        builder.Property(v => v.OpaqueSecretReference).HasColumnName("opaque_secret_reference").HasMaxLength(500).IsRequired();
        builder.Property(v => v.MaskedPreview).HasColumnName("masked_preview").HasMaxLength(32).IsRequired();

        builder.Property(v => v.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(v => v.ActivatedAtUtc).HasColumnName("activated_at_utc").IsRequired();
        builder.Property(v => v.OverlapExpiresAtUtc).HasColumnName("overlap_expires_at_utc");
        builder.Property(v => v.ExpiresAtUtc).HasColumnName("expires_at_utc");
        builder.Property(v => v.RevokedAtUtc).HasColumnName("revoked_at_utc");
        builder.Property(v => v.RevocationReason).HasColumnName("revocation_reason").HasMaxLength(500);
        builder.Property(v => v.OperationId).HasColumnName("operation_id");
        builder.Property(v => v.ConfigRevision).HasColumnName("config_revision").IsRequired().IsConcurrencyToken();

        builder.Property(v => v.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(v => v.CreatedBy).HasColumnName("created_by");
        builder.Property(v => v.UpdatedAt).HasColumnName("updated_at");
        builder.Property(v => v.UpdatedBy).HasColumnName("updated_by");
        builder.Property(v => v.IsDeleted).HasColumnName("is_deleted").IsRequired();
        builder.Property(v => v.DeletedAt).HasColumnName("deleted_at");
        builder.Property(v => v.DeletedBy).HasColumnName("deleted_by");

        builder.HasOne(v => v.IntegrationConnection)
            .WithMany(c => c.Credentials)
            .HasForeignKey(v => v.IntegrationConnectionId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(v => new { v.IntegrationConnectionId, v.CredentialName, v.SecretVersion })
            .IsUnique()
            .HasDatabaseName("uq_vaulted_credentials_conn_name_version");

        builder.HasIndex(v => v.OperationId)
            .HasDatabaseName("ix_vaulted_credentials_operation_id");

        builder.HasIndex(v => new { v.IntegrationConnectionId, v.CredentialName, v.Slot, v.Status })
            .HasDatabaseName("ix_vaulted_credentials_active_slot");

        // R03: Enforce at most one active Primary and at most one RotatingOverlap Secondary per credential identity
        builder.HasIndex(v => new { v.IntegrationConnectionId, v.CredentialName }, "uq_vaulted_credentials_single_active_primary")
            .IsUnique()
            .HasFilter("is_deleted = false AND slot = 'Primary' AND status = 'Active'");

        builder.HasIndex(v => new { v.IntegrationConnectionId, v.CredentialName }, "uq_vaulted_credentials_single_active_secondary")
            .IsUnique()
            .HasFilter("is_deleted = false AND slot = 'Secondary' AND status = 'RotatingOverlap'");
    }
}
