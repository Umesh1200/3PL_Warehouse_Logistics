using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Analytics;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure.Authorization;
using Warehouse3PL.Infrastructure.Services.Analytics;

namespace Warehouse3PL.WebApi.Controllers;

[Authorize]
[Tags("Analytics - Workforce & Labor Productivity")]
[Route("api/v1/analytics/workforce")]
public class WorkforceAnalyticsController : BaseApiController
{
    private readonly IAnalyticsQueryService _analyticsQueryService;
    private readonly IAnalyticsProjectionService _analyticsProjectionService;
    private readonly AnalyticsAuthorization _auth;
    private readonly IApplicationDbContext _dbContext;

    public WorkforceAnalyticsController(
        IAnalyticsQueryService analyticsQueryService,
        IAnalyticsProjectionService analyticsProjectionService,
        AnalyticsAuthorization auth,
        IApplicationDbContext dbContext)
    {
        _analyticsQueryService = analyticsQueryService ?? throw new ArgumentNullException(nameof(analyticsQueryService));
        _analyticsProjectionService = analyticsProjectionService ?? throw new ArgumentNullException(nameof(analyticsProjectionService));
        _auth = auth ?? throw new ArgumentNullException(nameof(auth));
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
    }

    [HttpGet("worker/{workerUserId}")]
    [HasAnyPermission(Permissions.Analytics.WorkforceView, Permissions.Analytics.WorkforceSelfView)]
    [ProducesResponseType(typeof(IReadOnlyList<WorkerProductivityDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetWorkerProductivity(
        [FromRoute] Guid workerUserId,
        [FromQuery] DateTime? startDateUtc,
        [FromQuery] DateTime? endDateUtc,
        CancellationToken ct)
    {
        var scope = await _auth.AuthorizeWorkforceWorkerReadAsync(workerUserId, ct);
        var start = startDateUtc ?? DateTime.UtcNow.Date.AddDays(-7);
        var end = endDateUtc ?? DateTime.UtcNow;
        var hasElevated = scope.IsSuperAdmin || scope.Permissions.Contains(Permissions.Analytics.WorkforceView);

        var result = await _analyticsQueryService.GetWorkerProductivityAsync(
            workerUserId, start, end, scope.UserId, hasElevated, ct, authorizedScope: scope);
        return Ok(result);
    }

    [HttpGet("facility/{facilityId}")]
    [HasPermission(Permissions.Analytics.WorkforceView)]
    [ProducesResponseType(typeof(FacilityWorkforceSummaryDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetFacilityWorkforceSummary(
        [FromRoute] Guid facilityId,
        [FromQuery] DateTime? dateUtc,
        CancellationToken ct)
    {
        var scope = await _auth.AuthorizeReadAsync(
            [Permissions.Analytics.WorkforceView], facilityId, null,
            allowClient: false, allowNullFacilityForMultiFacility: false, ct: ct);
        var date = dateUtc ?? DateTime.UtcNow;
        var result = await _analyticsQueryService.GetFacilityWorkforceSummaryAsync(
            scope.FacilityId ?? facilityId, date, ct, authorizedScope: scope);
        return Ok(result);
    }

    [HttpGet("worker/{workerUserId}/task-logs")]
    [HasAnyPermission(Permissions.Analytics.WorkforceView, Permissions.Analytics.WorkforceSelfView)]
    [ProducesResponseType(typeof(IReadOnlyList<WorkerTaskExecutionLogDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetWorkerTaskExecutionLogs(
        [FromRoute] Guid workerUserId,
        [FromQuery] DateTime? startDateUtc,
        [FromQuery] DateTime? endDateUtc,
        CancellationToken ct)
    {
        var scope = await _auth.AuthorizeWorkforceWorkerReadAsync(workerUserId, ct);
        var start = startDateUtc ?? DateTime.UtcNow.Date;
        var end = endDateUtc ?? DateTime.UtcNow;
        var hasElevated = scope.IsSuperAdmin || scope.Permissions.Contains(Permissions.Analytics.WorkforceView);

        var result = await _analyticsQueryService.GetWorkerTaskExecutionLogsAsync(
            workerUserId, start, end, scope.UserId, hasElevated, ct, authorizedScope: scope);
        return Ok(result);
    }

    [HttpGet("worker/{workerUserId}/idle-intervals")]
    [HasAnyPermission(Permissions.Analytics.WorkforceView, Permissions.Analytics.WorkforceSelfView)]
    [ProducesResponseType(typeof(IReadOnlyList<WorkerIdleIntervalDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetWorkerIdleIntervals(
        [FromRoute] Guid workerUserId,
        [FromQuery] DateTime? startDateUtc,
        [FromQuery] DateTime? endDateUtc,
        CancellationToken ct)
    {
        var scope = await _auth.AuthorizeWorkforceWorkerReadAsync(workerUserId, ct);
        var start = startDateUtc ?? DateTime.UtcNow.Date;
        var end = endDateUtc ?? DateTime.UtcNow;
        var hasElevated = scope.IsSuperAdmin || scope.Permissions.Contains(Permissions.Analytics.WorkforceView);

        var result = await _analyticsQueryService.GetWorkerIdleIntervalsAsync(
            workerUserId, start, end, scope.UserId, hasElevated, ct, authorizedScope: scope);
        return Ok(result);
    }

    [HttpGet("standards")]
    [HasAnyPermission(Permissions.Analytics.WorkforceView, Permissions.Analytics.WorkforceManageStandards)]
    [ProducesResponseType(typeof(IReadOnlyList<LaborStandardProfileDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetLaborStandardProfiles(
        [FromQuery] Guid? facilityId,
        [FromQuery] WarehouseLaborActivityType? activityType,
        [FromQuery] Guid? zoneId,
        [FromQuery] bool includeInactive = false,
        CancellationToken ct = default)
    {
        var scope = await _auth.AuthorizeReadAsync(
            [Permissions.Analytics.WorkforceView, Permissions.Analytics.WorkforceManageStandards], facilityId, null,
            allowClient: false, allowNullFacilityForMultiFacility: true, ct: ct);

        if (zoneId.HasValue)
        {
            await _auth.ValidateZoneOwnershipAsync(zoneId, scope.FacilityId, ct);
        }

        var result = await _analyticsQueryService.GetLaborStandardProfilesAsync(
            scope.FacilityId, activityType, zoneId, ct, includeInactive, authorizedScope: scope);
        return Ok(result);
    }

    private static bool HasMonetaryConfigAuthority(AuthorizedAnalyticsScope scope) =>
        scope.IsSuperAdmin ||
        (scope.Permissions.Contains(Permissions.Analytics.WorkforceManageStandards) &&
         scope.Permissions.Contains(Permissions.Analytics.WorkforceCostView));

    private static bool HalfOpenIntervalsOverlap(DateTime aStart, DateTime? aEnd, DateTime bStart, DateTime? bEnd)
    {
        var aBeforeB = aEnd.HasValue && aEnd.Value <= bStart;
        var bBeforeA = bEnd.HasValue && bEnd.Value <= aStart;
        return !aBeforeB && !bBeforeA;
    }

    private async Task ValidateStandardVersionAndOverlapAsync(
        Guid? excludeId,
        Guid? facilityId,
        Guid? zoneId,
        WarehouseLaborActivityType activityType,
        string department,
        int version,
        DateTime effectiveFromUtc,
        DateTime? effectiveToUtc,
        bool isActive,
        bool requireMonotonicVersion,
        CancellationToken ct)
    {
        var normDept = string.IsNullOrWhiteSpace(department) ? activityType.ToString() : department.Trim();
        var siblings = await _dbContext.LaborStandardProfiles
            .AsNoTracking()
            .Where(p => p.FacilityId == facilityId &&
                        p.ZoneId == zoneId &&
                        p.ActivityType == activityType &&
                        p.Department == normDept &&
                        (!excludeId.HasValue || p.Id != excludeId.Value))
            .ToListAsync(ct);

        if (siblings.Any(p => p.Version == version))
        {
            throw new ValidationException("Version", $"Labor standard version {version} already exists for this scope ({activityType}/{normDept}). Increment Version.");
        }

        if (requireMonotonicVersion && siblings.Count > 0)
        {
            var maxVersion = siblings.Max(p => p.Version);
            if (version <= maxVersion)
            {
                throw new ValidationException("Version", $"New labor standard version ({version}) must be strictly greater than existing max version ({maxVersion}) for this scope.");
            }
        }

        if (isActive)
        {
            foreach (var activeSibling in siblings.Where(p => p.IsActive))
            {
                if (HalfOpenIntervalsOverlap(effectiveFromUtc, effectiveToUtc, activeSibling.EffectiveFromUtc, activeSibling.EffectiveToUtc))
                {
                    throw new ValidationException(
                        "EffectiveFromUtc",
                        $"Effective interval [{effectiveFromUtc:O}, {effectiveToUtc?.ToString("O") ?? "∞"}) overlaps active standard v{activeSibling.Version} ([{activeSibling.EffectiveFromUtc:O}, {activeSibling.EffectiveToUtc?.ToString("O") ?? "∞"})). End-date or deactivate the prior version first.");
                }
            }
        }
    }

    private async Task<T> ExecuteUnderStandardScopeLockAsync<T>(Guid? facilityId, WarehouseLaborActivityType activityType, Func<Task<T>> action, CancellationToken ct)
    {
        if (_dbContext is Microsoft.EntityFrameworkCore.DbContext efDb && efDb.Database.IsNpgsql())
        {
            var strategy = efDb.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(async () =>
            {
                await using var tx = await efDb.Database.BeginTransactionAsync(ct);
                var lockKey = $"workforce_std:{(facilityId.HasValue ? facilityId.Value.ToString("N") : "GLOBAL")}:{activityType}";
                await efDb.Database.ExecuteSqlInterpolatedAsync(
                    $"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0::bigint))",
                    ct);
                var res = await action();
                await tx.CommitAsync(ct);
                return res;
            });
        }

        return await action();
    }

    [HttpPost("standards")]
    [HasPermission(Permissions.Analytics.WorkforceManageStandards)]
    [ProducesResponseType(typeof(LaborStandardProfileDto), StatusCodes.Status201Created)]
    public async Task<IActionResult> CreateOrUpdateStandardProfile(
        [FromBody] CreateLaborStandardProfileRequest request,
        CancellationToken ct)
    {
        var scope = await _auth.AuthorizeMutationAsync(
            [Permissions.Analytics.WorkforceManageStandards], request.FacilityId, null,
            allowClient: false, allowGlobalScope: true, ct: ct);

        await _auth.ValidateZoneOwnershipAsync(request.ZoneId, scope.FacilityId, ct);

        // P753-F05: Explicit monetary configuration authorization contract
        var touchesMonetary = request.StandardHourlyWageRate.HasValue || !string.IsNullOrWhiteSpace(request.CurrencyCode);
        if (touchesMonetary && !HasMonetaryConfigAuthority(scope))
        {
            throw new ForbiddenException("Configuring StandardHourlyWageRate or CurrencyCode requires both analytics:workforce:manage-standards and analytics:workforce:cost-view permissions.");
        }

        if (!string.IsNullOrWhiteSpace(request.CurrencyCode))
        {
            var isValidCurrency = await WorkforceScheduleContextResolver.IsCurrencyActiveInMasterAsync(
                _dbContext, request.CurrencyCode, ct);
            if (!isValidCurrency)
            {
                throw new ValidationException("CurrencyCode", $"Currency '{request.CurrencyCode}' is not an active ISO-4217 currency in CurrencyMaster.");
            }
        }

        var profile = LaborStandardProfile.Create(
            request.ActivityType,
            request.Department,
            request.BaseSetupSeconds,
            request.SecondsPerUnit,
            request.SecondsPerLine,
            request.SecondsPerCarton,
            request.SecondsPerPallet,
            request.SecondsPerTravelMeter,
            scope.FacilityId,
            request.ZoneId,
            request.ZoneType,
            request.EquipmentFactor,
            request.ComplexityMultiplier,
            request.Version,
            request.EffectiveFromUtc,
            request.EffectiveToUtc,
            request.IsActive,
            request.DefaultShiftMinutes,
            request.DefaultScheduledBreakMinutes,
            request.CurrencyCode,
            request.StandardHourlyWageRate);

        await ExecuteUnderStandardScopeLockAsync(scope.FacilityId, profile.ActivityType, async () =>
        {
            await ValidateStandardVersionAndOverlapAsync(
                excludeId: null,
                profile.FacilityId,
                profile.ZoneId,
                profile.ActivityType,
                profile.Department,
                profile.Version,
                profile.EffectiveFromUtc,
                profile.EffectiveToUtc,
                profile.IsActive,
                requireMonotonicVersion: true,
                ct);
            await _analyticsProjectionService.UpsertLaborStandardProfileAsync(profile, ct);
            return true;
        }, ct);

        var includeCosts = scope.IsSuperAdmin || scope.Permissions.Contains(Permissions.Analytics.WorkforceCostView);
        var dto = MapProfileToDto(profile, includeCosts);

        return CreatedAtAction(nameof(GetLaborStandardProfiles), new { facilityId = profile.FacilityId }, dto);
    }

    [HttpPut("standards/{standardId:guid}")]
    [HasPermission(Permissions.Analytics.WorkforceManageStandards)]
    [ProducesResponseType(typeof(LaborStandardProfileDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateStandardProfile(
        [FromRoute] Guid standardId,
        [FromBody] UpdateLaborStandardProfileRequest request,
        CancellationToken ct)
    {
        var existing = await _dbContext.LaborStandardProfiles
            .FirstOrDefaultAsync(p => p.Id == standardId, ct);

        if (existing == null)
        {
            return NotFound(new { error = "Labor standard profile not found." });
        }

        // Authorize mutation against BOTH existing record scope and requested target scope
        var existingScope = await _auth.AuthorizeMutationAsync(
            [Permissions.Analytics.WorkforceManageStandards], existing.FacilityId, null,
            allowClient: false, allowGlobalScope: true, ct: ct);

        var targetFacilityId = request.FacilityId ?? existing.FacilityId;
        var targetScope = await _auth.AuthorizeMutationAsync(
            [Permissions.Analytics.WorkforceManageStandards], targetFacilityId, null,
            allowClient: false, allowGlobalScope: true, ct: ct);

        await _auth.ValidateZoneOwnershipAsync(request.ZoneId ?? existing.ZoneId, targetScope.FacilityId, ct);

        // P753-F05: Reject unauthorized monetary configuration mutations (including partial or currency-only updates)
        var touchesMonetary = request.StandardHourlyWageRate.HasValue || request.CurrencyCode != null;
        if (touchesMonetary && !HasMonetaryConfigAuthority(existingScope))
        {
            throw new ForbiddenException("Modifying StandardHourlyWageRate or CurrencyCode requires both analytics:workforce:manage-standards and analytics:workforce:cost-view permissions.");
        }

        // P753-F06: Prevent currency-only redenomination of an existing configured standard wage
        var normalizedReqCurr = string.IsNullOrWhiteSpace(request.CurrencyCode) ? null : request.CurrencyCode.Trim().ToUpperInvariant();
        if (request.CurrencyCode != null &&
            !string.Equals(normalizedReqCurr, existing.CurrencyCode, StringComparison.OrdinalIgnoreCase) &&
            existing.StandardHourlyWageRate.HasValue &&
            !request.StandardHourlyWageRate.HasValue)
        {
            throw new ValidationException("CurrencyCode", "Cannot change CurrencyCode without explicitly supplying StandardHourlyWageRate; currency-only redenomination is prohibited.");
        }

        var effectiveCurrency = request.CurrencyCode != null ? normalizedReqCurr : existing.CurrencyCode;
        if (!string.IsNullOrWhiteSpace(effectiveCurrency))
        {
            var isValidCurrency = await WorkforceScheduleContextResolver.IsCurrencyActiveInMasterAsync(
                _dbContext, effectiveCurrency, ct);
            if (!isValidCurrency)
            {
                throw new ValidationException("CurrencyCode", $"Currency '{effectiveCurrency}' is not an active ISO-4217 currency in CurrencyMaster.");
            }
        }

        var updatedDto = await ExecuteUnderStandardScopeLockAsync(targetScope.FacilityId, request.ActivityType ?? existing.ActivityType, async () =>
        {
            // P753-F06: Protect consumed historical standards from same-ID material mutation!
            var consumedMaxCompletedAtUtc = await _dbContext.WorkerTaskExecutionLogs
                .AsNoTracking()
                .Where(l => l.StandardProfileId == standardId)
                .Select(l => (DateTime?)l.CompletedAtUtc)
                .MaxAsync(ct);

            var isConsumed = consumedMaxCompletedAtUtc.HasValue;
            if (isConsumed)
            {
                var hasMaterialChange =
                    (request.ActivityType.HasValue && request.ActivityType.Value != existing.ActivityType) ||
                    (request.Department != null && !string.Equals(request.Department.Trim(), existing.Department, StringComparison.Ordinal)) ||
                    (request.BaseSetupSeconds.HasValue && request.BaseSetupSeconds.Value != existing.BaseSetupSeconds) ||
                    (request.SecondsPerUnit.HasValue && request.SecondsPerUnit.Value != existing.SecondsPerUnit) ||
                    (request.SecondsPerLine.HasValue && request.SecondsPerLine.Value != existing.SecondsPerLine) ||
                    (request.SecondsPerCarton.HasValue && request.SecondsPerCarton.Value != existing.SecondsPerCarton) ||
                    (request.SecondsPerPallet.HasValue && request.SecondsPerPallet.Value != existing.SecondsPerPallet) ||
                    (request.SecondsPerTravelMeter.HasValue && request.SecondsPerTravelMeter.Value != existing.SecondsPerTravelMeter) ||
                    (request.EquipmentFactor.HasValue && request.EquipmentFactor.Value != existing.EquipmentFactor) ||
                    (request.ComplexityMultiplier.HasValue && request.ComplexityMultiplier.Value != existing.ComplexityMultiplier) ||
                    (request.FacilityId.HasValue && request.FacilityId.Value != existing.FacilityId) ||
                    (request.ZoneId.HasValue && request.ZoneId.Value != existing.ZoneId) ||
                    (request.ZoneType.HasValue && request.ZoneType.Value != existing.ZoneType) ||
                    (request.Version.HasValue && request.Version.Value != existing.Version) ||
                    (request.EffectiveFromUtc.HasValue && request.EffectiveFromUtc.Value != existing.EffectiveFromUtc) ||
                    (request.DefaultShiftMinutes.HasValue && request.DefaultShiftMinutes.Value != existing.DefaultShiftMinutes) ||
                    (request.DefaultScheduledBreakMinutes.HasValue && request.DefaultScheduledBreakMinutes.Value != existing.DefaultScheduledBreakMinutes) ||
                    (request.CurrencyCode != null && !string.Equals(normalizedReqCurr, existing.CurrencyCode, StringComparison.OrdinalIgnoreCase)) ||
                    (request.StandardHourlyWageRate.HasValue && request.StandardHourlyWageRate.Value != existing.StandardHourlyWageRate);

                if (hasMaterialChange)
                {
                    throw new InvalidDomainStateException(
                        $"Labor standard profile v{existing.Version} has already been consumed by historical task executions and cannot be materially overwritten in place. End-date or deactivate this version and create a new version (v{existing.Version + 1}) via POST /standards.");
                }

                if (request.EffectiveToUtc.HasValue && request.EffectiveToUtc.Value <= consumedMaxCompletedAtUtc!.Value)
                {
                    throw new ValidationException(
                        "EffectiveToUtc",
                        $"EffectiveToUtc ({request.EffectiveToUtc.Value:O}) must be strictly after the latest consumed historical task timestamp ({consumedMaxCompletedAtUtc.Value:O}).");
                }
            }

            // Validate domain invariants via factory before applying updates (preserves historical WorkerTaskExecutionLogs)
            var validated = LaborStandardProfile.Create(
                request.ActivityType ?? existing.ActivityType,
                request.Department ?? existing.Department,
                request.BaseSetupSeconds ?? existing.BaseSetupSeconds,
                request.SecondsPerUnit ?? existing.SecondsPerUnit,
                request.SecondsPerLine ?? existing.SecondsPerLine,
                request.SecondsPerCarton ?? existing.SecondsPerCarton,
                request.SecondsPerPallet ?? existing.SecondsPerPallet,
                request.SecondsPerTravelMeter ?? existing.SecondsPerTravelMeter,
                targetScope.FacilityId,
                request.ZoneId ?? existing.ZoneId,
                request.ZoneType ?? existing.ZoneType,
                request.EquipmentFactor ?? existing.EquipmentFactor,
                request.ComplexityMultiplier ?? existing.ComplexityMultiplier,
                request.Version ?? existing.Version,
                request.EffectiveFromUtc ?? existing.EffectiveFromUtc,
                request.EffectiveToUtc ?? existing.EffectiveToUtc,
                request.IsActive ?? existing.IsActive,
                request.DefaultShiftMinutes ?? existing.DefaultShiftMinutes,
                request.DefaultScheduledBreakMinutes ?? existing.DefaultScheduledBreakMinutes,
                effectiveCurrency,
                request.StandardHourlyWageRate ?? existing.StandardHourlyWageRate);

            validated.Id = existing.Id;

            await ValidateStandardVersionAndOverlapAsync(
                excludeId: existing.Id,
                validated.FacilityId,
                validated.ZoneId,
                validated.ActivityType,
                validated.Department,
                validated.Version,
                validated.EffectiveFromUtc,
                validated.EffectiveToUtc,
                validated.IsActive,
                requireMonotonicVersion: false,
                ct);

            await _analyticsProjectionService.UpsertLaborStandardProfileAsync(validated, ct);

            var includeCosts = existingScope.IsSuperAdmin || existingScope.Permissions.Contains(Permissions.Analytics.WorkforceCostView);
            return MapProfileToDto(validated, includeCosts);
        }, ct);

        return Ok(updatedDto);
    }

    [HttpGet("facility/{facilityId}/workers")]
    [HasPermission(Permissions.Analytics.WorkforceView)]
    [ProducesResponseType(typeof(IReadOnlyList<FacilityWorkerRosterItemDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetFacilityWorkers(
        [FromRoute] Guid facilityId,
        [FromQuery] DateTime? startDateUtc,
        [FromQuery] DateTime? endDateUtc,
        [FromQuery] string? department,
        CancellationToken ct)
    {
        var scope = await _auth.AuthorizeReadAsync(
            [Permissions.Analytics.WorkforceView], facilityId, null,
            allowClient: false, allowNullFacilityForMultiFacility: false, ct: ct);

        var start = startDateUtc ?? DateTime.UtcNow.Date.AddDays(-7);
        var end = endDateUtc ?? DateTime.UtcNow;
        var result = await _analyticsQueryService.GetFacilityWorkersAsync(
            scope.FacilityId ?? facilityId, start, end, department, ct, authorizedScope: scope);
        return Ok(result);
    }

    [HttpGet("facility/{facilityId}/trends")]
    [HasPermission(Permissions.Analytics.WorkforceView)]
    [ProducesResponseType(typeof(IReadOnlyList<WorkforceDailyTrendPointDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetFacilityWorkforceTrends(
        [FromRoute] Guid facilityId,
        [FromQuery] DateTime? startDateUtc,
        [FromQuery] DateTime? endDateUtc,
        CancellationToken ct)
    {
        var scope = await _auth.AuthorizeReadAsync(
            [Permissions.Analytics.WorkforceView], facilityId, null,
            allowClient: false, allowNullFacilityForMultiFacility: false, ct: ct);

        var start = startDateUtc ?? DateTime.UtcNow.Date.AddDays(-14);
        var end = endDateUtc ?? DateTime.UtcNow;
        var result = await _analyticsQueryService.GetFacilityWorkforceTrendsAsync(
            scope.FacilityId ?? facilityId, start, end, ct, authorizedScope: scope);
        return Ok(result);
    }

    [HttpPost("facility/{facilityId}/recalculate")]
    [HasPermission(Permissions.Analytics.WorkforceManageStandards)]
    [ProducesResponseType(typeof(WorkforceRecalculationResultDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> RecalculateFacilityWorkforce(
        [FromRoute] Guid facilityId,
        [FromBody] RecalculateWorkforceRequest? request,
        CancellationToken ct)
    {
        var scope = await _auth.AuthorizeMutationAsync(
            [Permissions.Analytics.WorkforceManageStandards], facilityId, null,
            allowClient: false, allowGlobalScope: false, ct: ct);

        var start = request?.StartDateUtc ?? DateTime.UtcNow.Date.AddDays(-7);
        var end = request?.EndDateUtc ?? DateTime.UtcNow.Date;
        var result = await _analyticsProjectionService.RecalculateFacilityWorkforceSummariesAsync(
            scope.FacilityId ?? facilityId, start, end, ct, request?.AllowEstimatedReevaluation ?? false);
        return Ok(result);
    }

    [HttpGet("facility/{facilityId}/cost-analysis")]
    [HasPermission(Permissions.Analytics.WorkforceCostView)]
    [ProducesResponseType(typeof(LaborCostAnalysisDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetLaborCostAnalysis(
        [FromRoute] Guid facilityId,
        [FromQuery] DateTime? startDateUtc,
        [FromQuery] DateTime? endDateUtc,
        CancellationToken ct)
    {
        var scope = await _auth.AuthorizeReadAsync(
            [Permissions.Analytics.WorkforceCostView], facilityId, null,
            allowClient: false, allowNullFacilityForMultiFacility: false, ct: ct);
        var start = startDateUtc ?? DateTime.UtcNow.Date.AddDays(-30);
        var end = endDateUtc ?? DateTime.UtcNow;
        var result = await _analyticsQueryService.GetLaborCostAnalysisAsync(
            scope.FacilityId ?? facilityId, start, end, ct, authorizedScope: scope);
        return Ok(result);
    }

    private static LaborStandardProfileDto MapProfileToDto(LaborStandardProfile profile, bool includeCosts) => new()
    {
        Id = profile.Id,
        FacilityId = profile.FacilityId,
        ZoneId = profile.ZoneId,
        ZoneType = profile.ZoneType,
        ActivityType = profile.ActivityType,
        Department = profile.Department,
        BaseSetupSeconds = profile.BaseSetupSeconds,
        SecondsPerUnit = profile.SecondsPerUnit,
        SecondsPerLine = profile.SecondsPerLine,
        SecondsPerCarton = profile.SecondsPerCarton,
        SecondsPerPallet = profile.SecondsPerPallet,
        SecondsPerTravelMeter = profile.SecondsPerTravelMeter,
        EquipmentFactor = profile.EquipmentFactor,
        ComplexityMultiplier = profile.ComplexityMultiplier,
        Version = profile.Version,
        EffectiveFromUtc = profile.EffectiveFromUtc,
        EffectiveToUtc = profile.EffectiveToUtc,
        IsActive = profile.IsActive,
        DefaultShiftMinutes = profile.DefaultShiftMinutes,
        DefaultScheduledBreakMinutes = profile.DefaultScheduledBreakMinutes,
        CurrencyCode = includeCosts ? profile.CurrencyCode : null,
        StandardHourlyWageRate = includeCosts ? profile.StandardHourlyWageRate : null,
        EconomicCostBasis = includeCosts
            ? (profile.StandardHourlyWageRate.HasValue && !string.IsNullOrWhiteSpace(profile.CurrencyCode)
                ? "ConfiguredStandardWageRate"
                : "UnavailableUnconfiguredStandardWage")
            : null
    };
}

public record CreateLaborStandardProfileRequest(
    WarehouseLaborActivityType ActivityType,
    string Department,
    decimal BaseSetupSeconds,
    decimal SecondsPerUnit = 0m,
    decimal SecondsPerLine = 0m,
    decimal SecondsPerCarton = 0m,
    decimal SecondsPerPallet = 0m,
    decimal SecondsPerTravelMeter = 0m,
    Guid? FacilityId = null,
    Guid? ZoneId = null,
    WarehouseZoneType? ZoneType = null,
    decimal EquipmentFactor = 1.0m,
    decimal ComplexityMultiplier = 1.0m,
    int Version = 1,
    DateTime? EffectiveFromUtc = null,
    DateTime? EffectiveToUtc = null,
    bool IsActive = true,
    decimal? DefaultShiftMinutes = null,
    decimal? DefaultScheduledBreakMinutes = null,
    string? CurrencyCode = null,
    decimal? StandardHourlyWageRate = null);

public record UpdateLaborStandardProfileRequest(
    WarehouseLaborActivityType? ActivityType = null,
    string? Department = null,
    decimal? BaseSetupSeconds = null,
    decimal? SecondsPerUnit = null,
    decimal? SecondsPerLine = null,
    decimal? SecondsPerCarton = null,
    decimal? SecondsPerPallet = null,
    decimal? SecondsPerTravelMeter = null,
    Guid? FacilityId = null,
    Guid? ZoneId = null,
    WarehouseZoneType? ZoneType = null,
    decimal? EquipmentFactor = null,
    decimal? ComplexityMultiplier = null,
    int? Version = null,
    DateTime? EffectiveFromUtc = null,
    DateTime? EffectiveToUtc = null,
    bool? IsActive = null,
    decimal? DefaultShiftMinutes = null,
    decimal? DefaultScheduledBreakMinutes = null,
    string? CurrencyCode = null,
    decimal? StandardHourlyWageRate = null);

public record RecalculateWorkforceRequest(
    DateTime? StartDateUtc = null,
    DateTime? EndDateUtc = null,
    bool AllowEstimatedReevaluation = false);
