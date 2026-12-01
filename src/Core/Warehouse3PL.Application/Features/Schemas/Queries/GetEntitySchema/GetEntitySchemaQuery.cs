using MediatR;
using Microsoft.Extensions.Caching.Memory;
using Warehouse3PL.Application.Common.Interfaces;

namespace Warehouse3PL.Application.Features.Schemas.Queries.GetEntitySchema;

public record GetEntitySchemaQuery(
    string EntityName,
    Guid? FacilityId = null,
    Guid? ClientId = null) : IRequest<EntitySchemaDto>;

public record GetEntitySchemaEnvelopeQuery(
    string EntityName,
    Guid? FacilityId = null,
    Guid? ClientId = null) : IRequest<ResolvedSchemaEnvelope>;

public class GetEntitySchemaQueryHandler :
    IRequestHandler<GetEntitySchemaQuery, EntitySchemaDto>,
    IRequestHandler<GetEntitySchemaEnvelopeQuery, ResolvedSchemaEnvelope>
{
    private readonly ISchemaEngineService _engine;

    public GetEntitySchemaQueryHandler(
        ICurrentUserContext currentUser,
        IApplicationDbContext? db = null,
        IMemoryCache? memoryCache = null,
        IConfigurationConsistencyService? consistencyService = null)
    {
        _engine = new SchemaEngineService(currentUser, db, memoryCache, consistencyService);
    }

    public async Task<EntitySchemaDto> Handle(GetEntitySchemaQuery request, CancellationToken cancellationToken)
    {
        var envelope = await _engine.ResolveEffectiveSchemaAsync(
            request.EntityName,
            request.FacilityId,
            request.ClientId,
            cancellationToken);
        return envelope.Schema;
    }

    public Task<ResolvedSchemaEnvelope> Handle(GetEntitySchemaEnvelopeQuery request, CancellationToken cancellationToken) =>
        _engine.ResolveEffectiveSchemaAsync(
            request.EntityName,
            request.FacilityId,
            request.ClientId,
            cancellationToken);
}
