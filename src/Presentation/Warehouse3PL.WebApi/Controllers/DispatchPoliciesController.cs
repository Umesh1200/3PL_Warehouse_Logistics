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
[Route("api/v1/dispatch-policies")]
[Tags("Dispatch Policies & Conditional VCTS (MDM-4.2)")]
public sealed class DispatchPoliciesController : BaseApiController
{
    private readonly IFleetDispatchService _fleetService;
    private readonly FleetDispatchAuthorization _auth;

    public DispatchPoliciesController(IFleetDispatchService fleetService, FleetDispatchAuthorization auth)
    {
        _fleetService = fleetService;
        _auth = auth;
    }

    [HttpGet]
    [HasAnyPermission(Permissions.Dispatch.View, Permissions.Dispatch.ManageRuns, Permissions.Billing.View)]
    [ProducesResponseType(typeof(IReadOnlyList<DispatchPolicyDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<DispatchPolicyDto>>> GetDispatchPolicies(
        [FromQuery] string? countryCode = null,
        [FromQuery] Guid? facilityId = null,
        [FromQuery] Guid? clientId = null,
        [FromQuery] DispatchPolicyStatus? status = null,
        [FromQuery] bool? isActive = null,
        CancellationToken cancellationToken = default)
    {
        var scope = await _auth.AuthorizeReadAsync(clientId, facilityId, allowDriver: false, cancellationToken);
        var list = await _fleetService.GetDispatchPoliciesAsync(countryCode, scope.ScopedFacilityId, scope.ScopedClientId, status, isActive, cancellationToken);
        var authorizedCarriers = await _auth.FilterAuthorizedCarrierMasterIdsAsync(
            scope, list.Where(p => p.CarrierMasterId.HasValue).Select(p => p.CarrierMasterId!.Value), cancellationToken);

        var filtered = new List<DispatchPolicyDto>();
        foreach (var p in list)
        {
            if (!_auth.CanReadScopedRecord(scope, p.FacilityId, p.ClientId)) continue;
            if (p.CarrierMasterId.HasValue && !authorizedCarriers.Contains(p.CarrierMasterId.Value)) continue;
            filtered.Add(p);
        }
        return Ok(filtered);
    }

    [HttpGet("{id:guid}")]
    [HasAnyPermission(Permissions.Dispatch.View, Permissions.Dispatch.ManageRuns, Permissions.Billing.View)]
    [ProducesResponseType(typeof(DispatchPolicyDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DispatchPolicyDto>> GetDispatchPolicyById(Guid id, CancellationToken cancellationToken = default)
    {
        var scope = await _auth.AuthorizeReadAsync(null, null, allowDriver: false, cancellationToken);
        var policy = await _fleetService.GetDispatchPolicyByIdAsync(id, cancellationToken);
        if (policy == null) return NotFound();
        _auth.EnsureCanReadScopedRecord(scope, policy.FacilityId, policy.ClientId, "DispatchPolicy");
        await _auth.AuthorizeCarrierParentReferenceAsync(scope, policy.CarrierMasterId, isWrite: false, cancellationToken);
        return Ok(policy);
    }

    [HttpPost]
    [HasAnyPermission(Permissions.Dispatch.ManageRuns, Permissions.Global.ComplianceManage)]
    [ProducesResponseType(typeof(DispatchPolicyDto), StatusCodes.Status201Created)]
    public async Task<ActionResult<DispatchPolicyDto>> CreateDispatchPolicy(
        [FromBody] CreateDispatchPolicyRequest request,
        CancellationToken cancellationToken = default)
    {
        await _auth.AuthorizeWriteAsync(request.ClientId, request.FacilityId, requireFacilityForScopedStaff: true, cancellationToken);
        await _auth.AuthorizeCarrierParentReferenceAsync(null, request.CarrierMasterId, isWrite: true, cancellationToken);

        var created = await _fleetService.CreateDispatchPolicyAsync(request, cancellationToken);
        return CreatedAtAction(nameof(GetDispatchPolicyById), new { id = created.Id }, created);
    }

    [HttpPut("{id:guid}")]
    [HasAnyPermission(Permissions.Dispatch.ManageRuns, Permissions.Global.ComplianceManage)]
    [ProducesResponseType(typeof(DispatchPolicyDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<DispatchPolicyDto>> UpdateDispatchPolicy(
        Guid id,
        [FromBody] UpdateDispatchPolicyRequest request,
        CancellationToken cancellationToken = default)
    {
        await _auth.VerifyStaffWriteCallerAsync(cancellationToken);
        var existing = await _fleetService.GetDispatchPolicyByIdAsync(id, cancellationToken);
        if (existing == null) return NotFound();
        await _auth.AuthorizeWriteAsync(existing.ClientId, existing.FacilityId, requireFacilityForScopedStaff: true, cancellationToken);
        await _auth.AuthorizeCarrierParentReferenceAsync(null, existing.CarrierMasterId, isWrite: true, cancellationToken);
        return Ok(await _fleetService.UpdateDispatchPolicyAsync(id, request, cancellationToken));
    }

    [HttpPost("{id:guid}/activate")]
    [HasAnyPermission(Permissions.Dispatch.ManageRuns, Permissions.Global.ComplianceManage)]
    public async Task<ActionResult<DispatchPolicyDto>> ActivateDispatchPolicy(Guid id, CancellationToken cancellationToken = default)
    {
        await _auth.VerifyStaffWriteCallerAsync(cancellationToken);
        var existing = await _fleetService.GetDispatchPolicyByIdAsync(id, cancellationToken);
        if (existing == null) return NotFound();
        await _auth.AuthorizeWriteAsync(existing.ClientId, existing.FacilityId, requireFacilityForScopedStaff: true, cancellationToken);
        await _auth.AuthorizeCarrierParentReferenceAsync(null, existing.CarrierMasterId, isWrite: true, cancellationToken);
        return Ok(await _fleetService.ActivateDispatchPolicyAsync(id, cancellationToken));
    }

    [HttpPost("{id:guid}/archive")]
    [HasAnyPermission(Permissions.Dispatch.ManageRuns, Permissions.Global.ComplianceManage)]
    public async Task<ActionResult<DispatchPolicyDto>> ArchiveDispatchPolicy(Guid id, CancellationToken cancellationToken = default)
    {
        await _auth.VerifyStaffWriteCallerAsync(cancellationToken);
        var existing = await _fleetService.GetDispatchPolicyByIdAsync(id, cancellationToken);
        if (existing == null) return NotFound();
        await _auth.AuthorizeWriteAsync(existing.ClientId, existing.FacilityId, requireFacilityForScopedStaff: true, cancellationToken);
        await _auth.AuthorizeCarrierParentReferenceAsync(null, existing.CarrierMasterId, isWrite: true, cancellationToken);
        return Ok(await _fleetService.ArchiveDispatchPolicyAsync(id, cancellationToken));
    }
}
