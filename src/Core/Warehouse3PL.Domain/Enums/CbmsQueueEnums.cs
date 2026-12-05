namespace Warehouse3PL.Domain.Enums;

/// <summary>
/// Financial document types eligible for conditional Nepal IRD CBMS statutory queue tracking.
/// </summary>
public enum CbmsDocumentType
{
    Invoice = 1,
    CreditNote = 2
}

/// <summary>
/// Statutory readiness queue lifecycle states prior to external MDM-5.2 connector dispatch.
/// Deliberately excludes fabricated external submission or government acknowledgement states.
/// </summary>
public enum CbmsQueueStatus
{
    QueuedPendingConnector = 1,
    ReadyForDispatch = 2,
    OnHold = 3,
    Cancelled = 4
}

/// <summary>
/// Outcome of CBMS statutory applicability and readiness evaluation for a financial document.
/// </summary>
public enum CbmsReadinessStatus
{
    NotApplicable = 0,
    Ready = 1,
    Incomplete = 2
}
