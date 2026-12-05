using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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
public class CbmsQueueService : ICbmsQueueService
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

        var (isMandated, missing, le, fiscalLabel) = await ValidateInvoiceReadinessCoreAsync(invoice, requireLockedSnapshot: invoice.Status != InvoiceStatus.Draft, cancellationToken);

        return new CbmsReadinessEvaluationDto(
            DocumentType: CbmsDocumentType.Invoice,
            DocumentId: invoice.Id,
            DocumentNumber: invoice.InvoiceNumber,
            IsCbmsMandated: isMandated,
            ReadinessStatus: !isMandated
                ? CbmsReadinessStatus.NotApplicable
                : (missing.Count == 0 ? CbmsReadinessStatus.Ready : CbmsReadinessStatus.Incomplete),
            LegalEntityId: invoice.LegalEntityId,
            SellerCountryCode: invoice.SellerCountryCode,
            SellerPan: invoice.SellerTaxRegistrationNumber,
            IroSoftwarePermitRef: le?.IroSoftwarePermitRef,
            FiscalYearLabel: fiscalLabel,
            MissingRequirements: missing);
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

        var (isMandated, missing, le, fiscalLabel) = await ValidateCreditNoteReadinessCoreAsync(creditNote, orig, cancellationToken);

        return new CbmsReadinessEvaluationDto(
            DocumentType: CbmsDocumentType.CreditNote,
            DocumentId: creditNote.Id,
            DocumentNumber: creditNote.CreditNoteNumber,
            IsCbmsMandated: isMandated,
            ReadinessStatus: !isMandated
                ? CbmsReadinessStatus.NotApplicable
                : (missing.Count == 0 ? CbmsReadinessStatus.Ready : CbmsReadinessStatus.Incomplete),
            LegalEntityId: creditNote.LegalEntityId ?? orig.LegalEntityId,
            SellerCountryCode: orig.SellerCountryCode,
            SellerPan: orig.SellerTaxRegistrationNumber,
            IroSoftwarePermitRef: le?.IroSoftwarePermitRef,
            FiscalYearLabel: fiscalLabel,
            MissingRequirements: missing);
    }

    public async Task<CbmsQueueEntryDto?> EnsureQueuedForIssuedInvoiceAsync(
        Invoice invoice,
        Guid actorUserId,
        CancellationToken cancellationToken = default)
    {
        var (isMandated, missing, le, fiscalLabel) = await ValidateInvoiceReadinessCoreAsync(invoice, requireLockedSnapshot: true, cancellationToken);
        if (!isMandated)
        {
            return null;
        }

        if (missing.Count > 0)
        {
            throw new DomainException(
                $"Invoice '{invoice.InvoiceNumber}' is CBMS-mandated but failed statutory readiness: {string.Join("; ", missing)}",
                "CBMS_READINESS_INCOMPLETE");
        }

        var existing = FindExistingQueueEntry(CbmsDocumentType.Invoice, invoice.Id)
            ?? await _dbContext.CbmsStatutoryQueueEntries
                .Include(e => e.AuditLogs)
                .FirstOrDefaultAsync(e => e.DocumentType == CbmsDocumentType.Invoice && e.DocumentId == invoice.Id, cancellationToken);

        if (existing != null)
        {
            return MapToDto(existing, includePayloadAndLogs: true);
        }

        var payloadObj = new
        {
            documentType = "INVOICE",
            documentNumber = invoice.InvoiceNumber,
            fiscalYearLabel = fiscalLabel!,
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
                iroSoftwarePermitRef = le!.IroSoftwarePermitRef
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
                totalAmount = invoice.TotalAmount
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
            fiscalYearLabel: fiscalLabel!,
            sellerPanSnapshot: invoice.SellerTaxRegistrationNumber!,
            iroSoftwarePermitRefSnapshot: le!.IroSoftwarePermitRef!,
            buyerNameSnapshot: invoice.BuyerLegalNameSnapshot!,
            buyerTaxNumberSnapshot: invoice.BuyerTaxRegistrationNumber,
            currency: invoice.Currency,
            subtotalAmount: invoice.SubtotalAmount,
            taxAmount: invoice.TaxAmount,
            totalAmount: invoice.TotalAmount,
            payloadHashSha256: hashHex,
            canonicalPayloadJson: canonicalJson,
            actorUserId: actorUserId,
            nowUtc: nowUtc);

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
        var (isMandated, missing, le, fiscalLabel) = await ValidateCreditNoteReadinessCoreAsync(creditNote, originalInvoice, cancellationToken);
        if (!isMandated)
        {
            return null;
        }

        if (missing.Count > 0)
        {
            throw new DomainException(
                $"Credit note '{creditNote.CreditNoteNumber}' is CBMS-mandated but failed statutory readiness: {string.Join("; ", missing)}",
                "CBMS_READINESS_INCOMPLETE");
        }

        var existing = FindExistingQueueEntry(CbmsDocumentType.CreditNote, creditNote.Id)
            ?? await _dbContext.CbmsStatutoryQueueEntries
                .Include(e => e.AuditLogs)
                .FirstOrDefaultAsync(e => e.DocumentType == CbmsDocumentType.CreditNote && e.DocumentId == creditNote.Id, cancellationToken);

        if (existing != null)
        {
            return MapToDto(existing, includePayloadAndLogs: true);
        }

        var leId = (creditNote.LegalEntityId ?? originalInvoice.LegalEntityId)!.Value;
        var payloadObj = new
        {
            documentType = "CREDIT_NOTE",
            documentNumber = creditNote.CreditNoteNumber,
            originalInvoiceNumber = originalInvoice.InvoiceNumber,
            originalInvoiceId = originalInvoice.Id,
            fiscalYearLabel = fiscalLabel!,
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
                iroSoftwarePermitRef = le!.IroSoftwarePermitRef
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
                subtotal = creditNote.TotalAmount,
                taxAmount = 0m,
                totalAmount = creditNote.TotalAmount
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

        var entry = CbmsStatutoryQueueEntry.Create(
            clientId: creditNote.ClientId,
            facilityId: originalInvoice.FacilityId,
            legalEntityId: leId,
            documentType: CbmsDocumentType.CreditNote,
            documentId: creditNote.Id,
            documentNumber: creditNote.CreditNoteNumber,
            fiscalYearLabel: fiscalLabel!,
            sellerPanSnapshot: originalInvoice.SellerTaxRegistrationNumber!,
            iroSoftwarePermitRefSnapshot: le!.IroSoftwarePermitRef!,
            buyerNameSnapshot: originalInvoice.BuyerLegalNameSnapshot!,
            buyerTaxNumberSnapshot: originalInvoice.BuyerTaxRegistrationNumber,
            currency: creditNote.Currency,
            subtotalAmount: creditNote.TotalAmount,
            taxAmount: 0m,
            totalAmount: creditNote.TotalAmount,
            payloadHashSha256: hashHex,
            canonicalPayloadJson: canonicalJson,
            actorUserId: actorUserId,
            nowUtc: nowUtc);

        await _dbContext.CbmsStatutoryQueueEntries.AddAsync(entry, cancellationToken);
        _logger.LogInformation("Queued CBMS-mandated CreditNote '{CreditNoteNumber}' for statutory tracking (QueueId={QueueId}).", creditNote.CreditNoteNumber, entry.Id);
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
        return await _dbContext.ExecuteWithFinancialLocksAsync(
            cbmsQueueEntryIds: new[] { queueEntryId },
            cancellationToken: cancellationToken,
            action: async () =>
            {
                var entry = await _dbContext.CbmsStatutoryQueueEntries
                    .Include(e => e.AuditLogs)
                    .FirstOrDefaultAsync(e => e.Id == queueEntryId, cancellationToken)
                    ?? throw new EntityNotFoundException(nameof(CbmsStatutoryQueueEntry), queueEntryId);

                await _dbContext.ReloadTrackedEntityIfUnchangedAsync(entry, cancellationToken);

                var le = await _dbContext.LegalEntities
                    .AsNoTracking()
                    .FirstOrDefaultAsync(l => l.Id == entry.LegalEntityId && !l.IsDeleted && l.IsActive, cancellationToken);
                if (le == null || !le.IsCbmsMandated || string.IsNullOrWhiteSpace(le.IroSoftwarePermitRef))
                {
                    throw new DomainException(
                        $"LegalEntity '{entry.LegalEntityId}' is no longer CBMS-ready (missing active CBMS mandate or IRO software permit reference).",
                        "CBMS_READINESS_INCOMPLETE");
                }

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
        return await _dbContext.ExecuteWithFinancialLocksAsync(
            cbmsQueueEntryIds: new[] { queueEntryId },
            cancellationToken: cancellationToken,
            action: async () =>
            {
                var entry = await _dbContext.CbmsStatutoryQueueEntries
                    .Include(e => e.AuditLogs)
                    .FirstOrDefaultAsync(e => e.Id == queueEntryId, cancellationToken)
                    ?? throw new EntityNotFoundException(nameof(CbmsStatutoryQueueEntry), queueEntryId);

                await _dbContext.ReloadTrackedEntityIfUnchangedAsync(entry, cancellationToken);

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
        return await _dbContext.ExecuteWithFinancialLocksAsync(
            cbmsQueueEntryIds: new[] { queueEntryId },
            cancellationToken: cancellationToken,
            action: async () =>
            {
                var entry = await _dbContext.CbmsStatutoryQueueEntries
                    .Include(e => e.AuditLogs)
                    .FirstOrDefaultAsync(e => e.Id == queueEntryId, cancellationToken)
                    ?? throw new EntityNotFoundException(nameof(CbmsStatutoryQueueEntry), queueEntryId);

                await _dbContext.ReloadTrackedEntityIfUnchangedAsync(entry, cancellationToken);

                var nowUtc = _dateTimeProvider?.UtcNow ?? DateTime.UtcNow;
                var log = entry.Cancel(actorUserId, reason, nowUtc);
                await _dbContext.CbmsStatutoryQueueAuditLogs.AddAsync(log, cancellationToken);
                await _dbContext.SaveChangesAsync(cancellationToken);

                return MapToDto(entry, includePayloadAndLogs: true);
            });
    }

    private CbmsStatutoryQueueEntry? FindExistingQueueEntry(CbmsDocumentType documentType, Guid documentId) =>
        _dbContext.CbmsStatutoryQueueEntries.Local
            .FirstOrDefault(e => e.DocumentType == documentType && e.DocumentId == documentId);

    private async Task<(bool IsMandated, List<string> Missing, LegalEntity? LegalEntity, string? FiscalLabel)> ValidateInvoiceReadinessCoreAsync(
        Invoice invoice,
        bool requireLockedSnapshot,
        CancellationToken cancellationToken)
    {
        if (invoice.IsLegacyPreMdm32 || invoice.IsCbmsMandatedSnapshot != true)
        {
            return (false, new List<string>(), null, ExtractFiscalYearLabel(invoice.InvoiceNumber));
        }

        var missing = new List<string>();
        LegalEntity? le = null;
        if (!invoice.LegalEntityId.HasValue)
        {
            missing.Add("LegalEntityId is required on CBMS-mandated invoice.");
        }
        else
        {
            le = await _dbContext.LegalEntities
                .AsNoTracking()
                .FirstOrDefaultAsync(l => l.Id == invoice.LegalEntityId.Value && !l.IsDeleted && l.IsActive, cancellationToken);

            if (le == null)
            {
                missing.Add($"Issuing LegalEntity '{invoice.LegalEntityId.Value}' is missing or inactive.");
            }
            else
            {
                if (!le.IsCbmsMandated)
                {
                    missing.Add($"LegalEntity '{le.LegalCode}' does not have IsCbmsMandated enabled.");
                }
                if (!string.Equals(le.CountryCode, "NP", StringComparison.OrdinalIgnoreCase))
                {
                    missing.Add($"LegalEntity '{le.LegalCode}' country '{le.CountryCode}' is not Nepal (NP).");
                }
                if (string.IsNullOrWhiteSpace(le.IroSoftwarePermitRef))
                {
                    missing.Add($"LegalEntity '{le.LegalCode}' is missing IroSoftwarePermitRef.");
                }
            }
        }

        if (!string.Equals(invoice.SellerCountryCode, "NP", StringComparison.OrdinalIgnoreCase))
            missing.Add("SellerCountryCode must be 'NP' for CBMS.");
        if (string.IsNullOrWhiteSpace(invoice.SellerLegalName))
            missing.Add("SellerLegalName snapshot is required.");
        if (string.IsNullOrWhiteSpace(invoice.SellerTaxRegistrationNumber))
            missing.Add("SellerTaxRegistrationNumber (PAN/VAT) snapshot is required.");
        if (string.IsNullOrWhiteSpace(invoice.SellerAddressSnapshot))
            missing.Add("SellerAddressSnapshot is required.");
        if (string.IsNullOrWhiteSpace(invoice.BuyerLegalNameSnapshot))
            missing.Add("BuyerLegalNameSnapshot is required.");
        if (requireLockedSnapshot && (!invoice.SnapshotCapturedAtUtc.HasValue || !invoice.IsFinancialSnapshotLocked))
            missing.Add("Immutable financial snapshot must be captured and locked.");

        var fiscalLabel = ExtractFiscalYearLabel(invoice.InvoiceNumber);
        if (string.IsNullOrWhiteSpace(fiscalLabel))
            missing.Add("Statutory fiscal year label could not be extracted from InvoiceNumber.");

        return (true, missing, le, fiscalLabel);
    }

    private async Task<(bool IsMandated, List<string> Missing, LegalEntity? LegalEntity, string? FiscalLabel)> ValidateCreditNoteReadinessCoreAsync(
        CreditNote creditNote,
        Invoice originalInvoice,
        CancellationToken cancellationToken)
    {
        if (originalInvoice.IsLegacyPreMdm32 || originalInvoice.IsCbmsMandatedSnapshot != true)
        {
            return (false, new List<string>(), null, ExtractFiscalYearLabel(creditNote.CreditNoteNumber));
        }

        var missing = new List<string>();
        var leId = creditNote.LegalEntityId ?? originalInvoice.LegalEntityId;
        LegalEntity? le = null;
        if (!leId.HasValue)
        {
            missing.Add("LegalEntityId is required on CBMS-mandated credit note.");
        }
        else
        {
            le = await _dbContext.LegalEntities
                .AsNoTracking()
                .FirstOrDefaultAsync(l => l.Id == leId.Value && !l.IsDeleted && l.IsActive, cancellationToken);

            if (le == null)
            {
                missing.Add($"Issuing LegalEntity '{leId.Value}' is missing or inactive.");
            }
            else
            {
                if (!le.IsCbmsMandated)
                    missing.Add($"LegalEntity '{le.LegalCode}' does not have IsCbmsMandated enabled.");
                if (!string.Equals(le.CountryCode, "NP", StringComparison.OrdinalIgnoreCase))
                    missing.Add($"LegalEntity '{le.LegalCode}' country '{le.CountryCode}' is not Nepal (NP).");
                if (string.IsNullOrWhiteSpace(le.IroSoftwarePermitRef))
                    missing.Add($"LegalEntity '{le.LegalCode}' is missing IroSoftwarePermitRef.");
            }
        }

        if (!string.Equals(originalInvoice.SellerCountryCode, "NP", StringComparison.OrdinalIgnoreCase))
            missing.Add("OriginalInvoice.SellerCountryCode must be 'NP' for CBMS.");
        if (string.IsNullOrWhiteSpace(originalInvoice.SellerTaxRegistrationNumber))
            missing.Add("OriginalInvoice.SellerTaxRegistrationNumber snapshot is required.");
        if (string.IsNullOrWhiteSpace(originalInvoice.BuyerLegalNameSnapshot))
            missing.Add("OriginalInvoice.BuyerLegalNameSnapshot is required.");

        var fiscalLabel = ExtractFiscalYearLabel(creditNote.CreditNoteNumber);
        if (string.IsNullOrWhiteSpace(fiscalLabel))
            missing.Add("Statutory fiscal year label could not be extracted from CreditNoteNumber.");

        return (true, missing, le, fiscalLabel);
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
                : null);
}
