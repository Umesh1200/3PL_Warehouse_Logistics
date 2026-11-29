using Microsoft.AspNetCore.Mvc;
using Warehouse3PL.Application.Features.Items;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Infrastructure.Authorization;

namespace Warehouse3PL.WebApi.Controllers;

[Tags("Product Categories")]
[Route("api/v1/item-categories")]
public class ItemCategoriesController : BaseApiController
{
    [HttpGet]
    [HasPermission(Permissions.Items.View)]
    [ProducesResponseType(typeof(List<ItemCategoryDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetCategories([FromQuery] bool includeInactive = false, CancellationToken ct = default)
    {
        var result = await Mediator.Send(new GetItemCategoriesQuery(includeInactive), ct);
        return Ok(result);
    }

    [HttpGet("{id:int}")]
    [HasPermission(Permissions.Items.View)]
    [ProducesResponseType(typeof(ItemCategoryDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetCategoryById(int id, CancellationToken ct)
    {
        var result = await Mediator.Send(new GetItemCategoryByIdQuery(id), ct);
        return Ok(result);
    }

    [HttpPost]
    [HasPermission(Permissions.Items.Edit)]
    [ProducesResponseType(typeof(ItemCategoryDto), StatusCodes.Status201Created)]
    public async Task<IActionResult> CreateCategory([FromBody] CreateItemCategoryCommand command, CancellationToken ct)
    {
        var result = await Mediator.Send(command, ct);
        return StatusCode(StatusCodes.Status201Created, result);
    }

    [HttpPut("{id:int}")]
    [HasPermission(Permissions.Items.Edit)]
    [ProducesResponseType(typeof(ItemCategoryDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateCategory(int id, [FromBody] UpdateItemCategoryCommand command, CancellationToken ct)
    {
        if (command.Id != 0 && command.Id != id)
            return BadRequest(new { error = "Route id does not match body Id." });

        var result = await Mediator.Send(command with { Id = id }, ct);
        return Ok(result);
    }

    [HttpPatch("{id:int}/status")]
    [HasPermission(Permissions.Items.Edit)]
    [ProducesResponseType(typeof(ItemCategoryDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> SetCategoryStatus(int id, [FromBody] SetCategoryStatusRequest body, CancellationToken ct)
    {
        var result = await Mediator.Send(new SetItemCategoryStatusCommand(id, body.IsActive), ct);
        return Ok(result);
    }

    [HttpDelete("{id:int}")]
    [HasPermission(Permissions.Items.Delete)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> DeleteCategory(int id, CancellationToken ct)
    {
        await Mediator.Send(new DeleteItemCategoryCommand(id), ct);
        return NoContent();
    }

    public sealed record SetCategoryStatusRequest(bool IsActive);
}
