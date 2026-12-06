using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Infrastructure.Authorization;

namespace Warehouse3PL.WebApi.Controllers;

[Authorize]
[Route("api/v1/carriers")]
[Tags("Carrier & Service Masters (MDM-4.1)")]
public sealed class CarriersController : BaseApiController
{
    private readonly ICarrierMasterService _carrierService;
    private readonly ICarrierAdapterFactory _adapterFactory;
    private readonly CarrierMasterAuthorization _auth;

    public CarriersController(
        ICarrierMasterService carrierService,
        ICarrierAdapterFactory adapterFactory,
        CarrierMasterAuthorization auth)
    {
        _carrierService = carrierService;
        _adapterFactory = adapterFactory;
        _auth = auth;
    }

    public sealed record LifecycleReasonRequest(string? Reason = null);
    public sealed record ServiceStatusRequest(bool IsActive);

    [HttpGet]
    [HasAnyPermission(Permissions.Dispatch.View, Permissions.Billing.View, Permissions.Billing.ManageRates)]
    [ProducesResponseType(typeof(IReadOnlyList<CarrierMasterDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<CarrierMasterDto>>> GetCarriers(
        [FromQuery] string? countryCode = null,
        [FromQuery] Guid? facilityId = null,
        [FromQuery] Guid? clientId = null,
        [FromQuery] CarrierMasterStatus? status = null,
        [FromQuery] bool? isActive = null,
        [FromQuery] string? searchTerm = null,
        CancellationToken cancellationToken = default)
    {
        var scope = await _auth.AuthorizeReadAsync(clientId, facilityId, cancellationToken);
        var result = await _carrierService.GetCarriersAsync(
            countryCode, scope.ScopedFacilityId, scope.ScopedClientId, status, isActive, searchTerm, cancellationToken);
        return Ok(result.Where(c => _auth.CanReadScopedRecord(scope, c.FacilityId, c.ClientId)).ToList());
    }

    [HttpGet("{id:guid}")]
    [HasAnyPermission(Permissions.Dispatch.View, Permissions.Billing.View, Permissions.Billing.ManageRates)]
    [ProducesResponseType(typeof(CarrierMasterDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<CarrierMasterDto>> GetCarrierById(Guid id, CancellationToken cancellationToken = default)
    {
        var scope = await _auth.AuthorizeReadAsync(null, null, cancellationToken);
        var result = await _carrierService.GetCarrierByIdAsync(id, cancellationToken);
        if (result == null) return NotFound();
        _auth.EnsureCanReadScopedRecord(scope, result.FacilityId, result.ClientId, "CarrierMaster");
        return Ok(result);
    }

    [HttpPost]
    [HasAnyPermission(Permissions.Dispatch.ManageRuns, Permissions.Billing.ManageRates, Permissions.Global.ComplianceManage)]
    [ProducesResponseType(typeof(CarrierMasterDto), StatusCodes.Status201Created)]
    public async Task<ActionResult<CarrierMasterDto>> CreateCarrier(
        [FromBody] CreateCarrierMasterRequest request,
        CancellationToken cancellationToken = default)
    {
        await _auth.AuthorizeWriteAsync(request.ClientId, request.FacilityId, cancellationToken);
        var created = await _carrierService.CreateCarrierAsync(request, cancellationToken);
        return CreatedAtAction(nameof(GetCarrierById), new { id = created.Id }, created);
    }

    [HttpPut("{id:guid}")]
    [HasAnyPermission(Permissions.Dispatch.ManageRuns, Permissions.Billing.ManageRates, Permissions.Global.ComplianceManage)]
    [ProducesResponseType(typeof(CarrierMasterDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<CarrierMasterDto>> UpdateCarrier(
        Guid id,
        [FromBody] UpdateCarrierMasterRequest request,
        CancellationToken cancellationToken = default)
    {
        var existing = await _carrierService.GetCarrierByIdAsync(id, cancellationToken);
        if (existing == null) return NotFound();
        await _auth.AuthorizeWriteAsync(existing.ClientId, existing.FacilityId, cancellationToken);
        await _auth.AuthorizeWriteAsync(request.ClientId, request.FacilityId, cancellationToken);
        return Ok(await _carrierService.UpdateCarrierAsync(id, request, cancellationToken));
    }

    [HttpPost("{id:guid}/activate")]
    [HasAnyPermission(Permissions.Dispatch.ManageRuns, Permissions.Billing.ManageRates, Permissions.Global.ComplianceManage)]
    [ProducesResponseType(typeof(CarrierMasterDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<CarrierMasterDto>> ActivateCarrier(Guid id, CancellationToken cancellationToken = default)
    {
        var existing = await _carrierService.GetCarrierByIdAsync(id, cancellationToken);
        if (existing == null) return NotFound();
        await _auth.AuthorizeWriteAsync(existing.ClientId, existing.FacilityId, cancellationToken);
        return Ok(await _carrierService.ActivateCarrierAsync(id, cancellationToken));
    }

    [HttpPost("{id:guid}/suspend")]
    [HasAnyPermission(Permissions.Dispatch.ManageRuns, Permissions.Billing.ManageRates, Permissions.Global.ComplianceManage)]
    [ProducesResponseType(typeof(CarrierMasterDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<CarrierMasterDto>> SuspendCarrier(
        Guid id,
        [FromBody] LifecycleReasonRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        var existing = await _carrierService.GetCarrierByIdAsync(id, cancellationToken);
        if (existing == null) return NotFound();
        await _auth.AuthorizeWriteAsync(existing.ClientId, existing.FacilityId, cancellationToken);
        return Ok(await _carrierService.SuspendCarrierAsync(id, request?.Reason, cancellationToken));
    }

    [HttpPost("{id:guid}/retire")]
    [HasAnyPermission(Permissions.Dispatch.ManageRuns, Permissions.Billing.ManageRates, Permissions.Global.ComplianceManage)]
    [ProducesResponseType(typeof(CarrierMasterDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<CarrierMasterDto>> RetireCarrier(
        Guid id,
        [FromBody] LifecycleReasonRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        var existing = await _carrierService.GetCarrierByIdAsync(id, cancellationToken);
        if (existing == null) return NotFound();
        await _auth.AuthorizeWriteAsync(existing.ClientId, existing.FacilityId, cancellationToken);
        return Ok(await _carrierService.RetireCarrierAsync(id, request?.Reason, cancellationToken));
    }

    [HttpPost("{id:guid}/services")]
    [HasAnyPermission(Permissions.Dispatch.ManageRuns, Permissions.Billing.ManageRates, Permissions.Global.ComplianceManage)]
    [ProducesResponseType(typeof(CarrierServiceDto), StatusCodes.Status201Created)]
    public async Task<ActionResult<CarrierServiceDto>> AddService(
        Guid id,
        [FromBody] UpsertCarrierServiceRequest request,
        CancellationToken cancellationToken = default)
    {
        var parent = await _carrierService.GetCarrierByIdAsync(id, cancellationToken);
        if (parent == null) return NotFound();
        await _auth.AuthorizeWriteAsync(parent.ClientId, parent.FacilityId, cancellationToken);
        var created = await _carrierService.AddServiceAsync(id, request, cancellationToken);
        return StatusCode(StatusCodes.Status201Created, created);
    }

    [HttpPut("{id:guid}/services/{serviceId:guid}")]
    [HasAnyPermission(Permissions.Dispatch.ManageRuns, Permissions.Billing.ManageRates, Permissions.Global.ComplianceManage)]
    [ProducesResponseType(typeof(CarrierServiceDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<CarrierServiceDto>> UpdateService(
        Guid id,
        Guid serviceId,
        [FromBody] UpsertCarrierServiceRequest request,
        CancellationToken cancellationToken = default)
    {
        var parent = await _carrierService.GetCarrierByIdAsync(id, cancellationToken);
        if (parent == null) return NotFound();
        await _auth.AuthorizeWriteAsync(parent.ClientId, parent.FacilityId, cancellationToken);
        return Ok(await _carrierService.UpdateServiceAsync(id, serviceId, request, cancellationToken));
    }

    [HttpPatch("{id:guid}/services/{serviceId:guid}/status")]
    [HasAnyPermission(Permissions.Dispatch.ManageRuns, Permissions.Billing.ManageRates, Permissions.Global.ComplianceManage)]
    [ProducesResponseType(typeof(CarrierServiceDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<CarrierServiceDto>> SetServiceStatus(
        Guid id,
        Guid serviceId,
        [FromBody] ServiceStatusRequest request,
        CancellationToken cancellationToken = default)
    {
        var parent = await _carrierService.GetCarrierByIdAsync(id, cancellationToken);
        if (parent == null) return NotFound();
        await _auth.AuthorizeWriteAsync(parent.ClientId, parent.FacilityId, cancellationToken);
        return Ok(await _carrierService.SetServiceStatusAsync(id, serviceId, request.IsActive, cancellationToken));
    }

    [HttpPost("resolve-quote")]
    [HasAnyPermission(Permissions.Dispatch.View, Permissions.Billing.View, Permissions.Billing.ManageRates)]
    [ProducesResponseType(typeof(CarrierRateResolutionResult), StatusCodes.Status200OK)]
    public async Task<ActionResult<CarrierRateResolutionResult>> ResolveQuote(
        [FromBody] CarrierRateResolutionRequest request,
        CancellationToken cancellationToken = default)
    {
        var scope = await _auth.AuthorizeReadAsync(request.ClientId, request.FacilityId, cancellationToken);
        var scopedRequest = request with
        {
            FacilityId = scope.ScopedFacilityId,
            ClientId = scope.ScopedClientId
        };
        return Ok(await _adapterFactory.ResolveCarrierAndRateAsync(scopedRequest, cancellationToken));
    }
}
