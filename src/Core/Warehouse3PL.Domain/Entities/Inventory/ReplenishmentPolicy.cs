using Warehouse3PL.Domain.Common;
using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Domain.Entities.Inventory;

/// <summary>
/// Authoritative forward-pick replenishment policy master (MDM25-R01).
/// </summary>
public class ReplenishmentPolicy : AuditableEntity<Guid>, IOptionalTenantEntity, ISoftDeletable
{
    public Guid? ClientId { get; set; }
    public PolicyScope PolicyScope { get; set; } = PolicyScope.FacilityDefault;
    public Guid FacilityId { get; set; }
    public int? ItemCategoryId { get; set; }
    public Guid? ItemId { get; set; }
    public Guid? SourceZoneId { get; set; }
    public Guid? DestinationZoneId { get; set; }
    public string Name { get; set; } = string.Empty;

    public decimal MinForwardPickQty { get; set; } = 5m;
    public decimal MaxForwardPickQty { get; set; } = 50m;
    public decimal TriggerThresholdQty { get; set; } = 10m;
    public decimal? ReplenishmentQty { get; set; }
    public ReplenishmentRoundingStrategy RoundingStrategy { get; set; } = ReplenishmentRoundingStrategy.ExactToMax;
    public ReplenishmentExecutionMode ExecutionMode { get; set; } = ReplenishmentExecutionMode.ManualApproval;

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
    public ItemCategory? ItemCategory { get; set; }
    public Item? Item { get; set; }
    public WarehouseZone? SourceZone { get; set; }
    public WarehouseZone? DestinationZone { get; set; }

    public ReplenishmentPolicy()
    {
        Id = Guid.NewGuid();
    }
}
