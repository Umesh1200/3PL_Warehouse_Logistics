using Microsoft.AspNetCore.Mvc;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Infrastructure.Authorization;

namespace Warehouse3PL.WebApi.Controllers;

[Tags("Replenishment Policies")]
[Route("api/v1/inventory/replenishment-policies")]
public class ReplenishmentPoliciesController : BaseApiController
{
    private readonly IMdm25PolicyMasterService _policyService;

    public ReplenishmentPoliciesController(IMdm25PolicyMasterService policyService)
    {
        _policyService = policyService;
    }

    [HttpGet]
    [HasPermission(Permissions.Inventory.View)]
    [ProducesResponseType(typeof(IReadOnlyList<ReplenishmentPolicyDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        [FromQuery] Guid? facilityId,
        [FromQuery] Guid? clientId,
        [FromQuery] int? itemCategoryId = null,
        [FromQuery] Guid? itemId = null,
        [FromQuery] bool? isActive = null,
        CancellationToken ct = default)
    {
        return Ok(await _policyService.ListReplenishmentPoliciesAsync(facilityId, clientId, itemCategoryId, itemId, isActive, ct));
    }

    [HttpGet("{id:guid}")]
    [HasPermission(Permissions.Inventory.View)]
    [ProducesResponseType(typeof(ReplenishmentPolicyDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetById([FromRoute] Guid id, CancellationToken ct)
    {
        return Ok(await _policyService.GetReplenishmentPolicyAsync(id, ct));
    }

    [HttpGet("effective")]
    [HasPermission(Permissions.Inventory.View)]
    [ProducesResponseType(typeof(ReplenishmentPolicyDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> ResolveEffective(
        [FromQuery] Guid facilityId,
        [FromQuery] Guid clientId,
        [FromQuery] Guid itemId,
        CancellationToken ct = default)
    {
        return Ok(await _policyService.ResolveEffectiveReplenishmentPolicyAsync(facilityId, clientId, itemId, ct));
    }

    [HttpPost]
    [HasPermission(Permissions.Inventory.Transfer)]
    [ProducesResponseType(typeof(ReplenishmentPolicyDto), StatusCodes.Status201Created)]
    public async Task<IActionResult> Create([FromBody] CreateReplenishmentPolicyRequest request, CancellationToken ct)
    {
        var created = await _policyService.CreateReplenishmentPolicyAsync(request, ct);
        return CreatedAtAction(nameof(GetById), new { id = created.Id }, created);
    }

    [HttpPut("{id:guid}")]
    [HasPermission(Permissions.Inventory.Transfer)]
    [ProducesResponseType(typeof(ReplenishmentPolicyDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Update([FromRoute] Guid id, [FromBody] UpdateReplenishmentPolicyRequest request, CancellationToken ct)
    {
        return Ok(await _policyService.UpdateReplenishmentPolicyAsync(id, request, ct));
    }

    [HttpPatch("{id:guid}/status")]
    [HasPermission(Permissions.Inventory.Transfer)]
    [ProducesResponseType(typeof(ReplenishmentPolicyDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> SetStatus([FromRoute] Guid id, [FromBody] PolicyStatusToggleRequest request, CancellationToken ct)
    {
        return Ok(await _policyService.SetReplenishmentPolicyStatusAsync(id, request.IsActive, ct));
    }

    [HttpDelete("{id:guid}")]
    [HasPermission(Permissions.Inventory.Transfer)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete([FromRoute] Guid id, CancellationToken ct)
    {
        await _policyService.DeleteReplenishmentPolicyAsync(id, ct);
        return NoContent();
    }
}
