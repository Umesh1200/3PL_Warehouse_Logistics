using MediatR;
using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Inventory;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Application.Features.CycleCounts.Queries;

public record GetCycleCountsQuery(
    Guid? FacilityId = null,
    CycleCountStatus? Status = null) : IRequest<IReadOnlyList<CycleCountDto>>;

public class GetCycleCountsQueryHandler : IRequestHandler<GetCycleCountsQuery, IReadOnlyList<CycleCountDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserContext _currentUser;
    private readonly PolicyMasterAuthorization? _policyAuth;

    public GetCycleCountsQueryHandler(
        IApplicationDbContext context,
        ICurrentUserContext currentUser,
        PolicyMasterAuthorization? policyAuth = null)
    {
        _context = context;
        _currentUser = currentUser;
        _policyAuth = policyAuth;
    }

    public async Task<IReadOnlyList<CycleCountDto>> Handle(GetCycleCountsQuery request, CancellationToken cancellationToken)
    {
        var (isSuperAdmin, scopedFacilityId) = await CycleCountPolicyEvaluator.AuthorizeStaffCycleCountAsync(
            _context,
            _currentUser,
            _policyAuth,
            request.FacilityId,
            Permissions.Inventory.View,
            isWrite: false,
            cancellationToken);

        var query = _context.CycleCounts
            .AsNoTracking()
            .Include(cc => cc.Items).ThenInclude(i => i.Item)
            .Include(cc => cc.Items).ThenInclude(i => i.Location)
            .Include(cc => cc.Items).ThenInclude(i => i.Lot)
            .AsQueryable();

        if (!isSuperAdmin)
        {
            if (!scopedFacilityId.HasValue)
            {
                throw new ForbiddenException("Staff user must have an assigned facility to view cycle counts.");
            }
            query = query.Where(cc => cc.FacilityId == scopedFacilityId.Value);
        }
        else if (request.FacilityId.HasValue)
        {
            query = query.Where(cc => cc.FacilityId == request.FacilityId.Value);
        }

        if (request.Status.HasValue)
        {
            query = query.Where(cc => cc.Status == request.Status.Value);
        }

        var counts = await query
            .OrderByDescending(cc => cc.CreatedAt)
            .Take(100)
            .ToListAsync(cancellationToken);

        return counts.Select(c => CycleCountPolicyEvaluator.MapToDto(c, _currentUser)).ToList();
    }
}

public record GetCycleCountByIdQuery(Guid Id) : IRequest<CycleCountDto>;

public class GetCycleCountByIdQueryHandler : IRequestHandler<GetCycleCountByIdQuery, CycleCountDto>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserContext _currentUser;
    private readonly PolicyMasterAuthorization? _policyAuth;

    public GetCycleCountByIdQueryHandler(
        IApplicationDbContext context,
        ICurrentUserContext currentUser,
        PolicyMasterAuthorization? policyAuth = null)
    {
        _context = context;
        _currentUser = currentUser;
        _policyAuth = policyAuth;
    }

    public async Task<CycleCountDto> Handle(GetCycleCountByIdQuery request, CancellationToken cancellationToken)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(request.Id, nameof(request.Id));

        var count = await _context.CycleCounts
            .AsNoTracking()
            .Include(cc => cc.Items).ThenInclude(i => i.Item)
            .Include(cc => cc.Items).ThenInclude(i => i.Location)
            .Include(cc => cc.Items).ThenInclude(i => i.Lot)
            .FirstOrDefaultAsync(cc => cc.Id == request.Id, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(CycleCount), request.Id);

        await CycleCountPolicyEvaluator.AuthorizeStaffCycleCountAsync(
            _context,
            _currentUser,
            _policyAuth,
            count.FacilityId,
            Permissions.Inventory.View,
            isWrite: false,
            cancellationToken);

        return CycleCountPolicyEvaluator.MapToDto(count, _currentUser);
    }
}
