namespace Warehouse3PL.Domain.Enums;

/// <summary>
/// Transportation mode supported by a carrier master record (MDM-4.1).
/// </summary>
public enum CarrierMode
{
    Parcel = 1,
    Courier = 2,
    FreightLtl = 3,
    FreightFtl = 4,
    AirCargo = 5,
    Ocean = 6,
    MultiModal = 99
}

/// <summary>
/// Adapter execution mode for a carrier master (MDM-4.1; ExternalConnector gated under MDM-5.2).
/// </summary>
public enum CarrierIntegrationMode
{
    Simulated = 1,
    ManualLabel = 2,
    ExternalConnector = 3
}

/// <summary>
/// Lifecycle status of a carrier master record (MDM-4.1).
/// </summary>
public enum CarrierMasterStatus
{
    Draft = 1,
    Active = 2,
    Suspended = 3,
    Retired = 4
}

/// <summary>
/// Geographic classification for a shipping zone (MDM-4.1).
/// </summary>
public enum ShippingZoneType
{
    Domestic = 1,
    Regional = 2,
    International = 3,
    Metro = 4,
    Remote = 5
}
