namespace Warehouse3PL.Domain.Enums;

public enum DriverProfileStatus
{
    Draft = 1,
    Active = 2,
    Suspended = 3,
    Retired = 4
}

public enum VehicleFleetStatus
{
    Draft = 1,
    Active = 2,
    InMaintenance = 3,
    Suspended = 4,
    Retired = 5
}

public enum VehicleType
{
    Van = 1,
    BoxTruck = 2,
    SemiTrailer = 3,
    Motorcycle = 4,
    Pickup = 5,
    RefrigeratedTruck = 6
}

public enum DispatchPolicyStatus
{
    Draft = 1,
    Active = 2,
    Archived = 3
}

public enum VctsReadinessStatus
{
    NotRequired = 1,
    Indeterminate = 2,
    MissingRequiredData = 3,
    ReadyPendingConnector = 4
}
