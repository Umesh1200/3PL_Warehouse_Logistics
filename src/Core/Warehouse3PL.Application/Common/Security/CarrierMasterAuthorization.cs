using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Entities.Transportation;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Application.Common.Security;

/// <summary>
/// DB-authoritative authorization helper for MDM-4.1 Carrier, Service, ShippingZone,
/// and CarrierRateAgreement endpoints.
/// Enforces authenticated user type, authoritative DB role/permission/facility/client assignments,
/// active ClientFacilityAccess, X-Tenant-Id / X-Facility-Id header consistency, and resource isolation.
/// </summary>
public sealed class CarrierMasterAuthorization
{
    private static readonly string[] ReadPermissions =
    [
        Permissions.Dispatch.View,
        Permissions.Billing.View,
        Permissions.Billing.ManageRates
    ];

    private static readonly string[] WritePermissions =
    [
        Permissions.Dispatch.ManageRuns,
        Permissions.Billing.ManageRates,
        Permissions.Global.ComplianceManage
    ];

    private readonly IApplicationDbContext _db;
    private readonly ICurrentUserContext _currentUser;

    public CarrierMasterAuthorization(IApplicationDbContext db, ICurrentUserContext currentUser)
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

    public sealed record AuthorizedCarrierScope(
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
            throw new UnauthorizedException("Authentication is required for carrier, zone, and rate agreement operations.");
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
            throw new ForbiddenException("Driver accounts are forbidden from accessing carrier, zone, or rate master endpoints.");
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

    public async Task<AuthorizedCarrierScope> AuthorizeReadAsync(
        Guid? requestedClientId,
        Guid? requestedFacilityId,
        CancellationToken cancellationToken)
    {
        RejectEmptyGuid(requestedClientId, nameof(requestedClientId));
        RejectEmptyGuid(requestedFacilityId, nameof(requestedFacilityId));

        var caller = await VerifyAuthenticatedCallerAsync(cancellationToken);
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
                throw new ForbiddenException("Client accounts cannot access another client's carrier or rate records.");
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

            return new AuthorizedCarrierScope(
                caller,
                caller.AssignedClientId.Value,
                effectiveClientFacility,
                new HashSet<Guid>(),
                activeFacilityIds);
        }

        // Staff path
        Guid? effectiveClientId = requestedClientId
            ?? (_currentUser.RequestedTenantId is { } ht && ht != Guid.Empty ? ht : null);

        if (caller.IsSuperAdmin)
        {
            Guid? superAdminFacility = requestedFacilityId
                ?? (_currentUser.RequestedFacilityId is { } shf && shf != Guid.Empty ? shf : null);

            return new AuthorizedCarrierScope(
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

        return new AuthorizedCarrierScope(
            caller,
            effectiveClientId,
            caller.AssignedFacilityId.Value,
            allowedClients,
            new HashSet<Guid>());
    }

    public async Task<AuthorizedCarrierScope> AuthorizeWriteAsync(
        Guid? targetClientId,
        Guid? targetFacilityId,
        CancellationToken cancellationToken)
    {
        RejectEmptyGuid(targetClientId, nameof(targetClientId));
        RejectEmptyGuid(targetFacilityId, nameof(targetFacilityId));

        var caller = await VerifyAuthenticatedCallerAsync(cancellationToken);

        if (caller.UserType == UserType.Client)
        {
            throw new ForbiddenException("Client accounts are not permitted to mutate carrier, zone, or rate agreement masters.");
        }

        EnsureHeaderConsistency(targetClientId, targetFacilityId);
        EnsureHasAnyPermission(caller, WritePermissions);

        if (caller.IsSuperAdmin)
        {
            return new AuthorizedCarrierScope(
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

        if (!targetFacilityId.HasValue || targetFacilityId.Value == Guid.Empty)
        {
            throw new ForbiddenException(
                "Facility-scoped Staff cannot create or modify global, country-level, or client-wide carrier, zone, or rate agreement masters.");
        }

        if (targetFacilityId.Value != caller.AssignedFacilityId.Value)
        {
            throw new ForbiddenException(
                $"Staff user is not authorized to mutate records for facility '{targetFacilityId.Value}' outside assigned facility '{caller.AssignedFacilityId.Value}'.");
        }

        await EnsureFacilityActiveAsync(caller.AssignedFacilityId.Value, cancellationToken);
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
                $"Staff user is not authorized to mutate carrier/rate records for client '{targetClientId.Value}' without active ClientFacilityAccess in facility '{caller.AssignedFacilityId.Value}'.");
        }

        return new AuthorizedCarrierScope(
            caller,
            targetClientId,
            caller.AssignedFacilityId.Value,
            activeClients,
            new HashSet<Guid>());
    }

    public bool CanReadScopedRecord(AuthorizedCarrierScope scope, Guid? recordFacilityId, Guid? recordClientId)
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

        // Facility-scoped Staff
        if (recordFacilityId.HasValue && recordFacilityId.Value != scope.ScopedFacilityId)
            return false;

        if (recordClientId.HasValue && !scope.AllowedClientIdsForStaffFacility.Contains(recordClientId.Value))
            return false;

        if (scope.ScopedClientId.HasValue && recordClientId.HasValue && recordClientId.Value != scope.ScopedClientId.Value)
            return false;

        return true;
    }

    public void EnsureCanReadScopedRecord(
        AuthorizedCarrierScope scope,
        Guid? recordFacilityId,
        Guid? recordClientId,
        string resourceName)
    {
        if (!CanReadScopedRecord(scope, recordFacilityId, recordClientId))
        {
            throw new ForbiddenException($"Caller is not authorized to access {resourceName} outside their assigned scope.");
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

    public async Task<IReadOnlyList<ShippingZoneDto>> FilterAuthorizedZonesAsync(
        AuthorizedCarrierScope scope,
        IReadOnlyList<ShippingZoneDto> zones,
        CancellationToken cancellationToken)
    {
        var parentCarrierIds = zones
            .Where(z => z.CarrierMasterId.HasValue)
            .Select(z => z.CarrierMasterId!.Value)
            .Distinct()
            .ToList();

        var parentCarriers = parentCarrierIds.Count == 0
            ? new Dictionary<Guid, (Guid? FacilityId, Guid? ClientId)>()
            : (await _db.CarrierMasters
                .AsNoTracking()
                .Where(c => parentCarrierIds.Contains(c.Id) && !c.IsDeleted)
                .Select(c => new { c.Id, c.FacilityId, c.ClientId })
                .ToListAsync(cancellationToken))
                .ToDictionary(c => c.Id, c => (c.FacilityId, c.ClientId));

        var result = new List<ShippingZoneDto>(zones.Count);
        foreach (var z in zones)
        {
            if (!CanReadScopedRecord(scope, z.OriginFacilityId, null))
                continue;

            if (z.CarrierMasterId.HasValue)
            {
                if (!parentCarriers.TryGetValue(z.CarrierMasterId.Value, out var parent))
                    continue; // Fail closed on inaccessible or deleted parent CarrierMaster

                if (!CanReadScopedRecord(scope, parent.FacilityId, parent.ClientId))
                    continue;
            }

            result.Add(z);
        }

        return result;
    }

    public async Task EnsureCanReadZoneAsync(
        AuthorizedCarrierScope scope,
        ShippingZoneDto zone,
        CancellationToken cancellationToken)
    {
        EnsureCanReadScopedRecord(scope, zone.OriginFacilityId, null, "ShippingZone");
        if (zone.CarrierMasterId.HasValue)
        {
            var parent = await _db.CarrierMasters
                .AsNoTracking()
                .Where(c => c.Id == zone.CarrierMasterId.Value && !c.IsDeleted)
                .Select(c => new { c.FacilityId, c.ClientId })
                .FirstOrDefaultAsync(cancellationToken);

            if (parent == null)
            {
                throw new ForbiddenException("ShippingZone references an inaccessible or deleted CarrierMaster.");
            }

            EnsureCanReadScopedRecord(scope, parent.FacilityId, parent.ClientId, "CarrierMaster");
        }
    }

    public async Task EnsureCanResolveZoneAsync(
        AuthorizedCarrierScope scope,
        Guid? requestedCarrierMasterId,
        ResolvedShippingZoneResult? resolved,
        CancellationToken cancellationToken)
    {
        if (requestedCarrierMasterId.HasValue)
        {
            var parent = await _db.CarrierMasters
                .AsNoTracking()
                .Where(c => c.Id == requestedCarrierMasterId.Value && !c.IsDeleted)
                .Select(c => new { c.FacilityId, c.ClientId })
                .FirstOrDefaultAsync(cancellationToken);

            if (parent == null)
            {
                throw new ForbiddenException("Requested CarrierMaster is inaccessible or does not exist.");
            }

            EnsureCanReadScopedRecord(scope, parent.FacilityId, parent.ClientId, "CarrierMaster");
        }

        if (resolved != null)
        {
            var zone = await _db.ShippingZones
                .AsNoTracking()
                .Where(z => z.Id == resolved.ZoneId && !z.IsDeleted)
                .Select(z => new { z.OriginFacilityId, z.CarrierMasterId })
                .FirstOrDefaultAsync(cancellationToken);

            if (zone == null)
            {
                throw new ForbiddenException("Resolved ShippingZone is inaccessible or does not exist.");
            }

            EnsureCanReadScopedRecord(scope, zone.OriginFacilityId, null, "ShippingZone");
            if (zone.CarrierMasterId.HasValue)
            {
                var parent = await _db.CarrierMasters
                    .AsNoTracking()
                    .Where(c => c.Id == zone.CarrierMasterId.Value && !c.IsDeleted)
                    .Select(c => new { c.FacilityId, c.ClientId })
                    .FirstOrDefaultAsync(cancellationToken);

                if (parent == null)
                {
                    throw new ForbiddenException("Resolved ShippingZone references an inaccessible or deleted CarrierMaster.");
                }

                EnsureCanReadScopedRecord(scope, parent.FacilityId, parent.ClientId, "CarrierMaster");
            }
        }
    }

    public async Task AuthorizeRateAgreementWriteReferencesAsync(
        CreateCarrierRateAgreementRequest request,
        CancellationToken cancellationToken)
    {
        RejectEmptyGuid(request.CarrierMasterId, nameof(request.CarrierMasterId));
        RejectEmptyGuid(request.CarrierServiceId, nameof(request.CarrierServiceId));
        RejectEmptyGuid(request.ShippingZoneId, nameof(request.ShippingZoneId));

        await AuthorizeWriteAsync(request.ClientId, request.FacilityId, cancellationToken);

        Guid? resolvedCarrierId = request.CarrierMasterId;

        if (request.CarrierMasterId.HasValue)
        {
            var carrier = await _db.CarrierMasters
                .AsNoTracking()
                .Where(c => c.Id == request.CarrierMasterId.Value && !c.IsDeleted)
                .Select(c => new { c.Id, c.FacilityId, c.ClientId })
                .FirstOrDefaultAsync(cancellationToken)
                ?? throw new EntityNotFoundException(nameof(CarrierMaster), request.CarrierMasterId.Value);

            await AuthorizeWriteAsync(carrier.ClientId, carrier.FacilityId, cancellationToken);
        }

        if (request.CarrierServiceId.HasValue)
        {
            var svc = await _db.CarrierServices
                .AsNoTracking()
                .Where(s => s.Id == request.CarrierServiceId.Value && !s.IsDeleted)
                .Select(s => new
                {
                    s.Id,
                    s.CarrierMasterId,
                    ParentDeleted = s.CarrierMaster.IsDeleted,
                    s.CarrierMaster.FacilityId,
                    s.CarrierMaster.ClientId
                })
                .FirstOrDefaultAsync(cancellationToken)
                ?? throw new EntityNotFoundException(nameof(CarrierService), request.CarrierServiceId.Value);

            if (svc.ParentDeleted)
            {
                throw new ForbiddenException("CarrierService references a deleted CarrierMaster.");
            }

            await AuthorizeWriteAsync(svc.ClientId, svc.FacilityId, cancellationToken);

            if (resolvedCarrierId.HasValue && resolvedCarrierId.Value != svc.CarrierMasterId)
            {
                throw new ValidationException(nameof(request.CarrierServiceId),
                    $"CarrierService '{request.CarrierServiceId.Value}' does not belong to CarrierMaster '{resolvedCarrierId.Value}'.");
            }

            resolvedCarrierId ??= svc.CarrierMasterId;
        }

        if (request.ShippingZoneId.HasValue)
        {
            var zone = await _db.ShippingZones
                .AsNoTracking()
                .Where(z => z.Id == request.ShippingZoneId.Value && !z.IsDeleted)
                .Select(z => new { z.Id, z.OriginFacilityId, z.CarrierMasterId })
                .FirstOrDefaultAsync(cancellationToken)
                ?? throw new EntityNotFoundException(nameof(ShippingZone), request.ShippingZoneId.Value);

            await AuthorizeWriteAsync(null, zone.OriginFacilityId, cancellationToken);

            if (zone.CarrierMasterId.HasValue)
            {
                var zoneParent = await _db.CarrierMasters
                    .AsNoTracking()
                    .Where(c => c.Id == zone.CarrierMasterId.Value && !c.IsDeleted)
                    .Select(c => new { c.Id, c.FacilityId, c.ClientId })
                    .FirstOrDefaultAsync(cancellationToken);

                if (zoneParent == null)
                {
                    throw new ForbiddenException("ShippingZone references an inaccessible or deleted CarrierMaster.");
                }

                await AuthorizeWriteAsync(zoneParent.ClientId, zoneParent.FacilityId, cancellationToken);

                if (resolvedCarrierId.HasValue && resolvedCarrierId.Value != zoneParent.Id)
                {
                    throw new ValidationException(nameof(request.ShippingZoneId),
                        $"ShippingZone '{request.ShippingZoneId.Value}' belongs to CarrierMaster '{zoneParent.Id}', which conflicts with '{resolvedCarrierId.Value}'.");
                }
            }
        }
    }

    public async Task EnsureCanAccessRateAgreementAsync(
        AuthorizedCarrierScope? readScope,
        CarrierRateAgreementDto agreement,
        bool isWrite,
        CancellationToken cancellationToken)
    {
        if (isWrite)
        {
            await AuthorizeWriteAsync(agreement.ClientId, agreement.FacilityId, cancellationToken);
        }
        else
        {
            EnsureCanReadScopedRecord(readScope!, agreement.FacilityId, agreement.ClientId, "CarrierRateAgreement");
        }

        if (agreement.CarrierMasterId.HasValue)
        {
            var parent = await _db.CarrierMasters
                .AsNoTracking()
                .Where(c => c.Id == agreement.CarrierMasterId.Value && !c.IsDeleted)
                .Select(c => new { c.FacilityId, c.ClientId })
                .FirstOrDefaultAsync(cancellationToken)
                ?? throw new ForbiddenException("CarrierRateAgreement references an inaccessible or deleted CarrierMaster.");

            if (isWrite)
                await AuthorizeWriteAsync(parent.ClientId, parent.FacilityId, cancellationToken);
            else
                EnsureCanReadScopedRecord(readScope!, parent.FacilityId, parent.ClientId, "CarrierMaster");
        }

        if (agreement.CarrierServiceId.HasValue)
        {
            var svc = await _db.CarrierServices
                .AsNoTracking()
                .Where(s => s.Id == agreement.CarrierServiceId.Value && !s.IsDeleted && !s.CarrierMaster.IsDeleted)
                .Select(s => new { s.CarrierMaster.FacilityId, s.CarrierMaster.ClientId })
                .FirstOrDefaultAsync(cancellationToken)
                ?? throw new ForbiddenException("CarrierRateAgreement references an inaccessible or deleted CarrierService.");

            if (isWrite)
                await AuthorizeWriteAsync(svc.ClientId, svc.FacilityId, cancellationToken);
            else
                EnsureCanReadScopedRecord(readScope!, svc.FacilityId, svc.ClientId, "CarrierService");
        }

        if (agreement.ShippingZoneId.HasValue)
        {
            var zone = await _db.ShippingZones
                .AsNoTracking()
                .Where(z => z.Id == agreement.ShippingZoneId.Value && !z.IsDeleted)
                .Select(z => new { z.OriginFacilityId, z.CarrierMasterId })
                .FirstOrDefaultAsync(cancellationToken)
                ?? throw new ForbiddenException("CarrierRateAgreement references an inaccessible or deleted ShippingZone.");

            if (isWrite)
                await AuthorizeWriteAsync(null, zone.OriginFacilityId, cancellationToken);
            else
                EnsureCanReadScopedRecord(readScope!, zone.OriginFacilityId, null, "ShippingZone");

            if (zone.CarrierMasterId.HasValue)
            {
                var zoneParent = await _db.CarrierMasters
                    .AsNoTracking()
                    .Where(c => c.Id == zone.CarrierMasterId.Value && !c.IsDeleted)
                    .Select(c => new { c.FacilityId, c.ClientId })
                    .FirstOrDefaultAsync(cancellationToken)
                    ?? throw new ForbiddenException("ShippingZone references an inaccessible or deleted CarrierMaster.");

                if (isWrite)
                    await AuthorizeWriteAsync(zoneParent.ClientId, zoneParent.FacilityId, cancellationToken);
                else
                    EnsureCanReadScopedRecord(readScope!, zoneParent.FacilityId, zoneParent.ClientId, "CarrierMaster");
            }
        }
    }

    public async Task<IReadOnlyList<CarrierRateAgreementDto>> FilterAuthorizedAgreementsAsync(
        AuthorizedCarrierScope scope,
        IReadOnlyList<CarrierRateAgreementDto> agreements,
        CancellationToken cancellationToken)
    {
        var carrierIds = agreements.Where(a => a.CarrierMasterId.HasValue).Select(a => a.CarrierMasterId!.Value).Distinct().ToList();
        var serviceIds = agreements.Where(a => a.CarrierServiceId.HasValue).Select(a => a.CarrierServiceId!.Value).Distinct().ToList();
        var zoneIds = agreements.Where(a => a.ShippingZoneId.HasValue).Select(a => a.ShippingZoneId!.Value).Distinct().ToList();

        var serviceParents = serviceIds.Count == 0
            ? new Dictionary<Guid, (Guid? FacilityId, Guid? ClientId)>()
            : (await _db.CarrierServices
                .AsNoTracking()
                .Where(s => serviceIds.Contains(s.Id) && !s.IsDeleted && !s.CarrierMaster.IsDeleted)
                .Select(s => new { s.Id, s.CarrierMaster.FacilityId, s.CarrierMaster.ClientId })
                .ToListAsync(cancellationToken))
                .ToDictionary(s => s.Id, s => (s.FacilityId, s.ClientId));

        var zones = zoneIds.Count == 0
            ? new Dictionary<Guid, (Guid? OriginFacilityId, Guid? CarrierMasterId)>()
            : (await _db.ShippingZones
                .AsNoTracking()
                .Where(z => zoneIds.Contains(z.Id) && !z.IsDeleted)
                .Select(z => new { z.Id, z.OriginFacilityId, z.CarrierMasterId })
                .ToListAsync(cancellationToken))
                .ToDictionary(z => z.Id, z => (z.OriginFacilityId, z.CarrierMasterId));

        foreach (var z in zones.Values)
        {
            if (z.CarrierMasterId.HasValue && !carrierIds.Contains(z.CarrierMasterId.Value))
                carrierIds.Add(z.CarrierMasterId.Value);
        }

        var carriers = carrierIds.Count == 0
            ? new Dictionary<Guid, (Guid? FacilityId, Guid? ClientId)>()
            : (await _db.CarrierMasters
                .AsNoTracking()
                .Where(c => carrierIds.Contains(c.Id) && !c.IsDeleted)
                .Select(c => new { c.Id, c.FacilityId, c.ClientId })
                .ToListAsync(cancellationToken))
                .ToDictionary(c => c.Id, c => (c.FacilityId, c.ClientId));

        var result = new List<CarrierRateAgreementDto>(agreements.Count);
        foreach (var a in agreements)
        {
            if (!CanReadScopedRecord(scope, a.FacilityId, a.ClientId))
                continue;

            if (a.CarrierMasterId.HasValue)
            {
                if (!carriers.TryGetValue(a.CarrierMasterId.Value, out var cp) || !CanReadScopedRecord(scope, cp.FacilityId, cp.ClientId))
                    continue;
            }

            if (a.CarrierServiceId.HasValue)
            {
                if (!serviceParents.TryGetValue(a.CarrierServiceId.Value, out var sp) || !CanReadScopedRecord(scope, sp.FacilityId, sp.ClientId))
                    continue;
            }

            if (a.ShippingZoneId.HasValue)
            {
                if (!zones.TryGetValue(a.ShippingZoneId.Value, out var zp) || !CanReadScopedRecord(scope, zp.OriginFacilityId, null))
                    continue;

                if (zp.CarrierMasterId.HasValue)
                {
                    if (!carriers.TryGetValue(zp.CarrierMasterId.Value, out var zcp) || !CanReadScopedRecord(scope, zcp.FacilityId, zcp.ClientId))
                        continue;
                }
            }

            result.Add(a);
        }

        return result;
    }
}
