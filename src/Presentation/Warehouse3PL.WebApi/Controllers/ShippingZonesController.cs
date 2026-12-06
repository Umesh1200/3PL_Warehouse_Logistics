using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Infrastructure.Authorization;

namespace Warehouse3PL.WebApi.Controllers;

[Authorize]
[Route("api/v1/shipping-zones")]
[Tags("Shipping Zones & Rules (MDM-4.1)")]
public sealed class ShippingZonesController : BaseApiController
{
    private readonly ICarrierMasterService _carrierService;

    public ShippingZonesController(ICarrierMasterService carrierService)
    {
        _carrierService = carrierService;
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
        return Ok(await _carrierService.GetZonesAsync(countryCode, carrierMasterId, originFacilityId, isActive, cancellationToken));
    }

    [HttpGet("{id:guid}")]
    [HasAnyPermission(Permissions.Dispatch.View, Permissions.Billing.View, Permissions.Billing.ManageRates)]
    [ProducesResponseType(typeof(ShippingZoneDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ShippingZoneDto>> GetZoneById(Guid id, CancellationToken cancellationToken = default)
    {
        var zone = await _carrierService.GetZoneByIdAsync(id, cancellationToken);
        return zone == null ? NotFound() : Ok(zone);
    }

    [HttpPost]
    [HasAnyPermission(Permissions.Dispatch.ManageRuns, Permissions.Billing.ManageRates, Permissions.Global.ComplianceManage)]
    [ProducesResponseType(typeof(ShippingZoneDto), StatusCodes.Status201Created)]
    public async Task<ActionResult<ShippingZoneDto>> CreateZone(
        [FromBody] CreateShippingZoneRequest request,
        CancellationToken cancellationToken = default)
    {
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
        var created = await _carrierService.AddZoneRuleAsync(id, request, cancellationToken);
        return StatusCode(StatusCodes.Status201Created, created);
    }

    [HttpDelete("{id:guid}/rules/{ruleId:guid}")]
    [HasAnyPermission(Permissions.Dispatch.ManageRuns, Permissions.Billing.ManageRates, Permissions.Global.ComplianceManage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> RemoveZoneRule(Guid id, Guid ruleId, CancellationToken cancellationToken = default)
    {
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
        var resolved = await _carrierService.ResolveZoneAsync(
            destinationCountryCode, stateOrProvince, postalCode, city, carrierMasterId, originFacilityId, cancellationToken);
        return resolved == null ? NotFound() : Ok(resolved);
    }
}
