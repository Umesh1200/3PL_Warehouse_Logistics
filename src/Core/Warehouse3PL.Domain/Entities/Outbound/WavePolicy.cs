using Warehouse3PL.Domain.Common;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Domain.Entities.Outbound;

/// <summary>
/// Authoritative wave generation policy master (MDM25-W01) supporting FacilityDefault (ClientId = null)
/// and bounded ClientOverride (ClientId != null) scopes.
/// </summary>
public class WavePolicy : AuditableEntity<Guid>, IOptionalTenantEntity, ISoftDeletable
{
    public Guid? ClientId { get; set; }
    public PolicyScope PolicyScope { get; set; } = PolicyScope.FacilityDefault;
    public Guid FacilityId { get; set; }
    public string Name { get; set; } = string.Empty;

    public PickWaveType DefaultWaveType { get; set; } = PickWaveType.BatchPick;
    public PickWaveType? AllowedWaveType { get; set; }
    public int MaxOrdersPerWave { get; set; } = 20;
    public int? MaxOrderLinesPerWave { get; set; }
    public decimal? MaxUnitsPerWave { get; set; }
    public WaveGroupingCriteria GroupingCriteria { get; set; } = WaveGroupingCriteria.None;
    public bool AllowPartialAllocatedOrders { get; set; } = true;
    public bool AutoReleaseOnCreate { get; set; }
    public TimeSpan? ShippingCutoffTimeUtc { get; set; }
    public PickingMethod PickingMethod { get; set; } = PickingMethod.Discrete;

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

    public WavePolicy()
    {
        Id = Guid.NewGuid();
    }
}
