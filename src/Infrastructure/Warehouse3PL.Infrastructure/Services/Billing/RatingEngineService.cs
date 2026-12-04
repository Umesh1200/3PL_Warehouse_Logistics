using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Entities.Billing;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Infrastructure.Services.Billing;

/// <summary>
/// Authoritative calculation and commercial rating engine.
/// Evaluates PendingRating billable activities against contractual rate cards, volume tiers,
/// facility overrides, and contractual spend commitments, applying an immutable commercial snapshot.
/// DB-SPEC-3PL-2026 Phase 5.1 Client Rate Cards &amp; Agreement Schedules.
/// </summary>
public class RatingEngineService : IRatingEngineService
{
    private readonly IApplicationDbContext _context;
    private readonly IRateCardService _rateCardService;
    private readonly ITenantProvider _tenantProvider;
    private readonly ILogger<RatingEngineService> _logger;

    public RatingEngineService(
        IApplicationDbContext context,
        IRateCardService rateCardService,
        ITenantProvider tenantProvider,
        ILogger<RatingEngineService> logger)
    {
        _context = context;
        _rateCardService = rateCardService;
        _tenantProvider = tenantProvider;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<BillableActivity> RateActivityAsync(
        Guid activityId,
        Guid? ratedByUserId = null,
        CancellationToken cancellationToken = default)
    {
        var activity = await _context.BillableActivities
            .FirstOrDefaultAsync(a => a.Id == activityId, cancellationToken);

        if (activity == null)
        {
            throw new EntityNotFoundException(nameof(BillableActivity), activityId);
        }

        ValidateTenantAccess(activity.ClientId);

        // Idempotency: If activity is already Rated, return existing immutable snapshot without re-rating
        if (activity.Status == BillableActivityStatus.Rated)
        {
            _logger.LogInformation("Activity '{ActivityId}' is already rated. Preserving historical pricing snapshot.", activityId);
            return activity;
        }

        var outcome = await CommercialRatingExecutor.RateSingleActivityAsync(
            _context,
            _rateCardService,
            activity,
            ratedByUserId,
            throwOnMissingOrMismatch: true,
            cancellationToken);

        _logger.LogInformation(
            "Successfully rated Activity '{ActivityId}' ({ActivityType}, Qty: {Qty}) -> UnitPrice: {UnitPrice:F4}, Total: {Total:F2} {Currency} via Schedule '{ScheduleId}' v{Version}.",
            outcome.Activity.Id, outcome.Activity.ActivityType, outcome.Activity.Quantity,
            outcome.Activity.UnitPrice, outcome.Activity.TotalAmount, outcome.Activity.Currency,
            outcome.Activity.RateCardScheduleId, outcome.Activity.RateCardVersion);

        return outcome.Activity;
    }

    /// <inheritdoc />
    public async Task<RatingBatchResult> RateActivitiesBatchAsync(
        Guid clientId,
        Guid? facilityId = null,
        Guid? billingPeriodId = null,
        Guid? ratedByUserId = null,
        CancellationToken cancellationToken = default)
    {
        ValidateTenantAccess(clientId);

        Guid? effectiveFacilityId = facilityId;
        if (billingPeriodId.HasValue)
        {
            var period = await _context.BillingPeriods
                .AsNoTracking()
                .FirstOrDefaultAsync(p => p.Id == billingPeriodId.Value, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(BillingPeriod), billingPeriodId.Value);

            if (period.ClientId != clientId)
            {
                throw new UnauthorizedException("Specified billing period belongs to a different client tenant.");
            }

            if (period.FacilityId.HasValue)
            {
                if (facilityId.HasValue && facilityId.Value != period.FacilityId.Value)
                {
                    throw new ValidationException(nameof(facilityId), $"Facility '{facilityId.Value}' does not match BillingPeriod '{period.PeriodCode}' facility '{period.FacilityId.Value}'.");
                }
                effectiveFacilityId = period.FacilityId.Value;
            }
        }

        var query = _context.BillableActivities
            .Where(a => a.ClientId == clientId && a.Status == BillableActivityStatus.PendingRating);

        if (effectiveFacilityId.HasValue)
        {
            query = query.Where(a => a.FacilityId == effectiveFacilityId.Value);
        }

        if (billingPeriodId.HasValue)
        {
            query = query.Where(a => a.BillingPeriodId == billingPeriodId.Value);
        }

        var pendingActivities = await query
            .OrderBy(a => a.OccurredAtUtc)
            .ThenBy(a => a.Id)
            .ToListAsync(cancellationToken);

        var result = new RatingBatchResult
        {
            TotalActivitiesFound = pendingActivities.Count
        };

        if (pendingActivities.Count == 0)
        {
            return result;
        }

        // Pre-lock discovery & missing-rate/currency filtering so we only lock required rate cards/scopes
        var preSkippedCount = 0;
        var preMissingDetails = new List<MissingRateDetail>();
        var candidateActivities = new List<(BillableActivity Activity, RateCardSchedule Schedule)>();

        foreach (var activity in pendingActivities)
        {
            if (activity.Status != BillableActivityStatus.PendingRating)
            {
                preSkippedCount++;
                continue;
            }

            var (schedule, line) = await _rateCardService.GetEffectiveRateLineAsync(
                activity.ClientId,
                activity.FacilityId,
                activity.ActivityType,
                activity.OccurredAtUtc,
                activity.Currency,
                cancellationToken);

            if (schedule == null || line == null)
            {
                preMissingDetails.Add(new MissingRateDetail
                {
                    ActivityId = activity.Id,
                    ActivityType = activity.ActivityType.ToString(),
                    FacilityId = activity.FacilityId,
                    OccurredAtUtc = activity.OccurredAtUtc,
                    Reason = $"No effective commercial rate found for {activity.ActivityType} at facility {activity.FacilityId} on {activity.OccurredAtUtc:yyyy-MM-dd}."
                });
                continue;
            }

            if (!string.Equals(schedule.Currency, activity.Currency, StringComparison.OrdinalIgnoreCase))
            {
                preMissingDetails.Add(new MissingRateDetail
                {
                    ActivityId = activity.Id,
                    ActivityType = activity.ActivityType.ToString(),
                    FacilityId = activity.FacilityId,
                    OccurredAtUtc = activity.OccurredAtUtc,
                    Reason = $"Currency mismatch: Activity currency '{activity.Currency}' vs RateCard currency '{schedule.Currency}'."
                });
                continue;
            }

            candidateActivities.Add((activity, schedule));
        }

        if (candidateActivities.Count == 0)
        {
            result.SkippedCount = preSkippedCount;
            result.MissingRateCount = preMissingDetails.Count;
            result.MissingRateDetails.AddRange(preMissingDetails);
            return result;
        }

        const int maxPrecedenceRetries = 3;
        var hasCallerTransaction = _context.HasActiveTransaction;

        for (var attempt = 0; attempt < maxPrecedenceRetries; attempt++)
        {
            var distinctRateCardIds = candidateActivities
                .Select(x => x.Schedule.RateCardId)
                .Distinct()
                .OrderBy(id => id)
                .ToList();

            var distinctScopes = candidateActivities
                .Select(x => (
                    ScopeKey: (x.Schedule.FacilityId ?? x.Schedule.RateCard?.DefaultFacilityId)?.ToString("N") ?? "ALL",
                    Currency: x.Schedule.Currency))
                .Distinct()
                .OrderBy(x => x.ScopeKey, StringComparer.Ordinal)
                .ThenBy(x => x.Currency, StringComparer.Ordinal)
                .ToList();

            var lockedRateCardSet = distinctRateCardIds.ToHashSet();
            var lockedScopeSet = distinctScopes.ToHashSet();

            var txOutcome = await _context.ExecuteInTransactionAsync(async () =>
            {
                var heldLocks = new List<IAsyncDisposable>(distinctRateCardIds.Count + distinctScopes.Count);
                try
                {
                    // Deterministic global lock order: all RATE_CARD_AGGREGATE (sorted by RateCardId) -> all RATE_CARD_SCHEDULE (sorted by ScopeKey, Currency)
                    foreach (var rcId in distinctRateCardIds)
                    {
                        heldLocks.Add(await _context.AcquireScopedIdempotencyLockAsync(
                            "RATE_CARD_AGGREGATE", clientId, rcId.ToString("N"), cancellationToken));
                    }

                    foreach (var scope in distinctScopes)
                    {
                        heldLocks.Add(await _context.AcquireScopedIdempotencyLockAsync(
                            "RATE_CARD_SCHEDULE", clientId, $"{scope.ScopeKey}:{scope.Currency}", cancellationToken));
                    }

                    var validatedPlans = new List<(BillableActivity Activity, RateCardSchedule Schedule, RateCardLine Line)>();
                    var postMissingDetails = new List<MissingRateDetail>(preMissingDetails);
                    var postSkippedCount = preSkippedCount;
                    var updatedCandidates = new List<(BillableActivity Activity, RateCardSchedule Schedule)>();
                    var precedenceChanged = false;

                    foreach (var (activity, _) in candidateActivities)
                    {
                        await _context.ReloadTrackedEntityIfUnchangedAsync(activity, cancellationToken);

                        if (activity.Status != BillableActivityStatus.PendingRating)
                        {
                            postSkippedCount++;
                            continue;
                        }

                        var (authSchedule, authLine) = await _rateCardService.GetEffectiveRateLineAsync(
                            activity.ClientId,
                            activity.FacilityId,
                            activity.ActivityType,
                            activity.OccurredAtUtc,
                            activity.Currency,
                            cancellationToken);

                        if (authSchedule == null || authLine == null)
                        {
                            postMissingDetails.Add(new MissingRateDetail
                            {
                                ActivityId = activity.Id,
                                ActivityType = activity.ActivityType.ToString(),
                                FacilityId = activity.FacilityId,
                                OccurredAtUtc = activity.OccurredAtUtc,
                                Reason = $"No effective commercial rate found for {activity.ActivityType} at facility {activity.FacilityId} on {activity.OccurredAtUtc:yyyy-MM-dd}."
                            });
                            continue;
                        }

                        if (!string.Equals(authSchedule.Currency, activity.Currency, StringComparison.OrdinalIgnoreCase))
                        {
                            postMissingDetails.Add(new MissingRateDetail
                            {
                                ActivityId = activity.Id,
                                ActivityType = activity.ActivityType.ToString(),
                                FacilityId = activity.FacilityId,
                                OccurredAtUtc = activity.OccurredAtUtc,
                                Reason = $"Currency mismatch: Activity currency '{activity.Currency}' vs RateCard currency '{authSchedule.Currency}'."
                            });
                            continue;
                        }

                        var authScopeKey = (authSchedule.FacilityId ?? authSchedule.RateCard?.DefaultFacilityId)?.ToString("N") ?? "ALL";
                        if (!lockedRateCardSet.Contains(authSchedule.RateCardId) ||
                            !lockedScopeSet.Contains((authScopeKey, authSchedule.Currency)))
                        {
                            precedenceChanged = true;
                        }

                        updatedCandidates.Add((activity, authSchedule));
                        validatedPlans.Add((activity, authSchedule, authLine));
                    }

                    if (precedenceChanged)
                    {
                        if (!hasCallerTransaction && attempt < maxPrecedenceRetries - 1)
                        {
                            return (Retry: true, UpdatedCandidates: updatedCandidates, Skipped: 0, Missing: (List<MissingRateDetail>?)null, RatedIds: (List<Guid>?)null, TotalAmount: 0m);
                        }

                        throw new InvalidDomainStateException(
                            $"Effective rate schedule precedence changed during batch rating for Client '{clientId}'.");
                    }

                    var ratedIds = new List<Guid>(validatedPlans.Count);
                    var totalRatedAmount = 0m;
                    var ratedAtUtc = DateTime.UtcNow;

                    foreach (var (activity, schedule, line) in validatedPlans)
                    {
                        var ratingResult = line.CalculateRating(activity.Quantity);

                        activity.Rate(
                            unitPrice: ratingResult.UnitPrice,
                            totalAmount: ratingResult.TotalAmount,
                            currency: schedule.Currency,
                            rateCardId: schedule.RateCardId,
                            rateCardTierId: ratingResult.MatchedTierId,
                            rateCardVersion: schedule.Version,
                            ratedByUserId: ratedByUserId,
                            ratedAtUtc: ratedAtUtc,
                            rateCardScheduleId: schedule.Id);

                        ratedIds.Add(activity.Id);
                        totalRatedAmount += ratingResult.TotalAmount;
                    }

                    await _context.SaveChangesAsync(cancellationToken);

                    return (Retry: false, UpdatedCandidates: updatedCandidates, Skipped: postSkippedCount, Missing: postMissingDetails, RatedIds: ratedIds, TotalAmount: totalRatedAmount);
                }
                finally
                {
                    for (var i = heldLocks.Count - 1; i >= 0; i--)
                    {
                        await heldLocks[i].DisposeAsync();
                    }
                }
            }, cancellationToken);

            if (txOutcome.Retry)
            {
                candidateActivities = txOutcome.UpdatedCandidates;
                continue;
            }

            result.SkippedCount = txOutcome.Skipped;
            result.MissingRateCount = txOutcome.Missing!.Count;
            result.MissingRateDetails.AddRange(txOutcome.Missing);
            result.SuccessfullyRatedCount = txOutcome.RatedIds!.Count;
            result.TotalRatedAmount = txOutcome.TotalAmount;
            result.RatedActivityIds.AddRange(txOutcome.RatedIds);
            break;
        }

        _logger.LogInformation(
            "Batch rating complete for Client '{ClientId}'. Found: {Found}, Rated: {Rated}, Missing: {Missing}, Total: {Total:F2}.",
            clientId, result.TotalActivitiesFound, result.SuccessfullyRatedCount, result.MissingRateCount, result.TotalRatedAmount);

        return result;
    }

    private void ValidateTenantAccess(Guid clientId)
    {
        if (_tenantProvider.TenantId.HasValue &&
            !_tenantProvider.BypassTenantFilter &&
            _tenantProvider.TenantId.Value != clientId)
        {
            throw new UnauthorizedException("Unauthorized cross-tenant commercial rating operation.");
        }
    }
}

