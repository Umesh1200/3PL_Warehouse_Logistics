using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Entities.Billing;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Infrastructure.Services.Billing;

/// <summary>
/// Service governing the lifecycle of commercial invoices and credit notes:
/// approvals, issuance, immutability, voiding, and credit note emissions.
/// DB-SPEC-3PL-2026 Phase 5.5 Invoicing Engine &amp; AR Ledger.
/// </summary>
public class InvoiceService : IInvoiceService
{
    private readonly IApplicationDbContext _dbContext;
    private readonly ILogger<InvoiceService> _logger;
    private readonly IFinancialConfigurationResolver? _financialResolver;

    public InvoiceService(
        IApplicationDbContext dbContext,
        ILogger<InvoiceService> logger,
        IFinancialConfigurationResolver? financialResolver = null)
    {
        _dbContext = dbContext;
        _logger = logger;
        _financialResolver = financialResolver;
    }

    public async Task<InvoiceDto?> GetInvoiceByIdAsync(
        Guid invoiceId,
        CancellationToken cancellationToken = default)
    {
        var invoice = await _dbContext.Invoices
            .Include(i => i.Lines)
            .FirstOrDefaultAsync(i => i.Id == invoiceId, cancellationToken);

        return invoice == null ? null : MapToDto(invoice);
    }

    public async Task<InvoiceDto> ApproveInvoiceAsync(
        Guid invoiceId,
        Guid approvedByUserId,
        CancellationToken cancellationToken = default)
    {
        var meta = await _dbContext.Invoices
            .AsNoTracking()
            .Where(i => i.Id == invoiceId)
            .Select(i => new { i.Id, i.LegalEntityId, i.TaxJurisdictionId, i.TaxRateRuleId, i.FacilityId, i.SnapshotCapturedAtUtc, i.IsLegacyPreMdm32 })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(Invoice), invoiceId);

        if (!meta.IsLegacyPreMdm32 && !meta.SnapshotCapturedAtUtc.HasValue && _financialResolver != null)
        {
            throw new DomainException(
                "Invoice requires an authoritative financial configuration snapshot before approval.",
                "FINANCIAL_SNAPSHOT_REQUIRED_FOR_APPROVAL");
        }

        Task<InvoiceDto> ExecuteCoreAsync() => _dbContext.ExecuteInTransactionAsync(async () =>
        {
            IAsyncDisposable? jurLock = null;
            try
            {
                if (meta.TaxJurisdictionId.HasValue)
                {
                    jurLock = await _dbContext.AcquireScopedIdempotencyLockAsync(
                        "TAX_JURISDICTION_LIFECYCLE",
                        meta.TaxJurisdictionId.Value,
                        "LOCK",
                        cancellationToken);
                }

                var invoice = await _dbContext.Invoices
                    .Include(i => i.Lines)
                    .FirstOrDefaultAsync(i => i.Id == invoiceId, cancellationToken)
                    ?? throw new EntityNotFoundException(nameof(Invoice), invoiceId);

                if (invoice.TaxRateRuleId.HasValue)
                {
                    var rule = await _dbContext.TaxRateRules
                        .IgnoreQueryFilters()
                        .AsNoTracking()
                        .FirstOrDefaultAsync(r => r.Id == invoice.TaxRateRuleId.Value && !r.IsDeleted, cancellationToken);
                    if (rule == null || !rule.IsActive ||
                        (invoice.TaxRateRuleConfigRevision.HasValue && rule.ConfigRevision != invoice.TaxRateRuleConfigRevision.Value))
                    {
                        throw new ConcurrencyException(
                            $"TaxRateRule '{invoice.TaxRateRuleCode ?? invoice.TaxRateRuleId.Value.ToString()}' changed concurrently before invoice approval.");
                    }
                }

                invoice.Approve(approvedByUserId);
                await _dbContext.SaveChangesAsync(cancellationToken);

                _logger.LogInformation("Invoice '{InvoiceNumber}' approved by user {UserId}.", invoice.InvoiceNumber, approvedByUserId);
                return MapToDto(invoice);
            }
            finally
            {
                if (jurLock != null) await jurLock.DisposeAsync();
            }
        }, cancellationToken);

        return meta.LegalEntityId.HasValue
            ? await _dbContext.ExecuteWithLegalEntityLocksAsync(new[] { meta.LegalEntityId.Value }, ExecuteCoreAsync, cancellationToken)
            : await ExecuteCoreAsync();
    }

    public async Task<IReadOnlyList<InvoiceDto>> GetInvoicesAsync(
        Guid clientId,
        Guid? facilityId = null,
        Guid? billingPeriodId = null,
        InvoiceStatus? status = null,
        int page = 1,
        int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        var query = _dbContext.Invoices
            .AsNoTracking()
            .Include(i => i.Lines)
            .Where(i => i.ClientId == clientId);

        if (facilityId.HasValue)
        {
            query = query.Where(i => i.FacilityId == facilityId.Value);
        }
        if (billingPeriodId.HasValue)
        {
            query = query.Where(i => i.BillingPeriodId == billingPeriodId.Value);
        }
        if (status.HasValue)
        {
            query = query.Where(i => i.Status == status.Value);
        }

        var items = await query
            .OrderByDescending(i => i.InvoiceDate)
            .ThenByDescending(i => i.CreatedAt)
            .Skip((Math.Max(1, page) - 1) * Math.Clamp(pageSize, 1, 200))
            .Take(Math.Clamp(pageSize, 1, 200))
            .ToListAsync(cancellationToken);

        return items.Select(MapToDto).ToList();
    }

    public async Task<InvoiceDto> IssueInvoiceAsync(
        Guid invoiceId,
        Guid issuedByUserId,
        CancellationToken cancellationToken = default)
    {
        var meta = await _dbContext.Invoices
            .AsNoTracking()
            .Where(i => i.Id == invoiceId)
            .Select(i => new { i.Id, i.ClientId, i.InvoiceDate })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(Invoice), invoiceId);

        return await _dbContext.ExecuteWithInvoiceSequenceLockAsync(
            clientId: meta.ClientId,
            fiscalYear: meta.InvoiceDate.Year,
            prefix: "INV",
            invoiceId: invoiceId,
            cancellationToken: cancellationToken,
            action: async () =>
            {
                var invoice = await _dbContext.Invoices
                    .Include(i => i.Lines)
                    .FirstOrDefaultAsync(i => i.Id == invoiceId, cancellationToken)
                    ?? throw new EntityNotFoundException(nameof(Invoice), invoiceId);

                await _dbContext.ReloadTrackedEntityIfUnchangedAsync(invoice, cancellationToken);
                invoice.Issue(issuedByUserId);
                await _dbContext.SaveChangesAsync(cancellationToken);

                _logger.LogInformation("Invoice '{InvoiceNumber}' issued by user {UserId}.", invoice.InvoiceNumber, issuedByUserId);
                return MapToDto(invoice);
            });
    }

    public async Task<InvoiceDto> VoidInvoiceAsync(
        Guid invoiceId,
        Guid voidedByUserId,
        string reason,
        Guid? replacementInvoiceId = null,
        CancellationToken cancellationToken = default)
    {
        var meta = await _dbContext.Invoices
            .AsNoTracking()
            .Where(i => i.Id == invoiceId)
            .Select(i => new { i.Id, i.ClientId, i.InvoiceDate })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(Invoice), invoiceId);

        return await _dbContext.ExecuteWithInvoiceSequenceLockAsync(
            clientId: meta.ClientId,
            fiscalYear: meta.InvoiceDate.Year,
            prefix: "INV",
            invoiceId: invoiceId,
            cancellationToken: cancellationToken,
            action: async () =>
            {
                var invoice = await _dbContext.Invoices
                    .Include(i => i.Lines)
                    .FirstOrDefaultAsync(i => i.Id == invoiceId, cancellationToken)
                    ?? throw new EntityNotFoundException(nameof(Invoice), invoiceId);

                await _dbContext.ReloadTrackedEntityIfUnchangedAsync(invoice, cancellationToken);

                if (invoice.IsCbmsMandatedSnapshot == true && invoice.Status != InvoiceStatus.Draft)
                {
                    throw new DomainException(
                        $"Issued CBMS-mandated invoice '{invoice.InvoiceNumber}' is permanently immutable and cannot be voided. Issue a Credit Note instead.",
                        "CBMS_ISSUED_INVOICE_IMMUTABLE");
                }

                invoice.Void(voidedByUserId, reason, replacementInvoiceId);

                // Release linked activities back to Rated status so they can be re-evaluated or re-billed
                var activityIds = invoice.Lines
                    .Where(l => l.BillableActivityId.HasValue)
                    .Select(l => l.BillableActivityId!.Value)
                    .ToList();

                if (activityIds.Count > 0)
                {
                    var activities = await _dbContext.BillableActivities
                        .Where(a => activityIds.Contains(a.Id))
                        .ToListAsync(cancellationToken);

                    foreach (var act in activities)
                    {
                        act.Status = BillableActivityStatus.Rated;
                        act.InvoiceId = null;
                        act.InvoiceLineId = null;
                        act.InvoicedAtUtc = null;
                    }
                }

                await _dbContext.SaveChangesAsync(cancellationToken);

                _logger.LogInformation("Invoice '{InvoiceNumber}' voided. Reason: {Reason}", invoice.InvoiceNumber, reason);
                return MapToDto(invoice);
            });
    }

    public async Task<CreditNoteDto?> GetCreditNoteByIdAsync(
        Guid creditNoteId,
        CancellationToken cancellationToken = default)
    {
        var cn = await _dbContext.CreditNotes
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == creditNoteId, cancellationToken);
        return cn == null ? null : MapToCreditNoteDto(cn);
    }

    public async Task<IReadOnlyList<CreditNoteDto>> GetCreditNotesAsync(
        Guid clientId,
        Guid? originalInvoiceId = null,
        CreditNoteStatus? status = null,
        int page = 1,
        int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        var query = _dbContext.CreditNotes
            .AsNoTracking()
            .Where(c => c.ClientId == clientId);

        if (originalInvoiceId.HasValue)
        {
            query = query.Where(c => c.OriginalInvoiceId == originalInvoiceId.Value);
        }
        if (status.HasValue)
        {
            query = query.Where(c => c.Status == status.Value);
        }

        var items = await query
            .OrderByDescending(c => c.IssueDate)
            .ThenByDescending(c => c.CreatedAt)
            .Skip((Math.Max(1, page) - 1) * Math.Clamp(pageSize, 1, 200))
            .Take(Math.Clamp(pageSize, 1, 200))
            .ToListAsync(cancellationToken);

        return items.Select(MapToCreditNoteDto).ToList();
    }

    public async Task<CreditNoteDto> CreateCreditNoteAsync(
        CreateCreditNoteRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.Lines == null || request.Lines.Count == 0)
        {
            throw new ValidationException(nameof(request.Lines), "Credit note must include at least one adjustment line.");
        }

        var issueDate = request.IssueDate ?? DateTime.UtcNow.Date;
        var invMeta = await _dbContext.Invoices
            .AsNoTracking()
            .Where(i => i.Id == request.OriginalInvoiceId && i.ClientId == request.ClientId)
            .Select(i => new { i.Id, i.SellerCountryCode, i.LegalEntityId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(Invoice), request.OriginalInvoiceId);

        var fiscalScope = await InvoiceSequenceFiscalResolver.ResolveAsync(
            _dbContext, invMeta.SellerCountryCode, invMeta.LegalEntityId, issueDate, cancellationToken);

        return await _dbContext.ExecuteWithInvoiceSequenceLockAsync(
            clientId: request.ClientId,
            fiscalYear: fiscalScope.FiscalYear,
            prefix: "CRN",
            invoiceId: request.OriginalInvoiceId,
            cancellationToken: cancellationToken,
            action: async () =>
            {
                var invoice = await _dbContext.Invoices
                    .Include(i => i.Client)
                    .Include(i => i.Lines)
                    .FirstOrDefaultAsync(i => i.Id == request.OriginalInvoiceId && i.ClientId == request.ClientId, cancellationToken)
                    ?? throw new EntityNotFoundException(nameof(Invoice), request.OriginalInvoiceId);

                await _dbContext.ReloadTrackedEntityIfUnchangedAsync(invoice, cancellationToken);

                if (invoice.Status == InvoiceStatus.Draft || invoice.Status == InvoiceStatus.Voided)
                {
                    throw new InvalidDomainStateException($"Cannot issue a credit note against an invoice in '{invoice.Status}' status.");
                }

                // Validate credit note lines prior to consuming a persisted sequence number
                var validatedLines = new List<CreditNoteLine>(request.Lines.Count);
                int lineNum = 1;
                foreach (var l in request.Lines)
                {
                    validatedLines.Add(CreditNoteLine.Create(
                        lineNumber: lineNum++,
                        description: l.Description,
                        quantity: l.Quantity,
                        unitPrice: l.UnitPrice,
                        totalAmount: l.TotalAmount,
                        originalInvoiceLineId: l.OriginalInvoiceLineId));
                }

                var clientCode = !string.IsNullOrWhiteSpace(invoice.Client?.AccountCode)
                    ? invoice.Client.AccountCode
                    : "CLI";

                var allocatedNumbers = await InvoiceSequenceAllocator.AllocateNumbersAsync(
                    _dbContext, request.ClientId, fiscalScope.FiscalYear, "CRN", clientCode, count: 1, cancellationToken,
                    fiscalScope.FiscalYearLabel, fiscalScope.CountryCode, fiscalScope.LegalEntityId);
                var creditNoteNumber = allocatedNumbers[0];

                var creditNote = CreditNote.Create(
                    clientId: request.ClientId,
                    originalInvoiceId: invoice.Id,
                    creditNoteNumber: creditNoteNumber,
                    issueDate: issueDate,
                    currency: invoice.Currency,
                    reason: request.Reason,
                    disputeId: request.DisputeId);

                foreach (var line in validatedLines)
                {
                    creditNote.AddLine(line);
                }

                await _dbContext.CreditNotes.AddAsync(creditNote, cancellationToken);
                await _dbContext.SaveChangesAsync(cancellationToken);

                _logger.LogInformation("Credit note '{CreditNoteNumber}' created for Invoice '{InvoiceNumber}'.", creditNote.CreditNoteNumber, invoice.InvoiceNumber);
                return MapToCreditNoteDto(creditNote);
            });
    }

    public async Task<CreditNoteDto> IssueCreditNoteAsync(
        Guid creditNoteId,
        CancellationToken cancellationToken = default)
    {
        var meta = await _dbContext.CreditNotes
            .AsNoTracking()
            .Where(c => c.Id == creditNoteId)
            .Select(c => new { c.Id, c.ClientId, c.OriginalInvoiceId, c.IssueDate })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(CreditNote), creditNoteId);

        return await _dbContext.ExecuteWithInvoiceSequenceLockAsync(
            clientId: meta.ClientId,
            fiscalYear: meta.IssueDate.Year,
            prefix: "CRN",
            invoiceId: meta.OriginalInvoiceId,
            cancellationToken: cancellationToken,
            action: async () =>
            {
                var creditNote = await _dbContext.CreditNotes
                    .Include(c => c.Lines)
                    .FirstOrDefaultAsync(c => c.Id == creditNoteId, cancellationToken)
                    ?? throw new EntityNotFoundException(nameof(CreditNote), creditNoteId);

                await _dbContext.ReloadTrackedEntityIfUnchangedAsync(creditNote, cancellationToken);
                creditNote.Issue();
                await _dbContext.SaveChangesAsync(cancellationToken);

                _logger.LogInformation("Credit note '{CreditNoteNumber}' formally issued.", creditNote.CreditNoteNumber);
                return MapToCreditNoteDto(creditNote);
            });
    }

    public async Task<CreditNoteDto> ApplyCreditNoteToInvoiceAsync(
        Guid creditNoteId,
        Guid invoiceId,
        decimal amount,
        CancellationToken cancellationToken = default)
    {
        var meta = await _dbContext.Invoices
            .AsNoTracking()
            .Where(i => i.Id == invoiceId)
            .Select(i => new { i.Id, i.ClientId, i.InvoiceDate })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(Invoice), invoiceId);

        return await _dbContext.ExecuteWithInvoiceSequenceLockAsync(
            clientId: meta.ClientId,
            fiscalYear: meta.InvoiceDate.Year,
            prefix: "INV",
            invoiceId: invoiceId,
            cancellationToken: cancellationToken,
            action: async () =>
            {
                var creditNote = await _dbContext.CreditNotes
                    .Include(c => c.Lines)
                    .FirstOrDefaultAsync(c => c.Id == creditNoteId, cancellationToken)
                    ?? throw new EntityNotFoundException(nameof(CreditNote), creditNoteId);

                var invoice = await _dbContext.Invoices
                    .Include(i => i.Lines)
                    .FirstOrDefaultAsync(i => i.Id == invoiceId, cancellationToken)
                    ?? throw new EntityNotFoundException(nameof(Invoice), invoiceId);

                await _dbContext.ReloadTrackedEntityIfUnchangedAsync(creditNote, cancellationToken);
                await _dbContext.ReloadTrackedEntityIfUnchangedAsync(invoice, cancellationToken);

                if (creditNote.ClientId != invoice.ClientId)
                {
                    throw new UnauthorizedException("Credit note and target invoice belong to different client tenants.");
                }

                if (!string.Equals(creditNote.Currency, invoice.Currency, StringComparison.OrdinalIgnoreCase))
                {
                    throw new ValidationException(nameof(amount), $"Currency mismatch: Credit note currency '{creditNote.Currency}' does not match invoice currency '{invoice.Currency}'.");
                }

                creditNote.Apply(amount);
                invoice.ApplyCredit(amount);

                await _dbContext.SaveChangesAsync(cancellationToken);

                _logger.LogInformation(
                    "Credit note '{CreditNoteNumber}' applied amount {Amount} to Invoice '{InvoiceNumber}'. Outstanding balance: {Balance}",
                    creditNote.CreditNoteNumber, amount, invoice.InvoiceNumber, invoice.OutstandingBalance);

                return MapToCreditNoteDto(creditNote);
            });
    }

    public async Task<CreditNoteDto> VoidCreditNoteAsync(
        Guid creditNoteId,
        string reason,
        CancellationToken cancellationToken = default)
    {
        var meta = await _dbContext.CreditNotes
            .AsNoTracking()
            .Where(c => c.Id == creditNoteId)
            .Select(c => new { c.Id, c.ClientId, c.OriginalInvoiceId, c.IssueDate })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(CreditNote), creditNoteId);

        return await _dbContext.ExecuteWithInvoiceSequenceLockAsync(
            clientId: meta.ClientId,
            fiscalYear: meta.IssueDate.Year,
            prefix: "CRN",
            invoiceId: meta.OriginalInvoiceId,
            cancellationToken: cancellationToken,
            action: async () =>
            {
                var creditNote = await _dbContext.CreditNotes
                    .Include(c => c.Lines)
                    .FirstOrDefaultAsync(c => c.Id == creditNoteId, cancellationToken)
                    ?? throw new EntityNotFoundException(nameof(CreditNote), creditNoteId);

                await _dbContext.ReloadTrackedEntityIfUnchangedAsync(creditNote, cancellationToken);
                creditNote.Void(reason);
                await _dbContext.SaveChangesAsync(cancellationToken);

                _logger.LogInformation("Credit note '{CreditNoteNumber}' voided. Reason: {Reason}", creditNote.CreditNoteNumber, reason);
                return MapToCreditNoteDto(creditNote);
            });
    }

    private static InvoiceDto MapToDto(Invoice i)
    {
        return new InvoiceDto(
            Id: i.Id,
            ClientId: i.ClientId,
            FacilityId: i.FacilityId,
            BillingPeriodId: i.BillingPeriodId,
            InvoiceNumber: i.InvoiceNumber,
            Status: i.Status,
            InvoiceDate: i.InvoiceDate,
            DueDate: i.DueDate,
            PaymentTermsDays: i.PaymentTermsDays,
            Currency: i.Currency,
            SubtotalAmount: i.SubtotalAmount,
            TaxRate: i.TaxRate,
            TaxAmount: i.TaxAmount,
            TotalAmount: i.TotalAmount,
            PaidAmount: i.PaidAmount,
            CreditedAmount: i.CreditedAmount,
            OutstandingBalance: i.OutstandingBalance,
            ApprovedAtUtc: i.ApprovedAtUtc,
            ApprovedByUserId: i.ApprovedByUserId,
            IssuedAtUtc: i.IssuedAtUtc,
            IssuedByUserId: i.IssuedByUserId,
            VoidedAtUtc: i.VoidedAtUtc,
            VoidedByUserId: i.VoidedByUserId,
            VoidReason: i.VoidReason,
            ReplacementInvoiceId: i.ReplacementInvoiceId,
            Notes: i.Notes,
            Lines: i.Lines.OrderBy(l => l.LineNumber).Select(l => new InvoiceLineDto(
                Id: l.Id,
                InvoiceId: l.InvoiceId,
                LineNumber: l.LineNumber,
                ChargeCategory: l.ChargeCategory,
                Description: l.Description,
                Quantity: l.Quantity,
                UnitOfMeasure: l.UnitOfMeasure,
                UnitPrice: l.UnitPrice,
                TotalAmount: l.TotalAmount,
                BillableActivityId: l.BillableActivityId,
                ActivityType: l.ActivityType,
                FacilityId: l.FacilityId,
                MetadataJson: l.MetadataJson)).ToList());
    }

    private static CreditNoteDto MapToCreditNoteDto(CreditNote c)
    {
        return new CreditNoteDto(
            Id: c.Id,
            ClientId: c.ClientId,
            OriginalInvoiceId: c.OriginalInvoiceId,
            DisputeId: c.DisputeId,
            CreditNoteNumber: c.CreditNoteNumber,
            Status: c.Status,
            IssueDate: c.IssueDate,
            Currency: c.Currency,
            TotalAmount: c.TotalAmount,
            AllocatedAmount: c.AllocatedAmount,
            UnallocatedAmount: c.UnallocatedAmount,
            Reason: c.Reason,
            VoidReason: c.VoidReason);
    }
}
