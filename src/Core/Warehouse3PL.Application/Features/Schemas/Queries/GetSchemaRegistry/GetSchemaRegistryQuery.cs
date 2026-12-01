using MediatR;

namespace Warehouse3PL.Application.Features.Schemas.Queries.GetSchemaRegistry;

public record GetSchemaRegistryQuery(
    Guid? FacilityId = null,
    Guid? ClientId = null) : IRequest<ResolvedRegistryEnvelope>;

public sealed class GetSchemaRegistryQueryHandler : IRequestHandler<GetSchemaRegistryQuery, ResolvedRegistryEnvelope>
{
    private readonly ISchemaEngineService _engine;

    public GetSchemaRegistryQueryHandler(ISchemaEngineService engine)
    {
        _engine = engine;
    }

    public Task<ResolvedRegistryEnvelope> Handle(GetSchemaRegistryQuery request, CancellationToken cancellationToken) =>
        _engine.ResolveAuthorizedRegistryAsync(request.FacilityId, request.ClientId, cancellationToken);
}
