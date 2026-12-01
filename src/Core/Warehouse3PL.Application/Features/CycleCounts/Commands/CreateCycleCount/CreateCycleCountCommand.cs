using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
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

    public CreateCycleCountCommandHandler(
        IApplicationDbContext context,
        IMdm25PolicyMasterService? policyService = null,
        ICurrentUserContext? currentUser = null)
    {
        _context = context;
        _policyService = policyService;
        _currentUser = currentUser;
    }

    public async Task<CycleCountDto> Handle(CreateCycleCountCommand request, CancellationToken cancellationToken)
    {
        async Task<CycleCountDto> ExecuteAsync()
        {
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
                    cancellationToken)
                : null;

            // Query active stock records to populate count items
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

            if (request.CountType == CycleCountType.AbcVelocity)
            {
                // Focus on high velocity A-items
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
                            cancellationToken)
                        : null;
                }
            }

            if (request.CountType == CycleCountType.AbcVelocity)
            {
                var nowUtc = DateTime.UtcNow;
                targetStock = targetStock.Where(s =>
                {
                    if (!s.LastCountedAt.HasValue)
                    {
                        return true;
                    }

                    var policy = itemPolicyCache[(s.ClientId, s.Location.ZoneId, s.ItemId)] ?? countPolicy;
                    var intervalDays = policy?.AbcClassACountIntervalDays ?? 0;
                    return intervalDays <= 0 || s.LastCountedAt.Value <= nowUtc.AddDays(-intervalDays);
                }).ToList();
            }

            var isBlindCount = (countPolicy?.RequireBlindCount == true)
                || itemPolicyCache.Values.Any(p => p?.RequireBlindCount == true);

            var countNumber = $"CC-{facility.FacilityCode}-{DateTime.UtcNow:yyyyMMddHHmmss}";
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
                cycleCount.Items.Add(new CycleCountItem
                {
                    LocationId = s.LocationId,
                    ItemId = s.ItemId,
                    LotId = s.LotId,
                    ExpectedQty = s.TotalQuantity,
                    CountedQty = null,
                    IsReconciled = false,
                    AppliedPolicyId = itemPolicy?.Id
                });
            }

            _context.CycleCounts.Add(cycleCount);
            await _context.SaveChangesAsync(cancellationToken);

            var stockLookup = targetStock.ToDictionary(s => (s.LocationId, s.ItemId, s.LotId));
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
                    stockLookup.TryGetValue((ci.LocationId, ci.ItemId, ci.LotId), out var st);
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
