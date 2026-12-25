using Microsoft.AspNetCore.Mvc;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Infrastructure.Authorization;

namespace Warehouse3PL.WebApi.Controllers;

[Tags("Allocation Policies")]
[Route("api/v1/outbound/allocation-policies")]
public class AllocationPoliciesController : BaseApiController
{
    private readonly IPolicyMasterService _policyService;

    public AllocationPoliciesController(IPolicyMasterService policyService)
    {
        _policyService = policyService;
    }

    [HttpGet]
    [HasPermission(Permissions.Outbound.OrdersView)]
    [ProducesResponseType(typeof(List<AllocationPolicyDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        [FromQuery] Guid facilityId,
        [FromQuery] Guid? clientId,
        [FromQuery] bool includeInactive = false,
        CancellationToken ct = default)
    {
        var result = await _policyService.ListAllocationPoliciesAsync(facilityId, clientId, includeInactive, ct);
        return Ok(result);
    }

    [HttpGet("{id:guid}")]
    [HasPermission(Permissions.Outbound.OrdersView)]
    [ProducesResponseType(typeof(AllocationPolicyDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetById([FromRoute] Guid id, CancellationToken ct)
    {
        var result = await _policyService.GetAllocationPolicyAsync(id, ct);
        return Ok(result);
    }

    [HttpGet("effective")]
    [HasPermission(Permissions.Outbound.OrdersView)]
    [ProducesResponseType(typeof(AllocationPolicyDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetEffective(
        [FromQuery] Guid facilityId,
        [FromQuery] Guid clientId,
        [FromQuery] Guid? itemId,
        CancellationToken ct)
    {
        var result = await _policyService.ResolveEffectiveAllocationPolicyAsync(facilityId, clientId, itemId, ct);
        return Ok(result);
    }

    [HttpPost]
    [HasPermission(Permissions.Outbound.OrdersManage)]
    [ProducesResponseType(typeof(AllocationPolicyDto), StatusCodes.Status201Created)]
    public async Task<IActionResult> Create([FromBody] CreateAllocationPolicyRequest request, CancellationToken ct)
    {
        var result = await _policyService.CreateAllocationPolicyAsync(request, ct);
        return CreatedAtAction(nameof(GetById), new { id = result.Id }, result);
    }

    [HttpPut("{id:guid}")]
    [HasPermission(Permissions.Outbound.OrdersManage)]
    [ProducesResponseType(typeof(AllocationPolicyDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Update(
        [FromRoute] Guid id,
        [FromBody] UpdateAllocationPolicyRequest request,
        CancellationToken ct)
    {
        var result = await _policyService.UpdateAllocationPolicyAsync(id, request, ct);
        return Ok(result);
    }

    [HttpPatch("{id:guid}/status")]
    [HasPermission(Permissions.Outbound.OrdersManage)]
    [ProducesResponseType(typeof(AllocationPolicyDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> SetStatus(
        [FromRoute] Guid id,
        [FromBody] SetPolicyStatusRequest request,
        CancellationToken ct)
    {
        var result = await _policyService.SetAllocationPolicyStatusAsync(id, request.IsActive, ct);
        return Ok(result);
    }

    [HttpDelete("{id:guid}")]
    [HasPermission(Permissions.Outbound.OrdersManage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete([FromRoute] Guid id, CancellationToken ct)
    {
        await _policyService.DeleteAllocationPolicyAsync(id, ct);
        return NoContent();
    }
}
