using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Integrations;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Application.Common.Security;

/// <summary>
/// MDM-5.1: DB-authoritative authorization helper for Integration Hub, Credential Vault (D4),
/// External Code Mappings, and Outbox / DLQ endpoints.
/// Enforces:
/// - Strict Driver exclusion (403 Forbidden).
/// - Strict Client confinement: Client integration admins may access ONLY their own ClientId
///   external channels (never Carrier, StatutoryCbms, StatutoryVcts, StatutoryFx, Storage, or global keys).
/// - Facility-scoped Staff confinement with active ClientFacilityAccess validation and header consistency.
/// </summary>
public sealed class IntegrationHubAuthorization
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUserContext _currentUser;

    public IntegrationHubAuthorization(IApplicationDbContext db, ICurrentUserContext currentUser)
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
        HashSet<string> Permissions,
        HashSet<Guid> AllowedClientIdsForStaffFacility,
        HashSet<Guid> AllowedFacilityIdsForClient);

    public async Task<VerifiedCaller> VerifyCallerAsync(
        string[] requiredAnyPermissions,
        CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated ||
            !_currentUser.UserId.HasValue ||
            _currentUser.UserId.Value == Guid.Empty)
        {
            throw new UnauthorizedException("Authentication is required for integration hub operations.");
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

        if (dbUser.UserType == UserType.Driver)
        {
            throw new ForbiddenException("Driver accounts are prohibited from accessing Integration Hub or Credential Vault resources.");
        }

        var dbRoleNames = dbUser.Roles.Select(r => r.RoleName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (_currentUser.IsInRole(SystemRoles.SuperAdmin) && !dbRoleNames.Contains(SystemRoles.SuperAdmin))
        {
            throw new ForbiddenException("Claimed SuperAdmin role is not backed by an authoritative database role assignment.");
        }

        var isDbSuperAdmin = dbUser.UserType == UserType.Staff &&
                             dbRoleNames.Contains(SystemRoles.SuperAdmin) &&
                             _currentUser.IsInRole(SystemRoles.SuperAdmin);

        var dbPermissions = dbUser.Roles
            .SelectMany(r => r.Permissions)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (!isDbSuperAdmin && requiredAnyPermissions.Length > 0 &&
            !requiredAnyPermissions.Any(p => dbPermissions.Contains(p)))
        {
            throw new ForbiddenException("Caller lacks required Integration Hub permission.");
        }

        var allowedClientsForStaff = new HashSet<Guid>();
        var allowedFacilitiesForClient = new HashSet<Guid>();

        if (!isDbSuperAdmin && dbUser.UserType == UserType.Staff)
        {
            if (_currentUser.RequestedFacilityId.HasValue &&
                (!dbUser.AssignedFacilityId.HasValue || _currentUser.RequestedFacilityId.Value != dbUser.AssignedFacilityId.Value))
            {
                throw new ForbiddenException("Requested X-Facility-Id header does not match caller's authoritative facility assignment.");
            }

            if (dbUser.AssignedFacilityId.HasValue)
            {
                var clientIds = await _db.ClientFacilityAccesses
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .Where(a => a.FacilityId == dbUser.AssignedFacilityId.Value &&
                                a.Status == FacilityAccessStatus.Active &&
                                !a.RevokedAtUtc.HasValue &&
                                !a.Client.IsDeleted &&
                                a.Client.Status == ClientStatus.Active &&
                                !a.Facility.IsDeleted &&
                                a.Facility.IsActive)
                    .Select(a => a.ClientId)
                    .Distinct()
                    .ToListAsync(cancellationToken);
                foreach (var cid in clientIds) allowedClientsForStaff.Add(cid);
            }

            if (_currentUser.RequestedTenantId.HasValue &&
                !allowedClientsForStaff.Contains(_currentUser.RequestedTenantId.Value))
            {
                throw new ForbiddenException("Requested X-Tenant-Id header is not authorized for caller's assigned facility.");
            }
        }
        else if (dbUser.UserType == UserType.Client)
        {
            if (!dbUser.ClientId.HasValue || dbUser.ClientId.Value == Guid.Empty)
            {
                throw new ForbiddenException("Client account has no authoritative ClientId assignment.");
            }

            if (_currentUser.RequestedTenantId.HasValue && _currentUser.RequestedTenantId.Value != dbUser.ClientId.Value)
            {
                throw new ForbiddenException("Client cannot specify a foreign X-Tenant-Id header.");
            }

            var facIds = await _db.ClientFacilityAccesses
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(a => a.ClientId == dbUser.ClientId.Value &&
                            a.Status == FacilityAccessStatus.Active &&
                            !a.RevokedAtUtc.HasValue &&
                            !a.Client.IsDeleted &&
                            a.Client.Status == ClientStatus.Active &&
                            !a.Facility.IsDeleted &&
                            a.Facility.IsActive)
                .Select(a => a.FacilityId)
                .Distinct()
                .ToListAsync(cancellationToken);
            foreach (var fid in facIds) allowedFacilitiesForClient.Add(fid);

            if (_currentUser.RequestedFacilityId.HasValue &&
                !allowedFacilitiesForClient.Contains(_currentUser.RequestedFacilityId.Value))
            {
                throw new ForbiddenException("Requested X-Facility-Id header is not authorized for this client.");
            }
        }

        return new VerifiedCaller(
            dbUser.Id,
            dbUser.UserType,
            dbUser.ClientId,
            dbUser.AssignedFacilityId,
            isDbSuperAdmin,
            dbPermissions,
            allowedClientsForStaff,
            allowedFacilitiesForClient);
    }

    public bool CanAccessConnection(
        VerifiedCaller caller,
        IntegrationCategory category,
        Guid? facilityId,
        Guid? clientId,
        bool isWrite)
    {
        if (caller.IsSuperAdmin) return true;

        if (caller.UserType == UserType.Client)
        {
            // Non-overridable D4/§2.2 rule: Client users can NEVER access platform/carrier/statutory/storage connections or keys.
            if (IntegrationConnection.IsPlatformRestrictedCategory(category)) return false;
            if (!clientId.HasValue || clientId.Value != caller.AssignedClientId) return false;
            if (facilityId.HasValue && !caller.AllowedFacilityIdsForClient.Contains(facilityId.Value)) return false;
            return true;
        }

        if (caller.UserType == UserType.Staff)
        {
            if (!caller.AssignedFacilityId.HasValue) return false;

            if (isWrite)
            {
                // Non-SuperAdmin facility Staff cannot mutate global/country-wide connections (must be scoped to their facility).
                if (!facilityId.HasValue || facilityId.Value != caller.AssignedFacilityId.Value) return false;
                if (clientId.HasValue && !caller.AllowedClientIdsForStaffFacility.Contains(clientId.Value)) return false;
                return true;
            }

            // Read: allow own facility (or global facility-agnostic non-foreign-client connections)
            if (facilityId.HasValue && facilityId.Value != caller.AssignedFacilityId.Value) return false;
            if (clientId.HasValue && !caller.AllowedClientIdsForStaffFacility.Contains(clientId.Value)) return false;
            return true;
        }

        return false;
    }

    public void EnsureConnectionAccess(
        VerifiedCaller caller,
        IntegrationCategory category,
        Guid? facilityId,
        Guid? clientId,
        bool isWrite,
        string resourceDescription = "integration resource")
    {
        if (!CanAccessConnection(caller, category, facilityId, clientId, isWrite))
        {
            throw new ForbiddenException($"Caller is not authorized to {(isWrite ? "modify" : "access")} this {resourceDescription}.");
        }
    }
}
