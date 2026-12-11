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
    private readonly AnalyticsAuthorization? _auth;

    [Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructor]
    public SpaceUtilizationAnalyticsController(
        IAnalyticsQueryService analyticsQueryService,
        AnalyticsAuthorization auth)
    {
        _analyticsQueryService = analyticsQueryService;
        _auth = auth;
    }

    public SpaceUtilizationAnalyticsController(
        IAnalyticsQueryService analyticsQueryService,
        IAnalyticsProjectionService _,
        ICurrentUserContext __)
    {
        _analyticsQueryService = analyticsQueryService;
        _auth = null;
    }

    [HttpGet("facility/{facilityId}/summary")]
    [HasPermission(Permissions.Analytics.WarehouseHeatmapView)]
    [ProducesResponseType(typeof(FacilitySpaceUtilizationSummaryDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetFacilitySpaceUtilizationSummary(
        [FromRoute] Guid facilityId,
        [FromQuery] DateTime? asOfDateUtc,
        CancellationToken ct)
    {
        var effectiveFacility = facilityId;
        if (_auth != null)
        {
            var scope = await _auth.AuthorizeReadAsync(
                [Permissions.Analytics.WarehouseHeatmapView], facilityId, null,
                allowClient: false, allowNullFacilityForMultiFacility: false, ct: ct);
            effectiveFacility = scope.FacilityId ?? facilityId;
        }
        var result = await _analyticsQueryService.GetFacilitySpaceUtilizationSummaryAsync(
            effectiveFacility, asOfDateUtc, ct);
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
        var effectiveFacility = facilityId;
        if (_auth != null)
        {
            var scope = await _auth.AuthorizeReadAsync(
                [Permissions.Analytics.WarehouseHeatmapView], facilityId, null,
                allowClient: false, allowNullFacilityForMultiFacility: false, ct: ct);
            effectiveFacility = scope.FacilityId ?? facilityId;
        }
        var result = await _analyticsQueryService.GetLocationSpaceUtilizationAsync(
            effectiveFacility, asOfDateUtc, zoneId, ct);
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
        var effectiveFacility = facilityId;
        if (_auth != null)
        {
            var scope = await _auth.AuthorizeReadAsync(
                [Permissions.Analytics.WarehouseHeatmapView], facilityId, null,
                allowClient: false, allowNullFacilityForMultiFacility: false, ct: ct);
            effectiveFacility = scope.FacilityId ?? facilityId;
        }
        var result = await _analyticsQueryService.GetOverCapacityAlertsAsync(
            effectiveFacility, asOfDateUtc, ct);
        return Ok(result);
    }
}

