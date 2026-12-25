namespace Warehouse3PL.Domain.Common;

/// <summary>
/// Marker interface for policies and master records that may be either platform/facility-default
/// (ClientId == null) or tenant-scoped (ClientId != null).
/// </summary>
public interface IOptionalTenantEntity
{
    Guid? ClientId { get; set; }
}
