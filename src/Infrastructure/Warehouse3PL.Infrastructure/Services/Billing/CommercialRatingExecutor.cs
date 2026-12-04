using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Entities.Billing;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Infrastructure.Services.Billing;

internal enum RateExecutionStatus
{
    Rated,
    AlreadyRated,
    Skipped,
    MissingRate,
    CurrencyMismatch
}

internal readonly record struct RateActivityExecutionOutcome(
    RateExecutionStatus Status,
    BillableActivity Activity,
    string? FailureReason = null);

internal readonly record struct RateScheduleLockOutcome<TResult>(
    bool FoundSchedule,
    TResult? Result);

/// <summary>
/// Shared transactional commercial rating executor.
/// Enforces canonical RATE_CARD_AGGREGATE -&gt; RATE_CARD_SCHEDULE lock ordering,
/// fresh post-lock entity/schedule validation, effective-precedence revalidation,
/// currency validation, and historical pricing integrity across all rating consumers.
/// </summary>
internal static class CommercialRatingExecutor
{
    private const int MaxPrecedenceRetryAttempts = 3;

    public static async Task<RateScheduleLockOutcome<TResult>> ExecuteWithRateScheduleLockAsync<TResult>(
        IApplicationDbContext context,
        Guid clientId,
        Func<Task<RateCardSchedule?>> resolveScheduleAsync,
        DateTime effectiveAtUtc,
        Func<RateCardSchedule, Task<TResult>> executeUnderLockAsync,
        CancellationToken cancellationToken = default)
    {
        var hasCallerTransaction = context.HasActiveTransaction;

        for (var attempt = 0; attempt < MaxPrecedenceRetryAttempts; attempt++)
        {
            var candidate = await resolveScheduleAsync();
            if (candidate == null)
            {
                return new RateScheduleLockOutcome<TResult>(false, default);
            }

            var candidateId = candidate.Id;
            var rateCardId = candidate.RateCardId;
            var effectiveScope = candidate.FacilityId ?? candidate.RateCard?.DefaultFacilityId;
            var currency = candidate.Currency;

            var txResult = await context.ExecuteInTransactionAsync(async () =>
            {
                await using var aggregateLock = await context.AcquireScopedIdempotencyLockAsync(
                    "RATE_CARD_AGGREGATE", clientId, rateCardId.ToString("N"), cancellationToken);

                await using var scopeLock = await context.AcquireScopedIdempotencyLockAsync(
                    "RATE_CARD_SCHEDULE", clientId, $"{effectiveScope?.ToString("N") ?? "ALL"}:{currency}", cancellationToken);

                var freshCandidate = await context.RateCardSchedules
                    .AsNoTracking()
                    .Include(s => s.RateCard)
                    .Include(s => s.Lines)
                        .ThenInclude(l => l.Tiers)
                    .FirstOrDefaultAsync(s => s.Id == candidateId, cancellationToken);

                var authoritative = await resolveScheduleAsync();

                var candidateValid = freshCandidate != null &&
                    freshCandidate.Status == RateCardStatus.Active &&
                    freshCandidate.RateCard.Status == RateCardStatus.Active &&
                    freshCandidate.IsEffectiveAt(effectiveAtUtc);

                if (!candidateValid || (authoritative != null && authoritative.Id != candidateId))
                {
                    if (authoritative == null)
                    {
                        return (Retry: false, Found: false, Value: default(TResult));
                    }

                    if (!hasCallerTransaction && attempt < MaxPrecedenceRetryAttempts - 1)
                    {
                        return (Retry: true, Found: false, Value: default(TResult));
                    }

                    throw new InvalidDomainStateException(
                        $"RateCardSchedule '{candidateId}' is no longer active, effective, or authoritative for Client '{clientId}' at '{effectiveAtUtc:O}'.");
                }

                var value = await executeUnderLockAsync(freshCandidate!);
                return (Retry: false, Found: true, Value: value);
            }, cancellationToken);

            if (txResult.Retry)
            {
                continue;
            }

            return new RateScheduleLockOutcome<TResult>(txResult.Found, txResult.Value);
        }

        throw new InvalidDomainStateException(
            $"Unable to stabilize authoritative RateCardSchedule precedence for Client '{clientId}' at '{effectiveAtUtc:O}'.");
    }

    public static async Task<RateActivityExecutionOutcome> RateSingleActivityAsync(
        IApplicationDbContext context,
        IRateCardService rateCardService,
        BillableActivity activity,
        Guid? ratedByUserId,
        bool throwOnMissingOrMismatch,
        CancellationToken cancellationToken = default)
    {
        if (activity.Status == BillableActivityStatus.Rated)
        {
            return new RateActivityExecutionOutcome(RateExecutionStatus.AlreadyRated, activity);
        }

        if (activity.Status == BillableActivityStatus.Invoiced)
        {
            if (throwOnMissingOrMismatch)
            {
                throw new InvalidDomainStateException("Cannot rate an activity that has already been invoiced.");
            }
            return new RateActivityExecutionOutcome(RateExecutionStatus.Skipped, activity);
        }

        if (activity.Status == BillableActivityStatus.Cancelled)
        {
            if (throwOnMissingOrMismatch)
            {
                throw new InvalidDomainStateException("Cannot rate a cancelled billable activity.");
            }
            return new RateActivityExecutionOutcome(RateExecutionStatus.Skipped, activity);
        }

        // Pre-lock currency guard if a matching schedule exists in another currency or same currency
        var (preSchedule, preLine) = await rateCardService.GetEffectiveRateLineAsync(
            activity.ClientId,
            activity.FacilityId,
            activity.ActivityType,
            activity.OccurredAtUtc,
            activity.Currency,
            cancellationToken);

        if (preSchedule == null || preLine == null)
        {
            var reason = $"No effective commercial rate found for {activity.ActivityType} at facility {activity.FacilityId} on {activity.OccurredAtUtc:yyyy-MM-dd}.";
            if (throwOnMissingOrMismatch)
            {
                throw new InvalidDomainStateException(
                    $"No applicable active commercial rate card line found for ActivityType '{activity.ActivityType}' " +
                    $"at Facility '{activity.FacilityId}' effective for '{activity.OccurredAtUtc:yyyy-MM-dd}'. Activity remains PendingRating.");
            }
            return new RateActivityExecutionOutcome(RateExecutionStatus.MissingRate, activity, reason);
        }

        if (!string.Equals(preSchedule.Currency, activity.Currency, StringComparison.OrdinalIgnoreCase))
        {
            var reason = $"Currency mismatch: Activity currency '{activity.Currency}' vs RateCard currency '{preSchedule.Currency}'.";
            if (throwOnMissingOrMismatch)
            {
                throw new ValidationException(nameof(activity.Currency),
                    $"Currency mismatch: Billable activity currency '{activity.Currency}' does not match rate card agreement currency '{preSchedule.Currency}'.");
            }
            return new RateActivityExecutionOutcome(RateExecutionStatus.CurrencyMismatch, activity, reason);
        }

        var outcome = await ExecuteWithRateScheduleLockAsync(
            context,
            activity.ClientId,
            async () =>
            {
                var (sched, line) = await rateCardService.GetEffectiveRateLineAsync(
                    activity.ClientId,
                    activity.FacilityId,
                    activity.ActivityType,
                    activity.OccurredAtUtc,
                    activity.Currency,
                    cancellationToken);
                return line != null ? sched : null;
            },
            activity.OccurredAtUtc,
            async freshSchedule =>
            {
                await context.ReloadTrackedEntityIfUnchangedAsync(activity, cancellationToken);

                if (activity.Status == BillableActivityStatus.Rated)
                {
                    return new RateActivityExecutionOutcome(RateExecutionStatus.AlreadyRated, activity);
                }

                if (activity.Status is BillableActivityStatus.Invoiced or BillableActivityStatus.Cancelled)
                {
                    if (throwOnMissingOrMismatch)
                    {
                        throw new InvalidDomainStateException($"Cannot rate a {activity.Status} billable activity.");
                    }
                    return new RateActivityExecutionOutcome(RateExecutionStatus.Skipped, activity);
                }

                if (!string.Equals(freshSchedule.Currency, activity.Currency, StringComparison.OrdinalIgnoreCase))
                {
                    var reason = $"Currency mismatch: Activity currency '{activity.Currency}' vs RateCard currency '{freshSchedule.Currency}'.";
                    if (throwOnMissingOrMismatch)
                    {
                        throw new ValidationException(nameof(activity.Currency), reason);
                    }
                    return new RateActivityExecutionOutcome(RateExecutionStatus.CurrencyMismatch, activity, reason);
                }

                var freshLine = freshSchedule.FindLine(activity.ActivityType);
                if (freshLine == null)
                {
                    var reason = $"No effective commercial rate found for {activity.ActivityType} at facility {activity.FacilityId} on {activity.OccurredAtUtc:yyyy-MM-dd}.";
                    if (throwOnMissingOrMismatch)
                    {
                        throw new InvalidDomainStateException(reason);
                    }
                    return new RateActivityExecutionOutcome(RateExecutionStatus.MissingRate, activity, reason);
                }

                var ratingResult = freshLine.CalculateRating(activity.Quantity);

                activity.Rate(
                    unitPrice: ratingResult.UnitPrice,
                    totalAmount: ratingResult.TotalAmount,
                    currency: freshSchedule.Currency,
                    rateCardId: freshSchedule.RateCardId,
                    rateCardTierId: ratingResult.MatchedTierId,
                    rateCardVersion: freshSchedule.Version,
                    ratedByUserId: ratedByUserId,
                    ratedAtUtc: DateTime.UtcNow,
                    rateCardScheduleId: freshSchedule.Id);

                await context.SaveChangesAsync(cancellationToken);

                return new RateActivityExecutionOutcome(RateExecutionStatus.Rated, activity);
            },
            cancellationToken);

        if (!outcome.FoundSchedule)
        {
            var reason = $"No effective commercial rate found for {activity.ActivityType} at facility {activity.FacilityId} on {activity.OccurredAtUtc:yyyy-MM-dd}.";
            if (throwOnMissingOrMismatch)
            {
                throw new InvalidDomainStateException(reason);
            }
            return new RateActivityExecutionOutcome(RateExecutionStatus.MissingRate, activity, reason);
        }

        return outcome.Result;
    }
}
