using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Outbound;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Infrastructure.Services.Analytics;

/// <summary>
/// Phase 7.5.1A: DB-authoritative query confinement for Tier-2 analytics controllers
/// (Transportation, Profitability, Decision Intelligence, Monitoring), independent of ambient EF tenant-filter bypass.
/// Verifies live DB user status, roles, permissions, SuperAdmin backing, Driver denial,
/// active non-revoked ClientFacilityAccess, and header/payload consistency.
/// </summary>
public sealed class TransportationAnalyticsAuthorization(
    IApplicationDbContext db,
    ICurrentUserContext user,
    AnalyticsAuthorization? analyticsAuth = null)
{
    public async Task<TransportationQueryScope> ResolveAsync(
        Guid? clientId,
        Guid? facilityId,
        CancellationToken ct = default,
        string? requiredPermission = null,
        bool isMutation = false)
    {
        if (!user.IsAuthenticated)
            throw new UnauthorizedException("Authentication is required for transportation analytics.");

        if (user.UserType == UserType.Driver)
            throw new ForbiddenException("Driver accounts are forbidden from accessing analytics.");

        if (clientId.HasValue && clientId.Value == Guid.Empty)
            throw new ForbiddenException("Invalid empty ClientId scope.");
        if (facilityId.HasValue && facilityId.Value == Guid.Empty)
            throw new ForbiddenException("Invalid empty FacilityId scope.");

        // Enforce live DB verification whenever AnalyticsAuthorization is injected (all DI/HTTP paths),
        // whenever running on a relational database (PostgreSQL), or whenever Users rows exist in the DbContext.
        var useLiveDb = analyticsAuth != null ||
                        db.IsRelationalDatabase ||
                        await db.Users.IgnoreQueryFilters().AsNoTracking().AnyAsync(ct);

        if (useLiveDb)
        {
            var effectiveAuth = analyticsAuth ?? new AnalyticsAuthorization(
                db, user, new PartnerMasterAuthorization(db, user));

            var caller = await effectiveAuth.VerifyCallerAsync(ct);
            if (!string.IsNullOrWhiteSpace(requiredPermission))
            {
                AnalyticsAuthorization.EnsureAnyPermission(caller, requiredPermission);
            }
            effectiveAuth.EnsureHeaderConsistency(facilityId, clientId);

            var requestedFacility = facilityId ?? (user.RequestedFacilityId is Guid hf && hf != Guid.Empty ? hf : (Guid?)null);
            var requestedClient = clientId ?? (user.RequestedTenantId is Guid ht && ht != Guid.Empty ? ht : (Guid?)null);

            if (caller.IsSuperAdmin)
                return new(requestedClient, requestedFacility, null);

            if (caller.UserType == UserType.Client)
            {
                if (!caller.AssignedClientId.HasValue || caller.AssignedClientId.Value == Guid.Empty)
                    throw new ForbiddenException("Authenticated client identity is required.");

                var tenantId = caller.AssignedClientId.Value;
                if (requestedClient.HasValue && requestedClient.Value != tenantId)
                    throw new ForbiddenException("Cross-client analytics access is forbidden.");
                if (user.RequestedClientId is Guid hc && hc != Guid.Empty && hc != tenantId)
                    throw new ForbiddenException("Cross-client header scope is forbidden.");

                var facilities = await db.ClientFacilityAccesses
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .Where(a => a.ClientId == tenantId &&
                                a.Status == FacilityAccessStatus.Active &&
                                !a.RevokedAtUtc.HasValue &&
                                !a.Client.IsDeleted &&
                                a.Client.Status == ClientStatus.Active)
                    .Select(a => a.FacilityId)
                    .Distinct()
                    .ToListAsync(ct);

                if (caller.AssignedFacilityId is Guid assigned && assigned != Guid.Empty)
                    facilities = facilities.Where(f => f == assigned).ToList();

                if (facilities.Count == 0 || (requestedFacility.HasValue && !facilities.Contains(requestedFacility.Value)))
                    throw new ForbiddenException("Client has no active authorized access to the requested facility scope.");

                var effectiveFacility = requestedFacility ?? (caller.AssignedFacilityId is Guid af && af != Guid.Empty ? af : (Guid?)null);
                return new(tenantId, effectiveFacility, facilities);
            }

            if (caller.UserType != UserType.Staff)
                throw new ForbiddenException("Transportation analytics access is forbidden.");

            bool hasMultiFacility = !isMutation && (
                caller.Permissions.Contains(Permissions.Analytics.MultiFacilityView) ||
                caller.Permissions.Contains("Analytics:CrossFacility") ||
                caller.Permissions.Contains("Shipments:CrossFacility") ||
                caller.Permissions.Contains("Financial:CrossFacility") ||
                caller.Permissions.Contains("Financials:CrossFacility"));

            if (hasMultiFacility)
                return new(requestedClient, requestedFacility, null);

            if (caller.AssignedFacilityId is not Guid staffFacility || staffFacility == Guid.Empty)
                throw new ForbiddenException("Staff must have an assigned facility or multi-facility permission.");

            if (requestedFacility.HasValue && requestedFacility.Value != staffFacility)
                throw new ForbiddenException(isMutation
                    ? "Foreign-facility analytics mutations are forbidden (MultiFacilityView is read-only)."
                    : "Cross-facility analytics access is forbidden for facility-scoped Staff.");

            if (requestedClient.HasValue)
            {
                var linked = await db.ClientFacilityAccesses
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .AnyAsync(a => a.ClientId == requestedClient.Value &&
                                   a.FacilityId == staffFacility &&
                                   a.Status == FacilityAccessStatus.Active &&
                                   !a.RevokedAtUtc.HasValue &&
                                   !a.Client.IsDeleted &&
                                   a.Client.Status == ClientStatus.Active, ct);
                if (!linked)
                    throw new ForbiddenException("Requested client does not have active access to the caller's facility.");
            }

            return new(requestedClient, staffFacility, null);
        }

        // Legacy InMemory unit-test fallback (only when AnalyticsAuthorization is null AND Users table is empty AND non-relational)
        var legacyRequestedFacility = facilityId ?? user.RequestedFacilityId;
        if (user.IsSuperAdmin) return new(clientId, legacyRequestedFacility, null);
        if (user.UserType == UserType.Client)
        {
            var tenantId = user.TenantId;
            if (!tenantId.HasValue || tenantId == Guid.Empty) throw new ForbiddenException("Authenticated client identity is required.");
            if (clientId.HasValue && clientId != tenantId) throw new ForbiddenException("Cross-client analytics access is forbidden.");
            var facilities = await db.ClientFacilityAccesses.AsNoTracking()
                .Where(a => a.ClientId == tenantId && a.Status == FacilityAccessStatus.Active && !a.RevokedAtUtc.HasValue)
                .Select(a => a.FacilityId).ToListAsync(ct);
            if (user.FacilityId is Guid assigned && assigned != Guid.Empty)
                facilities = facilities.Where(f => f == assigned).ToList();
            if (facilities.Count == 0 || (legacyRequestedFacility.HasValue && !facilities.Contains(legacyRequestedFacility.Value)))
                throw new ForbiddenException("Client has no access to the requested facility scope.");
            var effectiveFacility = legacyRequestedFacility ?? (user.FacilityId != Guid.Empty ? user.FacilityId : null);
            return new(tenantId, effectiveFacility, facilities);
        }
        if (user.UserType != UserType.Staff) throw new ForbiddenException("Transportation analytics access is forbidden.");
        if (!isMutation && (user.HasPermission(Permissions.Analytics.MultiFacilityView) || user.HasPermission("Analytics:CrossFacility") ||
            user.HasPermission("Shipments:CrossFacility") || user.HasPermission("Financial:CrossFacility") || user.HasPermission("Financials:CrossFacility")))
            return new(clientId, legacyRequestedFacility, null);
        if (user.FacilityId is not Guid legacyStaffFacility || legacyStaffFacility == Guid.Empty || (legacyRequestedFacility.HasValue && legacyRequestedFacility != legacyStaffFacility))
            throw new ForbiddenException("Staff must use their assigned facility or have multi-facility permission.");
        return new(clientId, legacyStaffFacility, null);
    }

    public async Task<Shipment> RequireShipmentAsync(Guid shipmentId, CancellationToken ct = default, string? requiredPermission = null)
    {
        var scope = await ResolveAsync(null, null, ct, requiredPermission);
        return await scope.Apply(db.Shipments.AsNoTracking()).FirstOrDefaultAsync(s => s.Id == shipmentId, ct)
            ?? throw new EntityNotFoundException(nameof(Shipment), shipmentId);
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
            Expression value = Expression.Constant(ClientId.Value);
            if (property.Type == typeof(Guid?)) value = Expression.Convert(value, typeof(Guid?));
            predicate = Expression.AndAlso(predicate, Expression.Equal(property, value));
        }
        var facility = Expression.Property(row, "FacilityId");
        if (FacilityId.HasValue)
            predicate = Expression.AndAlso(predicate, Expression.Equal(facility, Expression.Constant(FacilityId.Value)));
        if (AuthorizedFacilities != null)
            predicate = Expression.AndAlso(predicate, Expression.Call(Expression.Constant(AuthorizedFacilities),
                typeof(List<Guid>).GetMethod(nameof(List<Guid>.Contains))!, facility));
        return query.Where(Expression.Lambda<Func<T, bool>>(predicate, row));
    }
}
