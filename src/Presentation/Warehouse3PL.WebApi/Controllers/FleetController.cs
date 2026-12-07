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
[Route("api/v1/fleet")]
[Tags("Fleet & Driver Masters (MDM-4.2)")]
public sealed class FleetController : BaseApiController
{
    private readonly IFleetDispatchService _fleetService;
    private readonly FleetDispatchAuthorization _auth;

    public FleetController(IFleetDispatchService fleetService, FleetDispatchAuthorization auth)
    {
        _fleetService = fleetService;
        _auth = auth;
    }

    public sealed record LifecycleReasonRequest(string? Reason = null);

    // =========================================================================
    // Drivers
    // =========================================================================

    [HttpGet("drivers")]
    [HasAnyPermission(Permissions.Dispatch.View, Permissions.Dispatch.ManageRuns, Permissions.Billing.View)]
    [ProducesResponseType(typeof(IReadOnlyList<DriverProfileDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<DriverProfileDto>>> GetDrivers(
        [FromQuery] Guid? facilityId = null,
        [FromQuery] Guid? clientId = null,
        [FromQuery] Guid? carrierMasterId = null,
        [FromQuery] DriverProfileStatus? status = null,
        [FromQuery] bool? isActive = null,
        CancellationToken cancellationToken = default)
    {
        FleetDispatchAuthorization.RejectEmptyGuid(carrierMasterId, nameof(carrierMasterId));
        var scope = await _auth.AuthorizeReadAsync(clientId, facilityId, allowDriver: false, cancellationToken);
        await _auth.AuthorizeCarrierParentReferenceAsync(scope, carrierMasterId, isWrite: false, cancellationToken);

        var list = await _fleetService.GetDriversAsync(scope.ScopedFacilityId, scope.ScopedClientId, carrierMasterId, status, isActive, cancellationToken);
        var authorizedCarriers = await _auth.FilterAuthorizedCarrierMasterIdsAsync(
            scope, list.Where(d => d.CarrierMasterId.HasValue).Select(d => d.CarrierMasterId!.Value), cancellationToken);
        var isClientCaller = scope.Caller.UserType == UserType.Client;

        var filtered = new List<DriverProfileDto>();
        foreach (var d in list)
        {
            if (!_auth.CanReadScopedRecord(
                    scope,
                    d.FacilityId,
                    d.ClientId,
                    allowGlobalForClient: false,
                    requireExplicitClientMatchForClient: true))
                continue;
            if (d.CarrierMasterId.HasValue && !authorizedCarriers.Contains(d.CarrierMasterId.Value))
                continue;
            filtered.Add(isClientCaller ? RedactDriverForClient(d) : d);
        }
        return Ok(filtered);
    }

    [HttpGet("drivers/{id:guid}")]
    [HasAnyPermission(Permissions.Dispatch.View, Permissions.Dispatch.ManageRuns, Permissions.Billing.View)]
    [ProducesResponseType(typeof(DriverProfileDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DriverProfileDto>> GetDriverById(Guid id, CancellationToken cancellationToken = default)
    {
        var scope = await _auth.AuthorizeReadAsync(null, null, allowDriver: false, cancellationToken);
        var driver = await _fleetService.GetDriverByIdAsync(id, cancellationToken);
        if (driver == null) return NotFound();
        if (!_auth.CanReadScopedRecord(
                scope,
                driver.FacilityId,
                driver.ClientId,
                allowGlobalForClient: false,
                requireExplicitClientMatchForClient: true))
        {
            return Forbid();
        }
        await _auth.AuthorizeCarrierParentReferenceAsync(scope, driver.CarrierMasterId, isWrite: false, cancellationToken);
        return Ok(scope.Caller.UserType == UserType.Client ? RedactDriverForClient(driver) : driver);
    }

    [HttpPost("drivers")]
    [HasAnyPermission(Permissions.Dispatch.ManageRuns, Permissions.Global.ComplianceManage)]
    [ProducesResponseType(typeof(DriverProfileDto), StatusCodes.Status201Created)]
    public async Task<ActionResult<DriverProfileDto>> CreateDriver(
        [FromBody] CreateDriverProfileRequest request,
        CancellationToken cancellationToken = default)
    {
        FleetDispatchAuthorization.RejectEmptyGuid(request.UserId, nameof(request.UserId));
        await _auth.AuthorizeWriteAsync(request.ClientId, request.FacilityId, requireFacilityForScopedStaff: true, cancellationToken);
        await _auth.AuthorizeCarrierParentReferenceAsync(null, request.CarrierMasterId, isWrite: true, cancellationToken);
        await _auth.AuthorizeDriverUserBindingAsync(request.UserId, request.FacilityId, request.ClientId, cancellationToken);

        var created = await _fleetService.CreateDriverAsync(request, cancellationToken);
        return CreatedAtAction(nameof(GetDriverById), new { id = created.Id }, created);
    }

    [HttpPut("drivers/{id:guid}")]
    [HasAnyPermission(Permissions.Dispatch.ManageRuns, Permissions.Global.ComplianceManage)]
    [ProducesResponseType(typeof(DriverProfileDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<DriverProfileDto>> UpdateDriver(
        Guid id,
        [FromBody] UpdateDriverProfileRequest request,
        CancellationToken cancellationToken = default)
    {
        FleetDispatchAuthorization.RejectEmptyGuid(request.UserId, nameof(request.UserId));
        await _auth.VerifyStaffWriteCallerAsync(cancellationToken);
        var existing = await _fleetService.GetDriverByIdAsync(id, cancellationToken);
        if (existing == null) return NotFound();
        await _auth.AuthorizeWriteAsync(existing.ClientId, existing.FacilityId, requireFacilityForScopedStaff: true, cancellationToken);
        await _auth.AuthorizeCarrierParentReferenceAsync(null, existing.CarrierMasterId, isWrite: true, cancellationToken);
        await _auth.AuthorizeWriteAsync(request.ClientId, request.FacilityId, requireFacilityForScopedStaff: true, cancellationToken);
        await _auth.AuthorizeCarrierParentReferenceAsync(null, request.CarrierMasterId, isWrite: true, cancellationToken);
        await _auth.AuthorizeDriverUserBindingAsync(request.UserId, request.FacilityId, request.ClientId, cancellationToken);
        return Ok(await _fleetService.UpdateDriverAsync(id, request, cancellationToken));
    }

    [HttpPost("drivers/{id:guid}/activate")]
    [HasAnyPermission(Permissions.Dispatch.ManageRuns, Permissions.Global.ComplianceManage)]
    public async Task<ActionResult<DriverProfileDto>> ActivateDriver(Guid id, CancellationToken cancellationToken = default)
    {
        await _auth.VerifyStaffWriteCallerAsync(cancellationToken);
        var existing = await _fleetService.GetDriverByIdAsync(id, cancellationToken);
        if (existing == null) return NotFound();
        await _auth.AuthorizeWriteAsync(existing.ClientId, existing.FacilityId, requireFacilityForScopedStaff: true, cancellationToken);
        await _auth.AuthorizeCarrierParentReferenceAsync(null, existing.CarrierMasterId, isWrite: true, cancellationToken);
        return Ok(await _fleetService.ActivateDriverAsync(id, cancellationToken));
    }

    [HttpPost("drivers/{id:guid}/suspend")]
    [HasAnyPermission(Permissions.Dispatch.ManageRuns, Permissions.Global.ComplianceManage)]
    public async Task<ActionResult<DriverProfileDto>> SuspendDriver(
        Guid id,
        [FromBody] LifecycleReasonRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        await _auth.VerifyStaffWriteCallerAsync(cancellationToken);
        var existing = await _fleetService.GetDriverByIdAsync(id, cancellationToken);
        if (existing == null) return NotFound();
        await _auth.AuthorizeWriteAsync(existing.ClientId, existing.FacilityId, requireFacilityForScopedStaff: true, cancellationToken);
        await _auth.AuthorizeCarrierParentReferenceAsync(null, existing.CarrierMasterId, isWrite: true, cancellationToken);
        return Ok(await _fleetService.SuspendDriverAsync(id, request?.Reason, cancellationToken));
    }

    [HttpPost("drivers/{id:guid}/retire")]
    [HasAnyPermission(Permissions.Dispatch.ManageRuns, Permissions.Global.ComplianceManage)]
    public async Task<ActionResult<DriverProfileDto>> RetireDriver(
        Guid id,
        [FromBody] LifecycleReasonRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        await _auth.VerifyStaffWriteCallerAsync(cancellationToken);
        var existing = await _fleetService.GetDriverByIdAsync(id, cancellationToken);
        if (existing == null) return NotFound();
        await _auth.AuthorizeWriteAsync(existing.ClientId, existing.FacilityId, requireFacilityForScopedStaff: true, cancellationToken);
        await _auth.AuthorizeCarrierParentReferenceAsync(null, existing.CarrierMasterId, isWrite: true, cancellationToken);
        return Ok(await _fleetService.RetireDriverAsync(id, request?.Reason, cancellationToken));
    }

    // =========================================================================
    // Vehicles
    // =========================================================================

    [HttpGet("vehicles")]
    [HasAnyPermission(Permissions.Dispatch.View, Permissions.Dispatch.ManageRuns, Permissions.Billing.View)]
    [ProducesResponseType(typeof(IReadOnlyList<VehicleFleetDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<VehicleFleetDto>>> GetVehicles(
        [FromQuery] Guid? facilityId = null,
        [FromQuery] Guid? carrierMasterId = null,
        [FromQuery] VehicleFleetStatus? status = null,
        [FromQuery] bool? isActive = null,
        CancellationToken cancellationToken = default)
    {
        FleetDispatchAuthorization.RejectEmptyGuid(carrierMasterId, nameof(carrierMasterId));
        var scope = await _auth.AuthorizeReadAsync(null, facilityId, allowDriver: false, cancellationToken);
        await _auth.AuthorizeCarrierParentReferenceAsync(scope, carrierMasterId, isWrite: false, cancellationToken);

        var list = await _fleetService.GetVehiclesAsync(scope.ScopedFacilityId, carrierMasterId, status, isActive, cancellationToken);
        var authorizedCarriers = await _auth.FilterAuthorizedCarrierMasterIdsAsync(
            scope, list.Where(v => v.CarrierMasterId.HasValue).Select(v => v.CarrierMasterId!.Value), cancellationToken);

        var filtered = new List<VehicleFleetDto>();
        foreach (var v in list)
        {
            if (!_auth.CanReadScopedRecord(scope, v.FacilityId, null, allowGlobalForClient: false))
                continue;
            if (v.CarrierMasterId.HasValue && !authorizedCarriers.Contains(v.CarrierMasterId.Value))
                continue;
            filtered.Add(v);
        }
        return Ok(filtered);
    }

    [HttpGet("vehicles/{id:guid}")]
    [HasAnyPermission(Permissions.Dispatch.View, Permissions.Dispatch.ManageRuns, Permissions.Billing.View)]
    [ProducesResponseType(typeof(VehicleFleetDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<VehicleFleetDto>> GetVehicleById(Guid id, CancellationToken cancellationToken = default)
    {
        var scope = await _auth.AuthorizeReadAsync(null, null, allowDriver: false, cancellationToken);
        var vehicle = await _fleetService.GetVehicleByIdAsync(id, cancellationToken);
        if (vehicle == null) return NotFound();
        if (!_auth.CanReadScopedRecord(scope, vehicle.FacilityId, null, allowGlobalForClient: false))
            return Forbid();
        await _auth.AuthorizeCarrierParentReferenceAsync(scope, vehicle.CarrierMasterId, isWrite: false, cancellationToken);
        return Ok(vehicle);
    }

    [HttpPost("vehicles")]
    [HasAnyPermission(Permissions.Dispatch.ManageRuns, Permissions.Global.ComplianceManage)]
    [ProducesResponseType(typeof(VehicleFleetDto), StatusCodes.Status201Created)]
    public async Task<ActionResult<VehicleFleetDto>> CreateVehicle(
        [FromBody] CreateVehicleFleetRequest request,
        CancellationToken cancellationToken = default)
    {
        FleetDispatchAuthorization.RejectEmptyGuid(request.DefaultDriverProfileId, nameof(request.DefaultDriverProfileId));
        await _auth.AuthorizeWriteAsync(null, request.FacilityId, requireFacilityForScopedStaff: true, cancellationToken);
        await _auth.AuthorizeCarrierParentReferenceAsync(null, request.CarrierMasterId, isWrite: true, cancellationToken);
        await _auth.AuthorizeDefaultDriverReferenceAsync(request.DefaultDriverProfileId, request.FacilityId, request.CarrierMasterId, cancellationToken);

        var created = await _fleetService.CreateVehicleAsync(request, cancellationToken);
        return CreatedAtAction(nameof(GetVehicleById), new { id = created.Id }, created);
    }

    [HttpPut("vehicles/{id:guid}")]
    [HasAnyPermission(Permissions.Dispatch.ManageRuns, Permissions.Global.ComplianceManage)]
    [ProducesResponseType(typeof(VehicleFleetDto), StatusCodes.Status200OK)]
    public async Task<ActionResult<VehicleFleetDto>> UpdateVehicle(
        Guid id,
        [FromBody] UpdateVehicleFleetRequest request,
        CancellationToken cancellationToken = default)
    {
        FleetDispatchAuthorization.RejectEmptyGuid(request.DefaultDriverProfileId, nameof(request.DefaultDriverProfileId));
        await _auth.VerifyStaffWriteCallerAsync(cancellationToken);
        var existing = await _fleetService.GetVehicleByIdAsync(id, cancellationToken);
        if (existing == null) return NotFound();
        await _auth.AuthorizeWriteAsync(null, existing.FacilityId, requireFacilityForScopedStaff: true, cancellationToken);
        await _auth.AuthorizeCarrierParentReferenceAsync(null, existing.CarrierMasterId, isWrite: true, cancellationToken);
        await _auth.AuthorizeWriteAsync(null, request.FacilityId, requireFacilityForScopedStaff: true, cancellationToken);
        await _auth.AuthorizeCarrierParentReferenceAsync(null, request.CarrierMasterId, isWrite: true, cancellationToken);
        await _auth.AuthorizeDefaultDriverReferenceAsync(request.DefaultDriverProfileId, request.FacilityId, request.CarrierMasterId, cancellationToken);
        return Ok(await _fleetService.UpdateVehicleAsync(id, request, cancellationToken));
    }

    [HttpPost("vehicles/{id:guid}/activate")]
    [HasAnyPermission(Permissions.Dispatch.ManageRuns, Permissions.Global.ComplianceManage)]
    public async Task<ActionResult<VehicleFleetDto>> ActivateVehicle(Guid id, CancellationToken cancellationToken = default)
    {
        await _auth.VerifyStaffWriteCallerAsync(cancellationToken);
        var existing = await _fleetService.GetVehicleByIdAsync(id, cancellationToken);
        if (existing == null) return NotFound();
        await _auth.AuthorizeWriteAsync(null, existing.FacilityId, requireFacilityForScopedStaff: true, cancellationToken);
        await _auth.AuthorizeCarrierParentReferenceAsync(null, existing.CarrierMasterId, isWrite: true, cancellationToken);
        return Ok(await _fleetService.ActivateVehicleAsync(id, cancellationToken));
    }

    [HttpPost("vehicles/{id:guid}/maintenance")]
    [HasAnyPermission(Permissions.Dispatch.ManageRuns, Permissions.Global.ComplianceManage)]
    public async Task<ActionResult<VehicleFleetDto>> SetVehicleMaintenance(
        Guid id,
        [FromBody] LifecycleReasonRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        await _auth.VerifyStaffWriteCallerAsync(cancellationToken);
        var existing = await _fleetService.GetVehicleByIdAsync(id, cancellationToken);
        if (existing == null) return NotFound();
        await _auth.AuthorizeWriteAsync(null, existing.FacilityId, requireFacilityForScopedStaff: true, cancellationToken);
        await _auth.AuthorizeCarrierParentReferenceAsync(null, existing.CarrierMasterId, isWrite: true, cancellationToken);
        return Ok(await _fleetService.SetVehicleMaintenanceAsync(id, request?.Reason, cancellationToken));
    }

    [HttpPost("vehicles/{id:guid}/suspend")]
    [HasAnyPermission(Permissions.Dispatch.ManageRuns, Permissions.Global.ComplianceManage)]
    public async Task<ActionResult<VehicleFleetDto>> SuspendVehicle(
        Guid id,
        [FromBody] LifecycleReasonRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        await _auth.VerifyStaffWriteCallerAsync(cancellationToken);
        var existing = await _fleetService.GetVehicleByIdAsync(id, cancellationToken);
        if (existing == null) return NotFound();
        await _auth.AuthorizeWriteAsync(null, existing.FacilityId, requireFacilityForScopedStaff: true, cancellationToken);
        await _auth.AuthorizeCarrierParentReferenceAsync(null, existing.CarrierMasterId, isWrite: true, cancellationToken);
        return Ok(await _fleetService.SuspendVehicleAsync(id, request?.Reason, cancellationToken));
    }

    [HttpPost("vehicles/{id:guid}/retire")]
    [HasAnyPermission(Permissions.Dispatch.ManageRuns, Permissions.Global.ComplianceManage)]
    public async Task<ActionResult<VehicleFleetDto>> RetireVehicle(
        Guid id,
        [FromBody] LifecycleReasonRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        await _auth.VerifyStaffWriteCallerAsync(cancellationToken);
        var existing = await _fleetService.GetVehicleByIdAsync(id, cancellationToken);
        if (existing == null) return NotFound();
        await _auth.AuthorizeWriteAsync(null, existing.FacilityId, requireFacilityForScopedStaff: true, cancellationToken);
        await _auth.AuthorizeCarrierParentReferenceAsync(null, existing.CarrierMasterId, isWrite: true, cancellationToken);
        return Ok(await _fleetService.RetireVehicleAsync(id, request?.Reason, cancellationToken));
    }

    private static DriverProfileDto RedactDriverForClient(DriverProfileDto d)
        => d with
        {
            PhoneNumber = null,
            Email = null,
            LicenseNumber = string.IsNullOrEmpty(d.LicenseNumber) || d.LicenseNumber.Length <= 4
                ? "***"
                : new string('*', d.LicenseNumber.Length - 4) + d.LicenseNumber[^4..],
            MaskedNationalId = null
        };
}
