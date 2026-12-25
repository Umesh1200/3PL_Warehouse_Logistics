using Warehouse3PL.Domain.Common;
using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Domain.Entities.Inventory;

/// <summary>
/// Traceable forward-pick replenishment task created by ReplenishmentPolicy evaluation (MDM25-R01).
/// </summary>
public class ReplenishmentTask : AuditableEntity<Guid>, ITenantEntity, ISoftDeletable
{
    public Guid ClientId { get; set; }
    public Guid FacilityId { get; set; }
    public Guid? ReplenishmentPolicyId { get; set; }
    public Guid ItemId { get; set; }
    public Guid SourceLocationId { get; set; }
    public Guid DestinationLocationId { get; set; }
    public Guid? SourceStockOnHandId { get; set; }
    public Guid? LotId { get; set; }

    public decimal RequestedQty { get; set; }
    public decimal ExecutedQty { get; set; }
    public ReplenishmentTaskStatus Status { get; set; } = ReplenishmentTaskStatus.PendingApproval;
    public int Priority { get; set; } = 100;

    public Guid? RequestedByUserId { get; set; }
    public Guid? ApprovedByUserId { get; set; }
    public DateTime? ApprovedAtUtc { get; set; }
    public Guid? CompletedByUserId { get; set; }
    public DateTime? CompletedAtUtc { get; set; }
    public string? Notes { get; set; }
    public uint Version { get; set; } = 1;

    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }
    public Guid? DeletedBy { get; set; }

    public Client Client { get; set; } = null!;
    public Facility Facility { get; set; } = null!;
    public ReplenishmentPolicy? ReplenishmentPolicy { get; set; }
    public Item Item { get; set; } = null!;
    public Location SourceLocation { get; set; } = null!;
    public Location DestinationLocation { get; set; } = null!;
    public InventoryLot? Lot { get; set; }

    public ReplenishmentTask()
    {
        Id = Guid.NewGuid();
    }
}
