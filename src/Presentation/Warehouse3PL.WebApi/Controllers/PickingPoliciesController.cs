using Microsoft.AspNetCore.Mvc;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Infrastructure.Authorization;

namespace Warehouse3PL.WebApi.Controllers;

[Tags("Picking Policies")]
[Route("api/v1/outbound/picking-policies")]
public class PickingPoliciesController : BaseApiController
{
    private readonly IPolicyMasterService _policyService;

    public PickingPoliciesController(IPolicyMasterService policyService)
    {
        _policyService = policyService;
    }

    [HttpGet]
    [HasPermission(Permissions.Outbound.TasksView)]
    [ProducesResponseType(typeof(List<PickingPolicyDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        [FromQuery] Guid facilityId,
        [FromQuery] Guid? clientId,
        [FromQuery] bool includeInactive = false,
        CancellationToken ct = default)
    {
        var result = await _policyService.ListPickingPoliciesAsync(facilityId, clientId, includeInactive, ct);
        return Ok(result);
    }

    [HttpGet("{id:guid}")]
    [HasPermission(Permissions.Outbound.TasksView)]
    [ProducesResponseType(typeof(PickingPolicyDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetById([FromRoute] Guid id, CancellationToken ct)
    {
        var result = await _policyService.GetPickingPolicyAsync(id, ct);
        return Ok(result);
    }

    [HttpGet("effective")]
    [HasPermission(Permissions.Outbound.TasksView)]
    [ProducesResponseType(typeof(PickingPolicyDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetEffective(
        [FromQuery] Guid facilityId,
        [FromQuery] Guid clientId,
        [FromQuery] Guid? itemId,
        CancellationToken ct)
    {
        var result = await _policyService.ResolveEffectivePickingPolicyAsync(facilityId, clientId, itemId, ct);
        return Ok(result);
    }

    [HttpPost]
    [HasPermission(Permissions.Outbound.TasksManage)]
    [ProducesResponseType(typeof(PickingPolicyDto), StatusCodes.Status201Created)]
    public async Task<IActionResult> Create([FromBody] CreatePickingPolicyRequest request, CancellationToken ct)
    {
        var result = await _policyService.CreatePickingPolicyAsync(request, ct);
        return CreatedAtAction(nameof(GetById), new { id = result.Id }, result);
    }

    [HttpPut("{id:guid}")]
    [HasPermission(Permissions.Outbound.TasksManage)]
    [ProducesResponseType(typeof(PickingPolicyDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Update(
        [FromRoute] Guid id,
        [FromBody] UpdatePickingPolicyRequest request,
        CancellationToken ct)
    {
        var result = await _policyService.UpdatePickingPolicyAsync(id, request, ct);
        return Ok(result);
    }

    [HttpPatch("{id:guid}/status")]
    [HasPermission(Permissions.Outbound.TasksManage)]
    [ProducesResponseType(typeof(PickingPolicyDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> SetStatus(
        [FromRoute] Guid id,
        [FromBody] SetPolicyStatusRequest request,
        CancellationToken ct)
    {
        var result = await _policyService.SetPickingPolicyStatusAsync(id, request.IsActive, ct);
        return Ok(result);
    }

    [HttpDelete("{id:guid}")]
    [HasPermission(Permissions.Outbound.TasksManage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete([FromRoute] Guid id, CancellationToken ct)
    {
        await _policyService.DeletePickingPolicyAsync(id, ct);
        return NoContent();
    }
}
