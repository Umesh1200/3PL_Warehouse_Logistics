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
[Route("api/v1/payments")]
[Tags("Payments")]
public sealed class PaymentsController : BaseApiController
{
    private readonly IAccountsReceivableService _arService;
    private readonly IApplicationDbContext _db;
    private readonly BillingAuthorization _auth;

    public PaymentsController(
        IAccountsReceivableService arService,
        IApplicationDbContext db,
        BillingAuthorization auth)
    {
        _arService = arService;
        _db = db;
        _auth = auth;
    }

    public sealed record AllocatePaymentApiRequest(Guid InvoiceId, decimal Amount, string? Notes = null);
    public sealed record ReversePaymentApiRequest(string Reason);

    [HttpGet]
    [HasPermission(Permissions.Billing.View)]
    [ProducesResponseType(typeof(IReadOnlyList<CustomerPaymentDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<CustomerPaymentDto>>> List(
        [FromQuery] Guid? clientId = null,
        [FromQuery] string? currency = null,
        [FromQuery] bool? isReversed = null,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        var scope = await _auth.AuthorizeClientOperationAsync(
            clientId, null, BillingAccessMode.Read, requireClientId: true, cancellationToken: cancellationToken);
        EnsureClientWidePaymentReadAuthorized(scope);

        return Ok(await _arService.GetPaymentsAsync(
            scope.ScopedClientId!.Value, currency, isReversed, page, pageSize, cancellationToken));
    }

    [HttpGet("{paymentId:guid}")]
    [HasPermission(Permissions.Billing.View)]
    [ProducesResponseType(typeof(CustomerPaymentDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<CustomerPaymentDto>> GetById(Guid paymentId, CancellationToken cancellationToken)
    {
        var header = await _db.CustomerPayments.AsNoTracking()
            .Where(p => p.Id == paymentId)
            .Select(p => new { p.Id, p.ClientId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(CustomerPayment), paymentId);

        var scope = await _auth.AuthorizeClientOperationAsync(
            header.ClientId, null, BillingAccessMode.Read, requireClientId: true, cancellationToken: cancellationToken);
        EnsureClientWidePaymentReadAuthorized(scope);

        var dto = await _arService.GetPaymentByIdAsync(paymentId, cancellationToken);
        return dto == null ? NotFound() : Ok(dto);
    }

    [HttpPost]
    [HasPermission(Permissions.Billing.GenerateInvoices)]
    [ProducesResponseType(typeof(CustomerPaymentDto), StatusCodes.Status201Created)]
    public async Task<ActionResult<CustomerPaymentDto>> RecordPayment(
        [FromBody] RecordCustomerPaymentRequest request,
        CancellationToken cancellationToken)
    {
        var scope = await _auth.AuthorizeClientOperationAsync(
            request.ClientId, null, BillingAccessMode.ExecuteBilling,
            requireClientId: true, allowClientWideForScopedStaffMutation: false, cancellationToken: cancellationToken);

        var scopedRequest = request with { ClientId = scope.ScopedClientId!.Value };
        var created = await _arService.RecordPaymentAsync(scopedRequest, cancellationToken);
        return CreatedAtAction(nameof(GetById), new { paymentId = created.Id }, created);
    }

    [HttpPost("{paymentId:guid}/allocate")]
    [HasPermission(Permissions.Billing.GenerateInvoices)]
    [ProducesResponseType(typeof(PaymentAllocationDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<PaymentAllocationDto>> Allocate(
        Guid paymentId,
        [FromBody] AllocatePaymentApiRequest request,
        CancellationToken cancellationToken)
    {
        var paymentHeader = await _db.CustomerPayments.AsNoTracking()
            .Where(p => p.Id == paymentId)
            .Select(p => new { p.Id, p.ClientId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(CustomerPayment), paymentId);

        var invoiceHeader = await _db.Invoices.AsNoTracking()
            .Where(i => i.Id == request.InvoiceId)
            .Select(i => new { i.Id, i.ClientId, i.FacilityId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(Invoice), request.InvoiceId);

        if (paymentHeader.ClientId != invoiceHeader.ClientId)
        {
            throw new UnauthorizedException("Customer payment and target invoice belong to different client tenants.");
        }

        await _auth.AuthorizeClientOperationAsync(
            paymentHeader.ClientId, null, BillingAccessMode.ExecuteBilling,
            requireClientId: true, allowClientWideForScopedStaffMutation: false, cancellationToken: cancellationToken);

        await _auth.AuthorizeClientOperationAsync(
            invoiceHeader.ClientId, invoiceHeader.FacilityId, BillingAccessMode.ExecuteBilling,
            requireClientId: true, allowClientWideForScopedStaffMutation: false, cancellationToken: cancellationToken);

        return Ok(await _arService.AllocatePaymentAsync(
            paymentId, request.InvoiceId, request.Amount, request.Notes, cancellationToken));
    }

    [HttpPost("{paymentId:guid}/reverse")]
    [HasPermission(Permissions.Billing.GenerateInvoices)]
    [ProducesResponseType(typeof(CustomerPaymentDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<CustomerPaymentDto>> Reverse(
        Guid paymentId,
        [FromBody] ReversePaymentApiRequest request,
        CancellationToken cancellationToken)
    {
        var paymentHeader = await _db.CustomerPayments.AsNoTracking()
            .Where(p => p.Id == paymentId)
            .Select(p => new { p.Id, p.ClientId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(CustomerPayment), paymentId);

        await _auth.AuthorizeClientOperationAsync(
            paymentHeader.ClientId, null, BillingAccessMode.ExecuteBilling,
            requireClientId: true, allowClientWideForScopedStaffMutation: false, cancellationToken: cancellationToken);

        return Ok(await _arService.ReversePaymentAsync(paymentId, request.Reason, cancellationToken));
    }

    [HttpGet("statements")]
    [HasPermission(Permissions.Billing.View)]
    [ProducesResponseType(typeof(CustomerStatementDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<CustomerStatementDto>> GetStatement(
        [FromQuery] Guid? clientId = null,
        [FromQuery] DateTime? asOfDate = null,
        [FromQuery] string currency = "USD",
        CancellationToken cancellationToken = default)
    {
        var scope = await _auth.AuthorizeClientOperationAsync(
            clientId, null, BillingAccessMode.Read, requireClientId: true, cancellationToken: cancellationToken);
        EnsureClientWidePaymentReadAuthorized(scope);

        return Ok(await _arService.GetCustomerStatementAsync(
            scope.ScopedClientId!.Value, asOfDate, currency, cancellationToken));
    }

    private static void EnsureClientWidePaymentReadAuthorized(BillingAuthorization.AuthorizedScope scope)
    {
        if (scope.Caller.UserType == UserType.Staff && !scope.Caller.IsSuperAdmin)
        {
            throw new ForbiddenException(
                "Facility-scoped Staff cannot access client-wide payment or statement aggregates; platform-wide administration or Client self-service is required.");
        }
    }
}
