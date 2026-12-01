using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Inventory;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Application.Features.CycleCounts.Commands.RequestCycleCountRecount;

public record RequestCycleCountRecountCommand(
    Guid CycleCountId,
    List<Guid>? ItemIds = null,
    string? Reason = null) : IRequest<CycleCountDto>;

public class RequestCycleCountRecountCommandValidator : AbstractValidator<RequestCycleCountRecountCommand>
{
    public RequestCycleCountRecountCommandValidator()
    {
        RuleFor(x => x.CycleCountId).NotEmpty();
    }
}

public class RequestCycleCountRecountCommandHandler : IRequestHandler<RequestCycleCountRecountCommand, CycleCountDto>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserContext _currentUser;
    private readonly PolicyMasterAuthorization? _policyAuth;

    public RequestCycleCountRecountCommandHandler(
        IApplicationDbContext context,
        ICurrentUserContext currentUser,
        PolicyMasterAuthorization? policyAuth = null)
    {
        _context = context;
        _currentUser = currentUser;
        _policyAuth = policyAuth;
    }

    public async Task<CycleCountDto> Handle(RequestCycleCountRecountCommand request, CancellationToken cancellationToken)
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
                .Include(cc => cc.Items).ThenInclude(i => i.Item)
                .Include(cc => cc.Items).ThenInclude(i => i.Location)
                .Include(cc => cc.Items).ThenInclude(i => i.Lot)
                .FirstOrDefaultAsync(cc => cc.Id == request.CycleCountId, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(CycleCount), request.CycleCountId);

            if (count.Status is CycleCountStatus.Completed or CycleCountStatus.Cancelled)
            {
                throw new InvalidDomainStateException($"Cannot request recount for cycle count in status '{count.Status}'.");
            }

            var fallbackPolicyIds = count.Items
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

            var targets = request.ItemIds is { Count: > 0 }
                ? count.Items.Where(i => request.ItemIds.Contains(i.Id)).ToList()
                : count.Items.Where(i => !i.IsReconciled).ToList();

            if (targets.Count == 0)
            {
                throw new InvalidDomainStateException("No eligible cycle count items were selected for recount.");
            }

            foreach (var item in targets)
            {
                if (item.IsReconciled)
                {
                    throw new InvalidDomainStateException($"Cycle count item '{item.Id}' is already reconciled.");
                }

                CycleCountPolicy? fallbackPolicy = null;
                if (!item.HasPolicySnapshot)
                {
                    var pid = item.AppliedPolicyId ?? count.AppliedPolicyId;
                    if (pid.HasValue) fallbackPolicies.TryGetValue(pid.Value, out fallbackPolicy);
                }

                var rules = CycleCountPolicyEvaluator.GetEffectiveRules(item, fallbackPolicy);
                if (item.RecountCount >= rules.MaxRecountAttempts)
                {
                    throw new InvalidDomainStateException(
                        $"Maximum recount attempts ({rules.MaxRecountAttempts}) reached for item '{item.Item?.Sku ?? item.ItemId.ToString()}'.");
                }

                item.RequiresRecount = true;
            }

            count.Status = CycleCountStatus.InProgress;
            if (!string.IsNullOrWhiteSpace(request.Reason))
            {
                count.Notes = string.IsNullOrWhiteSpace(count.Notes)
                    ? $"Recount requested: {request.Reason.Trim()}"
                    : $"{count.Notes}\nRecount requested: {request.Reason.Trim()}";
            }

            await _context.SaveChangesAsync(cancellationToken);
            return CycleCountPolicyEvaluator.MapToDto(count, _currentUser);
        }, cancellationToken);
    }
}
