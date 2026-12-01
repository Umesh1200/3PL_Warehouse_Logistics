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

namespace Warehouse3PL.Application.Features.CycleCounts.Commands.CreateCycleCount;

public record CreateCycleCountCommand : IRequest<CycleCountDto>
{
    public Guid FacilityId { get; init; }
    public Guid? ZoneId { get; init; }
    public CycleCountType CountType { get; init; } = CycleCountType.AbcVelocity;
    public DateTime? ScheduledDate { get; init; }
    public string? Notes { get; init; }
}

public class CreateCycleCountCommandValidator : AbstractValidator<CreateCycleCountCommand>
{
    public CreateCycleCountCommandValidator()
    {
        RuleFor(x => x.FacilityId).NotEmpty();
        RuleFor(x => x.CountType).IsInEnum();
    }
}

public class CreateCycleCountCommandHandler : IRequestHandler<CreateCycleCountCommand, CycleCountDto>
{
    private readonly IApplicationDbContext _context;
    private readonly IMdm25PolicyMasterService? _policyService;
    private readonly ICurrentUserContext? _currentUser;
    private readonly PolicyMasterAuthorization? _policyAuth;

    public CreateCycleCountCommandHandler(
        IApplicationDbContext context,
        IMdm25PolicyMasterService? policyService = null,
        ICurrentUserContext? currentUser = null,
        PolicyMasterAuthorization? policyAuth = null)
    {
        _context = context;
        _policyService = policyService;
        _currentUser = currentUser;
        _policyAuth = policyAuth;
    }

    public async Task<CycleCountDto> Handle(CreateCycleCountCommand request, CancellationToken cancellationToken)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(request.FacilityId, nameof(request.FacilityId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(request.ZoneId, nameof(request.ZoneId));

        await CycleCountPolicyEvaluator.AuthorizeStaffCycleCountAsync(
            _context,
            _currentUser,
            _policyAuth,
            request.FacilityId,
            Permissions.Inventory.Count,
            isWrite: true,
            cancellationToken);

        async Task<CycleCountDto> ExecuteAsync()
        {
            await CycleCountPolicyEvaluator.AuthorizeStaffCycleCountAsync(
                _context,
                _currentUser,
                _policyAuth,
                request.FacilityId,
                Permissions.Inventory.Count,
                isWrite: true,
                cancellationToken);

            var facility = await _context.Facilities
                .IgnoreQueryFilters()
                .AsNoTracking()
                .FirstOrDefaultAsync(f => f.Id == request.FacilityId && !f.IsDeleted, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(Facility), request.FacilityId);

            if (!facility.IsActive)
            {
                throw new ForbiddenException($"Facility '{facility.FacilityCode}' is inactive and cannot start new cycle counts.");
            }

            if (request.ZoneId.HasValue)
            {
                var zone = await _context.WarehouseZones
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .FirstOrDefaultAsync(z => z.Id == request.ZoneId.Value && z.FacilityId == request.FacilityId && !z.IsDeleted, cancellationToken)
                    ?? throw new EntityNotFoundException(nameof(WarehouseZone), request.ZoneId.Value);

                if (!zone.IsActive)
                {
                    throw new ForbiddenException($"Zone '{zone.ZoneCode}' is inactive and cannot start new cycle counts.");
                }
            }

            var countPolicy = _policyService != null
                ? await _policyService.ResolveEffectiveCycleCountPolicyAsync(
                    request.FacilityId,
                    clientId: null,
                    zoneId: request.ZoneId,
                    itemId: null,
                    cancellationToken,
                    request.CountType)
                : null;

            var nowUtc = DateTime.UtcNow;
            var hasAnyActiveFacilityPolicy = countPolicy != null || await _context.CycleCountPolicies
                .AsNoTracking()
                .AnyAsync(p => p.FacilityId == request.FacilityId &&
                               !p.IsDeleted &&
                               p.IsActive &&
                               p.EffectiveFromUtc <= nowUtc &&
                               (!p.EffectiveToUtc.HasValue || p.EffectiveToUtc.Value >= nowUtc) &&
                               (!p.CountType.HasValue || p.CountType == request.CountType),
                    cancellationToken);

            var stockQuery = _context.StockOnHand
                .AsNoTracking()
                .Include(s => s.Item)
                .Include(s => s.Location)
                .Include(s => s.Lot)
                .Where(s => s.FacilityId == request.FacilityId &&
                            (s.QtyAvailable + s.QtyAllocated + s.QtyReserved + s.QtyQuarantined + s.QtyDamaged + s.QtyOnHold) > 0);

            if (request.ZoneId.HasValue)
            {
                stockQuery = stockQuery.Where(s => s.Location.ZoneId == request.ZoneId.Value);
            }

            // Preserve legacy A-item filter when no CycleCountPolicy governs ABC intervals;
            // when a CycleCountPolicy is active, evaluate A, B, and C items against configured intervals.
            if (request.CountType == CycleCountType.AbcVelocity && !hasAnyActiveFacilityPolicy)
            {
                stockQuery = stockQuery.Where(s => s.Item.AbcVelocity == AbcVelocity.A);
            }

            var targetStock = await stockQuery.Take(100).ToListAsync(cancellationToken);

            var itemPolicyCache = new Dictionary<(Guid ClientId, Guid? ZoneId, Guid ItemId), CycleCountPolicyDto?>();
            foreach (var s in targetStock)
            {
                var key = (s.ClientId, s.Location.ZoneId, s.ItemId);
                if (!itemPolicyCache.ContainsKey(key))
                {
                    itemPolicyCache[key] = _policyService != null
                        ? await _policyService.ResolveEffectiveCycleCountPolicyAsync(
                            request.FacilityId,
                            s.ClientId,
                            s.Location.ZoneId,
                            s.ItemId,
                            cancellationToken,
                            request.CountType)
                        : null;
                }
            }

            if (request.CountType == CycleCountType.AbcVelocity && hasAnyActiveFacilityPolicy)
            {
                targetStock = targetStock.Where(s =>
                {
                    var policy = itemPolicyCache[(s.ClientId, s.Location.ZoneId, s.ItemId)] ?? countPolicy;
                    if (policy == null)
                    {
                        return s.Item.AbcVelocity == AbcVelocity.A;
                    }

                    var intervalDays = s.Item.AbcVelocity switch
                    {
                        AbcVelocity.A => policy.AbcClassACountIntervalDays,
                        AbcVelocity.B => policy.AbcClassBCountIntervalDays,
                        AbcVelocity.C => policy.AbcClassCCountIntervalDays,
                        _ => policy.AbcClassCCountIntervalDays
                    };

                    return !s.LastCountedAt.HasValue || s.LastCountedAt.Value <= nowUtc.AddDays(-intervalDays);
                }).ToList();
            }

            var isBlindCount = request.CountType == CycleCountType.Blind
                || (countPolicy?.RequireBlindCount == true)
                || itemPolicyCache.Values.Any(p => p?.RequireBlindCount == true);

            var countNumber = $"CC-{facility.FacilityCode}-{DateTime.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";
            var cycleCount = new CycleCount
            {
                FacilityId = request.FacilityId,
                ZoneId = request.ZoneId,
                CountNumber = countNumber,
                CountType = request.CountType,
                Status = CycleCountStatus.InProgress,
                IsBlindCount = isBlindCount,
                AppliedPolicyId = countPolicy?.Id,
                ScheduledDate = request.ScheduledDate ?? DateTime.UtcNow,
                StartedAt = DateTime.UtcNow,
                Notes = request.Notes
            };

            foreach (var s in targetStock)
            {
                var itemPolicy = itemPolicyCache[(s.ClientId, s.Location.ZoneId, s.ItemId)] ?? countPolicy;
                var hasPolicy = itemPolicy != null;
                var reqSup = hasPolicy && itemPolicy!.RequireSupervisorApproval;
                var allowAuto = hasPolicy && !reqSup && itemPolicy!.AllowAutoReconcileWithinTolerance;

                cycleCount.Items.Add(new CycleCountItem
                {
                    LocationId = s.LocationId,
                    ItemId = s.ItemId,
                    LotId = s.LotId,
                    StockOnHandId = s.Id,
                    ExpectedStockVersion = s.Version,
                    ExpectedQty = s.TotalQuantity,
                    CountedQty = null,
                    IsReconciled = false,
                    AppliedPolicyId = itemPolicy?.Id,
                    AppliedPolicyConfigRevision = itemPolicy?.ConfigRevision,
                    HasPolicySnapshot = hasPolicy,
                    SnapshotRequireBlindCount = isBlindCount || (itemPolicy?.RequireBlindCount ?? false),
                    SnapshotAbsoluteQtyTolerance = itemPolicy?.AbsoluteQtyTolerance ?? 0m,
                    SnapshotPercentageTolerance = itemPolicy?.PercentageTolerance ?? 0m,
                    SnapshotToleranceCombinationMode = itemPolicy?.ToleranceCombinationMode ?? CycleCountToleranceMode.EitherWithinTolerance,
                    SnapshotRecountThresholdQty = itemPolicy?.RecountThresholdQty,
                    SnapshotMaxRecountAttempts = itemPolicy?.MaxRecountAttempts ?? 2,
                    SnapshotRequireSupervisorApproval = reqSup,
                    SnapshotAllowAutoReconcileWithinTolerance = allowAuto
                });
            }

            _context.CycleCounts.Add(cycleCount);
            await _context.SaveChangesAsync(cancellationToken);

            var stockLookup = targetStock.ToDictionary(s => s.Id);
            var canSeeExpected = _currentUser == null || CycleCountPolicyEvaluator.CanSeeExpectedQty(cycleCount.IsBlindCount, _currentUser);

            return new CycleCountDto
            {
                Id = cycleCount.Id,
                FacilityId = cycleCount.FacilityId,
                ZoneId = cycleCount.ZoneId,
                CountNumber = cycleCount.CountNumber,
                CountType = cycleCount.CountType,
                Status = cycleCount.Status,
                IsBlindCount = cycleCount.IsBlindCount,
                AppliedPolicyId = cycleCount.AppliedPolicyId,
                ScheduledDate = cycleCount.ScheduledDate,
                StartedAt = cycleCount.StartedAt,
                Notes = cycleCount.Notes,
                TotalItemsCount = cycleCount.Items.Count,
                DiscrepancyCount = 0,
                Items = cycleCount.Items.Select(ci =>
                {
                    StockOnHand? st = null;
                    if (ci.StockOnHandId.HasValue)
                    {
                        stockLookup.TryGetValue(ci.StockOnHandId.Value, out st);
                    }
                    return new CycleCountItemDto
                    {
                        Id = ci.Id,
                        LocationId = ci.LocationId,
                        LocationCode = st?.Location?.LocationCode ?? string.Empty,
                        ItemId = ci.ItemId,
                        Sku = st?.Item?.Sku ?? string.Empty,
                        LotId = ci.LotId,
                        LotNumber = st?.Lot?.LotNumber,
                        ExpectedQty = canSeeExpected ? ci.ExpectedQty : null,
                        CountedQty = ci.CountedQty,
                        VarianceQty = canSeeExpected ? ci.VarianceQty : null,
                        IsReconciled = ci.IsReconciled,
                        RecountCount = ci.RecountCount,
                        RequiresRecount = ci.RequiresRecount,
                        AppliedPolicyId = ci.AppliedPolicyId,
                        CountedAt = ci.CountedAt
                    };
                }).ToList()
            };
        }

        if (request.ZoneId.HasValue)
        {
            return await _context.ExecuteWithZoneLifecycleLockAsync(
                request.FacilityId,
                request.ZoneId.Value,
                ExecuteAsync,
                cancellationToken);
        }

        return await _context.ExecuteWithFacilityHierarchyLockAsync(
            request.FacilityId,
            ExecuteAsync,
            cancellationToken);
    }
}
