using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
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

    public RequestCycleCountRecountCommandHandler(
        IApplicationDbContext context,
        ICurrentUserContext currentUser)
    {
        _context = context;
        _currentUser = currentUser;
    }

    public async Task<CycleCountDto> Handle(RequestCycleCountRecountCommand request, CancellationToken cancellationToken)
    {
        var count = await _context.CycleCounts
            .Include(cc => cc.Items).ThenInclude(i => i.Item)
            .Include(cc => cc.Items).ThenInclude(i => i.Location)
            .Include(cc => cc.Items).ThenInclude(i => i.Lot)
            .FirstOrDefaultAsync(cc => cc.Id == request.CycleCountId, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(CycleCount), request.CycleCountId);

        if (count.Status is CycleCountStatus.Completed or CycleCountStatus.Cancelled)
        {
            throw new InvalidOperationException($"Cannot request recount for cycle count in status '{count.Status}'.");
        }

        var policyIds = count.Items
            .Select(i => i.AppliedPolicyId)
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .Concat(count.AppliedPolicyId.HasValue ? new[] { count.AppliedPolicyId.Value } : Array.Empty<Guid>())
            .Distinct()
            .ToList();

        var policies = await _context.CycleCountPolicies
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(p => policyIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, cancellationToken);

        var targets = request.ItemIds is { Count: > 0 }
            ? count.Items.Where(i => request.ItemIds.Contains(i.Id)).ToList()
            : count.Items.Where(i => !i.IsReconciled).ToList();

        if (targets.Count == 0)
        {
            throw new InvalidOperationException("No eligible cycle count items were selected for recount.");
        }

        foreach (var item in targets)
        {
            if (item.IsReconciled)
            {
                throw new InvalidOperationException($"Cycle count item '{item.Id}' is already reconciled.");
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

            var maxAttempts = policy?.MaxRecountAttempts ?? 2;
            if (item.RecountCount >= maxAttempts)
            {
                throw new InvalidOperationException(
                    $"Maximum recount attempts ({maxAttempts}) reached for item '{item.Item?.Sku ?? item.ItemId.ToString()}'.");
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
    }
}
