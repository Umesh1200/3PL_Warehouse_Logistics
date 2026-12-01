using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Application.Features.CycleCounts.Commands.RecordCycleCountItems;
using Warehouse3PL.Domain.Constants;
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
    private readonly PolicyMasterAuthorization? _policyAuth;

    public ReconcileCycleCountCommandHandler(
        IApplicationDbContext context,
        ICurrentUserContext currentUser,
        PolicyMasterAuthorization? policyAuth = null)
    {
        _context = context;
        _currentUser = currentUser;
        _policyAuth = policyAuth;
    }

    public async Task<CycleCountDto> Handle(ReconcileCycleCountCommand request, CancellationToken cancellationToken)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(request.CycleCountId, nameof(request.CycleCountId));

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
            Permissions.Inventory.Adjust,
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
                Permissions.Inventory.Adjust,
                isWrite: true,
                cancellationToken);

            var count = await _context.CycleCounts
                .Include(cc => cc.Items).ThenInclude(cci => cci.Item)
                .Include(cc => cc.Items).ThenInclude(cci => cci.Location)
                .Include(cc => cc.Items).ThenInclude(cci => cci.Lot)
                .FirstOrDefaultAsync(cc => cc.Id == request.CycleCountId, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(CycleCount), request.CycleCountId);

            if (count.Status is CycleCountStatus.Completed or CycleCountStatus.Cancelled)
            {
                throw new InvalidDomainStateException($"Cycle count '{count.CountNumber}' is already '{count.Status}' and cannot be reconciled again.");
            }

            var unreconciledItems = count.Items.Where(i => !i.IsReconciled).ToList();
            if (unreconciledItems.Count == 0)
            {
                throw new InvalidDomainStateException($"Cycle count '{count.CountNumber}' has no unreconciled items.");
            }

            if (unreconciledItems.Any(i => !i.CountedQty.HasValue))
            {
                throw new InvalidDomainStateException("All cycle count items must be counted before reconciliation.");
            }

            if (unreconciledItems.Any(i => i.RequiresRecount))
            {
                throw new InvalidDomainStateException("One or more cycle count items require a recount before reconciliation.");
            }

            var fallbackPolicyIds = unreconciledItems
                .Where(i => !i.HasPolicySnapshot)
                .Select(i => i.AppliedPolicyId ?? count.AppliedPolicyId)
                .Where(id => id.HasValue)
                .Select(id => id!.Value)
                .Distinct()
                .ToList();

            var fallbackPolicies = fallbackPolicyIds.Count == 0
                ? new Dictionary<Guid, CycleCountPolicy>()
                : await _context.CycleCountPolicies
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .Where(p => fallbackPolicyIds.Contains(p.Id))
                    .ToDictionaryAsync(p => p.Id, cancellationToken);

            // Validate supervisor separation of duties for ALL callers (no SuperAdmin self-approval bypass)
            foreach (var countItem in unreconciledItems)
            {
                CycleCountPolicy? fallbackPolicy = null;
                if (!countItem.HasPolicySnapshot)
                {
                    var pid = countItem.AppliedPolicyId ?? count.AppliedPolicyId;
                    if (pid.HasValue) fallbackPolicies.TryGetValue(pid.Value, out fallbackPolicy);
                }

                var rules = CycleCountPolicyEvaluator.GetEffectiveRules(countItem, fallbackPolicy);
                if (rules.RequireSupervisorApproval)
                {
                    if (!_currentUser.UserId.HasValue || _currentUser.UserId.Value == Guid.Empty)
                    {
                        throw new ForbiddenException("Supervisor approval requires an authenticated approver identity.");
                    }

                    if (countItem.CounterUserId.HasValue && countItem.CounterUserId.Value == _currentUser.UserId.Value)
                    {
                        throw new ForbiddenException(
                            $"Supervisor approval requires a different user than the counter who recorded item '{countItem.Item?.Sku ?? countItem.ItemId.ToString()}'.");
                    }
                }
            }

            await _context.AcquireSharedItemLifecycleLocksAsync(
                unreconciledItems.Select(i => i.ItemId).Distinct().ToList(),
                cancellationToken);

            var stockPairs = new List<(CycleCountItem Item, StockOnHand Stock)>();
            foreach (var countItem in unreconciledItems)
            {
                var stock = await RecordCycleCountItemsCommandHandler.ResolveAuthoritativeStockAsync(
                    _context, count.FacilityId, countItem, cancellationToken);
                stockPairs.Add((countItem, stock));
            }

            var sortedStockIds = stockPairs.Select(p => p.Stock.Id).Distinct().OrderBy(id => id).ToList();
            await using var stockLock = await _context.AcquireStockAllocationLocksAsync(sortedStockIds, cancellationToken);

            var discrepancies = 0;
            foreach (var (countItem, stock) in stockPairs)
            {
                if (countItem.CountedQty!.Value != countItem.ExpectedQty)
                {
                    discrepancies++;
                }

                RecordCycleCountItemsCommandHandler.ApplyReconciledStockMutation(
                    _context,
                    count,
                    countItem,
                    stock,
                    request.DefaultReasonCode,
                    request.Notes ?? $"Cycle count reconciliation for count {count.CountNumber}",
                    _currentUser.UserId);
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
