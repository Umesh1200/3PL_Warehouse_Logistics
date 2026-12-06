using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Infrastructure.Authorization;

namespace Warehouse3PL.WebApi.Controllers;

[Authorize]
[Route("api/v1/shipping-zones")]
[Tags("Shipping Zones & Rules (MDM-4.1)")]
public sealed class ShippingZonesController : BaseApiController
{
    private readonly ICarrierMasterService _carrierService;
    private readonly CarrierMasterAuthorization _auth;

    public ShippingZonesController(ICarrierMasterService carrierService, CarrierMasterAuthorization auth)
    {
        _carrierService = carrierService;
        _auth = auth;
    }

    public sealed record ZoneStatusRequest(bool IsActive);

    [HttpGet]
    [HasAnyPermission(Permissions.Dispatch.View, Permissions.Billing.View, Permissions.Billing.ManageRates)]
    [ProducesResponseType(typeof(IReadOnlyList<ShippingZoneDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<ShippingZoneDto>>> GetZones(
        [FromQuery] string? countryCode = null,
        [FromQuery] Guid? carrierMasterId = null,
        [FromQuery] Guid? originFacilityId = null,
        [FromQuery] bool? isActive = null,
        CancellationToken cancellationToken = default)
    {
        CarrierMasterAuthorization.RejectEmptyGuid(carrierMasterId, nameof(carrierMasterId));
        var scope = await _auth.AuthorizeReadAsync(null, originFacilityId, cancellationToken);
        if (carrierMasterId.HasValue)
        {
            var parentCarrier = await _carrierService.GetCarrierByIdAsync(carrierMasterId.Value, cancellationToken);
            if (parentCarrier != null)
            {
                _auth.EnsureCanReadScopedRecord(scope, parentCarrier.FacilityId, parentCarrier.ClientId, "CarrierMaster");
            }
        }

        var zones = await _carrierService.GetZonesAsync(countryCode, carrierMasterId, scope.ScopedFacilityId, isActive, cancellationToken);
        return Ok(zones.Where(z => _auth.CanReadScopedRecord(scope, z.OriginFacilityId, null)).ToList());
    }

    [HttpGet("{id:guid}")]
    [HasAnyPermission(Permissions.Dispatch.View, Permissions.Billing.View, Permissions.Billing.ManageRates)]
    [ProducesResponseType(typeof(ShippingZoneDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ShippingZoneDto>> GetZoneById(Guid id, CancellationToken cancellationToken = default)
    {
        var scope = await _auth.AuthorizeReadAsync(null, null, cancellationToken);
        var zone = await _carrierService.GetZoneByIdAsync(id, cancellationToken);
        if (zone == null) return NotFound();
        _auth.EnsureCanReadScopedRecord(scope, zone.OriginFacilityId, null, "ShippingZone");
        if (zone.CarrierMasterId.HasValue)
        {
            var parent = await _carrierService.GetCarrierByIdAsync(zone.CarrierMasterId.Value, cancellationToken);
            if (parent != null)
            {
                _auth.EnsureCanReadScopedRecord(scope, parent.FacilityId, parent.ClientId, "CarrierMaster");
            }
        }
        return Ok(zone);
    }

    [HttpPost]
    [HasAnyPermission(Permissions.Dispatch.ManageRuns, Permissions.Billing.ManageRates, Permissions.Global.ComplianceManage)]
    [ProducesResponseType(typeof(ShippingZoneDto), StatusCodes.Status201Created)]
    public async Task<ActionResult<ShippingZoneDto>> CreateZone(
        [FromBody] CreateShippingZoneRequest request,
        CancellationToken cancellationToken = default)
    {
        CarrierMasterAuthorization.RejectEmptyGuid(request.CarrierMasterId, nameof(request.CarrierMasterId));
        await _auth.AuthorizeWriteAsync(null, request.OriginFacilityId, cancellationToken);
        if (request.CarrierMasterId.HasValue)
        {
            var parent = await _carrierService.GetCarrierByIdAsync(request.CarrierMasterId.Value, cancellationToken);
            if (parent == null) return NotFound();
            await _auth.AuthorizeWriteAsync(parent.ClientId, parent.FacilityId, cancellationToken);
        }

        var created = await _carrierService.CreateZoneAsync(request, cancellationToken);
        return CreatedAtAction(nameof(GetZoneById), new { id = created.Id }, created);
    }

    [HttpPut("{id:guid}")]
    [HasAnyPermission(Permissions.Dispatch.ManageRuns, Permissions.Billing.ManageRates, Permissions.Global.ComplianceManage)]
    [ProducesResponseType(typeof(ShippingZoneDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<ShippingZoneDto>> UpdateZone(
        Guid id,
        [FromBody] UpdateShippingZoneRequest request,
        CancellationToken cancellationToken = default)
    {
        await AuthorizeZoneWriteScopeAsync(id, cancellationToken);
        return Ok(await _carrierService.UpdateZoneAsync(id, request, cancellationToken));
    }

    [HttpPatch("{id:guid}/status")]
    [HasAnyPermission(Permissions.Dispatch.ManageRuns, Permissions.Billing.ManageRates, Permissions.Global.ComplianceManage)]
    [ProducesResponseType(typeof(ShippingZoneDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<ShippingZoneDto>> SetZoneStatus(
        Guid id,
        [FromBody] ZoneStatusRequest request,
        CancellationToken cancellationToken = default)
    {
        await AuthorizeZoneWriteScopeAsync(id, cancellationToken);
        return Ok(await _carrierService.SetZoneStatusAsync(id, request.IsActive, cancellationToken));
    }

    [HttpPost("{id:guid}/rules")]
    [HasAnyPermission(Permissions.Dispatch.ManageRuns, Permissions.Billing.ManageRates, Permissions.Global.ComplianceManage)]
    [ProducesResponseType(typeof(ShippingZoneRuleDto), StatusCodes.Status201Created)]
    public async Task<ActionResult<ShippingZoneRuleDto>> AddZoneRule(
        Guid id,
        [FromBody] CreateShippingZoneRuleRequest request,
        CancellationToken cancellationToken = default)
    {
        await AuthorizeZoneWriteScopeAsync(id, cancellationToken);
        var created = await _carrierService.AddZoneRuleAsync(id, request, cancellationToken);
        return StatusCode(StatusCodes.Status201Created, created);
    }

    [HttpDelete("{id:guid}/rules/{ruleId:guid}")]
    [HasAnyPermission(Permissions.Dispatch.ManageRuns, Permissions.Billing.ManageRates, Permissions.Global.ComplianceManage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> RemoveZoneRule(Guid id, Guid ruleId, CancellationToken cancellationToken = default)
    {
        await AuthorizeZoneWriteScopeAsync(id, cancellationToken);
        await _carrierService.RemoveZoneRuleAsync(id, ruleId, cancellationToken);
        return NoContent();
    }

    [HttpGet("resolve")]
    [HasAnyPermission(Permissions.Dispatch.View, Permissions.Billing.View, Permissions.Billing.ManageRates)]
    [ProducesResponseType(typeof(ResolvedShippingZoneResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ResolvedShippingZoneResult>> ResolveZone(
        [FromQuery] string destinationCountryCode,
        [FromQuery] string? stateOrProvince = null,
        [FromQuery] string? postalCode = null,
        [FromQuery] string? city = null,
        [FromQuery] Guid? carrierMasterId = null,
        [FromQuery] Guid? originFacilityId = null,
        CancellationToken cancellationToken = default)
    {
        CarrierMasterAuthorization.RejectEmptyGuid(carrierMasterId, nameof(carrierMasterId));
        var scope = await _auth.AuthorizeReadAsync(null, originFacilityId, cancellationToken);
        if (carrierMasterId.HasValue)
        {
            var parent = await _carrierService.GetCarrierByIdAsync(carrierMasterId.Value, cancellationToken);
            if (parent == null) return NotFound();
            _auth.EnsureCanReadScopedRecord(scope, parent.FacilityId, parent.ClientId, "CarrierMaster");
        }

        var resolved = await _carrierService.ResolveZoneAsync(
            destinationCountryCode, stateOrProvince, postalCode, city, carrierMasterId, scope.ScopedFacilityId, cancellationToken);
        return resolved == null ? NotFound() : Ok(resolved);
    }

    private async Task AuthorizeZoneWriteScopeAsync(Guid zoneId, CancellationToken cancellationToken)
    {
        var zone = await _carrierService.GetZoneByIdAsync(zoneId, cancellationToken)
            ?? throw new Warehouse3PL.Domain.Exceptions.EntityNotFoundException(nameof(Domain.Entities.Transportation.ShippingZone), zoneId);

        await _auth.AuthorizeWriteAsync(null, zone.OriginFacilityId, cancellationToken);

        if (zone.CarrierMasterId.HasValue)
        {
            var parent = await _carrierService.GetCarrierByIdAsync(zone.CarrierMasterId.Value, cancellationToken)
                ?? throw new Warehouse3PL.Domain.Exceptions.EntityNotFoundException(nameof(Domain.Entities.Transportation.CarrierMaster), zone.CarrierMasterId.Value);
            await _auth.AuthorizeWriteAsync(parent.ClientId, parent.FacilityId, cancellationToken);
        }
    }
}
