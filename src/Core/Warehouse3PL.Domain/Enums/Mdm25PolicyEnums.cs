namespace Warehouse3PL.Domain.Enums;

public enum WaveGroupingCriteria
{
    None = 0,
    ByZone = 1,
    ByPriority = 2,
    ByTempClass = 3,
    ByZoneAndTempClass = 4
}

public enum ReplenishmentRoundingStrategy
{
    ExactToMax = 1,
    RoundUpToMultiple = 2,
    FixedQty = 3
}

public enum ReplenishmentExecutionMode
{
    ManualApproval = 1,
    AutoRelease = 2
}

public enum ReplenishmentTaskStatus
{
    PendingApproval = 1,
    Approved = 2,
    Completed = 3,
    Cancelled = 4
}

public enum CycleCountToleranceMode
{
    EitherWithinTolerance = 1,
    BothWithinTolerance = 2
}
