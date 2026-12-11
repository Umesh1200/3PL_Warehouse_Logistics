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
    private readonly AnalyticsAuthorization? _auth;

    [Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructor]
    public InventoryAgingAnalyticsController(
        IAnalyticsQueryService analyticsQueryService,
        IAnalyticsProjectionService analyticsProjectionService,
        AnalyticsAuthorization auth)
    {
        _analyticsQueryService = analyticsQueryService;
        _analyticsProjectionService = analyticsProjectionService;
        _auth = auth;
    }

    public InventoryAgingAnalyticsController(
        IAnalyticsQueryService analyticsQueryService,
        IAnalyticsProjectionService analyticsProjectionService,
        ICurrentUserContext _)
    {
        _analyticsQueryService = analyticsQueryService;
        _analyticsProjectionService = analyticsProjectionService;
        _auth = null;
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
        var effFac = facilityId;
        var effClient = clientId;
        if (_auth != null)
        {
            var scope = await _auth.AuthorizeReadAsync(
                [Permissions.Analytics.InventoryHealthView], facilityId, clientId,
                allowClient: true, allowNullFacilityForMultiFacility: false, ct: ct);
            effFac = scope.FacilityId ?? facilityId;
            effClient = scope.ClientId;
        }
        var result = await _analyticsQueryService.GetInventoryHealthSummaryAsync(
            effFac, asOfDateUtc, effClient, ct);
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
        var effFac = facilityId;
        var effClient = clientId;
        if (_auth != null)
        {
            var scope = await _auth.AuthorizeReadAsync(
                [Permissions.Analytics.InventoryHealthView], facilityId, clientId,
                allowClient: true, allowNullFacilityForMultiFacility: false, ct: ct);
            effFac = scope.FacilityId ?? facilityId;
            effClient = scope.ClientId;
        }
        var result = await _analyticsQueryService.GetDailyInventoryAgingRecordsAsync(
            effFac, asOfDateUtc, effClient, bucket, isDeadStock, ct);
        return Ok(result);
    }

    [HttpGet("facility/{facilityId}/sku/{itemId}/lots")]
    [HasPermission(Permissions.Analytics.InventoryHealthView)]
    [ProducesResponseType(typeof(IReadOnlyList<LotAgingRecordDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetLotAgingBreakdown(
        [FromRoute] Guid facilityId,
        [FromRoute] Guid itemId,
        [FromQuery] DateTime? asOfDateUtc,
        CancellationToken ct)
    {
        var effFac = facilityId;
        if (_auth != null)
        {
            var scope = await _auth.AuthorizeReadAsync(
                [Permissions.Analytics.InventoryHealthView], facilityId, null,
                allowClient: true, allowNullFacilityForMultiFacility: false, ct: ct);
            effFac = scope.FacilityId ?? facilityId;
            if (scope.UserType == UserType.Client)
            {
                await _auth.ValidateItemOwnershipForClientAsync(itemId, scope.ClientId, ct);
            }
        }
        var result = await _analyticsQueryService.GetLotAgingBreakdownAsync(
            effFac, itemId, asOfDateUtc, ct);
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
        var effFac = facilityId;
        var effClient = clientId;
        if (_auth != null)
        {
            var scope = await _auth.AuthorizeReadAsync(
                [Permissions.Analytics.InventoryHealthView], facilityId, clientId,
                allowClient: true, allowNullFacilityForMultiFacility: false, ct: ct);
            effFac = scope.FacilityId ?? facilityId;
            effClient = scope.ClientId;
        }
        var result = await _analyticsQueryService.GetDeadStockAnalysisAsync(
            effFac, effClient, asOfDateUtc, ct);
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
        var effFac = facilityId;
        var effClient = clientId;
        if (_auth != null)
        {
            var scope = await _auth.AuthorizeReadAsync(
                [Permissions.Analytics.InventoryHealthView], facilityId, clientId,
                allowClient: true, allowNullFacilityForMultiFacility: true, ct: ct);
            effFac = scope.FacilityId;
            effClient = scope.ClientId;
        }
        var result = await _analyticsQueryService.GetInventoryAgingPolicyAsync(
            effFac, effClient, ct);
        return Ok(result);
    }

    [HttpPost("policy")]
    [HasPermission(Permissions.Analytics.InventoryAgingManage)]
    [ProducesResponseType(typeof(InventoryAgingPolicyDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpsertInventoryAgingPolicy(
        [FromBody] UpsertInventoryAgingPolicyRequest request,
        CancellationToken ct)
    {
        var effFac = request.FacilityId;
        var effClient = request.ClientId;
        if (_auth != null)
        {
            var scope = await _auth.AuthorizeMutationAsync(
                [Permissions.Analytics.InventoryAgingManage], request.FacilityId, request.ClientId,
                allowClient: false, allowGlobalScope: true, ct: ct);
            effFac = scope.FacilityId;
            effClient = scope.ClientId;
        }

        var policy = InventoryAgingPolicy.Create(
            name: request.Name,
            facilityId: effFac,
            clientId: effClient,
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
            effFac, effClient, ct);
        return Ok(result);
    }
}

