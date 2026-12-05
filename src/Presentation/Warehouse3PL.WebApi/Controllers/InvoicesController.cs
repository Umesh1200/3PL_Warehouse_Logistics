using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Billing;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure.Authorization;

namespace Warehouse3PL.WebApi.Controllers;

[Authorize]
[Route("api/v1/invoices")]
[Tags("Invoices")]
public sealed class InvoicesController : BaseApiController
{
    private readonly IInvoiceService _invoiceService;
    private readonly IDisputeManagementService _disputeService;
    private readonly IApplicationDbContext _db;
    private readonly BillingAuthorization _auth;

    public InvoicesController(
        IInvoiceService invoiceService,
        IDisputeManagementService disputeService,
        IApplicationDbContext db,
        BillingAuthorization auth)
    {
        _invoiceService = invoiceService;
        _disputeService = disputeService;
        _db = db;
        _auth = auth;
    }

    public sealed record VoidInvoiceApiRequest(string Reason, Guid? ReplacementInvoiceId = null);
    public sealed record CreateCreditNoteApiRequest(
        string Reason,
        IReadOnlyList<CreditNoteLineDto> Lines,
        DateTime? IssueDate = null,
        Guid? DisputeId = null);
    public sealed record ApplyCreditNoteApiRequest(Guid InvoiceId, decimal Amount);
    public sealed record VoidCreditNoteApiRequest(string Reason);
    public sealed record SubmitDisputeApiRequest(
        DisputeReasonCode ReasonCode,
        string ReasonDescription,
        decimal DisputedAmount,
        Guid? InvoiceLineId = null);
    public sealed record ReviewDisputeApiRequest(string? ReviewNotes = null);
    public sealed record ResolveDisputeApiRequest(
        bool Accept,
        string? ResolutionNotes = null,
        decimal? ApprovedCreditAmount = null);

    [HttpGet]
    [HasPermission(Permissions.Billing.View)]
    [ProducesResponseType(typeof(IReadOnlyList<InvoiceDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<InvoiceDto>>> List(
        [FromQuery] Guid? clientId = null,
        [FromQuery] Guid? facilityId = null,
        [FromQuery] Guid? billingPeriodId = null,
        [FromQuery] InvoiceStatus? status = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        var scope = await _auth.AuthorizeClientOperationAsync(
            clientId, facilityId, BillingAccessMode.Read, requireClientId: true, cancellationToken: cancellationToken);

        return Ok(await _invoiceService.GetInvoicesAsync(
            scope.ScopedClientId!.Value,
            scope.ScopedFacilityId,
            billingPeriodId,
            status,
            page,
            pageSize,
            cancellationToken));
    }

    [HttpGet("{invoiceId:guid}")]
    [HasPermission(Permissions.Billing.View)]
    [ProducesResponseType(typeof(InvoiceDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<InvoiceDto>> GetById(Guid invoiceId, CancellationToken cancellationToken)
    {
        var header = await _db.Invoices.AsNoTracking()
            .Where(i => i.Id == invoiceId)
            .Select(i => new { i.Id, i.ClientId, i.FacilityId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(Invoice), invoiceId);

        var scope = await _auth.AuthorizeClientOperationAsync(
            header.ClientId, header.FacilityId, BillingAccessMode.Read, requireClientId: true, cancellationToken: cancellationToken);
        EnsureResourceFacilityMatchesScope(scope, header.FacilityId, "invoice");

        var dto = await _invoiceService.GetInvoiceByIdAsync(invoiceId, cancellationToken);
        return dto == null ? NotFound() : Ok(dto);
    }

    [HttpPost("{invoiceId:guid}/approve")]
    [HasPermission(Permissions.Billing.GenerateInvoices)]
    [ProducesResponseType(typeof(InvoiceDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<InvoiceDto>> Approve(Guid invoiceId, CancellationToken cancellationToken)
    {
        var header = await _db.Invoices.AsNoTracking()
            .Where(i => i.Id == invoiceId)
            .Select(i => new { i.Id, i.ClientId, i.FacilityId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(Invoice), invoiceId);

        var scope = await _auth.AuthorizeClientOperationAsync(
            header.ClientId, header.FacilityId, BillingAccessMode.ExecuteBilling,
            requireClientId: true, allowClientWideForScopedStaffMutation: false, cancellationToken: cancellationToken);

        return Ok(await _invoiceService.ApproveInvoiceAsync(invoiceId, scope.Caller.UserId, cancellationToken));
    }

    [HttpPost("{invoiceId:guid}/issue")]
    [HasPermission(Permissions.Billing.GenerateInvoices)]
    [ProducesResponseType(typeof(InvoiceDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<InvoiceDto>> Issue(Guid invoiceId, CancellationToken cancellationToken)
    {
        var header = await _db.Invoices.AsNoTracking()
            .Where(i => i.Id == invoiceId)
            .Select(i => new { i.Id, i.ClientId, i.FacilityId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(Invoice), invoiceId);

        var scope = await _auth.AuthorizeClientOperationAsync(
            header.ClientId, header.FacilityId, BillingAccessMode.ExecuteBilling,
            requireClientId: true, allowClientWideForScopedStaffMutation: false, cancellationToken: cancellationToken);

        return Ok(await _invoiceService.IssueInvoiceAsync(invoiceId, scope.Caller.UserId, cancellationToken));
    }

    [HttpPost("{invoiceId:guid}/void")]
    [HasPermission(Permissions.Billing.GenerateInvoices)]
    [ProducesResponseType(typeof(InvoiceDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<InvoiceDto>> Void(
        Guid invoiceId,
        [FromBody] VoidInvoiceApiRequest request,
        CancellationToken cancellationToken)
    {
        var header = await _db.Invoices.AsNoTracking()
            .Where(i => i.Id == invoiceId)
            .Select(i => new { i.Id, i.ClientId, i.FacilityId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(Invoice), invoiceId);

        var scope = await _auth.AuthorizeClientOperationAsync(
            header.ClientId, header.FacilityId, BillingAccessMode.ExecuteBilling,
            requireClientId: true, allowClientWideForScopedStaffMutation: false, cancellationToken: cancellationToken);

        if (request.ReplacementInvoiceId.HasValue)
        {
            var repHeader = await _db.Invoices.AsNoTracking()
                .Where(i => i.Id == request.ReplacementInvoiceId.Value)
                .Select(i => new { i.Id, i.ClientId, i.FacilityId })
                .FirstOrDefaultAsync(cancellationToken)
                ?? throw new EntityNotFoundException(nameof(Invoice), request.ReplacementInvoiceId.Value);

            await _auth.AuthorizeClientOperationAsync(
                repHeader.ClientId, repHeader.FacilityId, BillingAccessMode.ExecuteBilling,
                requireClientId: true, allowClientWideForScopedStaffMutation: false, cancellationToken: cancellationToken);
        }

        return Ok(await _invoiceService.VoidInvoiceAsync(
            invoiceId, scope.Caller.UserId, request.Reason, request.ReplacementInvoiceId, cancellationToken));
    }

    [HttpGet("credit-notes")]
    [HasPermission(Permissions.Billing.View)]
    [ProducesResponseType(typeof(IReadOnlyList<CreditNoteDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<CreditNoteDto>>> ListCreditNotes(
        [FromQuery] Guid? clientId = null,
        [FromQuery] Guid? facilityId = null,
        [FromQuery] Guid? originalInvoiceId = null,
        [FromQuery] CreditNoteStatus? status = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        if (originalInvoiceId.HasValue)
        {
            var inv = await _db.Invoices.AsNoTracking()
                .Where(i => i.Id == originalInvoiceId.Value)
                .Select(i => new { i.ClientId, i.FacilityId })
                .FirstOrDefaultAsync(cancellationToken)
                ?? throw new EntityNotFoundException(nameof(Invoice), originalInvoiceId.Value);

            if (clientId.HasValue && clientId.Value != inv.ClientId)
            {
                throw new ForbiddenException("Requested ClientId does not match the original invoice's client.");
            }
            if (facilityId.HasValue && inv.FacilityId.HasValue && facilityId.Value != inv.FacilityId.Value)
            {
                throw new ForbiddenException("Requested FacilityId does not match the original invoice's facility.");
            }

            clientId ??= inv.ClientId;
            facilityId ??= inv.FacilityId;
        }

        var scope = await _auth.AuthorizeClientOperationAsync(
            clientId, facilityId, BillingAccessMode.Read, requireClientId: true, cancellationToken: cancellationToken);
        if (originalInvoiceId.HasValue)
        {
            EnsureResourceFacilityMatchesScope(scope, facilityId, "credit-note");
        }

        return Ok(await _invoiceService.GetCreditNotesAsync(
            scope.ScopedClientId!.Value, originalInvoiceId, status, page, pageSize, cancellationToken, scope.ScopedFacilityId));
    }

    [HttpGet("credit-notes/{creditNoteId:guid}")]
    [HasPermission(Permissions.Billing.View)]
    [ProducesResponseType(typeof(CreditNoteDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<CreditNoteDto>> GetCreditNoteById(Guid creditNoteId, CancellationToken cancellationToken)
    {
        var header = await _db.CreditNotes.AsNoTracking()
            .Where(c => c.Id == creditNoteId)
            .Select(c => new { c.Id, c.ClientId, c.OriginalInvoice.FacilityId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(CreditNote), creditNoteId);

        var scope = await _auth.AuthorizeClientOperationAsync(
            header.ClientId, header.FacilityId, BillingAccessMode.Read, requireClientId: true, cancellationToken: cancellationToken);
        EnsureResourceFacilityMatchesScope(scope, header.FacilityId, "credit note");

        var dto = await _invoiceService.GetCreditNoteByIdAsync(creditNoteId, cancellationToken);
        return dto == null ? NotFound() : Ok(dto);
    }

    [HttpPost("{invoiceId:guid}/credit-notes")]
    [HasPermission(Permissions.Billing.GenerateInvoices)]
    [ProducesResponseType(typeof(CreditNoteDto), StatusCodes.Status201Created)]
    public async Task<ActionResult<CreditNoteDto>> CreateCreditNote(
        Guid invoiceId,
        [FromBody] CreateCreditNoteApiRequest request,
        CancellationToken cancellationToken)
    {
        var header = await _db.Invoices.AsNoTracking()
            .Where(i => i.Id == invoiceId)
            .Select(i => new { i.Id, i.ClientId, i.FacilityId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(Invoice), invoiceId);

        var scope = await _auth.AuthorizeClientOperationAsync(
            header.ClientId, header.FacilityId, BillingAccessMode.ExecuteBilling,
            requireClientId: true, allowClientWideForScopedStaffMutation: false, cancellationToken: cancellationToken);

        var created = await _invoiceService.CreateCreditNoteAsync(new CreateCreditNoteRequest(
            ClientId: scope.ScopedClientId!.Value,
            OriginalInvoiceId: invoiceId,
            Reason: request.Reason,
            Lines: request.Lines,
            IssueDate: request.IssueDate,
            DisputeId: request.DisputeId), cancellationToken);

        return CreatedAtAction(nameof(GetCreditNoteById), new { creditNoteId = created.Id }, created);
    }

    [HttpPost("credit-notes/{creditNoteId:guid}/issue")]
    [HasPermission(Permissions.Billing.GenerateInvoices)]
    [ProducesResponseType(typeof(CreditNoteDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<CreditNoteDto>> IssueCreditNote(Guid creditNoteId, CancellationToken cancellationToken)
    {
        var header = await _db.CreditNotes.AsNoTracking()
            .Where(c => c.Id == creditNoteId)
            .Select(c => new { c.Id, c.ClientId, c.OriginalInvoice.FacilityId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(CreditNote), creditNoteId);

        await _auth.AuthorizeClientOperationAsync(
            header.ClientId, header.FacilityId, BillingAccessMode.ExecuteBilling,
            requireClientId: true, allowClientWideForScopedStaffMutation: false, cancellationToken: cancellationToken);

        return Ok(await _invoiceService.IssueCreditNoteAsync(creditNoteId, cancellationToken));
    }

    [HttpPost("credit-notes/{creditNoteId:guid}/apply")]
    [HasPermission(Permissions.Billing.GenerateInvoices)]
    [ProducesResponseType(typeof(CreditNoteDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<CreditNoteDto>> ApplyCreditNote(
        Guid creditNoteId,
        [FromBody] ApplyCreditNoteApiRequest request,
        CancellationToken cancellationToken)
    {
        var cnHeader = await _db.CreditNotes.AsNoTracking()
            .Where(c => c.Id == creditNoteId)
            .Select(c => new { c.Id, c.ClientId, c.OriginalInvoice.FacilityId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(CreditNote), creditNoteId);

        var invHeader = await _db.Invoices.AsNoTracking()
            .Where(i => i.Id == request.InvoiceId)
            .Select(i => new { i.Id, i.ClientId, i.FacilityId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(Invoice), request.InvoiceId);

        await _auth.AuthorizeClientOperationAsync(
            cnHeader.ClientId, cnHeader.FacilityId, BillingAccessMode.ExecuteBilling,
            requireClientId: true, allowClientWideForScopedStaffMutation: false, cancellationToken: cancellationToken);

        await _auth.AuthorizeClientOperationAsync(
            invHeader.ClientId, invHeader.FacilityId, BillingAccessMode.ExecuteBilling,
            requireClientId: true, allowClientWideForScopedStaffMutation: false, cancellationToken: cancellationToken);

        if (cnHeader.ClientId != invHeader.ClientId)
        {
            throw new ForbiddenException("Credit note and target invoice belong to different client tenants.");
        }

        return Ok(await _invoiceService.ApplyCreditNoteToInvoiceAsync(
            creditNoteId, request.InvoiceId, request.Amount, cancellationToken));
    }

    [HttpPost("credit-notes/{creditNoteId:guid}/void")]
    [HasPermission(Permissions.Billing.GenerateInvoices)]
    [ProducesResponseType(typeof(CreditNoteDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<CreditNoteDto>> VoidCreditNote(
        Guid creditNoteId,
        [FromBody] VoidCreditNoteApiRequest request,
        CancellationToken cancellationToken)
    {
        var header = await _db.CreditNotes.AsNoTracking()
            .Where(c => c.Id == creditNoteId)
            .Select(c => new { c.Id, c.ClientId, c.OriginalInvoice.FacilityId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(CreditNote), creditNoteId);

        await _auth.AuthorizeClientOperationAsync(
            header.ClientId, header.FacilityId, BillingAccessMode.ExecuteBilling,
            requireClientId: true, allowClientWideForScopedStaffMutation: false, cancellationToken: cancellationToken);

        return Ok(await _invoiceService.VoidCreditNoteAsync(creditNoteId, request.Reason, cancellationToken));
    }

    [HttpGet("{invoiceId:guid}/disputes")]
    [HasPermission(Permissions.Billing.View)]
    [ProducesResponseType(typeof(IReadOnlyList<InvoiceDisputeDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<InvoiceDisputeDto>>> ListDisputes(
        Guid invoiceId,
        [FromQuery] DisputeStatus? status = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        var header = await _db.Invoices.AsNoTracking()
            .Where(i => i.Id == invoiceId)
            .Select(i => new { i.Id, i.ClientId, i.FacilityId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(Invoice), invoiceId);

        var scope = await _auth.AuthorizeClientOperationAsync(
            header.ClientId, header.FacilityId, BillingAccessMode.Read, requireClientId: true, cancellationToken: cancellationToken);
        EnsureResourceFacilityMatchesScope(scope, header.FacilityId, "invoice dispute");

        return Ok(await _disputeService.GetDisputesAsync(
            scope.ScopedClientId!.Value, invoiceId, status, page, pageSize, cancellationToken));
    }

    [HttpGet("disputes/{disputeId:guid}")]
    [HasPermission(Permissions.Billing.View)]
    [ProducesResponseType(typeof(InvoiceDisputeDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<InvoiceDisputeDto>> GetDisputeById(Guid disputeId, CancellationToken cancellationToken)
    {
        var header = await _db.InvoiceDisputes.AsNoTracking()
            .Where(d => d.Id == disputeId)
            .Select(d => new { d.Id, d.ClientId, d.Invoice.FacilityId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(InvoiceDispute), disputeId);

        var scope = await _auth.AuthorizeClientOperationAsync(
            header.ClientId, header.FacilityId, BillingAccessMode.Read, requireClientId: true, cancellationToken: cancellationToken);
        EnsureResourceFacilityMatchesScope(scope, header.FacilityId, "invoice dispute");

        var dto = await _disputeService.GetDisputeByIdAsync(disputeId, cancellationToken);
        return dto == null ? NotFound() : Ok(dto);
    }

    [HttpPost("{invoiceId:guid}/disputes")]
    [HasPermission(Permissions.Billing.GenerateInvoices)]
    [ProducesResponseType(typeof(InvoiceDisputeDto), StatusCodes.Status201Created)]
    public async Task<ActionResult<InvoiceDisputeDto>> SubmitDispute(
        Guid invoiceId,
        [FromBody] SubmitDisputeApiRequest request,
        CancellationToken cancellationToken)
    {
        var header = await _db.Invoices.AsNoTracking()
            .Where(i => i.Id == invoiceId)
            .Select(i => new { i.Id, i.ClientId, i.FacilityId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(Invoice), invoiceId);

        var scope = await _auth.AuthorizeClientOperationAsync(
            header.ClientId, header.FacilityId, BillingAccessMode.ExecuteBilling,
            requireClientId: true, allowClientWideForScopedStaffMutation: false, cancellationToken: cancellationToken);

        var created = await _disputeService.SubmitDisputeAsync(new SubmitDisputeRequest(
            ClientId: scope.ScopedClientId!.Value,
            InvoiceId: invoiceId,
            DisputedAmount: request.DisputedAmount,
            ReasonCode: request.ReasonCode,
            ReasonDescription: request.ReasonDescription,
            SubmittedByUserId: scope.Caller.UserId,
            InvoiceLineId: request.InvoiceLineId), cancellationToken);

        return CreatedAtAction(nameof(GetDisputeById), new { disputeId = created.Id }, created);
    }

    [HttpPost("disputes/{disputeId:guid}/review")]
    [HasPermission(Permissions.Billing.GenerateInvoices)]
    [ProducesResponseType(typeof(InvoiceDisputeDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<InvoiceDisputeDto>> ReviewDispute(
        Guid disputeId,
        [FromBody] ReviewDisputeApiRequest? request,
        CancellationToken cancellationToken)
    {
        var header = await _db.InvoiceDisputes.AsNoTracking()
            .Where(d => d.Id == disputeId)
            .Select(d => new { d.Id, d.ClientId, d.Invoice.FacilityId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(InvoiceDispute), disputeId);

        var scope = await _auth.AuthorizeClientOperationAsync(
            header.ClientId, header.FacilityId, BillingAccessMode.ExecuteBilling,
            requireClientId: true, allowClientWideForScopedStaffMutation: false, cancellationToken: cancellationToken);

        return Ok(await _disputeService.ReviewDisputeAsync(new ReviewDisputeRequest(
            DisputeId: disputeId,
            ReviewedByUserId: scope.Caller.UserId,
            ReviewNotes: request?.ReviewNotes ?? string.Empty), cancellationToken));
    }

    [HttpPost("disputes/{disputeId:guid}/resolve")]
    [HasPermission(Permissions.Billing.GenerateInvoices)]
    [ProducesResponseType(typeof(InvoiceDisputeDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<InvoiceDisputeDto>> ResolveDispute(
        Guid disputeId,
        [FromBody] ResolveDisputeApiRequest request,
        CancellationToken cancellationToken)
    {
        var header = await _db.InvoiceDisputes.AsNoTracking()
            .Where(d => d.Id == disputeId)
            .Select(d => new { d.Id, d.ClientId, d.Invoice.FacilityId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(InvoiceDispute), disputeId);

        var scope = await _auth.AuthorizeClientOperationAsync(
            header.ClientId, header.FacilityId, BillingAccessMode.ExecuteBilling,
            requireClientId: true, allowClientWideForScopedStaffMutation: false, cancellationToken: cancellationToken);

        return Ok(await _disputeService.ResolveDisputeAsync(new ResolveDisputeRequest(
            DisputeId: disputeId,
            ResolvedByUserId: scope.Caller.UserId,
            Accept: request.Accept,
            ApprovedCreditAmount: request.ApprovedCreditAmount,
            ResolutionNotes: request.ResolutionNotes ?? string.Empty), cancellationToken));
    }

    private static void EnsureResourceFacilityMatchesScope(
        BillingAuthorization.AuthorizedScope scope,
        Guid? resourceFacilityId,
        string resourceName)
    {
        if (scope.Caller.UserType == UserType.Staff && !scope.Caller.IsSuperAdmin &&
            (!resourceFacilityId.HasValue || resourceFacilityId.Value != scope.ScopedFacilityId))
        {
            throw new ForbiddenException(
                $"Facility-scoped Staff cannot access client-wide or cross-facility {resourceName} resources; platform-wide administration is required.");
        }
    }
}
