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
            await _auth.EnsureCanResolveZoneAsync(scope, carrierMasterId, null, cancellationToken);
        }

        var list = await _carrierService.GetRateAgreementsAsync(
            carrierCode, carrierMasterId, scope.ScopedClientId, scope.ScopedFacilityId, isActive, effectiveAtUtc, cancellationToken);
        return Ok(await _auth.FilterAuthorizedAgreementsAsync(scope, list, cancellationToken));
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
        await _auth.EnsureCanAccessRateAgreementAsync(scope, agreement, isWrite: false, cancellationToken);
        return Ok(agreement);
    }

    [HttpPost]
    [HasAnyPermission(Permissions.Billing.ManageRates, Permissions.Dispatch.ManageRuns, Permissions.Global.ComplianceManage)]
    [ProducesResponseType(typeof(CarrierRateAgreementDto), StatusCodes.Status201Created)]
    public async Task<ActionResult<CarrierRateAgreementDto>> CreateRateAgreement(
        [FromBody] CreateCarrierRateAgreementRequest request,
        CancellationToken cancellationToken = default)
    {
        await _auth.AuthorizeRateAgreementWriteReferencesAsync(request, cancellationToken);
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
        await _auth.EnsureCanAccessRateAgreementAsync(null, existing, isWrite: true, cancellationToken);
        return Ok(await _carrierService.SetRateAgreementStatusAsync(id, true, cancellationToken));
    }

    [HttpPost("{id:guid}/deactivate")]
    [HasAnyPermission(Permissions.Billing.ManageRates, Permissions.Dispatch.ManageRuns, Permissions.Global.ComplianceManage)]
    [ProducesResponseType(typeof(CarrierRateAgreementDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<CarrierRateAgreementDto>> DeactivateRateAgreement(Guid id, CancellationToken cancellationToken = default)
    {
        var existing = await _carrierService.GetRateAgreementByIdAsync(id, cancellationToken);
        if (existing == null) return NotFound();
        await _auth.EnsureCanAccessRateAgreementAsync(null, existing, isWrite: true, cancellationToken);
        return Ok(await _carrierService.SetRateAgreementStatusAsync(id, false, cancellationToken));
    }
}
