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
[Tags("Analytics - ABC Inventory Classification")]
[Route("api/v1/analytics/abc-classification")]
public class AbcClassificationAnalyticsController : BaseApiController
{
    private readonly IAnalyticsQueryService _analyticsQueryService;
    private readonly IAnalyticsProjectionService _analyticsProjectionService;
    private readonly ICurrentUserContext _currentUser;
    private readonly AnalyticsAuthorization? _analyticsAuth;

    [Microsoft.Extensions.DependencyInjection.ActivatorUtilitiesConstructor]
    public AbcClassificationAnalyticsController(
        IAnalyticsQueryService analyticsQueryService,
        IAnalyticsProjectionService analyticsProjectionService,
        ICurrentUserContext currentUser,
        AnalyticsAuthorization? analyticsAuth = null)
    {
        _analyticsQueryService = analyticsQueryService;
        _analyticsProjectionService = analyticsProjectionService;
        _currentUser = currentUser;
        _analyticsAuth = analyticsAuth;
    }

    [HttpGet("policy")]
    [HasPermission(Permissions.Analytics.InventoryHealthView)]
    [ProducesResponseType(typeof(AbcClassificationPolicyDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetEffectivePolicy(
        [FromQuery] Guid? facilityId,
        [FromQuery] Guid? clientId,
        CancellationToken ct)
    {
        var effFac = facilityId;
        var effClient = clientId;
        if (_analyticsAuth != null)
        {
            var scope = await _analyticsAuth.AuthorizeReadAsync(
                [Permissions.Analytics.InventoryHealthView], facilityId, clientId,
                allowClient: true, allowNullFacilityForMultiFacility: true, allowMultiFacilityRead: true, ct: ct);
            effFac = scope.FacilityId;
            effClient = scope.ClientId;
        }

        var policy = await _analyticsQueryService.GetAbcClassificationPolicyAsync(effFac, effClient, ct);
        if (policy == null)
            return NotFound(new { message = "No matching active ABC classification policy found." });

        return Ok(policy);
    }

    [HttpGet("policies")]
    [HasPermission(Permissions.Analytics.InventoryHealthView)]
    [ProducesResponseType(typeof(IReadOnlyList<AbcClassificationPolicyDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetPolicies(
        [FromQuery] Guid? facilityId,
        [FromQuery] Guid? clientId,
        CancellationToken ct)
    {
        var effFac = facilityId;
        var effClient = clientId;
        if (_analyticsAuth != null)
        {
            var scope = await _analyticsAuth.AuthorizeReadAsync(
                [Permissions.Analytics.InventoryHealthView], facilityId, clientId,
                allowClient: true, allowNullFacilityForMultiFacility: true, allowMultiFacilityRead: true, ct: ct);
            effFac = scope.FacilityId;
            effClient = scope.ClientId;
        }

        var policies = await _analyticsQueryService.GetAbcClassificationPoliciesAsync(effFac, effClient, ct);
        return Ok(policies);
    }

    [HttpPost("policy")]
    [HasPermission(Permissions.Analytics.AbcPolicyManage)]
    [ProducesResponseType(typeof(AbcClassificationPolicyDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpsertPolicy(
        [FromBody] UpsertAbcClassificationPolicyRequest request,
        CancellationToken ct)
    {
        if (_analyticsAuth != null)
        {
            await _analyticsAuth.AuthorizeMutationAsync(
                [Permissions.Analytics.AbcPolicyManage], request.FacilityId, request.ClientId,
                allowClient: false, allowGlobalScope: true, ct: ct);
        }

        var result = await _analyticsProjectionService.UpsertAbcClassificationPolicyAsync(request, ct);
        return Ok(result);
    }

    [HttpPost("facility/{facilityId}/calculate-batch")]
    [HasPermission(Permissions.Analytics.AbcPolicyManage)]
    [ProducesResponseType(typeof(AbcClassificationBatchResultDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> ExecuteBatchCalculation(
        [FromRoute] Guid facilityId,
        [FromBody] ExecuteAbcClassificationBatchRequest request,
        CancellationToken ct)
    {
        if (request.FacilityId != Guid.Empty && request.FacilityId != facilityId)
        {
            throw new Warehouse3PL.Domain.Exceptions.ForbiddenException(
                $"Conflicting facility scope: route facilityId '{facilityId}' does not match body FacilityId '{request.FacilityId}'.");
        }

        if (_analyticsAuth != null)
        {
            await _analyticsAuth.AuthorizeMutationAsync(
                [Permissions.Analytics.AbcPolicyManage], facilityId, request.ClientId,
                allowClient: false, allowGlobalScope: false, ct: ct);
        }

        var result = await _analyticsProjectionService.CalculateAbcClassificationBatchAsync(
            facilityId,
            request.ClientId,
            request.PolicyId,
            request.CriteriaOverride,
            request.WindowOverride,
            request.AsOfDateUtc,
            ct);

        return Ok(result);
    }

    [HttpGet("facility/{facilityId}/summary")]
    [HasPermission(Permissions.Analytics.InventoryHealthView)]
    [ProducesResponseType(typeof(AbcClassificationSummaryDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetSummary(
        [FromRoute] Guid facilityId,
        [FromQuery] Guid? clientId,
        [FromQuery] AbcClassificationCriteria? criteria,
        [FromQuery] int? version,
        CancellationToken ct)
    {
        var effClient = clientId;
        if (_analyticsAuth != null)
        {
            var scope = await _analyticsAuth.AuthorizeReadAsync(
                [Permissions.Analytics.InventoryHealthView], facilityId, clientId,
                allowClient: true, allowNullFacilityForMultiFacility: false, allowMultiFacilityRead: true, ct: ct);
            effClient = scope.ClientId;
        }

        var result = await _analyticsQueryService.GetAbcClassificationSummaryAsync(
            facilityId, effClient, criteria, version, ct);

        return Ok(result);
    }

    [HttpGet("facility/{facilityId}/ranked-skus")]
    [HasPermission(Permissions.Analytics.InventoryHealthView)]
    [ProducesResponseType(typeof(IReadOnlyList<AbcRankedSkuDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetRankedSkus(
        [FromRoute] Guid facilityId,
        [FromQuery] Guid? clientId,
        [FromQuery] AbcClassificationCategory? abcClass,
        [FromQuery] AbcClassificationCriteria? criteria,
        [FromQuery] int? version,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        CancellationToken ct = default)
    {
        var effClient = clientId;
        if (_analyticsAuth != null)
        {
            var scope = await _analyticsAuth.AuthorizeReadAsync(
                [Permissions.Analytics.InventoryHealthView], facilityId, clientId,
                allowClient: true, allowNullFacilityForMultiFacility: false, allowMultiFacilityRead: true, ct: ct);
            effClient = scope.ClientId;
        }

        var result = await _analyticsQueryService.GetAbcRankedSkusAsync(
            facilityId, effClient, abcClass, criteria, version, page, pageSize, ct);

        return Ok(result);
    }

    [HttpGet("facility/{facilityId}/migration")]
    [HasPermission(Permissions.Analytics.InventoryHealthView)]
    [ProducesResponseType(typeof(AbcMigrationAnalysisDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetMigrationAnalysis(
        [FromRoute] Guid facilityId,
        [FromQuery] Guid? clientId,
        [FromQuery] int baseVersion,
        [FromQuery] int targetVersion,
        CancellationToken ct)
    {
        var effClient = clientId;
        if (_analyticsAuth != null)
        {
            var scope = await _analyticsAuth.AuthorizeReadAsync(
                [Permissions.Analytics.InventoryHealthView], facilityId, clientId,
                allowClient: true, allowNullFacilityForMultiFacility: false, allowMultiFacilityRead: true, ct: ct);
            effClient = scope.ClientId;
        }

        var result = await _analyticsQueryService.GetAbcMigrationAnalysisAsync(
            facilityId, effClient, baseVersion, targetVersion, ct);

        return Ok(result);
    }
}

