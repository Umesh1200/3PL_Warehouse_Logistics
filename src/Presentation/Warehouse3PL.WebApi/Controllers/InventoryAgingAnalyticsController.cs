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
[Tags("Analytics - Inventory Aging & Health")]
[Route("api/v1/analytics/inventory-aging")]
public class InventoryAgingAnalyticsController : BaseApiController
{
    private readonly IAnalyticsQueryService _analyticsQueryService;
    private readonly IAnalyticsProjectionService _analyticsProjectionService;
    private readonly AnalyticsAuthorization _auth;

    public InventoryAgingAnalyticsController(
        IAnalyticsQueryService analyticsQueryService,
        IAnalyticsProjectionService analyticsProjectionService,
        AnalyticsAuthorization auth)
    {
        _analyticsQueryService = analyticsQueryService ?? throw new ArgumentNullException(nameof(analyticsQueryService));
        _analyticsProjectionService = analyticsProjectionService ?? throw new ArgumentNullException(nameof(analyticsProjectionService));
        _auth = auth ?? throw new ArgumentNullException(nameof(auth));
    }

    [HttpGet("facility/{facilityId}/summary")]
    [HasPermission(Permissions.Analytics.InventoryHealthView)]
    [ProducesResponseType(typeof(InventoryHealthSummaryDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetInventoryHealthSummary(
        [FromRoute] Guid facilityId,
        [FromQuery] DateTime? asOfDateUtc,
        [FromQuery] Guid? clientId,
        CancellationToken ct)
    {
        var scope = await _auth.AuthorizeReadAsync(
            [Permissions.Analytics.InventoryHealthView], facilityId, clientId,
            allowClient: true, allowNullFacilityForMultiFacility: false, ct: ct);
        var result = await _analyticsQueryService.GetInventoryHealthSummaryAsync(
            scope.FacilityId ?? facilityId, asOfDateUtc, scope.ClientId, ct);
        return Ok(result);
    }

    [HttpGet("facility/{facilityId}/records")]
    [HasPermission(Permissions.Analytics.InventoryHealthView)]
    [ProducesResponseType(typeof(IReadOnlyList<DailyInventoryAgingRecordDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetDailyInventoryAgingRecords(
        [FromRoute] Guid facilityId,
        [FromQuery] DateTime? asOfDateUtc,
        [FromQuery] Guid? clientId,
        [FromQuery] InventoryAgingBucket? bucket,
        [FromQuery] bool? isDeadStock,
        CancellationToken ct)
    {
        var scope = await _auth.AuthorizeReadAsync(
            [Permissions.Analytics.InventoryHealthView], facilityId, clientId,
            allowClient: true, allowNullFacilityForMultiFacility: false, ct: ct);
        var result = await _analyticsQueryService.GetDailyInventoryAgingRecordsAsync(
            scope.FacilityId ?? facilityId, asOfDateUtc, scope.ClientId, bucket, isDeadStock, ct);
        return Ok(result);
    }

    [HttpGet("facility/{facilityId}/sku/{itemId}/lots")]
    [HasPermission(Permissions.Analytics.InventoryHealthView)]
    [ProducesResponseType(typeof(IReadOnlyList<LotAgingRecordDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetLotAgingBreakdown(
        [FromRoute] Guid facilityId,
        [FromRoute] Guid itemId,
        [FromQuery] DateTime? asOfDateUtc,
        [FromQuery] Guid? clientId = null,
        CancellationToken ct = default)
    {
        var scope = await _auth.AuthorizeReadAsync(
            [Permissions.Analytics.InventoryHealthView], facilityId, clientId,
            allowClient: true, allowNullFacilityForMultiFacility: false, ct: ct);
        if (scope.ClientId.HasValue)
        {
            await _auth.ValidateItemOwnershipForClientAsync(itemId, scope.ClientId, ct);
        }
        var result = await _analyticsQueryService.GetLotAgingBreakdownAsync(
            scope.FacilityId ?? facilityId, itemId, asOfDateUtc, scope.ClientId, ct);
        return Ok(result);
    }

    [HttpGet("facility/{facilityId}/dead-stock")]
    [HasPermission(Permissions.Analytics.InventoryHealthView)]
    [ProducesResponseType(typeof(DeadStockAnalysisDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetDeadStockAnalysis(
        [FromRoute] Guid facilityId,
        [FromQuery] DateTime? asOfDateUtc,
        [FromQuery] Guid? clientId,
        CancellationToken ct)
    {
        var scope = await _auth.AuthorizeReadAsync(
            [Permissions.Analytics.InventoryHealthView], facilityId, clientId,
            allowClient: true, allowNullFacilityForMultiFacility: false, ct: ct);
        var result = await _analyticsQueryService.GetDeadStockAnalysisAsync(
            scope.FacilityId ?? facilityId, scope.ClientId, asOfDateUtc, ct);
        return Ok(result);
    }

    [HttpGet("policy")]
    [HasPermission(Permissions.Analytics.InventoryHealthView)]
    [ProducesResponseType(typeof(InventoryAgingPolicyDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetInventoryAgingPolicy(
        [FromQuery] Guid? facilityId,
        [FromQuery] Guid? clientId,
        CancellationToken ct)
    {
        var scope = await _auth.AuthorizeReadAsync(
            [Permissions.Analytics.InventoryHealthView], facilityId, clientId,
            allowClient: true, allowNullFacilityForMultiFacility: true, ct: ct);
        var result = await _analyticsQueryService.GetInventoryAgingPolicyAsync(
            scope.FacilityId, scope.ClientId, ct);
        return Ok(result);
    }

    [HttpPost("policy")]
    [HasPermission(Permissions.Analytics.InventoryAgingManage)]
    [ProducesResponseType(typeof(InventoryAgingPolicyDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpsertInventoryAgingPolicy(
        [FromBody] UpsertInventoryAgingPolicyRequest request,
        CancellationToken ct)
    {
        var scope = await _auth.AuthorizeMutationAsync(
            [Permissions.Analytics.InventoryAgingManage], request.FacilityId, request.ClientId,
            allowClient: false, allowGlobalScope: true, ct: ct);

        var policy = InventoryAgingPolicy.Create(
            name: request.Name,
            facilityId: scope.FacilityId,
            clientId: scope.ClientId,
            slowMovingDays: request.SlowMovingThresholdDays,
            dormantDays: request.DormantThresholdDays,
            deadStockDays: request.DeadStockThresholdDays,
            nearExpiryDays: request.NearExpiryThresholdDays,
            criticalExpiryDays: request.CriticalExpiryThresholdDays,
            defaultBasis: request.DefaultBasis,
            version: request.Version,
            effectiveFromUtc: request.EffectiveFromUtc,
            currency: request.Currency,
            dailyHoldingCostPerCbm: request.DailyHoldingCostPerCbm,
            dailyHoldingCostPerPallet: request.DailyHoldingCostPerPallet);

        if (request.Id.HasValue && request.Id.Value != Guid.Empty)
        {
            policy.Id = request.Id.Value;
        }

        policy.EffectiveToUtc = request.EffectiveToUtc;
        policy.IsActive = request.IsActive;

        await _analyticsProjectionService.UpsertInventoryAgingPolicyAsync(policy, ct);

        var result = await _analyticsQueryService.GetInventoryAgingPolicyAsync(
            scope.FacilityId, scope.ClientId, ct);
        return Ok(result);
    }

    [HttpPost("facility/{facilityId}/refresh-snapshot")]
    [HasPermission(Permissions.Analytics.InventoryAgingManage)]
    [ProducesResponseType(typeof(InventoryAgingSnapshotRefreshResultDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> RefreshDailyAgingSnapshot(
        [FromRoute] Guid facilityId,
        [FromBody] RefreshInventoryAgingSnapshotRequest? request,
        CancellationToken ct = default)
    {
        var scope = await _auth.AuthorizeMutationAsync(
            [Permissions.Analytics.InventoryAgingManage], facilityId, request?.ClientId,
            allowClient: false, allowGlobalScope: false, ct: ct);

        var result = await _analyticsProjectionService.RefreshDailyInventoryAgingSnapshotsAsync(
            scope.FacilityId ?? facilityId, scope.ClientId, request?.AsOfDateUtc, ct);
        return Ok(result);
    }
}
