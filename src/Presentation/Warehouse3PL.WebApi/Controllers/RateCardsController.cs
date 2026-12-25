using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure.Authorization;

namespace Warehouse3PL.WebApi.Controllers;

[Authorize]
[Route("api/v1/rate-cards")]
[Tags("Rate Cards")]
public sealed class RateCardsController : BaseApiController
{
    private readonly IRateCardService _rateCardService;
    private readonly IApplicationDbContext _db;
    private readonly BillingAuthorization _auth;

    public RateCardsController(
        IRateCardService rateCardService,
        IApplicationDbContext db,
        BillingAuthorization auth)
    {
        _rateCardService = rateCardService;
        _db = db;
        _auth = auth;
    }

    public sealed record CreateRateCardRequest(
        Guid ClientId,
        string RateCardCode,
        string Name,
        string Currency,
        Guid? DefaultFacilityId = null,
        string? Description = null);

    public sealed record AddRateCardScheduleRequest(
        Guid? FacilityId,
        DateTime EffectiveFromUtc,
        DateTime? EffectiveToUtc,
        decimal? MinimumMonthlySpend = null,
        string? Notes = null);

    public sealed record RateCardTierInput(
        int TierIndex,
        decimal MinQuantity,
        decimal? MaxQuantity,
        decimal UnitPrice);

    public sealed record AddRateCardLineRequest(
        BillableActivityType ActivityType,
        string UnitOfMeasure,
        RateModelType RateModel,
        PricingTierCalculationModel TierModel,
        decimal BaseRate,
        decimal? MinimumCharge = null,
        IReadOnlyList<RateCardTierInput>? Tiers = null);

    public sealed record ExpireScheduleRequest(DateTime ExpiredAtUtc);

    public sealed record SupercedeScheduleRequest(DateTime? SupercededAtUtc = null);

    [HttpGet]
    [HasPermission(Permissions.Billing.View)]
    public async Task<ActionResult<IReadOnlyList<RateCardDto>>> GetAll(
        [FromQuery] Guid? clientId = null,
        [FromQuery] Guid? facilityId = null,
        [FromQuery] RateCardStatus? status = null,
        [FromQuery] string? currency = null,
        CancellationToken cancellationToken = default)
    {
        var scope = await _auth.AuthorizeClientOperationAsync(
            clientId, facilityId, BillingAccessMode.Read, requireClientId: false, cancellationToken);

        var query = _db.RateCards
            .AsNoTracking()
            .Include(rc => rc.Schedules)
                .ThenInclude(s => s.Lines)
                    .ThenInclude(l => l.Tiers)
            .AsQueryable();

        if (scope.ScopedClientId.HasValue)
        {
            query = query.Where(rc => rc.ClientId == scope.ScopedClientId.Value);
        }
        else if (!scope.Caller.IsSuperAdmin && scope.ScopedFacilityId.HasValue)
        {
            var facId = scope.ScopedFacilityId.Value;
            var allowedClients = _db.ClientFacilityAccesses
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(a => a.FacilityId == facId && !a.RevokedAtUtc.HasValue)
                .Select(a => a.ClientId);
            query = query.Where(rc => allowedClients.Contains(rc.ClientId));
        }

        var effectiveFacilityFilter = scope.ScopedFacilityId ?? facilityId;
        if (effectiveFacilityFilter.HasValue)
        {
            query = query.Where(rc =>
                rc.DefaultFacilityId == effectiveFacilityFilter.Value ||
                (rc.DefaultFacilityId == null && rc.Schedules.Any(s => s.FacilityId == effectiveFacilityFilter.Value || s.FacilityId == null)));
        }

        if (status.HasValue)
        {
            query = query.Where(rc => rc.Status == status.Value);
        }

        if (!string.IsNullOrWhiteSpace(currency))
        {
            var norm = currency.Trim().ToUpperInvariant();
            query = query.Where(rc => rc.Currency == norm);
        }

        var cards = await query.OrderBy(rc => rc.RateCardCode).ToListAsync(cancellationToken);
        return Ok(cards.Select(BillingApiMappings.ToDto).ToList());
    }

    [HttpGet("{id:guid}")]
    [HasPermission(Permissions.Billing.View)]
    public async Task<ActionResult<RateCardDto>> GetById(Guid id, CancellationToken cancellationToken = default)
    {
        var card = await _db.RateCards
            .AsNoTracking()
            .Include(rc => rc.Schedules)
                .ThenInclude(s => s.Lines)
                    .ThenInclude(l => l.Tiers)
            .FirstOrDefaultAsync(rc => rc.Id == id, cancellationToken);

        if (card == null)
        {
            return NotFound(new { message = $"RateCard '{id}' not found." });
        }

        var scope = await _auth.AuthorizeClientOperationAsync(
            card.ClientId, card.DefaultFacilityId, BillingAccessMode.Read, requireClientId: true, cancellationToken);

        var dto = BillingApiMappings.ToDto(card);
        if (!scope.Caller.IsSuperAdmin && scope.ScopedFacilityId.HasValue)
        {
            dto = dto with
            {
                Schedules = dto.Schedules
                    .Where(s => (s.FacilityId ?? card.DefaultFacilityId) == null || (s.FacilityId ?? card.DefaultFacilityId) == scope.ScopedFacilityId.Value)
                    .ToList()
            };
        }

        return Ok(dto);
    }

    [HttpPost]
    [HasPermission(Permissions.Billing.ManageRates)]
    public async Task<ActionResult<RateCardDto>> Create(
        [FromBody] CreateRateCardRequest request,
        CancellationToken cancellationToken = default)
    {
        var scope = await _auth.AuthorizeClientOperationAsync(
            request.ClientId, request.DefaultFacilityId, BillingAccessMode.ManageRates, requireClientId: true, cancellationToken);

        var clientExists = await _db.Clients.AsNoTracking().AnyAsync(c => c.Id == scope.ScopedClientId!.Value, cancellationToken);
        if (!clientExists)
        {
            throw new EntityNotFoundException("Client", scope.ScopedClientId!.Value);
        }

        if (request.DefaultFacilityId.HasValue)
        {
            var facExists = await _db.Facilities.AsNoTracking().AnyAsync(f => f.Id == request.DefaultFacilityId.Value, cancellationToken);
            if (!facExists)
            {
                throw new EntityNotFoundException("Facility", request.DefaultFacilityId.Value);
            }
        }

        var created = await _rateCardService.CreateRateCardAsync(
            scope.ScopedClientId!.Value,
            request.RateCardCode,
            request.Name,
            request.Currency,
            request.DefaultFacilityId,
            request.Description,
            cancellationToken);

        return CreatedAtAction(nameof(GetById), new { id = created.Id }, BillingApiMappings.ToDto(created));
    }

    [HttpPost("{id:guid}/activate")]
    [HasPermission(Permissions.Billing.ManageRates)]
    public async Task<ActionResult<RateCardDto>> Activate(Guid id, CancellationToken cancellationToken = default)
    {
        var card = await _db.RateCards.AsNoTracking().FirstOrDefaultAsync(rc => rc.Id == id, cancellationToken);
        if (card == null)
        {
            return NotFound(new { message = $"RateCard '{id}' not found." });
        }

        await _auth.AuthorizeClientOperationAsync(
            card.ClientId, card.DefaultFacilityId, BillingAccessMode.ManageRates, requireClientId: true, cancellationToken);

        var activated = await _rateCardService.ActivateRateCardAsync(id, cancellationToken);
        return Ok(BillingApiMappings.ToDto(activated));
    }

    [HttpPost("{id:guid}/supercede")]
    [HasPermission(Permissions.Billing.ManageRates)]
    public async Task<ActionResult<RateCardDto>> Supercede(Guid id, CancellationToken cancellationToken = default)
    {
        var card = await _db.RateCards.AsNoTracking().FirstOrDefaultAsync(rc => rc.Id == id, cancellationToken);
        if (card == null)
        {
            return NotFound(new { message = $"RateCard '{id}' not found." });
        }

        await _auth.AuthorizeClientOperationAsync(
            card.ClientId, card.DefaultFacilityId, BillingAccessMode.ManageRates, requireClientId: true, cancellationToken);

        var updated = await _rateCardService.SupercedeRateCardAsync(id, cancellationToken);
        return Ok(BillingApiMappings.ToDto(updated));
    }

    [HttpPost("{id:guid}/archive")]
    [HasPermission(Permissions.Billing.ManageRates)]
    public async Task<ActionResult<RateCardDto>> Archive(Guid id, CancellationToken cancellationToken = default)
    {
        var card = await _db.RateCards.AsNoTracking().FirstOrDefaultAsync(rc => rc.Id == id, cancellationToken);
        if (card == null)
        {
            return NotFound(new { message = $"RateCard '{id}' not found." });
        }

        await _auth.AuthorizeClientOperationAsync(
            card.ClientId, card.DefaultFacilityId, BillingAccessMode.ManageRates, requireClientId: true, cancellationToken);

        var updated = await _rateCardService.ArchiveRateCardAsync(id, cancellationToken);
        return Ok(BillingApiMappings.ToDto(updated));
    }

    [HttpPost("{id:guid}/schedules")]
    [HasPermission(Permissions.Billing.ManageRates)]
    public async Task<ActionResult<RateCardScheduleDto>> AddSchedule(
        Guid id,
        [FromBody] AddRateCardScheduleRequest request,
        CancellationToken cancellationToken = default)
    {
        var card = await _db.RateCards.AsNoTracking().FirstOrDefaultAsync(rc => rc.Id == id, cancellationToken);
        if (card == null)
        {
            return NotFound(new { message = $"RateCard '{id}' not found." });
        }

        await _auth.AuthorizeClientOperationAsync(
            card.ClientId, request.FacilityId ?? card.DefaultFacilityId, BillingAccessMode.ManageRates, requireClientId: true, cancellationToken);

        if (request.FacilityId.HasValue)
        {
            var facExists = await _db.Facilities.AsNoTracking().AnyAsync(f => f.Id == request.FacilityId.Value, cancellationToken);
            if (!facExists)
            {
                throw new EntityNotFoundException("Facility", request.FacilityId.Value);
            }
        }

        var schedule = await _rateCardService.AddScheduleAsync(
            id,
            request.FacilityId,
            request.EffectiveFromUtc,
            request.EffectiveToUtc,
            request.MinimumMonthlySpend,
            request.Notes,
            cancellationToken);

        return Created($"/api/v1/rate-cards/{id}/schedules/{schedule.Id}", BillingApiMappings.ToDto(schedule));
    }

    [HttpPost("{id:guid}/schedules/{scheduleId:guid}/lines")]
    [HasPermission(Permissions.Billing.ManageRates)]
    public async Task<ActionResult<RateCardLineDto>> AddLine(
        Guid id,
        Guid scheduleId,
        [FromBody] AddRateCardLineRequest request,
        CancellationToken cancellationToken = default)
    {
        var schedule = await _db.RateCardSchedules
            .Include(s => s.RateCard)
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == scheduleId, cancellationToken);
        if (schedule == null)
        {
            return NotFound(new { message = $"RateCardSchedule '{scheduleId}' not found." });
        }

        if (schedule.RateCardId != id)
        {
            throw new ValidationException(nameof(scheduleId), $"Schedule '{scheduleId}' does not belong to RateCard '{id}'.");
        }

        await _auth.AuthorizeClientOperationAsync(
            schedule.ClientId, schedule.FacilityId ?? schedule.RateCard.DefaultFacilityId, BillingAccessMode.ManageRates, requireClientId: true, cancellationToken);

        var tiers = request.Tiers?.Select(t => (t.TierIndex, t.MinQuantity, t.MaxQuantity, t.UnitPrice));
        var line = await _rateCardService.AddLineAsync(
            scheduleId,
            request.ActivityType,
            request.UnitOfMeasure,
            request.RateModel,
            request.TierModel,
            request.BaseRate,
            request.MinimumCharge,
            tiers,
            cancellationToken);

        return Created($"/api/v1/rate-cards/{id}/schedules/{scheduleId}/lines/{line.Id}", BillingApiMappings.ToDto(line));
    }

    [HttpPost("{id:guid}/schedules/{scheduleId:guid}/activate")]
    [HasPermission(Permissions.Billing.ManageRates)]
    public async Task<ActionResult<RateCardScheduleDto>> ActivateSchedule(
        Guid id,
        Guid scheduleId,
        CancellationToken cancellationToken = default)
    {
        var schedule = await _db.RateCardSchedules
            .Include(s => s.RateCard)
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == scheduleId, cancellationToken);
        if (schedule == null)
        {
            return NotFound(new { message = $"RateCardSchedule '{scheduleId}' not found." });
        }

        if (schedule.RateCardId != id)
        {
            throw new ValidationException(nameof(scheduleId), $"Schedule '{scheduleId}' does not belong to RateCard '{id}'.");
        }

        await _auth.AuthorizeClientOperationAsync(
            schedule.ClientId, schedule.FacilityId ?? schedule.RateCard.DefaultFacilityId, BillingAccessMode.ManageRates, requireClientId: true, cancellationToken);

        var activated = await _rateCardService.ActivateScheduleAsync(scheduleId, cancellationToken);
        return Ok(BillingApiMappings.ToDto(activated));
    }

    [HttpPost("{id:guid}/schedules/{scheduleId:guid}/expire")]
    [HasPermission(Permissions.Billing.ManageRates)]
    public async Task<ActionResult<RateCardScheduleDto>> ExpireSchedule(
        Guid id,
        Guid scheduleId,
        [FromBody] ExpireScheduleRequest request,
        CancellationToken cancellationToken = default)
    {
        var schedule = await _db.RateCardSchedules
            .Include(s => s.RateCard)
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == scheduleId, cancellationToken);
        if (schedule == null)
        {
            return NotFound(new { message = $"RateCardSchedule '{scheduleId}' not found." });
        }

        if (schedule.RateCardId != id)
        {
            throw new ValidationException(nameof(scheduleId), $"Schedule '{scheduleId}' does not belong to RateCard '{id}'.");
        }

        await _auth.AuthorizeClientOperationAsync(
            schedule.ClientId, schedule.FacilityId ?? schedule.RateCard.DefaultFacilityId, BillingAccessMode.ManageRates, requireClientId: true, cancellationToken);

        var updated = await _rateCardService.ExpireScheduleAsync(scheduleId, request.ExpiredAtUtc, cancellationToken);
        return Ok(BillingApiMappings.ToDto(updated));
    }

    [HttpPost("{id:guid}/schedules/{scheduleId:guid}/supercede")]
    [HasPermission(Permissions.Billing.ManageRates)]
    public async Task<ActionResult<RateCardScheduleDto>> SupercedeSchedule(
        Guid id,
        Guid scheduleId,
        [FromBody] SupercedeScheduleRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        var schedule = await _db.RateCardSchedules
            .Include(s => s.RateCard)
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == scheduleId, cancellationToken);
        if (schedule == null)
        {
            return NotFound(new { message = $"RateCardSchedule '{scheduleId}' not found." });
        }

        if (schedule.RateCardId != id)
        {
            throw new ValidationException(nameof(scheduleId), $"Schedule '{scheduleId}' does not belong to RateCard '{id}'.");
        }

        await _auth.AuthorizeClientOperationAsync(
            schedule.ClientId, schedule.FacilityId ?? schedule.RateCard.DefaultFacilityId, BillingAccessMode.ManageRates, requireClientId: true, cancellationToken);

        var updated = await _rateCardService.SupercedeScheduleAsync(scheduleId, request?.SupercededAtUtc, cancellationToken);
        return Ok(BillingApiMappings.ToDto(updated));
    }

    [HttpPost("{id:guid}/schedules/{scheduleId:guid}/archive")]
    [HasPermission(Permissions.Billing.ManageRates)]
    public async Task<ActionResult<RateCardScheduleDto>> ArchiveSchedule(
        Guid id,
        Guid scheduleId,
        CancellationToken cancellationToken = default)
    {
        var schedule = await _db.RateCardSchedules
            .Include(s => s.RateCard)
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == scheduleId, cancellationToken);
        if (schedule == null)
        {
            return NotFound(new { message = $"RateCardSchedule '{scheduleId}' not found." });
        }

        if (schedule.RateCardId != id)
        {
            throw new ValidationException(nameof(scheduleId), $"Schedule '{scheduleId}' does not belong to RateCard '{id}'.");
        }

        await _auth.AuthorizeClientOperationAsync(
            schedule.ClientId, schedule.FacilityId ?? schedule.RateCard.DefaultFacilityId, BillingAccessMode.ManageRates, requireClientId: true, cancellationToken);

        var updated = await _rateCardService.ArchiveScheduleAsync(scheduleId, cancellationToken);
        return Ok(BillingApiMappings.ToDto(updated));
    }

    [HttpGet("effective-schedule")]
    [HasPermission(Permissions.Billing.View)]
    public async Task<ActionResult<RateCardScheduleDto>> GetEffectiveSchedule(
        [FromQuery] Guid? clientId = null,
        [FromQuery] Guid? facilityId = null,
        [FromQuery] DateTime? occurredAtUtc = null,
        [FromQuery] string currency = "USD",
        [FromQuery] bool requireFacilitySpecific = false,
        CancellationToken cancellationToken = default)
    {
        var scope = await _auth.AuthorizeClientOperationAsync(
            clientId, facilityId, BillingAccessMode.Read, requireClientId: true, cancellationToken);

        var effectiveSchedule = await _rateCardService.GetEffectiveScheduleAsync(
            scope.ScopedClientId!.Value,
            scope.ScopedFacilityId,
            occurredAtUtc ?? DateTime.UtcNow,
            currency,
            requireFacilitySpecific,
            cancellationToken);

        return effectiveSchedule == null
            ? NotFound(new { message = "No active rate card schedule found for the specified parameters." })
            : Ok(BillingApiMappings.ToDto(effectiveSchedule));
    }

    [HttpGet("effective-rate")]
    [HasPermission(Permissions.Billing.View)]
    public async Task<ActionResult<EffectiveRateLineDto>> GetEffectiveRate(
        [FromQuery] BillableActivityType activityType,
        [FromQuery] Guid? clientId = null,
        [FromQuery] Guid? facilityId = null,
        [FromQuery] DateTime? occurredAtUtc = null,
        [FromQuery] string currency = "USD",
        [FromQuery] bool requireFacilitySpecific = false,
        CancellationToken cancellationToken = default)
    {
        var scope = await _auth.AuthorizeClientOperationAsync(
            clientId, facilityId, BillingAccessMode.Read, requireClientId: true, cancellationToken);

        var (schedule, line) = await _rateCardService.GetEffectiveRateLineAsync(
            scope.ScopedClientId!.Value,
            scope.ScopedFacilityId,
            activityType,
            occurredAtUtc ?? DateTime.UtcNow,
            currency,
            requireFacilitySpecific,
            cancellationToken);

        if (schedule == null || line == null)
        {
            return NotFound(new { message = $"No active rate line found for activity '{activityType}'." });
        }

        return Ok(new EffectiveRateLineDto(BillingApiMappings.ToDto(schedule), BillingApiMappings.ToDto(line)));
    }
}
