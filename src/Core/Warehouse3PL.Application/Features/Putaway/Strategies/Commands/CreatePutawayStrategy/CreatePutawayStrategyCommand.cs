using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Inventory;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using ValidationException = Warehouse3PL.Domain.Exceptions.ValidationException;

namespace Warehouse3PL.Application.Features.Putaway.Strategies.Commands.CreatePutawayStrategy;

public record CreatePutawayStrategyCommand : IRequest<PutawayStrategyRuleDto>
{
    public Guid? ClientId { get; init; }
    public Guid FacilityId { get; init; }
    public int? ItemCategoryId { get; init; }
    public Guid? PreferredZoneId { get; init; }
    public LocationType? PreferredLocationType { get; init; }
    public int Sequence { get; init; }
    public string RuleName { get; init; } = string.Empty;
    public StorageTempClass TempClassRequirement { get; init; } = StorageTempClass.Ambient;
    public VelocityClass? TargetVelocity { get; init; }
    public bool PreferConsolidation { get; init; } = true;
    public bool AllowDynamicOverflow { get; init; } = false;
    public DateTime? EffectiveFromUtc { get; init; }
    public DateTime? EffectiveToUtc { get; init; }
}

public class CreatePutawayStrategyCommandValidator : AbstractValidator<CreatePutawayStrategyCommand>
{
    public CreatePutawayStrategyCommandValidator()
    {
        RuleFor(x => x.FacilityId).NotEmpty().WithMessage("FacilityId is required.");
        RuleFor(x => x.RuleName).NotEmpty().MaximumLength(150).WithMessage("RuleName is required and must not exceed 150 characters.");
        RuleFor(x => x.Sequence).GreaterThan(0).WithMessage("Sequence must be greater than zero.");
    }
}

public class CreatePutawayStrategyCommandHandler : IRequestHandler<CreatePutawayStrategyCommand, PutawayStrategyRuleDto>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserContext _currentUser;
    private readonly PolicyMasterAuthorization _policyAuth;

    public CreatePutawayStrategyCommandHandler(
        IApplicationDbContext context,
        ICurrentUserContext currentUser,
        PolicyMasterAuthorization? policyAuth = null)
    {
        _context = context;
        _currentUser = currentUser;
        _policyAuth = policyAuth ?? new PolicyMasterAuthorization(context, currentUser);
    }

    public async Task<PutawayStrategyRuleDto> Handle(CreatePutawayStrategyCommand request, CancellationToken cancellationToken)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(request.FacilityId, nameof(request.FacilityId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(request.ClientId, nameof(request.ClientId));

        if (!Enum.IsDefined(typeof(StorageTempClass), request.TempClassRequirement))
        {
            throw new ValidationException(nameof(request.TempClassRequirement), $"Invalid storage temperature class '{request.TempClassRequirement}'.");
        }

        if (request.TargetVelocity.HasValue && !Enum.IsDefined(typeof(VelocityClass), request.TargetVelocity.Value))
        {
            throw new ValidationException(nameof(request.TargetVelocity), $"Invalid target velocity class '{request.TargetVelocity.Value}'.");
        }

        if (request.EffectiveFromUtc.HasValue && request.EffectiveToUtc.HasValue && request.EffectiveFromUtc > request.EffectiveToUtc)
        {
            throw new ValidationException(nameof(request.EffectiveToUtc), "EffectiveToUtc must be greater than or equal to EffectiveFromUtc.");
        }

        await _policyAuth.AuthorizeWriteAsync(request.ClientId, request.FacilityId, Permissions.Inbound.PutawayRules, cancellationToken);

        async Task<PutawayStrategyRuleDto> ExecuteCreateAsync()
        {
            await _policyAuth.AuthorizeWriteAsync(request.ClientId, request.FacilityId, Permissions.Inbound.PutawayRules, cancellationToken);

            if (request.ItemCategoryId.HasValue)
            {
                var categoryExists = await _context.ItemCategories
                    .AsNoTracking()
                    .AnyAsync(c => c.Id == request.ItemCategoryId.Value && c.IsActive, cancellationToken);
                if (!categoryExists)
                {
                    throw new EntityNotFoundException(nameof(Warehouse3PL.Domain.Entities.Catalog.ItemCategory), request.ItemCategoryId.Value);
                }
            }

            if (request.PreferredZoneId.HasValue)
            {
                var zoneExists = await _context.WarehouseZones
                    .AsNoTracking()
                    .AnyAsync(z => z.Id == request.PreferredZoneId.Value &&
                                   z.FacilityId == request.FacilityId &&
                                   !z.IsDeleted &&
                                   z.IsActive,
                        cancellationToken);
                if (!zoneExists)
                {
                    throw new EntityNotFoundException(nameof(WarehouseZone), request.PreferredZoneId.Value);
                }
            }

            var rule = new PutawayStrategyRule
            {
                ClientId = request.ClientId,
                PolicyScope = request.ClientId.HasValue ? PolicyScope.ClientOverride : PolicyScope.FacilityDefault,
                FacilityId = request.FacilityId,
                ItemCategoryId = request.ItemCategoryId,
                PreferredZoneId = request.PreferredZoneId,
                PreferredLocationType = request.PreferredLocationType,
                Sequence = request.Sequence,
                RuleName = request.RuleName.Trim(),
                TempClassRequirement = request.TempClassRequirement,
                TargetVelocity = request.TargetVelocity,
                PreferConsolidation = request.PreferConsolidation,
                AllowDynamicOverflow = request.AllowDynamicOverflow,
                EffectiveFromUtc = request.EffectiveFromUtc ?? DateTime.UtcNow,
                EffectiveToUtc = request.EffectiveToUtc,
                ConfigRevision = 1,
                IsActive = true
            };

            _context.PutawayStrategyRules.Add(rule);
            await _context.SaveChangesAsync(cancellationToken);

            return new PutawayStrategyRuleDto
            {
                Id = rule.Id,
                ClientId = rule.ClientId,
                PolicyScope = rule.PolicyScope,
                FacilityId = rule.FacilityId,
                ItemCategoryId = rule.ItemCategoryId,
                PreferredZoneId = rule.PreferredZoneId,
                PreferredLocationType = rule.PreferredLocationType,
                Sequence = rule.Sequence,
                RuleName = rule.RuleName,
                TempClassRequirement = rule.TempClassRequirement,
                TargetVelocity = rule.TargetVelocity,
                PreferConsolidation = rule.PreferConsolidation,
                AllowDynamicOverflow = rule.AllowDynamicOverflow,
                EffectiveFromUtc = rule.EffectiveFromUtc,
                EffectiveToUtc = rule.EffectiveToUtc,
                ConfigRevision = rule.ConfigRevision,
                IsActive = rule.IsActive,
                Version = rule.Version
            };
        }

        async Task<PutawayStrategyRuleDto> ExecuteWithFacilityAndZoneLocksAsync()
        {
            if (request.ClientId.HasValue)
            {
                return await _context.ExecuteWithOperationalCommitmentLockAsync(
                    request.ClientId.Value,
                    [request.FacilityId],
                    () => request.PreferredZoneId.HasValue
                        ? _context.ExecuteWithZoneLifecycleLockAsync(request.FacilityId, request.PreferredZoneId.Value, ExecuteCreateAsync, cancellationToken)
                        : ExecuteCreateAsync(),
                    cancellationToken);
            }

            return await _context.ExecuteWithFacilityHierarchyLockAsync(
                request.FacilityId,
                () => request.PreferredZoneId.HasValue
                    ? _context.ExecuteWithZoneLifecycleLockAsync(request.FacilityId, request.PreferredZoneId.Value, ExecuteCreateAsync, cancellationToken)
                    : ExecuteCreateAsync(),
                cancellationToken);
        }

        if (request.ItemCategoryId.HasValue)
        {
            return await _context.ExecuteWithGlobalHierarchyLockAsync(
                ExecuteWithFacilityAndZoneLocksAsync,
                cancellationToken);
        }

        return await ExecuteWithFacilityAndZoneLocksAsync();
    }
}

