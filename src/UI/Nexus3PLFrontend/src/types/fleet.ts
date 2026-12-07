export type DriverProfileStatus = 'Draft' | 'Active' | 'Suspended' | 'Retired' | number;
export type VehicleFleetStatus = 'Draft' | 'Active' | 'InMaintenance' | 'Suspended' | 'Retired' | number;
export type VehicleType = 'Van' | 'BoxTruck' | 'SemiTrailer' | 'Motorcycle' | 'Pickup' | 'RefrigeratedTruck' | number;
export type DispatchPolicyStatus = 'Draft' | 'Active' | 'Archived' | number;
export type VctsReadinessStatus = 'NotRequired' | 'Indeterminate' | 'MissingRequiredData' | 'ReadyPendingConnector' | number;

export interface DriverProfileDto {
  id: string;
  driverCode: string;
  fullName: string;
  phoneNumber?: string | null;
  email?: string | null;
  licenseNumber: string;
  licenseCountryCode?: string | null;
  licenseExpiryUtc: string;
  maskedNationalId?: string | null;
  userId?: string | null;
  facilityId?: string | null;
  clientId?: string | null;
  carrierMasterId?: string | null;
  status: DriverProfileStatus;
  isActive: boolean;
  configRevision: number;
  notes?: string | null;
}

export interface CreateDriverProfileRequest {
  driverCode: string;
  fullName: string;
  licenseNumber: string;
  licenseExpiryUtc: string;
  licenseCountryCode?: string | null;
  phoneNumber?: string | null;
  email?: string | null;
  nationalIdNumber?: string | null;
  userId?: string | null;
  facilityId?: string | null;
  clientId?: string | null;
  carrierMasterId?: string | null;
  notes?: string | null;
}

export interface UpdateDriverProfileRequest {
  fullName: string;
  licenseNumber: string;
  licenseExpiryUtc: string;
  licenseCountryCode?: string | null;
  phoneNumber?: string | null;
  email?: string | null;
  nationalIdNumber?: string | null;
  userId?: string | null;
  facilityId?: string | null;
  clientId?: string | null;
  carrierMasterId?: string | null;
  notes?: string | null;
}

export interface VehicleFleetDto {
  id: string;
  vehicleCode: string;
  registrationNumber: string;
  vehicleType: VehicleType;
  makeModel?: string | null;
  facilityId?: string | null;
  carrierMasterId?: string | null;
  defaultDriverProfileId?: string | null;
  maxWeightCapacityKg: number;
  maxVolumeCapacityCm3: number;
  maxPackageCount?: number | null;
  registrationExpiryUtc?: string | null;
  insuranceExpiryUtc?: string | null;
  status: VehicleFleetStatus;
  isActive: boolean;
  configRevision: number;
  notes?: string | null;
}

export interface CreateVehicleFleetRequest {
  vehicleCode: string;
  registrationNumber: string;
  vehicleType: number;
  maxWeightCapacityKg: number;
  maxVolumeCapacityCm3: number;
  maxPackageCount?: number | null;
  makeModel?: string | null;
  facilityId?: string | null;
  carrierMasterId?: string | null;
  defaultDriverProfileId?: string | null;
  registrationExpiryUtc?: string | null;
  insuranceExpiryUtc?: string | null;
  notes?: string | null;
}

export interface UpdateVehicleFleetRequest {
  registrationNumber: string;
  vehicleType: number;
  maxWeightCapacityKg: number;
  maxVolumeCapacityCm3: number;
  maxPackageCount?: number | null;
  makeModel?: string | null;
  facilityId?: string | null;
  carrierMasterId?: string | null;
  defaultDriverProfileId?: string | null;
  registrationExpiryUtc?: string | null;
  insuranceExpiryUtc?: string | null;
  notes?: string | null;
}

export interface DispatchPolicyDto {
  id: string;
  policyCode: string;
  name: string;
  countryCode?: string | null;
  facilityId?: string | null;
  clientId?: string | null;
  carrierMasterId?: string | null;
  requireDriverProfile: boolean;
  requireVehicleAssignment: boolean;
  enforceVehicleCapacity: boolean;
  requireBillOfLadingBeforeDispatch: boolean;
  requireCustodyAcknowledgment: boolean;
  enableConditionalVcts: boolean;
  blockDispatchOnMissingVctsData: boolean;
  vctsConsignmentThresholdAmount?: number | null;
  effectiveFromUtc: string;
  effectiveToUtc?: string | null;
  status: DispatchPolicyStatus;
  isActive: boolean;
  version: number;
  configRevision: number;
  notes?: string | null;
}

export interface CreateDispatchPolicyRequest {
  policyCode: string;
  name: string;
  countryCode?: string | null;
  facilityId?: string | null;
  clientId?: string | null;
  carrierMasterId?: string | null;
  requireDriverProfile: boolean;
  requireVehicleAssignment: boolean;
  enforceVehicleCapacity: boolean;
  requireBillOfLadingBeforeDispatch: boolean;
  requireCustodyAcknowledgment: boolean;
  enableConditionalVcts: boolean;
  blockDispatchOnMissingVctsData: boolean;
  vctsConsignmentThresholdAmount?: number | null;
  effectiveFromUtc?: string | null;
  effectiveToUtc?: string | null;
  notes?: string | null;
}

export interface UpdateDispatchPolicyRequest {
  name: string;
  requireDriverProfile: boolean;
  requireVehicleAssignment: boolean;
  enforceVehicleCapacity: boolean;
  requireBillOfLadingBeforeDispatch: boolean;
  requireCustodyAcknowledgment: boolean;
  enableConditionalVcts: boolean;
  blockDispatchOnMissingVctsData: boolean;
  vctsConsignmentThresholdAmount?: number | null;
  effectiveFromUtc: string;
  effectiveToUtc?: string | null;
  notes?: string | null;
}

export interface AssignShipmentFleetRequest {
  driverProfileId?: string | null;
  vehicleFleetId?: string | null;
  expectedVersion?: number | null;
  reason?: string | null;
}

export interface AssignShipmentFleetResult {
  isSuccess: boolean;
  shipmentId: string;
  shipmentNumber: string;
  driverProfileId?: string | null;
  driverCode?: string | null;
  driverName?: string | null;
  vehicleFleetId?: string | null;
  vehicleCode?: string | null;
  vehicleRegistrationNumber?: string | null;
  version: number;
  message: string;
}

export interface VctsReadinessEvaluationResult {
  shipmentId: string;
  shipmentNumber: string;
  originCountryCode: string;
  status: VctsReadinessStatus;
  vctsReferenceCode?: string | null;
  requiresVcts: boolean;
  blocksDispatch: boolean;
  externalSubmissionPerformed: boolean;
  missingRequirements: string[];
  message: string;
}

export interface PublicTrackingShareDto {
  id: string;
  packageId: string;
  shipmentId?: string | null;
  publicToken: string;
  trackingNumber: string;
  carrierCode: string;
  maskedRecipientName: string;
  destinationCity: string;
  destinationState: string;
  maskedPostalCode: string;
  createdAtUtc: string;
  expiresAtUtc: string;
  revokedAtUtc?: string | null;
  accessCount: number;
  maxAccessCount: number;
  isActive: boolean;
}

export interface PublicTrackingViewDto {
  trackingNumber: string;
  carrierCode: string;
  currentStatus: string;
  maskedRecipientName: string;
  destinationCity: string;
  destinationState: string;
  maskedPostalCode: string;
  expiresAtUtc: string;
  milestones: Array<{
    occurredAtUtc: string;
    status: string;
    location?: string | null;
    description: string;
  }>;
}
