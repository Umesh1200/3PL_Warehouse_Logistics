using Microsoft.AspNetCore.Mvc;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Infrastructure.Authorization;

namespace Warehouse3PL.WebApi.Controllers;

[Tags("Replenishment")]
[Route("api/v1/inventory/replenishment")]
public class ReplenishmentController : BaseApiController
{
    private readonly IReplenishmentService _replenishmentService;

    public ReplenishmentController(IReplenishmentService replenishmentService)
    {
        _replenishmentService = replenishmentService;
    }

    [HttpPost("evaluate")]
    [HasPermission(Permissions.Inventory.Transfer)]
    [ProducesResponseType(typeof(IReadOnlyList<ReplenishmentTaskDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Evaluate([FromBody] EvaluateReplenishmentRequest request, CancellationToken ct)
    {
        return Ok(await _replenishmentService.EvaluateAndCreateTasksAsync(request, ct));
    }

    [HttpGet("tasks")]
    [HasPermission(Permissions.Inventory.View)]
    [ProducesResponseType(typeof(IReadOnlyList<ReplenishmentTaskDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ListTasks(
        [FromQuery] Guid? facilityId,
        [FromQuery] Guid? clientId = null,
        [FromQuery] ReplenishmentTaskStatus? status = null,
        CancellationToken ct = default)
    {
        return Ok(await _replenishmentService.ListTasksAsync(facilityId, clientId, status, ct));
    }

    [HttpGet("tasks/{id:guid}")]
    [HasPermission(Permissions.Inventory.View)]
    [ProducesResponseType(typeof(ReplenishmentTaskDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetTask([FromRoute] Guid id, CancellationToken ct)
    {
        return Ok(await _replenishmentService.GetTaskByIdAsync(id, ct));
    }

    [HttpPost("tasks/{id:guid}/approve")]
    [HasPermission(Permissions.Inventory.Transfer)]
    [ProducesResponseType(typeof(ReplenishmentTaskDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> ApproveTask([FromRoute] Guid id, CancellationToken ct)
    {
        return Ok(await _replenishmentService.ApproveTaskAsync(id, ct));
    }

    [HttpPost("tasks/{id:guid}/complete")]
    [HasPermission(Permissions.Inventory.Transfer)]
    [ProducesResponseType(typeof(ReplenishmentTaskDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> CompleteTask([FromRoute] Guid id, CancellationToken ct)
    {
        return Ok(await _replenishmentService.CompleteTaskAsync(id, ct));
    }

    [HttpPost("tasks/{id:guid}/cancel")]
    [HasPermission(Permissions.Inventory.Transfer)]
    [ProducesResponseType(typeof(ReplenishmentTaskDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> CancelTask([FromRoute] Guid id, [FromBody] CancelReplenishmentRequest? request, CancellationToken ct)
    {
        return Ok(await _replenishmentService.CancelTaskAsync(id, request?.Reason, ct));
    }
}

public sealed record CancelReplenishmentRequest(string? Reason);
