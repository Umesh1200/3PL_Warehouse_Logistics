using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Infrastructure.Authorization;
using Warehouse3PL.Infrastructure.Services.Analytics;

namespace Warehouse3PL.WebApi.Controllers;

/// <summary>
/// Phase 7.5.5: Internal 3PL Profitability &amp; Cost-to-Serve Analytics API.
/// Strictly Staff/SuperAdmin only (allowClient: false) to protect internal 3PL buy-side costs,
/// labor wages, shared-cost pools, and commercial contribution margins from Client and Driver principals.
/// Preserves existing ProfitabilityIntelligenceController routes (/contributions, /shipments/{shipmentId}) untouched.
/// </summary>
[Authorize]
[Tags("Analytics - Profitability & Cost-to-Serve")]
[Route("api/v1/analytics/profitability")]
[ProducesResponseType(StatusCodes.Status400BadRequest)]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(StatusCodes.Status403Forbidden)]
public class ProfitabilityAnalyticsController(
    IProfitabilityAnalyticsService profitability,
    TransportationAnalyticsAuthorization authorization) : BaseApiController
{
    [HttpGet("overview")]
    [HasPermission(Permissions.Analytics.ProfitabilityView)]
    public async Task<ActionResult<ProfitabilityOverviewDto>> GetOverview(
        [FromQuery] ProfitabilityAnalyticsQuery query,
        CancellationToken ct)
    {
        var scope = await authorization.ResolveAsync(
            query.ClientId, query.FacilityId, ct, Permissions.Analytics.ProfitabilityView, allowClient: false);

        return Ok(await profitability.GetProfitabilityOverviewAsync(
            query.Start, query.End, scope.FacilityId, scope.ClientId,
            query.ReportingCurrency, query.AsOfUtc?.UtcDateTime, ct));
    }

    [HttpGet("clients")]
    [HasPermission(Permissions.Analytics.ProfitabilityView)]
    public async Task<ActionResult<ClientServiceProfitabilityDto>> GetClientsAndServices(
        [FromQuery] ProfitabilityAnalyticsQuery query,
        CancellationToken ct)
    {
        var scope = await authorization.ResolveAsync(
            query.ClientId, query.FacilityId, ct, Permissions.Analytics.ProfitabilityView, allowClient: false);

        return Ok(await profitability.GetClientServiceProfitabilityAsync(
            query.Start, query.End, scope.FacilityId, scope.ClientId, ct));
    }

    [HttpGet("cost-to-serve")]
    [HasPermission(Permissions.Analytics.ProfitabilityView)]
    public async Task<ActionResult<CostToServeAnalysisDto>> GetCostToServe(
        [FromQuery] ProfitabilityAnalyticsQuery query,
        CancellationToken ct)
    {
        var scope = await authorization.ResolveAsync(
            query.ClientId, query.FacilityId, ct, Permissions.Analytics.ProfitabilityView, allowClient: false);

        return Ok(await profitability.GetCostToServeAnalysisAsync(
            query.Start, query.End, scope.FacilityId, scope.ClientId, ct));
    }

    [HttpGet("reconciliation")]
    [HasPermission(Permissions.Analytics.ProfitabilityView)]
    public async Task<ActionResult<ProfitabilityReconciliationDto>> GetReconciliation(
        [FromQuery] ProfitabilityAnalyticsQuery query,
        CancellationToken ct)
    {
        var scope = await authorization.ResolveAsync(
            query.ClientId, query.FacilityId, ct, Permissions.Analytics.ProfitabilityView, allowClient: false);

        return Ok(await profitability.GetProfitabilityReconciliationAsync(
            query.Start, query.End, scope.FacilityId, scope.ClientId, ct));
    }

    [HttpPost("recalculate")]
    [HasPermission(Permissions.Analytics.ProfitabilityManage)]
    public async Task<ActionResult<ProfitabilityRecalculationResultDto>> Recalculate(
        [FromBody] ProfitabilityRecalculateRequest request,
        CancellationToken ct)
    {
        if (request.ClientId.HasValue)
            return BadRequest(new ProblemDetails
            {
                Status = 400,
                Title = "Client-scoped profitability recalculation is not supported; recalculation operates strictly at facility scope."
            });

        var scope = await authorization.ResolveAsync(
            null, request.FacilityId, ct, Permissions.Analytics.ProfitabilityManage, isMutation: true, allowClient: false);

        if (!scope.FacilityId.HasValue)
            return BadRequest(new ProblemDetails
            {
                Status = 400,
                Title = "A specific FacilityId is required to recalculate profitability analytics."
            });

        if (scope.ClientId.HasValue)
            return BadRequest(new ProblemDetails
            {
                Status = 400,
                Title = "Client-scoped profitability recalculation is not supported; recalculation operates strictly at facility scope."
            });

        return Ok(await profitability.RecalculateProfitabilityAsync(
            scope.FacilityId.Value, request.Start, request.End, ct));
    }
}

public class ProfitabilityAnalyticsQuery
{
    public DateTime? StartDateUtc { get; set; }
    public DateTime? EndDateUtc { get; set; }
    public Guid? FacilityId { get; set; }
    public Guid? ClientId { get; set; }
    public string? ReportingCurrency { get; set; }
    public DateTimeOffset? AsOfUtc { get; set; }

    public DateTime Start => StartDateUtc.HasValue
        ? DateTime.SpecifyKind(StartDateUtc.Value.Date, DateTimeKind.Utc)
        : DateTime.UtcNow.Date.AddDays(-29);

    public DateTime End => EndDateUtc.HasValue
        ? DateTime.SpecifyKind(EndDateUtc.Value.Date, DateTimeKind.Utc)
        : DateTime.UtcNow.Date;
}

public class ProfitabilityRecalculateRequest
{
    public Guid? FacilityId { get; set; }
    public Guid? ClientId { get; set; }
    public DateTime? StartDateUtc { get; set; }
    public DateTime? EndDateUtc { get; set; }

    public DateTime Start => StartDateUtc.HasValue
        ? DateTime.SpecifyKind(StartDateUtc.Value.Date, DateTimeKind.Utc)
        : DateTime.UtcNow.Date.AddDays(-29);

    public DateTime End => EndDateUtc.HasValue
        ? DateTime.SpecifyKind(EndDateUtc.Value.Date, DateTimeKind.Utc)
        : DateTime.UtcNow.Date;
}
