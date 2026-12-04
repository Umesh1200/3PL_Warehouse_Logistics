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
[Route("api/v1/billing")]
[Tags("Billing")]
public sealed class BillingController : BaseApiController
{
    private readonly IBillableActivityService _activityService;
    private readonly IRatingEngineService _ratingEngine;
    private readonly IStorageBillingService _storageBilling;
    private readonly IBillingRunService _billingRunService;
    private readonly IApplicationDbContext _db;
    private readonly BillingAuthorization _auth;

    public BillingController(
        IBillableActivityService activityService,
        IRatingEngineService ratingEngine,
        IStorageBillingService storageBilling,
        IBillingRunService billingRunService,
        IApplicationDbContext db,
        BillingAuthorization auth)
    {
        _activityService = activityService;
        _ratingEngine = ratingEngine;
        _storageBilling = storageBilling;
        _billingRunService = billingRunService;
        _db = db;
        _auth = auth;
    }

    public sealed record RateBatchActivitiesRequest(
        Guid ClientId,
        Guid? FacilityId = null,
        Guid? BillingPeriodId = null);

    public sealed record ReconcilePeriodSpendRequest(
        Guid? ClientId = null,
        Guid? FacilityId = null);

    public sealed record ExecuteBillingRunApiRequest(
        Guid ClientId,
        Guid BillingPeriodId,
        Guid? FacilityId = null,
        bool DryRun = false,
        bool ConsolidateByFacility = false,
        decimal TaxRate = 0m,
        int PaymentTermsDays = 30,
        Guid? LegalEntityId = null,
        Guid? TaxJurisdictionId = null);

    [HttpGet("periods")]
    [HasPermission(Permissions.Billing.View)]
    public async Task<ActionResult<IReadOnlyList<BillingPeriodDto>>> GetPeriods(
        [FromQuery] Guid? clientId = null,
        [FromQuery] BillingPeriodStatus? status = null,
        CancellationToken cancellationToken = default)
    {
        var scope = await _auth.AuthorizeClientOperationAsync(
            clientId, null, BillingAccessMode.Read, requireClientId: false, cancellationToken);

        var query = _db.BillingPeriods
            .AsNoTracking()
            .Include(p => p.Activities)
            .AsQueryable();

        if (scope.ScopedClientId.HasValue)
        {
            query = query.Where(p => p.ClientId == scope.ScopedClientId.Value);
        }
        else if (!scope.Caller.IsSuperAdmin && scope.ScopedFacilityId.HasValue)
        {
            var facId = scope.ScopedFacilityId.Value;
            var allowedClients = _db.ClientFacilityAccesses
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(a => a.FacilityId == facId && !a.RevokedAtUtc.HasValue)
                .Select(a => a.ClientId);
            query = query.Where(p => allowedClients.Contains(p.ClientId));
        }

        if (!scope.Caller.IsSuperAdmin && scope.ScopedFacilityId.HasValue)
        {
            query = query.Where(p => p.FacilityId == null || p.FacilityId == scope.ScopedFacilityId.Value);
        }
        else if (scope.ScopedFacilityId.HasValue)
        {
            query = query.Where(p => p.FacilityId == scope.ScopedFacilityId.Value);
        }

        if (status.HasValue)
        {
            query = query.Where(p => p.Status == status.Value);
        }

        var rows = await query.OrderByDescending(p => p.StartDateUtc).ToListAsync(cancellationToken);
        return Ok(rows.Select(p => new BillingPeriodDto
        {
            Id = p.Id,
            ClientId = p.ClientId,
            FacilityId = p.FacilityId,
            PeriodCode = p.PeriodCode,
            Name = p.Name,
            StartDateUtc = p.StartDateUtc,
            EndDateUtc = p.EndDateUtc,
            Status = p.Status,
            Frequency = p.Frequency,
            LockedAtUtc = p.LockedAtUtc,
            ClosedAtUtc = p.ClosedAtUtc,
            InvoicedAtUtc = p.InvoicedAtUtc,
            ActivityCount = p.Activities.Count,
            Notes = p.Notes
        }).ToList());
    }

    [HttpGet("periods/{periodId:guid}")]
    [HasPermission(Permissions.Billing.View)]
    public async Task<ActionResult<BillingPeriodDto>> GetPeriodById(Guid periodId, CancellationToken cancellationToken = default)
    {
        var period = await _db.BillingPeriods
            .AsNoTracking()
            .Include(p => p.Activities)
            .FirstOrDefaultAsync(p => p.Id == periodId, cancellationToken);

        if (period == null)
        {
            return NotFound(new { message = $"BillingPeriod '{periodId}' not found." });
        }

        await _auth.AuthorizeClientOperationAsync(
            period.ClientId, period.FacilityId, BillingAccessMode.Read, requireClientId: true, cancellationToken);

        return Ok(new BillingPeriodDto
        {
            Id = period.Id,
            ClientId = period.ClientId,
            FacilityId = period.FacilityId,
            PeriodCode = period.PeriodCode,
            Name = period.Name,
            StartDateUtc = period.StartDateUtc,
            EndDateUtc = period.EndDateUtc,
            Status = period.Status,
            Frequency = period.Frequency,
            LockedAtUtc = period.LockedAtUtc,
            ClosedAtUtc = period.ClosedAtUtc,
            InvoicedAtUtc = period.InvoicedAtUtc,
            ActivityCount = period.Activities.Count,
            Notes = period.Notes
        });
    }

    [HttpPost("periods")]
    [HasPermission(Permissions.Billing.GenerateInvoices)]
    public async Task<ActionResult<BillingPeriodDto>> CreatePeriod(
        [FromBody] CreateBillingPeriodRequest request,
        CancellationToken cancellationToken = default)
    {
        var scope = await _auth.AuthorizeClientOperationAsync(
            request.ClientId, request.FacilityId, BillingAccessMode.ExecuteBilling, requireClientId: true, cancellationToken);

        var scopedRequest = new CreateBillingPeriodRequest
        {
            ClientId = scope.ScopedClientId!.Value,
            FacilityId = scope.Caller.IsSuperAdmin ? request.FacilityId : scope.ScopedFacilityId,
            PeriodCode = request.PeriodCode,
            Name = request.Name,
            StartDateUtc = request.StartDateUtc,
            EndDateUtc = request.EndDateUtc,
            Frequency = request.Frequency,
            Notes = request.Notes
        };

        var clientExists = await _db.Clients.AsNoTracking().AnyAsync(c => c.Id == scopedRequest.ClientId, cancellationToken);
        if (!clientExists)
        {
            throw new EntityNotFoundException("Client", scopedRequest.ClientId);
        }

        if (scopedRequest.FacilityId.HasValue)
        {
            var facExists = await _db.Facilities.AsNoTracking().AnyAsync(f => f.Id == scopedRequest.FacilityId.Value, cancellationToken);
            if (!facExists)
            {
                throw new EntityNotFoundException("Facility", scopedRequest.FacilityId.Value);
            }
        }

        var created = await _activityService.CreateBillingPeriodAsync(scopedRequest, cancellationToken);
        return CreatedAtAction(nameof(GetPeriodById), new { periodId = created.Id }, created);
    }

    [HttpPost("periods/{periodId:guid}/lock")]
    [HasPermission(Permissions.Billing.GenerateInvoices)]
    public async Task<ActionResult<BillingPeriodDto>> LockPeriod(Guid periodId, CancellationToken cancellationToken = default)
    {
        var period = await _db.BillingPeriods.AsNoTracking().FirstOrDefaultAsync(p => p.Id == periodId, cancellationToken);
        if (period == null)
        {
            return NotFound(new { message = $"BillingPeriod '{periodId}' not found." });
        }

        await _auth.AuthorizeClientOperationAsync(
            period.ClientId, period.FacilityId, BillingAccessMode.ExecuteBilling, requireClientId: true, cancellationToken);

        return Ok(await _activityService.LockBillingPeriodAsync(periodId, cancellationToken));
    }

    [HttpPost("periods/{periodId:guid}/reopen")]
    [HasPermission(Permissions.Billing.GenerateInvoices)]
    public async Task<ActionResult<BillingPeriodDto>> ReopenPeriod(Guid periodId, CancellationToken cancellationToken = default)
    {
        var period = await _db.BillingPeriods.AsNoTracking().FirstOrDefaultAsync(p => p.Id == periodId, cancellationToken);
        if (period == null)
        {
            return NotFound(new { message = $"BillingPeriod '{periodId}' not found." });
        }

        await _auth.AuthorizeClientOperationAsync(
            period.ClientId, period.FacilityId, BillingAccessMode.ExecuteBilling, requireClientId: true, cancellationToken);

        return Ok(await _activityService.ReopenBillingPeriodAsync(periodId, cancellationToken));
    }

    [HttpPost("periods/{periodId:guid}/close")]
    [HasPermission(Permissions.Billing.GenerateInvoices)]
    public async Task<ActionResult<BillingPeriodDto>> ClosePeriod(Guid periodId, CancellationToken cancellationToken = default)
    {
        var period = await _db.BillingPeriods.AsNoTracking().FirstOrDefaultAsync(p => p.Id == periodId, cancellationToken);
        if (period == null)
        {
            return NotFound(new { message = $"BillingPeriod '{periodId}' not found." });
        }

        await _auth.AuthorizeClientOperationAsync(
            period.ClientId, period.FacilityId, BillingAccessMode.ExecuteBilling, requireClientId: true, cancellationToken);

        return Ok(await _activityService.CloseBillingPeriodAsync(periodId, cancellationToken));
    }

    [HttpGet("activities/{activityId:guid}")]
    [HasPermission(Permissions.Billing.View)]
    public async Task<ActionResult<BillableActivityDto>> GetActivityById(Guid activityId, CancellationToken cancellationToken = default)
    {
        var activity = await _activityService.GetActivityByIdAsync(activityId, cancellationToken);
        if (activity == null)
        {
            return NotFound(new { message = $"BillableActivity '{activityId}' not found." });
        }

        await _auth.AuthorizeClientOperationAsync(
            activity.ClientId, activity.FacilityId, BillingAccessMode.Read, requireClientId: true, cancellationToken);

        return Ok(activity);
    }

    [HttpGet("activities")]
    [HasPermission(Permissions.Billing.View)]
    public async Task<ActionResult<IReadOnlyList<BillableActivityDto>>> GetActivities(
        [FromQuery] Guid? clientId = null,
        [FromQuery] Guid? periodId = null,
        [FromQuery] Guid? facilityId = null,
        [FromQuery] string? sourceType = null,
        [FromQuery] Guid? sourceId = null,
        [FromQuery] BillableActivityStatus? status = null,
        CancellationToken cancellationToken = default)
    {
        var scope = await _auth.AuthorizeClientOperationAsync(
            clientId, facilityId, BillingAccessMode.Read, requireClientId: true, cancellationToken);

        if (!string.IsNullOrWhiteSpace(sourceType) && sourceId.HasValue)
        {
            var bySource = await _activityService.GetActivitiesBySourceAsync(
                scope.ScopedClientId!.Value, sourceType.Trim(), sourceId.Value, cancellationToken);
            if (scope.ScopedFacilityId.HasValue)
            {
                bySource = bySource.Where(a => a.FacilityId == scope.ScopedFacilityId.Value).ToList();
            }
            return Ok(bySource);
        }

        if (periodId.HasValue)
        {
            var period = await _db.BillingPeriods.AsNoTracking().FirstOrDefaultAsync(p => p.Id == periodId.Value, cancellationToken)
                ?? throw new EntityNotFoundException("BillingPeriod", periodId.Value);
            if (period.ClientId != scope.ScopedClientId!.Value)
            {
                throw new ValidationException(nameof(periodId), $"BillingPeriod '{periodId.Value}' does not belong to Client '{scope.ScopedClientId.Value}'.");
            }
        }

        var query = _db.BillableActivities
            .AsNoTracking()
            .Where(a => a.ClientId == scope.ScopedClientId!.Value);

        if (periodId.HasValue)
        {
            query = query.Where(a => a.BillingPeriodId == periodId.Value);
        }

        if (scope.ScopedFacilityId.HasValue)
        {
            query = query.Where(a => a.FacilityId == scope.ScopedFacilityId.Value);
        }

        if (status.HasValue)
        {
            query = query.Where(a => a.Status == status.Value);
        }

        var items = await query.OrderBy(a => a.OccurredAtUtc).ToListAsync(cancellationToken);
        return Ok(items.Select(BillingApiMappings.ToDto).ToList());
    }

    [HttpGet("activities/unrated")]
    [HasPermission(Permissions.Billing.View)]
    public async Task<ActionResult<IReadOnlyList<BillableActivityDto>>> GetUnratedActivities(
        [FromQuery] Guid? clientId = null,
        [FromQuery] Guid? periodId = null,
        CancellationToken cancellationToken = default)
    {
        var scope = await _auth.AuthorizeClientOperationAsync(
            clientId, null, BillingAccessMode.Read, requireClientId: true, cancellationToken);

        if (periodId.HasValue)
        {
            var period = await _db.BillingPeriods.AsNoTracking().FirstOrDefaultAsync(p => p.Id == periodId.Value, cancellationToken)
                ?? throw new EntityNotFoundException("BillingPeriod", periodId.Value);
            if (period.ClientId != scope.ScopedClientId!.Value)
            {
                throw new ValidationException(nameof(periodId), $"BillingPeriod '{periodId.Value}' does not belong to Client '{scope.ScopedClientId.Value}'.");
            }
        }

        var unrated = await _activityService.GetUnratedActivitiesAsync(scope.ScopedClientId!.Value, periodId, cancellationToken);
        if (scope.ScopedFacilityId.HasValue)
        {
            unrated = unrated.Where(a => a.FacilityId == scope.ScopedFacilityId.Value).ToList();
        }
        return Ok(unrated);
    }

    [HttpPost("activities")]
    [HasPermission(Permissions.Billing.GenerateInvoices)]
    public async Task<ActionResult<RecordBillableActivityResult>> RecordActivity(
        [FromBody] RecordBillableActivityRequest request,
        CancellationToken cancellationToken = default)
    {
        var scope = await _auth.AuthorizeClientOperationAsync(
            request.ClientId, request.FacilityId, BillingAccessMode.ExecuteBilling, requireClientId: true, cancellationToken);

        var scopedRequest = new RecordBillableActivityRequest
        {
            ClientId = scope.ScopedClientId!.Value,
            FacilityId = scope.ScopedFacilityId ?? request.FacilityId,
            ActivityType = request.ActivityType,
            SourceType = request.SourceType,
            SourceId = request.SourceId,
            SourceReference = request.SourceReference,
            Quantity = request.Quantity,
            UnitOfMeasure = request.UnitOfMeasure,
            OccurredAtUtc = request.OccurredAtUtc,
            IdempotencyKey = request.IdempotencyKey,
            Description = request.Description,
            BillingPeriodId = request.BillingPeriodId,
            MetadataJson = request.MetadataJson
        };

        var result = await _activityService.RecordActivityAsync(scopedRequest, cancellationToken);
        return result.IsDuplicate ? Ok(result) : CreatedAtAction(nameof(GetActivityById), new { activityId = result.BillableActivityId }, result);
    }

    [HttpPost("activities/batch")]
    [HasPermission(Permissions.Billing.GenerateInvoices)]
    public async Task<ActionResult<IReadOnlyList<RecordBillableActivityResult>>> RecordActivitiesBatch(
        [FromBody] IReadOnlyList<RecordBillableActivityRequest> requests,
        CancellationToken cancellationToken = default)
    {
        if (requests == null || requests.Count == 0)
        {
            return Ok(Array.Empty<RecordBillableActivityResult>());
        }

        var scopedRequests = new List<RecordBillableActivityRequest>(requests.Count);
        foreach (var req in requests)
        {
            var scope = await _auth.AuthorizeClientOperationAsync(
                req.ClientId, req.FacilityId, BillingAccessMode.ExecuteBilling, requireClientId: true, cancellationToken);
            scopedRequests.Add(new RecordBillableActivityRequest
            {
                ClientId = scope.ScopedClientId!.Value,
                FacilityId = scope.ScopedFacilityId ?? req.FacilityId,
                ActivityType = req.ActivityType,
                SourceType = req.SourceType,
                SourceId = req.SourceId,
                SourceReference = req.SourceReference,
                Quantity = req.Quantity,
                UnitOfMeasure = req.UnitOfMeasure,
                OccurredAtUtc = req.OccurredAtUtc,
                IdempotencyKey = req.IdempotencyKey,
                Description = req.Description,
                BillingPeriodId = req.BillingPeriodId,
                MetadataJson = req.MetadataJson
            });
        }

        return Ok(await _activityService.RecordActivitiesBatchAsync(scopedRequests, cancellationToken));
    }

    [HttpPost("activities/{activityId:guid}/rate")]
    [HasPermission(Permissions.Billing.GenerateInvoices)]
    public async Task<ActionResult<BillableActivityDto>> RateActivity(Guid activityId, CancellationToken cancellationToken = default)
    {
        var activity = await _db.BillableActivities.AsNoTracking().FirstOrDefaultAsync(a => a.Id == activityId, cancellationToken);
        if (activity == null)
        {
            return NotFound(new { message = $"BillableActivity '{activityId}' not found." });
        }

        var scope = await _auth.AuthorizeClientOperationAsync(
            activity.ClientId, activity.FacilityId, BillingAccessMode.ExecuteBilling, requireClientId: true, cancellationToken);

        var rated = await _ratingEngine.RateActivityAsync(activityId, scope.Caller.UserId, cancellationToken);
        return Ok(BillingApiMappings.ToDto(rated));
    }

    [HttpPost("activities/rate-batch")]
    [HasPermission(Permissions.Billing.GenerateInvoices)]
    public async Task<ActionResult<RatingBatchResultDto>> RateActivitiesBatch(
        [FromBody] RateBatchActivitiesRequest request,
        CancellationToken cancellationToken = default)
    {
        var scope = await _auth.AuthorizeClientOperationAsync(
            request.ClientId, request.FacilityId, BillingAccessMode.ExecuteBilling, requireClientId: true, allowClientWideForScopedStaffMutation: true, cancellationToken);

        if (request.BillingPeriodId.HasValue)
        {
            var period = await _db.BillingPeriods.AsNoTracking().FirstOrDefaultAsync(p => p.Id == request.BillingPeriodId.Value, cancellationToken)
                ?? throw new EntityNotFoundException("BillingPeriod", request.BillingPeriodId.Value);
            if (period.ClientId != scope.ScopedClientId!.Value)
            {
                throw new ValidationException(nameof(request.BillingPeriodId), $"BillingPeriod '{request.BillingPeriodId.Value}' does not belong to Client '{scope.ScopedClientId.Value}'.");
            }
            if (period.FacilityId.HasValue && scope.ScopedFacilityId.HasValue && period.FacilityId.Value != scope.ScopedFacilityId.Value)
            {
                throw new ForbiddenException($"BillingPeriod '{period.PeriodCode}' belongs to facility '{period.FacilityId.Value}' outside caller scope.");
            }
        }

        var result = await _ratingEngine.RateActivitiesBatchAsync(
            scope.ScopedClientId!.Value,
            scope.ScopedFacilityId,
            request.BillingPeriodId,
            scope.Caller.UserId,
            cancellationToken);

        return Ok(BillingApiMappings.ToDto(result));
    }

    [HttpPost("storage/snapshots/{snapshotId:guid}/rate")]
    [HasPermission(Permissions.Billing.GenerateInvoices)]
    public async Task<ActionResult<StorageBillingRunResultDto>> RateDailyStorageSnapshot(
        Guid snapshotId,
        CancellationToken cancellationToken = default)
    {
        var snapshot = await _db.DailyInventorySnapshots.AsNoTracking().FirstOrDefaultAsync(s => s.Id == snapshotId, cancellationToken);
        if (snapshot == null)
        {
            return NotFound(new { message = $"DailyInventorySnapshot '{snapshotId}' not found." });
        }

        var scope = await _auth.AuthorizeClientOperationAsync(
            snapshot.ClientId, snapshot.FacilityId, BillingAccessMode.ExecuteBilling, requireClientId: true, cancellationToken);

        var result = await _storageBilling.RateDailyStorageSnapshotAsync(snapshotId, scope.Caller.UserId, cancellationToken);
        return Ok(BillingApiMappings.ToDto(result));
    }

    [HttpPost("periods/{periodId:guid}/reconcile-spend")]
    [HasPermission(Permissions.Billing.GenerateInvoices)]
    public async Task<ActionResult<PeriodSpendReconciliationResult>> ReconcilePeriodSpend(
        Guid periodId,
        [FromBody] ReconcilePeriodSpendRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        var period = await _db.BillingPeriods.AsNoTracking().FirstOrDefaultAsync(p => p.Id == periodId, cancellationToken);
        if (period == null)
        {
            return NotFound(new { message = $"BillingPeriod '{periodId}' not found." });
        }

        if (request?.ClientId is { } reqClient && reqClient != Guid.Empty && reqClient != period.ClientId)
        {
            throw new ValidationException(nameof(request.ClientId), $"ClientId '{reqClient}' does not match BillingPeriod '{periodId}' client.");
        }

        if (period.FacilityId.HasValue && request?.FacilityId is { } reqFac && reqFac != Guid.Empty && reqFac != period.FacilityId.Value)
        {
            throw new ValidationException(nameof(request.FacilityId), $"FacilityId '{reqFac}' does not match BillingPeriod '{periodId}' facility '{period.FacilityId.Value}'.");
        }

        var scope = await _auth.AuthorizeClientOperationAsync(
            period.ClientId,
            period.FacilityId,
            BillingAccessMode.ExecuteBilling,
            requireClientId: true,
            allowClientWideForScopedStaffMutation: false,
            cancellationToken);

        var result = await _storageBilling.ReconcilePeriodSpendCommitmentAsync(
            period.ClientId,
            periodId,
            scope.ScopedFacilityId,
            scope.Caller.UserId,
            cancellationToken);

        return Ok(result);
    }

    [HttpPost("runs/preview")]
    [HasPermission(Permissions.Billing.GenerateInvoices)]
    public async Task<ActionResult<BillingRunResult>> PreviewBillingRun(
        [FromBody] ExecuteBillingRunApiRequest request,
        CancellationToken cancellationToken = default)
    {
        var period = await ValidatePeriodBelongsToClientAsync(request.BillingPeriodId, request.ClientId, cancellationToken);
        if (period.FacilityId.HasValue && request.FacilityId.HasValue && request.FacilityId.Value != period.FacilityId.Value)
        {
            throw new ValidationException(nameof(request.FacilityId), $"FacilityId '{request.FacilityId.Value}' does not match BillingPeriod '{period.PeriodCode}' facility '{period.FacilityId.Value}'.");
        }

        var scope = await _auth.AuthorizeClientOperationAsync(
            request.ClientId,
            request.FacilityId ?? period.FacilityId,
            BillingAccessMode.ExecuteBilling,
            requireClientId: true,
            allowClientWideForScopedStaffMutation: true,
            cancellationToken);

        var result = await _billingRunService.ExecuteBillingRunAsync(new BillingRunRequest(
            scope.ScopedClientId!.Value,
            request.BillingPeriodId,
            scope.Caller.UserId,
            scope.ScopedFacilityId,
            DryRun: true,
            ConsolidateByFacility: request.ConsolidateByFacility,
            TaxRate: request.TaxRate,
            PaymentTermsDays: request.PaymentTermsDays,
            LegalEntityId: request.LegalEntityId,
            TaxJurisdictionId: request.TaxJurisdictionId), cancellationToken);

        return Ok(result);
    }

    [HttpPost("runs")]
    [HasPermission(Permissions.Billing.GenerateInvoices)]
    public async Task<ActionResult<BillingRunResult>> ExecuteBillingRun(
        [FromBody] ExecuteBillingRunApiRequest request,
        CancellationToken cancellationToken = default)
    {
        var period = await ValidatePeriodBelongsToClientAsync(request.BillingPeriodId, request.ClientId, cancellationToken);
        if (period.FacilityId.HasValue && request.FacilityId.HasValue && request.FacilityId.Value != period.FacilityId.Value)
        {
            throw new ValidationException(nameof(request.FacilityId), $"FacilityId '{request.FacilityId.Value}' does not match BillingPeriod '{period.PeriodCode}' facility '{period.FacilityId.Value}'.");
        }

        // Committed billing runs seal the BillingPeriod. Facility-scoped Staff cannot seal client-wide (FacilityId == null) periods.
        var effectiveAuthFacility = request.DryRun
            ? (request.FacilityId ?? period.FacilityId)
            : period.FacilityId;

        var scope = await _auth.AuthorizeClientOperationAsync(
            request.ClientId,
            effectiveAuthFacility,
            BillingAccessMode.ExecuteBilling,
            requireClientId: true,
            allowClientWideForScopedStaffMutation: request.DryRun,
            cancellationToken);

        var result = await _billingRunService.ExecuteBillingRunAsync(new BillingRunRequest(
            scope.ScopedClientId!.Value,
            request.BillingPeriodId,
            scope.Caller.UserId,
            request.DryRun ? scope.ScopedFacilityId : (period.FacilityId ?? request.FacilityId),
            DryRun: request.DryRun,
            ConsolidateByFacility: request.ConsolidateByFacility,
            TaxRate: request.TaxRate,
            PaymentTermsDays: request.PaymentTermsDays,
            LegalEntityId: request.LegalEntityId,
            TaxJurisdictionId: request.TaxJurisdictionId), cancellationToken);

        return Ok(result);
    }

    private async Task<Domain.Entities.Billing.BillingPeriod> ValidatePeriodBelongsToClientAsync(Guid periodId, Guid clientId, CancellationToken cancellationToken)
    {
        var period = await _db.BillingPeriods.AsNoTracking().FirstOrDefaultAsync(p => p.Id == periodId, cancellationToken)
            ?? throw new EntityNotFoundException("BillingPeriod", periodId);
        if (clientId != Guid.Empty && period.ClientId != clientId)
        {
            throw new ValidationException(nameof(periodId), $"BillingPeriod '{periodId}' does not belong to Client '{clientId}'.");
        }
        return period;
    }
}
