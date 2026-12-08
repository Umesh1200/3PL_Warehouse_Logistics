using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Warehouse3PL.Domain.Entities.Integrations;

namespace Warehouse3PL.Infrastructure.Persistence.Configurations;

public class IntegrationOutboxReplayLedgerConfiguration : IEntityTypeConfiguration<IntegrationOutboxReplayLedger>
{
    public void Configure(EntityTypeBuilder<IntegrationOutboxReplayLedger> builder)
    {
        builder.ToTable("integration_outbox_replay_ledgers");
        builder.HasKey(r => r.Id);

        builder.Property(r => r.Id).HasColumnName("id");
        builder.Property(r => r.OutboxEventId).HasColumnName("outbox_event_id").IsRequired();
        builder.Property(r => r.IntegrationConnectionId).HasColumnName("integration_connection_id").IsRequired();
        builder.Property(r => r.ReplayIdempotencyKey).HasColumnName("replay_idempotency_key").HasMaxLength(160).IsRequired();
        builder.Property(r => r.ReplaySequenceNumber).HasColumnName("replay_sequence_number").IsRequired();
        builder.Property(r => r.ActorUserId).HasColumnName("actor_user_id");
        builder.Property(r => r.Reason).HasColumnName("reason").HasMaxLength(500);
        builder.Property(r => r.RecordedAtUtc).HasColumnName("recorded_at_utc").IsRequired();

        builder.HasOne(r => r.OutboxEvent)
            .WithMany()
            .HasForeignKey(r => r.OutboxEventId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(r => new { r.OutboxEventId, r.ReplayIdempotencyKey })
            .IsUnique()
            .HasDatabaseName("uq_integration_outbox_replay_ledger_event_key");
    }
}
