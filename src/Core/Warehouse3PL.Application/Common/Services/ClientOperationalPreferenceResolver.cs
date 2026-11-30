using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Entities.Security;

namespace Warehouse3PL.Application.Common.Services;

/// <summary>
/// Resolves effective ClientOperationalPreference for a client and facility,
/// preferring facility-specific override over client-wide default.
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

        return candidates
            .OrderBy(p => p.FacilityId == facilityId ? 0 : 1)
            .ThenBy(p => p.Id)
            .FirstOrDefault();
    }
}
