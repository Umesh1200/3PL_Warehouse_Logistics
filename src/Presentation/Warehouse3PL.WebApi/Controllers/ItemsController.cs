using Microsoft.AspNetCore.Mvc;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Features.Items;
using Warehouse3PL.Application.Features.Items.Commands.CreateItem;
using Warehouse3PL.Application.Features.Items.Queries.GetItems;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Infrastructure.Authorization;

namespace Warehouse3PL.WebApi.Controllers;

[Tags("Product & SKU Catalog")]
public class ItemsController : BaseApiController
{
    [HttpGet]
    [HasPermission(Permissions.Items.View)]
    [ProducesResponseType(typeof(PagedResult<ItemDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetItems([FromQuery] GetItemsQuery query, CancellationToken ct)
    {
        var result = await Mediator.Send(query, ct);
        return Ok(result);
    }

    [HttpGet("{id:guid}")]
    [HasPermission(Permissions.Items.View)]
    [ProducesResponseType(typeof(ItemDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetItemById(Guid id, [FromQuery] Guid? clientId, CancellationToken ct)
    {
        var result = await Mediator.Send(new GetItemByIdQuery(id, clientId), ct);
        return Ok(result);
    }

    [HttpPost]
    [HasPermission(Permissions.Items.Create)]
    [ProducesResponseType(typeof(ItemDto), StatusCodes.Status201Created)]
    public async Task<IActionResult> CreateItem([FromBody] CreateItemCommand command, CancellationToken ct)
    {
        var result = await Mediator.Send(command, ct);
        return StatusCode(StatusCodes.Status201Created, result);
    }

    [HttpPut("{id:guid}")]
    [HasPermission(Permissions.Items.Edit)]
    [ProducesResponseType(typeof(ItemDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateItem(Guid id, [FromBody] UpdateItemCommand command, [FromQuery] Guid? clientId, CancellationToken ct)
    {
        if (command.Id != Guid.Empty && command.Id != id)
            return BadRequest(new { error = "Route id does not match body Id." });
        if (clientId.HasValue && command.ClientId.HasValue && clientId.Value != command.ClientId.Value)
            return BadRequest(new { error = "Query clientId does not match body ClientId." });

        var result = await Mediator.Send(command with { Id = id, ClientId = command.ClientId ?? clientId }, ct);
        return Ok(result);
    }

    [HttpPatch("{id:guid}/status")]
    [HasPermission(Permissions.Items.Edit)]
    [ProducesResponseType(typeof(ItemDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> SetItemStatus(Guid id, [FromBody] SetItemStatusRequest body, [FromQuery] Guid? clientId, CancellationToken ct)
    {
        if (clientId.HasValue && body.ClientId.HasValue && clientId.Value != body.ClientId.Value)
            return BadRequest(new { error = "Query clientId does not match body ClientId." });

        var result = await Mediator.Send(new SetItemStatusCommand(id, body.Status, body.ClientId ?? clientId, body.ExpectedConfigRevision), ct);
        return Ok(result);
    }

    [HttpDelete("{id:guid}")]
    [HasPermission(Permissions.Items.Delete)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> DeleteItem(Guid id, [FromQuery] Guid? clientId, CancellationToken ct)
    {
        await Mediator.Send(new DeleteItemCommand(id, clientId), ct);
        return NoContent();
    }

    [HttpGet("lookup/barcode/{barcode}")]
    [HasPermission(Permissions.Items.View)]
    [ProducesResponseType(typeof(ItemDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> LookupByBarcode(string barcode, [FromQuery] Guid? clientId, CancellationToken ct)
    {
        var result = await Mediator.Send(new LookupItemByBarcodeQuery(barcode, clientId), ct);
        return Ok(result);
    }

    [HttpGet("{itemId:guid}/barcodes")]
    [HasPermission(Permissions.Items.View)]
    [ProducesResponseType(typeof(List<ItemBarcodeDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetBarcodes(Guid itemId, [FromQuery] Guid? clientId, CancellationToken ct)
    {
        var result = await Mediator.Send(new GetItemBarcodesQuery(itemId, clientId), ct);
        return Ok(result);
    }

    [HttpPost("{itemId:guid}/barcodes")]
    [HasPermission(Permissions.Items.Edit)]
    [ProducesResponseType(typeof(ItemBarcodeDto), StatusCodes.Status201Created)]
    public async Task<IActionResult> AddBarcode(Guid itemId, [FromBody] AddItemBarcodeCommand command, [FromQuery] Guid? clientId, CancellationToken ct)
    {
        if (command.ItemId != Guid.Empty && command.ItemId != itemId)
            return BadRequest(new { error = "Route itemId does not match body ItemId." });
        if (clientId.HasValue && command.ClientId.HasValue && clientId.Value != command.ClientId.Value)
            return BadRequest(new { error = "Query clientId does not match body ClientId." });

        var result = await Mediator.Send(command with { ItemId = itemId, ClientId = command.ClientId ?? clientId }, ct);
        return StatusCode(StatusCodes.Status201Created, result);
    }

    [HttpPatch("{itemId:guid}/barcodes/{barcodeId:guid}/primary")]
    [HasPermission(Permissions.Items.Edit)]
    [ProducesResponseType(typeof(ItemBarcodeDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> SetPrimaryBarcode(Guid itemId, Guid barcodeId, [FromQuery] Guid? clientId, CancellationToken ct)
    {
        var result = await Mediator.Send(new SetPrimaryItemBarcodeCommand(itemId, barcodeId, clientId), ct);
        return Ok(result);
    }

    [HttpDelete("{itemId:guid}/barcodes/{barcodeId:guid}")]
    [HasPermission(Permissions.Items.Edit)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> DeactivateBarcode(Guid itemId, Guid barcodeId, [FromQuery] Guid? clientId, CancellationToken ct)
    {
        await Mediator.Send(new DeactivateItemBarcodeCommand(itemId, barcodeId, clientId), ct);
        return NoContent();
    }

    [HttpGet("{itemId:guid}/packaging-units")]
    [HasPermission(Permissions.Items.View)]
    [ProducesResponseType(typeof(List<PackagingUnitDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetPackagingUnits(Guid itemId, [FromQuery] Guid? clientId, CancellationToken ct)
    {
        var result = await Mediator.Send(new GetPackagingUnitsQuery(itemId, clientId), ct);
        return Ok(result);
    }

    [HttpGet("{itemId:guid}/packaging-units/convert")]
    [HasPermission(Permissions.Items.View)]
    [ProducesResponseType(typeof(PackagingConversionResultDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> ConvertPackagingQuantity(
        Guid itemId,
        [FromQuery] Guid? fromPackagingUnitId,
        [FromQuery] string? fromUomCode,
        [FromQuery] decimal quantity,
        [FromQuery] Guid? clientId,
        CancellationToken ct)
    {
        var result = await Mediator.Send(new ConvertPackagingQuantityQuery(itemId, fromPackagingUnitId, fromUomCode, quantity, clientId), ct);
        return Ok(result);
    }

    [HttpPost("{itemId:guid}/packaging-units")]
    [HasPermission(Permissions.Items.Edit)]
    [ProducesResponseType(typeof(PackagingUnitDto), StatusCodes.Status201Created)]
    public async Task<IActionResult> AddPackagingUnit(Guid itemId, [FromBody] UpsertPackagingUnitCommand command, [FromQuery] Guid? clientId, CancellationToken ct)
    {
        if (command.Id.HasValue)
            return BadRequest(new { error = "Packaging unit Id must not be supplied when creating a packaging unit." });
        if (command.ItemId != Guid.Empty && command.ItemId != itemId)
            return BadRequest(new { error = "Route itemId does not match body ItemId." });
        if (clientId.HasValue && command.ClientId.HasValue && clientId.Value != command.ClientId.Value)
            return BadRequest(new { error = "Query clientId does not match body ClientId." });

        var result = await Mediator.Send(command with { Id = null, ItemId = itemId, ClientId = command.ClientId ?? clientId }, ct);
        return StatusCode(StatusCodes.Status201Created, result);
    }

    [HttpPut("{itemId:guid}/packaging-units/{unitId:guid}")]
    [HasPermission(Permissions.Items.Edit)]
    [ProducesResponseType(typeof(PackagingUnitDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdatePackagingUnit(Guid itemId, Guid unitId, [FromBody] UpsertPackagingUnitCommand command, [FromQuery] Guid? clientId, CancellationToken ct)
    {
        if (command.ItemId != Guid.Empty && command.ItemId != itemId)
            return BadRequest(new { error = "Route itemId does not match body ItemId." });
        if (command.Id.HasValue && command.Id.Value != unitId)
            return BadRequest(new { error = "Route unitId does not match body Id." });
        if (clientId.HasValue && command.ClientId.HasValue && clientId.Value != command.ClientId.Value)
            return BadRequest(new { error = "Query clientId does not match body ClientId." });

        var result = await Mediator.Send(command with { Id = unitId, ItemId = itemId, ClientId = command.ClientId ?? clientId }, ct);
        return Ok(result);
    }

    [HttpDelete("{itemId:guid}/packaging-units/{unitId:guid}")]
    [HasPermission(Permissions.Items.Edit)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> DeletePackagingUnit(Guid itemId, Guid unitId, [FromQuery] Guid? clientId, CancellationToken ct)
    {
        await Mediator.Send(new DeletePackagingUnitCommand(itemId, unitId, clientId), ct);
        return NoContent();
    }

    [HttpPost("{itemId:guid}/categories/{categoryId:int}")]
    [HasPermission(Permissions.Items.Edit)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> AssignCategory(Guid itemId, int categoryId, [FromQuery] Guid? clientId, CancellationToken ct)
    {
        await Mediator.Send(new AssignItemCategoryCommand(itemId, categoryId, clientId), ct);
        return NoContent();
    }

    [HttpDelete("{itemId:guid}/categories/{categoryId:int}")]
    [HasPermission(Permissions.Items.Edit)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> RemoveCategory(Guid itemId, int categoryId, [FromQuery] Guid? clientId, CancellationToken ct)
    {
        await Mediator.Send(new RemoveItemCategoryCommand(itemId, categoryId, clientId), ct);
        return NoContent();
    }

    public sealed record SetItemStatusRequest(ItemStatus Status, Guid? ClientId = null, int? ExpectedConfigRevision = null);
}
