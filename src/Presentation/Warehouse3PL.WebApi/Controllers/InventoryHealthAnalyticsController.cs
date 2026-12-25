using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Infrastructure.Authorization;

namespace Warehouse3PL.WebApi.Controllers;

[Authorize]
[Tags("Analytics - Unified Inventory Health & Heatmaps")]
[Route("api/v1/analytics/inventory-health")]
public class InventoryHealthAnalyticsController : BaseApiController
{
    private readonly IAnalyticsQueryService _analyticsQueryService;
    private readonly AnalyticsAuthorization _analyticsAuth;

    public InventoryHealthAnalyticsController(
        IAnalyticsQueryService analyticsQueryService,
        AnalyticsAuthorization analyticsAuth)
    {
        _analyticsQueryService = analyticsQueryService ?? throw new ArgumentNullException(nameof(analyticsQueryService));
        _analyticsAuth = analyticsAuth ?? throw new ArgumentNullException(nameof(analyticsAuth));
    }

    [HttpGet("facility/{facilityId}/unified-dashboard")]
    [HasPermission(Permissions.Analytics.InventoryHealthView)]
    [ProducesResponseType(typeof(UnifiedInventoryHealthDashboardDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetUnifiedInventoryHealthDashboard(
        [FromRoute] Guid facilityId,
        [FromQuery] Guid? clientId,
        [FromQuery] DateTime? asOfDateUtc,
        CancellationToken ct)
    {
        var scope = await _analyticsAuth.AuthorizeReadAsync(
            [Permissions.Analytics.InventoryHealthView], facilityId, clientId,
            allowClient: true, allowNullFacilityForMultiFacility: false, allowMultiFacilityRead: true, ct: ct);

        var result = await _analyticsQueryService.GetUnifiedInventoryHealthDashboardAsync(
            scope.FacilityId ?? facilityId, scope.ClientId, asOfDateUtc, ct);
        return Ok(result);
    }

    [HttpGet("facility/{facilityId}/heatmap")]
    [HasPermission(Permissions.Analytics.InventoryHealthView)]
    [ProducesResponseType(typeof(WarehouseHeatmapResponseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetWarehouseHeatmap(
        [FromRoute] Guid facilityId,
        [FromQuery] HeatmapQueryFilterDto? filter,
        [FromQuery] DateTime? asOfDateUtc,
        CancellationToken ct)
    {
        var scope = await _analyticsAuth.AuthorizeReadAsync(
            [Permissions.Analytics.InventoryHealthView], facilityId, filter?.ClientId,
            allowClient: true, allowNullFacilityForMultiFacility: false, allowMultiFacilityRead: true, ct: ct);

        var effFacility = scope.FacilityId ?? facilityId;
        if (filter?.ZoneId.HasValue == true)
        {
            await _analyticsAuth.ValidateZoneOwnershipAsync(filter.ZoneId, effFacility, ct);
        }

        var effectiveFilter = scope.ClientId.HasValue
            ? (filter ?? new HeatmapQueryFilterDto()) with { ClientId = scope.ClientId }
            : filter;

        var result = await _analyticsQueryService.GetWarehouseHeatmapAsync(
            effFacility, effectiveFilter, asOfDateUtc, ct);
        return Ok(result);
    }

    [HttpGet("heatmap/color-scales")]
    [HasPermission(Permissions.Analytics.InventoryHealthView)]
    [ProducesResponseType(typeof(IReadOnlyList<HeatmapColorScaleDefinitionDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetHeatmapColorScales(CancellationToken ct)
    {
        await _analyticsAuth.AuthorizeReadAsync(
            [Permissions.Analytics.InventoryHealthView], null, null,
            allowClient: true, allowNullFacilityForMultiFacility: true, allowMultiFacilityRead: true, ct: ct);

        var result = await _analyticsQueryService.GetHeatmapColorScalesAsync(ct);
        return Ok(result);
    }

    [HttpGet("facility/{facilityId}/topology")]
    [HasPermission(Permissions.Analytics.InventoryHealthView)]
    [ProducesResponseType(typeof(IReadOnlyList<WarehouseTopologyNodeDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetWarehouseTopology(
        [FromRoute] Guid facilityId,
        CancellationToken ct)
    {
        var scope = await _analyticsAuth.AuthorizeReadAsync(
            [Permissions.Analytics.InventoryHealthView], facilityId, null,
            allowClient: false, allowNullFacilityForMultiFacility: false, allowMultiFacilityRead: true, ct: ct);

        var result = await _analyticsQueryService.GetWarehouseTopologyAsync(scope.FacilityId ?? facilityId, ct);
        return Ok(result);
    }

    [HttpGet("facility/{facilityId}/spatial-projection")]
    [HasPermission(Permissions.Analytics.InventoryHealthView)]
    [ProducesResponseType(typeof(SpatialHeatmapProjectionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetSpatialHeatmapProjection(
        [FromRoute] Guid facilityId,
        [FromQuery] HeatmapQueryFilterDto? filter,
        [FromQuery] decimal? gridCellSizeMeters,
        [FromQuery] DateTime? asOfDateUtc,
        CancellationToken ct)
    {
        var scope = await _analyticsAuth.AuthorizeReadAsync(
            [Permissions.Analytics.InventoryHealthView], facilityId, filter?.ClientId,
            allowClient: true, allowNullFacilityForMultiFacility: false, allowMultiFacilityRead: true, ct: ct);

        var effFacility = scope.FacilityId ?? facilityId;
        if (filter?.ZoneId.HasValue == true)
        {
            await _analyticsAuth.ValidateZoneOwnershipAsync(filter.ZoneId, effFacility, ct);
        }

        var effectiveFilter = scope.ClientId.HasValue
            ? (filter ?? new HeatmapQueryFilterDto()) with { ClientId = scope.ClientId }
            : filter;

        var result = await _analyticsQueryService.GetSpatialHeatmapProjectionAsync(
            effFacility, effectiveFilter, gridCellSizeMeters ?? 2.0m, asOfDateUtc, ct);
        return Ok(result);
    }

    [HttpGet("facility/{facilityId}/hotspots")]
    [HasPermission(Permissions.Analytics.InventoryHealthView)]
    [ProducesResponseType(typeof(IReadOnlyList<SpatialHotspotDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetSpatialHotspots(
        [FromRoute] Guid facilityId,
        [FromQuery] DateTime? asOfDateUtc,
        CancellationToken ct)
    {
        var scope = await _analyticsAuth.AuthorizeReadAsync(
            [Permissions.Analytics.InventoryHealthView], facilityId, null,
            allowClient: false, allowNullFacilityForMultiFacility: false, allowMultiFacilityRead: true, ct: ct);

        var result = await _analyticsQueryService.GetSpatialHotspotsAsync(scope.FacilityId ?? facilityId, asOfDateUtc, ct);
        return Ok(result);
    }

    [HttpGet("facility/{facilityId}/zone-rollups")]
    [HasPermission(Permissions.Analytics.InventoryHealthView)]
    [ProducesResponseType(typeof(IReadOnlyList<ZoneSpatialRollupDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetZoneSpatialRollups(
        [FromRoute] Guid facilityId,
        [FromQuery] DateTime? asOfDateUtc,
        CancellationToken ct)
    {
        var scope = await _analyticsAuth.AuthorizeReadAsync(
            [Permissions.Analytics.InventoryHealthView], facilityId, null,
            allowClient: false, allowNullFacilityForMultiFacility: false, allowMultiFacilityRead: true, ct: ct);

        var result = await _analyticsQueryService.GetZoneSpatialRollupsAsync(scope.FacilityId ?? facilityId, asOfDateUtc, ct);
        return Ok(result);
    }
}
