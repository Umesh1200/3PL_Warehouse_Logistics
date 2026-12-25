using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Warehouse3PL.Application.Common.Interfaces;
using Warehouse3PL.Domain.Constants;
using Warehouse3PL.Infrastructure.Authorization;

namespace Warehouse3PL.WebApi.Controllers;

[Authorize]
[Tags("Analytics - Product Affinity Policies")]
[Route("api/v1/analytics/affinity-policies")]
public class ProductAffinityPoliciesController : BaseApiController
{
    private readonly IPolicyMasterService _policyService;

    public ProductAffinityPoliciesController(IPolicyMasterService policyService)
    {
        _policyService = policyService;
    }

    [HttpGet]
    [HasPermission(Permissions.Analytics.SlottingView)]
    [ProducesResponseType(typeof(List<ProductAffinityPolicySummaryDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        [FromQuery] Guid? facilityId,
        [FromQuery] Guid? clientId,
        [FromQuery] bool includeInactive = false,
        CancellationToken ct = default)
    {
        var result = await _policyService.ListProductAffinityPoliciesAsync(facilityId, clientId, includeInactive, ct);
        return Ok(result);
    }

    [HttpGet("{id:guid}")]
    [HasPermission(Permissions.Analytics.SlottingView)]
    [ProducesResponseType(typeof(ProductAffinityPolicySummaryDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetById([FromRoute] Guid id, CancellationToken ct)
    {
        var result = await _policyService.GetProductAffinityPolicyAsync(id, ct);
        return Ok(result);
    }

    [HttpPost]
    [HasPermission(Permissions.Analytics.SlottingManage)]
    [ProducesResponseType(typeof(ProductAffinityPolicySummaryDto), StatusCodes.Status201Created)]
    public async Task<IActionResult> Create([FromBody] CreateProductAffinityPolicyRequest request, CancellationToken ct)
    {
        var result = await _policyService.CreateProductAffinityPolicyAsync(request, ct);
        return CreatedAtAction(nameof(GetById), new { id = result.Id }, result);
    }

    [HttpPut("{id:guid}")]
    [HasPermission(Permissions.Analytics.SlottingManage)]
    [ProducesResponseType(typeof(ProductAffinityPolicySummaryDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> Update(
        [FromRoute] Guid id,
        [FromBody] UpdateProductAffinityPolicyRequest request,
        CancellationToken ct)
    {
        var result = await _policyService.UpdateProductAffinityPolicyAsync(id, request, ct);
        return Ok(result);
    }

    [HttpPatch("{id:guid}/status")]
    [HasPermission(Permissions.Analytics.SlottingManage)]
    [ProducesResponseType(typeof(ProductAffinityPolicySummaryDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> SetStatus(
        [FromRoute] Guid id,
        [FromBody] SetPolicyStatusRequest request,
        CancellationToken ct)
    {
        var result = await _policyService.SetProductAffinityPolicyStatusAsync(id, request.IsActive, ct);
        return Ok(result);
    }

    [HttpDelete("{id:guid}")]
    [HasPermission(Permissions.Analytics.SlottingManage)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Delete([FromRoute] Guid id, CancellationToken ct)
    {
        await _policyService.DeleteProductAffinityPolicyAsync(id, ct);
        return NoContent();
    }
}
