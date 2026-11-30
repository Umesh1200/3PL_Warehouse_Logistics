namespace Warehouse3PL.Domain.Enums;

/// <summary>
/// Explicit ownership scope for facility-default vs client-override operational policies (MDM04-R05 / MDM24-D01).
/// </summary>
public enum PolicyScope
{
    FacilityDefault = 1,
    ClientOverride = 2
}
