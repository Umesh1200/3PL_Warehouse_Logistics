using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Infrastructure.Authorization;

namespace Warehouse3PL.WebApi.Controllers;

[Authorize]
[Route("api/v1/carrier-rate-agreements")]
[Tags("Carrier Rate Agreements (MDM-4.1)")]
public sealed class CarrierRateAgreementsController : BaseApiController
{
    private readonly ICarrierMasterService _carrierService;
    private readonly CarrierMasterAuthorization _auth;

    public CarrierRateAgreementsController(ICarrierMasterService carrierService, CarrierMasterAuthorization auth)
    {
        _carrierService = carrierService;
        _auth = auth;
    }

    [HttpGet]
    [HasAnyPermission(Permissions.Dispatch.View, Permissions.Billing.View, Permissions.Billing.ManageRates)]
    [ProducesResponseType(typeof(IReadOnlyList<CarrierRateAgreementDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<CarrierRateAgreementDto>>> GetRateAgreements(
        [FromQuery] string? carrierCode = null,
        [FromQuery] Guid? carrierMasterId = null,
        [FromQuery] Guid? clientId = null,
        [FromQuery] Guid? facilityId = null,
        [FromQuery] bool? isActive = null,
        [FromQuery] DateTime? effectiveAtUtc = null,
        CancellationToken cancellationToken = default)
    {
        CarrierMasterAuthorization.RejectEmptyGuid(carrierMasterId, nameof(carrierMasterId));
        var scope = await _auth.AuthorizeReadAsync(clientId, facilityId, cancellationToken);
        if (carrierMasterId.HasValue)
        {
            var parent = await _carrierService.GetCarrierByIdAsync(carrierMasterId.Value, cancellationToken);
            if (parent != null)
            {
                _auth.EnsureCanReadScopedRecord(scope, parent.FacilityId, parent.ClientId, "CarrierMaster");
            }
        }

        var list = await _carrierService.GetRateAgreementsAsync(
            carrierCode, carrierMasterId, scope.ScopedClientId, scope.ScopedFacilityId, isActive, effectiveAtUtc, cancellationToken);
        return Ok(list.Where(a => _auth.CanReadScopedRecord(scope, a.FacilityId, a.ClientId)).ToList());
    }

    [HttpGet("{id:guid}")]
    [HasAnyPermission(Permissions.Dispatch.View, Permissions.Billing.View, Permissions.Billing.ManageRates)]
    [ProducesResponseType(typeof(CarrierRateAgreementDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<CarrierRateAgreementDto>> GetRateAgreementById(Guid id, CancellationToken cancellationToken = default)
    {
        var scope = await _auth.AuthorizeReadAsync(null, null, cancellationToken);
        var agreement = await _carrierService.GetRateAgreementByIdAsync(id, cancellationToken);
        if (agreement == null) return NotFound();
        _auth.EnsureCanReadScopedRecord(scope, agreement.FacilityId, agreement.ClientId, "CarrierRateAgreement");
        return Ok(agreement);
    }

    [HttpPost]
    [HasAnyPermission(Permissions.Billing.ManageRates, Permissions.Dispatch.ManageRuns, Permissions.Global.ComplianceManage)]
    [ProducesResponseType(typeof(CarrierRateAgreementDto), StatusCodes.Status201Created)]
    public async Task<ActionResult<CarrierRateAgreementDto>> CreateRateAgreement(
        [FromBody] CreateCarrierRateAgreementRequest request,
        CancellationToken cancellationToken = default)
    {
        CarrierMasterAuthorization.RejectEmptyGuid(request.CarrierMasterId, nameof(request.CarrierMasterId));
        CarrierMasterAuthorization.RejectEmptyGuid(request.CarrierServiceId, nameof(request.CarrierServiceId));
        CarrierMasterAuthorization.RejectEmptyGuid(request.ShippingZoneId, nameof(request.ShippingZoneId));

        var scope = await _auth.AuthorizeWriteAsync(request.ClientId, request.FacilityId, cancellationToken);
        if (request.CarrierMasterId.HasValue)
        {
            var parent = await _carrierService.GetCarrierByIdAsync(request.CarrierMasterId.Value, cancellationToken);
            if (parent != null)
            {
                _auth.EnsureCanReadScopedRecord(scope, parent.FacilityId, parent.ClientId, "CarrierMaster");
            }
        }

        var created = await _carrierService.CreateRateAgreementAsync(request, cancellationToken);
        return CreatedAtAction(nameof(GetRateAgreementById), new { id = created.Id }, created);
    }

    [HttpPost("{id:guid}/activate")]
    [HasAnyPermission(Permissions.Billing.ManageRates, Permissions.Dispatch.ManageRuns, Permissions.Global.ComplianceManage)]
    [ProducesResponseType(typeof(CarrierRateAgreementDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<CarrierRateAgreementDto>> ActivateRateAgreement(Guid id, CancellationToken cancellationToken = default)
    {
        var existing = await _carrierService.GetRateAgreementByIdAsync(id, cancellationToken);
        if (existing == null) return NotFound();
        await _auth.AuthorizeWriteAsync(existing.ClientId, existing.FacilityId, cancellationToken);
        return Ok(await _carrierService.SetRateAgreementStatusAsync(id, true, cancellationToken));
    }

    [HttpPost("{id:guid}/deactivate")]
    [HasAnyPermission(Permissions.Billing.ManageRates, Permissions.Dispatch.ManageRuns, Permissions.Global.ComplianceManage)]
    [ProducesResponseType(typeof(CarrierRateAgreementDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<CarrierRateAgreementDto>> DeactivateRateAgreement(Guid id, CancellationToken cancellationToken = default)
    {
        var existing = await _carrierService.GetRateAgreementByIdAsync(id, cancellationToken);
        if (existing == null) return NotFound();
        await _auth.AuthorizeWriteAsync(existing.ClientId, existing.FacilityId, cancellationToken);
        return Ok(await _carrierService.SetRateAgreementStatusAsync(id, false, cancellationToken));
    }
}
