using Warehouse3PL.Domain.Common;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Domain.Entities.Billing;

/// <summary>
/// Persistent statutory readiness queue entry for CBMS-mandated issued invoices and credit notes.
/// Tracks canonical payload snapshots and validated pre-connector lifecycle transitions without
/// performing live external tax-authority calls (deferred to MDM-5.2).
/// </summary>
public class CbmsStatutoryQueueEntry : AuditableEntity<Guid>, ITenantEntity
{
    public Guid ClientId { get; set; }
    public Guid? FacilityId { get; set; }
    public Guid LegalEntityId { get; set; }
    public CbmsDocumentType DocumentType { get; set; }
    public Guid DocumentId { get; set; }
    public string DocumentNumber { get; set; } = string.Empty;
    public string FiscalYearLabel { get; set; } = string.Empty;
    public string SellerPanSnapshot { get; set; } = string.Empty;
    public string IroSoftwarePermitRefSnapshot { get; set; } = string.Empty;
    public string BuyerNameSnapshot { get; set; } = string.Empty;
    public string? BuyerTaxNumberSnapshot { get; set; }
    public string Currency { get; set; } = "NPR";
    public decimal SubtotalAmount { get; set; }
    public decimal TaxAmount { get; set; }
    public decimal TotalAmount { get; set; }
    public string PayloadHashSha256 { get; set; } = string.Empty;
    public string CanonicalPayloadJson { get; set; } = string.Empty;
    public CbmsQueueStatus Status { get; set; } = CbmsQueueStatus.QueuedPendingConnector;
    public string? StatusReason { get; set; }
    public DateTime QueuedAtUtc { get; set; }
    public Guid QueuedByUserId { get; set; }
    public DateTime LastTransitionAtUtc { get; set; }
    public Guid LastTransitionByUserId { get; set; }

    public Client Client { get; set; } = null!;
    public ICollection<CbmsStatutoryQueueAuditLog> AuditLogs { get; set; } = [];

    public CbmsStatutoryQueueEntry()
    {
        Id = Guid.NewGuid();
    }

    public static CbmsStatutoryQueueEntry Create(
        Guid clientId,
        Guid? facilityId,
        Guid legalEntityId,
        CbmsDocumentType documentType,
        Guid documentId,
        string documentNumber,
        string fiscalYearLabel,
        string sellerPanSnapshot,
        string iroSoftwarePermitRefSnapshot,
        string buyerNameSnapshot,
        string? buyerTaxNumberSnapshot,
        string currency,
        decimal subtotalAmount,
        decimal taxAmount,
        decimal totalAmount,
        string payloadHashSha256,
        string canonicalPayloadJson,
        Guid actorUserId,
        DateTime? nowUtc = null)
    {
        if (clientId == Guid.Empty) throw new ValidationException(nameof(clientId), "ClientId is required.");
        if (legalEntityId == Guid.Empty) throw new ValidationException(nameof(legalEntityId), "LegalEntityId is required.");
        if (documentId == Guid.Empty) throw new ValidationException(nameof(documentId), "DocumentId is required.");
        if (string.IsNullOrWhiteSpace(documentNumber)) throw new ValidationException(nameof(documentNumber), "DocumentNumber is required.");
        if (string.IsNullOrWhiteSpace(fiscalYearLabel)) throw new ValidationException(nameof(fiscalYearLabel), "FiscalYearLabel is required.");
        if (string.IsNullOrWhiteSpace(sellerPanSnapshot)) throw new ValidationException(nameof(sellerPanSnapshot), "SellerPanSnapshot is required.");
        if (string.IsNullOrWhiteSpace(iroSoftwarePermitRefSnapshot)) throw new ValidationException(nameof(iroSoftwarePermitRefSnapshot), "IroSoftwarePermitRefSnapshot is required.");
        if (string.IsNullOrWhiteSpace(buyerNameSnapshot)) throw new ValidationException(nameof(buyerNameSnapshot), "BuyerNameSnapshot is required.");
        if (string.IsNullOrWhiteSpace(payloadHashSha256)) throw new ValidationException(nameof(payloadHashSha256), "PayloadHashSha256 is required.");
        if (string.IsNullOrWhiteSpace(canonicalPayloadJson)) throw new ValidationException(nameof(canonicalPayloadJson), "CanonicalPayloadJson is required.");
        if (actorUserId == Guid.Empty) throw new ValidationException(nameof(actorUserId), "ActorUserId is required.");

        var ts = nowUtc ?? DateTime.UtcNow;
        var entry = new CbmsStatutoryQueueEntry
        {
            Id = Guid.NewGuid(),
            ClientId = clientId,
            FacilityId = facilityId,
            LegalEntityId = legalEntityId,
            DocumentType = documentType,
            DocumentId = documentId,
            DocumentNumber = documentNumber.Trim().ToUpperInvariant(),
            FiscalYearLabel = fiscalYearLabel.Trim(),
            SellerPanSnapshot = sellerPanSnapshot.Trim(),
            IroSoftwarePermitRefSnapshot = iroSoftwarePermitRefSnapshot.Trim(),
            BuyerNameSnapshot = buyerNameSnapshot.Trim(),
            BuyerTaxNumberSnapshot = string.IsNullOrWhiteSpace(buyerTaxNumberSnapshot) ? null : buyerTaxNumberSnapshot.Trim(),
            Currency = string.IsNullOrWhiteSpace(currency) ? "NPR" : currency.Trim().ToUpperInvariant(),
            SubtotalAmount = decimal.Round(subtotalAmount, 4, MidpointRounding.AwayFromZero),
            TaxAmount = decimal.Round(taxAmount, 4, MidpointRounding.AwayFromZero),
            TotalAmount = decimal.Round(totalAmount, 4, MidpointRounding.AwayFromZero),
            PayloadHashSha256 = payloadHashSha256.Trim(),
            CanonicalPayloadJson = canonicalPayloadJson,
            Status = CbmsQueueStatus.QueuedPendingConnector,
            StatusReason = "Queued upon statutory document issuance (external connector deferred to MDM-5.2).",
            QueuedAtUtc = ts,
            QueuedByUserId = actorUserId,
            LastTransitionAtUtc = ts,
            LastTransitionByUserId = actorUserId
        };

        entry.AuditLogs.Add(CbmsStatutoryQueueAuditLog.Create(
            entry.Id, clientId, fromStatus: null, toStatus: CbmsQueueStatus.QueuedPendingConnector,
            action: "QueuedOnIssuance", reason: entry.StatusReason, actorUserId: actorUserId, occurredAtUtc: ts));

        return entry;
    }

    public CbmsStatutoryQueueAuditLog MarkReadyForDispatch(Guid actorUserId, string? notes = null, DateTime? nowUtc = null)
    {
        if (Status != CbmsQueueStatus.QueuedPendingConnector && Status != CbmsQueueStatus.OnHold)
        {
            throw new InvalidDomainStateException(
                $"Cannot mark CBMS queue entry '{DocumentNumber}' ReadyForDispatch from status '{Status}'.");
        }

        var prev = Status;
        var ts = nowUtc ?? DateTime.UtcNow;
        Status = CbmsQueueStatus.ReadyForDispatch;
        StatusReason = string.IsNullOrWhiteSpace(notes) ? "Readiness verified; awaiting MDM-5.2 external connector." : notes.Trim();
        LastTransitionAtUtc = ts;
        LastTransitionByUserId = actorUserId;

        var log = CbmsStatutoryQueueAuditLog.Create(
            Id, ClientId, prev, Status, "MarkedReadyForDispatch", StatusReason, actorUserId, ts);
        AuditLogs.Add(log);
        return log;
    }

    public CbmsStatutoryQueueAuditLog PlaceOnHold(Guid actorUserId, string reason, DateTime? nowUtc = null)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ValidationException(nameof(reason), "A reason is required to place a CBMS queue entry on hold.");
        }

        if (Status != CbmsQueueStatus.QueuedPendingConnector && Status != CbmsQueueStatus.ReadyForDispatch)
        {
            throw new InvalidDomainStateException(
                $"Cannot place CBMS queue entry '{DocumentNumber}' OnHold from status '{Status}'.");
        }

        var prev = Status;
        var ts = nowUtc ?? DateTime.UtcNow;
        Status = CbmsQueueStatus.OnHold;
        StatusReason = reason.Trim();
        LastTransitionAtUtc = ts;
        LastTransitionByUserId = actorUserId;

        var log = CbmsStatutoryQueueAuditLog.Create(
            Id, ClientId, prev, Status, "PlacedOnHold", StatusReason, actorUserId, ts);
        AuditLogs.Add(log);
        return log;
    }

    public CbmsStatutoryQueueAuditLog Cancel(Guid actorUserId, string reason, DateTime? nowUtc = null)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ValidationException(nameof(reason), "A reason is required to cancel a CBMS queue entry.");
        }

        if (Status == CbmsQueueStatus.Cancelled)
        {
            throw new InvalidDomainStateException(
                $"CBMS queue entry '{DocumentNumber}' is already Cancelled.");
        }

        var prev = Status;
        var ts = nowUtc ?? DateTime.UtcNow;
        Status = CbmsQueueStatus.Cancelled;
        StatusReason = reason.Trim();
        LastTransitionAtUtc = ts;
        LastTransitionByUserId = actorUserId;

        var log = CbmsStatutoryQueueAuditLog.Create(
            Id, ClientId, prev, Status, "Cancelled", StatusReason, actorUserId, ts);
        AuditLogs.Add(log);
        return log;
    }
}
