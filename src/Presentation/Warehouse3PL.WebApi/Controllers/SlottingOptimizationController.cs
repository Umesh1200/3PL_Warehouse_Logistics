using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Application.Common.Security;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Domain.Exceptions;
using Warehouse3PL.Infrastructure.Authorization;

namespace Warehouse3PL.WebApi.Controllers;

[Authorize]
[Tags("Analytics - ABC Slotting Optimization")]
[Route("api/v1/analytics/slotting")]
public class SlottingOptimizationController : BaseApiController
{
    private readonly ISlottingOptimizationService _slottingService;
    private readonly IRelocationRecommendationService _relocationService;
    private readonly IPolicyMasterService _policyService;
    private readonly PolicyMasterAuthorization _policyAuth;
    private readonly AnalyticsAuthorization _analyticsAuth;

    public SlottingOptimizationController(
        ISlottingOptimizationService slottingService,
        IRelocationRecommendationService relocationService,
        IPolicyMasterService policyService,
        PolicyMasterAuthorization policyAuth,
        AnalyticsAuthorization analyticsAuth)
    {
        _slottingService = slottingService ?? throw new ArgumentNullException(nameof(slottingService));
        _relocationService = relocationService ?? throw new ArgumentNullException(nameof(relocationService));
        _policyService = policyService ?? throw new ArgumentNullException(nameof(policyService));
        _policyAuth = policyAuth ?? throw new ArgumentNullException(nameof(policyAuth));
        _analyticsAuth = analyticsAuth ?? throw new ArgumentNullException(nameof(analyticsAuth));
    }

    [HttpPost("policies")]
    [HasPermission(Permissions.Analytics.SlottingManage)]
    [ProducesResponseType(typeof(SlottingPolicyDto), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> CreatePolicy(
        [FromBody] CreateSlottingPolicyRequestDto request,
        CancellationToken ct)
    {
        await _policyAuth.AuthorizeWriteAsync(request.ClientId, request.FacilityId, Permissions.Analytics.SlottingManage, ct);
        var scope = await _analyticsAuth.AuthorizeMutationAsync(
            [Permissions.Analytics.SlottingManage], request.FacilityId, request.ClientId,
            allowClient: false, allowGlobalScope: true, ct: ct);

        if (request.ZoneId.HasValue)
        {
            await _analyticsAuth.ValidateZoneOwnershipAsync(request.ZoneId, scope.FacilityId, ct);
        }

        var scopedRequest = request with
        {
            FacilityId = scope.FacilityId,
            ClientId = scope.ClientId
        };

        var result = await _slottingService.CreatePolicyAsync(scopedRequest, ct);
        return CreatedAtAction(nameof(GetPolicy), new { policyId = result.Id }, result);
    }

    [HttpGet("policies/{policyId}")]
    [HasPermission(Permissions.Analytics.SlottingView)]
    [ProducesResponseType(typeof(SlottingPolicyDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetPolicy(
        [FromRoute] Guid policyId,
        CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(policyId, nameof(policyId));
        await _policyAuth.AuthorizeReadAsync(null, null, Permissions.Analytics.SlottingView, ct);
        var result = await _slottingService.GetPolicyAsync(policyId, ct);
        if (result == null) return NotFound();
        await _policyAuth.AuthorizeReadAsync(result.ClientId, result.FacilityId, Permissions.Analytics.SlottingView, ct);
        return Ok(result);
    }

    [HttpGet("facility/{facilityId}/active-policy")]
    [HttpGet("policies/active")]
    [HasPermission(Permissions.Analytics.SlottingView)]
    [ProducesResponseType(typeof(SlottingPolicyDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetActivePolicy(
        Guid facilityId,
        [FromQuery] Guid? clientId,
        [FromQuery] Guid? zoneId,
        CancellationToken ct)
    {
        PolicyMasterAuthorization.RejectEmptyScopeGuid(facilityId, nameof(facilityId));
        PolicyMasterAuthorization.RejectEmptyScopeGuid(clientId, nameof(clientId));
        await _policyAuth.AuthorizeReadAsync(clientId, facilityId, Permissions.Analytics.SlottingView, ct);
        var scope = await _analyticsAuth.AuthorizeReadAsync(
            [Permissions.Analytics.SlottingView], facilityId, clientId,
            allowClient: false, allowNullFacilityForMultiFacility: false, allowMultiFacilityRead: true, ct: ct);

        var effFacility = scope.FacilityId ?? facilityId;
        if (zoneId.HasValue)
        {
            await _analyticsAuth.ValidateZoneOwnershipAsync(zoneId, effFacility, ct);
        }

        var result = await _slottingService.GetActivePolicyForFacilityAsync(effFacility, scope.ClientId, zoneId, ct);
        return Ok(result);
    }

    [HttpGet("evaluate-compatibility")]
    [HasPermission(Permissions.Analytics.SlottingView)]
    [ProducesResponseType(typeof(SlottingCompatibilityResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> EvaluateCompatibility(
        [FromQuery] Guid skuId,
        [FromQuery] Guid locationId,
        [FromQuery] Guid? policyId = null,
        [FromQuery] decimal? quantity = null,
        [FromQuery] DateTime? asOfDateUtc = null,
        CancellationToken ct = default)
    {
        await _analyticsAuth.AuthorizeSlottingCompatibilityAsync(skuId, locationId, ct);
        var result = await _slottingService.EvaluateSkuLocationCompatibilityAsync(skuId, locationId, policyId, quantity, asOfDateUtc, ct);
        return Ok(result);
    }

    [HttpGet("geometric-packing")]
    [HasPermission(Permissions.Analytics.SlottingView)]
    [ProducesResponseType(typeof(GeometricPackingEvaluationDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> EvaluateGeometricPacking(
        [FromQuery] Guid skuId,
        [FromQuery] Guid locationId,
        [FromQuery] decimal? quantity = null,
        CancellationToken ct = default)
    {
        await _analyticsAuth.AuthorizeSlottingCompatibilityAsync(skuId, locationId, ct);
        var result = await _slottingService.EvaluateGeometricPackingAsync(skuId, locationId, quantity, ct);
        return Ok(result);
    }

    [HttpPost("suitability-matrix")]
    [HasPermission(Permissions.Analytics.SlottingView)]
    [ProducesResponseType(typeof(SlottingSuitabilityMatrixDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GenerateSuitabilityMatrix(
        [FromBody] GenerateSuitabilityMatrixRequestDto request,
        CancellationToken ct)
    {
        var scope = await _analyticsAuth.AuthorizeReadAsync(
            [Permissions.Analytics.SlottingView], request.FacilityId, request.ClientId,
            allowClient: false, allowNullFacilityForMultiFacility: false, allowMultiFacilityRead: true, ct: ct);

        var scopedRequest = request with
        {
            FacilityId = scope.FacilityId ?? request.FacilityId,
            ClientId = scope.ClientId
        };

        var result = await _slottingService.GenerateSuitabilityMatrixAsync(scopedRequest, ct);
        return Ok(result);
    }

    [HttpPost("simulation")]
    [HttpPost("simulate")]
    [HasPermission(Permissions.Analytics.SlottingManage)]
    [ProducesResponseType(typeof(SlottingRecommendationBatchDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> SimulateSlotting(
        [FromBody] SlottingSimulationRequestDto request,
        CancellationToken ct)
    {
        var scope = await _analyticsAuth.AuthorizeMutationAsync(
            [Permissions.Analytics.SlottingManage], request.FacilityId, request.ClientId,
            allowClient: false, allowGlobalScope: false, ct: ct);

        var scopedRequest = request with
        {
            FacilityId = scope.FacilityId ?? request.FacilityId,
            ClientId = scope.ClientId
        };

        var result = await _slottingService.SimulateSlottingRecommendationsAsync(scopedRequest, ct);
        return Ok(result);
    }

    [HttpGet("batches/{batchId}")]
    [HasPermission(Permissions.Analytics.SlottingView)]
    [ProducesResponseType(typeof(SlottingRecommendationBatchDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetBatch(
        [FromRoute] Guid batchId,
        CancellationToken ct)
    {
        await _analyticsAuth.AuthorizeSlottingBatchAsync(batchId, isMutation: false, ct);
        var result = await _slottingService.GetRecommendationBatchAsync(batchId, ct);
        if (result == null) return NotFound();
        return Ok(result);
    }

    [HttpPost("batches/{batchId}/approve")]
    [HasPermission(Permissions.Analytics.SlottingManage)]
    [ProducesResponseType(typeof(SlottingRecommendationBatchDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ApproveBatch(
        [FromRoute] Guid batchId,
        [FromBody] List<Guid>? approvedRecommendationIds,
        CancellationToken ct)
    {
        await _analyticsAuth.AuthorizeSlottingBatchAsync(batchId, isMutation: true, ct);
        var result = await _slottingService.ApproveRecommendationBatchAsync(batchId, approvedRecommendationIds, ct);
        return Ok(result);
    }

    [HttpPost("relocations/prioritize")]
    [HasPermission(Permissions.Analytics.SlottingManage)]
    [ProducesResponseType(typeof(RelocationPrioritizationResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> PrioritizeRelocations(
        [FromBody] RelocationPrioritizationRequestDto request,
        CancellationToken ct)
    {
        var scope = await _analyticsAuth.AuthorizeMutationAsync(
            [Permissions.Analytics.SlottingManage], request.FacilityId, request.ClientId,
            allowClient: false, allowGlobalScope: false, ct: ct);

        var scopedRequest = request with
        {
            FacilityId = scope.FacilityId ?? request.FacilityId,
            ClientId = scope.ClientId
        };

        var result = await _relocationService.PrioritizeRelocationsAsync(scopedRequest, ct);
        return Ok(result);
    }

    [HttpPost("relocations/approve")]
    [HttpPost("batches/{batchId}/approve-plan")]
    [HasPermission(Permissions.Analytics.SlottingManage)]
    [ProducesResponseType(typeof(RelocationApprovalResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ApproveRelocationPlan(
        [FromBody] RelocationApprovalRequestDto request,
        [FromRoute] Guid? batchId = null,
        CancellationToken ct = default)
    {
        if (batchId.HasValue && request.BatchId != Guid.Empty && request.BatchId != batchId.Value)
        {
            throw new ForbiddenException(
                $"Conflicting batch scope: route batchId '{batchId.Value}' does not match body BatchId '{request.BatchId}'.");
        }
        if (request.BatchId == Guid.Empty && batchId.HasValue)
        {
            request = request with { BatchId = batchId.Value };
        }
        await _analyticsAuth.AuthorizeSlottingBatchAsync(request.BatchId, isMutation: true, ct);
        var result = await _relocationService.ApproveRelocationPlanAsync(request, ct);
        return Ok(result);
    }

    [HttpPost("relocations/{batchId}/submit-review")]
    [HttpPost("batches/{batchId}/submit-review")]
    [HasPermission(Permissions.Analytics.SlottingManage)]
    [ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> SubmitBatchForReview(
        [FromRoute] Guid batchId,
        CancellationToken ct)
    {
        await _analyticsAuth.AuthorizeSlottingBatchAsync(batchId, isMutation: true, ct);
        var status = await _relocationService.SubmitBatchForReviewAsync(batchId, ct);
        return Ok(new { BatchId = batchId, Status = status });
    }

    [HttpPost("relocations/{batchId}/cancel")]
    [HttpPost("batches/{batchId}/cancel")]
    [HasPermission(Permissions.Analytics.SlottingManage)]
    [ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> CancelBatch(
        [FromRoute] Guid batchId,
        [FromBody] CancelBatchRequestDto request,
        CancellationToken ct)
    {
        await _analyticsAuth.AuthorizeSlottingBatchAsync(batchId, isMutation: true, ct);
        var status = await _relocationService.CancelBatchAsync(batchId, request?.Reason ?? string.Empty, ct);
        return Ok(new { BatchId = batchId, Status = status, Reason = request?.Reason });
    }

    [HttpGet("relocations/{batchId}")]
    [HttpGet("batches/{batchId}/plan")]
    [HasPermission(Permissions.Analytics.SlottingView)]
    [ProducesResponseType(typeof(RelocationPrioritizationResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetPrioritizedPlan(
        [FromRoute] Guid batchId,
        CancellationToken ct)
    {
        await _analyticsAuth.AuthorizeSlottingBatchAsync(batchId, isMutation: false, ct);
        var result = await _relocationService.GetPrioritizedPlanAsync(batchId, ct);
        if (result == null) return NotFound();
        return Ok(result);
    }

    [HttpGet("facility/{facilityId}/batches")]
    [HasPermission(Permissions.Analytics.SlottingView)]
    [ProducesResponseType(typeof(IReadOnlyList<SlottingBatchSummaryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetFacilityBatches(
        [FromRoute] Guid facilityId,
        [FromQuery] Guid? clientId,
        [FromQuery] int limit = 20,
        CancellationToken ct = default)
    {
        var scope = await _analyticsAuth.AuthorizeReadAsync(
            [Permissions.Analytics.SlottingView], facilityId, clientId,
            allowClient: false, allowNullFacilityForMultiFacility: false, allowMultiFacilityRead: true, ct: ct);

        var result = await _relocationService.GetBatchesForFacilityAsync(scope.FacilityId ?? facilityId, scope.ClientId, limit, ct);
        return Ok(result);
    }

    [HttpGet("recommendations/{recommendationId}/inspect")]
    [HasPermission(Permissions.Analytics.SlottingView)]
    [ProducesResponseType(typeof(SlottingRecommendationDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> InspectRecommendation(
        [FromRoute] Guid recommendationId,
        CancellationToken ct)
    {
        await _analyticsAuth.AuthorizeSlottingRecommendationAsync(recommendationId, ct);
        var result = await _relocationService.InspectRecommendationAsync(recommendationId, ct);
        if (result == null) return NotFound();
        return Ok(result);
    }

    [HttpGet("policies")]
    [HasPermission(Permissions.Analytics.SlottingView)]
    [ProducesResponseType(typeof(List<SlottingPolicyDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ListPolicies(
        [FromQuery] Guid? facilityId,
        [FromQuery] Guid? clientId,
        [FromQuery] bool includeInactive = false,
        CancellationToken ct = default)
    {
        var result = await _policyService.ListSlottingPoliciesAsync(facilityId, clientId, includeInactive, ct);
        return Ok(result);
    }

    [HttpPut("policies/{policyId:guid}")]
    [HasPermission(Permissions.Analytics.SlottingManage)]
    [ProducesResponseType(typeof(SlottingPolicyDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdatePolicy(
        [FromRoute] Guid policyId,
        [FromBody] UpdateSlottingPolicyRequest request,
        CancellationToken ct)
    {
        var result = await _policyService.UpdateSlottingPolicyAsync(policyId, request, ct);
        return Ok(result);
    }

    [HttpPatch("policies/{policyId:guid}/status")]
    [HasPermission(Permissions.Analytics.SlottingManage)]
    [ProducesResponseType(typeof(SlottingPolicyDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> SetPolicyStatus(
        [FromRoute] Guid policyId,
        [FromBody] SetPolicyStatusRequest request,
        CancellationToken ct)
    {
        var result = await _policyService.SetSlottingPolicyStatusAsync(policyId, request.IsActive, ct);
        return Ok(result);
    }

    [HttpDelete("policies/{policyId:guid}")]
    [HasPermission(Permissions.Analytics.SlottingManage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> DeletePolicy([FromRoute] Guid policyId, CancellationToken ct)
    {
        await _policyService.DeleteSlottingPolicyAsync(policyId, ct);
        return NoContent();
    }
}
