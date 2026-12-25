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
        var header = await _context.RateCards
            .AsNoTracking()
            .Where(rc => rc.Id == rateCardId)
            .Select(rc => new { rc.Id, rc.ClientId, rc.DefaultFacilityId, rc.Currency, rc.Status })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(RateCard), rateCardId);

        ValidateTenantAccess(header.ClientId);

        if (header.Status is RateCardStatus.Archived or RateCardStatus.Superceded)
        {
            throw new InvalidDomainStateException($"Cannot add schedule to a {header.Status} rate card.");
        }

        if (header.DefaultFacilityId.HasValue && facilityId.HasValue && facilityId.Value != header.DefaultFacilityId.Value)
        {
            throw new InvalidDomainStateException(
                $"Schedule facility '{facilityId.Value}' conflicts with rate card default facility '{header.DefaultFacilityId.Value}'.");
        }

        var effectiveFacilityScope = facilityId ?? header.DefaultFacilityId;

        return await _context.ExecuteInTransactionAsync(async () =>
        {
            // Deterministic lock order: Level 1 (RateCard aggregate) -> Level 2 (Effective facility/currency scope)
            await using var aggregateLock = await _context.AcquireScopedIdempotencyLockAsync(
                "RATE_CARD_AGGREGATE",
                header.ClientId,
                header.Id.ToString("N"),
                cancellationToken);

            await using var scopeLock = await _context.AcquireScopedIdempotencyLockAsync(
                "RATE_CARD_SCHEDULE",
                header.ClientId,
                $"{effectiveFacilityScope?.ToString("N") ?? "ALL"}:{header.Currency}",
                cancellationToken);

            // Revalidate parent rate card state and allocate next version atomically under Level 1 lock
            var lockedRateCard = await _context.RateCards
                .FirstOrDefaultAsync(rc => rc.Id == rateCardId, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(RateCard), rateCardId);
            await _context.ReloadTrackedEntityIfUnchangedAsync(lockedRateCard, cancellationToken);

            if (lockedRateCard.Status is RateCardStatus.Archived or RateCardStatus.Superceded)
            {
                throw new InvalidDomainStateException($"Cannot add schedule to a {lockedRateCard.Status} rate card.");
            }

            // Check for active schedule overlaps using normalized effective facility scope (Schedule.FacilityId ?? RateCard.DefaultFacilityId)
            var overlappingActive = await _context.RateCardSchedules
                .AsNoTracking()
                .Include(s => s.RateCard)
                .Where(s =>
                    s.ClientId == lockedRateCard.ClientId &&
                    (s.FacilityId ?? s.RateCard.DefaultFacilityId) == effectiveFacilityScope &&
                    s.Status == RateCardStatus.Active &&
                    s.Currency == lockedRateCard.Currency)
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
                    $"overlaps with an existing active schedule for facility scope '{(effectiveFacilityScope.HasValue ? effectiveFacilityScope.Value.ToString() : "Client-Wide")}'.");
            }

            var maxVersion = await _context.RateCardSchedules
                .AsNoTracking()
                .Where(s => s.RateCardId == rateCardId)
                .Select(s => (int?)s.Version)
                .MaxAsync(cancellationToken) ?? 0;

            var schedule = RateCardSchedule.Create(
                lockedRateCard.ClientId,
                lockedRateCard.Id,
                facilityId,
                maxVersion + 1,
                effectiveFromUtc,
                effectiveToUtc,
                lockedRateCard.Currency,
                minimumMonthlySpend,
                notes);

            _context.RateCardSchedules.Add(schedule);
            await _context.SaveChangesAsync(cancellationToken);

            _logger.LogInformation("Added schedule v{Version} (ID: {Id}) to RateCard '{Code}'.",
                schedule.Version, schedule.Id, lockedRateCard.RateCardCode);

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
        var header = await _context.RateCardSchedules
            .AsNoTracking()
            .Where(s => s.Id == scheduleId)
            .Select(s => new { s.Id, s.ClientId, s.RateCardId, s.FacilityId, s.Currency, DefaultFacilityId = s.RateCard.DefaultFacilityId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(RateCardSchedule), scheduleId);

        ValidateTenantAccess(header.ClientId);
        var effectiveScope = header.FacilityId ?? header.DefaultFacilityId;

        return await _context.ExecuteInTransactionAsync(async () =>
        {
            await using var aggregateLock = await _context.AcquireScopedIdempotencyLockAsync(
                "RATE_CARD_AGGREGATE", header.ClientId, header.RateCardId.ToString("N"), cancellationToken);

            await using var scopeLock = await _context.AcquireScopedIdempotencyLockAsync(
                "RATE_CARD_SCHEDULE", header.ClientId, $"{effectiveScope?.ToString("N") ?? "ALL"}:{header.Currency}", cancellationToken);

            var schedule = await _context.RateCardSchedules
                .Include(s => s.RateCard)
                .Include(s => s.Lines)
                    .ThenInclude(l => l.Tiers)
                .FirstOrDefaultAsync(s => s.Id == scheduleId, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(RateCardSchedule), scheduleId);
            await _context.ReloadTrackedEntityIfUnchangedAsync(schedule, cancellationToken);
            await _context.ReloadTrackedEntityIfUnchangedAsync(schedule.RateCard, cancellationToken);

            if (schedule.RateCard.Status is RateCardStatus.Archived or RateCardStatus.Superceded)
            {
                throw new InvalidDomainStateException($"Cannot add pricing lines: parent rate card is {schedule.RateCard.Status}.");
            }

            if (schedule.Status is RateCardStatus.Archived or RateCardStatus.Superceded)
            {
                throw new InvalidDomainStateException($"Cannot add pricing lines to a {schedule.Status} schedule.");
            }

            if (schedule.Status == RateCardStatus.Active &&
                await _context.BillableActivities.AsNoTracking().AnyAsync(a => a.RateCardScheduleId == scheduleId, cancellationToken))
            {
                throw new InvalidDomainStateException(
                    $"Cannot modify active schedule v{schedule.Version} because it is already referenced by historical billable activities.");
            }

            if (await _context.RateCardLines.AsNoTracking().AnyAsync(
                    l => l.RateCardScheduleId == scheduleId &&
                         l.ActivityType == activityType &&
                         l.UnitOfMeasure == unitOfMeasure,
                    cancellationToken))
            {
                throw new InvalidDomainStateException($"A rate line for activity type '{activityType}' ({unitOfMeasure}) already exists in schedule v{schedule.Version}.");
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
        }, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<RateCard> ActivateRateCardAsync(Guid rateCardId, CancellationToken cancellationToken = default)
    {
        var header = await _context.RateCards
            .AsNoTracking()
            .Where(rc => rc.Id == rateCardId)
            .Select(rc => new { rc.Id, rc.ClientId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(RateCard), rateCardId);

        ValidateTenantAccess(header.ClientId);

        return await _context.ExecuteInTransactionAsync(async () =>
        {
            await using var aggregateLock = await _context.AcquireScopedIdempotencyLockAsync(
                "RATE_CARD_AGGREGATE", header.ClientId, header.Id.ToString("N"), cancellationToken);

            var rateCard = await _context.RateCards.FirstOrDefaultAsync(rc => rc.Id == rateCardId, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(RateCard), rateCardId);
            await _context.ReloadTrackedEntityIfUnchangedAsync(rateCard, cancellationToken);

            rateCard.Activate();
            await _context.SaveChangesAsync(cancellationToken);
            _logger.LogInformation("Activated RateCard '{Code}' (ID: {Id}).", rateCard.RateCardCode, rateCard.Id);

            return rateCard;
        }, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<RateCardSchedule> ActivateScheduleAsync(Guid scheduleId, CancellationToken cancellationToken = default)
    {
        var header = await _context.RateCardSchedules
            .AsNoTracking()
            .Where(s => s.Id == scheduleId)
            .Select(s => new { s.Id, s.ClientId, s.RateCardId, s.FacilityId, s.Currency, DefaultFacilityId = s.RateCard.DefaultFacilityId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(RateCardSchedule), scheduleId);

        ValidateTenantAccess(header.ClientId);
        var initialEffectiveScope = header.FacilityId ?? header.DefaultFacilityId;

        return await _context.ExecuteInTransactionAsync(async () =>
        {
            // Deterministic lock order: Level 1 (RateCard aggregate) -> Level 2 (Effective facility/currency scope)
            await using var aggregateLock = await _context.AcquireScopedIdempotencyLockAsync(
                "RATE_CARD_AGGREGATE", header.ClientId, header.RateCardId.ToString("N"), cancellationToken);

            await using var scopeLock = await _context.AcquireScopedIdempotencyLockAsync(
                "RATE_CARD_SCHEDULE",
                header.ClientId,
                $"{initialEffectiveScope?.ToString("N") ?? "ALL"}:{header.Currency}",
                cancellationToken);

            // Revalidate schedule and parent RateCard lifecycle state after lock acquisition
            var lockedSchedule = await _context.RateCardSchedules
                .Include(s => s.RateCard)
                .FirstOrDefaultAsync(s => s.Id == scheduleId, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(RateCardSchedule), scheduleId);
            await _context.ReloadTrackedEntityIfUnchangedAsync(lockedSchedule, cancellationToken);
            await _context.ReloadTrackedEntityIfUnchangedAsync(lockedSchedule.RateCard, cancellationToken);

            if (lockedSchedule.RateCard.Status is RateCardStatus.Archived or RateCardStatus.Superceded)
            {
                throw new InvalidDomainStateException($"Cannot activate schedule v{lockedSchedule.Version}: parent rate card is {lockedSchedule.RateCard.Status}.");
            }

            if (lockedSchedule.Status is RateCardStatus.Archived or RateCardStatus.Superceded)
            {
                throw new InvalidDomainStateException($"Cannot activate a {lockedSchedule.Status} schedule.");
            }

            var effectiveScope = lockedSchedule.FacilityId ?? lockedSchedule.RateCard.DefaultFacilityId;

            // Re-verify no overlapping active schedule exists under lock using normalized effective facility scope
            var queryEnd = lockedSchedule.EffectiveToUtc ?? DateTime.MaxValue;
            var existingOverlaps = await _context.RateCardSchedules
                .AsNoTracking()
                .Include(s => s.RateCard)
                .Where(s =>
                    s.Id != scheduleId &&
                    s.ClientId == lockedSchedule.ClientId &&
                    (s.FacilityId ?? s.RateCard.DefaultFacilityId) == effectiveScope &&
                    s.Status == RateCardStatus.Active &&
                    s.Currency == lockedSchedule.Currency)
                .ToListAsync(cancellationToken);

            var hasOverlap = existingOverlaps.Any(s =>
            {
                var sEnd = s.EffectiveToUtc ?? DateTime.MaxValue;
                return s.EffectiveFromUtc <= queryEnd && sEnd >= lockedSchedule.EffectiveFromUtc;
            });

            if (hasOverlap)
            {
                throw new InvalidDomainStateException(
                    $"Cannot activate schedule v{lockedSchedule.Version}: overlaps with an already active schedule for the same scope.");
            }

            lockedSchedule.Activate();
            await _context.SaveChangesAsync(cancellationToken);

            _logger.LogInformation("Activated Schedule v{Version} (ID: {Id}).", lockedSchedule.Version, lockedSchedule.Id);
            return lockedSchedule;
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
            .AsNoTracking()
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

        // 1. Facility-specific override (normalized Schedule.FacilityId ?? RateCard.DefaultFacilityId)
        if (facilityId.HasValue)
        {
            var facilityMatches = activeSchedules
                .Where(s => (s.FacilityId ?? s.RateCard.DefaultFacilityId) == facilityId.Value)
                .ToList();
            if (facilityMatches.Count > 1)
            {
                throw new InvalidDomainStateException(
                    $"AMBIGUOUS_EFFECTIVE_RATE_SCHEDULE: Multiple active facility-specific rate card schedules match Client '{clientId}', Facility '{facilityId.Value}' at '{occurredAtUtc:O}' ({normalizedCurrency}).");
            }
            if (facilityMatches.Count == 1)
            {
                return facilityMatches[0];
            }
        }

        if (requireFacilitySpecific)
        {
            throw new InvalidDomainStateException(
                $"No active facility-specific rate card schedule exists for Client '{clientId}', Facility '{facilityId}' at '{occurredAtUtc:O}' ({normalizedCurrency}).");
        }

        // 2. Client-wide fallback (only schedules not bound to any facility)
        var clientWideMatches = activeSchedules
            .Where(s => (s.FacilityId ?? s.RateCard.DefaultFacilityId) == null)
            .ToList();
        if (clientWideMatches.Count > 1)
        {
            throw new InvalidDomainStateException(
                $"AMBIGUOUS_EFFECTIVE_RATE_SCHEDULE: Multiple active client-wide rate card schedules match Client '{clientId}' at '{occurredAtUtc:O}' ({normalizedCurrency}).");
        }
        return clientWideMatches.Count == 1 ? clientWideMatches[0] : null;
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
            .AsNoTracking()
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

        // Level 1: Exact client + facility + activity match (normalized Schedule.FacilityId ?? RateCard.DefaultFacilityId)
        if (facilityId.HasValue)
        {
            var facilityMatches = activeSchedules
                .Where(s => (s.FacilityId ?? s.RateCard.DefaultFacilityId) == facilityId.Value)
                .ToList();
            if (facilityMatches.Count > 1)
            {
                throw new InvalidDomainStateException(
                    $"AMBIGUOUS_EFFECTIVE_RATE_SCHEDULE: Multiple active facility-specific rate card schedules match Client '{clientId}', Facility '{facilityId.Value}' at '{occurredAtUtc:O}' ({normalizedCurrency}).");
            }
            if (facilityMatches.Count == 1)
            {
                var facilitySchedule = facilityMatches[0];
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

        // Level 2: Client-wide activity rate fallback (only schedules not bound to any facility)
        var clientWideMatches = activeSchedules
            .Where(s => (s.FacilityId ?? s.RateCard.DefaultFacilityId) == null)
            .ToList();
        if (clientWideMatches.Count > 1)
        {
            throw new InvalidDomainStateException(
                $"AMBIGUOUS_EFFECTIVE_RATE_SCHEDULE: Multiple active client-wide rate card schedules match Client '{clientId}' at '{occurredAtUtc:O}' ({normalizedCurrency}).");
        }
        if (clientWideMatches.Count == 1)
        {
            var clientWideSchedule = clientWideMatches[0];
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
        var header = await _context.RateCards.AsNoTracking()
            .Where(rc => rc.Id == rateCardId)
            .Select(rc => new { rc.Id, rc.ClientId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(RateCard), rateCardId);
        ValidateTenantAccess(header.ClientId);

        return await _context.ExecuteInTransactionAsync(async () =>
        {
            await using var aggregateLock = await _context.AcquireScopedIdempotencyLockAsync(
                "RATE_CARD_AGGREGATE", header.ClientId, header.Id.ToString("N"), cancellationToken);

            var rateCard = await _context.RateCards.FirstOrDefaultAsync(rc => rc.Id == rateCardId, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(RateCard), rateCardId);
            await _context.ReloadTrackedEntityIfUnchangedAsync(rateCard, cancellationToken);
            rateCard.Supercede();
            await _context.SaveChangesAsync(cancellationToken);
            return rateCard;
        }, cancellationToken);
    }

    public async Task<RateCard> ArchiveRateCardAsync(Guid rateCardId, CancellationToken cancellationToken = default)
    {
        var header = await _context.RateCards.AsNoTracking()
            .Where(rc => rc.Id == rateCardId)
            .Select(rc => new { rc.Id, rc.ClientId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(RateCard), rateCardId);
        ValidateTenantAccess(header.ClientId);

        return await _context.ExecuteInTransactionAsync(async () =>
        {
            await using var aggregateLock = await _context.AcquireScopedIdempotencyLockAsync(
                "RATE_CARD_AGGREGATE", header.ClientId, header.Id.ToString("N"), cancellationToken);

            var rateCard = await _context.RateCards.FirstOrDefaultAsync(rc => rc.Id == rateCardId, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(RateCard), rateCardId);
            await _context.ReloadTrackedEntityIfUnchangedAsync(rateCard, cancellationToken);
            rateCard.Archive();
            await _context.SaveChangesAsync(cancellationToken);
            return rateCard;
        }, cancellationToken);
    }

    public async Task<RateCardSchedule> ExpireScheduleAsync(Guid scheduleId, DateTime expiredAtUtc, CancellationToken cancellationToken = default)
    {
        var header = await _context.RateCardSchedules.AsNoTracking()
            .Where(s => s.Id == scheduleId)
            .Select(s => new { s.Id, s.ClientId, s.RateCardId, s.FacilityId, s.Currency, DefaultFacilityId = s.RateCard.DefaultFacilityId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(RateCardSchedule), scheduleId);
        ValidateTenantAccess(header.ClientId);
        var scope = header.FacilityId ?? header.DefaultFacilityId;

        return await _context.ExecuteInTransactionAsync(async () =>
        {
            await using var aggregateLock = await _context.AcquireScopedIdempotencyLockAsync(
                "RATE_CARD_AGGREGATE", header.ClientId, header.RateCardId.ToString("N"), cancellationToken);

            await using var scopeLock = await _context.AcquireScopedIdempotencyLockAsync(
                "RATE_CARD_SCHEDULE", header.ClientId, $"{scope?.ToString("N") ?? "ALL"}:{header.Currency}", cancellationToken);

            var schedule = await _context.RateCardSchedules.FirstOrDefaultAsync(s => s.Id == scheduleId, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(RateCardSchedule), scheduleId);
            await _context.ReloadTrackedEntityIfUnchangedAsync(schedule, cancellationToken);
            if (schedule.Status is RateCardStatus.Archived or RateCardStatus.Superceded)
            {
                throw new InvalidDomainStateException($"Cannot expire a {schedule.Status} schedule.");
            }
            schedule.Expire(expiredAtUtc);
            await _context.SaveChangesAsync(cancellationToken);
            return schedule;
        }, cancellationToken);
    }

    public async Task<RateCardSchedule> SupercedeScheduleAsync(Guid scheduleId, DateTime? supercededAtUtc = null, CancellationToken cancellationToken = default)
    {
        var header = await _context.RateCardSchedules.AsNoTracking()
            .Where(s => s.Id == scheduleId)
            .Select(s => new { s.Id, s.ClientId, s.RateCardId, s.FacilityId, s.Currency, DefaultFacilityId = s.RateCard.DefaultFacilityId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(RateCardSchedule), scheduleId);
        ValidateTenantAccess(header.ClientId);
        var scope = header.FacilityId ?? header.DefaultFacilityId;

        return await _context.ExecuteInTransactionAsync(async () =>
        {
            await using var aggregateLock = await _context.AcquireScopedIdempotencyLockAsync(
                "RATE_CARD_AGGREGATE", header.ClientId, header.RateCardId.ToString("N"), cancellationToken);

            await using var scopeLock = await _context.AcquireScopedIdempotencyLockAsync(
                "RATE_CARD_SCHEDULE", header.ClientId, $"{scope?.ToString("N") ?? "ALL"}:{header.Currency}", cancellationToken);

            var schedule = await _context.RateCardSchedules.FirstOrDefaultAsync(s => s.Id == scheduleId, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(RateCardSchedule), scheduleId);
            await _context.ReloadTrackedEntityIfUnchangedAsync(schedule, cancellationToken);
            schedule.Supercede(supercededAtUtc);
            await _context.SaveChangesAsync(cancellationToken);
            return schedule;
        }, cancellationToken);
    }

    public async Task<RateCardSchedule> ArchiveScheduleAsync(Guid scheduleId, CancellationToken cancellationToken = default)
    {
        var header = await _context.RateCardSchedules.AsNoTracking()
            .Where(s => s.Id == scheduleId)
            .Select(s => new { s.Id, s.ClientId, s.RateCardId, s.FacilityId, s.Currency, DefaultFacilityId = s.RateCard.DefaultFacilityId })
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new EntityNotFoundException(nameof(RateCardSchedule), scheduleId);
        ValidateTenantAccess(header.ClientId);
        var scope = header.FacilityId ?? header.DefaultFacilityId;

        return await _context.ExecuteInTransactionAsync(async () =>
        {
            await using var aggregateLock = await _context.AcquireScopedIdempotencyLockAsync(
                "RATE_CARD_AGGREGATE", header.ClientId, header.RateCardId.ToString("N"), cancellationToken);

            await using var scopeLock = await _context.AcquireScopedIdempotencyLockAsync(
                "RATE_CARD_SCHEDULE", header.ClientId, $"{scope?.ToString("N") ?? "ALL"}:{header.Currency}", cancellationToken);

            var schedule = await _context.RateCardSchedules.FirstOrDefaultAsync(s => s.Id == scheduleId, cancellationToken)
                ?? throw new EntityNotFoundException(nameof(RateCardSchedule), scheduleId);
            await _context.ReloadTrackedEntityIfUnchangedAsync(schedule, cancellationToken);
            schedule.Archive();
            await _context.SaveChangesAsync(cancellationToken);
            return schedule;
        }, cancellationToken);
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

