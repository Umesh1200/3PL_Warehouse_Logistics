using Warehouse3PL.Domain.Enums;

namespace Warehouse3PL.Application.Common.Models;

public sealed record DriverProfileDto(
    Guid Id,
    string DriverCode,
    string FullName,
    string? PhoneNumber,
    string? Email,
    string LicenseNumber,
    string? LicenseCountryCode,
    DateTime LicenseExpiryUtc,
    string? MaskedNationalId,
    Guid? UserId,
    Guid? FacilityId,
    Guid? ClientId,
    Guid? CarrierMasterId,
    DriverProfileStatus Status,
    bool IsActive,
    long ConfigRevision,
    string? Notes);

public sealed record CreateDriverProfileRequest(
    string DriverCode,
    string FullName,
    string LicenseNumber,
    DateTime LicenseExpiryUtc,
    string? LicenseCountryCode = null,
    string? PhoneNumber = null,
    string? Email = null,
    string? NationalIdNumber = null,
    Guid? UserId = null,
    Guid? FacilityId = null,
    Guid? ClientId = null,
    Guid? CarrierMasterId = null,
    string? Notes = null);

public sealed record UpdateDriverProfileRequest(
    string FullName,
    string LicenseNumber,
    DateTime LicenseExpiryUtc,
    string? LicenseCountryCode = null,
    string? PhoneNumber = null,
    string? Email = null,
    string? NationalIdNumber = null,
    Guid? UserId = null,
    Guid? FacilityId = null,
    Guid? ClientId = null,
    Guid? CarrierMasterId = null,
    string? Notes = null);

public sealed record VehicleFleetDto(
    Guid Id,
    string VehicleCode,
    string RegistrationNumber,
    VehicleType VehicleType,
    string? MakeModel,
    Guid? FacilityId,
    Guid? CarrierMasterId,
    Guid? DefaultDriverProfileId,
    decimal MaxWeightCapacityKg,
    decimal MaxVolumeCapacityCm3,
    int? MaxPackageCount,
    DateTime? RegistrationExpiryUtc,
    DateTime? InsuranceExpiryUtc,
    VehicleFleetStatus Status,
    bool IsActive,
    long ConfigRevision,
    string? Notes);

public sealed record CreateVehicleFleetRequest(
    string VehicleCode,
    string RegistrationNumber,
    VehicleType VehicleType,
    decimal MaxWeightCapacityKg,
    decimal MaxVolumeCapacityCm3,
    int? MaxPackageCount = null,
    string? MakeModel = null,
    Guid? FacilityId = null,
    Guid? CarrierMasterId = null,
    Guid? DefaultDriverProfileId = null,
    DateTime? RegistrationExpiryUtc = null,
    DateTime? InsuranceExpiryUtc = null,
    string? Notes = null);

public sealed record UpdateVehicleFleetRequest(
    string RegistrationNumber,
    VehicleType VehicleType,
    decimal MaxWeightCapacityKg,
    decimal MaxVolumeCapacityCm3,
    int? MaxPackageCount = null,
    string? MakeModel = null,
    Guid? FacilityId = null,
    Guid? CarrierMasterId = null,
    Guid? DefaultDriverProfileId = null,
    DateTime? RegistrationExpiryUtc = null,
    DateTime? InsuranceExpiryUtc = null,
    string? Notes = null);

public sealed record DispatchPolicyDto(
    Guid Id,
    string PolicyCode,
    string Name,
    string? CountryCode,
    Guid? FacilityId,
    Guid? ClientId,
    Guid? CarrierMasterId,
    bool RequireDriverProfile,
    bool RequireVehicleAssignment,
    bool EnforceVehicleCapacity,
    bool RequireBillOfLadingBeforeDispatch,
    bool RequireCustodyAcknowledgment,
    bool EnableConditionalVcts,
    bool BlockDispatchOnMissingVctsData,
    decimal? VctsConsignmentThresholdAmount,
    DateTime EffectiveFromUtc,
    DateTime? EffectiveToUtc,
    DispatchPolicyStatus Status,
    bool IsActive,
    int Version,
    long ConfigRevision,
    string? Notes);

public sealed record CreateDispatchPolicyRequest(
    string PolicyCode,
    string Name,
    string? CountryCode = null,
    Guid? FacilityId = null,
    Guid? ClientId = null,
    Guid? CarrierMasterId = null,
    bool RequireDriverProfile = false,
    bool RequireVehicleAssignment = false,
    bool EnforceVehicleCapacity = true,
    bool RequireBillOfLadingBeforeDispatch = true,
    bool RequireCustodyAcknowledgment = false,
    bool EnableConditionalVcts = false,
    bool BlockDispatchOnMissingVctsData = false,
    decimal? VctsConsignmentThresholdAmount = null,
    DateTime? EffectiveFromUtc = null,
    DateTime? EffectiveToUtc = null,
    string? Notes = null);

public sealed record UpdateDispatchPolicyRequest(
    string Name,
    bool RequireDriverProfile,
    bool RequireVehicleAssignment,
    bool EnforceVehicleCapacity,
    bool RequireBillOfLadingBeforeDispatch,
    bool RequireCustodyAcknowledgment,
    bool EnableConditionalVcts,
    bool BlockDispatchOnMissingVctsData,
    decimal? VctsConsignmentThresholdAmount,
    DateTime EffectiveFromUtc,
    DateTime? EffectiveToUtc,
    string? Notes = null);

public sealed record AssignShipmentFleetRequest(
    Guid? DriverProfileId,
    Guid? VehicleFleetId,
    uint? ExpectedVersion = null,
    string? Reason = null);

public sealed record AssignShipmentFleetResult(
    bool IsSuccess,
    Guid ShipmentId,
    string ShipmentNumber,
    Guid? DriverProfileId,
    string? DriverCode,
    string? DriverName,
    Guid? VehicleFleetId,
    string? VehicleCode,
    string? VehicleRegistrationNumber,
    uint Version,
    string Message);

public sealed record VctsReadinessEvaluationResult(
    Guid ShipmentId,
    string ShipmentNumber,
    string OriginCountryCode,
    VctsReadinessStatus Status,
    string? VctsReferenceCode,
    bool RequiresVcts,
    bool BlocksDispatch,
    bool ExternalSubmissionPerformed,
    IReadOnlyList<string> MissingRequirements,
    string Message);

public sealed record CreatePublicTrackingShareRequest(
    int ExpiryHours = 72,
    int MaxAccessCount = 500);

public sealed record PublicTrackingShareDto(
    Guid Id,
    Guid PackageId,
    Guid? ShipmentId,
    string PublicToken,
    string TrackingNumber,
    string CarrierCode,
    string MaskedRecipientName,
    string DestinationCity,
    string DestinationState,
    string MaskedPostalCode,
    DateTime CreatedAtUtc,
    DateTime ExpiresAtUtc,
    DateTime? RevokedAtUtc,
    int AccessCount,
    int MaxAccessCount,
    bool IsActive);

public sealed record PublicTrackingMilestoneDto(
    DateTime OccurredAtUtc,
    string Status,
    string? Location,
    string Description);

public sealed record PublicTrackingViewDto(
    string TrackingNumber,
    string CarrierCode,
    string CurrentStatus,
    string MaskedRecipientName,
    string DestinationCity,
    string DestinationState,
    string MaskedPostalCode,
    DateTime ExpiresAtUtc,
    IReadOnlyList<PublicTrackingMilestoneDto> Milestones);
