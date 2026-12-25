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
[Route("api/v1/integrations/outbox")]
public sealed class IntegrationOutboxController : ControllerBase
{
    private static readonly string[] OutboxViewPerms = [Permissions.Integrations.OutboxView, Permissions.Integrations.OutboxReplay, Permissions.Integrations.View, Permissions.Integrations.Manage];
    private static readonly string[] OutboxReplayPerms = [Permissions.Integrations.OutboxReplay, Permissions.Integrations.Manage];

    private readonly IIntegrationHubService _hub;
    private readonly IntegrationHubAuthorization _auth;

    public IntegrationOutboxController(IIntegrationHubService hub, IntegrationHubAuthorization auth)
    {
        _hub = hub;
        _auth = auth;
    }

    [HttpGet]
    [HasAnyPermission(Permissions.Integrations.OutboxView, Permissions.Integrations.OutboxReplay, Permissions.Integrations.View, Permissions.Integrations.Manage)]
    public async Task<ActionResult<IReadOnlyList<IntegrationOutboxEventDto>>> List(
        [FromQuery] Guid? connectionId,
        [FromQuery] IntegrationOutboxStatus? status,
        [FromQuery] Guid? facilityId,
        [FromQuery] Guid? clientId,
        [FromQuery] int limit = 100,
        CancellationToken ct = default)
    {
        var caller = await _auth.VerifyCallerAsync(OutboxViewPerms, ct);
        var (effectiveFacilityId, effectiveClientId) = _auth.ValidateAndResolveScopeFilters(caller, facilityId, clientId);

        if (connectionId.HasValue)
        {
            var conn = await _hub.GetConnectionByIdAsync(connectionId.Value, ct);
            if (conn == null) return NotFound();
            _auth.EnsureConnectionAccess(caller, conn.Category, conn.FacilityId, conn.ClientId, isWrite: false, "outbox events");
        }

        IReadOnlyCollection<Guid>? allowedConns = caller.IsSuperAdmin
            ? null
            : await _auth.GetAuthorizedConnectionIdsAsync(caller, allowGlobalOperationalRead: false, ct);

        var items = await _hub.GetOutboxEventsAsync(connectionId, status, effectiveFacilityId, effectiveClientId, limit, ct, allowedConns);
        return Ok(items);
    }

    [HttpGet("metrics")]
    [HasAnyPermission(Permissions.Integrations.OutboxView, Permissions.Integrations.OutboxReplay, Permissions.Integrations.View, Permissions.Integrations.Manage)]
    public async Task<ActionResult<IntegrationOutboxMetricsDto>> GetMetrics(
        [FromQuery] Guid? connectionId,
        [FromQuery] Guid? facilityId,
        [FromQuery] Guid? clientId,
        CancellationToken ct = default)
    {
        var caller = await _auth.VerifyCallerAsync(OutboxViewPerms, ct);
        var (effectiveFacilityId, effectiveClientId) = _auth.ValidateAndResolveScopeFilters(caller, facilityId, clientId);

        if (connectionId.HasValue)
        {
            var conn = await _hub.GetConnectionByIdAsync(connectionId.Value, ct);
            if (conn == null) return NotFound();
            _auth.EnsureConnectionAccess(caller, conn.Category, conn.FacilityId, conn.ClientId, isWrite: false, "outbox metrics");
        }

        IReadOnlyCollection<Guid>? allowedConns = caller.IsSuperAdmin
            ? null
            : await _auth.GetAuthorizedConnectionIdsAsync(caller, allowGlobalOperationalRead: false, ct);

        return Ok(await _hub.GetOutboxMetricsAsync(connectionId, effectiveFacilityId, effectiveClientId, ct, allowedConns));
    }

    [HttpGet("{id:guid}")]
    [HasAnyPermission(Permissions.Integrations.OutboxView, Permissions.Integrations.OutboxReplay, Permissions.Integrations.View, Permissions.Integrations.Manage)]
    public async Task<ActionResult<IntegrationOutboxEventDto>> GetById([FromRoute] Guid id, CancellationToken ct)
    {
        var caller = await _auth.VerifyCallerAsync(OutboxViewPerms, ct);
        var ev = await _hub.GetOutboxEventByIdAsync(id, ct);
        if (ev == null) return NotFound();

        var conn = await _hub.GetConnectionByIdAsync(ev.IntegrationConnectionId, ct);
        if (conn == null) return NotFound();
        _auth.EnsureConnectionAccess(caller, conn.Category, conn.FacilityId, conn.ClientId, isWrite: false, "outbox event");

        return Ok(ev);
    }

    [HttpGet("{id:guid}/audit-logs")]
    [HasAnyPermission(Permissions.Integrations.OutboxView, Permissions.Integrations.OutboxReplay, Permissions.Integrations.View, Permissions.Integrations.Manage)]
    public async Task<ActionResult<IReadOnlyList<IntegrationOutboxAuditLogDto>>> GetAuditLogs([FromRoute] Guid id, CancellationToken ct)
    {
        var caller = await _auth.VerifyCallerAsync(OutboxViewPerms, ct);
        var ev = await _hub.GetOutboxEventByIdAsync(id, ct);
        if (ev == null) return NotFound();

        var conn = await _hub.GetConnectionByIdAsync(ev.IntegrationConnectionId, ct);
        if (conn == null) return NotFound();
        _auth.EnsureConnectionAccess(caller, conn.Category, conn.FacilityId, conn.ClientId, isWrite: false, "outbox audit logs");

        return Ok(await _hub.GetOutboxAuditLogsAsync(id, ct));
    }

    [HttpPost("enqueue")]
    [HasAnyPermission(Permissions.Integrations.Manage, Permissions.Integrations.OutboxReplay)]
    public async Task<ActionResult<IntegrationOutboxEventDto>> Enqueue([FromBody] EnqueueIntegrationOutboxRequest request, CancellationToken ct)
    {
        var caller = await _auth.VerifyCallerAsync(OutboxReplayPerms, ct);
        var conn = await _hub.GetConnectionByIdAsync(request.IntegrationConnectionId, ct);
        if (conn == null) return NotFound();

        _auth.EnsureConnectionAccess(caller, conn.Category, conn.FacilityId, conn.ClientId, isWrite: true, "outbox event enqueue");
        if (conn.Category is IntegrationCategory.StatutoryCbms or IntegrationCategory.StatutoryVcts)
        {
            throw new DomainException(
                $"Direct generic outbox enqueue is prohibited for statutory category '{conn.Category}'; use the authoritative /api/v1/integrations/connectors endpoint.",
                "STATUTORY_GENERIC_ENQUEUE_PROHIBITED");
        }
        var created = await _hub.EnqueueOutboxEventAsync(request, ct);
        return StatusCode(StatusCodes.Status201Created, created);
    }

    [HttpPost("process-batch")]
    [HasAnyPermission(Permissions.Integrations.OutboxReplay, Permissions.Integrations.Manage)]
    public async Task<ActionResult<IntegrationOutboxSweepResult>> ProcessBatch(
        [FromQuery] int batchSize = 20,
        [FromQuery] Guid? connectionId = null,
        CancellationToken ct = default)
    {
        var caller = await _auth.VerifyCallerAsync(OutboxReplayPerms, ct);
        if (caller.UserType != UserType.Staff)
            throw new Warehouse3PL.Domain.Exceptions.ForbiddenException("Only authorized Staff may trigger manual outbox batch sweeps.");

        IntegrationExecutionScope scope;
        if (caller.IsSuperAdmin)
        {
            scope = connectionId.HasValue
                ? IntegrationExecutionScope.ForAuthorizedConnections([connectionId.Value])
                : IntegrationExecutionScope.TrustedSystemWorker();
        }
        else
        {
            // R02: Non-SuperAdmin Staff may NEVER run system-wide unscoped sweeps; must target an authorized connection
            if (!connectionId.HasValue)
            {
                throw new Warehouse3PL.Domain.Exceptions.ForbiddenException(
                    "System-wide manual outbox sweeps require SuperAdmin privileges. Specify an authorized connectionId for facility-scoped processing.");
            }

            var conn = await _hub.GetConnectionByIdAsync(connectionId.Value, ct);
            if (conn == null) return NotFound();
            _auth.EnsureConnectionAccess(caller, conn.Category, conn.FacilityId, conn.ClientId, isWrite: true, "scoped outbox batch sweep");
            scope = IntegrationExecutionScope.ForAuthorizedConnections([conn.Id], conn.ClientId, conn.FacilityId);
        }

        return Ok(await _hub.ProcessPendingBatchAsync($"manual-sweep-{caller.UserId:N}", batchSize, cancellationToken: ct, executionScope: scope));
    }

    [HttpPost("{id:guid}/replay")]
    [HasPermission(Permissions.Integrations.OutboxReplay)]
    public async Task<ActionResult<IntegrationOutboxEventDto>> Replay(
        [FromRoute] Guid id,
        [FromBody] ReplayOutboxEventRequest request,
        CancellationToken ct)
    {
        var caller = await _auth.VerifyCallerAsync([Permissions.Integrations.OutboxReplay], ct);
        var ev = await _hub.GetOutboxEventByIdAsync(id, ct);
        if (ev == null) return NotFound();

        var conn = await _hub.GetConnectionByIdAsync(ev.IntegrationConnectionId, ct);
        if (conn == null) return NotFound();
        _auth.EnsureConnectionAccess(caller, conn.Category, conn.FacilityId, conn.ClientId, isWrite: true, "outbox DLQ replay");

        return Ok(await _hub.ReplayOutboxEventAsync(id, request, ct));
    }

    [HttpPost("{id:guid}/cancel")]
    [HasAnyPermission(Permissions.Integrations.OutboxReplay, Permissions.Integrations.Manage)]
    public async Task<ActionResult<IntegrationOutboxEventDto>> Cancel(
        [FromRoute] Guid id,
        [FromBody] IntegrationLifecycleActionRequest? request,
        CancellationToken ct)
    {
        var caller = await _auth.VerifyCallerAsync(OutboxReplayPerms, ct);
        var ev = await _hub.GetOutboxEventByIdAsync(id, ct);
        if (ev == null) return NotFound();

        var conn = await _hub.GetConnectionByIdAsync(ev.IntegrationConnectionId, ct);
        if (conn == null) return NotFound();
        _auth.EnsureConnectionAccess(caller, conn.Category, conn.FacilityId, conn.ClientId, isWrite: true, "outbox event cancellation");

        return Ok(await _hub.CancelOutboxEventAsync(id, request?.Reason ?? "Cancelled by operator", ct));
    }
}
