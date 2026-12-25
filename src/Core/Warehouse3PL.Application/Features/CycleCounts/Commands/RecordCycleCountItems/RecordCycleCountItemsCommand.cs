using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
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
    private readonly PolicyMasterAuthorization? _policyAuth;

    public RecordCycleCountItemsCommandHandler(
        IApplicationDbContext context,
        ICurrentUserContext currentUser,
        PolicyMasterAuthorization? policyAuth = null)
    {
        _context = context;
        _currentUser = currentUser;
        _policyAuth = policyAuth;
    }

    public async Task<bool> Handle(RecordCycleCountItemsCommand request, CancellationToken cancellationToken)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(request.CycleCountId, nameof(request.CycleCountId));
        if (request.Observations == null || request.Observations.Count == 0)
        {
            throw new Warehouse3PL.Domain.Exceptions.ValidationException(nameof(request.Observations), "At least one observation is required.");
        }

        if (request.Observations.Select(o => o.ItemCountId).Distinct().Count() != request.Observations.Count)
        {
            throw new Warehouse3PL.Domain.Exceptions.ValidationException(nameof(request.Observations), "Duplicate ItemCountId observations in the same request are not permitted.");
        }

        var preFacility = await _context.CycleCounts
            .AsNoTracking()
            .Where(cc => cc.Id == request.CycleCountId)
            .Select(cc => new { cc.FacilityId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(CycleCount), request.CycleCountId);

        await CycleCountPolicyEvaluator.AuthorizeStaffCycleCountAsync(
            _context,
            _currentUser,
            _policyAuth,
            preFacility.FacilityId,
            Permissions.Inventory.Count,
            isWrite: true,
            cancellationToken);

        return await _context.ExecuteInTransactionAsync(async () =>
        {
            await using var countLock = await _context.AcquireScopedIdempotencyLockAsync(
                "CYCLE_COUNT_LIFECYCLE",
                preFacility.FacilityId,
                request.CycleCountId.ToString("N"),
                cancellationToken);

            await CycleCountPolicyEvaluator.AuthorizeStaffCycleCountAsync(
                _context,
                _currentUser,
                _policyAuth,
                preFacility.FacilityId,
                Permissions.Inventory.Count,
                isWrite: true,
                cancellationToken);

            var count = await _context.CycleCounts
                .Include(cc => cc.Items).ThenInclude(i => i.Item)
                .FirstOrDefaultAsync(cc => cc.Id == request.CycleCountId, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(CycleCount), request.CycleCountId);

            if (count.Status is not (CycleCountStatus.Scheduled or CycleCountStatus.InProgress))
            {
                throw new InvalidDomainStateException($"Cannot record counts when cycle count status is '{count.Status}'.");
            }

            if (count.Status == CycleCountStatus.Scheduled)
            {
                count.Status = CycleCountStatus.InProgress;
                count.StartedAt ??= DateTime.UtcNow;
            }

            var itemMap = count.Items.ToDictionary(i => i.Id);
            var autoReconcileItems = new List<CycleCountItem>();

            foreach (var obs in request.Observations)
            {
                if (obs.CountedQty < 0m)
                {
                    throw new Warehouse3PL.Domain.Exceptions.ValidationException(nameof(obs.CountedQty), "CountedQty cannot be negative.");
                }

                if (!itemMap.TryGetValue(obs.ItemCountId, out var item))
                {
                    throw new EntityNotFoundException(nameof(CycleCountItem), obs.ItemCountId);
                }

                if (item.IsReconciled)
                {
                    throw new InvalidDomainStateException($"Cycle count item '{item.Id}' is already reconciled and cannot be modified.");
                }

                if (item.CountedQty.HasValue && !item.RequiresRecount)
                {
                    throw new InvalidDomainStateException($"Cycle count item '{item.Id}' has already been counted and does not require a recount.");
                }

                var rules = CycleCountPolicyEvaluator.GetEffectiveRules(item, count);

                if (item.RequiresRecount)
                {
                    item.RecountCount++;
                }

                item.CountedQty = obs.CountedQty;
                item.CounterUserId = _currentUser.UserId;
                item.CountedAt = DateTime.UtcNow;

                var exceedsThreshold = CycleCountPolicyEvaluator.RequiresRecountForObservation(item.ExpectedQty, obs.CountedQty, rules);
                item.RequiresRecount = exceedsThreshold && item.RecountCount < rules.MaxRecountAttempts;

                // Mandatory supervisor approval always takes precedence over automatic reconciliation.
                if (!item.RequiresRecount
                    && !rules.RequireSupervisorApproval
                    && rules.AllowAutoReconcileWithinTolerance
                    && CycleCountPolicyEvaluator.IsWithinTolerance(item.ExpectedQty, obs.CountedQty, rules))
                {
                    autoReconcileItems.Add(item);
                }
            }

            if (autoReconcileItems.Count > 0)
            {
                await _context.AcquireSharedItemLifecycleLocksAsync(
                    autoReconcileItems.Select(i => i.ItemId).Distinct().ToList(),
                    cancellationToken);

                var stockIdMap = await ResolveStockIdsForLockingAsync(_context, count.FacilityId, autoReconcileItems, cancellationToken);
                var sortedStockIds = stockIdMap.Values.Distinct().OrderBy(id => id).ToList();
                await using var stockLock = await _context.AcquireStockAllocationLocksAsync(sortedStockIds, cancellationToken);

                // Authoritatively load tracked StockOnHand rows AFTER acquiring stock locks
                var authoritativeStocks = await LoadAuthoritativeStocksAfterLockAsync(_context, count.FacilityId, sortedStockIds, cancellationToken);

                foreach (var countItem in autoReconcileItems)
                {
                    var stock = ValidateAuthoritativeStockMatch(count, countItem, stockIdMap[countItem.Id], authoritativeStocks);
                    ApplyReconciledStockMutation(
                        _context,
                        count,
                        countItem,
                        stock,
                        AdjustmentReasonCode.Miscount,
                        $"Auto-reconciled within policy tolerance for count {count.CountNumber}",
                        _currentUser.UserId);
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

    internal static async Task<Dictionary<Guid, Guid>> ResolveStockIdsForLockingAsync(
        IApplicationDbContext context,
        Guid facilityId,
        IReadOnlyList<CycleCountItem> items,
        CancellationToken ct)
    {
        var result = new Dictionary<Guid, Guid>(items.Count);
        foreach (var countItem in items)
        {
            if (countItem.StockOnHandId.HasValue)
            {
                result[countItem.Id] = countItem.StockOnHandId.Value;
                continue;
            }

            var matchIds = await context.StockOnHand
                .AsNoTracking()
                .Where(s => s.FacilityId == facilityId &&
                            s.LocationId == countItem.LocationId &&
                            s.ItemId == countItem.ItemId &&
                            s.LotId == countItem.LotId &&
                            s.HandlingUnitId == null)
                .Select(s => s.Id)
                .ToListAsync(ct);

            if (matchIds.Count > 1)
            {
                throw new InvalidDomainStateException($"Ambiguous stock identity for cycle count item '{countItem.Id}'.");
            }

            if (matchIds.Count == 0)
            {
                throw new InvalidDomainStateException(
                    $"Authoritative stock record not found for cycle count item '{countItem.Id}' (Item '{countItem.ItemId}' at Location '{countItem.LocationId}'). Reconciliation cannot proceed.");
            }

            result[countItem.Id] = matchIds[0];
        }

        return result;
    }

    internal static async Task<Dictionary<Guid, StockOnHand>> LoadAuthoritativeStocksAfterLockAsync(
        IApplicationDbContext context,
        Guid facilityId,
        IReadOnlyCollection<Guid> lockedStockIds,
        CancellationToken ct)
    {
        var rows = await context.StockOnHand
            .Include(s => s.Lot)
            .Where(s => s.FacilityId == facilityId && lockedStockIds.Contains(s.Id))
            .ToListAsync(ct);

        return rows.ToDictionary(s => s.Id);
    }

    internal static StockOnHand ValidateAuthoritativeStockMatch(
        CycleCount count,
        CycleCountItem countItem,
        Guid expectedStockId,
        IReadOnlyDictionary<Guid, StockOnHand> authoritativeStocks)
    {
        if (!authoritativeStocks.TryGetValue(expectedStockId, out var stock))
        {
            throw new InvalidDomainStateException(
                $"Authoritative stock record '{expectedStockId}' not found for cycle count item '{countItem.Id}'. Reconciliation cannot proceed.");
        }

        if (stock.FacilityId != count.FacilityId ||
            stock.ItemId != countItem.ItemId ||
            stock.LocationId != countItem.LocationId ||
            stock.LotId != countItem.LotId)
        {
            throw new InvalidDomainStateException(
                $"Authoritative stock record '{stock.Id}' identity no longer matches cycle count item '{countItem.Id}'. A fresh count is required.");
        }

        if (countItem.ExpectedStockVersion.HasValue && stock.Version != countItem.ExpectedStockVersion.Value)
        {
            throw new InvalidDomainStateException(
                $"Stock record '{stock.Id}' was modified since cycle count '{count.CountNumber}' was created (expected version {countItem.ExpectedStockVersion.Value}, current version {stock.Version}). A fresh count is required.");
        }

        if (stock.TotalQuantity != countItem.ExpectedQty)
        {
            throw new InvalidDomainStateException(
                $"Stock record '{stock.Id}' balance changed since cycle count '{count.CountNumber}' was created (expected {countItem.ExpectedQty}, current {stock.TotalQuantity}). A fresh count is required.");
        }

        return stock;
    }

    internal static void ApplyReconciledStockMutation(
        IApplicationDbContext context,
        CycleCount count,
        CycleCountItem countItem,
        StockOnHand stock,
        AdjustmentReasonCode defaultReasonCode,
        string reasonNotes,
        Guid? actorUserId)
    {
        var variance = countItem.CountedQty!.Value - countItem.ExpectedQty;
        var nowUtc = DateTime.UtcNow;

        if (variance != 0m)
        {
            if (stock.HandlingUnitId.HasValue)
            {
                throw new InvalidDomainStateException(
                    $"Cycle count variance on handling-unit-bound stock '{stock.Id}' cannot be reconciled as loose stock.");
            }

            if (countItem.Item?.IsSerialized == true)
            {
                throw new InvalidDomainStateException(
                    $"Cycle count variance on serial-tracked item '{countItem.Item.Sku}' requires serial-level reconciliation.");
            }

            if (variance > 0m && stock.Lot != null && (stock.Lot.QaStatus != LotQaStatus.Released || stock.Lot.IsExpired))
            {
                throw new InvalidDomainStateException(
                    $"Cannot apply positive cycle count variance to restricted or expired lot '{stock.Lot.LotNumber}'.");
            }

            if (stock.QtyAvailable + variance < 0m)
            {
                throw new InvalidDomainStateException(
                    $"Cycle count variance ({variance}) exceeds available stock ({stock.QtyAvailable}); allocated, reserved, held, damaged, and quarantined stock cannot be consumed.");
            }

            stock.QtyAvailable += variance;
            stock.LastCountedAt = nowUtc;
            stock.Version++;

            var reason = variance > 0m ? AdjustmentReasonCode.FoundStock : defaultReasonCode;
            context.InventoryAdjustments.Add(new InventoryAdjustment
            {
                ClientId = stock.ClientId,
                FacilityId = count.FacilityId,
                StockId = stock.Id,
                ItemId = countItem.ItemId,
                LocationId = countItem.LocationId,
                LotId = countItem.LotId,
                QtyAdjusted = variance,
                ReasonCode = reason,
                ReasonNotes = reasonNotes,
                ApprovedByUserId = actorUserId,
                AccountingImpactAmount = variance * (countItem.Item?.UnitPrice ?? 0m),
                CreatedAt = nowUtc
            });

            context.InventoryTransactions.Add(new InventoryTransaction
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
                UserId = actorUserId,
                Notes = $"Variance adjustment of {variance:+#.##;-#.##;0} units",
                TxTimestamp = nowUtc
            });
        }
        else
        {
            // Successful zero-variance count updates stock count history.
            stock.LastCountedAt = nowUtc;
            stock.Version++;
        }

        countItem.IsReconciled = true;
        countItem.ApprovedByUserId = actorUserId;
        countItem.ApprovedAt = nowUtc;
    }
}
