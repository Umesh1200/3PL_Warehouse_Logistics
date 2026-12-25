using Warehouse3PL.Domain.Common;
using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Domain.Entities.Inventory;

/// <summary>
/// Authoritative cycle-count policy master (MDM25-C01) governing blind-count, tolerance,
/// recount thresholds, supervisor approval, and ABC intervals.
/// </summary>
public class CycleCountPolicy : AuditableEntity<Guid>, IOptionalTenantEntity, ISoftDeletable
{
    public Guid? ClientId { get; set; }
    public PolicyScope PolicyScope { get; set; } = PolicyScope.FacilityDefault;
    public Guid FacilityId { get; set; }
    public Guid? ZoneId { get; set; }
    public int? ItemCategoryId { get; set; }
    public Guid? ItemId { get; set; }
    public string Name { get; set; } = string.Empty;

    public CycleCountType? CountType { get; set; }
    public int AbcClassACountIntervalDays { get; set; } = 30;
    public int AbcClassBCountIntervalDays { get; set; } = 90;
    public int AbcClassCCountIntervalDays { get; set; } = 180;

    public bool RequireBlindCount { get; set; }
    public decimal AbsoluteQtyTolerance { get; set; }
    public decimal PercentageTolerance { get; set; }
    public CycleCountToleranceMode ToleranceCombinationMode { get; set; } = CycleCountToleranceMode.EitherWithinTolerance;
    public decimal? RecountThresholdQty { get; set; }
    public int MaxRecountAttempts { get; set; } = 2;
    public bool RequireSupervisorApproval { get; set; } = true;
    public bool AllowAutoReconcileWithinTolerance { get; set; }

    public int Priority { get; set; } = 100;
    public DateTime EffectiveFromUtc { get; set; } = DateTime.UtcNow;
    public DateTime? EffectiveToUtc { get; set; }
    public int ConfigRevision { get; set; } = 1;
    public bool IsActive { get; set; } = true;
    public uint Version { get; set; } = 1;

    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }
    public Guid? DeletedBy { get; set; }

    public Client? Client { get; set; }
    public Facility Facility { get; set; } = null!;
    public WarehouseZone? Zone { get; set; }
    public ItemCategory? ItemCategory { get; set; }
    public Item? Item { get; set; }

    public CycleCountPolicy()
    {
        Id = Guid.NewGuid();
    }
}
