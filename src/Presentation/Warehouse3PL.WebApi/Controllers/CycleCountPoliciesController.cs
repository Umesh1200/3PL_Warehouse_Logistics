using Microsoft.AspNetCore.Mvc;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Infrastructure.Authorization;

namespace Warehouse3PL.WebApi.Controllers;

[Tags("Cycle Count Policies")]
[Route("api/v1/inventory/cycle-count-policies")]
public class CycleCountPoliciesController : BaseApiController
{
    private readonly IMdm25PolicyMasterService _policyService;

    public CycleCountPoliciesController(IMdm25PolicyMasterService policyService)
    {
        _policyService = policyService;
    }

    [HttpGet]
    [HasPermission(Permissions.Inventory.View)]
    [ProducesResponseType(typeof(IReadOnlyList<CycleCountPolicyDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        [FromQuery] Guid? facilityId,
        [FromQuery] Guid? clientId,
        [FromQuery] Guid? zoneId = null,
        [FromQuery] int? itemCategoryId = null,
        [FromQuery] Guid? itemId = null,
        [FromQuery] bool? isActive = null,
        CancellationToken ct = default)
    {
        return Ok(await _policyService.ListCycleCountPoliciesAsync(facilityId, clientId, zoneId, itemCategoryId, itemId, isActive, ct));
    }

    [HttpGet("{id:guid}")]
    [HasPermission(Permissions.Inventory.View)]
    [ProducesResponseType(typeof(CycleCountPolicyDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetById([FromRoute] Guid id, CancellationToken ct)
    {
        return Ok(await _policyService.GetCycleCountPolicyAsync(id, ct));
    }

    [HttpGet("effective")]
    [HasPermission(Permissions.Inventory.View)]
    [ProducesResponseType(typeof(CycleCountPolicyDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> ResolveEffective(
        [FromQuery] Guid facilityId,
        [FromQuery] Guid? clientId = null,
        [FromQuery] Guid? zoneId = null,
        [FromQuery] Guid? itemId = null,
        [FromQuery] Domain.Enums.CycleCountType? countType = null,
        CancellationToken ct = default)
    {
        return Ok(await _policyService.ResolveEffectiveCycleCountPolicyAsync(facilityId, clientId, zoneId, itemId, ct, countType));
    }

    [HttpPost]
    [HasPermission(Permissions.Inventory.Adjust)]
    [ProducesResponseType(typeof(CycleCountPolicyDto), StatusCodes.Status201Created)]
    public async Task<IActionResult> Create([FromBody] CreateCycleCountPolicyRequest request, CancellationToken ct)
    {
        var created = await _policyService.CreateCycleCountPolicyAsync(request, ct);
        return CreatedAtAction(nameof(GetById), new { id = created.Id }, created);
    }

    [HttpPut("{id:guid}")]
    [HasPermission(Permissions.Inventory.Adjust)]
    [ProducesResponseType(typeof(CycleCountPolicyDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Update([FromRoute] Guid id, [FromBody] UpdateCycleCountPolicyRequest request, CancellationToken ct)
    {
        return Ok(await _policyService.UpdateCycleCountPolicyAsync(id, request, ct));
    }

    [HttpPatch("{id:guid}/status")]
    [HasPermission(Permissions.Inventory.Adjust)]
    [ProducesResponseType(typeof(CycleCountPolicyDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> SetStatus([FromRoute] Guid id, [FromBody] PolicyStatusToggleRequest request, CancellationToken ct)
    {
        return Ok(await _policyService.SetCycleCountPolicyStatusAsync(id, request.IsActive, ct));
    }

    [HttpDelete("{id:guid}")]
    [HasPermission(Permissions.Inventory.Adjust)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete([FromRoute] Guid id, CancellationToken ct)
    {
        await _policyService.DeleteCycleCountPolicyAsync(id, ct);
        return NoContent();
    }
}
