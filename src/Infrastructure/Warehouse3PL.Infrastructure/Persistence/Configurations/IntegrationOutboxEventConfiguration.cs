using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Warehouse3PL.Domain.Entities.Integrations;

namespace Warehouse3PL.Infrastructure.Persistence.Configurations;

public class IntegrationOutboxEventConfiguration : IEntityTypeConfiguration<IntegrationOutboxEvent>
{
    public void Configure(EntityTypeBuilder<IntegrationOutboxEvent> builder)
    {
        builder.ToTable("integration_outbox_events");
        builder.HasKey(e => e.Id);

        builder.Property(e => e.Id).HasColumnName("id");
        builder.Property(e => e.IntegrationConnectionId).HasColumnName("integration_connection_id").IsRequired();
        builder.Property(e => e.ClientId).HasColumnName("client_id");
        builder.Property(e => e.FacilityId).HasColumnName("facility_id");

        builder.Property(e => e.EventKey).HasColumnName("event_key").HasMaxLength(80).IsRequired();
        builder.Property(e => e.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(160).IsRequired();
        builder.Property(e => e.EventType).HasColumnName("event_type").HasMaxLength(120).IsRequired();
        builder.Property(e => e.PayloadVersion).HasColumnName("payload_version").IsRequired();
        builder.Property(e => e.PayloadJson).HasColumnName("payload_json").IsRequired();
        builder.Property(e => e.PayloadHashSha256).HasColumnName("payload_hash_sha256").HasMaxLength(64).IsRequired();

        builder.Property(e => e.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(e => e.AttemptCount).HasColumnName("attempt_count").IsRequired();
        builder.Property(e => e.MaxAttempts).HasColumnName("max_attempts").IsRequired();
        builder.Property(e => e.NextAttemptAtUtc).HasColumnName("next_attempt_at_utc").IsRequired();
        builder.Property(e => e.LeaseOwner).HasColumnName("lease_owner").HasMaxLength(120);
        builder.Property(e => e.LeaseExpiresAtUtc).HasColumnName("lease_expires_at_utc");
        builder.Property(e => e.LeaseFencingToken).HasColumnName("lease_fencing_token");

        builder.Property(e => e.LastErrorCode).HasColumnName("last_error_code").HasMaxLength(80);
        builder.Property(e => e.LastErrorMessage).HasColumnName("last_error_message").HasMaxLength(1000);
        builder.Property(e => e.ProcessedAtUtc).HasColumnName("processed_at_utc");
        builder.Property(e => e.DeadLetteredAtUtc).HasColumnName("dead_lettered_at_utc");
        builder.Property(e => e.ReplayCount).HasColumnName("replay_count").IsRequired();
        builder.Property(e => e.LastReplayIdempotencyKey).HasColumnName("last_replay_idempotency_key").HasMaxLength(160);
        builder.Property(e => e.ConfigRevision).HasColumnName("config_revision").IsRequired().IsConcurrencyToken();

        builder.Property(e => e.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(e => e.CreatedBy).HasColumnName("created_by");
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at");
        builder.Property(e => e.UpdatedBy).HasColumnName("updated_by");

        builder.HasOne(e => e.IntegrationConnection)
            .WithMany()
            .HasForeignKey(e => e.IntegrationConnectionId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(e => new { e.IntegrationConnectionId, e.IdempotencyKey })
            .IsUnique()
            .HasDatabaseName("uq_integration_outbox_conn_idempotency");

        builder.HasIndex(e => new { e.Status, e.NextAttemptAtUtc })
            .HasDatabaseName("ix_integration_outbox_status_next_attempt");

        builder.HasIndex(e => new { e.Status, e.LeaseExpiresAtUtc })
            .HasDatabaseName("ix_integration_outbox_status_lease");

        builder.HasIndex(e => e.EventKey)
            .IsUnique()
            .HasDatabaseName("uq_integration_outbox_event_key");

        builder.HasIndex(e => new { e.IntegrationConnectionId, e.CreatedAt })
            .HasDatabaseName("ix_integration_outbox_conn_created");

        builder.HasIndex(e => new { e.ClientId, e.Status })
            .HasDatabaseName("ix_integration_outbox_client_status");

        builder.HasIndex(e => new { e.FacilityId, e.Status })
            .HasDatabaseName("ix_integration_outbox_facility_status");
    }
}
