using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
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

    public CreatePutawayStrategyCommandHandler(
        IApplicationDbContext context,
        ICurrentUserContext currentUser)
    {
        _context = context;
        _currentUser = currentUser;
    }

    public async Task<PutawayStrategyRuleDto> Handle(CreatePutawayStrategyCommand request, CancellationToken cancellationToken)
    {
        if (!_currentUser.IsAuthenticated)
        {
            throw new UnauthorizedException("Authentication is required to manage putaway strategy rules.");
        }

        if (!Enum.IsDefined(typeof(StorageTempClass), request.TempClassRequirement))
        {
            throw new ValidationException(nameof(request.TempClassRequirement), $"Invalid storage temperature class '{request.TempClassRequirement}'.");
        }

        if (request.TargetVelocity.HasValue && !Enum.IsDefined(typeof(VelocityClass), request.TargetVelocity.Value))
        {
            throw new ValidationException(nameof(request.TargetVelocity), $"Invalid target velocity class '{request.TargetVelocity.Value}'.");
        }

        var isVerifiedSuperAdmin = _currentUser.IsSuperAdmin && _currentUser.UserType == UserType.Staff;
        if (!isVerifiedSuperAdmin)
        {
            if (_currentUser.UserType != UserType.Staff)
            {
                throw new ForbiddenException("Only authorized warehouse staff can configure putaway strategy rules.");
            }

            if (!_currentUser.HasPermission(Permissions.Inbound.PutawayRules))
            {
                throw new ForbiddenException("Permission 'inbound:putaway:rules' is required to configure putaway strategy rules.");
            }

            if (!_currentUser.FacilityId.HasValue || _currentUser.FacilityId.Value != request.FacilityId)
            {
                throw new ForbiddenException($"Staff member is not authorized to configure putaway strategy rules in facility '{request.FacilityId}'.");
            }

            if (_currentUser.RequestedFacilityId.HasValue && _currentUser.RequestedFacilityId.Value != _currentUser.FacilityId.Value)
            {
                throw new ForbiddenException("Requested facility header does not match assigned facility.");
            }
        }

        var facilityActive = await _context.Facilities
            .AsNoTracking()
            .AnyAsync(f => f.Id == request.FacilityId && !f.IsDeleted && f.IsActive, cancellationToken);
        if (!facilityActive)
        {
            throw new EntityNotFoundException(nameof(Facility), request.FacilityId);
        }

        Guid? normalizedClientId = request.ClientId.HasValue && request.ClientId.Value != Guid.Empty
            ? request.ClientId.Value
            : null;

        if (normalizedClientId.HasValue)
        {
            var hasActiveClientFacilityAccess = await _context.ClientFacilityAccesses
                .AsNoTracking()
                .AnyAsync(a => a.ClientId == normalizedClientId.Value &&
                               a.FacilityId == request.FacilityId &&
                               a.Status == FacilityAccessStatus.Active &&
                               !a.Client.IsDeleted &&
                               a.Client.Status == ClientStatus.Active,
                    cancellationToken);

            if (!hasActiveClientFacilityAccess)
            {
                throw new ForbiddenException($"Client '{normalizedClientId}' does not have an active relationship with facility '{request.FacilityId}'.");
            }
        }

        if (request.EffectiveFromUtc.HasValue && request.EffectiveToUtc.HasValue && request.EffectiveFromUtc > request.EffectiveToUtc)
        {
            throw new ValidationException(nameof(request.EffectiveToUtc), "EffectiveToUtc must be greater than or equal to EffectiveFromUtc.");
        }

        if (request.ItemCategoryId.HasValue)
        {
            var categoryExists = await _context.ItemCategories
                .AsNoTracking()
                .AnyAsync(c => c.Id == request.ItemCategoryId.Value &&
                               c.IsActive,
                    cancellationToken);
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
            ClientId = normalizedClientId,
            PolicyScope = normalizedClientId.HasValue ? PolicyScope.ClientOverride : PolicyScope.FacilityDefault,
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
}

