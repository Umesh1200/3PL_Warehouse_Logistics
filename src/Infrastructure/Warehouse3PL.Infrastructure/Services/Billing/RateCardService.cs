using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Entities.Billing;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;

namespace Warehouse3PL.Infrastructure.Services.Billing;

/// <summary>
/// Authoritative implementation of commercial RateCard management, effective dating, schedule overlap enforcement,
/// and facility override precedence resolution.
/// DB-SPEC-3PL-2026 Phase 5.1 Client Rate Cards &amp; Agreement Schedules.
/// </summary>
public class RateCardService : IRateCardService
{
    private readonly IApplicationDbContext _context;
    private readonly ITenantProvider _tenantProvider;
    private readonly ILogger<RateCardService> _logger;

    public RateCardService(
        IApplicationDbContext context,
        ITenantProvider tenantProvider,
        ILogger<RateCardService> logger)
    {
        _context = context;
        _tenantProvider = tenantProvider;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<RateCard> CreateRateCardAsync(
        Guid clientId,
        string rateCardCode,
        string name,
        string currency,
        Guid? defaultFacilityId = null,
        string? description = null,
        CancellationToken cancellationToken = default)
    {
        ValidateTenantAccess(clientId);

        if (string.IsNullOrWhiteSpace(rateCardCode))
        {
            throw new ValidationException(nameof(rateCardCode), "Rate card code is required.");
        }

        var normalizedCode = rateCardCode.Trim().ToUpperInvariant();

        var codeExists = await _context.RateCards
            .AnyAsync(rc => rc.ClientId == clientId && rc.RateCardCode == normalizedCode, cancellationToken);

        if (codeExists)
        {
            throw new InvalidDomainStateException($"A rate card with code '{normalizedCode}' already exists for client '{clientId}'.");
        }

        var rateCard = RateCard.Create(clientId, normalizedCode, name, currency, defaultFacilityId, description);

        _context.RateCards.Add(rateCard);
        await _context.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Created RateCard '{Code}' (ID: {Id}) for Client '{ClientId}'.",
            rateCard.RateCardCode, rateCard.Id, clientId);

        return rateCard;
    }

    /// <inheritdoc />
    public async Task<RateCardSchedule> AddScheduleAsync(
        Guid rateCardId,
        Guid? facilityId,
        DateTime effectiveFromUtc,
        DateTime? effectiveToUtc,
        decimal? minimumMonthlySpend = null,
        string? notes = null,
        CancellationToken cancellationToken = default)
    {
        var rateCard = await _context.RateCards
            .Include(rc => rc.Schedules)
            .FirstOrDefaultAsync(rc => rc.Id == rateCardId, cancellationToken);

        if (rateCard == null)
        {
            throw new EntityNotFoundException(nameof(RateCard), rateCardId);
        }

        ValidateTenantAccess(rateCard.ClientId);

        if (rateCard.Status is RateCardStatus.Archived or RateCardStatus.Superceded)
        {
            throw new InvalidDomainStateException($"Cannot add schedule to a {rateCard.Status} rate card.");
        }

        if (rateCard.DefaultFacilityId.HasValue && facilityId.HasValue && facilityId.Value != rateCard.DefaultFacilityId.Value)
        {
            throw new InvalidDomainStateException(
                $"Schedule facility '{facilityId.Value}' conflicts with rate card default facility '{rateCard.DefaultFacilityId.Value}'.");
        }

        return await _context.ExecuteInTransactionAsync(async () =>
        {
            await using var scopeLock = await _context.AcquireScopedIdempotencyLockAsync(
                "RATE_CARD_SCHEDULE",
                rateCard.ClientId,
                $"{facilityId?.ToString() ?? "ALL"}:{rateCard.Currency}",
                cancellationToken);

            // Check for active schedule overlaps for the exact client and facility scope across the database
            var overlappingActive = await _context.RateCardSchedules
                .Where(s =>
                    s.ClientId == rateCard.ClientId &&
                    s.FacilityId == facilityId &&
                    s.Status == RateCardStatus.Active &&
                    s.Currency == rateCard.Currency)
                .ToListAsync(cancellationToken);

            var queryEnd = effectiveToUtc ?? DateTime.MaxValue;
            var hasOverlap = overlappingActive.Any(s =>
            {
                var sEnd = s.EffectiveToUtc ?? DateTime.MaxValue;
                return s.EffectiveFromUtc <= queryEnd && sEnd >= effectiveFromUtc;
            });

            if (hasOverlap)
            {
                throw new InvalidDomainStateException(
                    $"Cannot add schedule: date interval [{effectiveFromUtc:yyyy-MM-dd} to {effectiveToUtc:yyyy-MM-dd}] " +
                    $"overlaps with an existing active schedule for facility scope '{(facilityId.HasValue ? facilityId.Value.ToString() : "Client-Wide")}'.");
            }

            var schedule = rateCard.AddSchedule(facilityId, effectiveFromUtc, effectiveToUtc, minimumMonthlySpend, notes);

            _context.RateCardSchedules.Add(schedule);
            await _context.SaveChangesAsync(cancellationToken);

            _logger.LogInformation("Added schedule v{Version} (ID: {Id}) to RateCard '{Code}'.",
                schedule.Version, schedule.Id, rateCard.RateCardCode);

            return schedule;
        }, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<RateCardLine> AddLineAsync(
        Guid scheduleId,
        BillableActivityType activityType,
        string unitOfMeasure,
        RateModelType rateModel,
        PricingTierCalculationModel tierModel,
        decimal baseRate,
        decimal? minimumCharge = null,
        IEnumerable<(int TierIndex, decimal MinQuantity, decimal? MaxQuantity, decimal UnitPrice)>? tiers = null,
        CancellationToken cancellationToken = default)
    {
        var schedule = await _context.RateCardSchedules
            .Include(s => s.Lines)
                .ThenInclude(l => l.Tiers)
            .FirstOrDefaultAsync(s => s.Id == scheduleId, cancellationToken);

        if (schedule == null)
        {
            throw new EntityNotFoundException(nameof(RateCardSchedule), scheduleId);
        }

        ValidateTenantAccess(schedule.ClientId);

        if (schedule.Status is RateCardStatus.Archived or RateCardStatus.Superceded)
        {
            throw new InvalidDomainStateException($"Cannot add pricing lines to a {schedule.Status} schedule.");
        }

        if (schedule.Status == RateCardStatus.Active &&
            await _context.BillableActivities.AnyAsync(a => a.RateCardScheduleId == scheduleId, cancellationToken))
        {
            throw new InvalidDomainStateException(
                $"Cannot modify active schedule v{schedule.Version} because it is already referenced by historical billable activities.");
        }

        var line = schedule.AddLine(activityType, unitOfMeasure, rateModel, tierModel, baseRate, minimumCharge);

        if (tiers != null)
        {
            foreach (var t in tiers)
            {
                line.AddTier(t.TierIndex, t.MinQuantity, t.MaxQuantity, t.UnitPrice);
            }
        }

        _context.RateCardLines.Add(line);
        await _context.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Added rate line for ActivityType '{ActivityType}' to Schedule '{ScheduleId}'.",
            activityType, scheduleId);

        return line;
    }

    /// <inheritdoc />
    public async Task<RateCard> ActivateRateCardAsync(Guid rateCardId, CancellationToken cancellationToken = default)
    {
        var rateCard = await _context.RateCards.FirstOrDefaultAsync(rc => rc.Id == rateCardId, cancellationToken);
        if (rateCard == null)
        {
            throw new EntityNotFoundException(nameof(RateCard), rateCardId);
        }

        ValidateTenantAccess(rateCard.ClientId);
        rateCard.Activate();

        await _context.SaveChangesAsync(cancellationToken);
        _logger.LogInformation("Activated RateCard '{Code}' (ID: {Id}).", rateCard.RateCardCode, rateCard.Id);

        return rateCard;
    }

    /// <inheritdoc />
    public async Task<RateCardSchedule> ActivateScheduleAsync(Guid scheduleId, CancellationToken cancellationToken = default)
    {
        var schedule = await _context.RateCardSchedules
            .Include(s => s.RateCard)
            .FirstOrDefaultAsync(s => s.Id == scheduleId, cancellationToken);

        if (schedule == null)
        {
            throw new EntityNotFoundException(nameof(RateCardSchedule), scheduleId);
        }

        ValidateTenantAccess(schedule.ClientId);

        if (schedule.RateCard.Status is RateCardStatus.Archived or RateCardStatus.Superceded)
        {
            throw new InvalidDomainStateException($"Cannot activate schedule v{schedule.Version}: parent rate card is {schedule.RateCard.Status}.");
        }

        return await _context.ExecuteInTransactionAsync(async () =>
        {
            await using var scopeLock = await _context.AcquireScopedIdempotencyLockAsync(
                "RATE_CARD_SCHEDULE",
                schedule.ClientId,
                $"{schedule.FacilityId?.ToString() ?? "ALL"}:{schedule.Currency}",
                cancellationToken);

            // Re-verify no overlapping active schedule exists under lock
            var queryEnd = schedule.EffectiveToUtc ?? DateTime.MaxValue;
            var existingOverlaps = await _context.RateCardSchedules
                .Where(s =>
                    s.Id != scheduleId &&
                    s.ClientId == schedule.ClientId &&
                    s.FacilityId == schedule.FacilityId &&
                    s.Status == RateCardStatus.Active &&
                    s.Currency == schedule.Currency)
                .ToListAsync(cancellationToken);

            var hasOverlap = existingOverlaps.Any(s =>
            {
                var sEnd = s.EffectiveToUtc ?? DateTime.MaxValue;
                return s.EffectiveFromUtc <= queryEnd && sEnd >= schedule.EffectiveFromUtc;
            });

            if (hasOverlap)
            {
                throw new InvalidDomainStateException(
                    $"Cannot activate schedule v{schedule.Version}: overlaps with an already active schedule for the same scope.");
            }

            schedule.Activate();
            await _context.SaveChangesAsync(cancellationToken);

            _logger.LogInformation("Activated Schedule v{Version} (ID: {Id}).", schedule.Version, schedule.Id);
            return schedule;
        }, cancellationToken);
    }

    /// <inheritdoc />
    public Task<RateCardSchedule?> GetEffectiveScheduleAsync(
        Guid clientId,
        Guid? facilityId,
        DateTime occurredAtUtc,
        string currency = "USD",
        CancellationToken cancellationToken = default)
        => GetEffectiveScheduleAsync(clientId, facilityId, occurredAtUtc, currency, requireFacilitySpecific: false, cancellationToken);

    /// <inheritdoc />
    public async Task<RateCardSchedule?> GetEffectiveScheduleAsync(
        Guid clientId,
        Guid? facilityId,
        DateTime occurredAtUtc,
        string currency,
        bool requireFacilitySpecific,
        CancellationToken cancellationToken = default)
    {
        ValidateTenantAccess(clientId);

        if (requireFacilitySpecific && (!facilityId.HasValue || facilityId.Value == Guid.Empty))
        {
            throw new ValidationException(nameof(facilityId), "FacilityId is required when facility-specific pricing is mandated.");
        }

        var normalizedCurrency = string.IsNullOrWhiteSpace(currency) ? "USD" : currency.Trim().ToUpperInvariant();

        // Load candidate active schedules for the client, active rate card, and currency
        var activeSchedules = await _context.RateCardSchedules
            .Include(s => s.RateCard)
            .Include(s => s.Lines)
                .ThenInclude(l => l.Tiers)
            .Where(s =>
                s.ClientId == clientId &&
                s.Status == RateCardStatus.Active &&
                s.RateCard.Status == RateCardStatus.Active &&
                s.Currency == normalizedCurrency &&
                s.EffectiveFromUtc <= occurredAtUtc &&
                (!s.EffectiveToUtc.HasValue || s.EffectiveToUtc.Value >= occurredAtUtc))
            .OrderByDescending(s => s.Version)
            .ToListAsync(cancellationToken);

        // 1. Facility-specific override (or facility-bound RateCard.DefaultFacilityId)
        if (facilityId.HasValue)
        {
            var facilitySchedule = activeSchedules.FirstOrDefault(s =>
                s.FacilityId == facilityId.Value ||
                (!s.FacilityId.HasValue && s.RateCard.DefaultFacilityId == facilityId.Value));
            if (facilitySchedule != null)
            {
                return facilitySchedule;
            }
        }

        if (requireFacilitySpecific)
        {
            throw new InvalidDomainStateException(
                $"No active facility-specific rate card schedule exists for Client '{clientId}', Facility '{facilityId}' at '{occurredAtUtc:O}' ({normalizedCurrency}).");
        }

        // 2. Client-wide fallback (only schedules not bound to another facility)
        var clientWideSchedule = activeSchedules.FirstOrDefault(s =>
            s.FacilityId == null &&
            s.RateCard.DefaultFacilityId == null);
        return clientWideSchedule;
    }

    /// <inheritdoc />
    public Task<(RateCardSchedule? Schedule, RateCardLine? Line)> GetEffectiveRateLineAsync(
        Guid clientId,
        Guid? facilityId,
        BillableActivityType activityType,
        DateTime occurredAtUtc,
        string currency = "USD",
        CancellationToken cancellationToken = default)
        => GetEffectiveRateLineAsync(clientId, facilityId, activityType, occurredAtUtc, currency, requireFacilitySpecific: false, cancellationToken);

    /// <inheritdoc />
    public async Task<(RateCardSchedule? Schedule, RateCardLine? Line)> GetEffectiveRateLineAsync(
        Guid clientId,
        Guid? facilityId,
        BillableActivityType activityType,
        DateTime occurredAtUtc,
        string currency,
        bool requireFacilitySpecific,
        CancellationToken cancellationToken = default)
    {
        ValidateTenantAccess(clientId);

        if (requireFacilitySpecific && (!facilityId.HasValue || facilityId.Value == Guid.Empty))
        {
            throw new ValidationException(nameof(facilityId), "FacilityId is required when facility-specific pricing is mandated.");
        }

        var normalizedCurrency = string.IsNullOrWhiteSpace(currency) ? "USD" : currency.Trim().ToUpperInvariant();

        var activeSchedules = await _context.RateCardSchedules
            .Include(s => s.RateCard)
            .Include(s => s.Lines)
                .ThenInclude(l => l.Tiers)
            .Where(s =>
                s.ClientId == clientId &&
                s.Status == RateCardStatus.Active &&
                s.RateCard.Status == RateCardStatus.Active &&
                s.Currency == normalizedCurrency &&
                s.EffectiveFromUtc <= occurredAtUtc &&
                (!s.EffectiveToUtc.HasValue || s.EffectiveToUtc.Value >= occurredAtUtc))
            .OrderByDescending(s => s.Version)
            .ToListAsync(cancellationToken);

        // Level 1: Exact client + facility + activity match (including facility-bound RateCard)
        if (facilityId.HasValue)
        {
            var facilitySchedule = activeSchedules.FirstOrDefault(s =>
                s.FacilityId == facilityId.Value ||
                (!s.FacilityId.HasValue && s.RateCard.DefaultFacilityId == facilityId.Value));
            if (facilitySchedule != null)
            {
                var facilityLine = facilitySchedule.FindLine(activityType);
                if (facilityLine != null)
                {
                    return (facilitySchedule, facilityLine);
                }

                if (requireFacilitySpecific)
                {
                    throw new InvalidDomainStateException(
                        $"Facility-specific schedule v{facilitySchedule.Version} for Facility '{facilityId}' does not define a rate for '{activityType}'.");
                }
            }
            else if (requireFacilitySpecific)
            {
                throw new InvalidDomainStateException(
                    $"No active facility-specific rate card schedule exists for Client '{clientId}', Facility '{facilityId}' at '{occurredAtUtc:O}' ({normalizedCurrency}).");
            }
        }

        // Level 2: Client-wide activity rate fallback (only schedules not bound to another facility)
        var clientWideSchedule = activeSchedules.FirstOrDefault(s =>
            s.FacilityId == null &&
            s.RateCard.DefaultFacilityId == null);
        if (clientWideSchedule != null)
        {
            var clientLine = clientWideSchedule.FindLine(activityType);
            if (clientLine != null)
            {
                return (clientWideSchedule, clientLine);
            }
        }

        // Level 3: Missing rate configuration
        return (null, null);
    }

    public async Task<RateCard> SupercedeRateCardAsync(Guid rateCardId, CancellationToken cancellationToken = default)
    {
        var rateCard = await _context.RateCards.FirstOrDefaultAsync(rc => rc.Id == rateCardId, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(RateCard), rateCardId);
        ValidateTenantAccess(rateCard.ClientId);
        rateCard.Supercede();
        await _context.SaveChangesAsync(cancellationToken);
        return rateCard;
    }

    public async Task<RateCard> ArchiveRateCardAsync(Guid rateCardId, CancellationToken cancellationToken = default)
    {
        var rateCard = await _context.RateCards.FirstOrDefaultAsync(rc => rc.Id == rateCardId, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(RateCard), rateCardId);
        ValidateTenantAccess(rateCard.ClientId);
        rateCard.Archive();
        await _context.SaveChangesAsync(cancellationToken);
        return rateCard;
    }

    public async Task<RateCardSchedule> ExpireScheduleAsync(Guid scheduleId, DateTime expiredAtUtc, CancellationToken cancellationToken = default)
    {
        var schedule = await _context.RateCardSchedules.FirstOrDefaultAsync(s => s.Id == scheduleId, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(RateCardSchedule), scheduleId);
        ValidateTenantAccess(schedule.ClientId);
        schedule.Expire(expiredAtUtc);
        await _context.SaveChangesAsync(cancellationToken);
        return schedule;
    }

    public async Task<RateCardSchedule> SupercedeScheduleAsync(Guid scheduleId, DateTime? supercededAtUtc = null, CancellationToken cancellationToken = default)
    {
        var schedule = await _context.RateCardSchedules.FirstOrDefaultAsync(s => s.Id == scheduleId, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(RateCardSchedule), scheduleId);
        ValidateTenantAccess(schedule.ClientId);
        schedule.Supercede(supercededAtUtc);
        await _context.SaveChangesAsync(cancellationToken);
        return schedule;
    }

    public async Task<RateCardSchedule> ArchiveScheduleAsync(Guid scheduleId, CancellationToken cancellationToken = default)
    {
        var schedule = await _context.RateCardSchedules.FirstOrDefaultAsync(s => s.Id == scheduleId, cancellationToken)
            ?? throw new EntityNotFoundException(nameof(RateCardSchedule), scheduleId);
        ValidateTenantAccess(schedule.ClientId);
        schedule.Archive();
        await _context.SaveChangesAsync(cancellationToken);
        return schedule;
    }

    private void ValidateTenantAccess(Guid clientId)
    {
        if (_tenantProvider.TenantId.HasValue &&
            !_tenantProvider.BypassTenantFilter &&
            _tenantProvider.TenantId.Value != clientId)
        {
            throw new UnauthorizedException("Unauthorized cross-tenant commercial rate card operation.");
        }
    }
}

