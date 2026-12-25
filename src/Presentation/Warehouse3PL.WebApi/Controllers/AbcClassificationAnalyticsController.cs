using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Enums;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure.Authorization;

namespace Warehouse3PL.WebApi.Controllers;

[Authorize]
[Tags("Analytics - ABC Inventory Classification")]
[Route("api/v1/analytics/abc-classification")]
public class AbcClassificationAnalyticsController : BaseApiController
{
    private readonly IAnalyticsQueryService _analyticsQueryService;
    private readonly IAnalyticsProjectionService _analyticsProjectionService;
    private readonly AnalyticsAuthorization _analyticsAuth;

    public AbcClassificationAnalyticsController(
        IAnalyticsQueryService analyticsQueryService,
        IAnalyticsProjectionService analyticsProjectionService,
        AnalyticsAuthorization analyticsAuth)
    {
        _analyticsQueryService = analyticsQueryService ?? throw new ArgumentNullException(nameof(analyticsQueryService));
        _analyticsProjectionService = analyticsProjectionService ?? throw new ArgumentNullException(nameof(analyticsProjectionService));
        _analyticsAuth = analyticsAuth ?? throw new ArgumentNullException(nameof(analyticsAuth));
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
        var scope = await _analyticsAuth.AuthorizeReadAsync(
            [Permissions.Analytics.InventoryHealthView], facilityId, clientId,
            allowClient: true, allowNullFacilityForMultiFacility: true, allowMultiFacilityRead: true, ct: ct);

        var policy = await _analyticsQueryService.GetAbcClassificationPolicyAsync(scope.FacilityId, scope.ClientId, ct);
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
        var scope = await _analyticsAuth.AuthorizeReadAsync(
            [Permissions.Analytics.InventoryHealthView], facilityId, clientId,
            allowClient: true, allowNullFacilityForMultiFacility: true, allowMultiFacilityRead: true, ct: ct);

        var policies = await _analyticsQueryService.GetAbcClassificationPoliciesAsync(scope.FacilityId, scope.ClientId, ct);
        return Ok(policies);
    }

    [HttpPost("policy")]
    [HasPermission(Permissions.Analytics.AbcPolicyManage)]
    [ProducesResponseType(typeof(AbcClassificationPolicyDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpsertPolicy(
        [FromBody] UpsertAbcClassificationPolicyRequest request,
        CancellationToken ct)
    {
        var scope = await _analyticsAuth.AuthorizeMutationAsync(
            [Permissions.Analytics.AbcPolicyManage], request.FacilityId, request.ClientId,
            allowClient: false, allowGlobalScope: true, ct: ct);

        var scopedRequest = request with
        {
            FacilityId = scope.FacilityId,
            ClientId = scope.ClientId
        };

        var result = await _analyticsProjectionService.UpsertAbcClassificationPolicyAsync(scopedRequest, ct);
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
            throw new ForbiddenException(
                $"Conflicting facility scope: route facilityId '{facilityId}' does not match body FacilityId '{request.FacilityId}'.");
        }

        var scope = await _analyticsAuth.AuthorizeMutationAsync(
            [Permissions.Analytics.AbcPolicyManage], facilityId, request.ClientId,
            allowClient: false, allowGlobalScope: false, ct: ct);

        var effFacility = scope.FacilityId ?? facilityId;
        await _analyticsAuth.ValidateAbcPolicyScopeAsync(request.PolicyId, effFacility, scope.ClientId, ct);

        var result = await _analyticsProjectionService.CalculateAbcClassificationBatchAsync(
            effFacility,
            scope.ClientId,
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
        [FromQuery] VelocityObservationWindow? window = null,
        [FromQuery] string? currency = null,
        CancellationToken ct = default)
    {
        var scope = await _analyticsAuth.AuthorizeReadAsync(
            [Permissions.Analytics.InventoryHealthView], facilityId, clientId,
            allowClient: true, allowNullFacilityForMultiFacility: false, allowMultiFacilityRead: true, ct: ct);

        var result = await _analyticsQueryService.GetAbcClassificationSummaryAsync(
            scope.FacilityId ?? facilityId, scope.ClientId, criteria, version, ct, window, currency);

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
        [FromQuery] VelocityObservationWindow? window = null,
        [FromQuery] string? currency = null,
        CancellationToken ct = default)
    {
        var scope = await _analyticsAuth.AuthorizeReadAsync(
            [Permissions.Analytics.InventoryHealthView], facilityId, clientId,
            allowClient: true, allowNullFacilityForMultiFacility: false, allowMultiFacilityRead: true, ct: ct);

        var result = await _analyticsQueryService.GetAbcRankedSkusAsync(
            scope.FacilityId ?? facilityId, scope.ClientId, abcClass, criteria, version, page, pageSize, ct, window, currency);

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
        [FromQuery] AbcClassificationCriteria? criteria = null,
        [FromQuery] VelocityObservationWindow? window = null,
        [FromQuery] string? currency = null,
        CancellationToken ct = default)
    {
        var scope = await _analyticsAuth.AuthorizeReadAsync(
            [Permissions.Analytics.InventoryHealthView], facilityId, clientId,
            allowClient: true, allowNullFacilityForMultiFacility: false, allowMultiFacilityRead: true, ct: ct);

        var result = await _analyticsQueryService.GetAbcMigrationAnalysisAsync(
            scope.FacilityId ?? facilityId, scope.ClientId, baseVersion, targetVersion, ct, criteria, window, currency);

        return Ok(result);
    }
}
