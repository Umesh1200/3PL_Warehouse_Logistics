using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Entities.Analytics;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Infrastructure.Authorization;

namespace Warehouse3PL.WebApi.Controllers;

[Authorize]
[Tags("Analytics - Workforce & Labor Productivity")]
[Route("api/v1/analytics/workforce")]
public class WorkforceAnalyticsController : BaseApiController
{
    private readonly IAnalyticsQueryService _analyticsQueryService;
    private readonly IAnalyticsProjectionService _analyticsProjectionService;
    private readonly AnalyticsAuthorization _auth;

    public WorkforceAnalyticsController(
        IAnalyticsQueryService analyticsQueryService,
        IAnalyticsProjectionService analyticsProjectionService,
        AnalyticsAuthorization auth)
    {
        _analyticsQueryService = analyticsQueryService ?? throw new ArgumentNullException(nameof(analyticsQueryService));
        _analyticsProjectionService = analyticsProjectionService ?? throw new ArgumentNullException(nameof(analyticsProjectionService));
        _auth = auth ?? throw new ArgumentNullException(nameof(auth));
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
    [HasPermission(Permissions.Analytics.WorkforceView)]
    [ProducesResponseType(typeof(IReadOnlyList<LaborStandardProfileDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetLaborStandardProfiles(
        [FromQuery] Guid? facilityId,
        [FromQuery] WarehouseLaborActivityType? activityType,
        [FromQuery] Guid? zoneId,
        CancellationToken ct)
    {
        var scope = await _auth.AuthorizeReadAsync(
            [Permissions.Analytics.WorkforceView], facilityId, null,
            allowClient: false, allowNullFacilityForMultiFacility: true, ct: ct);

        if (zoneId.HasValue)
        {
            await _auth.ValidateZoneOwnershipAsync(zoneId, scope.FacilityId, ct);
        }

        var result = await _analyticsQueryService.GetLaborStandardProfilesAsync(scope.FacilityId, activityType, zoneId, ct);
        return Ok(result);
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
            request.EffectiveFromUtc);

        await _analyticsProjectionService.UpsertLaborStandardProfileAsync(profile, ct);

        var dto = new LaborStandardProfileDto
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
            IsActive = profile.IsActive
        };

        return CreatedAtAction(nameof(GetLaborStandardProfiles), new { facilityId = profile.FacilityId }, dto);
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
    DateTime? EffectiveFromUtc = null);
