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

        foreach (var activity in pendingActivities)
        {
            var outcome = await CommercialRatingExecutor.RateSingleActivityAsync(
                _context,
                _rateCardService,
                activity,
                ratedByUserId,
                throwOnMissingOrMismatch: false,
                cancellationToken);

            switch (outcome.Status)
            {
                case RateExecutionStatus.Rated:
                    result.SuccessfullyRatedCount++;
                    result.TotalRatedAmount += outcome.Activity.TotalAmount ?? 0m;
                    result.RatedActivityIds.Add(outcome.Activity.Id);
                    break;
                case RateExecutionStatus.AlreadyRated:
                case RateExecutionStatus.Skipped:
                    result.SkippedCount++;
                    break;
                case RateExecutionStatus.MissingRate:
                case RateExecutionStatus.CurrencyMismatch:
                    result.MissingRateCount++;
                    result.MissingRateDetails.Add(new MissingRateDetail
                    {
                        ActivityId = outcome.Activity.Id,
                        ActivityType = outcome.Activity.ActivityType.ToString(),
                        FacilityId = outcome.Activity.FacilityId,
                        OccurredAtUtc = outcome.Activity.OccurredAtUtc,
                        Reason = outcome.FailureReason ?? $"No effective commercial rate found for {outcome.Activity.ActivityType}."
                    });
                    break;
            }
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

