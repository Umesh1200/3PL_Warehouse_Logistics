using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Features.Putaway.Strategies.Commands.CreatePutawayStrategy;
using Warehouse3PL.Application.Features.Putaway.Strategies.Queries.GetPutawayStrategies;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Infrastructure.Authorization;

namespace Warehouse3PL.WebApi.Controllers;

[Tags("Putaway Strategy Rules")]
[Route("api/v1/putaway/strategies")]
public class PutawayStrategyController : BaseApiController
{
    private readonly IPolicyMasterService? _policyService;

    public PutawayStrategyController(IPolicyMasterService? policyService = null)
    {
        _policyService = policyService;
    }

    /// <summary>
    /// Lists active putaway strategy rules configured for a facility.
    /// </summary>
    [HttpGet]
    [HasPermission(Permissions.Inbound.PutawayRules)]
    [ProducesResponseType(typeof(List<PutawayStrategyRuleDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetStrategies([FromQuery] Guid facilityId, [FromQuery] Guid? clientId, CancellationToken ct)
    {
        var result = await Mediator.Send(new GetPutawayStrategiesQuery(facilityId, clientId), ct);
        return Ok(result);
    }

    [HttpGet("{id:guid}")]
    [HasPermission(Permissions.Inbound.PutawayRules)]
    [ProducesResponseType(typeof(PutawayStrategyRuleDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetById([FromRoute] Guid id, CancellationToken ct)
    {
        var result = await _policyService!.GetPutawayStrategyAsync(id, ct);
        return Ok(result);
    }

    [HttpGet("effective")]
    [HasPermission(Permissions.Inbound.PutawayRules)]
    [ProducesResponseType(typeof(PutawayStrategyRuleDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetEffective(
        [FromQuery] Guid facilityId,
        [FromQuery] Guid clientId,
        [FromQuery] Guid itemId,
        CancellationToken ct)
    {
        var result = await _policyService!.ResolveEffectivePutawayStrategyAsync(facilityId, clientId, itemId, ct);
        if (result == null) return NotFound();
        return Ok(result);
    }

    /// <summary>
    /// Configures a new directed putaway strategy rule.
    /// </summary>
    [HttpPost]
    [HasPermission(Permissions.Inbound.PutawayRules)]
    [ProducesResponseType(typeof(PutawayStrategyRuleDto), StatusCodes.Status201Created)]
    public async Task<IActionResult> CreateStrategy([FromBody] CreatePutawayStrategyCommand command, CancellationToken ct)
    {
        var result = await Mediator.Send(command, ct);
        return CreatedAtAction(nameof(GetStrategies), new { facilityId = result.FacilityId }, result);
    }

    [HttpPut("{id:guid}")]
    [HasPermission(Permissions.Inbound.PutawayRules)]
    [ProducesResponseType(typeof(PutawayStrategyRuleDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateStrategy(
        [FromRoute] Guid id,
        [FromBody] UpdatePutawayStrategyRequest request,
        CancellationToken ct)
    {
        var result = await _policyService!.UpdatePutawayStrategyAsync(id, request, ct);
        return Ok(result);
    }

    [HttpPatch("{id:guid}/status")]
    [HasPermission(Permissions.Inbound.PutawayRules)]
    [ProducesResponseType(typeof(PutawayStrategyRuleDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> SetStatus(
        [FromRoute] Guid id,
        [FromBody] SetPolicyStatusRequest request,
        CancellationToken ct)
    {
        var result = await _policyService!.SetPutawayStrategyStatusAsync(id, request.IsActive, ct);
        return Ok(result);
    }

    [HttpDelete("{id:guid}")]
    [HasPermission(Permissions.Inbound.PutawayRules)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> DeleteStrategy([FromRoute] Guid id, CancellationToken ct)
    {
        await _policyService!.DeletePutawayStrategyAsync(id, ct);
        return NoContent();
    }
}

