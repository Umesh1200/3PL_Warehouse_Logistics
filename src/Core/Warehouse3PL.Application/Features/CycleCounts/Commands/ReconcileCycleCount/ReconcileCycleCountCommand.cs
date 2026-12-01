using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Domain.Entities.Inventory;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Application.Features.CycleCounts.Commands.ReconcileCycleCount;

public record ReconcileCycleCountCommand(
    Guid CycleCountId,
    AdjustmentReasonCode DefaultReasonCode = AdjustmentReasonCode.Miscount,
    string? Notes = null) : IRequest<CycleCountDto>;

public class ReconcileCycleCountCommandValidator : AbstractValidator<ReconcileCycleCountCommand>
{
    public ReconcileCycleCountCommandValidator()
    {
        RuleFor(x => x.CycleCountId).NotEmpty();
    }
}

public class ReconcileCycleCountCommandHandler : IRequestHandler<ReconcileCycleCountCommand, CycleCountDto>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserContext _currentUser;

    public ReconcileCycleCountCommandHandler(
        IApplicationDbContext context,
        ICurrentUserContext currentUser)
    {
        _context = context;
        _currentUser = currentUser;
    }

    public async Task<CycleCountDto> Handle(ReconcileCycleCountCommand request, CancellationToken cancellationToken)
    {
        return await _context.ExecuteInTransactionAsync(async () =>
        {
            var count = await _context.CycleCounts
                .Include(cc => cc.Items).ThenInclude(cci => cci.Item)
                .Include(cc => cc.Items).ThenInclude(cci => cci.Location)
                .Include(cc => cc.Items).ThenInclude(cci => cci.Lot)
                .FirstOrDefaultAsync(cc => cc.Id == request.CycleCountId, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(CycleCount), request.CycleCountId);

            if (count.Status is CycleCountStatus.Completed or CycleCountStatus.Cancelled)
            {
                throw new InvalidOperationException($"Cycle count '{count.CountNumber}' is already '{count.Status}' and cannot be reconciled again.");
            }

            await using var idempotencyLock = await _context.AcquireScopedIdempotencyLockAsync(
                "CYCLE_COUNT_RECONCILE",
                count.FacilityId,
                count.Id.ToString("N"),
                cancellationToken);

            // Re-read status inside lock in case a concurrent transaction completed it
            var unreconciledItems = count.Items.Where(i => !i.IsReconciled).ToList();
            if (unreconciledItems.Count == 0)
            {
                throw new InvalidOperationException($"Cycle count '{count.CountNumber}' has no unreconciled items.");
            }

            if (unreconciledItems.Any(i => !i.CountedQty.HasValue))
            {
                throw new InvalidOperationException("All cycle count items must be counted before reconciliation.");
            }

            if (unreconciledItems.Any(i => i.RequiresRecount))
            {
                throw new InvalidOperationException("One or more cycle count items require a recount before reconciliation.");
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

            await _context.AcquireSharedItemLifecycleLocksAsync(
                unreconciledItems.Select(i => i.ItemId).Distinct().ToList(),
                cancellationToken);

            var discrepancies = 0;

            foreach (var countItem in unreconciledItems)
            {
                CycleCountPolicy? policy = null;
                if (countItem.AppliedPolicyId.HasValue)
                {
                    policies.TryGetValue(countItem.AppliedPolicyId.Value, out policy);
                }
                else if (count.AppliedPolicyId.HasValue)
                {
                    policies.TryGetValue(count.AppliedPolicyId.Value, out policy);
                }

                if (policy?.RequireSupervisorApproval == true
                    && countItem.CounterUserId.HasValue
                    && _currentUser.UserId.HasValue
                    && countItem.CounterUserId.Value == _currentUser.UserId.Value
                    && !_currentUser.IsSuperAdmin)
                {
                    throw new ForbiddenException(
                        $"Supervisor approval requires a different user than the counter who recorded item '{countItem.Item?.Sku ?? countItem.ItemId.ToString()}'.");
                }

                var variance = countItem.CountedQty!.Value - countItem.ExpectedQty;
                if (variance != 0m)
                {
                    discrepancies++;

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

                        var reason = variance > 0 ? AdjustmentReasonCode.FoundStock : request.DefaultReasonCode;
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
                            ReasonNotes = request.Notes ?? $"Cycle count reconciliation for count {count.CountNumber}",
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
                            Notes = $"Variance adjustment of {variance:+#.##;-#.##;0} units",
                            TxTimestamp = DateTime.UtcNow
                        });
                    }
                }

                countItem.IsReconciled = true;
                countItem.ApprovedByUserId = _currentUser.UserId;
                countItem.ApprovedAt = DateTime.UtcNow;
            }

            if (count.Items.All(i => i.IsReconciled))
            {
                count.Status = CycleCountStatus.Completed;
                count.CompletedAt = DateTime.UtcNow;
            }

            await _context.SaveChangesAsync(cancellationToken);

            var dto = CycleCountPolicyEvaluator.MapToDto(count, _currentUser);
            dto.DiscrepancyCount = discrepancies;
            return dto;
        }, cancellationToken);
    }
}
