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
[Route("api/v1/cbms")]
[Tags("CBMS Statutory Readiness & Queue")]
public sealed class CbmsQueueController : BaseApiController
{
    private readonly ICbmsQueueService _cbmsService;
    private readonly IApplicationDbContext _db;
    private readonly BillingAuthorization _auth;

    public CbmsQueueController(
        ICbmsQueueService cbmsService,
        IApplicationDbContext db,
        BillingAuthorization auth)
    {
        _cbmsService = cbmsService;
        _db = db;
        _auth = auth;
    }

    public sealed record ReadyQueueEntryApiRequest(string? Notes = null);
    public sealed record HoldQueueEntryApiRequest(string Reason);
    public sealed record CancelQueueEntryApiRequest(string Reason);
    public sealed record RecoverQueueEntryApiRequest(string Reason);

    [HttpGet("readiness/invoices/{invoiceId:guid}")]
    [HasPermission(Permissions.Billing.View)]
    [ProducesResponseType(typeof(CbmsReadinessEvaluationDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<CbmsReadinessEvaluationDto>> EvaluateInvoiceReadiness(
        Guid invoiceId,
        CancellationToken cancellationToken)
    {
        var header = await _db.Invoices.AsNoTracking()
            .Where(i => i.Id == invoiceId)
            .Select(i => new { i.Id, i.ClientId, i.FacilityId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(Invoice), invoiceId);

        var scope = await _auth.AuthorizeClientOperationAsync(
            header.ClientId, header.FacilityId, BillingAccessMode.Read, requireClientId: true, cancellationToken: cancellationToken);
        EnsureResourceFacilityMatchesScope(scope, header.FacilityId, "invoice CBMS readiness");

        return Ok(await _cbmsService.EvaluateInvoiceReadinessAsync(invoiceId, cancellationToken));
    }

    [HttpGet("readiness/credit-notes/{creditNoteId:guid}")]
    [HasPermission(Permissions.Billing.View)]
    [ProducesResponseType(typeof(CbmsReadinessEvaluationDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<CbmsReadinessEvaluationDto>> EvaluateCreditNoteReadiness(
        Guid creditNoteId,
        CancellationToken cancellationToken)
    {
        var header = await _db.CreditNotes.AsNoTracking()
            .Where(c => c.Id == creditNoteId)
            .Select(c => new { c.Id, c.ClientId, c.OriginalInvoice.FacilityId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(CreditNote), creditNoteId);

        var scope = await _auth.AuthorizeClientOperationAsync(
            header.ClientId, header.FacilityId, BillingAccessMode.Read, requireClientId: true, cancellationToken: cancellationToken);
        EnsureResourceFacilityMatchesScope(scope, header.FacilityId, "credit-note CBMS readiness");

        return Ok(await _cbmsService.EvaluateCreditNoteReadinessAsync(creditNoteId, cancellationToken));
    }

    [HttpGet("queue")]
    [HasPermission(Permissions.Billing.View)]
    [ProducesResponseType(typeof(IReadOnlyList<CbmsQueueEntryDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<CbmsQueueEntryDto>>> ListQueue(
        [FromQuery] Guid? clientId = null,
        [FromQuery] Guid? facilityId = null,
        [FromQuery] CbmsDocumentType? documentType = null,
        [FromQuery] CbmsQueueStatus? status = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        var scope = await _auth.AuthorizeClientOperationAsync(
            clientId, facilityId, BillingAccessMode.Read, requireClientId: true, cancellationToken: cancellationToken);

        return Ok(await _cbmsService.GetQueueEntriesAsync(
            scope.ScopedClientId!.Value,
            scope.ScopedFacilityId,
            documentType,
            status,
            page,
            pageSize,
            cancellationToken));
    }

    [HttpGet("queue/{queueEntryId:guid}")]
    [HasPermission(Permissions.Billing.View)]
    [ProducesResponseType(typeof(CbmsQueueEntryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<CbmsQueueEntryDto>> GetQueueEntryById(
        Guid queueEntryId,
        CancellationToken cancellationToken)
    {
        var header = await _db.CbmsStatutoryQueueEntries.AsNoTracking()
            .Where(e => e.Id == queueEntryId)
            .Select(e => new { e.Id, e.ClientId, e.FacilityId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(CbmsStatutoryQueueEntry), queueEntryId);

        var scope = await _auth.AuthorizeClientOperationAsync(
            header.ClientId, header.FacilityId, BillingAccessMode.Read, requireClientId: true, cancellationToken: cancellationToken);
        EnsureResourceFacilityMatchesScope(scope, header.FacilityId, "CBMS queue entry");

        var dto = await _cbmsService.GetQueueEntryByIdAsync(queueEntryId, cancellationToken);
        return dto == null ? NotFound() : Ok(dto);
    }

    [HttpPost("queue/{queueEntryId:guid}/ready")]
    [HasPermission(Permissions.Billing.GenerateInvoices)]
    [ProducesResponseType(typeof(CbmsQueueEntryDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<CbmsQueueEntryDto>> MarkReadyForDispatch(
        Guid queueEntryId,
        [FromBody] ReadyQueueEntryApiRequest? request,
        CancellationToken cancellationToken)
    {
        var header = await _db.CbmsStatutoryQueueEntries.AsNoTracking()
            .Where(e => e.Id == queueEntryId)
            .Select(e => new { e.Id, e.ClientId, e.FacilityId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(CbmsStatutoryQueueEntry), queueEntryId);

        var scope = await _auth.AuthorizeClientOperationAsync(
            header.ClientId, header.FacilityId, BillingAccessMode.ExecuteBilling,
            requireClientId: true, allowClientWideForScopedStaffMutation: false, cancellationToken: cancellationToken);

        return Ok(await _cbmsService.MarkReadyForDispatchAsync(queueEntryId, scope.Caller.UserId, request?.Notes, cancellationToken));
    }

    [HttpPost("queue/{queueEntryId:guid}/hold")]
    [HasPermission(Permissions.Billing.GenerateInvoices)]
    [ProducesResponseType(typeof(CbmsQueueEntryDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<CbmsQueueEntryDto>> PlaceOnHold(
        Guid queueEntryId,
        [FromBody] HoldQueueEntryApiRequest request,
        CancellationToken cancellationToken)
    {
        var header = await _db.CbmsStatutoryQueueEntries.AsNoTracking()
            .Where(e => e.Id == queueEntryId)
            .Select(e => new { e.Id, e.ClientId, e.FacilityId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(CbmsStatutoryQueueEntry), queueEntryId);

        var scope = await _auth.AuthorizeClientOperationAsync(
            header.ClientId, header.FacilityId, BillingAccessMode.ExecuteBilling,
            requireClientId: true, allowClientWideForScopedStaffMutation: false, cancellationToken: cancellationToken);

        return Ok(await _cbmsService.PlaceOnHoldAsync(queueEntryId, scope.Caller.UserId, request.Reason, cancellationToken));
    }

    [HttpPost("queue/{queueEntryId:guid}/cancel")]
    [HasPermission(Permissions.Billing.GenerateInvoices)]
    [ProducesResponseType(typeof(CbmsQueueEntryDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<CbmsQueueEntryDto>> Cancel(
        Guid queueEntryId,
        [FromBody] CancelQueueEntryApiRequest request,
        CancellationToken cancellationToken)
    {
        var header = await _db.CbmsStatutoryQueueEntries.AsNoTracking()
            .Where(e => e.Id == queueEntryId)
            .Select(e => new { e.Id, e.ClientId, e.FacilityId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(CbmsStatutoryQueueEntry), queueEntryId);

        var scope = await _auth.AuthorizeClientOperationAsync(
            header.ClientId, header.FacilityId, BillingAccessMode.ExecuteBilling,
            requireClientId: true, allowClientWideForScopedStaffMutation: false, cancellationToken: cancellationToken);

        return Ok(await _cbmsService.CancelQueueEntryAsync(queueEntryId, scope.Caller.UserId, request.Reason, cancellationToken));
    }

    [HttpPost("queue/{queueEntryId:guid}/recover")]
    [HasPermission(Permissions.Billing.GenerateInvoices)]
    [ProducesResponseType(typeof(CbmsQueueEntryDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<CbmsQueueEntryDto>> Recover(
        Guid queueEntryId,
        [FromBody] RecoverQueueEntryApiRequest request,
        CancellationToken cancellationToken)
    {
        var header = await _db.CbmsStatutoryQueueEntries.AsNoTracking()
            .Where(e => e.Id == queueEntryId)
            .Select(e => new { e.Id, e.ClientId, e.FacilityId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(CbmsStatutoryQueueEntry), queueEntryId);

        var scope = await _auth.AuthorizeClientOperationAsync(
            header.ClientId, header.FacilityId, BillingAccessMode.ExecuteBilling,
            requireClientId: true, allowClientWideForScopedStaffMutation: false, cancellationToken: cancellationToken);

        return Ok(await _cbmsService.RecoverQueueEntryAsync(queueEntryId, scope.Caller.UserId, request.Reason, cancellationToken));
    }

    [HttpPost("reconcile/invoices/{invoiceId:guid}")]
    [HasPermission(Permissions.Billing.GenerateInvoices)]
    [ProducesResponseType(typeof(CbmsQueueEntryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<ActionResult<CbmsQueueEntryDto>> ReconcileInvoice(
        Guid invoiceId,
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

        var result = await _cbmsService.ReconcileIssuedInvoiceAsync(invoiceId, scope.Caller.UserId, cancellationToken);
        return result == null ? NoContent() : Ok(result);
    }

    [HttpPost("reconcile/credit-notes/{creditNoteId:guid}")]
    [HasPermission(Permissions.Billing.GenerateInvoices)]
    [ProducesResponseType(typeof(CbmsQueueEntryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<ActionResult<CbmsQueueEntryDto>> ReconcileCreditNote(
        Guid creditNoteId,
        CancellationToken cancellationToken)
    {
        var header = await _db.CreditNotes.AsNoTracking()
            .Where(c => c.Id == creditNoteId)
            .Select(c => new { c.Id, c.ClientId, c.OriginalInvoice.FacilityId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(CreditNote), creditNoteId);

        var scope = await _auth.AuthorizeClientOperationAsync(
            header.ClientId, header.FacilityId, BillingAccessMode.ExecuteBilling,
            requireClientId: true, allowClientWideForScopedStaffMutation: false, cancellationToken: cancellationToken);

        var result = await _cbmsService.ReconcileIssuedCreditNoteAsync(creditNoteId, scope.Caller.UserId, cancellationToken);
        return result == null ? NoContent() : Ok(result);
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
