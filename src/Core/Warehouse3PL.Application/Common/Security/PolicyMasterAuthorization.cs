using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Application.Common.Security;

/// <summary>
/// DB-authoritative authorization helper for MDM-2.4 policy masters
/// (AllocationPolicy, PutawayStrategyRule, PickingPolicy, SlottingPolicy, ProductAffinityPolicy).
/// Reuses PartnerMasterAuthorization.VerifyAuthenticatedCallerAsync for live DB role/permission verification.
/// </summary>
public sealed class PolicyMasterAuthorization
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserContext _currentUser;
    private readonly ITenantProvider? _tenantProvider;
    private readonly PartnerMasterAuthorization _partnerAuth;

    public PolicyMasterAuthorization(
        IApplicationDbContext context,
        ICurrentUserContext currentUser,
        ITenantProvider? tenantProvider = null)
    {
        _context = context;
        _currentUser = currentUser;
        _tenantProvider = tenantProvider;
        _partnerAuth = new PartnerMasterAuthorization(context, currentUser);
    }

    public async Task<(bool IsStaff, bool IsSuperAdmin, Guid? ScopedClientId, Guid? ScopedFacilityId)> AuthorizeReadAsync(
        Guid? requestedClientId,
        Guid? requestedFacilityId,
        string requiredPermission,
        CancellationToken cancellationToken)
    {
        RejectEmptyScopeGuid(requestedClientId, nameof(requestedClientId));
        RejectEmptyScopeGuid(requestedFacilityId, nameof(requestedFacilityId));

        var caller = await _partnerAuth.VerifyAuthenticatedCallerAsync(cancellationToken);
        await ValidateHeaderConsistencyAsync(caller, requestedClientId, requestedFacilityId, isWrite: false, cancellationToken);

        if (!caller.IsSuperAdmin &&
            (!caller.Permissions.Contains(requiredPermission) || !_currentUser.HasPermission(requiredPermission)))
        {
            throw new ForbiddenException($"Permission '{requiredPermission}' is required.");
        }

        if (caller.UserType == UserType.Client)
        {
            if (!caller.AssignedClientId.HasValue || caller.AssignedClientId.Value == Guid.Empty)
            {
                throw new ForbiddenException("Client user has no assigned tenant.");
            }

            if (requestedClientId.HasValue && requestedClientId.Value != caller.AssignedClientId.Value)
            {
                throw new ForbiddenException("Client users cannot access another client's policies.");
            }

            if (requestedFacilityId.HasValue)
            {
                var hasAccess = await _context.ClientFacilityAccesses
                    .AsNoTracking()
                    .AnyAsync(a => a.ClientId == caller.AssignedClientId.Value &&
                                   a.FacilityId == requestedFacilityId.Value &&
                                   a.Status == FacilityAccessStatus.Active &&
                                   !a.Client.IsDeleted &&
                                   a.Client.Status == ClientStatus.Active,
                        cancellationToken);
                if (!hasAccess)
                {
                    throw new ForbiddenException($"Client '{caller.AssignedClientId}' is not active in facility '{requestedFacilityId}'.");
                }
            }

            return (false, false, caller.AssignedClientId.Value, requestedFacilityId);
        }

        // Staff path (authoritative DB AssignedFacilityId only; never fall back to token FacilityId)
        var isEffectiveSuperAdmin = caller.IsSuperAdmin && _currentUser.IsInRole(SystemRoles.SuperAdmin);
        var targetFacilityId = requestedFacilityId ?? caller.AssignedFacilityId;
        if (!isEffectiveSuperAdmin)
        {
            if (!caller.AssignedFacilityId.HasValue || caller.AssignedFacilityId.Value == Guid.Empty)
            {
                throw new ForbiddenException("Staff user has no assigned facility in database.");
            }

            if (requestedFacilityId.HasValue &&
                (requestedFacilityId.Value != caller.AssignedFacilityId.Value ||
                 (_currentUser.FacilityId.HasValue && _currentUser.FacilityId.Value != requestedFacilityId.Value)))
            {
                throw new ForbiddenException($"Staff member is not authorized for facility '{requestedFacilityId}'.");
            }
        }

        return (true, isEffectiveSuperAdmin, requestedClientId, targetFacilityId);
    }

    public async Task AuthorizeWriteAsync(
        Guid? clientId,
        Guid? facilityId,
        string requiredPermission,
        CancellationToken cancellationToken)
    {
        RejectEmptyScopeGuid(clientId, nameof(clientId));
        RejectEmptyScopeGuid(facilityId, nameof(facilityId));

        var caller = await _partnerAuth.VerifyAuthenticatedCallerAsync(cancellationToken);
        await ValidateHeaderConsistencyAsync(caller, clientId, facilityId, isWrite: true, cancellationToken);

        var isEffectiveSuperAdmin = caller.IsSuperAdmin && _currentUser.IsInRole(SystemRoles.SuperAdmin);

        if (!isEffectiveSuperAdmin &&
            (!caller.Permissions.Contains(requiredPermission) || !_currentUser.HasPermission(requiredPermission)))
        {
            throw new ForbiddenException($"Permission '{requiredPermission}' is required.");
        }

        // Facility-less policies:
        // - Global (clientId == null && facilityId == null): SuperAdmin ONLY
        // - Client-wide across all facilities (clientId != null && facilityId == null): SuperAdmin OR owning Client
        if (!facilityId.HasValue)
        {
            if (!clientId.HasValue)
            {
                if (!isEffectiveSuperAdmin)
                {
                    throw new ForbiddenException("Only a database-verified SuperAdmin can manage global facility-less policies.");
                }
            }
            else
            {
                if (caller.UserType == UserType.Client)
                {
                    if (!caller.AssignedClientId.HasValue || caller.AssignedClientId.Value != clientId.Value)
                    {
                        throw new ForbiddenException("Client users can only manage their own client-wide policies.");
                    }
                }
                else if (!isEffectiveSuperAdmin)
                {
                    throw new ForbiddenException("Facility-scoped staff cannot manage facility-less or client-wide policies.");
                }
            }
        }
        else if (!clientId.HasValue)
        {
            // FacilityDefault policies can ONLY be mutated by authorized Staff for that facility
            if (caller.UserType != UserType.Staff)
            {
                throw new ForbiddenException("Only authorized warehouse staff can manage facility-default policies.");
            }

            if (!isEffectiveSuperAdmin &&
                (!caller.AssignedFacilityId.HasValue || caller.AssignedFacilityId.Value != facilityId.Value ||
                 (_currentUser.FacilityId.HasValue && _currentUser.FacilityId.Value != facilityId.Value)))
            {
                throw new ForbiddenException($"Staff member is not authorized for facility '{facilityId}'.");
            }
        }
        else
        {
            // ClientOverride policies in a facility: SuperAdmin, facility-assigned Staff, or owning Client
            if (caller.UserType == UserType.Client)
            {
                if (!caller.AssignedClientId.HasValue || caller.AssignedClientId.Value != clientId.Value)
                {
                    throw new ForbiddenException("Client users can only manage their own client-override policies.");
                }
            }
            else if (caller.UserType == UserType.Staff)
            {
                if (!isEffectiveSuperAdmin &&
                    (!caller.AssignedFacilityId.HasValue || caller.AssignedFacilityId.Value != facilityId.Value ||
                     (_currentUser.FacilityId.HasValue && _currentUser.FacilityId.Value != facilityId.Value)))
                {
                    throw new ForbiddenException($"Staff member is not authorized for facility '{facilityId}'.");
                }
            }
            else
            {
                throw new ForbiddenException("Unauthorized user type.");
            }
        }

        if (clientId.HasValue)
        {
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

            var clientActive = await _context.Clients
                .AsNoTracking()
                .AnyAsync(c => c.Id == clientId.Value && !c.IsDeleted && c.Status == ClientStatus.Active, cancellationToken);
            if (!clientActive)
            {
                throw new ForbiddenException($"Client '{clientId}' is not active.");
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

    public static void RejectEmptyScopeGuid(Guid? id, string paramName)
    {
        if (id.HasValue && id.Value == Guid.Empty)
        {
            throw new ValidationException(paramName, $"{paramName} cannot be Guid.Empty. Omit or pass null for facility-default scope.");
        }
    }

    private async Task ValidateHeaderConsistencyAsync(
        PartnerMasterAuthorization.VerifiedCaller caller,
        Guid? requestedClientId,
        Guid? requestedFacilityId,
        bool isWrite,
        CancellationToken cancellationToken)
    {
        var isEffectiveSuperAdmin = caller.IsSuperAdmin && _currentUser.IsInRole(SystemRoles.SuperAdmin);
        var headerFacilityId = _currentUser.RequestedFacilityId;
        if (headerFacilityId.HasValue && headerFacilityId.Value != Guid.Empty)
        {
            if (requestedFacilityId.HasValue && requestedFacilityId.Value != Guid.Empty &&
                headerFacilityId.Value != requestedFacilityId.Value)
            {
                throw new ValidationException(
                    "FacilityId",
                    $"Conflicting facility scope: X-Facility-Id header '{headerFacilityId.Value}' does not match request FacilityId '{requestedFacilityId.Value}'.");
            }

            if (!requestedFacilityId.HasValue)
            {
                if (isWrite)
                {
                    throw new ValidationException(
                        "FacilityId",
                        $"Conflicting facility scope: X-Facility-Id header '{headerFacilityId.Value}' cannot be supplied for a facility-less policy.");
                }

                if (caller.UserType == UserType.Staff && !isEffectiveSuperAdmin &&
                    (!caller.AssignedFacilityId.HasValue || caller.AssignedFacilityId.Value != headerFacilityId.Value))
                {
                    throw new ForbiddenException($"Staff member is not authorized for requested facility header '{headerFacilityId.Value}'.");
                }

                if (caller.UserType == UserType.Client && caller.AssignedClientId.HasValue)
                {
                    var hasAccess = await _context.ClientFacilityAccesses
                        .AsNoTracking()
                        .AnyAsync(a => a.ClientId == caller.AssignedClientId.Value &&
                                       a.FacilityId == headerFacilityId.Value &&
                                       a.Status == FacilityAccessStatus.Active,
                            cancellationToken);
                    if (!hasAccess)
                    {
                        throw new ForbiddenException($"Client '{caller.AssignedClientId}' is not active in requested facility header '{headerFacilityId.Value}'.");
                    }
                }
            }
        }

        var headerTenantId = _currentUser.RequestedTenantId;
        if (headerTenantId.HasValue && headerTenantId.Value != Guid.Empty)
        {
            if (requestedClientId.HasValue && requestedClientId.Value != Guid.Empty &&
                headerTenantId.Value != requestedClientId.Value)
            {
                throw new ValidationException(
                    "ClientId",
                    $"Conflicting tenant scope: X-Tenant-Id header '{headerTenantId.Value}' does not match request ClientId '{requestedClientId.Value}'.");
            }

            if (!requestedClientId.HasValue)
            {
                if (isWrite)
                {
                    throw new ValidationException(
                        "ClientId",
                        $"Conflicting tenant scope: X-Tenant-Id header '{headerTenantId.Value}' cannot be supplied for a non-client-scoped policy.");
                }

                if (caller.UserType == UserType.Client &&
                    (!caller.AssignedClientId.HasValue || caller.AssignedClientId.Value != headerTenantId.Value))
                {
                    throw new ForbiddenException("Client users cannot supply X-Tenant-Id for another client.");
                }

                if (caller.UserType == UserType.Staff && !isEffectiveSuperAdmin)
                {
                    var facToCheck = requestedFacilityId ?? headerFacilityId ?? caller.AssignedFacilityId;
                    if (facToCheck.HasValue)
                    {
                        var hasAccess = await _context.ClientFacilityAccesses
                            .AsNoTracking()
                            .AnyAsync(a => a.ClientId == headerTenantId.Value &&
                                           a.FacilityId == facToCheck.Value &&
                                           a.Status == FacilityAccessStatus.Active,
                                cancellationToken);
                        if (!hasAccess)
                        {
                            throw new ForbiddenException($"Requested tenant header '{headerTenantId.Value}' does not have active access to facility '{facToCheck.Value}'.");
                        }
                    }
                }
            }
        }

        if (_tenantProvider != null && !_tenantProvider.BypassTenantFilter &&
            _tenantProvider.TenantId.HasValue && _tenantProvider.TenantId.Value != Guid.Empty &&
            requestedClientId.HasValue && requestedClientId.Value != Guid.Empty &&
            _tenantProvider.TenantId.Value != requestedClientId.Value)
        {
            throw new ValidationException(
                "ClientId",
                $"Conflicting tenant scope: X-Tenant-Id header '{_tenantProvider.TenantId.Value}' does not match request ClientId '{requestedClientId.Value}'.");
        }
    }
}
