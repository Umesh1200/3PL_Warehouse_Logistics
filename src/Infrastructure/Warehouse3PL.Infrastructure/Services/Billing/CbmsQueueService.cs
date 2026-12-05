using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Entities.Billing;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Infrastructure.Services.Billing;

/// <summary>
/// Evaluates conditional Nepal IRD CBMS statutory applicability &amp; readiness and manages
/// persistent statutory queue entries and validated lifecycle transitions prior to MDM-5.2 connector dispatch.
/// </summary>
public partial class CbmsQueueService : ICbmsQueueService
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ILogger<CbmsQueueService> _logger;
    private readonly IDateTimeProvider? _dateTimeProvider;

    public CbmsQueueService(
        IApplicationDbContext dbContext,
        ILogger<CbmsQueueService> logger,
        IDateTimeProvider? dateTimeProvider = null)
    {
        _dbContext = dbContext;
        _logger = logger;
        _dateTimeProvider = dateTimeProvider;
    }

    public async Task<CbmsReadinessEvaluationDto> EvaluateInvoiceReadinessAsync(
        Guid invoiceId,
        CancellationToken cancellationToken = default)
    {
        var invoice = await _dbContext.Invoices
            .AsNoTracking()
            .Include(i => i.Lines)
            .FirstOrDefaultAsync(i => i.Id == invoiceId, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(Invoice), invoiceId);

        var eval = await ValidateInvoiceReadinessCoreAsync(
            invoice,
            requireLockedSnapshot: invoice.Status != InvoiceStatus.Draft,
            cancellationToken);

        return new CbmsReadinessEvaluationDto(
            DocumentType: CbmsDocumentType.Invoice,
            DocumentId: invoice.Id,
            DocumentNumber: invoice.InvoiceNumber,
            IsCbmsMandated: eval.IsMandated,
            ReadinessStatus: !eval.IsMandated
                ? CbmsReadinessStatus.NotApplicable
                : (eval.AllMissing.Count == 0 ? CbmsReadinessStatus.Ready : CbmsReadinessStatus.Incomplete),
            LegalEntityId: invoice.LegalEntityId,
            SellerCountryCode: invoice.SellerCountryCode,
            SellerPan: invoice.SellerTaxRegistrationNumber,
            IroSoftwarePermitRef: eval.LegalEntity?.IroSoftwarePermitRef,
            FiscalYearLabel: eval.FiscalLabel,
            MissingRequirements: eval.AllMissing,
            SnapshotRequirementsMissing: eval.SnapshotMissing,
            ConnectorPrerequisitesMissing: eval.ConnectorMissing,
            IsTaxBreakdownResolved: true,
            TaxBreakdownStatus: "RESOLVED_INVOICE");
    }

    public async Task<CbmsReadinessEvaluationDto> EvaluateCreditNoteReadinessAsync(
        Guid creditNoteId,
        CancellationToken cancellationToken = default)
    {
        var creditNote = await _dbContext.CreditNotes
            .AsNoTracking()
            .Include(c => c.Lines)
            .Include(c => c.OriginalInvoice)
            .FirstOrDefaultAsync(c => c.Id == creditNoteId, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(CreditNote), creditNoteId);

        var orig = creditNote.OriginalInvoice
            ?? throw new EntityNotFoundException(nameof(Invoice), creditNote.OriginalInvoiceId);

        var eval = await ValidateCreditNoteReadinessCoreAsync(creditNote, orig, cancellationToken);

        return new CbmsReadinessEvaluationDto(
            DocumentType: CbmsDocumentType.CreditNote,
            DocumentId: creditNote.Id,
            DocumentNumber: creditNote.CreditNoteNumber,
            IsCbmsMandated: eval.IsMandated,
            ReadinessStatus: !eval.IsMandated
                ? CbmsReadinessStatus.NotApplicable
                : (eval.AllMissing.Count == 0 ? CbmsReadinessStatus.Ready : CbmsReadinessStatus.Incomplete),
            LegalEntityId: creditNote.LegalEntityId ?? orig.LegalEntityId,
            SellerCountryCode: orig.SellerCountryCode,
            SellerPan: orig.SellerTaxRegistrationNumber,
            IroSoftwarePermitRef: eval.LegalEntity?.IroSoftwarePermitRef,
            FiscalYearLabel: eval.FiscalLabel,
            MissingRequirements: eval.AllMissing,
            SnapshotRequirementsMissing: eval.SnapshotMissing,
            ConnectorPrerequisitesMissing: eval.ConnectorMissing,
            IsTaxBreakdownResolved: eval.TaxBreakdown.IsResolved,
            TaxBreakdownStatus: eval.TaxBreakdown.Status);
    }

    public async Task<CbmsQueueEntryDto?> EnsureQueuedForIssuedInvoiceAsync(
        Invoice invoice,
        Guid actorUserId,
        CancellationToken cancellationToken = default)
    {
        ValidateActorUserId(actorUserId, invoice.ClientId);
        EnsureActiveRelationalTransaction();

        if (invoice.Status == InvoiceStatus.Draft || invoice.Status == InvoiceStatus.Voided)
        {
            throw new InvalidDomainStateException(
                $"Cannot queue CBMS entry for Invoice '{invoice.InvoiceNumber}' in '{invoice.Status}' status.");
        }

        var eval = await ValidateInvoiceReadinessCoreAsync(invoice, requireLockedSnapshot: true, cancellationToken);
        if (!eval.IsMandated)
        {
            return null;
        }

        if (eval.AllMissing.Count > 0)
        {
            throw new DomainException(
                $"Invoice '{invoice.InvoiceNumber}' is CBMS-mandated but failed statutory readiness: {string.Join("; ", eval.AllMissing)}",
                "CBMS_READINESS_INCOMPLETE");
        }

        var existing = await FindExistingQueueEntryAsync(CbmsDocumentType.Invoice, invoice.Id, cancellationToken);
        if (existing != null)
        {
            return MapToDto(existing, includePayloadAndLogs: true);
        }

        var payloadObj = new
        {
            documentType = "INVOICE",
            documentNumber = invoice.InvoiceNumber,
            fiscalYearLabel = eval.FiscalLabel!,
            invoiceDate = invoice.InvoiceDate.ToString("yyyy-MM-dd"),
            seller = new
            {
                legalEntityId = invoice.LegalEntityId!.Value,
                legalCode = invoice.SellerLegalCode,
                legalName = invoice.SellerLegalName,
                countryCode = invoice.SellerCountryCode,
                taxIdentifierType = invoice.SellerTaxIdentifierType?.ToString(),
                panOrVat = invoice.SellerTaxRegistrationNumber,
                address = invoice.SellerAddressSnapshot,
                iroSoftwarePermitRef = eval.LegalEntity!.IroSoftwarePermitRef
            },
            buyer = new
            {
                clientId = invoice.ClientId,
                legalName = invoice.BuyerLegalNameSnapshot,
                taxIdentifierType = invoice.BuyerTaxIdentifierType?.ToString(),
                taxNumber = invoice.BuyerTaxRegistrationNumber,
                address = invoice.BuyerAddressSnapshot,
                exemptionStatus = invoice.BuyerExemptionStatus?.ToString()
            },
            amounts = new
            {
                currency = invoice.Currency,
                subtotal = invoice.SubtotalAmount,
                taxRate = invoice.TaxRate,
                taxAmount = invoice.TaxAmount,
                totalAmount = invoice.TotalAmount,
                taxBreakdownStatus = "RESOLVED_INVOICE"
            },
            lines = invoice.Lines.OrderBy(l => l.LineNumber).Select(l => new
            {
                l.LineNumber,
                category = l.ChargeCategory.ToString(),
                l.Description,
                l.Quantity,
                l.UnitOfMeasure,
                l.UnitPrice,
                l.TotalAmount
            }).ToList()
        };

        var canonicalJson = JsonSerializer.Serialize(payloadObj);
        var hashHex = ComputeSha256Hex(canonicalJson);
        var nowUtc = _dateTimeProvider?.UtcNow ?? DateTime.UtcNow;

        var entry = CbmsStatutoryQueueEntry.Create(
            clientId: invoice.ClientId,
            facilityId: invoice.FacilityId,
            legalEntityId: invoice.LegalEntityId!.Value,
            documentType: CbmsDocumentType.Invoice,
            documentId: invoice.Id,
            documentNumber: invoice.InvoiceNumber,
            fiscalYearLabel: eval.FiscalLabel!,
            sellerPanSnapshot: invoice.SellerTaxRegistrationNumber!,
            iroSoftwarePermitRefSnapshot: eval.LegalEntity!.IroSoftwarePermitRef!,
            buyerNameSnapshot: invoice.BuyerLegalNameSnapshot!,
            buyerTaxNumberSnapshot: invoice.BuyerTaxRegistrationNumber,
            currency: invoice.Currency,
            subtotalAmount: invoice.SubtotalAmount,
            taxAmount: invoice.TaxAmount,
            totalAmount: invoice.TotalAmount,
            payloadHashSha256: hashHex,
            canonicalPayloadJson: canonicalJson,
            actorUserId: actorUserId,
            nowUtc: nowUtc,
            isTaxBreakdownResolved: true,
            taxBreakdownStatus: "RESOLVED_INVOICE");

        await _dbContext.CbmsStatutoryQueueEntries.AddAsync(entry, cancellationToken);
        _logger.LogInformation("Queued CBMS-mandated Invoice '{InvoiceNumber}' for statutory tracking (QueueId={QueueId}).", invoice.InvoiceNumber, entry.Id);
        return MapToDto(entry, includePayloadAndLogs: true);
    }

    public async Task<CbmsQueueEntryDto?> EnsureQueuedForIssuedCreditNoteAsync(
        CreditNote creditNote,
        Invoice originalInvoice,
        Guid actorUserId,
        CancellationToken cancellationToken = default)
    {
        ValidateActorUserId(actorUserId, creditNote.ClientId);
        EnsureActiveRelationalTransaction();

        if (creditNote.Status == CreditNoteStatus.Draft || creditNote.Status == CreditNoteStatus.Voided)
        {
            throw new InvalidDomainStateException(
                $"Cannot queue CBMS entry for CreditNote '{creditNote.CreditNoteNumber}' in '{creditNote.Status}' status.");
        }

        var eval = await ValidateCreditNoteReadinessCoreAsync(creditNote, originalInvoice, cancellationToken);
        if (!eval.IsMandated)
        {
            return null;
        }

        if (eval.StructuralMissing.Count > 0)
        {
            throw new DomainException(
                $"Credit note '{creditNote.CreditNoteNumber}' is CBMS-mandated but failed statutory readiness: {string.Join("; ", eval.StructuralMissing)}",
                "CBMS_READINESS_INCOMPLETE");
        }

        var existing = await FindExistingQueueEntryAsync(CbmsDocumentType.CreditNote, creditNote.Id, cancellationToken);
        if (existing != null)
        {
            return MapToDto(existing, includePayloadAndLogs: true);
        }

        var leId = (creditNote.LegalEntityId ?? originalInvoice.LegalEntityId)!.Value;
        var tax = eval.TaxBreakdown;
        var payloadObj = new
        {
            documentType = "CREDIT_NOTE",
            documentNumber = creditNote.CreditNoteNumber,
            originalInvoiceNumber = originalInvoice.InvoiceNumber,
            originalInvoiceId = originalInvoice.Id,
            fiscalYearLabel = eval.FiscalLabel!,
            issueDate = creditNote.IssueDate.ToString("yyyy-MM-dd"),
            reason = creditNote.Reason,
            seller = new
            {
                legalEntityId = leId,
                legalCode = originalInvoice.SellerLegalCode,
                legalName = originalInvoice.SellerLegalName,
                countryCode = originalInvoice.SellerCountryCode,
                taxIdentifierType = originalInvoice.SellerTaxIdentifierType?.ToString(),
                panOrVat = originalInvoice.SellerTaxRegistrationNumber,
                address = originalInvoice.SellerAddressSnapshot,
                iroSoftwarePermitRef = eval.LegalEntity!.IroSoftwarePermitRef
            },
            buyer = new
            {
                clientId = creditNote.ClientId,
                legalName = originalInvoice.BuyerLegalNameSnapshot,
                taxIdentifierType = originalInvoice.BuyerTaxIdentifierType?.ToString(),
                taxNumber = originalInvoice.BuyerTaxRegistrationNumber,
                address = originalInvoice.BuyerAddressSnapshot
            },
            amounts = new
            {
                currency = creditNote.Currency,
                subtotal = tax.SubtotalAmount,
                taxRate = originalInvoice.TaxRate,
                taxAmount = tax.TaxAmount,
                totalAmount = creditNote.TotalAmount,
                taxBreakdownStatus = tax.Status
            },
            lines = creditNote.Lines.OrderBy(l => l.LineNumber).Select(l => new
            {
                l.LineNumber,
                l.Description,
                l.Quantity,
                l.UnitPrice,
                l.TotalAmount,
                l.OriginalInvoiceLineId
            }).ToList()
        };

        var canonicalJson = JsonSerializer.Serialize(payloadObj);
        var hashHex = ComputeSha256Hex(canonicalJson);
        var nowUtc = _dateTimeProvider?.UtcNow ?? DateTime.UtcNow;

        var initialHoldReason = tax.IsResolved
            ? null
            : "Statutory tax breakdown is unresolved for partial credit note against taxable original invoice; dispatch readiness blocked until resolved.";

        var entry = CbmsStatutoryQueueEntry.Create(
            clientId: creditNote.ClientId,
            facilityId: originalInvoice.FacilityId,
            legalEntityId: leId,
            documentType: CbmsDocumentType.CreditNote,
            documentId: creditNote.Id,
            documentNumber: creditNote.CreditNoteNumber,
            fiscalYearLabel: eval.FiscalLabel!,
            sellerPanSnapshot: originalInvoice.SellerTaxRegistrationNumber!,
            iroSoftwarePermitRefSnapshot: eval.LegalEntity!.IroSoftwarePermitRef!,
            buyerNameSnapshot: originalInvoice.BuyerLegalNameSnapshot!,
            buyerTaxNumberSnapshot: originalInvoice.BuyerTaxRegistrationNumber,
            currency: creditNote.Currency,
            subtotalAmount: tax.SubtotalAmount,
            taxAmount: tax.TaxAmount,
            totalAmount: creditNote.TotalAmount,
            payloadHashSha256: hashHex,
            canonicalPayloadJson: canonicalJson,
            actorUserId: actorUserId,
            nowUtc: nowUtc,
            initialHoldReason: initialHoldReason,
            isTaxBreakdownResolved: tax.IsResolved,
            taxBreakdownStatus: tax.Status);

        await _dbContext.CbmsStatutoryQueueEntries.AddAsync(entry, cancellationToken);
        _logger.LogInformation(
            "Queued CBMS-mandated CreditNote '{CreditNoteNumber}' for statutory tracking (QueueId={QueueId}, Status={Status}, TaxBreakdownStatus={TaxStatus}).",
            creditNote.CreditNoteNumber, entry.Id, entry.Status, tax.Status);
        return MapToDto(entry, includePayloadAndLogs: true);
    }

    public async Task<IReadOnlyList<CbmsQueueEntryDto>> GetQueueEntriesAsync(
        Guid clientId,
        Guid? facilityId = null,
        CbmsDocumentType? documentType = null,
        CbmsQueueStatus? status = null,
        int page = 1,
        int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        var query = _dbContext.CbmsStatutoryQueueEntries
            .AsNoTracking()
            .Where(e => e.ClientId == clientId);

        if (facilityId.HasValue)
        {
            query = query.Where(e => e.FacilityId == facilityId.Value);
        }
        if (documentType.HasValue)
        {
            query = query.Where(e => e.DocumentType == documentType.Value);
        }
        if (status.HasValue)
        {
            query = query.Where(e => e.Status == status.Value);
        }

        var items = await query
            .OrderByDescending(e => e.QueuedAtUtc)
            .ThenByDescending(e => e.CreatedAt)
            .Skip((Math.Max(1, page) - 1) * Math.Clamp(pageSize, 1, 200))
            .Take(Math.Clamp(pageSize, 1, 200))
            .ToListAsync(cancellationToken);

        return items.Select(e => MapToDto(e, includePayloadAndLogs: false)).ToList();
    }

    public async Task<CbmsQueueEntryDto?> GetQueueEntryByIdAsync(
        Guid queueEntryId,
        CancellationToken cancellationToken = default)
    {
        var entry = await _dbContext.CbmsStatutoryQueueEntries
            .AsNoTracking()
            .Include(e => e.AuditLogs)
            .FirstOrDefaultAsync(e => e.Id == queueEntryId, cancellationToken);

        return entry == null ? null : MapToDto(entry, includePayloadAndLogs: true);
    }

    public async Task<CbmsQueueEntryDto> MarkReadyForDispatchAsync(
        Guid queueEntryId,
        Guid actorUserId,
        string? notes = null,
        CancellationToken cancellationToken = default)
    {
        var docRef = await GetDocumentRefForQueueEntryAsync(queueEntryId, cancellationToken);

        return await _dbContext.ExecuteWithFinancialLocksAsync(
            invoiceIds: docRef.DocumentType == CbmsDocumentType.Invoice ? new[] { docRef.DocumentId } : null,
            creditNoteIds: docRef.DocumentType == CbmsDocumentType.CreditNote ? new[] { docRef.DocumentId } : null,
            cbmsQueueEntryIds: new[] { queueEntryId },
            cancellationToken: cancellationToken,
            action: async () =>
            {
                var entry = await _dbContext.CbmsStatutoryQueueEntries
                    .Include(e => e.AuditLogs)
                    .FirstOrDefaultAsync(e => e.Id == queueEntryId, cancellationToken)
                    ?? throw new EntityNotFoundException(nameof(CbmsStatutoryQueueEntry), queueEntryId);

                await _dbContext.ReloadTrackedEntityIfUnchangedAsync(entry, cancellationToken);
                ValidateActorUserId(actorUserId, entry.ClientId);

                await EnsureUnderlyingDocumentActiveAndReadyAsync(entry, cancellationToken);

                var nowUtc = _dateTimeProvider?.UtcNow ?? DateTime.UtcNow;
                var log = entry.MarkReadyForDispatch(actorUserId, notes, nowUtc);
                await _dbContext.CbmsStatutoryQueueAuditLogs.AddAsync(log, cancellationToken);
                await _dbContext.SaveChangesAsync(cancellationToken);

                return MapToDto(entry, includePayloadAndLogs: true);
            });
    }

    public async Task<CbmsQueueEntryDto> PlaceOnHoldAsync(
        Guid queueEntryId,
        Guid actorUserId,
        string reason,
        CancellationToken cancellationToken = default)
    {
        var docRef = await GetDocumentRefForQueueEntryAsync(queueEntryId, cancellationToken);

        return await _dbContext.ExecuteWithFinancialLocksAsync(
            invoiceIds: docRef.DocumentType == CbmsDocumentType.Invoice ? new[] { docRef.DocumentId } : null,
            creditNoteIds: docRef.DocumentType == CbmsDocumentType.CreditNote ? new[] { docRef.DocumentId } : null,
            cbmsQueueEntryIds: new[] { queueEntryId },
            cancellationToken: cancellationToken,
            action: async () =>
            {
                var entry = await _dbContext.CbmsStatutoryQueueEntries
                    .Include(e => e.AuditLogs)
                    .FirstOrDefaultAsync(e => e.Id == queueEntryId, cancellationToken)
                    ?? throw new EntityNotFoundException(nameof(CbmsStatutoryQueueEntry), queueEntryId);

                await _dbContext.ReloadTrackedEntityIfUnchangedAsync(entry, cancellationToken);
                ValidateActorUserId(actorUserId, entry.ClientId);
                await EnsureUnderlyingDocumentNotDraftOrVoidedAsync(entry, cancellationToken);

                var nowUtc = _dateTimeProvider?.UtcNow ?? DateTime.UtcNow;
                var log = entry.PlaceOnHold(actorUserId, reason, nowUtc);
                await _dbContext.CbmsStatutoryQueueAuditLogs.AddAsync(log, cancellationToken);
                await _dbContext.SaveChangesAsync(cancellationToken);

                return MapToDto(entry, includePayloadAndLogs: true);
            });
    }

    public async Task<CbmsQueueEntryDto> CancelQueueEntryAsync(
        Guid queueEntryId,
        Guid actorUserId,
        string reason,
        CancellationToken cancellationToken = default)
    {
        var docRef = await GetDocumentRefForQueueEntryAsync(queueEntryId, cancellationToken);

        return await _dbContext.ExecuteWithFinancialLocksAsync(
            invoiceIds: docRef.DocumentType == CbmsDocumentType.Invoice ? new[] { docRef.DocumentId } : null,
            creditNoteIds: docRef.DocumentType == CbmsDocumentType.CreditNote ? new[] { docRef.DocumentId } : null,
            cbmsQueueEntryIds: new[] { queueEntryId },
            cancellationToken: cancellationToken,
            action: async () =>
            {
                var entry = await _dbContext.CbmsStatutoryQueueEntries
                    .Include(e => e.AuditLogs)
                    .FirstOrDefaultAsync(e => e.Id == queueEntryId, cancellationToken)
                    ?? throw new EntityNotFoundException(nameof(CbmsStatutoryQueueEntry), queueEntryId);

                await _dbContext.ReloadTrackedEntityIfUnchangedAsync(entry, cancellationToken);
                ValidateActorUserId(actorUserId, entry.ClientId);

                var canCancel = await CanCancelQueueEntryAsync(entry, cancellationToken);
                if (!canCancel)
                {
                    throw new DomainException(
                        $"Cannot cancel CBMS queue entry '{entry.DocumentNumber}' while the underlying document remains issued and CBMS-mandated. Use PlaceOnHold instead.",
                        "CBMS_MANDATORY_CANCELLATION_FORBIDDEN");
                }

                var nowUtc = _dateTimeProvider?.UtcNow ?? DateTime.UtcNow;
                var log = entry.Cancel(actorUserId, reason, nowUtc);
                await _dbContext.CbmsStatutoryQueueAuditLogs.AddAsync(log, cancellationToken);
                await _dbContext.SaveChangesAsync(cancellationToken);

                return MapToDto(entry, includePayloadAndLogs: true);
            });
    }

    public async Task<CbmsQueueEntryDto> RecoverQueueEntryAsync(
        Guid queueEntryId,
        Guid actorUserId,
        string reason,
        CancellationToken cancellationToken = default)
    {
        var docRef = await GetDocumentRefForQueueEntryAsync(queueEntryId, cancellationToken);

        return await _dbContext.ExecuteWithFinancialLocksAsync(
            invoiceIds: docRef.DocumentType == CbmsDocumentType.Invoice ? new[] { docRef.DocumentId } : null,
            creditNoteIds: docRef.DocumentType == CbmsDocumentType.CreditNote ? new[] { docRef.DocumentId } : null,
            cbmsQueueEntryIds: new[] { queueEntryId },
            cancellationToken: cancellationToken,
            action: async () =>
            {
                var entry = await _dbContext.CbmsStatutoryQueueEntries
                    .Include(e => e.AuditLogs)
                    .FirstOrDefaultAsync(e => e.Id == queueEntryId, cancellationToken)
                    ?? throw new EntityNotFoundException(nameof(CbmsStatutoryQueueEntry), queueEntryId);

                await _dbContext.ReloadTrackedEntityIfUnchangedAsync(entry, cancellationToken);
                ValidateActorUserId(actorUserId, entry.ClientId);

                if (entry.Status != CbmsQueueStatus.Cancelled && entry.Status != CbmsQueueStatus.OnHold)
                {
                    throw new InvalidDomainStateException(
                        $"Cannot recover CBMS queue entry '{entry.DocumentNumber}' from status '{entry.Status}'; only Cancelled or OnHold entries can be recovered.");
                }

                await RecoverOrReconcileExistingEntryAsync(entry, actorUserId, reason, cancellationToken);
                await _dbContext.SaveChangesAsync(cancellationToken);

                return MapToDto(entry, includePayloadAndLogs: true);
            });
    }

    public async Task<CbmsQueueEntryDto?> ReconcileIssuedInvoiceAsync(
        Guid invoiceId,
        Guid actorUserId,
        CancellationToken cancellationToken = default)
    {
        var existingId = await _dbContext.CbmsStatutoryQueueEntries.AsNoTracking()
            .Where(e => e.DocumentType == CbmsDocumentType.Invoice && e.DocumentId == invoiceId)
            .Select(e => (Guid?)e.Id)
            .FirstOrDefaultAsync(cancellationToken);

        return await _dbContext.ExecuteWithFinancialLocksAsync(
            invoiceIds: new[] { invoiceId },
            cbmsQueueEntryIds: existingId.HasValue ? new[] { existingId.Value } : null,
            cancellationToken: cancellationToken,
            action: async () =>
            {
                var invoice = await _dbContext.Invoices
                    .Include(i => i.Lines)
                    .FirstOrDefaultAsync(i => i.Id == invoiceId, cancellationToken)
                    ?? throw new EntityNotFoundException(nameof(Invoice), invoiceId);

                await _dbContext.ReloadTrackedEntityIfUnchangedAsync(invoice, cancellationToken);
                ValidateActorUserId(actorUserId, invoice.ClientId);

                if (invoice.Status == InvoiceStatus.Draft || invoice.Status == InvoiceStatus.Voided)
                {
                    throw new InvalidDomainStateException(
                        $"Cannot reconcile CBMS queue for Invoice '{invoice.InvoiceNumber}' in '{invoice.Status}' status.");
                }

                if (invoice.IsLegacyPreMdm32 || invoice.IsCbmsMandatedSnapshot != true)
                {
                    return null;
                }

                var existing = await FindExistingQueueEntryAsync(CbmsDocumentType.Invoice, invoice.Id, cancellationToken);
                if (existing != null)
                {
                    await _dbContext.ReloadTrackedEntityIfUnchangedAsync(existing, cancellationToken);
                    await RecoverOrReconcileExistingInvoiceEntryAsync(existing, invoice, actorUserId, "Reconciled via historical issued invoice reconciliation.", cancellationToken);
                    await _dbContext.SaveChangesAsync(cancellationToken);
                    return MapToDto(existing, includePayloadAndLogs: true);
                }

                var result = await EnsureQueuedForIssuedInvoiceAsync(invoice, actorUserId, cancellationToken);
                await _dbContext.SaveChangesAsync(cancellationToken);
                return result;
            });
    }

    public async Task<CbmsQueueEntryDto?> ReconcileIssuedCreditNoteAsync(
        Guid creditNoteId,
        Guid actorUserId,
        CancellationToken cancellationToken = default)
    {
        var existingId = await _dbContext.CbmsStatutoryQueueEntries.AsNoTracking()
            .Where(e => e.DocumentType == CbmsDocumentType.CreditNote && e.DocumentId == creditNoteId)
            .Select(e => (Guid?)e.Id)
            .FirstOrDefaultAsync(cancellationToken);

        return await _dbContext.ExecuteWithFinancialLocksAsync(
            creditNoteIds: new[] { creditNoteId },
            cbmsQueueEntryIds: existingId.HasValue ? new[] { existingId.Value } : null,
            cancellationToken: cancellationToken,
            action: async () =>
            {
                var creditNote = await _dbContext.CreditNotes
                    .Include(c => c.Lines)
                    .Include(c => c.OriginalInvoice)
                    .FirstOrDefaultAsync(c => c.Id == creditNoteId, cancellationToken)
                    ?? throw new EntityNotFoundException(nameof(CreditNote), creditNoteId);

                await _dbContext.ReloadTrackedEntityIfUnchangedAsync(creditNote, cancellationToken);
                ValidateActorUserId(actorUserId, creditNote.ClientId);

                if (creditNote.Status == CreditNoteStatus.Draft || creditNote.Status == CreditNoteStatus.Voided)
                {
                    throw new InvalidDomainStateException(
                        $"Cannot reconcile CBMS queue for CreditNote '{creditNote.CreditNoteNumber}' in '{creditNote.Status}' status.");
                }

                var orig = creditNote.OriginalInvoice
                    ?? throw new EntityNotFoundException(nameof(Invoice), creditNote.OriginalInvoiceId);

                if (orig.IsLegacyPreMdm32 || orig.IsCbmsMandatedSnapshot != true)
                {
                    return null;
                }

                var existing = await FindExistingQueueEntryAsync(CbmsDocumentType.CreditNote, creditNote.Id, cancellationToken);
                if (existing != null)
                {
                    await _dbContext.ReloadTrackedEntityIfUnchangedAsync(existing, cancellationToken);
                    await RecoverOrReconcileExistingCreditNoteEntryAsync(existing, creditNote, orig, actorUserId, "Reconciled via historical issued credit note reconciliation.", cancellationToken);
                    await _dbContext.SaveChangesAsync(cancellationToken);
                    return MapToDto(existing, includePayloadAndLogs: true);
                }

                var result = await EnsureQueuedForIssuedCreditNoteAsync(creditNote, orig, actorUserId, cancellationToken);
                await _dbContext.SaveChangesAsync(cancellationToken);
                return result;
            });
    }

    public async Task CancelQueueForVoidedDocumentAsync(
        CbmsDocumentType documentType,
        Guid documentId,
        Guid actorUserId,
        string reason,
        CancellationToken cancellationToken = default)
    {
        EnsureActiveRelationalTransaction();

        var entry = await FindExistingQueueEntryAsync(documentType, documentId, cancellationToken);
        if (entry == null)
        {
            return;
        }

        await _dbContext.ReloadTrackedEntityIfUnchangedAsync(entry, cancellationToken);
        ValidateActorUserId(actorUserId, entry.ClientId);

        if (entry.Status == CbmsQueueStatus.ReadyForDispatch)
        {
            throw new DomainException(
                $"Issued CBMS-mandated document '{entry.DocumentNumber}' has already been marked ReadyForDispatch and cannot be voided.",
                "CBMS_DOCUMENT_READY_FOR_DISPATCH_IMMUTABLE");
        }

        if (entry.Status == CbmsQueueStatus.Cancelled)
        {
            return;
        }

        var nowUtc = _dateTimeProvider?.UtcNow ?? DateTime.UtcNow;
        var log = entry.Cancel(actorUserId, reason, nowUtc);
        await _dbContext.CbmsStatutoryQueueAuditLogs.AddAsync(log, cancellationToken);
    }

    private async Task<(CbmsDocumentType DocumentType, Guid DocumentId)> GetDocumentRefForQueueEntryAsync(
        Guid queueEntryId,
        CancellationToken cancellationToken)
    {
        var header = await _dbContext.CbmsStatutoryQueueEntries.AsNoTracking()
            .Where(e => e.Id == queueEntryId)
            .Select(e => new { e.DocumentType, e.DocumentId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(CbmsStatutoryQueueEntry), queueEntryId);

        return (header.DocumentType, header.DocumentId);
    }

    private async Task<CbmsStatutoryQueueEntry?> FindExistingQueueEntryAsync(
        CbmsDocumentType documentType,
        Guid documentId,
        CancellationToken cancellationToken) =>
        _dbContext.CbmsStatutoryQueueEntries.Local
            .FirstOrDefault(e => e.DocumentType == documentType && e.DocumentId == documentId)
        ?? await _dbContext.CbmsStatutoryQueueEntries
            .Include(e => e.AuditLogs)
            .FirstOrDefaultAsync(e => e.DocumentType == documentType && e.DocumentId == documentId, cancellationToken);

    private void EnsureActiveRelationalTransaction()
    {
        if (_dbContext.IsRelationalDatabase && !_dbContext.HasActiveTransaction)
        {
            throw new InvalidDomainStateException(
                "CBMS statutory queue registration and void synchronization must execute inside an active financial database transaction.");
        }
    }

    private static void ValidateActorUserId(Guid actorUserId, Guid clientId)
    {
        if (actorUserId == Guid.Empty)
        {
            throw new ValidationException(nameof(actorUserId), "ActorUserId is required.");
        }
        if (actorUserId == clientId)
        {
            throw new ValidationException(nameof(actorUserId), "ClientId cannot be substituted as ActorUserId.");
        }
    }

    private async Task EnsureUnderlyingDocumentNotDraftOrVoidedAsync(
        CbmsStatutoryQueueEntry entry,
        CancellationToken cancellationToken)
    {
        if (entry.DocumentType == CbmsDocumentType.Invoice)
        {
            var inv = await _dbContext.Invoices
                .FirstOrDefaultAsync(i => i.Id == entry.DocumentId, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(Invoice), entry.DocumentId);
            await _dbContext.ReloadTrackedEntityIfUnchangedAsync(inv, cancellationToken);

            if (inv.Status == InvoiceStatus.Draft || inv.Status == InvoiceStatus.Voided)
            {
                throw new InvalidDomainStateException(
                    $"Cannot transition CBMS queue entry '{entry.DocumentNumber}' because underlying Invoice is '{inv.Status}'.");
            }
        }
        else
        {
            var cn = await _dbContext.CreditNotes
                .FirstOrDefaultAsync(c => c.Id == entry.DocumentId, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(CreditNote), entry.DocumentId);
            await _dbContext.ReloadTrackedEntityIfUnchangedAsync(cn, cancellationToken);

            if (cn.Status == CreditNoteStatus.Draft || cn.Status == CreditNoteStatus.Voided)
            {
                throw new InvalidDomainStateException(
                    $"Cannot transition CBMS queue entry '{entry.DocumentNumber}' because underlying CreditNote is '{cn.Status}'.");
            }
        }
    }

    private async Task EnsureUnderlyingDocumentActiveAndReadyAsync(
        CbmsStatutoryQueueEntry entry,
        CancellationToken cancellationToken)
    {
        if (entry.DocumentType == CbmsDocumentType.Invoice)
        {
            var inv = await _dbContext.Invoices
                .Include(i => i.Lines)
                .FirstOrDefaultAsync(i => i.Id == entry.DocumentId, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(Invoice), entry.DocumentId);
            await _dbContext.ReloadTrackedEntityIfUnchangedAsync(inv, cancellationToken);

            if (inv.Status == InvoiceStatus.Draft || inv.Status == InvoiceStatus.Voided)
            {
                throw new InvalidDomainStateException(
                    $"Cannot mark CBMS queue entry '{entry.DocumentNumber}' ReadyForDispatch because underlying Invoice is '{inv.Status}'.");
            }

            var eval = await ValidateInvoiceReadinessCoreAsync(inv, requireLockedSnapshot: true, cancellationToken);
            if (!eval.IsMandated || eval.AllMissing.Count > 0)
            {
                throw new DomainException(
                    $"CBMS queue entry '{entry.DocumentNumber}' is not ready for dispatch: {string.Join("; ", eval.AllMissing)}",
                    "CBMS_READINESS_INCOMPLETE");
            }
        }
        else
        {
            var cn = await _dbContext.CreditNotes
                .Include(c => c.Lines)
                .Include(c => c.OriginalInvoice)
                .FirstOrDefaultAsync(c => c.Id == entry.DocumentId, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(CreditNote), entry.DocumentId);
            await _dbContext.ReloadTrackedEntityIfUnchangedAsync(cn, cancellationToken);

            if (cn.Status == CreditNoteStatus.Draft || cn.Status == CreditNoteStatus.Voided)
            {
                throw new InvalidDomainStateException(
                    $"Cannot mark CBMS queue entry '{entry.DocumentNumber}' ReadyForDispatch because underlying CreditNote is '{cn.Status}'.");
            }

            var orig = cn.OriginalInvoice
                ?? throw new EntityNotFoundException(nameof(Invoice), cn.OriginalInvoiceId);
            var eval = await ValidateCreditNoteReadinessCoreAsync(cn, orig, cancellationToken);
            if (!eval.IsMandated || eval.AllMissing.Count > 0)
            {
                throw new DomainException(
                    $"CBMS queue entry '{entry.DocumentNumber}' is not ready for dispatch: {string.Join("; ", eval.AllMissing)}",
                    "CBMS_READINESS_INCOMPLETE");
            }
        }
    }

    private async Task<bool> CanCancelQueueEntryAsync(
        CbmsStatutoryQueueEntry entry,
        CancellationToken cancellationToken)
    {
        bool isVoided;
        bool isMandatedSnapshot;

        if (entry.DocumentType == CbmsDocumentType.Invoice)
        {
            var inv = await _dbContext.Invoices
                .FirstOrDefaultAsync(i => i.Id == entry.DocumentId, cancellationToken);
            if (inv == null) return true;
            await _dbContext.ReloadTrackedEntityIfUnchangedAsync(inv, cancellationToken);
            isVoided = inv.Status == InvoiceStatus.Voided;
            isMandatedSnapshot = !inv.IsLegacyPreMdm32 && inv.IsCbmsMandatedSnapshot == true;
        }
        else
        {
            var cn = await _dbContext.CreditNotes
                .Include(c => c.OriginalInvoice)
                .FirstOrDefaultAsync(c => c.Id == entry.DocumentId, cancellationToken);
            if (cn == null) return true;
            await _dbContext.ReloadTrackedEntityIfUnchangedAsync(cn, cancellationToken);
            isVoided = cn.Status == CreditNoteStatus.Voided;
            isMandatedSnapshot = cn.OriginalInvoice != null &&
                !cn.OriginalInvoice.IsLegacyPreMdm32 &&
                cn.OriginalInvoice.IsCbmsMandatedSnapshot == true;
        }

        if (isVoided || !isMandatedSnapshot)
        {
            return true;
        }

        // C01: An issued document whose immutable snapshot establishes a mandatory CBMS obligation
        // must never become eligible for cancellation merely because its LegalEntity is inactive,
        // missing, or no longer CBMS-mandated.
        return false;
    }

    private async Task RecoverOrReconcileExistingEntryAsync(
        CbmsStatutoryQueueEntry entry,
        Guid actorUserId,
        string reason,
        CancellationToken cancellationToken)
    {
        if (entry.DocumentType == CbmsDocumentType.Invoice)
        {
            var inv = await _dbContext.Invoices
                .Include(i => i.Lines)
                .FirstOrDefaultAsync(i => i.Id == entry.DocumentId, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(Invoice), entry.DocumentId);
            await _dbContext.ReloadTrackedEntityIfUnchangedAsync(inv, cancellationToken);
            await RecoverOrReconcileExistingInvoiceEntryAsync(entry, inv, actorUserId, reason, cancellationToken);
        }
        else
        {
            var cn = await _dbContext.CreditNotes
                .Include(c => c.Lines)
                .Include(c => c.OriginalInvoice)
                .FirstOrDefaultAsync(c => c.Id == entry.DocumentId, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(CreditNote), entry.DocumentId);
            await _dbContext.ReloadTrackedEntityIfUnchangedAsync(cn, cancellationToken);
            var orig = cn.OriginalInvoice
                ?? throw new EntityNotFoundException(nameof(Invoice), cn.OriginalInvoiceId);
            await RecoverOrReconcileExistingCreditNoteEntryAsync(entry, cn, orig, actorUserId, reason, cancellationToken);
        }
    }

    private async Task RecoverOrReconcileExistingInvoiceEntryAsync(
        CbmsStatutoryQueueEntry entry,
        Invoice invoice,
        Guid actorUserId,
        string reason,
        CancellationToken cancellationToken)
    {
        if (invoice.Status == InvoiceStatus.Draft || invoice.Status == InvoiceStatus.Voided)
        {
            throw new InvalidDomainStateException(
                $"Cannot recover or reconcile CBMS queue entry '{entry.DocumentNumber}' because underlying Invoice is '{invoice.Status}'.");
        }

        if (invoice.IsLegacyPreMdm32 || invoice.IsCbmsMandatedSnapshot != true)
        {
            throw new InvalidDomainStateException(
                $"Cannot recover or reconcile CBMS queue entry '{entry.DocumentNumber}' because underlying Invoice is not CBMS-mandated.");
        }

        var eval = await ValidateInvoiceReadinessCoreAsync(invoice, requireLockedSnapshot: true, cancellationToken);
        VerifyImmutablePayloadConsistency(
            entry,
            expectedClientId: invoice.ClientId,
            expectedLegalEntityId: invoice.LegalEntityId ?? Guid.Empty,
            expectedCurrency: invoice.Currency,
            expectedTotalAmount: invoice.TotalAmount,
            expectedSubtotalAmount: invoice.SubtotalAmount,
            expectedTaxAmount: invoice.TaxAmount,
            expectedIsTaxResolved: true,
            expectedTaxStatus: "RESOLVED_INVOICE",
            expectedFiscalLabel: eval.FiscalLabel);

        await ApplyReadinessAwareRecoveryTransitionAsync(entry, eval, actorUserId, reason, cancellationToken);
    }

    private async Task RecoverOrReconcileExistingCreditNoteEntryAsync(
        CbmsStatutoryQueueEntry entry,
        CreditNote creditNote,
        Invoice originalInvoice,
        Guid actorUserId,
        string reason,
        CancellationToken cancellationToken)
    {
        if (creditNote.Status == CreditNoteStatus.Draft || creditNote.Status == CreditNoteStatus.Voided)
        {
            throw new InvalidDomainStateException(
                $"Cannot recover or reconcile CBMS queue entry '{entry.DocumentNumber}' because underlying CreditNote is '{creditNote.Status}'.");
        }

        if (originalInvoice.IsLegacyPreMdm32 || originalInvoice.IsCbmsMandatedSnapshot != true)
        {
            throw new InvalidDomainStateException(
                $"Cannot recover or reconcile CBMS queue entry '{entry.DocumentNumber}' because OriginalInvoice is not CBMS-mandated.");
        }

        var eval = await ValidateCreditNoteReadinessCoreAsync(creditNote, originalInvoice, cancellationToken);
        var expectedLeId = (creditNote.LegalEntityId ?? originalInvoice.LegalEntityId) ?? Guid.Empty;
        VerifyImmutablePayloadConsistency(
            entry,
            expectedClientId: creditNote.ClientId,
            expectedLegalEntityId: expectedLeId,
            expectedCurrency: creditNote.Currency,
            expectedTotalAmount: creditNote.TotalAmount,
            expectedSubtotalAmount: eval.TaxBreakdown.SubtotalAmount,
            expectedTaxAmount: eval.TaxBreakdown.TaxAmount,
            expectedIsTaxResolved: eval.TaxBreakdown.IsResolved,
            expectedTaxStatus: eval.TaxBreakdown.Status,
            expectedFiscalLabel: eval.FiscalLabel);

        await ApplyReadinessAwareRecoveryTransitionAsync(entry, eval, actorUserId, reason, cancellationToken);
    }

    private static void VerifyImmutablePayloadConsistency(
        CbmsStatutoryQueueEntry entry,
        Guid expectedClientId,
        Guid expectedLegalEntityId,
        string expectedCurrency,
        decimal expectedTotalAmount,
        decimal? expectedSubtotalAmount,
        decimal? expectedTaxAmount,
        bool expectedIsTaxResolved,
        string expectedTaxStatus,
        string? expectedFiscalLabel)
    {
        if (string.IsNullOrWhiteSpace(entry.CanonicalPayloadJson) ||
            !string.Equals(entry.PayloadHashSha256, ComputeSha256Hex(entry.CanonicalPayloadJson), StringComparison.OrdinalIgnoreCase))
        {
            throw new DomainException(
                $"Existing CBMS queue entry '{entry.DocumentNumber}' failed immutable payload hash verification.",
                "CBMS_PAYLOAD_INCONSISTENT");
        }

        if (entry.ClientId != expectedClientId ||
            (expectedLegalEntityId != Guid.Empty && entry.LegalEntityId != expectedLegalEntityId) ||
            !string.Equals(entry.Currency, expectedCurrency, StringComparison.OrdinalIgnoreCase) ||
            decimal.Round(entry.TotalAmount, 4, MidpointRounding.AwayFromZero) != decimal.Round(expectedTotalAmount, 4, MidpointRounding.AwayFromZero) ||
            (!string.IsNullOrWhiteSpace(expectedFiscalLabel) && !string.Equals(entry.FiscalYearLabel, expectedFiscalLabel, StringComparison.Ordinal)))
        {
            throw new DomainException(
                $"Existing CBMS queue entry '{entry.DocumentNumber}' metadata does not match the underlying document snapshot.",
                "CBMS_PAYLOAD_INCONSISTENT");
        }

        if (entry.IsTaxBreakdownResolved != expectedIsTaxResolved ||
            (expectedIsTaxResolved && (entry.SubtotalAmount != expectedSubtotalAmount || entry.TaxAmount != expectedTaxAmount)) ||
            (!expectedIsTaxResolved && (entry.SubtotalAmount.HasValue || entry.TaxAmount.HasValue)))
        {
            throw new DomainException(
                $"Existing CBMS queue entry '{entry.DocumentNumber}' tax breakdown ({entry.TaxBreakdownStatus}) is inconsistent with current authoritative document evaluation ({expectedTaxStatus}).",
                "CBMS_PAYLOAD_INCONSISTENT");
        }
    }

    private async Task ApplyReadinessAwareRecoveryTransitionAsync(
        CbmsStatutoryQueueEntry entry,
        ReadinessCoreResult eval,
        Guid actorUserId,
        string reason,
        CancellationToken cancellationToken)
    {
        var nowUtc = _dateTimeProvider?.UtcNow ?? DateTime.UtcNow;

        if (eval.AllMissing.Count == 0)
        {
            if (entry.Status == CbmsQueueStatus.Cancelled)
            {
                var log = entry.RecoverToPending(actorUserId, reason, nowUtc);
                await _dbContext.CbmsStatutoryQueueAuditLogs.AddAsync(log, cancellationToken);
            }
            return;
        }

        var holdReason = $"{reason.Trim()} (Held due to unresolved readiness: {string.Join("; ", eval.AllMissing)})";
        if (entry.Status == CbmsQueueStatus.Cancelled || entry.Status == CbmsQueueStatus.OnHold)
        {
            var log = entry.RecoverToOnHold(actorUserId, holdReason, nowUtc);
            await _dbContext.CbmsStatutoryQueueAuditLogs.AddAsync(log, cancellationToken);
        }
        else if (entry.Status == CbmsQueueStatus.QueuedPendingConnector || entry.Status == CbmsQueueStatus.ReadyForDispatch)
        {
            var log = entry.PlaceOnHold(actorUserId, holdReason, nowUtc);
            await _dbContext.CbmsStatutoryQueueAuditLogs.AddAsync(log, cancellationToken);
        }
    }

    private sealed record TaxBreakdownResolution(bool IsResolved, string Status, decimal? SubtotalAmount, decimal? TaxAmount);

    private sealed record ReadinessCoreResult(
        bool IsMandated,
        List<string> SnapshotMissing,
        List<string> ConnectorMissing,
        List<string> StructuralMissing,
        List<string> AllMissing,
        LegalEntity? LegalEntity,
        string? FiscalLabel,
        TaxBreakdownResolution TaxBreakdown);

    private async Task<ReadinessCoreResult> ValidateInvoiceReadinessCoreAsync(
        Invoice invoice,
        bool requireLockedSnapshot,
        CancellationToken cancellationToken)
    {
        if (invoice.IsLegacyPreMdm32 || invoice.IsCbmsMandatedSnapshot != true)
        {
            return new ReadinessCoreResult(
                false, new(), new(), new(), new(), null,
                ExtractFiscalYearLabel(invoice.InvoiceNumber),
                new TaxBreakdownResolution(true, "NOT_APPLICABLE", invoice.SubtotalAmount, invoice.TaxAmount));
        }

        var snapshotMissing = new List<string>();
        var connectorMissing = new List<string>();
        LegalEntity? le = null;

        if (!invoice.LegalEntityId.HasValue)
        {
            snapshotMissing.Add("LegalEntityId is required on CBMS-mandated invoice.");
        }
        else
        {
            le = await _dbContext.LegalEntities
                .AsNoTracking()
                .FirstOrDefaultAsync(l => l.Id == invoice.LegalEntityId.Value && !l.IsDeleted && l.IsActive, cancellationToken);

            if (le == null)
            {
                connectorMissing.Add($"Issuing LegalEntity '{invoice.LegalEntityId.Value}' is missing or inactive.");
            }
            else
            {
                if (!le.IsCbmsMandated)
                    connectorMissing.Add($"LegalEntity '{le.LegalCode}' does not have IsCbmsMandated enabled.");
                if (!string.Equals(le.CountryCode, "NP", StringComparison.OrdinalIgnoreCase))
                    connectorMissing.Add($"LegalEntity '{le.LegalCode}' country '{le.CountryCode}' is not Nepal (NP).");
                if (string.IsNullOrWhiteSpace(le.IroSoftwarePermitRef))
                    connectorMissing.Add($"LegalEntity '{le.LegalCode}' is missing IroSoftwarePermitRef.");
            }
        }

        if (!string.Equals(invoice.SellerCountryCode, "NP", StringComparison.OrdinalIgnoreCase))
            snapshotMissing.Add("SellerCountryCode must be 'NP' for CBMS.");
        if (string.IsNullOrWhiteSpace(invoice.SellerLegalName))
            snapshotMissing.Add("SellerLegalName snapshot is required.");
        if (string.IsNullOrWhiteSpace(invoice.SellerTaxRegistrationNumber))
            snapshotMissing.Add("SellerTaxRegistrationNumber (PAN/VAT) snapshot is required.");
        if (string.IsNullOrWhiteSpace(invoice.SellerAddressSnapshot))
            snapshotMissing.Add("SellerAddressSnapshot is required.");
        if (string.IsNullOrWhiteSpace(invoice.BuyerLegalNameSnapshot))
            snapshotMissing.Add("BuyerLegalNameSnapshot is required.");
        if (requireLockedSnapshot && (!invoice.SnapshotCapturedAtUtc.HasValue || !invoice.IsFinancialSnapshotLocked))
            snapshotMissing.Add("Immutable financial snapshot must be captured and locked.");

        var fiscalLabel = ExtractFiscalYearLabel(invoice.InvoiceNumber);
        if (!IsValidFiscalYearLabel(fiscalLabel))
            snapshotMissing.Add($"Statutory fiscal year label '{fiscalLabel ?? "<missing>"}' does not match supported fiscal numbering policy.");

        var allMissing = snapshotMissing.Concat(connectorMissing).ToList();
        return new ReadinessCoreResult(
            true, snapshotMissing, connectorMissing, allMissing, allMissing, le, fiscalLabel,
            new TaxBreakdownResolution(true, "RESOLVED_INVOICE", invoice.SubtotalAmount, invoice.TaxAmount));
    }

    private async Task<ReadinessCoreResult> ValidateCreditNoteReadinessCoreAsync(
        CreditNote creditNote,
        Invoice originalInvoice,
        CancellationToken cancellationToken)
    {
        if (originalInvoice.IsLegacyPreMdm32 || originalInvoice.IsCbmsMandatedSnapshot != true)
        {
            return new ReadinessCoreResult(
                false, new(), new(), new(), new(), null,
                ExtractFiscalYearLabel(creditNote.CreditNoteNumber),
                new TaxBreakdownResolution(true, "NOT_APPLICABLE", creditNote.TotalAmount, 0m));
        }

        var snapshotMissing = new List<string>();
        var connectorMissing = new List<string>();

        if (creditNote.ClientId != originalInvoice.ClientId)
            snapshotMissing.Add("CreditNote.ClientId does not match OriginalInvoice.ClientId.");

        if (creditNote.LegalEntityId.HasValue && originalInvoice.LegalEntityId.HasValue &&
            creditNote.LegalEntityId.Value != originalInvoice.LegalEntityId.Value)
            snapshotMissing.Add("CreditNote.LegalEntityId does not match OriginalInvoice.LegalEntityId.");

        if (!string.Equals(creditNote.Currency, originalInvoice.Currency, StringComparison.OrdinalIgnoreCase))
            snapshotMissing.Add($"CreditNote currency '{creditNote.Currency}' does not match OriginalInvoice currency '{originalInvoice.Currency}'.");

        if (originalInvoice.Status == InvoiceStatus.Draft || originalInvoice.Status == InvoiceStatus.Voided)
            snapshotMissing.Add($"OriginalInvoice '{originalInvoice.InvoiceNumber}' is in invalid status '{originalInvoice.Status}'.");

        if (!originalInvoice.SnapshotCapturedAtUtc.HasValue || !originalInvoice.IsFinancialSnapshotLocked)
            snapshotMissing.Add("OriginalInvoice immutable financial snapshot must be captured and locked.");

        var leId = creditNote.LegalEntityId ?? originalInvoice.LegalEntityId;
        LegalEntity? le = null;
        if (!leId.HasValue)
        {
            snapshotMissing.Add("LegalEntityId is required on CBMS-mandated credit note.");
        }
        else
        {
            le = await _dbContext.LegalEntities
                .AsNoTracking()
                .FirstOrDefaultAsync(l => l.Id == leId.Value && !l.IsDeleted && l.IsActive, cancellationToken);

            if (le == null)
            {
                connectorMissing.Add($"Issuing LegalEntity '{leId.Value}' is missing or inactive.");
            }
            else
            {
                if (!le.IsCbmsMandated)
                    connectorMissing.Add($"LegalEntity '{le.LegalCode}' does not have IsCbmsMandated enabled.");
                if (!string.Equals(le.CountryCode, "NP", StringComparison.OrdinalIgnoreCase))
                    connectorMissing.Add($"LegalEntity '{le.LegalCode}' country '{le.CountryCode}' is not Nepal (NP).");
                if (string.IsNullOrWhiteSpace(le.IroSoftwarePermitRef))
                    connectorMissing.Add($"LegalEntity '{le.LegalCode}' is missing IroSoftwarePermitRef.");
            }
        }

        if (!string.Equals(originalInvoice.SellerCountryCode, "NP", StringComparison.OrdinalIgnoreCase))
            snapshotMissing.Add("OriginalInvoice.SellerCountryCode must be 'NP' for CBMS.");
        if (string.IsNullOrWhiteSpace(originalInvoice.SellerTaxRegistrationNumber))
            snapshotMissing.Add("OriginalInvoice.SellerTaxRegistrationNumber snapshot is required.");
        if (string.IsNullOrWhiteSpace(originalInvoice.BuyerLegalNameSnapshot))
            snapshotMissing.Add("OriginalInvoice.BuyerLegalNameSnapshot is required.");

        var fiscalLabel = ExtractFiscalYearLabel(creditNote.CreditNoteNumber);
        if (!IsValidFiscalYearLabel(fiscalLabel))
            snapshotMissing.Add($"Statutory fiscal year label '{fiscalLabel ?? "<missing>"}' does not match supported fiscal numbering policy.");

        var taxBreakdown = ResolveCreditNoteTaxBreakdown(creditNote, originalInvoice);
        var structuralMissing = snapshotMissing.Concat(connectorMissing).ToList();
        var allMissing = new List<string>(structuralMissing);
        if (!taxBreakdown.IsResolved)
        {
            const string taxMsg = "Credit note statutory tax breakdown is unresolved for partial amount against taxable original invoice.";
            snapshotMissing.Add(taxMsg);
            allMissing.Add(taxMsg);
        }

        return new ReadinessCoreResult(
            true, snapshotMissing, connectorMissing, structuralMissing, allMissing, le, fiscalLabel, taxBreakdown);
    }

    private static TaxBreakdownResolution ResolveCreditNoteTaxBreakdown(CreditNote creditNote, Invoice originalInvoice)
    {
        if (originalInvoice.TaxRate == 0m && originalInvoice.TaxAmount == 0m)
        {
            return new TaxBreakdownResolution(true, "RESOLVED_ZERO_TAX", creditNote.TotalAmount, 0m);
        }

        if (originalInvoice.TaxRate > 0m &&
            decimal.Round(creditNote.TotalAmount, 4, MidpointRounding.AwayFromZero) ==
            decimal.Round(originalInvoice.TotalAmount, 4, MidpointRounding.AwayFromZero))
        {
            return new TaxBreakdownResolution(
                true,
                "RESOLVED_FULL_INVOICE_REVERSAL",
                originalInvoice.SubtotalAmount,
                originalInvoice.TaxAmount);
        }

        return new TaxBreakdownResolution(false, "UNRESOLVED", null, null);
    }

    private static string? ExtractFiscalYearLabel(string? documentNumber)
    {
        if (string.IsNullOrWhiteSpace(documentNumber))
        {
            return null;
        }

        var parts = documentNumber.Trim().Split('-', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 ? parts[1] : null;
    }

    private static bool IsValidFiscalYearLabel(string? label)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            return false;
        }

        var trimmed = label.Trim();
        var bsMatch = BsFiscalLabelRegex().Match(trimmed);
        if (bsMatch.Success)
        {
            var startYear = int.Parse(bsMatch.Groups[1].Value);
            var endTwoDigits = int.Parse(bsMatch.Groups[2].Value);
            return startYear is >= 2000 and <= 2200 && endTwoDigits == (startYear + 1) % 100;
        }

        var fourDigitMatch = FourDigitFiscalLabelRegex().Match(trimmed);
        if (fourDigitMatch.Success)
        {
            var year = int.Parse(trimmed);
            return year is >= 2000 and <= 2200;
        }

        return false;
    }

    [GeneratedRegex(@"^(\d{4})/(\d{2})$", RegexOptions.Compiled)]
    private static partial Regex BsFiscalLabelRegex();

    [GeneratedRegex(@"^\d{4}$", RegexOptions.Compiled)]
    private static partial Regex FourDigitFiscalLabelRegex();

    private static string ComputeSha256Hex(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static CbmsQueueEntryDto MapToDto(CbmsStatutoryQueueEntry e, bool includePayloadAndLogs) =>
        new(
            Id: e.Id,
            ClientId: e.ClientId,
            FacilityId: e.FacilityId,
            LegalEntityId: e.LegalEntityId,
            DocumentType: e.DocumentType,
            DocumentId: e.DocumentId,
            DocumentNumber: e.DocumentNumber,
            FiscalYearLabel: e.FiscalYearLabel,
            SellerPanSnapshot: e.SellerPanSnapshot,
            IroSoftwarePermitRefSnapshot: e.IroSoftwarePermitRefSnapshot,
            BuyerNameSnapshot: e.BuyerNameSnapshot,
            BuyerTaxNumberSnapshot: e.BuyerTaxNumberSnapshot,
            Currency: e.Currency,
            SubtotalAmount: e.SubtotalAmount,
            TaxAmount: e.TaxAmount,
            TotalAmount: e.TotalAmount,
            PayloadHashSha256: e.PayloadHashSha256,
            Status: e.Status,
            StatusReason: e.StatusReason,
            QueuedAtUtc: e.QueuedAtUtc,
            QueuedByUserId: e.QueuedByUserId,
            LastTransitionAtUtc: e.LastTransitionAtUtc,
            LastTransitionByUserId: e.LastTransitionByUserId,
            CanonicalPayloadJson: includePayloadAndLogs ? e.CanonicalPayloadJson : null,
            AuditLogs: includePayloadAndLogs
                ? e.AuditLogs.OrderBy(a => a.OccurredAtUtc).Select(a => new CbmsQueueAuditLogDto(
                    a.Id, a.FromStatus, a.ToStatus, a.Action, a.Reason, a.ActorUserId, a.OccurredAtUtc)).ToList()
                : null,
            IsTaxBreakdownResolved: e.IsTaxBreakdownResolved,
            TaxBreakdownStatus: e.TaxBreakdownStatus);
}
