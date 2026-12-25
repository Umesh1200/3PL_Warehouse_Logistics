using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Analytics;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Infrastructure.Services.Analytics;

/// <summary>
/// Phase 7.5.1A (P751A-F05/F06): Mandatory fail-closed DB-authoritative query and mutation confinement
/// for Tier-2 analytics controllers (Transportation, Profitability, Decision Intelligence, Monitoring).
/// Verifies live DB user status, roles, permissions, SuperAdmin backing, Driver denial,
/// active non-revoked ClientFacilityAccess, header/payload consistency, and persisted resource ownership.
/// </summary>
public sealed class TransportationAnalyticsAuthorization
{
    private readonly IApplicationDbContext _db;
    private readonly ICurrentUserContext _user;
    private readonly AnalyticsAuthorization _analyticsAuth;

    public TransportationAnalyticsAuthorization(
        IApplicationDbContext db,
        ICurrentUserContext user,
        AnalyticsAuthorization analyticsAuth)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _user = user ?? throw new ArgumentNullException(nameof(user));
        _analyticsAuth = analyticsAuth ?? throw new ArgumentNullException(nameof(analyticsAuth));
    }

    public Task<PartnerMasterAuthorization.VerifiedCaller> VerifyCallerAsync(CancellationToken ct = default) =>
        _analyticsAuth.VerifyCallerAsync(ct);

    public async Task<TransportationQueryScope> ResolveAsync(
        Guid? clientId,
        Guid? facilityId,
        CancellationToken ct = default,
        string? requiredPermission = null,
        bool isMutation = false,
        bool allowClient = true) =>
        await ResolveAnyAsync(
            clientId,
            facilityId,
            ct,
            isMutation: isMutation,
            allowClient: allowClient,
            string.IsNullOrWhiteSpace(requiredPermission) ? [] : [requiredPermission]);

    public async Task<TransportationQueryScope> ResolveAnyAsync(
        Guid? clientId,
        Guid? facilityId,
        CancellationToken ct = default,
        bool isMutation = false,
        bool allowClient = true,
        params string[] requiredPermissions)
    {
        if (!_user.IsAuthenticated)
            throw new UnauthorizedException("Authentication is required for analytics.");

        var caller = await _analyticsAuth.VerifyCallerAsync(ct);

        if (requiredPermissions.Length > 0)
        {
            AnalyticsAuthorization.EnsureAnyPermission(caller, requiredPermissions);
        }

        var (requestedFacility, requestedClient) = _analyticsAuth.ReconcileScopeHeaders(facilityId, clientId);

        if (caller.IsSuperAdmin)
            return new(requestedClient, requestedFacility, null);

        if (caller.UserType == UserType.Client)
        {
            if (!allowClient)
                throw new ForbiddenException("Client accounts are forbidden from accessing internal warehouse analytics.");

            if (!caller.AssignedClientId.HasValue || caller.AssignedClientId.Value == Guid.Empty)
                throw new ForbiddenException("Authenticated client identity is required.");

            var tenantId = caller.AssignedClientId.Value;
            if (requestedClient.HasValue && requestedClient.Value != tenantId)
                throw new ForbiddenException("Cross-client analytics access is forbidden.");

            var nowUtc = DateTime.UtcNow;
            var facilities = await _db.ClientFacilityAccesses
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(a => a.ClientId == tenantId &&
                            a.Status == FacilityAccessStatus.Active &&
                            !a.RevokedAtUtc.HasValue &&
                            a.EffectiveDate <= nowUtc &&
                            !a.Client.IsDeleted &&
                            a.Client.Status == ClientStatus.Active)
                .Select(a => a.FacilityId)
                .Distinct()
                .ToListAsync(ct);

            if (caller.AssignedFacilityId is Guid assigned && assigned != Guid.Empty)
                facilities = facilities.Where(f => f == assigned).ToList();

            if (facilities.Count == 0 || (requestedFacility.HasValue && !facilities.Contains(requestedFacility.Value)))
                throw new ForbiddenException("Client has no active authorized access to the requested facility scope.");

            if (isMutation && !requestedFacility.HasValue)
                throw new ForbiddenException("Client analytics mutations must specify an authorized FacilityId.");

            var effectiveFacility = requestedFacility ?? (caller.AssignedFacilityId is Guid af && af != Guid.Empty ? af : (Guid?)null);
            return new(tenantId, effectiveFacility, facilities);
        }

        if (caller.UserType != UserType.Staff)
            throw new ForbiddenException("Analytics access is forbidden.");

        bool hasMultiFacility = !isMutation && (
            caller.Permissions.Contains(Permissions.Analytics.MultiFacilityView) ||
            caller.Permissions.Contains("Analytics:CrossFacility") ||
            caller.Permissions.Contains("Shipments:CrossFacility") ||
            caller.Permissions.Contains("Financial:CrossFacility") ||
            caller.Permissions.Contains("Financials:CrossFacility"));

        if (hasMultiFacility)
        {
            List<Guid>? networkClientFacilities = null;
            if (requestedClient.HasValue && requestedFacility.HasValue)
            {
                var nowUtc = DateTime.UtcNow;
                var linked = await _db.ClientFacilityAccesses
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .AnyAsync(a => a.ClientId == requestedClient.Value &&
                                   a.FacilityId == requestedFacility.Value &&
                                   a.Status == FacilityAccessStatus.Active &&
                                   !a.RevokedAtUtc.HasValue &&
                                   a.EffectiveDate <= nowUtc &&
                                   !a.Client.IsDeleted &&
                                   a.Client.Status == ClientStatus.Active, ct);
                if (!linked)
                    throw new ForbiddenException("Requested client does not have active access to the requested facility.");
            }
            else if (requestedClient.HasValue && !requestedFacility.HasValue)
            {
                // P757-F01-R02: Resolve active non-future client-facility memberships for network-scope client analytics.
                var nowUtc = DateTime.UtcNow;
                var activeClientFacs = await _db.ClientFacilityAccesses
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .Where(a => a.ClientId == requestedClient.Value &&
                                a.Status == FacilityAccessStatus.Active &&
                                !a.RevokedAtUtc.HasValue &&
                                a.EffectiveDate <= nowUtc &&
                                !a.Client.IsDeleted &&
                                a.Client.Status == ClientStatus.Active)
                    .Select(a => a.FacilityId)
                    .Distinct()
                    .ToListAsync(ct);
                if (activeClientFacs.Count == 0)
                    throw new ForbiddenException("Requested client has no active authorized facility access.");
                networkClientFacilities = activeClientFacs;
            }
            return new(requestedClient, requestedFacility, networkClientFacilities);
        }

        if (caller.AssignedFacilityId is not Guid staffFacility || staffFacility == Guid.Empty)
            throw new ForbiddenException("Staff must have an assigned facility or multi-facility permission.");

        if (requestedFacility.HasValue && requestedFacility.Value != staffFacility)
            throw new ForbiddenException(isMutation
                ? "Foreign-facility analytics mutations are forbidden (MultiFacilityView is read-only)."
                : "Cross-facility analytics access is forbidden for facility-scoped Staff.");

        if (requestedClient.HasValue)
        {
            var nowUtc = DateTime.UtcNow;
            var linked = await _db.ClientFacilityAccesses
                .IgnoreQueryFilters()
                .AsNoTracking()
                .AnyAsync(a => a.ClientId == requestedClient.Value &&
                               a.FacilityId == staffFacility &&
                               a.Status == FacilityAccessStatus.Active &&
                               !a.RevokedAtUtc.HasValue &&
                               a.EffectiveDate <= nowUtc &&
                               !a.Client.IsDeleted &&
                               a.Client.Status == ClientStatus.Active, ct);
            if (!linked)
                throw new ForbiddenException("Requested client does not have active access to the caller's facility.");
        }

        return new(requestedClient, staffFacility, null);
    }

    public async Task<Shipment> RequireShipmentAsync(Guid shipmentId, CancellationToken ct = default, string? requiredPermission = null)
    {
        if (shipmentId == Guid.Empty)
            throw new ForbiddenException("Invalid empty ShipmentId.");

        var scope = await ResolveAsync(null, null, ct, requiredPermission);
        return await scope.Apply(_db.Shipments.AsNoTracking())
            .FirstOrDefaultAsync(s => s.Id == shipmentId && !s.IsDeleted, ct)
            ?? throw new EntityNotFoundException(nameof(Shipment), shipmentId);
    }

    public async Task<MonitoringRule> RequireMonitoringRuleAsync(
        Guid ruleId,
        CancellationToken ct = default,
        string? requiredPermission = null,
        bool isMutation = true)
    {
        if (ruleId == Guid.Empty)
            throw new ForbiddenException("Invalid empty MonitoringRule Id.");

        var caller = await _analyticsAuth.VerifyCallerAsync(ct);
        if (!string.IsNullOrWhiteSpace(requiredPermission))
            AnalyticsAuthorization.EnsureAnyPermission(caller, requiredPermission);

        // Project scope metadata without materializing foreign ITenantEntity instances
        var meta = await _db.MonitoringRules.IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.Id == ruleId)
            .Select(r => new { r.Id, r.ClientId, r.FacilityId })
            .SingleOrDefaultAsync(ct);

        if (meta == null)
        {
            if (!caller.IsSuperAdmin && caller.UserType != UserType.Staff && caller.UserType != UserType.Client)
                throw new ForbiddenException("Monitoring rule access is forbidden.");
            throw new EntityNotFoundException(nameof(MonitoringRule), ruleId);
        }

        if (caller.UserType == UserType.Client && (!caller.AssignedClientId.HasValue || meta.ClientId != caller.AssignedClientId.Value))
        {
            throw new EntityNotFoundException(nameof(MonitoringRule), ruleId);
        }

        await ResolveAsync(meta.ClientId, meta.FacilityId, ct, requiredPermission, isMutation: isMutation);
        return await _db.MonitoringRules.IgnoreQueryFilters().SingleAsync(r => r.Id == ruleId, ct);
    }

    public async Task<MonitoringAlert> RequireMonitoringAlertAsync(
        Guid alertId,
        CancellationToken ct = default,
        string? requiredPermission = null,
        bool isMutation = true)
    {
        if (alertId == Guid.Empty)
            throw new ForbiddenException("Invalid empty MonitoringAlert Id.");

        var caller = await _analyticsAuth.VerifyCallerAsync(ct);
        if (!string.IsNullOrWhiteSpace(requiredPermission))
            AnalyticsAuthorization.EnsureAnyPermission(caller, requiredPermission);

        var meta = await _db.MonitoringAlerts.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.Id == alertId)
            .Select(a => new { a.Id, a.ClientId, a.FacilityId })
            .SingleOrDefaultAsync(ct);

        if (meta == null)
        {
            if (!caller.IsSuperAdmin && caller.UserType != UserType.Staff && caller.UserType != UserType.Client)
                throw new ForbiddenException("Monitoring alert access is forbidden.");
            throw new EntityNotFoundException(nameof(MonitoringAlert), alertId);
        }

        if (caller.UserType == UserType.Client && (!caller.AssignedClientId.HasValue || meta.ClientId != caller.AssignedClientId.Value))
        {
            throw new EntityNotFoundException(nameof(MonitoringAlert), alertId);
        }

        await ResolveAsync(meta.ClientId, meta.FacilityId, ct, requiredPermission, isMutation: isMutation);
        return await _db.MonitoringAlerts.IgnoreQueryFilters().SingleAsync(a => a.Id == alertId, ct);
    }
}

public sealed record TransportationQueryScope(Guid? ClientId, Guid? FacilityId, List<Guid>? AuthorizedFacilities)
{
    public IQueryable<T> Apply<T>(IQueryable<T> query)
    {
        var row = Expression.Parameter(typeof(T), "row");
        Expression predicate = Expression.Constant(true);
        if (ClientId.HasValue)
        {
            var property = Expression.Property(row, "ClientId");
            predicate = Expression.AndAlso(predicate, Expression.Equal(property, Expression.Constant(ClientId.Value, property.Type)));
        }
        if (FacilityId.HasValue)
        {
            var property = Expression.Property(row, "FacilityId");
            predicate = Expression.AndAlso(predicate, Expression.Equal(property, Expression.Constant(FacilityId.Value, property.Type)));
        }
        else if (AuthorizedFacilities != null)
        {
            var property = Expression.Property(row, "FacilityId");
            var contains = typeof(List<Guid>).GetMethod(nameof(List<Guid>.Contains))!;
            Expression facilityAccess = property.Type == typeof(Guid?)
                ? Expression.AndAlso(Expression.Property(property, "HasValue"), Expression.Call(Expression.Constant(AuthorizedFacilities), contains, Expression.Property(property, "Value")))
                : Expression.Call(Expression.Constant(AuthorizedFacilities), contains, property);
            predicate = Expression.AndAlso(predicate, facilityAccess);
        }
        return query.Where(Expression.Lambda<Func<T, bool>>(predicate, row));
    }
}
