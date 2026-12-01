using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Warehouse3PL.Domain.Entities.Inventory;

namespace Warehouse3PL.Infrastructure.Persistence.Configurations;

public class CycleCountItemConfiguration : IEntityTypeConfiguration<CycleCountItem>
{
    public void Configure(EntityTypeBuilder<CycleCountItem> builder)
    {
        builder.ToTable("cycle_count_items");

        builder.HasKey(cci => cci.Id);
        builder.Property(cci => cci.Id)
            .HasColumnName("count_item_id")
            .ValueGeneratedNever();

        builder.Property(cci => cci.CycleCountId)
            .HasColumnName("count_id")
            .IsRequired();

        builder.Property(cci => cci.LocationId)
            .HasColumnName("location_id")
            .IsRequired();

        builder.Property(cci => cci.ItemId)
            .HasColumnName("item_id")
            .IsRequired();

        builder.Property(cci => cci.LotId)
            .HasColumnName("lot_id");

        builder.Property(cci => cci.ExpectedQty)
            .HasColumnName("expected_qty")
            .HasPrecision(14, 4)
            .IsRequired();

        builder.Property(cci => cci.CountedQty)
            .HasColumnName("counted_qty")
            .HasPrecision(14, 4);

        builder.Property(cci => cci.CounterUserId)
            .HasColumnName("counter_user_id");

        builder.Property(cci => cci.CountedAt)
            .HasColumnName("counted_at");

        builder.Property(cci => cci.ApprovedByUserId)
            .HasColumnName("approved_by");

        builder.Property(cci => cci.ApprovedAt)
            .HasColumnName("approved_at");

        builder.Property(cci => cci.IsReconciled)
            .HasColumnName("is_reconciled")
            .HasDefaultValue(false);
        builder.Property(cci => cci.RecountCount)
            .HasColumnName("recount_count")
            .HasDefaultValue(0)
            .IsRequired();
        builder.Property(cci => cci.StockOnHandId)
            .HasColumnName("stock_on_hand_id");
        builder.Property(cci => cci.ExpectedStockVersion)
            .HasColumnName("expected_stock_version");
        builder.Property(cci => cci.AppliedPolicyConfigRevision)
            .HasColumnName("applied_policy_config_revision");
        builder.Property(cci => cci.HasPolicySnapshot)
            .HasColumnName("has_policy_snapshot")
            .HasDefaultValue(false)
            .IsRequired();
        builder.Property(cci => cci.SnapshotRequireBlindCount)
            .HasColumnName("snapshot_require_blind_count")
            .HasDefaultValue(false)
            .IsRequired();
        builder.Property(cci => cci.SnapshotAbsoluteQtyTolerance)
            .HasColumnName("snapshot_absolute_qty_tolerance")
            .HasPrecision(18, 4)
            .HasDefaultValue(0m)
            .IsRequired();
        builder.Property(cci => cci.SnapshotPercentageTolerance)
            .HasColumnName("snapshot_percentage_tolerance")
            .HasPrecision(9, 4)
            .HasDefaultValue(0m)
            .IsRequired();
        builder.Property(cci => cci.SnapshotToleranceCombinationMode)
            .HasColumnName("snapshot_tolerance_combination_mode")
            .HasConversion<string>()
            .HasMaxLength(30)
            .HasDefaultValue(Domain.Enums.CycleCountToleranceMode.EitherWithinTolerance)
            .IsRequired();
        builder.Property(cci => cci.SnapshotRecountThresholdQty)
            .HasColumnName("snapshot_recount_threshold_qty")
            .HasPrecision(18, 4);
        builder.Property(cci => cci.SnapshotMaxRecountAttempts)
            .HasColumnName("snapshot_max_recount_attempts")
            .HasDefaultValue(2)
            .IsRequired();
        builder.Property(cci => cci.SnapshotRequireSupervisorApproval)
            .HasColumnName("snapshot_require_supervisor_approval")
            .HasDefaultValue(true)
            .IsRequired();
        builder.Property(cci => cci.SnapshotAllowAutoReconcileWithinTolerance)
            .HasColumnName("snapshot_allow_auto_reconcile_within_tolerance")
            .HasDefaultValue(false)
            .IsRequired();
        builder.Property(cci => cci.RequiresRecount)
            .HasColumnName("requires_recount")
            .HasDefaultValue(false)
            .IsRequired();
        builder.Property(cci => cci.AppliedPolicyId)
            .HasColumnName("applied_policy_id");

        // Indexes
        builder.HasIndex(cci => cci.CycleCountId);
        builder.HasIndex(cci => cci.LocationId);
        builder.HasIndex(cci => cci.ItemId);

        // Relationships
        builder.HasOne(cci => cci.CycleCount)
            .WithMany(cc => cc.Items)
            .HasForeignKey(cci => cci.CycleCountId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(cci => cci.Location)
            .WithMany()
            .HasForeignKey(cci => cci.LocationId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(cci => cci.Item)
            .WithMany()
            .HasForeignKey(cci => cci.ItemId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(cci => cci.Lot)
            .WithMany()
            .HasForeignKey(cci => cci.LotId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasOne(cci => cci.CounterUser)
            .WithMany()
            .HasForeignKey(cci => cci.CounterUserId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasOne(cci => cci.ApprovedByUser)
            .WithMany()
            .HasForeignKey(cci => cci.ApprovedByUserId)
            .OnDelete(DeleteBehavior.SetNull);
    }
}

