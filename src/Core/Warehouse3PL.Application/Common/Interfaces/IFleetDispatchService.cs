using Warehouse3PL.Application.Common.Models;
using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Application.Common.Interfaces;

public interface IFleetDispatchService
{
    // Driver Profiles
    Task<IReadOnlyList<DriverProfileDto>> GetDriversAsync(
        Guid? facilityId = null,
        Guid? clientId = null,
        Guid? carrierMasterId = null,
        DriverProfileStatus? status = null,
        bool? isActive = null,
        CancellationToken cancellationToken = default);
    Task<DriverProfileDto?> GetDriverByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<DriverProfileDto> CreateDriverAsync(CreateDriverProfileRequest request, CancellationToken cancellationToken = default);
    Task<DriverProfileDto> UpdateDriverAsync(Guid id, UpdateDriverProfileRequest request, CancellationToken cancellationToken = default);
    Task<DriverProfileDto> ActivateDriverAsync(Guid id, CancellationToken cancellationToken = default);
    Task<DriverProfileDto> SuspendDriverAsync(Guid id, string? reason = null, CancellationToken cancellationToken = default);
    Task<DriverProfileDto> RetireDriverAsync(Guid id, string? reason = null, CancellationToken cancellationToken = default);

    // Vehicle Fleet
    Task<IReadOnlyList<VehicleFleetDto>> GetVehiclesAsync(
        Guid? facilityId = null,
        Guid? carrierMasterId = null,
        VehicleFleetStatus? status = null,
        bool? isActive = null,
        CancellationToken cancellationToken = default);
    Task<VehicleFleetDto?> GetVehicleByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<VehicleFleetDto> CreateVehicleAsync(CreateVehicleFleetRequest request, CancellationToken cancellationToken = default);
    Task<VehicleFleetDto> UpdateVehicleAsync(Guid id, UpdateVehicleFleetRequest request, CancellationToken cancellationToken = default);
    Task<VehicleFleetDto> ActivateVehicleAsync(Guid id, CancellationToken cancellationToken = default);
    Task<VehicleFleetDto> SetVehicleMaintenanceAsync(Guid id, string? reason = null, CancellationToken cancellationToken = default);
    Task<VehicleFleetDto> SuspendVehicleAsync(Guid id, string? reason = null, CancellationToken cancellationToken = default);
    Task<VehicleFleetDto> RetireVehicleAsync(Guid id, string? reason = null, CancellationToken cancellationToken = default);

    // Dispatch Policies
    Task<IReadOnlyList<DispatchPolicyDto>> GetDispatchPoliciesAsync(
        string? countryCode = null,
        Guid? facilityId = null,
        Guid? clientId = null,
        DispatchPolicyStatus? status = null,
        bool? isActive = null,
        CancellationToken cancellationToken = default);
    Task<DispatchPolicyDto?> GetDispatchPolicyByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<DispatchPolicyDto> CreateDispatchPolicyAsync(CreateDispatchPolicyRequest request, CancellationToken cancellationToken = default);
    Task<DispatchPolicyDto> UpdateDispatchPolicyAsync(Guid id, UpdateDispatchPolicyRequest request, CancellationToken cancellationToken = default);
    Task<DispatchPolicyDto> ActivateDispatchPolicyAsync(Guid id, CancellationToken cancellationToken = default);
    Task<DispatchPolicyDto> ArchiveDispatchPolicyAsync(Guid id, CancellationToken cancellationToken = default);
    Task<DispatchPolicyDto?> ResolveEffectivePolicyAsync(Guid facilityId, Guid clientId, string? carrierCode = null, CancellationToken cancellationToken = default);

    // Operational Shipment Fleet & Conditional VCTS
    Task<AssignShipmentFleetResult> AssignFleetToShipmentAsync(Guid shipmentId, AssignShipmentFleetRequest request, CancellationToken cancellationToken = default);
    Task<VctsReadinessEvaluationResult> EvaluateVctsReadinessAsync(Guid shipmentId, bool persistSnapshot = true, CancellationToken cancellationToken = default);

    // Controlled Public Tracking Shares
    Task<IReadOnlyList<PublicTrackingShareDto>> GetPublicTrackingSharesForPackageAsync(Guid packageId, CancellationToken cancellationToken = default);
    Task<PublicTrackingShareDto> CreatePublicTrackingShareAsync(Guid packageId, CreatePublicTrackingShareRequest request, CancellationToken cancellationToken = default);
    Task<PublicTrackingShareDto> RevokePublicTrackingShareAsync(Guid shareId, CancellationToken cancellationToken = default);
    Task<PublicTrackingViewDto?> ResolvePublicTrackingByTokenAsync(string token, CancellationToken cancellationToken = default);
}
