using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Entities.Security;
using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Application.Common.Services;

/// <summary>
/// Resolves effective ClientOperationalPreference for a client and facility,
/// preferring facility-specific override over client-wide default and filtering
/// invalid/inactive/incompatible receiving and shipping zone references without mutating persisted rows.
/// </summary>
public static class ClientOperationalPreferenceResolver
{
    public static async Task<ClientOperationalPreference?> ResolveAsync(
        IApplicationDbContext context,
        Guid clientId,
        Guid facilityId,
        CancellationToken cancellationToken)
    {
        var candidates = await context.ClientOperationalPreferences
            .AsNoTracking()
            .Where(p => p.ClientId == clientId &&
                        p.IsActive &&
                        (p.FacilityId == facilityId || p.FacilityId == null))
            .ToListAsync(cancellationToken);

        var pref = candidates
            .OrderBy(p => p.FacilityId == facilityId ? 0 : 1)
            .ThenBy(p => p.Id)
            .FirstOrDefault();

        if (pref == null || (!pref.DefaultReceivingZoneId.HasValue && !pref.DefaultShippingZoneId.HasValue))
        {
            return pref;
        }

        var zoneIds = new[] { pref.DefaultReceivingZoneId, pref.DefaultShippingZoneId }
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .Distinct()
            .ToList();

        var zones = await context.WarehouseZones
            .AsNoTracking()
            .Where(z => zoneIds.Contains(z.Id) &&
                        z.FacilityId == facilityId &&
                        !z.IsDeleted &&
                        z.IsActive &&
                        (!z.DedicatedClientId.HasValue || z.DedicatedClientId.Value == clientId))
            .ToDictionaryAsync(z => z.Id, cancellationToken);

        var validReceivingZoneId = pref.DefaultReceivingZoneId.HasValue &&
                                   zones.TryGetValue(pref.DefaultReceivingZoneId.Value, out var rcvZone) &&
                                   (rcvZone.ZoneType == WarehouseZoneType.Receiving || rcvZone.ZoneType == WarehouseZoneType.Staging)
            ? pref.DefaultReceivingZoneId
            : null;

        var validShippingZoneId = pref.DefaultShippingZoneId.HasValue &&
                                  zones.TryGetValue(pref.DefaultShippingZoneId.Value, out var shpZone) &&
                                  (shpZone.ZoneType == WarehouseZoneType.ShippingDock || shpZone.ZoneType == WarehouseZoneType.Staging)
            ? pref.DefaultShippingZoneId
            : null;

        if (validReceivingZoneId == pref.DefaultReceivingZoneId &&
            validShippingZoneId == pref.DefaultShippingZoneId)
        {
            return pref;
        }

        return new ClientOperationalPreference
        {
            Id = pref.Id,
            ClientId = pref.ClientId,
            FacilityId = pref.FacilityId,
            RequireAsnBeforeReceiving = pref.RequireAsnBeforeReceiving,
            DefaultReceivingZoneId = validReceivingZoneId,
            DefaultShippingZoneId = validShippingZoneId,
            DefaultOrderPriority = pref.DefaultOrderPriority,
            AllowPartialShipments = pref.AllowPartialShipments,
            RequireQcInspectionOnReturns = pref.RequireQcInspectionOnReturns,
            AllowLotMixingInLocation = pref.AllowLotMixingInLocation,
            IsActive = pref.IsActive
        };
    }
}
