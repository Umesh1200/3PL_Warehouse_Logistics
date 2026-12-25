using Warehouse3PL.Domain.Common;
using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Domain.Entities.Outbound;

/// <summary>
/// Typed picking policy master governing location sequencing, picking methods, scan verification,
/// short-pick thresholds, and supervisor override audit rules (MDM-2.4).
/// </summary>
public class PickingPolicy : AuditableEntity<Guid>, IOptionalTenantEntity, ISoftDeletable
{
    public Guid FacilityId { get; set; }
    public Guid? ClientId { get; set; }
    public PolicyScope PolicyScope { get; set; } = PolicyScope.FacilityDefault;
    public int? ItemCategoryId { get; set; }
    public int Priority { get; set; } = 100;
    public string Name { get; set; } = string.Empty;

    public PickRouteMode RouteMode { get; set; } = PickRouteMode.Serpentine;
    public PickingMethod PickingMethod { get; set; } = PickingMethod.Discrete;

    public bool RequireItemScanVerification { get; set; } = true;
    public bool RequireLocationScanVerification { get; set; } = true;
    public bool RequireLotScanVerification { get; set; } = true;
    public bool EnforceFefoForExpiringLots { get; set; } = true;

    public bool AllowShortPick { get; set; } = true;
    public decimal ShortPickAutoLockThreshold { get; set; } = 10m;
    public bool AllowSupervisorOverride { get; set; } = true;
    public bool RequireSupervisorOverrideReason { get; set; } = true;

    public DateTime EffectiveFromUtc { get; set; } = DateTime.UtcNow;
    public DateTime? EffectiveToUtc { get; set; }
    public bool IsActive { get; set; } = true;
    public int ConfigRevision { get; set; } = 1;
    public uint Version { get; set; } = 1;

    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }
    public Guid? DeletedBy { get; set; }

    // Navigations
    public Facility Facility { get; set; } = null!;
    public Client? Client { get; set; }
    public ItemCategory? ItemCategory { get; set; }

    public PickingPolicy()
    {
        Id = Guid.NewGuid();
    }
}
