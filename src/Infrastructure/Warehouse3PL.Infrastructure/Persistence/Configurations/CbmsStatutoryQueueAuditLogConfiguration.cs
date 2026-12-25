using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Warehouse3PL.Domain.Entities.Billing;

namespace Warehouse3PL.Infrastructure.Persistence.Configurations;

public class CbmsStatutoryQueueAuditLogConfiguration : IEntityTypeConfiguration<CbmsStatutoryQueueAuditLog>
{
    public void Configure(EntityTypeBuilder<CbmsStatutoryQueueAuditLog> builder)
    {
        builder.ToTable("cbms_statutory_queue_audit_logs");

        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).HasColumnName("audit_log_id").ValueGeneratedNever();
        builder.Property(a => a.QueueEntryId).HasColumnName("queue_entry_id").IsRequired();
        builder.Property(a => a.ClientId).HasColumnName("client_id").IsRequired();
        builder.Property(a => a.FromStatus).HasColumnName("from_status").HasConversion<string>().HasMaxLength(40);
        builder.Property(a => a.ToStatus).HasColumnName("to_status").HasConversion<string>().HasMaxLength(40).IsRequired();
        builder.Property(a => a.Action).HasColumnName("action").HasMaxLength(64).IsRequired();
        builder.Property(a => a.Reason).HasColumnName("reason").HasMaxLength(500);
        builder.Property(a => a.ActorUserId).HasColumnName("actor_user_id").IsRequired();
        builder.Property(a => a.OccurredAtUtc).HasColumnName("occurred_at_utc").IsRequired();

        builder.Property(a => a.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(a => a.CreatedBy).HasColumnName("created_by");
        builder.Property(a => a.UpdatedAt).HasColumnName("updated_at");
        builder.Property(a => a.UpdatedBy).HasColumnName("updated_by");

        builder.HasIndex(a => new { a.QueueEntryId, a.OccurredAtUtc })
            .HasDatabaseName("ix_cbms_queue_audit_logs_entry_time");
    }
}
