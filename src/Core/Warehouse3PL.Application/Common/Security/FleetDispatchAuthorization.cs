using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Application.Common.Security;

/// <summary>
/// DB-authoritative authorization helper for MDM-4.2 Fleet, Driver, Dispatch Policy,
/// and Public Tracking Share endpoints.
/// Reuses MDM-4.1 F01-F03 active ClientFacilityAccess, facility isolation, header consistency,
/// and parent CarrierMaster ownership enforcement.
/// </summary>
public sealed class FleetDispatchAuthorization
{
    private static readonly string[] ReadPermissions =
    [
        Permissions.Dispatch.View,
        Permissions.Dispatch.ManageRuns,
        Permissions.Billing.View
    ];

    private static readonly string[] WritePermissions =
    [
        Permissions.Dispatch.ManageRuns,
        Permissions.Global.ComplianceManage
    ];

    private readonly IApplicationDbContext _db;
    private readonly ICurrentUserContext _currentUser;

    public FleetDispatchAuthorization(IApplicationDbContext db, ICurrentUserContext currentUser)
    {
        _db = db;
        _currentUser = currentUser;
    }

    public sealed record VerifiedCaller(
        Guid UserId,
        UserType UserType,
        Guid? AssignedClientId,
        Guid? AssignedFacilityId,
        bool IsSuperAdmin,
        HashSet<string> Permissions);

    public sealed record AuthorizedFleetScope(
        VerifiedCaller Caller,
        Guid? ScopedClientId,
        Guid? ScopedFacilityId,
        IReadOnlySet<Guid> AllowedClientIdsForStaffFacility,
        IReadOnlySet<Guid> AllowedFacilityIdsForClient);

    public static void RejectEmptyGuid(Guid? value, string fieldName)
    {
        if (value.HasValue && value.Value == Guid.Empty)
        {
            throw new ValidationException(fieldName, $"{fieldName} cannot be an empty GUID.");
        }
    }

    public async Task<VerifiedCaller> VerifyAuthenticatedCallerAsync(CancellationToken cancellationToken)
    {
        if (!_currentUser.IsAuthenticated ||
            !_currentUser.UserId.HasValue ||
            _currentUser.UserId.Value == Guid.Empty)
        {
            throw new UnauthorizedException("Authentication is required for fleet, driver, and dispatch policy operations.");
        }

        var userId = _currentUser.UserId.Value;

        var dbUser = await _db.Users
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new
            {
                u.Id,
                u.IsDeleted,
                u.Status,
                u.UserType,
                u.ClientId,
                u.AssignedFacilityId,
                Roles = u.UserRoles.Select(ur => new
                {
                    ur.Role.RoleName,
                    Permissions = ur.Role.RolePermissions.Select(rp => rp.PermissionKey).ToList()
                }).ToList()
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (dbUser == null || dbUser.IsDeleted || dbUser.Status != UserStatus.Active)
        {
            throw new ForbiddenException("Caller is not an active database-verified user account.");
        }

        var dbRoleNames = dbUser.Roles.Select(r => r.RoleName).ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (_currentUser.IsInRole(SystemRoles.SuperAdmin) && !dbRoleNames.Contains(SystemRoles.SuperAdmin))
        {
            throw new ForbiddenException("Claimed SuperAdmin role is not backed by an authoritative database role assignment.");
        }

        bool isDbSuperAdmin = dbUser.UserType == UserType.Staff &&
                              dbRoleNames.Contains(SystemRoles.SuperAdmin) &&
                              _currentUser.IsInRole(SystemRoles.SuperAdmin);

        var dbPermissions = dbUser.Roles
            .SelectMany(r => r.Permissions)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return new VerifiedCaller(
            dbUser.Id,
            dbUser.UserType,
            dbUser.ClientId,
            dbUser.AssignedFacilityId,
            isDbSuperAdmin,
            dbPermissions);
    }

    public async Task<AuthorizedFleetScope> AuthorizeReadAsync(
        Guid? requestedClientId,
        Guid? requestedFacilityId,
        bool allowDriver = false,
        CancellationToken cancellationToken = default)
    {
        RejectEmptyGuid(requestedClientId, nameof(requestedClientId));
        RejectEmptyGuid(requestedFacilityId, nameof(requestedFacilityId));

        var caller = await VerifyAuthenticatedCallerAsync(cancellationToken);
        if (!allowDriver && (caller.UserType == UserType.Driver || _currentUser.UserType == UserType.Driver))
        {
            throw new ForbiddenException("Driver accounts are forbidden from accessing fleet or policy administration endpoints.");
        }

        EnsureHeaderConsistency(requestedClientId, requestedFacilityId);
        EnsureHasAnyPermission(caller, ReadPermissions);

        if (caller.UserType == UserType.Client)
        {
            if (!caller.AssignedClientId.HasValue || caller.AssignedClientId.Value == Guid.Empty)
            {
                throw new ForbiddenException("Client account lacks an authoritative database ClientId assignment.");
            }

            EnsureHeaderConsistency(caller.AssignedClientId.Value, requestedFacilityId);

            if (_currentUser.TenantId.HasValue && _currentUser.TenantId.Value != caller.AssignedClientId.Value)
            {
                throw new ForbiddenException("Claimed tenant context does not match authoritative database ClientId.");
            }

            if (requestedClientId.HasValue && requestedClientId.Value != caller.AssignedClientId.Value)
            {
                throw new ForbiddenException("Client accounts cannot access another client's fleet or dispatch records.");
            }

            var activeFacilityIds = (await ActiveClientFacilityAccessQuery()
                .Where(a => a.ClientId == caller.AssignedClientId.Value)
                .Select(a => a.FacilityId)
                .ToListAsync(cancellationToken))
                .ToHashSet();

            Guid? effectiveClientFacility = requestedFacilityId
                ?? (_currentUser.RequestedFacilityId is { } hf && hf != Guid.Empty ? hf : null);

            if (effectiveClientFacility.HasValue && !activeFacilityIds.Contains(effectiveClientFacility.Value))
            {
                throw new ForbiddenException(
                    $"Client '{caller.AssignedClientId.Value}' does not have active access to facility '{effectiveClientFacility.Value}'.");
            }

            return new AuthorizedFleetScope(
                caller,
                caller.AssignedClientId.Value,
                effectiveClientFacility,
                new HashSet<Guid>(),
                activeFacilityIds);
        }

        if (caller.UserType == UserType.Driver)
        {
            if (!caller.AssignedFacilityId.HasValue || caller.AssignedFacilityId.Value == Guid.Empty)
            {
                throw new ForbiddenException("Driver account has no assigned facility.");
            }

            await EnsureFacilityActiveAsync(caller.AssignedFacilityId.Value, cancellationToken);
            if (requestedFacilityId.HasValue && requestedFacilityId.Value != caller.AssignedFacilityId.Value)
            {
                throw new ForbiddenException("Driver cannot access resources outside assigned facility.");
            }

            return new AuthorizedFleetScope(
                caller,
                null,
                caller.AssignedFacilityId.Value,
                new HashSet<Guid>(),
                new HashSet<Guid>());
        }

        // Staff path
        Guid? effectiveClientId = requestedClientId
            ?? (_currentUser.RequestedTenantId is { } ht && ht != Guid.Empty ? ht : null);

        if (caller.IsSuperAdmin)
        {
            Guid? superAdminFacility = requestedFacilityId
                ?? (_currentUser.RequestedFacilityId is { } shf && shf != Guid.Empty ? shf : null);

            return new AuthorizedFleetScope(
                caller,
                effectiveClientId,
                superAdminFacility,
                new HashSet<Guid>(),
                new HashSet<Guid>());
        }

        if (!caller.AssignedFacilityId.HasValue || caller.AssignedFacilityId.Value == Guid.Empty)
        {
            throw new ForbiddenException("Non-SuperAdmin Staff user has no assigned facility scope.");
        }

        await EnsureFacilityActiveAsync(caller.AssignedFacilityId.Value, cancellationToken);
        EnsureHeaderConsistency(effectiveClientId, caller.AssignedFacilityId.Value);

        if (requestedFacilityId.HasValue && requestedFacilityId.Value != caller.AssignedFacilityId.Value)
        {
            throw new ForbiddenException(
                $"Staff user is not authorized for facility '{requestedFacilityId.Value}' outside their assigned facility '{caller.AssignedFacilityId.Value}'.");
        }

        if (_currentUser.FacilityId.HasValue && _currentUser.FacilityId.Value != caller.AssignedFacilityId.Value)
        {
            throw new ForbiddenException(
                $"Claimed facility context '{_currentUser.FacilityId.Value}' does not match authoritative assigned facility '{caller.AssignedFacilityId.Value}'.");
        }

        var allowedClients = (await ActiveClientFacilityAccessQuery()
            .Where(a => a.FacilityId == caller.AssignedFacilityId.Value)
            .Select(a => a.ClientId)
            .ToListAsync(cancellationToken))
            .ToHashSet();

        if (effectiveClientId.HasValue && !allowedClients.Contains(effectiveClientId.Value))
        {
            throw new ForbiddenException(
                $"Staff user is not authorized to access client '{effectiveClientId.Value}' outside assigned facility '{caller.AssignedFacilityId.Value}'.");
        }

        return new AuthorizedFleetScope(
            caller,
            effectiveClientId,
            caller.AssignedFacilityId.Value,
            allowedClients,
            new HashSet<Guid>());
    }

    public async Task<AuthorizedFleetScope> AuthorizeWriteAsync(
        Guid? targetClientId,
        Guid? targetFacilityId,
        bool requireFacilityForScopedStaff = true,
        CancellationToken cancellationToken = default)
    {
        RejectEmptyGuid(targetClientId, nameof(targetClientId));
        RejectEmptyGuid(targetFacilityId, nameof(targetFacilityId));

        var caller = await VerifyAuthenticatedCallerAsync(cancellationToken);

        if (caller.UserType == UserType.Client || caller.UserType == UserType.Driver || _currentUser.UserType == UserType.Driver)
        {
            throw new ForbiddenException("Only authorized Staff accounts may mutate fleet, driver, or dispatch policy masters.");
        }

        EnsureHeaderConsistency(targetClientId, targetFacilityId);
        EnsureHasAnyPermission(caller, WritePermissions);

        if (caller.IsSuperAdmin)
        {
            return new AuthorizedFleetScope(
                caller,
                targetClientId,
                targetFacilityId,
                new HashSet<Guid>(),
                new HashSet<Guid>());
        }

        if (!caller.AssignedFacilityId.HasValue || caller.AssignedFacilityId.Value == Guid.Empty)
        {
            throw new ForbiddenException("Non-SuperAdmin Staff user has no assigned facility scope.");
        }

        await EnsureFacilityActiveAsync(caller.AssignedFacilityId.Value, cancellationToken);

        if (requireFacilityForScopedStaff && (!targetFacilityId.HasValue || targetFacilityId.Value == Guid.Empty))
        {
            throw new ForbiddenException(
                "Facility-scoped Staff cannot create or modify global, country-level, or client-wide fleet, driver, or dispatch policy masters.");
        }

        if (targetFacilityId.HasValue && targetFacilityId.Value != caller.AssignedFacilityId.Value)
        {
            throw new ForbiddenException(
                $"Staff user is not authorized to mutate records for facility '{targetFacilityId.Value}' outside assigned facility '{caller.AssignedFacilityId.Value}'.");
        }

        EnsureHeaderConsistency(targetClientId, caller.AssignedFacilityId.Value);

        if (_currentUser.FacilityId.HasValue && _currentUser.FacilityId.Value != caller.AssignedFacilityId.Value)
        {
            throw new ForbiddenException(
                $"Claimed facility context '{_currentUser.FacilityId.Value}' does not match authoritative assigned facility '{caller.AssignedFacilityId.Value}'.");
        }

        var activeClients = (await ActiveClientFacilityAccessQuery()
            .Where(a => a.FacilityId == caller.AssignedFacilityId.Value)
            .Select(a => a.ClientId)
            .ToListAsync(cancellationToken))
            .ToHashSet();

        if (targetClientId.HasValue && !activeClients.Contains(targetClientId.Value))
        {
            throw new ForbiddenException(
                $"Staff user is not authorized to mutate records for client '{targetClientId.Value}' without active ClientFacilityAccess in facility '{caller.AssignedFacilityId.Value}'.");
        }

        return new AuthorizedFleetScope(
            caller,
            targetClientId,
            caller.AssignedFacilityId.Value,
            activeClients,
            new HashSet<Guid>());
    }

    public async Task AuthorizeCarrierParentReferenceAsync(
        AuthorizedFleetScope? readScope,
        Guid? carrierMasterId,
        bool isWrite,
        CancellationToken cancellationToken)
    {
        if (!carrierMasterId.HasValue) return;
        RejectEmptyGuid(carrierMasterId, nameof(carrierMasterId));

        var carrier = await _db.CarrierMasters
            .AsNoTracking()
            .Where(c => c.Id == carrierMasterId.Value && !c.IsDeleted)
            .Select(c => new { c.FacilityId, c.ClientId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new ForbiddenException("Referenced CarrierMaster is inaccessible or does not exist.");

        if (isWrite)
            await AuthorizeWriteAsync(carrier.ClientId, carrier.FacilityId, requireFacilityForScopedStaff: true, cancellationToken);
        else
            EnsureCanReadScopedRecord(readScope!, carrier.FacilityId, carrier.ClientId, "CarrierMaster");
    }

    public bool CanReadScopedRecord(AuthorizedFleetScope scope, Guid? recordFacilityId, Guid? recordClientId)
    {
        if (scope.Caller.UserType == UserType.Client)
        {
            if (recordClientId.HasValue && recordClientId.Value != scope.ScopedClientId)
                return false;
            if (recordFacilityId.HasValue && !scope.AllowedFacilityIdsForClient.Contains(recordFacilityId.Value))
                return false;
            if (scope.ScopedFacilityId.HasValue && recordFacilityId.HasValue && recordFacilityId.Value != scope.ScopedFacilityId.Value)
                return false;
            return true;
        }

        if (scope.Caller.IsSuperAdmin)
        {
            if (scope.ScopedClientId.HasValue && recordClientId.HasValue && recordClientId.Value != scope.ScopedClientId.Value)
                return false;
            if (scope.ScopedFacilityId.HasValue && recordFacilityId.HasValue && recordFacilityId.Value != scope.ScopedFacilityId.Value)
                return false;
            return true;
        }

        if (recordFacilityId.HasValue && recordFacilityId.Value != scope.ScopedFacilityId)
            return false;
        if (recordClientId.HasValue && !scope.AllowedClientIdsForStaffFacility.Contains(recordClientId.Value))
            return false;
        if (scope.ScopedClientId.HasValue && recordClientId.HasValue && recordClientId.Value != scope.ScopedClientId.Value)
            return false;
        return true;
    }

    public void EnsureCanReadScopedRecord(
        AuthorizedFleetScope scope,
        Guid? recordFacilityId,
        Guid? recordClientId,
        string resourceName)
    {
        if (!CanReadScopedRecord(scope, recordFacilityId, recordClientId))
        {
            throw new ForbiddenException($"Caller is not authorized to access {resourceName} outside their assigned scope.");
        }
    }

    private IQueryable<ClientFacilityAccess> ActiveClientFacilityAccessQuery()
        => _db.ClientFacilityAccesses
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(a => a.Status == FacilityAccessStatus.Active &&
                        !a.RevokedAtUtc.HasValue &&
                        !a.Client.IsDeleted &&
                        a.Client.Status == ClientStatus.Active &&
                        !a.Facility.IsDeleted &&
                        a.Facility.IsActive);

    private async Task EnsureFacilityActiveAsync(Guid facilityId, CancellationToken cancellationToken)
    {
        bool isActiveFacility = await _db.Facilities
            .IgnoreQueryFilters()
            .AsNoTracking()
            .AnyAsync(f => f.Id == facilityId && !f.IsDeleted && f.IsActive, cancellationToken);

        if (!isActiveFacility)
        {
            throw new ForbiddenException($"Assigned facility '{facilityId}' is inactive or deleted.");
        }
    }

    private void EnsureHeaderConsistency(Guid? requestedClientId, Guid? requestedFacilityId)
    {
        var headerTenantId = _currentUser.RequestedTenantId;
        if (headerTenantId.HasValue && headerTenantId.Value != Guid.Empty &&
            requestedClientId.HasValue && requestedClientId.Value != Guid.Empty &&
            headerTenantId.Value != requestedClientId.Value)
        {
            throw new ValidationException(
                "ClientId",
                $"Conflicting tenant scope: X-Tenant-Id header '{headerTenantId.Value}' does not match request ClientId '{requestedClientId.Value}'.");
        }

        var headerFacilityId = _currentUser.RequestedFacilityId;
        if (headerFacilityId.HasValue && headerFacilityId.Value != Guid.Empty &&
            requestedFacilityId.HasValue && requestedFacilityId.Value != Guid.Empty &&
            headerFacilityId.Value != requestedFacilityId.Value)
        {
            throw new ValidationException(
                "FacilityId",
                $"Conflicting facility scope: X-Facility-Id header '{headerFacilityId.Value}' does not match request FacilityId '{requestedFacilityId.Value}'.");
        }
    }

    private void EnsureHasAnyPermission(VerifiedCaller caller, IReadOnlyList<string> allowedPermissions)
    {
        if (caller.IsSuperAdmin)
            return;

        bool authorized = allowedPermissions.Any(p =>
            caller.Permissions.Contains(p) && _currentUser.HasPermission(p));

        if (!authorized)
        {
            throw new ForbiddenException(
                $"Caller lacks required database-verified permission ({string.Join(" or ", allowedPermissions)}).");
        }
    }
}
