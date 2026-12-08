using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Warehouse3PL.Domain.Entities.Integrations;

namespace Warehouse3PL.Infrastructure.Persistence.Configurations;

public class SecretAccessAuditLogConfiguration : IEntityTypeConfiguration<SecretAccessAuditLog>
{
    public void Configure(EntityTypeBuilder<SecretAccessAuditLog> builder)
    {
        builder.ToTable("secret_access_audit_logs");
        builder.HasKey(a => a.Id);

        builder.Property(a => a.Id).HasColumnName("id");
        builder.Property(a => a.VaultedCredentialId).HasColumnName("vaulted_credential_id");
        builder.Property(a => a.IntegrationConnectionId).HasColumnName("integration_connection_id").IsRequired();
        builder.Property(a => a.ClientId).HasColumnName("client_id");
        builder.Property(a => a.FacilityId).HasColumnName("facility_id");
        builder.Property(a => a.Action).HasColumnName("action").HasConversion<string>().HasMaxLength(40).IsRequired();
        builder.Property(a => a.SecretVersion).HasColumnName("secret_version");
        builder.Property(a => a.ActorUserId).HasColumnName("actor_user_id");
        builder.Property(a => a.ActorUserType).HasColumnName("actor_user_type").HasMaxLength(30);
        builder.Property(a => a.CorrelationId).HasColumnName("correlation_id").HasMaxLength(100);
        builder.Property(a => a.Outcome).HasColumnName("outcome").HasMaxLength(40).IsRequired();
        builder.Property(a => a.Details).HasColumnName("details").HasMaxLength(1000);
        builder.Property(a => a.OccurredAtUtc).HasColumnName("occurred_at_utc").IsRequired();

        builder.HasIndex(a => new { a.IntegrationConnectionId, a.OccurredAtUtc })
            .HasDatabaseName("ix_secret_access_audit_conn_time");
        builder.HasIndex(a => a.VaultedCredentialId)
            .HasDatabaseName("ix_secret_access_audit_credential");
    }
}
