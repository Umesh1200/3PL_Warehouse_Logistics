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
[Tags("Analytics - SKU Velocity & Inventory Movement")]
[Route("api/v1/analytics/sku-velocity")]
public class SkuVelocityAnalyticsController : BaseApiController
{
    private readonly IAnalyticsQueryService _analyticsQueryService;
    private readonly IAnalyticsProjectionService _analyticsProjectionService;
    private readonly AnalyticsAuthorization _analyticsAuth;

    public SkuVelocityAnalyticsController(
        IAnalyticsQueryService analyticsQueryService,
        IAnalyticsProjectionService analyticsProjectionService,
        AnalyticsAuthorization analyticsAuth)
    {
        _analyticsQueryService = analyticsQueryService ?? throw new ArgumentNullException(nameof(analyticsQueryService));
        _analyticsProjectionService = analyticsProjectionService ?? throw new ArgumentNullException(nameof(analyticsProjectionService));
        _analyticsAuth = analyticsAuth ?? throw new ArgumentNullException(nameof(analyticsAuth));
    }

    [HttpGet("facility/{facilityId}")]
    [HasPermission(Permissions.Analytics.InventoryHealthView)]
    [ProducesResponseType(typeof(IReadOnlyList<SkuVelocityClassificationDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetSkuVelocityClassifications(
        [FromRoute] Guid facilityId,
        [FromQuery] Guid? clientId,
        [FromQuery] AbcClassificationCriteria? criteria,
        [FromQuery] AbcClassificationCategory? abcClass,
        [FromQuery] VelocityObservationWindow? window,
        [FromQuery] InventoryMovementVelocityCategory? velocityCategory,
        [FromQuery] Guid? itemId,
        CancellationToken ct)
    {
        var scope = await _analyticsAuth.AuthorizeReadAsync(
            [Permissions.Analytics.InventoryHealthView], facilityId, clientId,
            allowClient: true, allowNullFacilityForMultiFacility: false, allowMultiFacilityRead: true, ct: ct);

        if (itemId.HasValue && scope.ClientId.HasValue)
        {
            await _analyticsAuth.ValidateItemOwnershipForClientAsync(itemId.Value, scope.ClientId, ct);
        }

        var result = await _analyticsQueryService.GetSkuVelocityClassificationsAsync(
            scope.FacilityId ?? facilityId, scope.ClientId, criteria, abcClass, window, velocityCategory, itemId, ct);
        return Ok(result);
    }

    [HttpGet("facility/{facilityId}/summary")]
    [HasPermission(Permissions.Analytics.InventoryHealthView)]
    [ProducesResponseType(typeof(SkuVelocitySummaryDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetSkuVelocitySummary(
        [FromRoute] Guid facilityId,
        [FromQuery] Guid? clientId,
        [FromQuery] VelocityObservationWindow window = VelocityObservationWindow.Days90,
        CancellationToken ct = default)
    {
        var scope = await _analyticsAuth.AuthorizeReadAsync(
            [Permissions.Analytics.InventoryHealthView], facilityId, clientId,
            allowClient: true, allowNullFacilityForMultiFacility: false, allowMultiFacilityRead: true, ct: ct);

        var result = await _analyticsQueryService.GetSkuVelocitySummaryAsync(
            scope.FacilityId ?? facilityId, scope.ClientId, window, ct);
        return Ok(result);
    }

    [HttpGet("facility/{facilityId}/sku/{itemId}/multi-window")]
    [HasPermission(Permissions.Analytics.InventoryHealthView)]
    [ProducesResponseType(typeof(SkuVelocityMultiWindowComparisonDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetSkuVelocityMultiWindow(
        [FromRoute] Guid facilityId,
        [FromRoute] Guid itemId,
        [FromQuery] DateTime? asOfUtc,
        [FromQuery] Guid? clientId = null,
        CancellationToken ct = default)
    {
        var scope = await _analyticsAuth.AuthorizeReadAsync(
            [Permissions.Analytics.InventoryHealthView], facilityId, clientId,
            allowClient: true, allowNullFacilityForMultiFacility: false, allowMultiFacilityRead: true, ct: ct);

        if (scope.ClientId.HasValue)
        {
            await _analyticsAuth.ValidateItemOwnershipForClientAsync(itemId, scope.ClientId, ct);
        }

        var result = await _analyticsQueryService.GetSkuVelocityMultiWindowComparisonAsync(
            scope.FacilityId ?? facilityId, itemId, asOfUtc, scope.ClientId, ct);

        if (result == null)
            return NotFound(new { message = $"No velocity records or movement history found for item {itemId} at facility {facilityId}." });

        return Ok(result);
    }

    [HttpGet("facility/{facilityId}/turnover")]
    [HasPermission(Permissions.Analytics.InventoryHealthView)]
    [ProducesResponseType(typeof(InventoryTurnoverAnalysisDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetInventoryTurnoverAnalysis(
        [FromRoute] Guid facilityId,
        [FromQuery] Guid? clientId,
        [FromQuery] VelocityObservationWindow window = VelocityObservationWindow.Days90,
        [FromQuery] DateTime? asOfUtc = null,
        CancellationToken ct = default)
    {
        var scope = await _analyticsAuth.AuthorizeReadAsync(
            [Permissions.Analytics.InventoryHealthView], facilityId, clientId,
            allowClient: true, allowNullFacilityForMultiFacility: false, allowMultiFacilityRead: true, ct: ct);

        var result = await _analyticsQueryService.GetInventoryTurnoverAnalysisAsync(
            scope.FacilityId ?? facilityId, scope.ClientId, window, asOfUtc, ct);
        return Ok(result);
    }

    [HttpGet("facility/{facilityId}/zones")]
    [HasPermission(Permissions.Analytics.InventoryHealthView)]
    [ProducesResponseType(typeof(IReadOnlyList<ZoneVelocityProfileDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetZoneVelocityProfiles(
        [FromRoute] Guid facilityId,
        [FromQuery] Guid? zoneId,
        CancellationToken ct)
    {
        var scope = await _analyticsAuth.AuthorizeReadAsync(
            [Permissions.Analytics.InventoryHealthView], facilityId, null,
            allowClient: false, allowNullFacilityForMultiFacility: false, allowMultiFacilityRead: true, ct: ct);

        var effFacility = scope.FacilityId ?? facilityId;
        if (zoneId.HasValue)
        {
            await _analyticsAuth.ValidateZoneOwnershipAsync(zoneId, effFacility, ct);
        }

        var result = await _analyticsQueryService.GetZoneVelocityProfilesAsync(
            effFacility, zoneId, ct);
        return Ok(result);
    }

    [HttpPost("movement-events")]
    [HasPermission(Permissions.Analytics.SkuVelocityIngest)]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    public async Task<IActionResult> IngestInventoryMovementEvent(
        [FromBody] ProcessInventoryMovementEventRequest request,
        CancellationToken ct)
    {
        var scope = await _analyticsAuth.AuthorizeMutationAsync(
            [Permissions.Analytics.SkuVelocityIngest], request.FacilityId, request.ClientId,
            allowClient: false, allowGlobalScope: false, ct: ct);

        var normalizedReference = await _analyticsAuth.ValidateMovementEventResourcesAsync(request, ct);

        string? normalizedCostCurrency = string.IsNullOrWhiteSpace(request.UnitCostCurrencyCode)
            ? null
            : request.UnitCostCurrencyCode.Trim().ToUpperInvariant();

        await _analyticsProjectionService.ProcessInventoryMovementEventAsync(
            request.EventId,
            request.SequenceNumber,
            scope.FacilityId ?? request.FacilityId,
            scope.ClientId ?? request.ClientId,
            request.ItemId,
            request.Sku.Trim(),
            request.EventType,
            request.Quantity,
            request.TimestampUtc,
            request.SourceLocationId,
            request.DestinationLocationId,
            request.ZoneId,
            request.UnitCost,
            normalizedReference,
            request.IsCanonicalDemand,
            ct,
            normalizedCostCurrency);

        return Accepted(new
        {
            message = "Inventory movement event accepted for asynchronous velocity projection (external HTTP provenance).",
            eventId = request.EventId,
            provenance = "ExternalHttpDeclared",
            unitCostCurrencyCode = normalizedCostCurrency
        });
    }

    [HttpPost("facility/{facilityId}/calculate")]
    [HasPermission(Permissions.Analytics.AbcPolicyManage)]
    [ProducesResponseType(typeof(FacilitySkuVelocityBatchResultDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> CalculateFacilitySkuVelocity(
        [FromRoute] Guid facilityId,
        [FromBody] CalculateFacilitySkuVelocityRequest? request,
        CancellationToken ct = default)
    {
        var scope = await _analyticsAuth.AuthorizeMutationAsync(
            [Permissions.Analytics.AbcPolicyManage], facilityId, request?.ClientId,
            allowClient: false, allowGlobalScope: false, ct: ct);

        var result = await _analyticsProjectionService.CalculateFacilitySkuVelocityBatchAsync(
            scope.FacilityId ?? facilityId,
            scope.ClientId,
            request?.Window ?? VelocityObservationWindow.Days90,
            request?.AsOfUtc,
            ct);
        return Ok(result);
    }
}
