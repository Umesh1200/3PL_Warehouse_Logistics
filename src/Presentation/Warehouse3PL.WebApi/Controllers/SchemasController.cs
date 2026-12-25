using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Warehouse3PL.Application.Features.Schemas;
using Warehouse3PL.Application.Features.Schemas.Queries.GetEntitySchema;
using Warehouse3PL.Application.Features.Schemas.Queries.GetSchemaRegistry;

namespace Warehouse3PL.WebApi.Controllers;

[Authorize]
[Tags("Metadata Schema Engine")]
public class SchemasController : BaseApiController
{
    /// <summary>
    /// Retrieve the authorized administration schema registry filtered by the caller's DB-verified RBAC and scope.
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<SchemaRegistryEntryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status304NotModified)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<IReadOnlyList<SchemaRegistryEntryDto>>> GetRegistry(
        [FromQuery] Guid? facilityId,
        [FromQuery] Guid? clientId,
        CancellationToken ct)
    {
        var envelope = await Mediator.Send(new GetSchemaRegistryQuery(facilityId, clientId), ct);
        ApplyScopedCacheHeaders(envelope.ETag);

        if (MatchesIfNoneMatch(envelope.ETag))
        {
            return StatusCode(StatusCodes.Status304NotModified);
        }

        return Ok(envelope.Entries);
    }

    /// <summary>
    /// Retrieve authoritative, overlay-merged, and permission-pruned EntitySchema for a given entity.
    /// </summary>
    [HttpGet("{entityName}")]
    [ProducesResponseType(typeof(EntitySchemaDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status304NotModified)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<EntitySchemaDto>> GetSchema(
        [FromRoute] string entityName,
        [FromQuery] Guid? facilityId,
        [FromQuery] Guid? clientId,
        CancellationToken ct)
    {
        var envelope = await Mediator.Send(new GetEntitySchemaEnvelopeQuery(entityName, facilityId, clientId), ct);
        ApplyScopedCacheHeaders(envelope.ETag);

        if (MatchesIfNoneMatch(envelope.ETag))
        {
            return StatusCode(StatusCodes.Status304NotModified);
        }

        return Ok(envelope.Schema);
    }

    private void ApplyScopedCacheHeaders(string etag)
    {
        Response.Headers.ETag = $"\"{etag}\"";
        Response.Headers.CacheControl = "private, no-cache";
        Response.Headers.Vary = "Authorization, X-Facility-Id, X-Tenant-Id";
    }

    private bool MatchesIfNoneMatch(string currentEtag)
    {
        var rawValues = Request.Headers.IfNoneMatch;
        if (rawValues.Count == 0)
        {
            return false;
        }

        var quoted = $"\"{currentEtag}\"";
        foreach (var headerVal in rawValues)
        {
            if (string.IsNullOrWhiteSpace(headerVal))
            {
                continue;
            }

            foreach (var token in headerVal.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var clean = token.StartsWith("W/", StringComparison.OrdinalIgnoreCase)
                    ? token[2..].Trim()
                    : token;

                if (string.Equals(clean, quoted, StringComparison.Ordinal) ||
                    string.Equals(clean, currentEtag, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
