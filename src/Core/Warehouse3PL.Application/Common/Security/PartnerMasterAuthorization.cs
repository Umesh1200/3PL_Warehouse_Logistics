using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Domain.ValueObjects;

namespace Warehouse3PL.Application.Common.Security;

public enum PartnerAccessMode
{
    Read = 1,
    Mutate = 2
}

/// <summary>
/// DB-authoritative authorization helper for MDM-2.2 Client, Customer, Supplier, Contact,
/// Facility Access, and Operational Preference master data operations.
/// Enforces:
/// - Unauthenticated callers rejected (401)
/// - Driver accounts rejected (403)
/// - Forged SuperAdmin / permission / tenant claims rejected via live DB User + Role + RolePermission verification (403)
/// - No test-only empty-DB bypasses in production authorization paths
/// - Missing tenant context fails closed (403)
/// - Conflicting X-Tenant-Id / X-Facility-Id headers vs route/query/body identifiers rejected (400)
/// - Non-SuperAdmin Staff strictly scoped to clients associated with their DB-assigned facility
///   (Active access required for mutations; historical association permitted for read-only inspection)
/// - Client users strictly scoped to their own DB-assigned ClientId with explicit DB-backed permissions
/// </summary>
public sealed class PartnerMasterAuthorization
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUserContext _currentUser;

    public PartnerMasterAuthorization(IApplicationDbContext db, ICurrentUserContext currentUser)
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

    public async Task<VerifiedCaller> VerifyAuthenticatedCallerAsync(CancellationToken cancellationToken)
    {
        if (!_currentUser.IsAuthenticated ||
            !_currentUser.UserId.HasValue ||
            _currentUser.UserId.Value == Guid.Empty)
        {
            throw new UnauthorizedException("Authentication is required for partner master operations.");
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
            throw new ForbiddenException("Driver accounts are forbidden from accessing client, customer, or supplier master data.");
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

    public static void EnsureNoConflictingIdentifiers(string fieldName, Guid? firstId, Guid? secondId, string description)
    {
        if (firstId.HasValue && firstId.Value != Guid.Empty &&
            secondId.HasValue && secondId.Value != Guid.Empty &&
            firstId.Value != secondId.Value)
        {
            throw new ValidationException(
                fieldName,
                $"Conflicting {description}: '{firstId.Value}' does not match '{secondId.Value}'.");
        }
    }

    public async Task<VerifiedCaller> RequireStaffPermissionAsync(
        CancellationToken cancellationToken,
        params string[] allowedPermissions)
    {
        var caller = await VerifyAuthenticatedCallerAsync(cancellationToken);
        if (caller.UserType != UserType.Staff || !_currentUser.IsStaff)
        {
            throw new ForbiddenException("This operation is restricted to authenticated platform Staff.");
        }

        if (!caller.IsSuperAdmin && allowedPermissions.Length > 0)
        {
            bool hasPerm = allowedPermissions.Any(p =>
                caller.Permissions.Contains(p) && _currentUser.HasPermission(p));
            if (!hasPerm)
            {
                throw new ForbiddenException(
                    $"Active Staff user lacks required database-verified permission ({string.Join(" or ", allowedPermissions)}).");
            }
        }

        return caller;
    }

    public Task<(VerifiedCaller Caller, Guid ClientId)> ResolveAuthorizedClientScopeAsync(
        Guid? requestedClientId,
        bool allowClientSelf,
        CancellationToken cancellationToken,
        string[]? allowedStaffPermissions = null,
        string[]? allowedClientPermissions = null,
        PartnerAccessMode accessMode = PartnerAccessMode.Mutate)
    {
        return ResolveAuthorizedClientScopeCoreAsync(
            requestedClientId,
            allowClientSelf,
            accessMode,
            allowedStaffPermissions,
            allowedClientPermissions,
            cancellationToken);
    }

    private async Task<(VerifiedCaller Caller, Guid ClientId)> ResolveAuthorizedClientScopeCoreAsync(
        Guid? requestedClientId,
        bool allowClientSelf,
        PartnerAccessMode accessMode,
        string[]? allowedStaffPermissions,
        string[]? allowedClientPermissions,
        CancellationToken cancellationToken)
    {
        var caller = await VerifyAuthenticatedCallerAsync(cancellationToken);
        EnsureNoConflictingTenantHeader(requestedClientId);

        if (caller.UserType == UserType.Client)
        {
            if (!allowClientSelf)
            {
                throw new ForbiddenException("Client accounts are not permitted to perform this operation.");
            }

            if (!caller.AssignedClientId.HasValue || caller.AssignedClientId.Value == Guid.Empty)
            {
                throw new ForbiddenException("Client user has no database-verified tenant assignment.");
            }

            if (_currentUser.TenantId.HasValue && _currentUser.TenantId.Value != caller.AssignedClientId.Value)
            {
                throw new ForbiddenException("Token tenant claim does not match database-verified client assignment.");
            }

            var headerTenantId = _currentUser.RequestedTenantId;
            if (headerTenantId.HasValue && headerTenantId.Value != Guid.Empty && headerTenantId.Value != caller.AssignedClientId.Value)
            {
                throw new ForbiddenException("Cross-tenant X-Tenant-Id header is forbidden for Client accounts.");
            }

            if (requestedClientId.HasValue && requestedClientId.Value != Guid.Empty && requestedClientId.Value != caller.AssignedClientId.Value)
            {
                throw new ForbiddenException("Cross-client access is forbidden.");
            }

            // Fail-closed: always require explicit DB-backed permissions when allowedClientPermissions is specified
            if (allowedClientPermissions is { Length: > 0 })
            {
                bool hasClientPerm = allowedClientPermissions.Any(p =>
                    caller.Permissions.Contains(p) && _currentUser.HasPermission(p));
                if (!hasClientPerm)
                {
                    throw new ForbiddenException(
                        $"Client user lacks required database-verified permission ({string.Join(" or ", allowedClientPermissions)}).");
                }
            }

            return (caller, caller.AssignedClientId.Value);
        }

        // Staff path
        if (!caller.IsSuperAdmin && allowedStaffPermissions is { Length: > 0 })
        {
            bool hasStaffPerm = allowedStaffPermissions.Any(p =>
                caller.Permissions.Contains(p) && _currentUser.HasPermission(p));
            if (!hasStaffPerm)
            {
                throw new ForbiddenException(
                    $"Active Staff user lacks required database-verified permission ({string.Join(" or ", allowedStaffPermissions)}).");
            }
        }

        Guid? effectiveClientId = requestedClientId is { } rc && rc != Guid.Empty
            ? rc
            : (_currentUser.RequestedTenantId is { } ht && ht != Guid.Empty ? ht : _currentUser.TenantId);

        if (!effectiveClientId.HasValue || effectiveClientId.Value == Guid.Empty)
        {
            throw new ValidationException("ClientId", "A valid ClientId (or X-Tenant-Id header) is required.");
        }

        if (!caller.IsSuperAdmin)
        {
            if (!caller.AssignedFacilityId.HasValue || caller.AssignedFacilityId.Value == Guid.Empty)
            {
                throw new ForbiddenException("Non-SuperAdmin Staff user has no assigned facility scope.");
            }

            EnsureNoConflictingFacilityHeader(caller.AssignedFacilityId);

            bool clientInStaffFacility = accessMode == PartnerAccessMode.Mutate
                ? await _db.ClientFacilityAccesses
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .AnyAsync(a => a.ClientId == effectiveClientId.Value &&
                                   a.FacilityId == caller.AssignedFacilityId.Value &&
                                   a.Status == FacilityAccessStatus.Active,
                        cancellationToken)
                : await _db.ClientFacilityAccesses
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .AnyAsync(a => a.ClientId == effectiveClientId.Value &&
                                   a.FacilityId == caller.AssignedFacilityId.Value,
                        cancellationToken);

            if (!clientInStaffFacility)
            {
                throw new ForbiddenException(
                    accessMode == PartnerAccessMode.Mutate
                        ? $"Staff user is not authorized to mutate client '{effectiveClientId.Value}' without active facility access in facility '{caller.AssignedFacilityId.Value}'."
                        : $"Staff user is not authorized to access client '{effectiveClientId.Value}' outside their assigned facility.");
            }
        }

        return (caller, effectiveClientId.Value);
    }

    public sealed record AuthorizedRecordScope(
        VerifiedCaller Caller,
        Guid? ScopedClientId,
        IQueryable<Guid>? AllowedClientIdsQuery);

    public async Task<AuthorizedRecordScope> AuthorizeRecordAccessAsync(
        Guid? requestedClientId,
        bool allowClientSelf,
        PartnerAccessMode accessMode,
        string[]? allowedStaffPermissions,
        string[]? allowedClientPermissions,
        CancellationToken cancellationToken)
    {
        var caller = await VerifyAuthenticatedCallerAsync(cancellationToken);

        if (caller.UserType == UserType.Client)
        {
            if (!allowClientSelf)
            {
                throw new ForbiddenException("Client accounts are not permitted to perform this operation.");
            }

            if (!caller.AssignedClientId.HasValue || caller.AssignedClientId.Value == Guid.Empty)
            {
                throw new ForbiddenException("Client user has no database-verified tenant assignment.");
            }

            if (_currentUser.TenantId.HasValue && _currentUser.TenantId.Value != caller.AssignedClientId.Value)
            {
                throw new ForbiddenException("Token tenant claim does not match database-verified client assignment.");
            }

            var headerTenantId = _currentUser.RequestedTenantId;
            if (headerTenantId.HasValue && headerTenantId.Value != Guid.Empty && headerTenantId.Value != caller.AssignedClientId.Value)
            {
                throw new ForbiddenException("Cross-tenant X-Tenant-Id header is forbidden for Client accounts.");
            }

            if (requestedClientId.HasValue && requestedClientId.Value != Guid.Empty && requestedClientId.Value != caller.AssignedClientId.Value)
            {
                throw new ForbiddenException("Cross-client access is forbidden.");
            }

            if (allowedClientPermissions is { Length: > 0 })
            {
                bool hasClientPerm = allowedClientPermissions.Any(p =>
                    caller.Permissions.Contains(p) && _currentUser.HasPermission(p));
                if (!hasClientPerm)
                {
                    throw new ForbiddenException(
                        $"Client user lacks required database-verified permission ({string.Join(" or ", allowedClientPermissions)}).");
                }
            }

            return new AuthorizedRecordScope(caller, caller.AssignedClientId.Value, null);
        }

        // Staff path
        if (!caller.IsSuperAdmin && allowedStaffPermissions is { Length: > 0 })
        {
            bool hasStaffPerm = allowedStaffPermissions.Any(p =>
                caller.Permissions.Contains(p) && _currentUser.HasPermission(p));
            if (!hasStaffPerm)
            {
                throw new ForbiddenException(
                    $"Active Staff user lacks required database-verified permission ({string.Join(" or ", allowedStaffPermissions)}).");
            }
        }

        if (!caller.IsSuperAdmin)
        {
            if (!caller.AssignedFacilityId.HasValue || caller.AssignedFacilityId.Value == Guid.Empty)
            {
                throw new ForbiddenException("Non-SuperAdmin Staff user has no assigned facility scope.");
            }

            EnsureNoConflictingFacilityHeader(caller.AssignedFacilityId);
        }

        EnsureNoConflictingTenantHeader(requestedClientId);

        Guid? effectiveClientId = requestedClientId is { } rc && rc != Guid.Empty
            ? rc
            : (_currentUser.RequestedTenantId is { } ht && ht != Guid.Empty ? ht : _currentUser.TenantId);

        if (effectiveClientId.HasValue)
        {
            if (!caller.IsSuperAdmin)
            {
                bool clientInStaffFacility = accessMode == PartnerAccessMode.Mutate
                    ? await _db.ClientFacilityAccesses
                        .IgnoreQueryFilters()
                        .AsNoTracking()
                        .AnyAsync(a => a.ClientId == effectiveClientId.Value &&
                                       a.FacilityId == caller.AssignedFacilityId!.Value &&
                                       a.Status == FacilityAccessStatus.Active,
                            cancellationToken)
                    : await _db.ClientFacilityAccesses
                        .IgnoreQueryFilters()
                        .AsNoTracking()
                        .AnyAsync(a => a.ClientId == effectiveClientId.Value &&
                                       a.FacilityId == caller.AssignedFacilityId!.Value,
                            cancellationToken);

                if (!clientInStaffFacility)
                {
                    throw new ForbiddenException(
                        accessMode == PartnerAccessMode.Mutate
                            ? $"Staff user is not authorized to mutate client '{effectiveClientId.Value}' without active facility access in facility '{caller.AssignedFacilityId!.Value}'."
                            : $"Staff user is not authorized to access client '{effectiveClientId.Value}' outside their assigned facility.");
                }
            }

            return new AuthorizedRecordScope(caller, effectiveClientId.Value, null);
        }

        if (caller.IsSuperAdmin)
        {
            return new AuthorizedRecordScope(caller, null, null);
        }

        var staffFacilityId = caller.AssignedFacilityId!.Value;
        var allowedQuery = _db.ClientFacilityAccesses
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(a => a.FacilityId == staffFacilityId &&
                        (accessMode == PartnerAccessMode.Read || a.Status == FacilityAccessStatus.Active))
            .Select(a => a.ClientId);

        return new AuthorizedRecordScope(caller, null, allowedQuery);
    }

    public async Task<string> ValidateRequiredCurrencyAsync(string currencyCode, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(currencyCode))
        {
            throw new ValidationException("Currency", "Currency code is required.");
        }

        string normalized = currencyCode.Trim().ToUpperInvariant();
        try
        {
            Iso4217Currencies.Validate(normalized, nameof(currencyCode));
        }
        catch (ArgumentException ex)
        {
            throw new ValidationException("Currency", ex.Message);
        }

        if (_db.IsRelationalDatabase || await _db.Currencies.AsNoTracking().AnyAsync(cancellationToken))
        {
            var isActive = await _db.Currencies
                .AsNoTracking()
                .AnyAsync(c => c.CurrencyCode == normalized && c.IsActive, cancellationToken);
            if (!isActive)
            {
                throw new ValidationException("Currency", $"Currency '{normalized}' is not an active CurrencyMaster record.");
            }
        }

        return normalized;
    }
}
