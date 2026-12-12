using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Infrastructure.Authorization;

namespace Warehouse3PL.WebApi.Controllers;

[Authorize]
[Tags("Analytics - Warehouse Space & Volume Utilization")]
[Route("api/v1/analytics/space-utilization")]
public class SpaceUtilizationAnalyticsController : BaseApiController
{
    private readonly IAnalyticsQueryService _analyticsQueryService;
    private readonly IAnalyticsProjectionService _projectionService;
    private readonly AnalyticsAuthorization _auth;

    public SpaceUtilizationAnalyticsController(
        IAnalyticsQueryService analyticsQueryService,
        IAnalyticsProjectionService projectionService,
        AnalyticsAuthorization auth)
    {
        _analyticsQueryService = analyticsQueryService ?? throw new ArgumentNullException(nameof(analyticsQueryService));
        _projectionService = projectionService ?? throw new ArgumentNullException(nameof(projectionService));
        _auth = auth ?? throw new ArgumentNullException(nameof(auth));
    }

    [HttpGet("facility/{facilityId}/summary")]
    [HasPermission(Permissions.Analytics.WarehouseHeatmapView)]
    [ProducesResponseType(typeof(FacilitySpaceUtilizationSummaryDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetFacilitySpaceUtilizationSummary(
        [FromRoute] Guid facilityId,
        [FromQuery] DateTime? asOfDateUtc,
        CancellationToken ct)
    {
        var scope = await _auth.AuthorizeReadAsync(
            [Permissions.Analytics.WarehouseHeatmapView], facilityId, null,
            allowClient: false, allowNullFacilityForMultiFacility: false, ct: ct);
        var result = await _analyticsQueryService.GetFacilitySpaceUtilizationSummaryAsync(
            scope.FacilityId ?? facilityId, asOfDateUtc, ct);
        return Ok(result);
    }

    [HttpGet("facility/{facilityId}/locations")]
    [HasPermission(Permissions.Analytics.WarehouseHeatmapView)]
    [ProducesResponseType(typeof(IReadOnlyList<LocationSpaceUtilizationDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetLocationSpaceUtilization(
        [FromRoute] Guid facilityId,
        [FromQuery] DateTime? asOfDateUtc,
        [FromQuery] Guid? zoneId,
        CancellationToken ct)
    {
        var scope = await _auth.AuthorizeReadAsync(
            [Permissions.Analytics.WarehouseHeatmapView], facilityId, null,
            allowClient: false, allowNullFacilityForMultiFacility: false, ct: ct);
        var effFacility = scope.FacilityId ?? facilityId;
        if (zoneId.HasValue)
        {
            await _auth.ValidateZoneOwnershipAsync(zoneId, effFacility, ct);
        }
        var result = await _analyticsQueryService.GetLocationSpaceUtilizationAsync(
            effFacility, asOfDateUtc, zoneId, ct);
        return Ok(result);
    }

    [HttpGet("facility/{facilityId}/alerts/over-capacity")]
    [HasPermission(Permissions.Analytics.WarehouseHeatmapView)]
    [ProducesResponseType(typeof(IReadOnlyList<OverCapacityAlertDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetOverCapacityAlerts(
        [FromRoute] Guid facilityId,
        [FromQuery] DateTime? asOfDateUtc,
        CancellationToken ct)
    {
        var scope = await _auth.AuthorizeReadAsync(
            [Permissions.Analytics.WarehouseHeatmapView], facilityId, null,
            allowClient: false, allowNullFacilityForMultiFacility: false, ct: ct);
        var result = await _analyticsQueryService.GetOverCapacityAlertsAsync(
            scope.FacilityId ?? facilityId, asOfDateUtc, ct);
        return Ok(result);
    }

    [HttpGet("facility/{facilityId}/history")]
    [HasPermission(Permissions.Analytics.WarehouseHeatmapView)]
    [ProducesResponseType(typeof(IReadOnlyList<SpaceUtilizationHistoryPointDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetFacilitySpaceUtilizationHistory(
        [FromRoute] Guid facilityId,
        [FromQuery] int days = 30,
        CancellationToken ct = default)
    {
        var scope = await _auth.AuthorizeReadAsync(
            [Permissions.Analytics.WarehouseHeatmapView], facilityId, null,
            allowClient: false, allowNullFacilityForMultiFacility: false, ct: ct);
        var result = await _analyticsQueryService.GetFacilitySpaceUtilizationHistoryAsync(
            scope.FacilityId ?? facilityId, days, ct);
        return Ok(result);
    }

    [HttpPost("facility/{facilityId}/refresh")]
    [HasPermission(Permissions.Analytics.SlottingManage)]
    [ProducesResponseType(typeof(SpaceUtilizationSnapshotRefreshResultDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> RefreshFacilitySpaceUtilizationSnapshots(
        [FromRoute] Guid facilityId,
        [FromQuery] DateTime? asOfDateUtc = null,
        CancellationToken ct = default)
    {
        var scope = await _auth.AuthorizeMutationAsync(
            [Permissions.Analytics.SlottingManage], facilityId, null,
            allowClient: false, allowGlobalScope: false, ct: ct);
        var result = await _projectionService.RefreshFacilitySpaceUtilizationSnapshotsAsync(
            scope.FacilityId ?? facilityId, asOfDateUtc, ct);
        return Ok(result);
    }
}
