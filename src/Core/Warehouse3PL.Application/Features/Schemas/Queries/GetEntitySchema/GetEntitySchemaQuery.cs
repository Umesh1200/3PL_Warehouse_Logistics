using MediatR;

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

    public GetEntitySchemaQueryHandler(ISchemaEngineService engine)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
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
