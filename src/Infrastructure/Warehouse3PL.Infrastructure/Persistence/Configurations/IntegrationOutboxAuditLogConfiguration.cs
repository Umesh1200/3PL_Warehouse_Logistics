using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Warehouse3PL.Domain.Entities.Integrations;

namespace Warehouse3PL.Infrastructure.Persistence.Configurations;

public class IntegrationOutboxAuditLogConfiguration : IEntityTypeConfiguration<IntegrationOutboxAuditLog>
{
    public void Configure(EntityTypeBuilder<IntegrationOutboxAuditLog> builder)
    {
        builder.ToTable("integration_outbox_audit_logs");
        builder.HasKey(a => a.Id);

        builder.Property(a => a.Id).HasColumnName("id");
        builder.Property(a => a.OutboxEventId).HasColumnName("outbox_event_id").IsRequired();
        builder.Property(a => a.IntegrationConnectionId).HasColumnName("integration_connection_id").IsRequired();
        builder.Property(a => a.Action).HasColumnName("action").HasConversion<string>().HasMaxLength(40).IsRequired();
        builder.Property(a => a.AttemptNumber).HasColumnName("attempt_number").IsRequired();
        builder.Property(a => a.ActorUserId).HasColumnName("actor_user_id");
        builder.Property(a => a.WorkerId).HasColumnName("worker_id").HasMaxLength(120);
        builder.Property(a => a.ErrorCode).HasColumnName("error_code").HasMaxLength(80);
        builder.Property(a => a.Details).HasColumnName("details").HasMaxLength(1000);
        builder.Property(a => a.OccurredAtUtc).HasColumnName("occurred_at_utc").IsRequired();

        builder.HasOne(a => a.OutboxEvent)
            .WithMany(e => e.AuditLogs)
            .HasForeignKey(a => a.OutboxEventId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(a => new { a.OutboxEventId, a.OccurredAtUtc })
            .HasDatabaseName("ix_integration_outbox_audit_event_time");
    }
}
