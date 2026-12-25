using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Domain.Entities.Catalog;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Infrastructure.Services.Allocation;

/// <summary>
/// Core coordination engine for outbound inventory allocation planning.
/// Coordinates policy lookup, strategy resolution, multi-bin candidate allocation, and shortage detection.
/// Strictly read-only in Step 2; physical reservations and mutations are executed in Step 3.
/// DB-SPEC-3PL-2026 Phase 4.2 Allocation Engine.
/// </summary>
public class AllocationEngine : IAllocationEngine
{
    private readonly IApplicationDbContext _context;
    private readonly IAllocationStrategyResolver _strategyResolver;
    private readonly IAllocationCandidateFilter _candidateFilter;

    public AllocationEngine(
        IApplicationDbContext context,
        IAllocationStrategyResolver strategyResolver,
        IAllocationCandidateFilter candidateFilter)
    {
        _context = context;
        _strategyResolver = strategyResolver;
        _candidateFilter = candidateFilter;
    }

    public async Task<LineAllocationPlan> PlanLineAllocationAsync(
        AllocationRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.StrategyOverride.HasValue && !Enum.IsDefined(typeof(AllocationStrategyType), request.StrategyOverride.Value))
        {
            throw new ValidationException(nameof(request.StrategyOverride), $"Invalid allocation strategy override '{request.StrategyOverride.Value}'.");
        }

        // 1. Resolve Policy if not provided
        var policy = request.Policy ?? await ResolvePolicyAsync(request.ClientId, request.FacilityId, request.ItemId, cancellationToken);
        request.Policy = policy;

        // 2. Determine strategy (Manual if designation criteria set, otherwise explicit validated override, otherwise policy default)
        var strategyType = request.PreferredLocationId.HasValue || request.PreferredLotId.HasValue
            ? AllocationStrategyType.Manual
            : (request.StrategyOverride ?? policy.DefaultStrategy);

        var strategy = _strategyResolver.GetStrategy(strategyType);

        // 3. Query SKU information for reporting
        var item = await _context.Items
            .AsNoTracking()
            .FirstOrDefaultAsync(i => i.Id == request.ItemId, cancellationToken);

        var plan = new LineAllocationPlan
        {
            OutboundOrderLineId = request.OutboundOrderLineId,
            ItemId = request.ItemId,
            Sku = item?.Sku ?? string.Empty,
            QuantityRequested = request.QuantityRequested,
            StrategyUsed = strategyType,
            AllowMixedLots = policy.AllowMixedLots
        };

        // 4. Select ordered eligible candidates via strategy
        var candidates = await strategy.SelectCandidatesAsync(request, cancellationToken);

        // 5. Enforce AllowMixedLots across existing line allocations and multi-bin planning
        IReadOnlyList<Domain.Entities.Inventory.StockOnHand> scopedCandidates = candidates;
        if (!policy.AllowMixedLots)
        {
            var existingLotIds = new List<Guid>();
            if (request.ExistingLotId.HasValue)
            {
                existingLotIds.Add(request.ExistingLotId.Value);
            }
            else if (request.OutboundOrderLineId != Guid.Empty)
            {
                existingLotIds = await _context.InventoryAllocations
                    .AsNoTracking()
                    .Where(a => a.OutboundOrderLineId == request.OutboundOrderLineId &&
                                !a.IsDeleted &&
                                a.Status != AllocationStatus.Released &&
                                a.Status != AllocationStatus.Cancelled &&
                                a.LotId.HasValue)
                    .Select(a => a.LotId!.Value)
                    .Distinct()
                    .ToListAsync(cancellationToken);
            }

            if (existingLotIds.Count > 1)
            {
                plan.Shortages.Add(new AllocationShortagePlan
                {
                    OutboundOrderLineId = request.OutboundOrderLineId,
                    ItemId = request.ItemId,
                    ShortageQuantity = request.QuantityRequested,
                    Reason = ShortageReason.LotRestrictionUnmet,
                    Details = "Order line already has multiple distinct lots allocated while AllowMixedLots is false."
                });
                return plan;
            }

            if (existingLotIds.Count == 1)
            {
                var lockedLotId = existingLotIds[0];
                scopedCandidates = candidates.Where(c => c.LotId == lockedLotId).ToList();
            }
            else if (candidates.Count > 0)
            {
                // Pick the first single lot in strategy order that can satisfy full demand;
                // otherwise pick the first lot in strategy order (or largest single-lot qty if partial allowed).
                var lotGroups = candidates
                    .Where(c => c.LotId.HasValue)
                    .GroupBy(c => c.LotId!.Value)
                    .Select(g => new { LotId = g.Key, TotalAvailable = g.Sum(x => x.QtyAvailable) })
                    .ToList();

                var fullLot = lotGroups.FirstOrDefault(g => g.TotalAvailable >= request.QuantityRequested);
                var chosenLotId = fullLot?.LotId
                    ?? candidates.FirstOrDefault(c => c.LotId.HasValue)?.LotId;

                if (chosenLotId.HasValue)
                {
                    scopedCandidates = candidates.Where(c => c.LotId == chosenLotId.Value).ToList();
                }
            }
        }

        // 6. Multi-bin candidate quantity evaluation
        var remainingDemand = request.QuantityRequested;
        var plannedAllocations = new List<CandidateAllocationPlan>();

        foreach (var candidate in scopedCandidates)
        {
            if (remainingDemand <= 0) break;

            var available = candidate.QtyAvailable;
            var toAllocate = Math.Min(remainingDemand, available);

            plannedAllocations.Add(new CandidateAllocationPlan
            {
                StockOnHandId = candidate.Id,
                LocationId = candidate.LocationId,
                LocationCode = candidate.Location?.LocationCode ?? string.Empty,
                LotId = candidate.LotId,
                LotNumber = candidate.Lot?.LotNumber,
                LpnCode = candidate.LpnCode ?? candidate.HandlingUnit?.LpnCode,
                QuantityAllocated = toAllocate,
                AvailableInBinBefore = available,
                AvailableInBinRemaining = available - toAllocate,
                PickSequence = candidate.Location?.PickSequence,
                ExpirationDate = candidate.Lot?.ExpirationDate,
                ReceivedAtUtc = candidate.ReceivedAtUtc ?? candidate.CreatedAt
            });

            remainingDemand -= toAllocate;
        }

        // 7. Shortage & Policy Validation
        if (remainingDemand > 0)
        {
            if (!policy.AllowPartialAllocation && plannedAllocations.Count > 0)
            {
                // Partial allocation forbidden by policy: abort line plan and record complete shortage
                plan.CandidateAllocations.Clear();
                plan.QuantityPlanned = 0m;
                plan.Shortages.Add(new AllocationShortagePlan
                {
                    OutboundOrderLineId = request.OutboundOrderLineId,
                    ItemId = request.ItemId,
                    ShortageQuantity = request.QuantityRequested,
                    Reason = ShortageReason.InsufficientStock,
                    Details = "Partial allocation disallowed by client allocation policy."
                });
            }
            else
            {
                plan.CandidateAllocations.AddRange(plannedAllocations);
                plan.QuantityPlanned = request.QuantityRequested - remainingDemand;

                // Identify specific root cause if no stock could be allocated at all
                var shortageReason = ShortageReason.InsufficientStock;
                var details = $"Unfulfilled demand shortage of {remainingDemand} units.";

                if (plannedAllocations.Count == 0)
                {
                    shortageReason = await DiagnoseShortageReasonAsync(request, cancellationToken);
                }

                plan.Shortages.Add(new AllocationShortagePlan
                {
                    OutboundOrderLineId = request.OutboundOrderLineId,
                    ItemId = request.ItemId,
                    ShortageQuantity = remainingDemand,
                    Reason = shortageReason,
                    Details = details
                });
            }
        }
        else
        {
            plan.CandidateAllocations.AddRange(plannedAllocations);
            plan.QuantityPlanned = request.QuantityRequested;
        }

        return plan;
    }

    public async Task<OrderAllocationPlan> PlanOrderAllocationAsync(
        Guid outboundOrderId,
        AllocationStrategyType? strategyOverride = null,
        CancellationToken cancellationToken = default)
    {
        if (strategyOverride.HasValue && !Enum.IsDefined(typeof(AllocationStrategyType), strategyOverride.Value))
        {
            throw new ValidationException(nameof(strategyOverride), $"Invalid allocation strategy override '{strategyOverride.Value}'.");
        }

        var order = await _context.OutboundOrders
            .AsNoTracking()
            .Include(o => o.Lines)
                .ThenInclude(l => l.Item)
            .FirstOrDefaultAsync(o => o.Id == outboundOrderId, cancellationToken);

        if (order == null)
        {
            throw new EntityNotFoundException(nameof(OutboundOrder), outboundOrderId);
        }

        if (order.IsOnHold)
        {
            throw new InvalidDomainStateException(
                $"Cannot plan allocation for order '{order.OrderNumber}' because it is currently OnHold (Reason: {order.HoldReason}).");
        }

        if (order.Status == OutboundOrderStatus.Completed || order.Status == OutboundOrderStatus.Cancelled)
        {
            throw new InvalidDomainStateException(
                $"Cannot plan allocation for order '{order.OrderNumber}' with status '{order.Status}'.");
        }

        var orderPlan = new OrderAllocationPlan
        {
            OutboundOrderId = order.Id,
            OrderNumber = order.OrderNumber,
            ClientId = order.ClientId,
            FacilityId = order.FacilityId
        };

        var activeLines = order.Lines
            .Where(l => !l.IsDeleted && l.Status != OutboundOrderLineStatus.Cancelled && l.RemainingDemand > 0)
            .OrderBy(l => l.LineNumber)
            .ToList();

        foreach (var line in activeLines)
        {
            var policy = await ResolvePolicyAsync(order.ClientId, order.FacilityId, line.ItemId, cancellationToken);

            var request = new AllocationRequest
            {
                ClientId = order.ClientId,
                FacilityId = order.FacilityId,
                OutboundOrderId = order.Id,
                OutboundOrderLineId = line.Id,
                ItemId = line.ItemId,
                QuantityRequested = line.RemainingDemand,
                RequiredLotNumber = line.RequiredLotNumber,
                MinExpiryDateUtc = line.MinExpiryDateUtc,
                Policy = policy,
                StrategyOverride = strategyOverride
            };

            var linePlan = await PlanLineAllocationAsync(request, cancellationToken);
            linePlan.LineNumber = line.LineNumber;
            orderPlan.LinePlans.Add(linePlan);
        }

        orderPlan.TotalQuantityRequested = orderPlan.LinePlans.Sum(l => l.QuantityRequested);
        orderPlan.TotalQuantityPlanned = orderPlan.LinePlans.Sum(l => l.QuantityPlanned);
        orderPlan.TotalShortageQuantity = orderPlan.LinePlans.Sum(l => l.ShortageQuantity);

        return orderPlan;
    }

    private async Task<AllocationPolicy> ResolvePolicyAsync(
        Guid clientId,
        Guid facilityId,
        Guid itemId,
        CancellationToken cancellationToken)
    {
        var itemCategoryIds = await _context.ItemCategories
            .AsNoTracking()
            .Where(c => c.IsActive && c.CategoryMappings.Any(m => m.ItemId == itemId))
            .Select(c => c.Id)
            .ToListAsync(cancellationToken);

        var nowUtc = DateTime.UtcNow;
        var candidates = await _context.AllocationPolicies
            .AsNoTracking()
            .Where(p => p.FacilityId == facilityId &&
                        (p.ClientId == clientId || p.ClientId == null) &&
                        p.IsActive &&
                        p.EffectiveFromUtc <= nowUtc &&
                        (!p.EffectiveToUtc.HasValue || p.EffectiveToUtc.Value >= nowUtc) &&
                        (!p.ItemCategoryId.HasValue || itemCategoryIds.Contains(p.ItemCategoryId.Value)))
            .ToListAsync(cancellationToken);

        var resolved = candidates
            .OrderBy(p => p.ClientId == clientId ? 0 : 1)
            .ThenBy(p => p.ItemCategoryId.HasValue ? 0 : 1)
            .ThenBy(p => p.Priority)
            .ThenBy(p => p.ItemCategoryId ?? int.MaxValue)
            .ThenBy(p => p.Id)
            .FirstOrDefault();

        return resolved ?? new AllocationPolicy
        {
            ClientId = null,
            PolicyScope = PolicyScope.FacilityDefault,
            FacilityId = facilityId,
            DefaultStrategy = AllocationStrategyType.FIFO,
            AllowPartialAllocation = true,
            AllowMixedLots = true,
            MinDaysBeforeExpiry = 0,
            Priority = 100,
            IsActive = true
        };
    }

    private async Task<ShortageReason> DiagnoseShortageReasonAsync(
        AllocationRequest request,
        CancellationToken cancellationToken)
    {
        // Query raw stock to determine why none was eligible
        var rawStock = await _context.StockOnHand
            .AsNoTracking()
            .Include(s => s.Location)
                .ThenInclude(l => l.Locks)
            .Include(s => s.Location)
                .ThenInclude(l => l.Zone)
            .Include(s => s.Location)
                .ThenInclude(l => l.StorageProfile)
            .Include(s => s.Lot)
            .Include(s => s.Item)
            .Where(s => s.ClientId == request.ClientId &&
                        s.FacilityId == request.FacilityId &&
                        s.ItemId == request.ItemId)
            .ToListAsync(cancellationToken);

        if (rawStock.Count == 0 || rawStock.All(s => s.QtyAvailable <= 0))
        {
            return ShortageReason.InsufficientStock;
        }

        // Inspect failure reasons
        foreach (var stock in rawStock)
        {
            var result = _candidateFilter.Evaluate(stock, request);
            if (!result.IsEligible && result.IneligibilityReason.HasValue)
            {
                return result.IneligibilityReason.Value;
            }
        }

        return ShortageReason.InsufficientStock;
    }
}

