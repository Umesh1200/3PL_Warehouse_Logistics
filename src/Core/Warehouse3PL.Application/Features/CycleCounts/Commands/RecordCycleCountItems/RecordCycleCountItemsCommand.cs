using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Entities.Inventory;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Application.Features.CycleCounts.Commands.RecordCycleCountItems;

public record CountObservationDto(Guid ItemCountId, decimal CountedQty);

public record RecordCycleCountItemsCommand(Guid CycleCountId, List<CountObservationDto> Observations) : IRequest<bool>;

public class RecordCycleCountItemsCommandValidator : AbstractValidator<RecordCycleCountItemsCommand>
{
    public RecordCycleCountItemsCommandValidator()
    {
        RuleFor(x => x.CycleCountId).NotEmpty();
        RuleFor(x => x.Observations).NotEmpty();
        RuleForEach(x => x.Observations).ChildRules(o =>
        {
            o.RuleFor(x => x.ItemCountId).NotEmpty();
            o.RuleFor(x => x.CountedQty).GreaterThanOrEqualTo(0m);
        });
    }
}

public class RecordCycleCountItemsCommandHandler : IRequestHandler<RecordCycleCountItemsCommand, bool>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserContext _currentUser;

    public RecordCycleCountItemsCommandHandler(
        IApplicationDbContext context,
        ICurrentUserContext currentUser)
    {
        _context = context;
        _currentUser = currentUser;
    }

    public async Task<bool> Handle(RecordCycleCountItemsCommand request, CancellationToken cancellationToken)
    {
        return await _context.ExecuteInTransactionAsync(async () =>
        {
            var count = await _context.CycleCounts
                .Include(cc => cc.Items).ThenInclude(i => i.Item)
                .FirstOrDefaultAsync(cc => cc.Id == request.CycleCountId, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(CycleCount), request.CycleCountId);

            if (count.Status is not (CycleCountStatus.Scheduled or CycleCountStatus.InProgress))
            {
                throw new InvalidOperationException($"Cannot record counts when cycle count status is '{count.Status}'.");
            }

            if (count.Status == CycleCountStatus.Scheduled)
            {
                count.Status = CycleCountStatus.InProgress;
                count.StartedAt ??= DateTime.UtcNow;
            }

            var policyIds = count.Items
                .Select(i => i.AppliedPolicyId)
                .Where(id => id.HasValue)
                .Select(id => id!.Value)
                .Concat(count.AppliedPolicyId.HasValue ? new[] { count.AppliedPolicyId.Value } : Array.Empty<Guid>())
                .Distinct()
                .ToList();

            var policies = policyIds.Count == 0
                ? new Dictionary<Guid, CycleCountPolicy>()
                : await _context.CycleCountPolicies
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .Where(p => policyIds.Contains(p.Id))
                    .ToDictionaryAsync(p => p.Id, cancellationToken);

            var itemMap = count.Items.ToDictionary(i => i.Id);
            var autoReconcileItems = new List<(CycleCountItem Item, CycleCountPolicy Policy)>();

            foreach (var obs in request.Observations)
            {
                if (obs.CountedQty < 0m)
                {
                    throw new InvalidOperationException("CountedQty cannot be negative.");
                }

                if (!itemMap.TryGetValue(obs.ItemCountId, out var item))
                {
                    throw new EntityNotFoundException(nameof(CycleCountItem), obs.ItemCountId);
                }

                if (item.IsReconciled)
                {
                    throw new InvalidOperationException($"Cycle count item '{item.Id}' is already reconciled and cannot be modified.");
                }

                CycleCountPolicy? policy = null;
                if (item.AppliedPolicyId.HasValue)
                {
                    policies.TryGetValue(item.AppliedPolicyId.Value, out policy);
                }
                else if (count.AppliedPolicyId.HasValue)
                {
                    policies.TryGetValue(count.AppliedPolicyId.Value, out policy);
                }

                var isRecount = item.RequiresRecount;
                if (isRecount)
                {
                    item.RecountCount++;
                }

                item.CountedQty = obs.CountedQty;
                item.CounterUserId = _currentUser.UserId;
                item.CountedAt = DateTime.UtcNow;

                var exceedsThreshold = CycleCountPolicyEvaluator.RequiresRecountForObservation(item.ExpectedQty, obs.CountedQty, policy);
                var maxAttempts = policy?.MaxRecountAttempts ?? 2;
                item.RequiresRecount = exceedsThreshold && item.RecountCount < maxAttempts;

                if (!item.RequiresRecount
                    && policy is { AllowAutoReconcileWithinTolerance: true }
                    && CycleCountPolicyEvaluator.IsWithinTolerance(item.ExpectedQty, obs.CountedQty, policy))
                {
                    autoReconcileItems.Add((item, policy));
                }
            }

            if (autoReconcileItems.Count > 0)
            {
                var itemIds = autoReconcileItems.Select(x => x.Item.ItemId).Distinct().ToList();
                await _context.AcquireSharedItemLifecycleLocksAsync(itemIds, cancellationToken);

                foreach (var (countItem, _) in autoReconcileItems)
                {
                    var variance = countItem.CountedQty!.Value - countItem.ExpectedQty;
                    if (variance != 0m)
                    {
                        var stock = await _context.StockOnHand
                            .FirstOrDefaultAsync(s =>
                                s.FacilityId == count.FacilityId &&
                                s.LocationId == countItem.LocationId &&
                                s.ItemId == countItem.ItemId &&
                                s.LotId == countItem.LotId, cancellationToken);

                        if (stock != null)
                        {
                            await using var stockLock = await _context.AcquireStockAllocationLocksAsync(new[] { stock.Id }, cancellationToken);
                            stock.QtyAvailable = Math.Max(0, stock.QtyAvailable + variance);
                            stock.LastCountedAt = DateTime.UtcNow;
                            stock.Version++;

                            var reason = variance > 0 ? AdjustmentReasonCode.FoundStock : AdjustmentReasonCode.Miscount;
                            _context.InventoryAdjustments.Add(new InventoryAdjustment
                            {
                                ClientId = stock.ClientId,
                                FacilityId = count.FacilityId,
                                StockId = stock.Id,
                                ItemId = countItem.ItemId,
                                LocationId = countItem.LocationId,
                                LotId = countItem.LotId,
                                QtyAdjusted = variance,
                                ReasonCode = reason,
                                ReasonNotes = $"Auto-reconciled within policy tolerance for count {count.CountNumber}",
                                ApprovedByUserId = _currentUser.UserId,
                                AccountingImpactAmount = variance * (countItem.Item?.UnitPrice ?? 0m),
                                CreatedAt = DateTime.UtcNow
                            });

                            _context.InventoryTransactions.Add(new InventoryTransaction
                            {
                                ClientId = stock.ClientId,
                                FacilityId = count.FacilityId,
                                ItemId = countItem.ItemId,
                                LotId = countItem.LotId,
                                FromLocationId = countItem.LocationId,
                                ToLocationId = countItem.LocationId,
                                TxType = InventoryTxType.CycleCount,
                                Quantity = Math.Abs(variance),
                                ReferenceType = "CYCLE_COUNT",
                                ReferenceId = count.Id,
                                UserId = _currentUser.UserId,
                                Notes = $"Auto-reconciled variance of {variance:+#.##;-#.##;0} units",
                                TxTimestamp = DateTime.UtcNow
                            });
                        }
                    }

                    countItem.IsReconciled = true;
                    countItem.ApprovedByUserId = _currentUser.UserId;
                    countItem.ApprovedAt = DateTime.UtcNow;
                }
            }

            if (count.Items.All(i => i.IsReconciled))
            {
                count.Status = CycleCountStatus.Completed;
                count.CompletedAt = DateTime.UtcNow;
            }
            else if (count.Items.All(i => i.CountedQty.HasValue && !i.RequiresRecount))
            {
                count.Status = CycleCountStatus.PendingApproval;
            }

            await _context.SaveChangesAsync(cancellationToken);
            return true;
        }, cancellationToken);
    }
}
