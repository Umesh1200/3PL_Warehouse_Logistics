using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Integrations;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Application.Common.Security;

/// <summary>
/// MDM-5.1 (R02 hardened): DB-authoritative authorization helper for Integration Hub, Credential Vault (D4),
/// External Code Mappings, and Outbox / DLQ endpoints.
/// Enforces:
/// - Strict Driver exclusion (403 Forbidden).
/// - Consistent X-Tenant-Id, X-Client-Id, and X-Facility-Id header validation against caller identity and target resource.
/// - Strict Client confinement: Client integration admins may access ONLY their own ClientId non-platform channels.
/// - Facility-scoped Staff confinement with active ClientFacilityAccess validation.
/// - Post-lock DB-authoritative revalidation inside transactional mutation locks.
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
        HashSet<Guid> AllowedFacilityIdsForClient,
        Guid? HeaderClientId,
        Guid? HeaderFacilityId);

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

        // Cross-check X-Tenant-Id and X-Client-Id headers for consistency
        var reqTenant = _currentUser.RequestedTenantId;
        var reqClient = _currentUser.RequestedClientId;
        if (reqTenant.HasValue && reqClient.HasValue && reqTenant.Value != reqClient.Value)
        {
            throw new ForbiddenException("Conflicting X-Tenant-Id and X-Client-Id headers are not permitted.");
        }
        var effectiveHeaderClientId = reqClient ?? reqTenant;
        var effectiveHeaderFacilityId = _currentUser.RequestedFacilityId;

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
            if (effectiveHeaderFacilityId.HasValue &&
                (!dbUser.AssignedFacilityId.HasValue || effectiveHeaderFacilityId.Value != dbUser.AssignedFacilityId.Value))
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

            if (effectiveHeaderClientId.HasValue &&
                !allowedClientsForStaff.Contains(effectiveHeaderClientId.Value))
            {
                throw new ForbiddenException("Requested X-Tenant-Id/X-Client-Id header is not authorized for caller's assigned facility.");
            }
        }
        else if (dbUser.UserType == UserType.Client)
        {
            if (!dbUser.ClientId.HasValue || dbUser.ClientId.Value == Guid.Empty)
            {
                throw new ForbiddenException("Client account has no authoritative ClientId assignment.");
            }

            if (effectiveHeaderClientId.HasValue && effectiveHeaderClientId.Value != dbUser.ClientId.Value)
            {
                throw new ForbiddenException("Client cannot specify a foreign X-Tenant-Id or X-Client-Id header.");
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

            if (effectiveHeaderFacilityId.HasValue &&
                !allowedFacilitiesForClient.Contains(effectiveHeaderFacilityId.Value))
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
            allowedFacilitiesForClient,
            effectiveHeaderClientId,
            effectiveHeaderFacilityId);
    }

    /// <summary>
    /// Rejects foreign query parameters (?facilityId=, ?clientId=) with 403 Forbidden instead of silently overriding.
    /// </summary>
    public (Guid? EffectiveFacilityId, Guid? EffectiveClientId) ValidateAndResolveScopeFilters(
        VerifiedCaller caller,
        Guid? requestedFacilityId,
        Guid? requestedClientId)
    {
        if (caller.IsSuperAdmin)
        {
            return (requestedFacilityId ?? caller.HeaderFacilityId, requestedClientId ?? caller.HeaderClientId);
        }

        if (caller.UserType == UserType.Client)
        {
            if (requestedClientId.HasValue && requestedClientId.Value != caller.AssignedClientId)
                throw new ForbiddenException("Client cannot query or filter by a foreign clientId.");

            if (requestedFacilityId.HasValue && !caller.AllowedFacilityIdsForClient.Contains(requestedFacilityId.Value))
                throw new ForbiddenException("Client is not authorized to query the requested facilityId.");

            return (requestedFacilityId ?? caller.HeaderFacilityId, caller.AssignedClientId);
        }

        if (caller.UserType == UserType.Staff)
        {
            if (!caller.AssignedFacilityId.HasValue)
                throw new ForbiddenException("Staff account has no authoritative facility assignment.");

            if (requestedFacilityId.HasValue && requestedFacilityId.Value != caller.AssignedFacilityId.Value)
                throw new ForbiddenException("Staff cannot query a foreign facilityId.");

            if (requestedClientId.HasValue && !caller.AllowedClientIdsForStaffFacility.Contains(requestedClientId.Value))
                throw new ForbiddenException("Staff is not authorized to query the requested clientId.");

            return (caller.AssignedFacilityId, requestedClientId ?? caller.HeaderClientId);
        }

        throw new ForbiddenException("Caller is not authorized for Integration Hub scope filtering.");
    }

    public bool CanAccessConnection(
        VerifiedCaller caller,
        IntegrationCategory category,
        Guid? facilityId,
        Guid? clientId,
        bool isWrite,
        bool allowGlobalOperationalRead = false)
    {
        if (caller.IsSuperAdmin) return true;

        if (caller.UserType == UserType.Client)
        {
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
                if (!facilityId.HasValue || facilityId.Value != caller.AssignedFacilityId.Value) return false;
                if (clientId.HasValue && !caller.AllowedClientIdsForStaffFacility.Contains(clientId.Value)) return false;
                return true;
            }

            // Read: global (FacilityId == null && ClientId == null) connections are only readable for
            // operational connection resolution, never for secrets, audit logs, or outbox operations.
            if (!facilityId.HasValue && !clientId.HasValue)
            {
                return allowGlobalOperationalRead;
            }

            if (facilityId.HasValue && facilityId.Value != caller.AssignedFacilityId.Value) return false;
            if (!facilityId.HasValue && clientId.HasValue && !caller.AllowedClientIdsForStaffFacility.Contains(clientId.Value)) return false;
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
        string resourceDescription = "integration resource",
        bool allowGlobalOperationalRead = false)
    {
        if (!CanAccessConnection(caller, category, facilityId, clientId, isWrite, allowGlobalOperationalRead))
        {
            throw new ForbiddenException($"Caller is not authorized to {(isWrite ? "modify" : "access")} this {resourceDescription}.");
        }

        // R02: Validate explicit scope headers against target resource
        if (caller.HeaderClientId.HasValue && clientId.HasValue && caller.HeaderClientId.Value != clientId.Value)
        {
            throw new ForbiddenException($"Target {resourceDescription} client scope does not match X-Tenant-Id/X-Client-Id header.");
        }

        if (caller.HeaderFacilityId.HasValue && facilityId.HasValue && caller.HeaderFacilityId.Value != facilityId.Value)
        {
            throw new ForbiddenException($"Target {resourceDescription} facility scope does not match X-Facility-Id header.");
        }
    }

    /// <summary>
    /// Returns the exact set of IntegrationConnection IDs the caller is authorized to access,
    /// enabling SQL-level filtering before pagination/limits and accurate metrics isolation.
    /// </summary>
    public async Task<HashSet<Guid>> GetAuthorizedConnectionIdsAsync(
        VerifiedCaller caller,
        bool allowGlobalOperationalRead = false,
        CancellationToken cancellationToken = default)
    {
        var allConns = await _db.IntegrationConnections
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(c => !c.IsDeleted)
            .Select(c => new { c.Id, c.Category, c.FacilityId, c.ClientId })
            .ToListAsync(cancellationToken);

        return allConns
            .Where(c => CanAccessConnection(caller, c.Category, c.FacilityId, c.ClientId, isWrite: false, allowGlobalOperationalRead))
            .Select(c => c.Id)
            .ToHashSet();
    }

    /// <summary>
    /// R02: Re-verifies caller permissions, active ClientFacilityAccess, header consistency, and fresh DB
    /// connection ownership INSIDE a transactional lock so stale pre-lock authorization cannot survive
    /// concurrent revocation or ownership changes.
    /// </summary>
    public async Task<VerifiedCaller> RevalidateConnectionAccessInLockAsync(
        Guid connectionId,
        string[] requiredAnyPermissions,
        bool isWrite,
        string resourceDescription = "integration connection",
        CancellationToken cancellationToken = default)
    {
        if (!_currentUser.IsAuthenticated || !_currentUser.UserId.HasValue || _currentUser.UserId.Value == Guid.Empty)
        {
            // Direct unit/system calls without an HTTP user context are validated by explicit execution scope instead
            throw new UnauthorizedException("Authenticated caller context is required for post-lock revalidation.");
        }

        var freshCaller = await VerifyCallerAsync(requiredAnyPermissions, cancellationToken);
        var freshConn = await _db.IntegrationConnections
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(c => c.Id == connectionId && !c.IsDeleted)
            .Select(c => new { c.Id, c.Category, c.FacilityId, c.ClientId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException("IntegrationConnection", connectionId);

        EnsureConnectionAccess(freshCaller, freshConn.Category, freshConn.FacilityId, freshConn.ClientId, isWrite, resourceDescription);
        return freshCaller;
    }
}
