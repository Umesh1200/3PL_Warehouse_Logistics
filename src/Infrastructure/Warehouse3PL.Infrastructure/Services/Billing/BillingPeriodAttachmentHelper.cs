using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Entities.Billing;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Infrastructure.Services.Billing;

/// <summary>
/// Shared billing-period resolution and post-lock attachment validation helper.
/// Ensures consistent client, facility, occurrence window, and status enforcement
/// across all commercial activity writers.
/// </summary>
internal static class BillingPeriodAttachmentHelper
{
    public static async Task<(Guid? PeriodId, Guid? LockClientId, DateTime LockPeriodEndUtc)> ResolvePeriodForAttachmentAsync(
        IApplicationDbContext context,
        Guid clientId,
        Guid facilityId,
        DateTime occurredAtUtc,
        Guid? requestedPeriodId,
        CancellationToken cancellationToken = default)
    {
        if (requestedPeriodId.HasValue)
        {
            var targetMeta = await context.BillingPeriods
                .AsNoTracking()
                .Where(p => p.Id == requestedPeriodId.Value)
                .Select(p => new { p.Id, p.ClientId, p.EndDateUtc })
                .FirstOrDefaultAsync(cancellationToken)
                ?? throw new EntityNotFoundException(nameof(BillingPeriod), requestedPeriodId.Value);

            return (targetMeta.Id, targetMeta.ClientId, targetMeta.EndDateUtc);
        }

        var matchingOpen = await context.BillingPeriods
            .AsNoTracking()
            .Where(p => p.ClientId == clientId &&
                        p.Status == BillingPeriodStatus.Open &&
                        p.StartDateUtc <= occurredAtUtc &&
                        p.EndDateUtc >= occurredAtUtc &&
                        (!p.FacilityId.HasValue || p.FacilityId.Value == facilityId))
            .Select(p => new { p.Id, p.ClientId, p.EndDateUtc, p.FacilityId })
            .ToListAsync(cancellationToken);

        var facilityMatches = matchingOpen.Where(p => p.FacilityId == facilityId).ToList();
        if (facilityMatches.Count > 1)
        {
            throw new InvalidDomainStateException(
                $"Multiple open facility-specific billing periods match Client '{clientId}', Facility '{facilityId}' at '{occurredAtUtc:O}'. Specify BillingPeriodId explicitly.");
        }
        if (facilityMatches.Count == 1)
        {
            return (facilityMatches[0].Id, facilityMatches[0].ClientId, facilityMatches[0].EndDateUtc);
        }

        var clientWideMatches = matchingOpen.Where(p => !p.FacilityId.HasValue).ToList();
        if (clientWideMatches.Count > 1)
        {
            throw new InvalidDomainStateException(
                $"Multiple open client-wide billing periods match Client '{clientId}' at '{occurredAtUtc:O}'. Specify BillingPeriodId explicitly.");
        }
        if (clientWideMatches.Count == 1)
        {
            return (clientWideMatches[0].Id, clientWideMatches[0].ClientId, clientWideMatches[0].EndDateUtc);
        }

        return (null, null, default);
    }

    public static async Task<BillingPeriod> ValidatePeriodUnderLockAsync(
        IApplicationDbContext context,
        Guid periodId,
        Guid clientId,
        Guid? facilityId,
        DateTime occurredAtUtc,
        bool allowLocked = false,
        CancellationToken cancellationToken = default)
    {
        var specifiedPeriod = await context.BillingPeriods
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == periodId, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(BillingPeriod), periodId);

        if (specifiedPeriod.ClientId != clientId)
        {
            throw new UnauthorizedException("Specified billing period belongs to a different client tenant.");
        }

        var statusAllowed = allowLocked
            ? specifiedPeriod.Status is BillingPeriodStatus.Open or BillingPeriodStatus.Locked
            : specifiedPeriod.Status == BillingPeriodStatus.Open;

        if (!statusAllowed)
        {
            throw new InvalidDomainStateException(
                $"Cannot attach billable activity to a {specifiedPeriod.Status} billing period.");
        }

        if (specifiedPeriod.FacilityId.HasValue && (!facilityId.HasValue || specifiedPeriod.FacilityId.Value != facilityId.Value))
        {
            throw new ValidationException(
                nameof(facilityId),
                $"Activity facility '{facilityId}' does not match BillingPeriod '{specifiedPeriod.PeriodCode}' facility '{specifiedPeriod.FacilityId.Value}'.");
        }

        if (occurredAtUtc < specifiedPeriod.StartDateUtc || occurredAtUtc > specifiedPeriod.EndDateUtc)
        {
            throw new ValidationException(
                nameof(occurredAtUtc),
                $"Activity OccurredAtUtc ({occurredAtUtc:O}) falls outside BillingPeriod '{specifiedPeriod.PeriodCode}' window [{specifiedPeriod.StartDateUtc:O}..{specifiedPeriod.EndDateUtc:O}].");
        }

        return specifiedPeriod;
    }
}
