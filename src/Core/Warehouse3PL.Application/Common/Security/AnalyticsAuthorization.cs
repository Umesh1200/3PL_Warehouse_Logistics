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

    private static Guid? ParseStrictHeaderGuid(string? rawHeader, Guid? parsedHeader, string headerName)
    {
        if (rawHeader != null)
        {
            if (string.IsNullOrWhiteSpace(rawHeader) || !Guid.TryParse(rawHeader.Trim(), out var parsed) || parsed == Guid.Empty)
            {
                throw new ForbiddenException($"Invalid or empty scope header '{headerName}'.");
            }
            return parsed;
        }

        if (parsedHeader.HasValue)
        {
            if (parsedHeader.Value == Guid.Empty)
            {
                throw new ForbiddenException($"Invalid empty scope header '{headerName}'.");
            }
            return parsedHeader.Value;
        }

        return null;
    }

    public (Guid? EffectiveFacilityId, Guid? EffectiveClientId) ReconcileScopeHeaders(Guid? facilityId, Guid? clientId)
    {
        if (facilityId.HasValue && facilityId.Value == Guid.Empty)
            throw new ForbiddenException("Invalid empty FacilityId scope.");
        if (clientId.HasValue && clientId.Value == Guid.Empty)
            throw new ForbiddenException("Invalid empty ClientId scope.");

        var headerFacility = ParseStrictHeaderGuid(_currentUser.RawRequestedFacilityIdHeader, _currentUser.RequestedFacilityId, "X-Facility-Id");
        var headerTenant = ParseStrictHeaderGuid(_currentUser.RawRequestedTenantIdHeader, _currentUser.RequestedTenantId, "X-Tenant-Id");
        var headerClient = ParseStrictHeaderGuid(_currentUser.RawRequestedClientIdHeader, _currentUser.RequestedClientId, "X-Client-Id");

        // Reject conflicting X-Tenant-Id and X-Client-Id headers even when request omits explicit ClientId
        if (headerTenant.HasValue && headerClient.HasValue && headerTenant.Value != headerClient.Value)
        {
            throw new ForbiddenException(
                $"Conflicting tenant/client headers: X-Tenant-Id '{headerTenant.Value}' does not match X-Client-Id '{headerClient.Value}'.");
        }

        if (headerFacility.HasValue && facilityId.HasValue && headerFacility.Value != facilityId.Value)
        {
            throw new ForbiddenException(
                $"Conflicting facility scope: X-Facility-Id header '{headerFacility.Value}' does not match request facility '{facilityId.Value}'.");
        }

        if (headerTenant.HasValue && clientId.HasValue && headerTenant.Value != clientId.Value)
        {
            throw new ForbiddenException(
                $"Conflicting tenant scope: X-Tenant-Id header '{headerTenant.Value}' does not match request client '{clientId.Value}'.");
        }

        if (headerClient.HasValue && clientId.HasValue && headerClient.Value != clientId.Value)
        {
            throw new ForbiddenException(
                $"Conflicting client scope: X-Client-Id header '{headerClient.Value}' does not match request client '{clientId.Value}'.");
        }

        var effectiveFacility = facilityId ?? headerFacility;
        var effectiveClient = clientId ?? headerTenant ?? headerClient;
        return (effectiveFacility, effectiveClient);
    }

    public void EnsureHeaderConsistency(Guid? facilityId, Guid? clientId)
    {
        _ = ReconcileScopeHeaders(facilityId, clientId);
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
        var nowUtc = DateTime.UtcNow;
        var facilities = await _db.ClientFacilityAccesses
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(a => a.ClientId == clientId &&
                        a.Status == FacilityAccessStatus.Active &&
                        !a.RevokedAtUtc.HasValue &&
                        a.EffectiveDate <= nowUtc &&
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
        var nowUtc = DateTime.UtcNow;
        var hasActive = await _db.ClientFacilityAccesses
            .IgnoreQueryFilters()
            .AsNoTracking()
            .AnyAsync(a => a.ClientId == clientId &&
                           a.FacilityId == facilityId &&
                           a.Status == FacilityAccessStatus.Active &&
                           !a.RevokedAtUtc.HasValue &&
                           a.EffectiveDate <= nowUtc &&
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
        var (requestedFacility, requestedClient) = ReconcileScopeHeaders(facilityId, clientId);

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
            IReadOnlyList<Guid>? networkClientFacilities = null;
            if (requestedClient.HasValue && requestedFacility.HasValue)
            {
                await EnsureActiveClientFacilityLinkAsync(requestedClient.Value, requestedFacility.Value, ct);
            }
            else if (requestedClient.HasValue && !requestedFacility.HasValue)
            {
                // P757-F01-R02: Confine network-scope client analytics strictly to the client's active non-future facilities.
                var activeClientFacs = await GetActiveClientFacilitiesAsync(requestedClient.Value, null, ct);
                if (activeClientFacs.Count == 0)
                {
                    throw new ForbiddenException(
                        $"Client '{requestedClient.Value}' has no active authorized facility access.");
                }
                networkClientFacilities = activeClientFacs;
            }
            return new AuthorizedAnalyticsScope(
                caller.UserId, caller.UserType, false, requestedFacility, requestedClient, networkClientFacilities, true, caller.Permissions);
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
        var (requestedFacility, requestedClient) = ReconcileScopeHeaders(facilityId, clientId);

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
            var (reqFac, _) = ReconcileScopeHeaders(null, null);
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

    public async Task ValidateZoneOwnershipAsync(
        Guid? zoneId,
        Guid? effectiveFacilityId,
        CancellationToken ct = default)
    {
        if (!zoneId.HasValue)
            return;

        if (zoneId.Value == Guid.Empty)
            throw new ForbiddenException("Invalid empty ZoneId scope.");

        if (!effectiveFacilityId.HasValue || effectiveFacilityId.Value == Guid.Empty)
        {
            throw new ForbiddenException(
                "Zone-specific analytics configuration cannot use global (null) facility scope.");
        }

        var zone = await _db.WarehouseZones
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(z => z.Id == zoneId.Value && !z.IsDeleted)
            .Select(z => new { z.Id, z.FacilityId, z.IsActive })
            .FirstOrDefaultAsync(ct);

        if (zone == null)
        {
            throw new EntityNotFoundException("WarehouseZone", zoneId.Value);
        }

        if (!zone.IsActive)
        {
            throw new ForbiddenException($"WarehouseZone '{zoneId.Value}' is inactive.");
        }

        if (zone.FacilityId != effectiveFacilityId.Value)
        {
            throw new ForbiddenException(
                $"WarehouseZone '{zoneId.Value}' does not belong to authorized facility '{effectiveFacilityId.Value}'.");
        }
    }

    public async Task ValidateAbcPolicyScopeAsync(
        Guid? policyId,
        Guid effectiveFacilityId,
        Guid? effectiveClientId,
        CancellationToken ct = default)
    {
        if (!policyId.HasValue)
            return;

        if (policyId.Value == Guid.Empty)
            throw new ForbiddenException("Invalid empty PolicyId scope.");

        var policy = await _db.AbcClassificationPolicies
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(p => p.Id == policyId.Value)
            .Select(p => new { p.Id, p.FacilityId, p.ClientId, p.IsActive })
            .FirstOrDefaultAsync(ct);

        if (policy == null)
            throw new EntityNotFoundException("AbcClassificationPolicy", policyId.Value);

        if (!policy.IsActive)
            throw new ForbiddenException($"AbcClassificationPolicy '{policyId.Value}' is inactive.");

        if (policy.FacilityId.HasValue && policy.FacilityId.Value != effectiveFacilityId)
        {
            throw new ForbiddenException(
                $"AbcClassificationPolicy '{policyId.Value}' belongs to a different facility.");
        }

        if (policy.ClientId.HasValue)
        {
            if (!effectiveClientId.HasValue)
            {
                throw new ForbiddenException(
                    $"Client-specific AbcClassificationPolicy '{policyId.Value}' cannot be applied to a facility-wide (null-client) ABC calculation.");
            }

            if (policy.ClientId.Value != effectiveClientId.Value)
            {
                throw new ForbiddenException(
                    $"AbcClassificationPolicy '{policyId.Value}' belongs to a different client.");
            }
        }
    }

    public const string HttpIngestedReferencePrefix = "EXT-HTTP:";

    /// <summary>
    /// Validates and normalizes an externally supplied HTTP movement-event ReferenceNumber.
    /// Non-empty HTTP references are explicitly namespaced with <see cref="HttpIngestedReferencePrefix"/>
    /// so externally supplied values cannot be misrepresented as verified internal operational evidence
    /// or collide with internal operational demand-deduplication references.
    /// </summary>
    public static string NormalizeHttpMovementReferenceNumber(string? referenceNumber)
    {
        if (string.IsNullOrEmpty(referenceNumber))
            return string.Empty;

        if (string.IsNullOrWhiteSpace(referenceNumber))
            throw new ValidationException(nameof(referenceNumber), "ReferenceNumber cannot be blank whitespace when supplied.");

        var trimmed = referenceNumber.Trim();
        if (trimmed.Any(char.IsControl))
            throw new ValidationException(nameof(referenceNumber), "ReferenceNumber cannot contain control characters.");

        if (trimmed.StartsWith(HttpIngestedReferencePrefix, StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[HttpIngestedReferencePrefix.Length..].Trim();
            if (string.IsNullOrWhiteSpace(trimmed))
                throw new ValidationException(nameof(referenceNumber), "ReferenceNumber cannot be empty after provenance prefix.");
        }

        var normalized = $"{HttpIngestedReferencePrefix}{trimmed}";
        if (normalized.Length > 100)
        {
            throw new ValidationException(
                nameof(referenceNumber),
                $"ReferenceNumber exceeds the maximum supported length of {100 - HttpIngestedReferencePrefix.Length} characters.");
        }

        return normalized;
    }

    public async Task<string> ValidateMovementEventResourcesAsync(
        Warehouse3PL.Application.Common.Models.ProcessInventoryMovementEventRequest request,
        CancellationToken ct = default)
    {
        if (request == null)
            throw new ValidationException("request", "Movement event request is required.");

        if (request.EventId == Guid.Empty)
            throw new ForbiddenException("EventId must be a non-empty UUID.");
        if (request.FacilityId == Guid.Empty)
            throw new ForbiddenException("FacilityId must be a non-empty UUID.");
        if (request.ClientId == Guid.Empty)
            throw new ForbiddenException("ClientId must be a non-empty UUID.");
        if (request.ItemId == Guid.Empty)
            throw new ForbiddenException("ItemId must be a non-empty UUID.");

        if (request.Quantity <= 0m)
            throw new ValidationException(nameof(request.Quantity), "Movement event quantity must be positive.");

        if (request.UnitCost < 0m)
            throw new ValidationException(nameof(request.UnitCost), "Movement event unit cost cannot be negative.");

        // P751B-F01-R01-T01: Validate explicitly supplied HTTP movement currency against ISO 4217
        // and authoritative active CurrencyMaster reference configuration.
        // External HTTP currency remains externally declared provenance (paired with EXT-HTTP: reference).
        if (!string.IsNullOrWhiteSpace(request.UnitCostCurrencyCode))
        {
            if (request.UnitCost <= 0m)
            {
                throw new ValidationException(
                    nameof(request.UnitCostCurrencyCode),
                    "UnitCostCurrencyCode requires a positive UnitCost.");
            }

            var normCurrency = request.UnitCostCurrencyCode.Trim().ToUpperInvariant();
            try
            {
                Warehouse3PL.Domain.ValueObjects.Iso4217Currencies.Validate(normCurrency, nameof(request.UnitCostCurrencyCode));
            }
            catch (ArgumentException ex)
            {
                throw new ValidationException(nameof(request.UnitCostCurrencyCode), ex.Message);
            }

            bool hasCurrencyCatalog = await _db.Currencies.AsNoTracking().AnyAsync(ct);
            if (hasCurrencyCatalog)
            {
                bool isActiveCurrency = await _db.Currencies
                    .AsNoTracking()
                    .AnyAsync(c => c.CurrencyCode == normCurrency && c.IsActive, ct);
                if (!isActiveCurrency)
                {
                    throw new ValidationException(
                        nameof(request.UnitCostCurrencyCode),
                        $"Currency code '{normCurrency}' is not an active configured currency in the platform currency reference catalog.");
                }
            }
        }

        if (!Enum.IsDefined(typeof(InventoryMovementEventType), request.EventType))
            throw new ValidationException(nameof(request.EventType), "Invalid inventory movement event type.");

        var normalizedReference = NormalizeHttpMovementReferenceNumber(request.ReferenceNumber);

        // Enforce exact alignment with InventoryMovementEventTypeExtensions.IsQualifyingDemand()
        // and InventoryMovementEventLog.Create (only OutboundPick and ShipmentDispatch are qualifying demand).
        if (request.IsCanonicalDemand == true && !request.EventType.IsQualifyingDemand())
        {
            throw new ValidationException(
                nameof(request.IsCanonicalDemand),
                $"EventType '{request.EventType}' is not qualifying customer demand and cannot be flagged as canonical outbound demand.");
        }

        var facility = await _db.Facilities
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(f => f.Id == request.FacilityId && !f.IsDeleted)
            .Select(f => new { f.Id, f.IsActive })
            .FirstOrDefaultAsync(ct);
        if (facility == null)
            throw new EntityNotFoundException("Facility", request.FacilityId);
        if (!facility.IsActive)
            throw new ForbiddenException($"Facility '{request.FacilityId}' is inactive.");

        // Enforce active Client + active non-revoked ClientFacilityAccess independently of caller privilege (including SuperAdmin).
        await EnsureActiveClientFacilityLinkAsync(request.ClientId, request.FacilityId, ct);

        var item = await _db.Items
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(i => i.Id == request.ItemId && !i.IsDeleted)
            .Select(i => new { i.Id, i.ClientId, i.Sku })
            .FirstOrDefaultAsync(ct);
        if (item == null)
            throw new EntityNotFoundException("Item", request.ItemId);
        if (item.ClientId != request.ClientId)
            throw new ForbiddenException($"Item '{request.ItemId}' does not belong to client '{request.ClientId}'.");

        if (string.IsNullOrWhiteSpace(request.Sku) ||
            !string.Equals(request.Sku.Trim(), item.Sku.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            throw new ForbiddenException(
                $"Supplied SKU '{request.Sku}' does not match authoritative SKU for item '{request.ItemId}'.");
        }

        if (request.ZoneId.HasValue)
        {
            await ValidateZoneOwnershipAsync(request.ZoneId, request.FacilityId, ct);
        }

        var srcZoneId = await ValidateOptionalLocationFacilityAsync(request.SourceLocationId, request.FacilityId, ct);
        var dstZoneId = await ValidateOptionalLocationFacilityAsync(request.DestinationLocationId, request.FacilityId, ct);

        if (request.ZoneId.HasValue)
        {
            if (srcZoneId.HasValue && dstZoneId.HasValue)
            {
                if (srcZoneId.Value != request.ZoneId.Value && dstZoneId.Value != request.ZoneId.Value)
                {
                    throw new ForbiddenException(
                        $"ZoneId '{request.ZoneId.Value}' does not match either source or destination location zone.");
                }
            }
            else if (srcZoneId.HasValue && srcZoneId.Value != request.ZoneId.Value)
            {
                throw new ForbiddenException(
                    $"ZoneId '{request.ZoneId.Value}' does not match source location zone '{srcZoneId.Value}'.");
            }
            else if (dstZoneId.HasValue && dstZoneId.Value != request.ZoneId.Value)
            {
                throw new ForbiddenException(
                    $"ZoneId '{request.ZoneId.Value}' does not match destination location zone '{dstZoneId.Value}'.");
            }
        }

        return normalizedReference;
    }

    private async Task<Guid?> ValidateOptionalLocationFacilityAsync(Guid? locationId, Guid facilityId, CancellationToken ct)
    {
        if (!locationId.HasValue)
            return null;

        if (locationId.Value == Guid.Empty)
            throw new ForbiddenException("LocationId must be a non-empty UUID when supplied.");

        var loc = await _db.Locations
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(l => l.Id == locationId.Value && !l.IsDeleted)
            .Select(l => new { l.Id, l.FacilityId, l.ZoneId })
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

        return loc.ZoneId;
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
