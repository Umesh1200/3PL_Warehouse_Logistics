using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Warehouse3PL.Domain.Entities.Integrations;

namespace Warehouse3PL.Infrastructure.Persistence.Configurations;

public class VaultSecretCleanupObligationConfiguration : IEntityTypeConfiguration<VaultSecretCleanupObligation>
{
    public void Configure(EntityTypeBuilder<VaultSecretCleanupObligation> builder)
    {
        builder.ToTable("vault_secret_cleanup_obligations");
        builder.HasKey(o => o.Id);

        builder.Property(o => o.Id).HasColumnName("id");
        builder.Property(o => o.OperationId).HasColumnName("operation_id").IsRequired();
        builder.Property(o => o.IntegrationConnectionId).HasColumnName("integration_connection_id").IsRequired();
        builder.Property(o => o.VaultedCredentialId).HasColumnName("vaulted_credential_id");
        builder.Property(o => o.OpaqueSecretReference).HasColumnName("opaque_secret_reference").HasMaxLength(500).IsRequired();
        builder.Property(o => o.Reason).HasColumnName("reason").HasMaxLength(300).IsRequired();
        builder.Property(o => o.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(40).IsRequired();
        builder.Property(o => o.AttemptCount).HasColumnName("attempt_count").IsRequired();
        builder.Property(o => o.NextAttemptAtUtc).HasColumnName("next_attempt_at_utc").IsRequired();
        builder.Property(o => o.LastError).HasColumnName("last_error").HasMaxLength(500);
        builder.Property(o => o.CreatedAtUtc).HasColumnName("created_at_utc").IsRequired();
        builder.Property(o => o.CompletedAtUtc).HasColumnName("completed_at_utc");

        builder.HasIndex(o => new { o.OpaqueSecretReference, o.OperationId })
            .IsUnique()
            .HasDatabaseName("uq_vault_cleanup_ref_operation");

        builder.HasIndex(o => new { o.Status, o.NextAttemptAtUtc })
            .HasDatabaseName("ix_vault_cleanup_status_next_attempt");
    }
}
