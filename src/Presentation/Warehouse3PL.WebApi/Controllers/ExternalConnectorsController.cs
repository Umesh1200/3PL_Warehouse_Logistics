using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure.Authorization;

namespace Warehouse3PL.WebApi.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/integrations/connectors")]
public sealed class ExternalConnectorsController : ControllerBase
{
    private static readonly string[] ViewPerms = [Permissions.Integrations.View, Permissions.Integrations.Manage];
    private static readonly string[] ManagePerms = [Permissions.Integrations.Manage];

    private readonly IExternalConnectorService _connectors;
    private readonly IIntegrationHubService _hub;
    private readonly IntegrationHubAuthorization _auth;

    public ExternalConnectorsController(
        IExternalConnectorService connectors,
        IIntegrationHubService hub,
        IntegrationHubAuthorization auth)
    {
        _connectors = connectors;
        _hub = hub;
        _auth = auth;
    }

    [HttpGet("catalog")]
    [HasAnyPermission(Permissions.Integrations.View, Permissions.Integrations.Manage)]
    public async Task<ActionResult<IReadOnlyList<ExternalConnectorDescriptorDto>>> GetCatalog(CancellationToken ct)
    {
        var caller = await _auth.VerifyCallerAsync(ViewPerms, ct);
        var includePlatform = caller.UserType == UserType.Staff;
        return Ok(_connectors.GetConnectorCatalog(includePlatform));
    }

    [HttpPost("cbms/enqueue/{cbmsQueueEntryId:guid}")]
    [HasPermission(Permissions.Integrations.Manage)]
    public async Task<ActionResult<IntegrationOutboxEventDto>> EnqueueCbms(
        [FromRoute] Guid cbmsQueueEntryId,
        [FromBody] EnqueueCbmsSubmissionRequest request,
        CancellationToken ct)
    {
        var caller = await _auth.VerifyCallerAsync(ManagePerms, ct);
        if (caller.UserType != UserType.Staff)
            throw new ForbiddenException("Only authorized Staff may enqueue statutory CBMS submissions.");

        var conn = await _hub.GetConnectionByIdAsync(request.IntegrationConnectionId, ct);
        if (conn == null) return NotFound();
        _auth.EnsureConnectionAccess(caller, conn.Category, conn.FacilityId, conn.ClientId, isWrite: true, "CBMS statutory connector");

        var ev = await _connectors.EnqueueCbmsQueueEntryAsync(cbmsQueueEntryId, request, ct);
        return StatusCode(StatusCodes.Status201Created, ev);
    }

    [HttpPost("vcts/enqueue/{shipmentId:guid}")]
    [HasPermission(Permissions.Integrations.Manage)]
    public async Task<ActionResult<IntegrationOutboxEventDto>> EnqueueVcts(
        [FromRoute] Guid shipmentId,
        [FromBody] EnqueueVctsSubmissionRequest request,
        CancellationToken ct)
    {
        var caller = await _auth.VerifyCallerAsync(ManagePerms, ct);
        if (caller.UserType != UserType.Staff)
            throw new ForbiddenException("Only authorized Staff may enqueue statutory VCTS submissions.");

        var conn = await _hub.GetConnectionByIdAsync(request.IntegrationConnectionId, ct);
        if (conn == null) return NotFound();
        _auth.EnsureConnectionAccess(caller, conn.Category, conn.FacilityId, conn.ClientId, isWrite: true, "VCTS statutory connector");

        var ev = await _connectors.EnqueueVctsShipmentAsync(shipmentId, request, ct);
        return StatusCode(StatusCodes.Status201Created, ev);
    }

    [HttpPost("nrb-fx/poll")]
    [HasPermission(Permissions.Integrations.Manage)]
    public async Task<ActionResult<PollNrbFxRatesResultDto>> PollNrbFx(
        [FromBody] PollNrbFxRatesRequest request,
        CancellationToken ct)
    {
        var caller = await _auth.VerifyCallerAsync(ManagePerms, ct);
        if (caller.UserType != UserType.Staff)
            throw new ForbiddenException("Only authorized Staff may trigger NRB daily FX polling.");

        var conn = await _hub.GetConnectionByIdAsync(request.IntegrationConnectionId, ct);
        if (conn == null) return NotFound();
        _auth.EnsureConnectionAccess(caller, conn.Category, conn.FacilityId, conn.ClientId, isWrite: true, "NRB FX polling connector");

        return Ok(await _connectors.PollNrbFxRatesAsync(request, ct));
    }
}
