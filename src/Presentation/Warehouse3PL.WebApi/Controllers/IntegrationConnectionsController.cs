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
[Route("api/v1/integrations/connections")]
public sealed class IntegrationConnectionsController : ControllerBase
{
    private static readonly string[] ViewPerms = [Permissions.Integrations.View, Permissions.Integrations.Manage];
    private static readonly string[] ManagePerms = [Permissions.Integrations.Manage];

    private readonly IIntegrationHubService _hub;
    private readonly IntegrationHubAuthorization _auth;

    public IntegrationConnectionsController(IIntegrationHubService hub, IntegrationHubAuthorization auth)
    {
        _hub = hub;
        _auth = auth;
    }

    [HttpGet]
    [HasAnyPermission(Permissions.Integrations.View, Permissions.Integrations.Manage)]
    public async Task<ActionResult<IReadOnlyList<IntegrationConnectionDto>>> List(
        [FromQuery] IntegrationCategory? category,
        [FromQuery] IntegrationEnvironment? environment,
        [FromQuery] IntegrationConnectionStatus? status,
        [FromQuery] Guid? facilityId,
        [FromQuery] Guid? clientId,
        CancellationToken ct)
    {
        var caller = await _auth.VerifyCallerAsync(ViewPerms, ct);
        var effectiveClientId = caller.UserType == UserType.Client ? caller.AssignedClientId : clientId;
        var effectiveFacilityId = !caller.IsSuperAdmin && caller.UserType == UserType.Staff ? caller.AssignedFacilityId : facilityId;

        var items = await _hub.GetConnectionsAsync(category, environment, status, effectiveFacilityId, effectiveClientId, ct);
        var filtered = items
            .Where(c => _auth.CanAccessConnection(caller, c.Category, c.FacilityId, c.ClientId, isWrite: false))
            .ToList();

        return Ok(filtered);
    }

    [HttpGet("{id:guid}")]
    [HasAnyPermission(Permissions.Integrations.View, Permissions.Integrations.Manage)]
    public async Task<ActionResult<IntegrationConnectionDto>> GetById([FromRoute] Guid id, CancellationToken ct)
    {
        var caller = await _auth.VerifyCallerAsync(ViewPerms, ct);
        var conn = await _hub.GetConnectionByIdAsync(id, ct);
        if (conn == null) return NotFound();

        _auth.EnsureConnectionAccess(caller, conn.Category, conn.FacilityId, conn.ClientId, isWrite: false, "integration connection");
        return Ok(conn);
    }

    [HttpPost]
    [HasPermission(Permissions.Integrations.Manage)]
    public async Task<ActionResult<IntegrationConnectionDto>> Create([FromBody] CreateIntegrationConnectionRequest request, CancellationToken ct)
    {
        var caller = await _auth.VerifyCallerAsync(ManagePerms, ct);
        _auth.EnsureConnectionAccess(caller, request.Category, request.FacilityId, request.ClientId, isWrite: true, "integration connection");

        var created = await _hub.CreateConnectionAsync(request, ct);
        return CreatedAtAction(nameof(GetById), new { id = created.Id }, created);
    }

    [HttpPut("{id:guid}")]
    [HasPermission(Permissions.Integrations.Manage)]
    public async Task<ActionResult<IntegrationConnectionDto>> Update(
        [FromRoute] Guid id,
        [FromBody] UpdateIntegrationConnectionRequest request,
        CancellationToken ct)
    {
        var caller = await _auth.VerifyCallerAsync(ManagePerms, ct);
        var existing = await _hub.GetConnectionByIdAsync(id, ct);
        if (existing == null) return NotFound();

        _auth.EnsureConnectionAccess(caller, existing.Category, existing.FacilityId, existing.ClientId, isWrite: true, "integration connection");
        _auth.EnsureConnectionAccess(caller, existing.Category, request.FacilityId, request.ClientId, isWrite: true, "integration connection target scope");

        return Ok(await _hub.UpdateConnectionAsync(id, request, ct));
    }

    [HttpPost("{id:guid}/activate")]
    [HasPermission(Permissions.Integrations.Manage)]
    public async Task<ActionResult<IntegrationConnectionDto>> Activate([FromRoute] Guid id, CancellationToken ct)
    {
        var caller = await _auth.VerifyCallerAsync(ManagePerms, ct);
        var existing = await _hub.GetConnectionByIdAsync(id, ct);
        if (existing == null) return NotFound();

        _auth.EnsureConnectionAccess(caller, existing.Category, existing.FacilityId, existing.ClientId, isWrite: true, "integration connection");
        return Ok(await _hub.ActivateConnectionAsync(id, ct));
    }

    [HttpPost("{id:guid}/suspend")]
    [HasPermission(Permissions.Integrations.Manage)]
    public async Task<ActionResult<IntegrationConnectionDto>> Suspend(
        [FromRoute] Guid id,
        [FromBody] IntegrationLifecycleActionRequest? request,
        CancellationToken ct)
    {
        var caller = await _auth.VerifyCallerAsync(ManagePerms, ct);
        var existing = await _hub.GetConnectionByIdAsync(id, ct);
        if (existing == null) return NotFound();

        _auth.EnsureConnectionAccess(caller, existing.Category, existing.FacilityId, existing.ClientId, isWrite: true, "integration connection");
        return Ok(await _hub.SuspendConnectionAsync(id, request?.Reason, ct));
    }

    [HttpPost("{id:guid}/retire")]
    [HasPermission(Permissions.Integrations.Manage)]
    public async Task<ActionResult<IntegrationConnectionDto>> Retire(
        [FromRoute] Guid id,
        [FromBody] IntegrationLifecycleActionRequest? request,
        CancellationToken ct)
    {
        var caller = await _auth.VerifyCallerAsync(ManagePerms, ct);
        var existing = await _hub.GetConnectionByIdAsync(id, ct);
        if (existing == null) return NotFound();

        _auth.EnsureConnectionAccess(caller, existing.Category, existing.FacilityId, existing.ClientId, isWrite: true, "integration connection");
        return Ok(await _hub.RetireConnectionAsync(id, request?.Reason, ct));
    }

    [HttpGet("resolve")]
    [HasAnyPermission(Permissions.Integrations.View, Permissions.Integrations.Manage)]
    public async Task<ActionResult<IntegrationConnectionDto>> ResolveEffective(
        [FromQuery] IntegrationCategory category,
        [FromQuery] IntegrationEnvironment environment,
        [FromQuery] string? providerCode,
        [FromQuery] string? countryCode,
        [FromQuery] Guid? facilityId,
        [FromQuery] Guid? clientId,
        CancellationToken ct)
    {
        var caller = await _auth.VerifyCallerAsync(ViewPerms, ct);
        var effectiveClientId = caller.UserType == UserType.Client ? caller.AssignedClientId : clientId;
        var effectiveFacilityId = !caller.IsSuperAdmin && caller.UserType == UserType.Staff ? caller.AssignedFacilityId : facilityId;

        _auth.EnsureConnectionAccess(caller, category, effectiveFacilityId, effectiveClientId, isWrite: false, "integration connection resolution");

        var resolved = await _hub.ResolveEffectiveConnectionAsync(category, environment, providerCode, countryCode, effectiveFacilityId, effectiveClientId, ct);
        if (resolved == null) return NotFound();

        _auth.EnsureConnectionAccess(caller, resolved.Category, resolved.FacilityId, resolved.ClientId, isWrite: false, "resolved integration connection");
        return Ok(resolved);
    }
}
