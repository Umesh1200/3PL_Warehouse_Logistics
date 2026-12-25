using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Warehouse3PL.Domain.Entities.Inventory;

namespace Warehouse3PL.Infrastructure.Persistence.Configurations;

public class ReplenishmentTaskConfiguration : IEntityTypeConfiguration<ReplenishmentTask>
{
    public void Configure(EntityTypeBuilder<ReplenishmentTask> builder)
    {
        builder.ToTable("replenishment_tasks", t =>
        {
            t.HasCheckConstraint("ck_replenishment_tasks_qty", "requested_qty > 0 AND executed_qty >= 0 AND executed_qty <= requested_qty");
            t.HasCheckConstraint("ck_replenishment_tasks_locations", "source_location_id <> destination_location_id");
        });

        builder.HasKey(t => t.Id);
        builder.Property(t => t.Id).HasColumnName("task_id").ValueGeneratedNever();
        builder.Property(t => t.ClientId).HasColumnName("client_id").IsRequired();
        builder.Property(t => t.FacilityId).HasColumnName("facility_id").IsRequired();
        builder.Property(t => t.ReplenishmentPolicyId).HasColumnName("replenishment_policy_id");
        builder.Property(t => t.ItemId).HasColumnName("item_id").IsRequired();
        builder.Property(t => t.SourceLocationId).HasColumnName("source_location_id").IsRequired();
        builder.Property(t => t.DestinationLocationId).HasColumnName("destination_location_id").IsRequired();
        builder.Property(t => t.SourceStockOnHandId).HasColumnName("source_stock_on_hand_id");
        builder.Property(t => t.LotId).HasColumnName("lot_id");
        builder.Property(t => t.RequestedQty).HasColumnName("requested_qty").HasPrecision(18, 4).IsRequired();
        builder.Property(t => t.ExecutedQty).HasColumnName("executed_qty").HasPrecision(18, 4).IsRequired();
        builder.Property(t => t.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(30).IsRequired();
        builder.Property(t => t.Priority).HasColumnName("priority").HasDefaultValue(100).IsRequired();
        builder.Property(t => t.RequestedByUserId).HasColumnName("requested_by_user_id");
        builder.Property(t => t.ApprovedByUserId).HasColumnName("approved_by_user_id");
        builder.Property(t => t.ApprovedAtUtc).HasColumnName("approved_at_utc");
        builder.Property(t => t.CompletedByUserId).HasColumnName("completed_by_user_id");
        builder.Property(t => t.CompletedAtUtc).HasColumnName("completed_at_utc");
        builder.Property(t => t.Notes).HasColumnName("notes").HasMaxLength(500);
        builder.Property(t => t.Version).HasColumnName("version").IsConcurrencyToken().HasDefaultValue(1u);
        builder.Property(t => t.IsDeleted).HasColumnName("is_deleted").IsRequired();
        builder.Property(t => t.DeletedAt).HasColumnName("deleted_at");
        builder.Property(t => t.DeletedBy).HasColumnName("deleted_by");
        builder.Property(t => t.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(t => t.CreatedBy).HasColumnName("created_by");
        builder.Property(t => t.UpdatedAt).HasColumnName("updated_at");
        builder.Property(t => t.UpdatedBy).HasColumnName("updated_by");

        builder.HasIndex(t => new { t.FacilityId, t.ClientId, t.ItemId, t.DestinationLocationId })
            .HasDatabaseName("ux_replenishment_tasks_open_commitment")
            .IsUnique()
            .HasFilter("is_deleted = FALSE AND status IN ('PendingApproval', 'Approved')");

        builder.HasOne(t => t.Client).WithMany().HasForeignKey(t => t.ClientId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(t => t.Facility).WithMany().HasForeignKey(t => t.FacilityId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(t => t.ReplenishmentPolicy).WithMany().HasForeignKey(t => t.ReplenishmentPolicyId).OnDelete(DeleteBehavior.SetNull);
        builder.HasOne(t => t.Item).WithMany().HasForeignKey(t => t.ItemId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(t => t.SourceLocation).WithMany().HasForeignKey(t => t.SourceLocationId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(t => t.DestinationLocation).WithMany().HasForeignKey(t => t.DestinationLocationId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(t => t.Lot).WithMany().HasForeignKey(t => t.LotId).OnDelete(DeleteBehavior.Restrict);
    }
}
