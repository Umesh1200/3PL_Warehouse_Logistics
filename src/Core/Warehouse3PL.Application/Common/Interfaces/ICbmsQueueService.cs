using Warehouse3PL.Domain.Entities.Billing;
using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Application.Common.Interfaces;

public sealed record CbmsReadinessEvaluationDto(
    CbmsDocumentType DocumentType,
    Guid DocumentId,
    string DocumentNumber,
    bool IsCbmsMandated,
    CbmsReadinessStatus ReadinessStatus,
    Guid? LegalEntityId,
    string? SellerCountryCode,
    string? SellerPan,
    string? IroSoftwarePermitRef,
    string? FiscalYearLabel,
    IReadOnlyList<string> MissingRequirements,
    IReadOnlyList<string>? SnapshotRequirementsMissing = null,
    IReadOnlyList<string>? ConnectorPrerequisitesMissing = null,
    bool? IsTaxBreakdownResolved = null,
    string? TaxBreakdownStatus = null);

public sealed record CbmsQueueAuditLogDto(
    Guid Id,
    CbmsQueueStatus? FromStatus,
    CbmsQueueStatus ToStatus,
    string Action,
    string? Reason,
    Guid ActorUserId,
    DateTime OccurredAtUtc);

public sealed record CbmsQueueEntryDto(
    Guid Id,
    Guid ClientId,
    Guid? FacilityId,
    Guid LegalEntityId,
    CbmsDocumentType DocumentType,
    Guid DocumentId,
    string DocumentNumber,
    string FiscalYearLabel,
    string SellerPanSnapshot,
    string IroSoftwarePermitRefSnapshot,
    string BuyerNameSnapshot,
    string? BuyerTaxNumberSnapshot,
    string Currency,
    decimal? SubtotalAmount,
    decimal? TaxAmount,
    decimal TotalAmount,
    string PayloadHashSha256,
    CbmsQueueStatus Status,
    string? StatusReason,
    DateTime QueuedAtUtc,
    Guid QueuedByUserId,
    DateTime LastTransitionAtUtc,
    Guid LastTransitionByUserId,
    string? CanonicalPayloadJson = null,
    IReadOnlyList<CbmsQueueAuditLogDto>? AuditLogs = null,
    bool IsTaxBreakdownResolved = true,
    string TaxBreakdownStatus = "RESOLVED");

public interface ICbmsQueueService
{
    Task<CbmsReadinessEvaluationDto> EvaluateInvoiceReadinessAsync(Guid invoiceId, CancellationToken cancellationToken = default);
    Task<CbmsReadinessEvaluationDto> EvaluateCreditNoteReadinessAsync(Guid creditNoteId, CancellationToken cancellationToken = default);

    Task<CbmsQueueEntryDto?> EnsureQueuedForIssuedInvoiceAsync(Invoice invoice, Guid actorUserId, CancellationToken cancellationToken = default);
    Task<CbmsQueueEntryDto?> EnsureQueuedForIssuedCreditNoteAsync(CreditNote creditNote, Invoice originalInvoice, Guid actorUserId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CbmsQueueEntryDto>> GetQueueEntriesAsync(
        Guid clientId,
        Guid? facilityId = null,
        CbmsDocumentType? documentType = null,
        CbmsQueueStatus? status = null,
        int page = 1,
        int pageSize = 50,
        CancellationToken cancellationToken = default);

    Task<CbmsQueueEntryDto?> GetQueueEntryByIdAsync(Guid queueEntryId, CancellationToken cancellationToken = default);

    Task<CbmsQueueEntryDto> MarkReadyForDispatchAsync(Guid queueEntryId, Guid actorUserId, string? notes = null, CancellationToken cancellationToken = default);
    Task<CbmsQueueEntryDto> PlaceOnHoldAsync(Guid queueEntryId, Guid actorUserId, string reason, CancellationToken cancellationToken = default);
    Task<CbmsQueueEntryDto> CancelQueueEntryAsync(Guid queueEntryId, Guid actorUserId, string reason, CancellationToken cancellationToken = default);
    Task<CbmsQueueEntryDto> RecoverQueueEntryAsync(Guid queueEntryId, Guid actorUserId, string reason, CancellationToken cancellationToken = default);

    Task<CbmsQueueEntryDto?> ReconcileIssuedInvoiceAsync(Guid invoiceId, Guid actorUserId, CancellationToken cancellationToken = default);
    Task<CbmsQueueEntryDto?> ReconcileIssuedCreditNoteAsync(Guid creditNoteId, Guid actorUserId, CancellationToken cancellationToken = default);
    Task CancelQueueForVoidedDocumentAsync(CbmsDocumentType documentType, Guid documentId, Guid actorUserId, string reason, CancellationToken cancellationToken = default);
}
