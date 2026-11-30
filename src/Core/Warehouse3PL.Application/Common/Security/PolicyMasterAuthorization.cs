using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Application.Common.Security;

/// <summary>
/// Authorizes read and write operations across MDM-2.4 policy masters
/// (AllocationPolicy, PutawayStrategyRule, PickingPolicy, SlottingPolicy, ProductAffinityPolicy).
/// </summary>
public sealed class PolicyMasterAuthorization
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserContext _currentUser;

    public PolicyMasterAuthorization(
        IApplicationDbContext context,
        ICurrentUserContext currentUser)
    {
        _context = context;
        _currentUser = currentUser;
    }

    public async Task<(bool IsStaff, Guid? ScopedClientId, Guid? ScopedFacilityId)> AuthorizeReadAsync(
        Guid? requestedClientId,
        Guid? requestedFacilityId,
        string requiredPermission,
        CancellationToken cancellationToken)
    {
        if (!_currentUser.IsAuthenticated || !_currentUser.UserId.HasValue)
        {
            throw new UnauthorizedException("Authentication is required to access operational policies.");
        }

        if (_currentUser.UserType == UserType.Driver)
        {
            throw new ForbiddenException("Driver accounts cannot access operational policy masters.");
        }

        var isVerifiedSuperAdmin = _currentUser.IsSuperAdmin && _currentUser.UserType == UserType.Staff;
        if (!isVerifiedSuperAdmin && !_currentUser.HasPermission(requiredPermission))
        {
            throw new ForbiddenException($"Permission '{requiredPermission}' is required.");
        }

        if (_currentUser.UserType == UserType.Client)
        {
            if (!_currentUser.TenantId.HasValue)
            {
                throw new ForbiddenException("Client user has no assigned tenant.");
            }

            if (requestedClientId.HasValue && requestedClientId.Value != _currentUser.TenantId.Value)
            {
                throw new ForbiddenException("Client users cannot access another client's policies.");
            }

            if (requestedFacilityId.HasValue)
            {
                var hasAccess = await _context.ClientFacilityAccesses
                    .AsNoTracking()
                    .AnyAsync(a => a.ClientId == _currentUser.TenantId.Value &&
                                   a.FacilityId == requestedFacilityId.Value &&
                                   a.Status == FacilityAccessStatus.Active &&
                                   !a.Client.IsDeleted &&
                                   a.Client.Status == ClientStatus.Active,
                        cancellationToken);
                if (!hasAccess)
                {
                    throw new ForbiddenException($"Client '{_currentUser.TenantId}' is not active in facility '{requestedFacilityId}'.");
                }
            }

            return (false, _currentUser.TenantId.Value, requestedFacilityId);
        }

        // Staff path
        var targetFacilityId = requestedFacilityId ?? _currentUser.FacilityId;
        if (!isVerifiedSuperAdmin)
        {
            if (!_currentUser.FacilityId.HasValue)
            {
                throw new ForbiddenException("Staff user has no assigned facility.");
            }

            if (requestedFacilityId.HasValue && requestedFacilityId.Value != _currentUser.FacilityId.Value)
            {
                throw new ForbiddenException($"Staff member is not authorized for facility '{requestedFacilityId}'.");
            }

            if (_currentUser.RequestedFacilityId.HasValue && _currentUser.RequestedFacilityId.Value != _currentUser.FacilityId.Value)
            {
                throw new ForbiddenException("Requested facility header does not match assigned facility.");
            }
        }

        return (true, requestedClientId, targetFacilityId);
    }

    public async Task AuthorizeWriteAsync(
        Guid? clientId,
        Guid? facilityId,
        string requiredPermission,
        CancellationToken cancellationToken)
    {
        if (!_currentUser.IsAuthenticated || !_currentUser.UserId.HasValue)
        {
            throw new UnauthorizedException("Authentication is required to manage operational policies.");
        }

        if (_currentUser.UserType == UserType.Driver)
        {
            throw new ForbiddenException("Driver accounts cannot manage operational policies.");
        }

        var dbUser = await _context.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == _currentUser.UserId.Value && !u.IsDeleted && u.Status == UserStatus.Active, cancellationToken);
        if (dbUser == null)
        {
            throw new UnauthorizedException("User account is inactive or missing.");
        }

        var isVerifiedSuperAdmin = _currentUser.IsSuperAdmin && dbUser.UserType == UserType.Staff;
        if (!isVerifiedSuperAdmin && !_currentUser.HasPermission(requiredPermission))
        {
            throw new ForbiddenException($"Permission '{requiredPermission}' is required.");
        }

        if (!clientId.HasValue)
        {
            // FacilityDefault policies can ONLY be mutated by authorized Staff
            if (dbUser.UserType != UserType.Staff)
            {
                throw new ForbiddenException("Only authorized warehouse staff can manage facility-default policies.");
            }

            if (!isVerifiedSuperAdmin)
            {
                if (!dbUser.AssignedFacilityId.HasValue || (facilityId.HasValue && dbUser.AssignedFacilityId.Value != facilityId.Value))
                {
                    throw new ForbiddenException($"Staff member is not authorized for facility '{facilityId}'.");
                }

                if (_currentUser.RequestedFacilityId.HasValue && _currentUser.RequestedFacilityId.Value != dbUser.AssignedFacilityId.Value)
                {
                    throw new ForbiddenException("Requested facility header does not match assigned facility.");
                }
            }
        }
        else
        {
            // ClientOverride policies: authorized Staff in facility OR authorized Client owning that ClientId
            if (dbUser.UserType == UserType.Client)
            {
                if (!dbUser.ClientId.HasValue || dbUser.ClientId.Value != clientId.Value)
                {
                    throw new ForbiddenException("Client users can only manage their own client-override policies.");
                }
            }
            else if (dbUser.UserType == UserType.Staff)
            {
                if (!isVerifiedSuperAdmin)
                {
                    if (!dbUser.AssignedFacilityId.HasValue || (facilityId.HasValue && dbUser.AssignedFacilityId.Value != facilityId.Value))
                    {
                        throw new ForbiddenException($"Staff member is not authorized for facility '{facilityId}'.");
                    }

                    if (_currentUser.RequestedFacilityId.HasValue && _currentUser.RequestedFacilityId.Value != dbUser.AssignedFacilityId.Value)
                    {
                        throw new ForbiddenException("Requested facility header does not match assigned facility.");
                    }
                }
            }
            else
            {
                throw new ForbiddenException("Unauthorized user type.");
            }

            var clientActive = await _context.Clients
                .AsNoTracking()
                .AnyAsync(c => c.Id == clientId.Value && !c.IsDeleted && c.Status == ClientStatus.Active, cancellationToken);
            if (!clientActive)
            {
                throw new EntityNotFoundException(nameof(Client), clientId.Value);
            }

            if (facilityId.HasValue)
            {
                var hasAccess = await _context.ClientFacilityAccesses
                    .AsNoTracking()
                    .AnyAsync(a => a.ClientId == clientId.Value &&
                                   a.FacilityId == facilityId.Value &&
                                   a.Status == FacilityAccessStatus.Active,
                        cancellationToken);
                if (!hasAccess)
                {
                    throw new ForbiddenException($"Client '{clientId}' does not have active access to facility '{facilityId}'.");
                }
            }
        }

        if (facilityId.HasValue)
        {
            var facilityActive = await _context.Facilities
                .AsNoTracking()
                .AnyAsync(f => f.Id == facilityId.Value && !f.IsDeleted && f.IsActive, cancellationToken);
            if (!facilityActive)
            {
                throw new EntityNotFoundException(nameof(Facility), facilityId.Value);
            }
        }
    }
}
