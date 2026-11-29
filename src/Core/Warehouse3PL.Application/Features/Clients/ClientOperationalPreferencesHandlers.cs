using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Facilities;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using ValidationException = Warehouse3PL.Domain.Exceptions.ValidationException;

namespace Warehouse3PL.Application.Features.Clients;

public record GetClientOperationalPreferencesQuery(Guid ClientId) : IRequest<IReadOnlyList<ClientOperationalPreferenceDto>>;

public record GetEffectiveClientOperationalPreferenceQuery(Guid ClientId, Guid FacilityId)
    : IRequest<ClientOperationalPreferenceDto?>;

public record UpsertClientOperationalPreferenceCommand : IRequest<ClientOperationalPreferenceDto>
{
    public Guid ClientId { get; init; }
    public Guid? FacilityId { get; init; }
    public Guid? DefaultReceivingZoneId { get; init; }
    public Guid? DefaultShippingZoneId { get; init; }
    public bool RequireAsnBeforeReceiving { get; init; }
    public bool AllowPartialShipments { get; init; } = true;
    public bool RequireQcInspectionOnReturns { get; init; }
    public bool AllowLotMixingInLocation { get; init; }
    public int DefaultOrderPriority { get; init; } = 1;
    public string? Notes { get; init; }
    public int? ExpectedConfigRevision { get; init; }
}

public record DeleteClientOperationalPreferenceCommand(Guid ClientId, Guid PreferenceId) : IRequest<Unit>;

public class UpsertClientOperationalPreferenceCommandValidator : AbstractValidator<UpsertClientOperationalPreferenceCommand>
{
    public UpsertClientOperationalPreferenceCommandValidator()
    {
        RuleFor(x => x.ClientId).NotEmpty();
        RuleFor(x => x.DefaultOrderPriority).InclusiveBetween(1, 10);
        RuleFor(x => x.Notes).MaximumLength(500);
    }
}

public class GetClientOperationalPreferencesQueryHandler
    : IRequestHandler<GetClientOperationalPreferencesQuery, IReadOnlyList<ClientOperationalPreferenceDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly PartnerMasterAuthorization _auth;

    public GetClientOperationalPreferencesQueryHandler(IApplicationDbContext context, PartnerMasterAuthorization auth)
    {
        _context = context;
        _auth = auth;
    }

    public async Task<IReadOnlyList<ClientOperationalPreferenceDto>> Handle(
        GetClientOperationalPreferencesQuery request,
        CancellationToken cancellationToken)
    {
        var (caller, clientId) = await _auth.ResolveAuthorizedClientScopeAsync(
            request.ClientId,
            allowClientSelf: true,
            cancellationToken,
            allowedStaffPermissions: [Permissions.Clients.View, Permissions.Clients.ManagePreferences, Permissions.Clients.Edit],
            allowedClientPermissions: [Permissions.Clients.View],
            accessMode: PartnerAccessMode.Read);

        var query = _context.ClientOperationalPreferences
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(p => p.ClientId == clientId && p.IsActive);

        if (caller.UserType == UserType.Staff && !caller.IsSuperAdmin && caller.AssignedFacilityId.HasValue)
        {
            var facId = caller.AssignedFacilityId.Value;
            query = query.Where(p => p.FacilityId == null || p.FacilityId == facId);
        }

        var items = await query
            .OrderBy(p => p.FacilityId.HasValue ? 1 : 0)
            .ThenBy(p => p.FacilityId)
            .ToListAsync(cancellationToken);

        return items.Select(MapDto).ToList();
    }

    internal static ClientOperationalPreferenceDto MapDto(ClientOperationalPreference p) => new()
    {
        Id = p.Id,
        ClientId = p.ClientId,
        FacilityId = p.FacilityId,
        Scope = p.FacilityId.HasValue ? "FacilityOverride" : "ClientDefault",
        DefaultReceivingZoneId = p.DefaultReceivingZoneId,
        DefaultShippingZoneId = p.DefaultShippingZoneId,
        RequireAsnBeforeReceiving = p.RequireAsnBeforeReceiving,
        AllowPartialShipments = p.AllowPartialShipments,
        RequireQcInspectionOnReturns = p.RequireQcInspectionOnReturns,
        AllowLotMixingInLocation = p.AllowLotMixingInLocation,
        DefaultOrderPriority = p.DefaultOrderPriority,
        Notes = p.Notes,
        IsActive = p.IsActive,
        ConfigRevision = p.ConfigRevision
    };
}

public class GetEffectiveClientOperationalPreferenceQueryHandler
    : IRequestHandler<GetEffectiveClientOperationalPreferenceQuery, ClientOperationalPreferenceDto?>
{
    private readonly IApplicationDbContext _context;
    private readonly PartnerMasterAuthorization _auth;

    public GetEffectiveClientOperationalPreferenceQueryHandler(IApplicationDbContext context, PartnerMasterAuthorization auth)
    {
        _context = context;
        _auth = auth;
    }

    public async Task<ClientOperationalPreferenceDto?> Handle(
        GetEffectiveClientOperationalPreferenceQuery request,
        CancellationToken cancellationToken)
    {
        _auth.EnsureNoConflictingFacilityHeader(request.FacilityId);

        var (caller, clientId) = await _auth.ResolveAuthorizedClientScopeAsync(
            request.ClientId,
            allowClientSelf: true,
            cancellationToken,
            allowedStaffPermissions: [Permissions.Clients.View, Permissions.Clients.ManagePreferences, Permissions.Clients.Edit],
            allowedClientPermissions: [Permissions.Clients.View],
            accessMode: PartnerAccessMode.Read);

        if (caller.UserType == UserType.Staff && !caller.IsSuperAdmin && caller.AssignedFacilityId != request.FacilityId)
        {
            throw new ForbiddenException($"Staff user is not authorized for facility '{request.FacilityId}'.");
        }

        // Active operational resolution requires Active Client, Active Facility, and Active ClientFacilityAccess
        var client = await _context.Clients
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == clientId && !c.IsDeleted, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(Client), clientId);

        if (client.Status != ClientStatus.Active)
        {
            throw new ForbiddenException($"Client '{client.AccountCode}' is '{client.Status}' and has no active effective operational preferences.");
        }

        var facility = await _context.Facilities
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(f => f.Id == request.FacilityId && !f.IsDeleted, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(Facility), request.FacilityId);

        if (!facility.IsActive)
        {
            throw new ForbiddenException($"Facility '{facility.FacilityCode}' is inactive and has no active effective operational preferences.");
        }

        var hasActiveAccess = await _context.ClientFacilityAccesses
            .IgnoreQueryFilters()
            .AsNoTracking()
            .AnyAsync(a => a.ClientId == clientId &&
                           a.FacilityId == request.FacilityId &&
                           a.Status == FacilityAccessStatus.Active,
                cancellationToken);

        if (!hasActiveAccess)
        {
            throw new ForbiddenException(
                $"Client '{client.AccountCode}' does not have active facility access to facility '{facility.FacilityCode}'.");
        }

        var candidates = await _context.ClientOperationalPreferences
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(p => p.ClientId == clientId && p.IsActive && (p.FacilityId == request.FacilityId || p.FacilityId == null))
            .ToListAsync(cancellationToken);

        var effective = candidates.FirstOrDefault(p => p.FacilityId == request.FacilityId)
            ?? candidates.FirstOrDefault(p => p.FacilityId == null);

        if (effective == null)
        {
            return null;
        }

        var dto = GetClientOperationalPreferencesQueryHandler.MapDto(effective);
        if (dto.DefaultReceivingZoneId.HasValue || dto.DefaultShippingZoneId.HasValue)
        {
            var zoneIds = new[] { dto.DefaultReceivingZoneId, dto.DefaultShippingZoneId }
                .Where(id => id.HasValue)
                .Select(id => id!.Value)
                .Distinct()
                .ToList();

            var zones = await _context.WarehouseZones
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(z => zoneIds.Contains(z.Id) && !z.IsDeleted && z.IsActive && z.FacilityId == request.FacilityId)
                .ToDictionaryAsync(z => z.Id, cancellationToken);

            Guid? validReceivingZoneId = dto.DefaultReceivingZoneId;
            if (validReceivingZoneId.HasValue &&
                (!zones.TryGetValue(validReceivingZoneId.Value, out var rcvZone) ||
                 (rcvZone.ZoneType != WarehouseZoneType.Receiving && rcvZone.ZoneType != WarehouseZoneType.Staging) ||
                 (rcvZone.DedicatedClientId.HasValue && rcvZone.DedicatedClientId.Value != clientId)))
            {
                validReceivingZoneId = null;
            }

            Guid? validShippingZoneId = dto.DefaultShippingZoneId;
            if (validShippingZoneId.HasValue &&
                (!zones.TryGetValue(validShippingZoneId.Value, out var shpZone) ||
                 (shpZone.ZoneType != WarehouseZoneType.ShippingDock && shpZone.ZoneType != WarehouseZoneType.Staging) ||
                 (shpZone.DedicatedClientId.HasValue && shpZone.DedicatedClientId.Value != clientId)))
            {
                validShippingZoneId = null;
            }

            dto = dto with
            {
                DefaultReceivingZoneId = validReceivingZoneId,
                DefaultShippingZoneId = validShippingZoneId
            };
        }

        return dto;
    }
}

public class UpsertClientOperationalPreferenceCommandHandler
    : IRequestHandler<UpsertClientOperationalPreferenceCommand, ClientOperationalPreferenceDto>
{
    private readonly IApplicationDbContext _context;
    private readonly PartnerMasterAuthorization _auth;

    public UpsertClientOperationalPreferenceCommandHandler(IApplicationDbContext context, PartnerMasterAuthorization auth)
    {
        _context = context;
        _auth = auth;
    }

    public async Task<ClientOperationalPreferenceDto> Handle(
        UpsertClientOperationalPreferenceCommand request,
        CancellationToken cancellationToken)
    {
        _auth.EnsureNoConflictingFacilityHeader(request.FacilityId);

        var (caller, clientId) = await _auth.ResolveAuthorizedClientScopeAsync(
            request.ClientId,
            allowClientSelf: false,
            cancellationToken,
            allowedStaffPermissions: [Permissions.Clients.ManagePreferences, Permissions.Clients.Edit],
            accessMode: PartnerAccessMode.Mutate);

        if (!request.FacilityId.HasValue)
        {
            if (!caller.IsSuperAdmin)
            {
                throw new ForbiddenException("Configuring client-wide default operational preferences requires verified platform SuperAdmin authority.");
            }

            if (request.DefaultReceivingZoneId.HasValue || request.DefaultShippingZoneId.HasValue)
            {
                throw new ValidationException(
                    "FacilityId",
                    "Facility-specific default receiving/shipping zones can only be set on a FacilityOverride preference (FacilityId must be specified).");
            }

            return await _context.ExecuteWithClientLifecycleLockAsync(
                clientId,
                () => UpsertInsideLockAsync(clientId, null, cancellationToken),
                cancellationToken);
        }

        var targetFacilityId = request.FacilityId.Value;
        if (!caller.IsSuperAdmin && caller.AssignedFacilityId != targetFacilityId)
        {
            throw new ForbiddenException($"Staff user is not authorized to configure preferences for facility '{targetFacilityId}'.");
        }

        var orderedZoneIds = new[] { request.DefaultReceivingZoneId, request.DefaultShippingZoneId }
            .Where(id => id.HasValue && id.Value != Guid.Empty)
            .Select(id => id!.Value)
            .Distinct()
            .OrderBy(id => id)
            .ToList();

        return await _context.ExecuteWithClientFacilityAccessLockAsync(
            clientId,
            targetFacilityId,
            () => ExecuteWithOrderedZoneLocksAsync(0),
            cancellationToken);

        Task<ClientOperationalPreferenceDto> ExecuteWithOrderedZoneLocksAsync(int index)
        {
            if (index >= orderedZoneIds.Count)
            {
                return UpsertInsideLockAsync(clientId, targetFacilityId, cancellationToken);
            }

            return _context.ExecuteWithZoneLifecycleLockAsync(
                targetFacilityId,
                orderedZoneIds[index],
                () => ExecuteWithOrderedZoneLocksAsync(index + 1),
                cancellationToken);
        }

        async Task<ClientOperationalPreferenceDto> UpsertInsideLockAsync(Guid cid, Guid? fid, CancellationToken ct)
        {
            var client = await _context.Clients
                .IgnoreQueryFilters()
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == cid && !c.IsDeleted, ct)
                ?? throw new EntityNotFoundException(nameof(Client), cid);

            if (client.Status != ClientStatus.Active)
            {
                throw new DomainException(
                    $"Client '{client.AccountCode}' is '{client.Status}' and cannot accept operational preference updates.",
                    "CLIENT_INACTIVE");
            }

            if (fid.HasValue)
            {
                var facility = await _context.Facilities
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .FirstOrDefaultAsync(f => f.Id == fid.Value && !f.IsDeleted, ct)
                    ?? throw new EntityNotFoundException(nameof(Facility), fid.Value);

                if (!facility.IsActive)
                {
                    throw new DomainException(
                        $"Facility '{facility.FacilityCode}' is inactive and cannot accept operational preference overrides.",
                        "FACILITY_INACTIVE");
                }

                var hasActiveAccess = await _context.ClientFacilityAccesses
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .AnyAsync(a => a.ClientId == cid && a.FacilityId == fid.Value && a.Status == FacilityAccessStatus.Active, ct);

                if (!hasActiveAccess)
                {
                    throw new ValidationException(
                        "FacilityId",
                        $"Client '{client.AccountCode}' does not have active facility access to facility '{facility.FacilityCode}'.");
                }

                await ValidateZoneAsync(
                    request.DefaultReceivingZoneId,
                    cid,
                    fid.Value,
                    "DefaultReceivingZoneId",
                    [WarehouseZoneType.Receiving, WarehouseZoneType.Staging],
                    ct);

                await ValidateZoneAsync(
                    request.DefaultShippingZoneId,
                    cid,
                    fid.Value,
                    "DefaultShippingZoneId",
                    [WarehouseZoneType.ShippingDock, WarehouseZoneType.Staging],
                    ct);
            }

            var existing = await _context.ClientOperationalPreferences
                .IgnoreQueryFilters()
                .FirstOrDefaultAsync(p => p.ClientId == cid && p.FacilityId == fid, ct);

            if (existing != null)
            {
                if (request.ExpectedConfigRevision.HasValue && request.ExpectedConfigRevision.Value != existing.ConfigRevision)
                {
                    throw new ConcurrencyException("CLIENT_PREFERENCE_CONCURRENCY_CONFLICT", "Client operational preference was modified concurrently.");
                }

                existing.DefaultReceivingZoneId = request.DefaultReceivingZoneId;
                existing.DefaultShippingZoneId = request.DefaultShippingZoneId;
                existing.RequireAsnBeforeReceiving = request.RequireAsnBeforeReceiving;
                existing.AllowPartialShipments = request.AllowPartialShipments;
                existing.RequireQcInspectionOnReturns = request.RequireQcInspectionOnReturns;
                existing.AllowLotMixingInLocation = request.AllowLotMixingInLocation;
                existing.DefaultOrderPriority = request.DefaultOrderPriority;
                existing.Notes = request.Notes?.Trim();
                existing.IsActive = true;
                existing.ConfigRevision++;

                await _context.SaveChangesAsync(ct);
                return GetClientOperationalPreferencesQueryHandler.MapDto(existing);
            }

            var pref = new ClientOperationalPreference
            {
                Id = Guid.NewGuid(),
                ClientId = cid,
                FacilityId = fid,
                DefaultReceivingZoneId = request.DefaultReceivingZoneId,
                DefaultShippingZoneId = request.DefaultShippingZoneId,
                RequireAsnBeforeReceiving = request.RequireAsnBeforeReceiving,
                AllowPartialShipments = request.AllowPartialShipments,
                RequireQcInspectionOnReturns = request.RequireQcInspectionOnReturns,
                AllowLotMixingInLocation = request.AllowLotMixingInLocation,
                DefaultOrderPriority = request.DefaultOrderPriority,
                Notes = request.Notes?.Trim(),
                IsActive = true,
                ConfigRevision = 1
            };

            _context.ClientOperationalPreferences.Add(pref);
            await _context.SaveChangesAsync(ct);
            return GetClientOperationalPreferencesQueryHandler.MapDto(pref);
        }
    }

    private async Task ValidateZoneAsync(
        Guid? zoneId,
        Guid clientId,
        Guid facilityId,
        string fieldName,
        WarehouseZoneType[] allowedZoneTypes,
        CancellationToken ct)
    {
        if (!zoneId.HasValue) return;

        var zone = await _context.WarehouseZones
            .IgnoreQueryFilters()
            .AsNoTracking()
            .FirstOrDefaultAsync(z => z.Id == zoneId.Value && z.FacilityId == facilityId && z.IsActive && !z.IsDeleted, ct);

        if (zone == null)
        {
            throw new ValidationException(fieldName, $"Zone '{zoneId.Value}' is not an active zone in facility '{facilityId}'.");
        }

        if (!allowedZoneTypes.Contains(zone.ZoneType))
        {
            throw new ValidationException(
                fieldName,
                $"Zone '{zone.ZoneCode}' has type '{zone.ZoneType}', which is incompatible with {fieldName}.");
        }

        if (zone.DedicatedClientId.HasValue && zone.DedicatedClientId.Value != clientId)
        {
            throw new ValidationException(
                fieldName,
                $"Zone '{zone.ZoneCode}' is dedicated to another client and cannot be assigned as default for client '{clientId}'.");
        }
    }
}

public class DeleteClientOperationalPreferenceCommandHandler : IRequestHandler<DeleteClientOperationalPreferenceCommand, Unit>
{
    private readonly IApplicationDbContext _context;
    private readonly PartnerMasterAuthorization _auth;

    public DeleteClientOperationalPreferenceCommandHandler(IApplicationDbContext context, PartnerMasterAuthorization auth)
    {
        _context = context;
        _auth = auth;
    }

    public async Task<Unit> Handle(DeleteClientOperationalPreferenceCommand request, CancellationToken cancellationToken)
    {
        var (caller, clientId) = await _auth.ResolveAuthorizedClientScopeAsync(
            request.ClientId,
            allowClientSelf: false,
            cancellationToken,
            allowedStaffPermissions: [Permissions.Clients.ManagePreferences, Permissions.Clients.Edit],
            accessMode: PartnerAccessMode.Mutate);

        var prefMeta = await _context.ClientOperationalPreferences
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(p => p.Id == request.PreferenceId && p.ClientId == clientId)
            .Select(p => new { p.Id, p.FacilityId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(ClientOperationalPreference), request.PreferenceId);

        if (!prefMeta.FacilityId.HasValue && !caller.IsSuperAdmin)
        {
            throw new ForbiddenException("Deleting client-wide default operational preferences requires verified platform SuperAdmin authority.");
        }

        if (prefMeta.FacilityId.HasValue && !caller.IsSuperAdmin && caller.AssignedFacilityId != prefMeta.FacilityId.Value)
        {
            throw new ForbiddenException("Staff user cannot delete preferences for another facility.");
        }

        async Task<Unit> DeleteInsideLockAsync()
        {
            var pref = await _context.ClientOperationalPreferences
                .IgnoreQueryFilters()
                .FirstOrDefaultAsync(p => p.Id == request.PreferenceId && p.ClientId == clientId, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(ClientOperationalPreference), request.PreferenceId);

            if (!pref.FacilityId.HasValue && !caller.IsSuperAdmin)
            {
                throw new ForbiddenException("Deleting client-wide default operational preferences requires verified platform SuperAdmin authority.");
            }

            if (pref.FacilityId.HasValue && !caller.IsSuperAdmin)
            {
                if (caller.AssignedFacilityId != pref.FacilityId.Value)
                {
                    throw new ForbiddenException("Staff user cannot delete preferences for another facility.");
                }

                var hasActiveAccess = await _context.ClientFacilityAccesses
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .AnyAsync(a => a.ClientId == clientId &&
                                   a.FacilityId == pref.FacilityId.Value &&
                                   a.Status == FacilityAccessStatus.Active,
                        cancellationToken);
                if (!hasActiveAccess)
                {
                    throw new ForbiddenException("Client does not have active facility access to delete facility preference overrides.");
                }
            }

            _context.ClientOperationalPreferences.Remove(pref);
            await _context.SaveChangesAsync(cancellationToken);
            return Unit.Value;
        }

        if (prefMeta.FacilityId.HasValue)
        {
            return await _context.ExecuteWithClientFacilityAccessLockAsync(
                clientId,
                prefMeta.FacilityId.Value,
                DeleteInsideLockAsync,
                cancellationToken);
        }

        return await _context.ExecuteWithClientLifecycleLockAsync(
            clientId,
            DeleteInsideLockAsync,
            cancellationToken);
    }
}
