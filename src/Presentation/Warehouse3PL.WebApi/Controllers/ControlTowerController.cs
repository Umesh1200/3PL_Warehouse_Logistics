using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Infrastructure.Authorization;

namespace Warehouse3PL.WebApi.Controllers;

[Authorize]
[Tags("Analytics - Executive Control Tower")]
[Route("api/v1/control-tower")]
public class ControlTowerController : BaseApiController
{
    private readonly IAnalyticsQueryService _analyticsQueryService;
    private readonly AnalyticsAuthorization _auth;

    public ControlTowerController(
        IAnalyticsQueryService analyticsQueryService,
        AnalyticsAuthorization auth)
    {
        _analyticsQueryService = analyticsQueryService;
        _auth = auth;
    }

    [HttpGet("overview")]
    [HasPermission(Permissions.Analytics.ControlTowerView)]
    [ProducesResponseType(typeof(ControlTowerExecutiveOverviewDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetExecutiveOverview(
        [FromQuery] Guid? facilityId,
        [FromQuery] DateTime? asOfUtc,
        CancellationToken ct)
    {
        var scope = await _auth.AuthorizeReadAsync(
            [Permissions.Analytics.ControlTowerView], facilityId, null,
            allowClient: true, allowNullFacilityForMultiFacility: true, ct: ct);
        var result = await _analyticsQueryService.GetExecutiveOverviewAsync(scope.FacilityId, asOfUtc, ct, scope);
        return Ok(result);
    }

    [HttpGet("summary")]
    [HasPermission(Permissions.Analytics.ControlTowerView)]
    [ProducesResponseType(typeof(ControlTowerSummaryDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetSummary(
        [FromQuery] Guid? facilityId,
        [FromQuery] DateTime? asOfUtc,
        CancellationToken ct)
    {
        var scope = await _auth.AuthorizeReadAsync(
            [Permissions.Analytics.ControlTowerView], facilityId, null,
            allowClient: true, allowNullFacilityForMultiFacility: true, ct: ct);
        var result = await _analyticsQueryService.GetControlTowerSummaryAsync(scope.FacilityId, asOfUtc, ct, scope);
        return Ok(result);
    }

    [HttpGet("hourly-pacing")]
    [HasPermission(Permissions.Analytics.ProductivityView)]
    [ProducesResponseType(typeof(IReadOnlyList<HourlyThroughputPacingDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetHourlyPacing(
        [FromQuery] Guid facilityId,
        [FromQuery] DateTime? startUtc,
        [FromQuery] DateTime? endUtc,
        CancellationToken ct)
    {
        var scope = await _auth.AuthorizeReadAsync(
            [Permissions.Analytics.ProductivityView], facilityId, null,
            allowClient: true, allowNullFacilityForMultiFacility: false, ct: ct);
        var resolvedFacilityId = scope.FacilityId ?? facilityId;
        var (_, _, localDayStartUtc, localDayEndUtc) = await _analyticsQueryService.GetFacilityLocalDayWindowUtcAsync(resolvedFacilityId, DateTime.UtcNow, ct);
        var start = startUtc ?? localDayStartUtc;
        var end = endUtc ?? (DateTime.UtcNow <= localDayEndUtc ? DateTime.UtcNow : localDayEndUtc);
        var result = await _analyticsQueryService.GetHourlyThroughputPacingAsync(resolvedFacilityId, start, end, ct, scope);
        return Ok(result);
    }

    [HttpGet("dock-yard")]
    [HasPermission(Permissions.Analytics.ControlTowerView)]
    [ProducesResponseType(typeof(DockYardOperationalStatusDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetDockYardStatus(
        [FromQuery] Guid facilityId,
        [FromQuery] DateTime? asOfUtc,
        CancellationToken ct)
    {
        var scope = await _auth.AuthorizeReadAsync(
            [Permissions.Analytics.ControlTowerView], facilityId, null,
            allowClient: true, allowNullFacilityForMultiFacility: false, ct: ct);
        var result = await _analyticsQueryService.GetDockYardStatusAsync(scope.FacilityId ?? facilityId, asOfUtc, ct, scope);
        return Ok(result);
    }

    [HttpGet("sla")]
    [HasPermission(Permissions.Analytics.SlaView)]
    [ProducesResponseType(typeof(OrderFulfillmentSlaDashboardDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetSlaDashboard(
        [FromQuery] Guid? facilityId,
        [FromQuery] Guid? clientId,
        [FromQuery] DateTime? asOfUtc,
        CancellationToken ct)
    {
        var scope = await _auth.AuthorizeReadAsync(
            [Permissions.Analytics.SlaView], facilityId, clientId,
            allowClient: true, allowNullFacilityForMultiFacility: true, ct: ct);
        var result = await _analyticsQueryService.GetOrderFulfillmentSlaDashboardAsync(scope.FacilityId, scope.ClientId, asOfUtc, ct, scope);
        return Ok(result);
    }

    [HttpGet("bottlenecks")]
    [HasPermission(Permissions.Analytics.ControlTowerView)]
    [ProducesResponseType(typeof(FacilityBottleneckAnalysisDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetBottlenecks(
        [FromQuery] Guid facilityId,
        [FromQuery] DateTime? asOfUtc,
        CancellationToken ct)
    {
        var scope = await _auth.AuthorizeReadAsync(
            [Permissions.Analytics.ControlTowerView], facilityId, null,
            allowClient: true, allowNullFacilityForMultiFacility: false, ct: ct);
        var result = await _analyticsQueryService.GetFacilityBottlenecksAsync(scope.FacilityId ?? facilityId, asOfUtc, ct, scope);
        return Ok(result);
    }

    [HttpGet("multi-facility")]
    [HasPermission(Permissions.Analytics.MultiFacilityView)]
    [ProducesResponseType(typeof(MultiFacilityComparisonDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMultiFacilityComparison(
        [FromQuery] DateTime? asOfUtc,
        CancellationToken ct)
    {
        var scope = await _auth.AuthorizeReadAsync(
            [Permissions.Analytics.MultiFacilityView], null, null,
            allowClient: false, allowNullFacilityForMultiFacility: true, ct: ct);
        var result = await _analyticsQueryService.GetMultiFacilityComparisonAsync(asOfUtc, ct, scope);
        return Ok(result);
    }
}

