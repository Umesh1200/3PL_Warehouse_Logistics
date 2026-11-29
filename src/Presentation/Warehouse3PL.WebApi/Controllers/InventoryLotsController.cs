using Microsoft.AspNetCore.Mvc;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Features.Items;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Infrastructure.Authorization;

namespace Warehouse3PL.WebApi.Controllers;

[Tags("Inventory Lots & Serials")]
[Route("api/v1/inventory-lots")]
public class InventoryLotsController : BaseApiController
{
    [HttpGet]
    [HasPermission(Permissions.Inventory.View)]
    [ProducesResponseType(typeof(PagedResult<InventoryLotDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetLots([FromQuery] GetInventoryLotsQuery query, CancellationToken ct)
    {
        var result = await Mediator.Send(query, ct);
        return Ok(result);
    }

    [HttpGet("{id:guid}")]
    [HasPermission(Permissions.Inventory.View)]
    [ProducesResponseType(typeof(InventoryLotDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetLotById(Guid id, [FromQuery] Guid? clientId, CancellationToken ct)
    {
        var result = await Mediator.Send(new GetInventoryLotByIdQuery(id, clientId), ct);
        return Ok(result);
    }

    [HttpPatch("{id:guid}/qa-status")]
    [HasPermission(Permissions.Inbound.QualityInspect)]
    [ProducesResponseType(typeof(InventoryLotDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> SetLotQaStatus(Guid id, [FromBody] SetLotQaStatusRequest body, [FromQuery] Guid? clientId, CancellationToken ct)
    {
        if (clientId.HasValue && body.ClientId.HasValue && clientId.Value != body.ClientId.Value)
            return BadRequest(new { error = "Query clientId does not match body ClientId." });

        var result = await Mediator.Send(new SetInventoryLotQaStatusCommand(id, body.QaStatus, body.QaNotes, body.ClientId ?? clientId, body.ExpectedConfigRevision), ct);
        return Ok(result);
    }

    [HttpGet("/api/v1/inventory-serials")]
    [HasPermission(Permissions.Inventory.View)]
    [ProducesResponseType(typeof(PagedResult<InventorySerialDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetSerials([FromQuery] GetInventorySerialsQuery query, CancellationToken ct)
    {
        var result = await Mediator.Send(query, ct);
        return Ok(result);
    }

    public sealed record SetLotQaStatusRequest(LotQaStatus QaStatus, string? QaNotes = null, Guid? ClientId = null, int? ExpectedConfigRevision = null);
}
