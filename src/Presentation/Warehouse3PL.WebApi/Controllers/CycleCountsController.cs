using Microsoft.AspNetCore.Mvc;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Features.CycleCounts.Commands.CreateCycleCount;
using Warehouse3PL.Application.Features.CycleCounts.Commands.ReconcileCycleCount;
using Warehouse3PL.Application.Features.CycleCounts.Commands.RecordCycleCountItems;
using Warehouse3PL.Application.Features.CycleCounts.Commands.RequestCycleCountRecount;
using Warehouse3PL.Application.Features.CycleCounts.Queries;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Infrastructure.Authorization;

namespace Warehouse3PL.WebApi.Controllers;

public sealed record RequestCycleCountRecountRequest(List<Guid>? ItemIds = null, string? Reason = null);

[Tags("Inventory Control & Cycle Counting")]
public class CycleCountsController : BaseApiController
{
    [HttpGet]
    [HasPermission(Permissions.Inventory.View)]
    [ProducesResponseType(typeof(IReadOnlyList<CycleCountDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> List([FromQuery] Guid? facilityId, [FromQuery] CycleCountStatus? status, CancellationToken ct)
    {
        var result = await Mediator.Send(new GetCycleCountsQuery(facilityId, status), ct);
        return Ok(result);
    }

    [HttpGet("{id:guid}")]
    [HasPermission(Permissions.Inventory.View)]
    [ProducesResponseType(typeof(CycleCountDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetById(Guid id, CancellationToken ct)
    {
        var result = await Mediator.Send(new GetCycleCountByIdQuery(id), ct);
        return Ok(result);
    }

    [HttpPost]
    [HasPermission(Permissions.Inventory.Count)]
    [ProducesResponseType(typeof(CycleCountDto), StatusCodes.Status201Created)]
    public async Task<IActionResult> CreateCycleCount([FromBody] CreateCycleCountCommand command, CancellationToken ct)
    {
        var result = await Mediator.Send(command, ct);
        return StatusCode(StatusCodes.Status201Created, result);
    }

    [HttpPost("{id:guid}/record")]
    [HasPermission(Permissions.Inventory.Count)]
    [ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
    public async Task<IActionResult> RecordCount(Guid id, [FromBody] List<CountObservationDto> observations, CancellationToken ct)
    {
        var result = await Mediator.Send(new RecordCycleCountItemsCommand(id, observations), ct);
        return Ok(new { success = result, message = "Cycle count items recorded." });
    }

    [HttpPost("{id:guid}/recount")]
    [HasPermission(Permissions.Inventory.Adjust)]
    [ProducesResponseType(typeof(CycleCountDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> RequestRecount(Guid id, [FromBody] RequestCycleCountRecountRequest? request, CancellationToken ct)
    {
        var result = await Mediator.Send(new RequestCycleCountRecountCommand(id, request?.ItemIds, request?.Reason), ct);
        return Ok(result);
    }

    [HttpPost("{id:guid}/reconcile")]
    [HasPermission(Permissions.Inventory.Adjust)]
    [ProducesResponseType(typeof(CycleCountDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Reconcile(Guid id, [FromBody] ReconcileCycleCountCommand command, CancellationToken ct)
    {
        if (command.CycleCountId != Guid.Empty && command.CycleCountId != id)
        {
            throw new Domain.Exceptions.ValidationException(nameof(command.CycleCountId), "Route cycle count ID does not match request body CycleCountId.");
        }

        var cmd = command with { CycleCountId = id };
        var result = await Mediator.Send(cmd, ct);
        return Ok(result);
    }
}
