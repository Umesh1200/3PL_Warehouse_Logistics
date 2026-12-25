using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Application.Common.Security;

public enum BillingAccessMode
{
    Read = 1,
    ManageRates = 2,
    ExecuteBilling = 3
}

/// <summary>
/// DB-authoritative authorization helper for MDM-3.3 RateCard and Billing APIs.
/// Enforces:
/// - Unauthenticated callers rejected (401)
/// - Deleted/inactive accounts and Driver accounts rejected (403)
/// - Forged SuperAdmin / permission / tenant claims rejected against DB User, Role, and RolePermission
/// - Separate read (billing:view), rate-management (billing:manage-rates), and billing-execution (billing:generate-invoices) permissions
/// - Client self-scoping for authorized financial reads; mutations strictly Staff-only
/// - Active, non-revoked ClientFacilityAccess for scoped Staff mutations (and Staff facility association for reads)
/// - Scoped Staff cannot mutate client-wide (FacilityId == null) pricing or billing periods affecting other facilities
/// - Rejection of conflicting X-Tenant-Id / X-Facility-Id headers vs route/query/body identifiers (even when omitted)
/// - Server-derived acting user identifiers
/// </summary>
public sealed class BillingAuthorization
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUserContext _currentUser;

    public BillingAuthorization(IApplicationDbContext db, ICurrentUserContext currentUser)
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

    public sealed record AuthorizedScope(
        VerifiedCaller Caller,
        Guid? ScopedClientId,
        Guid? ScopedFacilityId);

    public async Task<VerifiedCaller> VerifyAuthenticatedCallerAsync(CancellationToken cancellationToken)
    {
        if (!_currentUser.IsAuthenticated ||
            !_currentUser.UserId.HasValue ||
            _currentUser.UserId.Value == Guid.Empty)
        {
            throw new UnauthorizedException("Authentication is required for commercial billing and rate card operations.");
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

        if (dbUser.UserType == UserType.Driver || _currentUser.UserType == UserType.Driver)
        {
            throw new ForbiddenException("Driver accounts are forbidden from accessing commercial billing or rate card endpoints.");
        }

        var dbRoleNames = dbUser.Roles.Select(r => r.RoleName).ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (_currentUser.IsInRole(SystemRoles.SuperAdmin) && !dbRoleNames.Contains(SystemRoles.SuperAdmin))
        {
            throw new ForbiddenException("Claimed SuperAdmin role is not backed by an authoritative database role assignment.");
        }

        bool isDbSuperAdmin = dbUser.UserType == UserType.Staff && dbRoleNames.Contains(SystemRoles.SuperAdmin);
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

    public void EnsureNoConflictingTenantHeader(Guid? requestedClientId)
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
    }

    public void EnsureNoConflictingFacilityHeader(Guid? requestedFacilityId)
    {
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

    public Task<AuthorizedScope> AuthorizeClientOperationAsync(
        Guid? requestedClientId,
        Guid? requestedFacilityId,
        BillingAccessMode accessMode,
        bool requireClientId,
        CancellationToken cancellationToken)
        => AuthorizeClientOperationAsync(requestedClientId, requestedFacilityId, accessMode, requireClientId, allowClientWideForScopedStaffMutation: false, cancellationToken);

    public async Task<AuthorizedScope> AuthorizeClientOperationAsync(
        Guid? requestedClientId,
        Guid? requestedFacilityId,
        BillingAccessMode accessMode,
        bool requireClientId,
        bool allowClientWideForScopedStaffMutation,
        CancellationToken cancellationToken)
    {
        var caller = await VerifyAuthenticatedCallerAsync(cancellationToken);

        EnsureNoConflictingTenantHeader(requestedClientId);
        EnsureNoConflictingFacilityHeader(requestedFacilityId);

        var requiredPermission = accessMode switch
        {
            BillingAccessMode.Read => Permissions.Billing.View,
            BillingAccessMode.ManageRates => Permissions.Billing.ManageRates,
            BillingAccessMode.ExecuteBilling => Permissions.Billing.GenerateInvoices,
            _ => Permissions.Billing.View
        };

        if (caller.UserType == UserType.Client)
        {
            if (accessMode != BillingAccessMode.Read)
            {
                throw new ForbiddenException("Client accounts are not permitted to perform billing or rate card mutations.");
            }

            if (!caller.AssignedClientId.HasValue || caller.AssignedClientId.Value == Guid.Empty)
            {
                throw new ForbiddenException("Client account lacks an authoritative database ClientId assignment.");
            }

            EnsureNoConflictingTenantHeader(caller.AssignedClientId.Value);

            if (_currentUser.TenantId.HasValue && _currentUser.TenantId.Value != caller.AssignedClientId.Value)
            {
                throw new ForbiddenException("Claimed tenant context does not match authoritative database ClientId.");
            }

            if (requestedClientId.HasValue && requestedClientId.Value != Guid.Empty &&
                requestedClientId.Value != caller.AssignedClientId.Value)
            {
                throw new ForbiddenException("Client accounts may only read their own billing and rate card records.");
            }

            bool hasClientPermission = caller.Permissions.Contains(requiredPermission) &&
                                       _currentUser.HasPermission(requiredPermission);
            if (!hasClientPermission)
            {
                throw new ForbiddenException($"Client account lacks required database-verified permission '{requiredPermission}'.");
            }

            Guid? effectiveClientFacility = requestedFacilityId is { } rf && rf != Guid.Empty
                ? rf
                : (_currentUser.RequestedFacilityId is { } hf && hf != Guid.Empty ? hf : null);

            return new AuthorizedScope(caller, caller.AssignedClientId.Value, effectiveClientFacility);
        }

        // Platform Staff path
        if (!caller.IsSuperAdmin)
        {
            bool hasStaffPermission = caller.Permissions.Contains(requiredPermission) &&
                                      _currentUser.HasPermission(requiredPermission);
            if (!hasStaffPermission)
            {
                throw new ForbiddenException($"Active Staff user lacks required database-verified permission '{requiredPermission}'.");
            }
        }

        Guid? effectiveClientId = requestedClientId is { } rc && rc != Guid.Empty
            ? rc
            : (_currentUser.RequestedTenantId is { } ht && ht != Guid.Empty ? ht : null);

        if (requireClientId && (!effectiveClientId.HasValue || effectiveClientId.Value == Guid.Empty))
        {
            throw new ValidationException("ClientId", "A valid ClientId is required.");
        }

        if (!caller.IsSuperAdmin)
        {
            if (!caller.AssignedFacilityId.HasValue || caller.AssignedFacilityId.Value == Guid.Empty)
            {
                throw new ForbiddenException("Non-SuperAdmin Staff user has no assigned facility scope.");
            }

            EnsureNoConflictingFacilityHeader(caller.AssignedFacilityId);

            if (requestedFacilityId.HasValue && requestedFacilityId.Value != Guid.Empty &&
                requestedFacilityId.Value != caller.AssignedFacilityId.Value)
            {
                throw new ForbiddenException(
                    $"Staff user is not authorized for facility '{requestedFacilityId.Value}' outside their assigned facility '{caller.AssignedFacilityId.Value}'.");
            }

            if (accessMode != BillingAccessMode.Read && !allowClientWideForScopedStaffMutation &&
                (!requestedFacilityId.HasValue || requestedFacilityId.Value == Guid.Empty))
            {
                throw new ForbiddenException(
                    "Facility-scoped Staff cannot mutate client-wide rate cards, schedules, or billing periods; platform-wide administration is required.");
            }

            if (effectiveClientId.HasValue)
            {
                bool hasAccess = accessMode == BillingAccessMode.Read
                    ? await _db.ClientFacilityAccesses
                        .IgnoreQueryFilters()
                        .AsNoTracking()
                        .AnyAsync(a => a.ClientId == effectiveClientId.Value &&
                                       a.FacilityId == caller.AssignedFacilityId.Value &&
                                       !a.RevokedAtUtc.HasValue,
                            cancellationToken)
                    : await _db.ClientFacilityAccesses
                        .IgnoreQueryFilters()
                        .AsNoTracking()
                        .AnyAsync(a => a.ClientId == effectiveClientId.Value &&
                                       a.FacilityId == caller.AssignedFacilityId.Value &&
                                       a.Status == FacilityAccessStatus.Active &&
                                       !a.RevokedAtUtc.HasValue,
                            cancellationToken);

                if (!hasAccess)
                {
                    throw new ForbiddenException(
                        accessMode == BillingAccessMode.Read
                            ? $"Staff user is not authorized to access client '{effectiveClientId.Value}' outside their assigned facility."
                            : $"Staff user is not authorized to mutate client '{effectiveClientId.Value}' without active ClientFacilityAccess in facility '{caller.AssignedFacilityId.Value}'.");
                }
            }

            return new AuthorizedScope(caller, effectiveClientId, caller.AssignedFacilityId.Value);
        }

        Guid? superAdminFacility = requestedFacilityId is { } saf && saf != Guid.Empty
            ? saf
            : (_currentUser.RequestedFacilityId is { } shf && shf != Guid.Empty ? shf : null);

        return new AuthorizedScope(caller, effectiveClientId, superAdminFacility);
    }
}
