using MediatR;
using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Application.Features.Putaway.Strategies.Queries.GetPutawayStrategies;

public record GetPutawayStrategiesQuery(Guid FacilityId, Guid? ClientId = null) : IRequest<List<PutawayStrategyRuleDto>>;

public class GetPutawayStrategiesQueryHandler : IRequestHandler<GetPutawayStrategiesQuery, List<PutawayStrategyRuleDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserContext _currentUser;
    private readonly WarehouseOperationalAuthorization _operationalAuth;
    private readonly PolicyMasterAuthorization _policyAuth;

    public GetPutawayStrategiesQueryHandler(
        IApplicationDbContext context,
        ICurrentUserContext currentUser,
        WarehouseOperationalAuthorization operationalAuth,
        PolicyMasterAuthorization? policyAuth = null)
    {
        _context = context;
        _currentUser = currentUser;
        _operationalAuth = operationalAuth;
        _policyAuth = policyAuth ?? new PolicyMasterAuthorization(context, currentUser);
    }

    public async Task<List<PutawayStrategyRuleDto>> Handle(GetPutawayStrategiesQuery request, CancellationToken cancellationToken)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(request.FacilityId, nameof(request.FacilityId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(request.ClientId, nameof(request.ClientId));

        var (_, _, scopedClientId, scopedFacilityId) = await _policyAuth.AuthorizeReadAsync(
            request.ClientId,
            request.FacilityId,
            Permissions.Inbound.PutawayRules,
            cancellationToken);

        var targetFacilityId = scopedFacilityId ?? request.FacilityId;
        var query = _context.PutawayStrategyRules
            .AsNoTracking()
            .Where(r => r.FacilityId == targetFacilityId && r.IsActive && !r.IsDeleted);

        if (scopedClientId.HasValue)
        {
            query = query.Where(r => r.ClientId == scopedClientId.Value || r.ClientId == null);
        }

        var rules = await query
            .OrderBy(r => r.ClientId.HasValue ? 0 : 1)
            .ThenBy(r => r.Sequence)
            .ThenBy(r => r.Id)
            .ToListAsync(cancellationToken);

        return rules.Select(r => new PutawayStrategyRuleDto
        {
            Id = r.Id,
            ClientId = r.ClientId,
            PolicyScope = r.PolicyScope,
            FacilityId = r.FacilityId,
            ItemCategoryId = r.ItemCategoryId,
            PreferredZoneId = r.PreferredZoneId,
            PreferredLocationType = r.PreferredLocationType,
            Sequence = r.Sequence,
            RuleName = r.RuleName,
            TempClassRequirement = r.TempClassRequirement,
            TargetVelocity = r.TargetVelocity,
            PreferConsolidation = r.PreferConsolidation,
            AllowDynamicOverflow = r.AllowDynamicOverflow,
            EffectiveFromUtc = r.EffectiveFromUtc,
            EffectiveToUtc = r.EffectiveToUtc,
            ConfigRevision = r.ConfigRevision,
            IsActive = r.IsActive,
            Version = r.Version
        }).ToList();
    }
}

