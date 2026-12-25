using Microsoft.AspNetCore.Mvc;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Infrastructure.Authorization;

namespace Warehouse3PL.WebApi.Controllers;

[Tags("Wave Policies")]
[Route("api/v1/outbound/wave-policies")]
public class WavePoliciesController : BaseApiController
{
    private readonly IMdm25PolicyMasterService _policyService;

    public WavePoliciesController(IMdm25PolicyMasterService policyService)
    {
        _policyService = policyService;
    }

    [HttpGet]
    [HasPermission(Permissions.Outbound.WavesView)]
    [ProducesResponseType(typeof(IReadOnlyList<WavePolicyDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        [FromQuery] Guid? facilityId,
        [FromQuery] Guid? clientId,
        [FromQuery] bool? isActive = null,
        CancellationToken ct = default)
    {
        return Ok(await _policyService.ListWavePoliciesAsync(facilityId, clientId, isActive, ct));
    }

    [HttpGet("{id:guid}")]
    [HasPermission(Permissions.Outbound.WavesView)]
    [ProducesResponseType(typeof(WavePolicyDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetById([FromRoute] Guid id, CancellationToken ct)
    {
        return Ok(await _policyService.GetWavePolicyAsync(id, ct));
    }

    [HttpGet("effective")]
    [HasPermission(Permissions.Outbound.WavesView)]
    [ProducesResponseType(typeof(WavePolicyDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> ResolveEffective(
        [FromQuery] Guid facilityId,
        [FromQuery] Guid? clientId = null,
        CancellationToken ct = default)
    {
        return Ok(await _policyService.ResolveEffectiveWavePolicyAsync(facilityId, clientId, ct));
    }

    [HttpPost]
    [HasPermission(Permissions.Outbound.WavesManage)]
    [ProducesResponseType(typeof(WavePolicyDto), StatusCodes.Status201Created)]
    public async Task<IActionResult> Create([FromBody] CreateWavePolicyRequest request, CancellationToken ct)
    {
        var created = await _policyService.CreateWavePolicyAsync(request, ct);
        return CreatedAtAction(nameof(GetById), new { id = created.Id }, created);
    }

    [HttpPut("{id:guid}")]
    [HasPermission(Permissions.Outbound.WavesManage)]
    [ProducesResponseType(typeof(WavePolicyDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Update([FromRoute] Guid id, [FromBody] UpdateWavePolicyRequest request, CancellationToken ct)
    {
        return Ok(await _policyService.UpdateWavePolicyAsync(id, request, ct));
    }

    [HttpPatch("{id:guid}/status")]
    [HasPermission(Permissions.Outbound.WavesManage)]
    [ProducesResponseType(typeof(WavePolicyDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> SetStatus([FromRoute] Guid id, [FromBody] PolicyStatusToggleRequest request, CancellationToken ct)
    {
        return Ok(await _policyService.SetWavePolicyStatusAsync(id, request.IsActive, ct));
    }

    [HttpDelete("{id:guid}")]
    [HasPermission(Permissions.Outbound.WavesManage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete([FromRoute] Guid id, CancellationToken ct)
    {
        await _policyService.DeleteWavePolicyAsync(id, ct);
        return NoContent();
    }
}

public sealed record PolicyStatusToggleRequest(bool IsActive);
