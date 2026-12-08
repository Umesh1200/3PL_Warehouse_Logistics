using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Infrastructure.Authorization;

namespace Warehouse3PL.WebApi.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/integrations/connections/{connectionId:guid}/mappings")]
public sealed class ExternalCodeMappingsController : ControllerBase
{
    private static readonly string[] ViewPerms = [Permissions.Integrations.View, Permissions.Integrations.Manage];
    private static readonly string[] ManagePerms = [Permissions.Integrations.Manage];

    private readonly IIntegrationHubService _hub;
    private readonly IntegrationHubAuthorization _auth;

    public ExternalCodeMappingsController(IIntegrationHubService hub, IntegrationHubAuthorization auth)
    {
        _hub = hub;
        _auth = auth;
    }

    public sealed record SetMappingStatusRequest(ExternalMappingStatus Status, string? Notes = null);

    [HttpGet]
    [HasAnyPermission(Permissions.Integrations.View, Permissions.Integrations.Manage)]
    public async Task<ActionResult<IReadOnlyList<ExternalCodeMappingDto>>> List(
        [FromRoute] Guid connectionId,
        [FromQuery] ExternalMappingNamespace? @namespace,
        [FromQuery] ExternalMappingStatus? status,
        CancellationToken ct)
    {
        var caller = await _auth.VerifyCallerAsync(ViewPerms, ct);
        var conn = await _hub.GetConnectionByIdAsync(connectionId, ct);
        if (conn == null) return NotFound();

        _auth.EnsureConnectionAccess(caller, conn.Category, conn.FacilityId, conn.ClientId, isWrite: false, "external code mappings");
        return Ok(await _hub.GetCodeMappingsAsync(connectionId, @namespace, status, ct));
    }

    [HttpPost]
    [HasPermission(Permissions.Integrations.Manage)]
    public async Task<ActionResult<ExternalCodeMappingDto>> Create(
        [FromRoute] Guid connectionId,
        [FromBody] CreateExternalCodeMappingRequest request,
        CancellationToken ct)
    {
        var caller = await _auth.VerifyCallerAsync(ManagePerms, ct);
        var conn = await _hub.GetConnectionByIdAsync(connectionId, ct);
        if (conn == null) return NotFound();

        _auth.EnsureConnectionAccess(caller, conn.Category, conn.FacilityId, conn.ClientId, isWrite: true, "external code mapping");
        var created = await _hub.CreateCodeMappingAsync(connectionId, request, ct);
        return StatusCode(StatusCodes.Status201Created, created);
    }

    [HttpPut("{mappingId:guid}")]
    [HasPermission(Permissions.Integrations.Manage)]
    public async Task<ActionResult<ExternalCodeMappingDto>> Update(
        [FromRoute] Guid connectionId,
        [FromRoute] Guid mappingId,
        [FromBody] UpdateExternalCodeMappingRequest request,
        CancellationToken ct)
    {
        var caller = await _auth.VerifyCallerAsync(ManagePerms, ct);
        var conn = await _hub.GetConnectionByIdAsync(connectionId, ct);
        if (conn == null) return NotFound();

        _auth.EnsureConnectionAccess(caller, conn.Category, conn.FacilityId, conn.ClientId, isWrite: true, "external code mapping");
        return Ok(await _hub.UpdateCodeMappingAsync(connectionId, mappingId, request, ct));
    }

    [HttpPatch("{mappingId:guid}/status")]
    [HasPermission(Permissions.Integrations.Manage)]
    public async Task<ActionResult<ExternalCodeMappingDto>> SetStatus(
        [FromRoute] Guid connectionId,
        [FromRoute] Guid mappingId,
        [FromBody] SetMappingStatusRequest request,
        CancellationToken ct)
    {
        var caller = await _auth.VerifyCallerAsync(ManagePerms, ct);
        var conn = await _hub.GetConnectionByIdAsync(connectionId, ct);
        if (conn == null) return NotFound();

        _auth.EnsureConnectionAccess(caller, conn.Category, conn.FacilityId, conn.ClientId, isWrite: true, "external code mapping status");
        return Ok(await _hub.SetCodeMappingStatusAsync(connectionId, mappingId, request.Status, request.Notes, ct));
    }

    [HttpGet("resolve-external")]
    [HasAnyPermission(Permissions.Integrations.View, Permissions.Integrations.Manage)]
    public async Task<ActionResult<object>> ResolveExternal(
        [FromRoute] Guid connectionId,
        [FromQuery] ExternalMappingNamespace @namespace,
        [FromQuery] string internalCode,
        CancellationToken ct)
    {
        var caller = await _auth.VerifyCallerAsync(ViewPerms, ct);
        var conn = await _hub.GetConnectionByIdAsync(connectionId, ct);
        if (conn == null) return NotFound();

        _auth.EnsureConnectionAccess(caller, conn.Category, conn.FacilityId, conn.ClientId, isWrite: false, "external code resolution");
        var code = await _hub.ResolveExternalCodeAsync(connectionId, @namespace, internalCode, null, ct);
        if (code == null) return NotFound();
        return Ok(new { internalCode, externalCode = code });
    }

    [HttpGet("resolve-internal")]
    [HasAnyPermission(Permissions.Integrations.View, Permissions.Integrations.Manage)]
    public async Task<ActionResult<object>> ResolveInternal(
        [FromRoute] Guid connectionId,
        [FromQuery] ExternalMappingNamespace @namespace,
        [FromQuery] string externalCode,
        CancellationToken ct)
    {
        var caller = await _auth.VerifyCallerAsync(ViewPerms, ct);
        var conn = await _hub.GetConnectionByIdAsync(connectionId, ct);
        if (conn == null) return NotFound();

        _auth.EnsureConnectionAccess(caller, conn.Category, conn.FacilityId, conn.ClientId, isWrite: false, "internal code resolution");
        var code = await _hub.ResolveInternalCodeAsync(connectionId, @namespace, externalCode, null, ct);
        if (code == null) return NotFound();
        return Ok(new { externalCode, internalCode = code });
    }
}
