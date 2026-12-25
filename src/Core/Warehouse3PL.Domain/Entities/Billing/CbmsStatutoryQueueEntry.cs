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
    /// <summary>
    /// Explicitly modeled system actor used only when an internal automated workflow triggers
    /// queue registration without an interactive user context. Never substitutes ClientId.
    /// </summary>
    public static readonly Guid SystemBillingActorId = new("00000000-0000-0000-0000-00000000cb01");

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
    public decimal? SubtotalAmount { get; set; }
    public decimal? TaxAmount { get; set; }
    public decimal TotalAmount { get; set; }
    public bool IsTaxBreakdownResolved { get; set; } = true;
    public string TaxBreakdownStatus { get; set; } = "RESOLVED";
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
        decimal? subtotalAmount,
        decimal? taxAmount,
        decimal totalAmount,
        string payloadHashSha256,
        string canonicalPayloadJson,
        Guid actorUserId,
        DateTime? nowUtc = null,
        string? initialHoldReason = null,
        bool isTaxBreakdownResolved = true,
        string taxBreakdownStatus = "RESOLVED")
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
        if (string.IsNullOrWhiteSpace(taxBreakdownStatus)) throw new ValidationException(nameof(taxBreakdownStatus), "TaxBreakdownStatus is required.");
        if (actorUserId == Guid.Empty) throw new ValidationException(nameof(actorUserId), "ActorUserId is required.");
        if (actorUserId == clientId) throw new ValidationException(nameof(actorUserId), "ClientId cannot be substituted as ActorUserId.");

        if (isTaxBreakdownResolved && (!subtotalAmount.HasValue || !taxAmount.HasValue))
        {
            throw new ValidationException(nameof(subtotalAmount), "Resolved CBMS queue entries must provide both SubtotalAmount and TaxAmount.");
        }

        if (!isTaxBreakdownResolved && (subtotalAmount.HasValue || taxAmount.HasValue))
        {
            throw new ValidationException(nameof(subtotalAmount), "Unresolved CBMS queue entries must keep SubtotalAmount and TaxAmount null rather than substituting zero.");
        }

        var ts = nowUtc ?? DateTime.UtcNow;
        var hasInitialHold = !string.IsNullOrWhiteSpace(initialHoldReason);
        var initialStatus = hasInitialHold ? CbmsQueueStatus.OnHold : CbmsQueueStatus.QueuedPendingConnector;
        var statusReason = hasInitialHold
            ? initialHoldReason!.Trim()
            : "Queued upon statutory document issuance (external connector deferred to MDM-5.2).";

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
            SubtotalAmount = subtotalAmount.HasValue ? decimal.Round(subtotalAmount.Value, 4, MidpointRounding.AwayFromZero) : null,
            TaxAmount = taxAmount.HasValue ? decimal.Round(taxAmount.Value, 4, MidpointRounding.AwayFromZero) : null,
            TotalAmount = decimal.Round(totalAmount, 4, MidpointRounding.AwayFromZero),
            IsTaxBreakdownResolved = isTaxBreakdownResolved,
            TaxBreakdownStatus = taxBreakdownStatus.Trim(),
            PayloadHashSha256 = payloadHashSha256.Trim(),
            CanonicalPayloadJson = canonicalPayloadJson,
            Status = initialStatus,
            StatusReason = statusReason,
            QueuedAtUtc = ts,
            QueuedByUserId = actorUserId,
            LastTransitionAtUtc = ts,
            LastTransitionByUserId = actorUserId
        };

        entry.AuditLogs.Add(CbmsStatutoryQueueAuditLog.Create(
            entry.Id, clientId, fromStatus: null, toStatus: initialStatus,
            action: hasInitialHold ? "QueuedOnIssuanceOnHold" : "QueuedOnIssuance",
            reason: statusReason, actorUserId: actorUserId, occurredAtUtc: ts));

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

    public CbmsStatutoryQueueAuditLog RecoverToPending(Guid actorUserId, string reason, DateTime? nowUtc = null)
    {
        if (actorUserId == Guid.Empty || actorUserId == ClientId)
        {
            throw new ValidationException(nameof(actorUserId), "A valid ActorUserId (not ClientId) is required to recover a CBMS queue entry.");
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ValidationException(nameof(reason), "A reason is required to recover a cancelled CBMS queue entry.");
        }

        if (Status != CbmsQueueStatus.Cancelled)
        {
            throw new InvalidDomainStateException(
                $"Cannot recover CBMS queue entry '{DocumentNumber}' from status '{Status}'; only Cancelled entries can be recovered.");
        }

        var prev = Status;
        var ts = nowUtc ?? DateTime.UtcNow;
        Status = CbmsQueueStatus.QueuedPendingConnector;
        StatusReason = reason.Trim();
        LastTransitionAtUtc = ts;
        LastTransitionByUserId = actorUserId;

        var log = CbmsStatutoryQueueAuditLog.Create(
            Id, ClientId, prev, Status, "RecoveredToPending", StatusReason, actorUserId, ts);
        AuditLogs.Add(log);
        return log;
    }

    public CbmsStatutoryQueueAuditLog RecoverToOnHold(Guid actorUserId, string reason, DateTime? nowUtc = null)
    {
        if (actorUserId == Guid.Empty || actorUserId == ClientId)
        {
            throw new ValidationException(nameof(actorUserId), "A valid ActorUserId (not ClientId) is required to recover a CBMS queue entry.");
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            throw new ValidationException(nameof(reason), "A reason is required to recover a CBMS queue entry to OnHold.");
        }

        if (Status != CbmsQueueStatus.Cancelled && Status != CbmsQueueStatus.OnHold)
        {
            throw new InvalidDomainStateException(
                $"Cannot recover CBMS queue entry '{DocumentNumber}' to OnHold from status '{Status}'.");
        }

        var prev = Status;
        var ts = nowUtc ?? DateTime.UtcNow;
        Status = CbmsQueueStatus.OnHold;
        StatusReason = reason.Trim();
        LastTransitionAtUtc = ts;
        LastTransitionByUserId = actorUserId;

        var action = prev == CbmsQueueStatus.Cancelled ? "RecoveredToOnHold" : "RetainedOnHold";
        var log = CbmsStatutoryQueueAuditLog.Create(
            Id, ClientId, prev, Status, action, StatusReason, actorUserId, ts);
        AuditLogs.Add(log);
        return log;
    }
}
