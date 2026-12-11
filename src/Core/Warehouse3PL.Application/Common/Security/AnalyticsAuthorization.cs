using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Application.Common.Security;

public sealed record AuthorizedAnalyticsScope(
    Guid UserId,
    UserType UserType,
    bool IsSuperAdmin,
    Guid? FacilityId,
    Guid? ClientId,
    IReadOnlyList<Guid>? AuthorizedFacilities,
    bool HasMultiFacilityRead,
    IReadOnlySet<string> Permissions);

/// <summary>
/// Phase 7.5.1A: Unified DB-authoritative authorization service for all 13 analytics controllers.
/// Reuses PartnerMasterAuthorization.VerifyAuthenticatedCallerAsync to enforce live DB user status,
/// roles, permissions, SuperAdmin backing, explicit Driver rejection, active ClientFacilityAccess,
/// header/route/query/body consistency, null-client confinement, and resource ownership.
/// </summary>
public sealed class AnalyticsAuthorization
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUserContext _currentUser;
    private readonly PartnerMasterAuthorization _partnerAuth;

    public AnalyticsAuthorization(
        IApplicationDbContext db,
        ICurrentUserContext currentUser,
        PartnerMasterAuthorization partnerAuth)
    {
        _db = db;
        _currentUser = currentUser;
        _partnerAuth = partnerAuth;
    }

    public async Task<PartnerMasterAuthorization.VerifiedCaller> VerifyCallerAsync(CancellationToken ct = default)
    {
        return await _partnerAuth.VerifyAuthenticatedCallerAsync(ct);
    }

    public static void EnsureAnyPermission(
        PartnerMasterAuthorization.VerifiedCaller caller,
        params string[] requiredPermissions)
    {
        if (caller.IsSuperAdmin) return;
        if (requiredPermissions.Length == 0) return;

        foreach (var perm in requiredPermissions)
        {
            if (caller.Permissions.Contains(perm))
                return;
        }

        throw new ForbiddenException(
            $"Caller does not hold any required analytics permission ({string.Join(", ", requiredPermissions)}).");
    }

    public void EnsureHeaderConsistency(Guid? facilityId, Guid? clientId)
    {
        var headerFacility = _currentUser.RequestedFacilityId;
        if (headerFacility.HasValue && headerFacility.Value != Guid.Empty &&
            facilityId.HasValue && facilityId.Value != Guid.Empty &&
            headerFacility.Value != facilityId.Value)
        {
            throw new ForbiddenException(
                $"Conflicting facility scope: X-Facility-Id header '{headerFacility.Value}' does not match request facility '{facilityId.Value}'.");
        }

        var headerTenant = _currentUser.RequestedTenantId;
        if (headerTenant.HasValue && headerTenant.Value != Guid.Empty &&
            clientId.HasValue && clientId.Value != Guid.Empty &&
            headerTenant.Value != clientId.Value)
        {
            throw new ForbiddenException(
                $"Conflicting tenant scope: X-Tenant-Id header '{headerTenant.Value}' does not match request client '{clientId.Value}'.");
        }

        var headerClient = _currentUser.RequestedClientId;
        if (headerClient.HasValue && headerClient.Value != Guid.Empty &&
            clientId.HasValue && clientId.Value != Guid.Empty &&
            headerClient.Value != clientId.Value)
        {
            throw new ForbiddenException(
                $"Conflicting client scope: X-Client-Id header '{headerClient.Value}' does not match request client '{clientId.Value}'.");
        }
    }

    private static bool HasMultiFacilityReadPermission(PartnerMasterAuthorization.VerifiedCaller caller)
    {
        return caller.IsSuperAdmin ||
               caller.Permissions.Contains(Permissions.Analytics.MultiFacilityView) ||
               caller.Permissions.Contains("Analytics:CrossFacility");
    }

    private async Task<List<Guid>> GetActiveClientFacilitiesAsync(
        Guid clientId,
        Guid? assignedFacilityId,
        CancellationToken ct)
    {
        var facilities = await _db.ClientFacilityAccesses
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(a => a.ClientId == clientId &&
                        a.Status == FacilityAccessStatus.Active &&
                        !a.RevokedAtUtc.HasValue &&
                        !a.Client.IsDeleted &&
                        a.Client.Status == ClientStatus.Active)
            .Select(a => a.FacilityId)
            .Distinct()
            .ToListAsync(ct);

        if (assignedFacilityId.HasValue && assignedFacilityId.Value != Guid.Empty)
        {
            facilities = facilities.Where(f => f == assignedFacilityId.Value).ToList();
        }

        return facilities;
    }

    private async Task EnsureActiveClientFacilityLinkAsync(Guid clientId, Guid facilityId, CancellationToken ct)
    {
        var hasActive = await _db.ClientFacilityAccesses
            .IgnoreQueryFilters()
            .AsNoTracking()
            .AnyAsync(a => a.ClientId == clientId &&
                           a.FacilityId == facilityId &&
                           a.Status == FacilityAccessStatus.Active &&
                           !a.RevokedAtUtc.HasValue &&
                           !a.Client.IsDeleted &&
                           a.Client.Status == ClientStatus.Active, ct);
        if (!hasActive)
        {
            throw new ForbiddenException(
                $"Client '{clientId}' does not have active authorized access to facility '{facilityId}'.");
        }
    }

    public async Task<AuthorizedAnalyticsScope> AuthorizeReadAsync(
        string[] requiredPermissions,
        Guid? facilityId,
        Guid? clientId,
        bool allowClient = true,
        bool allowNullFacilityForMultiFacility = true,
        bool allowMultiFacilityRead = true,
        CancellationToken ct = default)
    {
        if (facilityId.HasValue && facilityId.Value == Guid.Empty)
            throw new ForbiddenException("Invalid empty FacilityId scope.");
        if (clientId.HasValue && clientId.Value == Guid.Empty)
            throw new ForbiddenException("Invalid empty ClientId scope.");

        var caller = await VerifyCallerAsync(ct);
        EnsureAnyPermission(caller, requiredPermissions);
        EnsureHeaderConsistency(facilityId, clientId);

        var requestedFacility = facilityId ?? (_currentUser.RequestedFacilityId is Guid hf && hf != Guid.Empty ? hf : (Guid?)null);
        var requestedClient = clientId ?? (_currentUser.RequestedTenantId is Guid ht && ht != Guid.Empty ? ht : (Guid?)null);

        if (caller.IsSuperAdmin)
        {
            return new AuthorizedAnalyticsScope(
                caller.UserId, caller.UserType, true, requestedFacility, requestedClient, null, true, caller.Permissions);
        }

        if (caller.UserType == UserType.Client)
        {
            if (!allowClient)
            {
                throw new ForbiddenException("Client accounts are forbidden from accessing internal warehouse analytics.");
            }

            if (!caller.AssignedClientId.HasValue || caller.AssignedClientId.Value == Guid.Empty)
            {
                throw new ForbiddenException("Authenticated client identity is required.");
            }

            var tenantId = caller.AssignedClientId.Value;
            if (requestedClient.HasValue && requestedClient.Value != tenantId)
            {
                throw new ForbiddenException("Cross-client analytics access is forbidden.");
            }

            var headerClient = _currentUser.RequestedClientId;
            if (headerClient.HasValue && headerClient.Value != Guid.Empty && headerClient.Value != tenantId)
            {
                throw new ForbiddenException("Cross-client header scope is forbidden.");
            }

            var activeFacilities = await GetActiveClientFacilitiesAsync(tenantId, caller.AssignedFacilityId, ct);
            if (activeFacilities.Count == 0)
            {
                throw new ForbiddenException("Client has no active authorized facility access.");
            }

            if (requestedFacility.HasValue && !activeFacilities.Contains(requestedFacility.Value))
            {
                throw new ForbiddenException("Client does not have active access to the requested facility.");
            }

            var effectiveFacility = requestedFacility ?? (caller.AssignedFacilityId is Guid af && af != Guid.Empty ? af : (Guid?)null);
            return new AuthorizedAnalyticsScope(
                caller.UserId, caller.UserType, false, effectiveFacility, tenantId, activeFacilities, false, caller.Permissions);
        }

        if (caller.UserType != UserType.Staff)
        {
            throw new ForbiddenException("Caller user type is forbidden from analytics access.");
        }

        bool hasMultiFacility = allowMultiFacilityRead && HasMultiFacilityReadPermission(caller);
        if (hasMultiFacility)
        {
            if (!allowNullFacilityForMultiFacility && !requestedFacility.HasValue)
            {
                throw new ForbiddenException("A specific FacilityId is required for this analytics endpoint.");
            }
            return new AuthorizedAnalyticsScope(
                caller.UserId, caller.UserType, false, requestedFacility, requestedClient, null, true, caller.Permissions);
        }

        if (!caller.AssignedFacilityId.HasValue || caller.AssignedFacilityId.Value == Guid.Empty)
        {
            throw new ForbiddenException("Staff caller has no assigned facility and lacks multi-facility analytics permission.");
        }

        var staffFacility = caller.AssignedFacilityId.Value;
        if (requestedFacility.HasValue && requestedFacility.Value != staffFacility)
        {
            throw new ForbiddenException("Cross-facility analytics access is forbidden for facility-scoped Staff.");
        }

        if (requestedClient.HasValue)
        {
            await EnsureActiveClientFacilityLinkAsync(requestedClient.Value, staffFacility, ct);
        }

        return new AuthorizedAnalyticsScope(
            caller.UserId, caller.UserType, false, staffFacility, requestedClient, new[] { staffFacility }, false, caller.Permissions);
    }

    public async Task<AuthorizedAnalyticsScope> AuthorizeMutationAsync(
        string[] requiredPermissions,
        Guid? facilityId,
        Guid? clientId,
        bool allowClient = false,
        bool allowGlobalScope = false,
        CancellationToken ct = default)
    {
        if (facilityId.HasValue && facilityId.Value == Guid.Empty)
            throw new ForbiddenException("Invalid empty FacilityId scope.");
        if (clientId.HasValue && clientId.Value == Guid.Empty)
            throw new ForbiddenException("Invalid empty ClientId scope.");

        var caller = await VerifyCallerAsync(ct);
        EnsureAnyPermission(caller, requiredPermissions);
        EnsureHeaderConsistency(facilityId, clientId);

        var requestedFacility = facilityId ?? (_currentUser.RequestedFacilityId is Guid hf && hf != Guid.Empty ? hf : (Guid?)null);
        var requestedClient = clientId ?? (_currentUser.RequestedTenantId is Guid ht && ht != Guid.Empty ? ht : (Guid?)null);

        if (caller.IsSuperAdmin)
        {
            if (!allowGlobalScope && !requestedFacility.HasValue)
            {
                throw new ForbiddenException("A specific FacilityId is required for this analytics mutation.");
            }
            return new AuthorizedAnalyticsScope(
                caller.UserId, caller.UserType, true, requestedFacility, requestedClient, null, true, caller.Permissions);
        }

        if (caller.UserType == UserType.Client)
        {
            if (!allowClient)
            {
                throw new ForbiddenException("Client accounts are forbidden from mutating analytics configuration or triggers.");
            }
            if (!caller.AssignedClientId.HasValue || caller.AssignedClientId.Value == Guid.Empty)
            {
                throw new ForbiddenException("Authenticated client identity is required.");
            }
            var tenantId = caller.AssignedClientId.Value;
            if (requestedClient.HasValue && requestedClient.Value != tenantId)
            {
                throw new ForbiddenException("Cross-client analytics mutation is forbidden.");
            }
            if (!requestedFacility.HasValue)
            {
                throw new ForbiddenException("Client mutations must specify an authorized FacilityId.");
            }
            await EnsureActiveClientFacilityLinkAsync(tenantId, requestedFacility.Value, ct);
            return new AuthorizedAnalyticsScope(
                caller.UserId, caller.UserType, false, requestedFacility.Value, tenantId, new[] { requestedFacility.Value }, false, caller.Permissions);
        }

        if (caller.UserType != UserType.Staff)
        {
            throw new ForbiddenException("Caller user type is forbidden from analytics mutations.");
        }

        // MultiFacilityView NEVER authorizes foreign-facility mutations or global mutations!
        if (!caller.AssignedFacilityId.HasValue || caller.AssignedFacilityId.Value == Guid.Empty)
        {
            throw new ForbiddenException("Facility-scoped Staff must have an assigned facility to perform analytics mutations.");
        }

        var staffFacility = caller.AssignedFacilityId.Value;
        if (!requestedFacility.HasValue)
        {
            throw new ForbiddenException("Only SuperAdmin may perform global (null-facility) analytics mutations.");
        }
        if (requestedFacility.Value != staffFacility)
        {
            throw new ForbiddenException("Foreign-facility analytics mutations are forbidden (MultiFacilityView is read-only).");
        }

        if (requestedClient.HasValue)
        {
            await EnsureActiveClientFacilityLinkAsync(requestedClient.Value, staffFacility, ct);
        }

        return new AuthorizedAnalyticsScope(
            caller.UserId, caller.UserType, false, staffFacility, requestedClient, new[] { staffFacility }, false, caller.Permissions);
    }

    public async Task<AuthorizedAnalyticsScope> AuthorizeWorkforceWorkerReadAsync(
        Guid targetWorkerUserId,
        CancellationToken ct = default)
    {
        if (targetWorkerUserId == Guid.Empty)
            throw new ForbiddenException("Invalid empty worker UserId.");

        var caller = await VerifyCallerAsync(ct);
        if (caller.UserType != UserType.Staff)
        {
            throw new ForbiddenException("Only warehouse Staff may access workforce productivity records.");
        }

        bool hasWorkforceView = caller.IsSuperAdmin || caller.Permissions.Contains(Permissions.Analytics.WorkforceView);
        bool hasSelfView = caller.Permissions.Contains(Permissions.Analytics.WorkforceSelfView);

        if (!hasWorkforceView && !hasSelfView)
        {
            throw new ForbiddenException(
                $"Caller requires '{Permissions.Analytics.WorkforceView}' or '{Permissions.Analytics.WorkforceSelfView}'.");
        }

        if (!hasWorkforceView)
        {
            // Self-view ONLY: strictly confined to caller's own DB UserId and assigned facility
            if (targetWorkerUserId != caller.UserId)
            {
                throw new ForbiddenException(
                    "Workforce self-view permission only permits accessing your own productivity records.");
            }
            if (!caller.AssignedFacilityId.HasValue || caller.AssignedFacilityId.Value == Guid.Empty)
            {
                throw new ForbiddenException("Staff self-view requires an assigned facility.");
            }
            EnsureHeaderConsistency(caller.AssignedFacilityId.Value, null);
            return new AuthorizedAnalyticsScope(
                caller.UserId, caller.UserType, false, caller.AssignedFacilityId.Value, null,
                new[] { caller.AssignedFacilityId.Value }, false, caller.Permissions);
        }

        if (caller.IsSuperAdmin || HasMultiFacilityReadPermission(caller))
        {
            var reqFac = _currentUser.RequestedFacilityId is Guid hf && hf != Guid.Empty ? hf : (Guid?)null;
            return new AuthorizedAnalyticsScope(
                caller.UserId, caller.UserType, caller.IsSuperAdmin, reqFac, null, null, true, caller.Permissions);
        }

        if (!caller.AssignedFacilityId.HasValue || caller.AssignedFacilityId.Value == Guid.Empty)
        {
            throw new ForbiddenException("Facility-scoped Staff must have an assigned facility to view worker productivity.");
        }

        EnsureHeaderConsistency(caller.AssignedFacilityId.Value, null);

        var targetWorker = await _db.Users
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(u => u.Id == targetWorkerUserId && !u.IsDeleted)
            .Select(u => new { u.Id, u.AssignedFacilityId })
            .FirstOrDefaultAsync(ct);

        if (targetWorker != null && targetWorker.AssignedFacilityId.HasValue &&
            targetWorker.AssignedFacilityId.Value != caller.AssignedFacilityId.Value)
        {
            throw new ForbiddenException("Cross-facility worker productivity access is forbidden.");
        }

        return new AuthorizedAnalyticsScope(
            caller.UserId, caller.UserType, false, caller.AssignedFacilityId.Value, null,
            new[] { caller.AssignedFacilityId.Value }, false, caller.Permissions);
    }

    public async Task ValidateMovementEventResourcesAsync(
        Guid facilityId,
        Guid clientId,
        Guid itemId,
        Guid? sourceLocationId,
        Guid? destinationLocationId = null,
        CancellationToken ct = default)
    {
        var facExists = await _db.Facilities
            .IgnoreQueryFilters()
            .AsNoTracking()
            .AnyAsync(f => f.Id == facilityId && !f.IsDeleted, ct);
        if (!facExists)
        {
            throw new EntityNotFoundException("Facility", facilityId);
        }

        var item = await _db.Items
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(i => i.Id == itemId && !i.IsDeleted)
            .Select(i => new { i.Id, i.ClientId })
            .FirstOrDefaultAsync(ct);
        if (item == null)
        {
            throw new EntityNotFoundException("Item", itemId);
        }
        if (item.ClientId != clientId)
        {
            throw new ForbiddenException(
                $"Item '{itemId}' does not belong to client '{clientId}'.");
        }

        await ValidateOptionalLocationFacilityAsync(sourceLocationId, facilityId, ct);
        await ValidateOptionalLocationFacilityAsync(destinationLocationId, facilityId, ct);
    }

    private async Task ValidateOptionalLocationFacilityAsync(Guid? locationId, Guid facilityId, CancellationToken ct)
    {
        if (!locationId.HasValue || locationId.Value == Guid.Empty)
            return;

        var loc = await _db.Locations
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(l => l.Id == locationId.Value && !l.IsDeleted)
            .Select(l => new { l.Id, l.FacilityId })
            .FirstOrDefaultAsync(ct);
        if (loc == null)
        {
            throw new EntityNotFoundException("Location", locationId.Value);
        }
        if (loc.FacilityId != facilityId)
        {
            throw new ForbiddenException(
                $"Location '{locationId.Value}' does not belong to facility '{facilityId}'.");
        }
    }

    public async Task ValidateItemOwnershipForClientAsync(Guid itemId, Guid? authorizedClientId, CancellationToken ct = default)
    {
        if (!authorizedClientId.HasValue || authorizedClientId.Value == Guid.Empty)
            return;

        var item = await _db.Items
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(i => i.Id == itemId && !i.IsDeleted)
            .Select(i => new { i.Id, i.ClientId })
            .FirstOrDefaultAsync(ct);

        if (item != null && item.ClientId != authorizedClientId.Value)
        {
            throw new ForbiddenException($"Item '{itemId}' does not belong to the authorized client.");
        }
    }

    public async Task<AuthorizedAnalyticsScope> AuthorizeSlottingCompatibilityAsync(
        Guid skuId,
        Guid locationId,
        CancellationToken ct = default)
    {
        var requiredPerms = new[] { Permissions.Analytics.SlottingView };
        var caller = await VerifyCallerAsync(ct);
        EnsureAnyPermission(caller, requiredPerms);

        var loc = await _db.Locations
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(l => l.Id == locationId && !l.IsDeleted)
            .Select(l => new { l.Id, l.FacilityId })
            .FirstOrDefaultAsync(ct);

        if (loc == null)
        {
            if (!caller.IsSuperAdmin && caller.UserType != UserType.Staff)
                throw new ForbiddenException("Slotting compatibility access is forbidden.");
            throw new EntityNotFoundException("Location", locationId);
        }

        var item = await _db.Items
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(i => i.Id == skuId && !i.IsDeleted)
            .Select(i => new { i.Id, i.ClientId })
            .FirstOrDefaultAsync(ct);

        return await AuthorizeReadAsync(
            requiredPerms,
            loc.FacilityId,
            item?.ClientId,
            allowClient: false,
            allowNullFacilityForMultiFacility: false,
            allowMultiFacilityRead: true,
            ct: ct);
    }

    public async Task<AuthorizedAnalyticsScope> AuthorizeSlottingBatchAsync(
        Guid batchId,
        bool isMutation,
        CancellationToken ct = default)
    {
        var requiredPerms = isMutation
            ? new[] { Permissions.Analytics.SlottingManage }
            : new[] { Permissions.Analytics.SlottingView };

        var caller = await VerifyCallerAsync(ct);
        EnsureAnyPermission(caller, requiredPerms);

        var batch = await _db.SlottingRecommendationBatches
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(b => b.Id == batchId)
            .Select(b => new { b.Id, b.FacilityId, b.ClientId })
            .FirstOrDefaultAsync(ct);

        if (batch == null)
        {
            // Enforce caller baseline role/facility before 404 to prevent unauthorized existence probing
            if (!caller.IsSuperAdmin && caller.UserType != UserType.Staff)
                throw new ForbiddenException("Slotting batch access is forbidden.");
            throw new EntityNotFoundException("SlottingRecommendationBatch", batchId);
        }

        return isMutation
            ? await AuthorizeMutationAsync(requiredPerms, batch.FacilityId, batch.ClientId, allowClient: false, allowGlobalScope: false, ct: ct)
            : await AuthorizeReadAsync(requiredPerms, batch.FacilityId, batch.ClientId, allowClient: false, allowNullFacilityForMultiFacility: false, allowMultiFacilityRead: true, ct: ct);
    }

    public async Task<AuthorizedAnalyticsScope> AuthorizeSlottingRecommendationAsync(
        Guid recommendationId,
        CancellationToken ct = default)
    {
        var requiredPerms = new[] { Permissions.Analytics.SlottingView };
        var caller = await VerifyCallerAsync(ct);
        EnsureAnyPermission(caller, requiredPerms);

        var rec = await _db.SlottingRecommendations
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(r => r.Id == recommendationId)
            .Join(
                _db.SlottingRecommendationBatches.IgnoreQueryFilters().AsNoTracking(),
                r => r.BatchId,
                b => b.Id,
                (r, b) => new { r.Id, b.FacilityId, ClientId = (Guid?)r.ClientId })
            .FirstOrDefaultAsync(ct);

        if (rec == null)
        {
            if (!caller.IsSuperAdmin && caller.UserType != UserType.Staff)
                throw new ForbiddenException("Slotting recommendation access is forbidden.");
            throw new EntityNotFoundException("SlottingRecommendation", recommendationId);
        }

        return await AuthorizeReadAsync(requiredPerms, rec.FacilityId, rec.ClientId, allowClient: false, allowNullFacilityForMultiFacility: false, allowMultiFacilityRead: true, ct: ct);
    }
}
