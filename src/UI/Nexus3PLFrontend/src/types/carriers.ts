export type CarrierMode =
  | 'Parcel'
  | 'Courier'
  | 'FreightLtl'
  | 'FreightFtl'
  | 'AirCargo'
  | 'Ocean'
  | 'MultiModal'
  | number;

export type CarrierIntegrationMode =
  | 'Simulated'
  | 'ManualLabel'
  | 'ExternalConnector'
  | number;

export type CarrierMasterStatus =
  | 'Draft'
  | 'Active'
  | 'Suspended'
  | 'Retired'
  | number;

export type ShippingZoneType =
  | 'Domestic'
  | 'Regional'
  | 'International'
  | 'Metro'
  | 'Remote'
  | number;

export interface CarrierServiceDto {
  id: string;
  carrierMasterId: string;
  serviceCode: string;
  serviceName: string;
  serviceLevel: string | number;
  transitDaysMin: number;
  transitDaysMax: number;
  isGuaranteed: boolean;
  maxPackageWeightKg?: number | null;
  maxPackageLengthCm?: number | null;
  cutoffTimeLocal?: string | null;
  isActive: boolean;
}

export interface CarrierMasterDto {
  id: string;
  carrierCode: string;
  name: string;
  countryCode?: string | null;
  facilityId?: string | null;
  clientId?: string | null;
  mode: CarrierMode;
  integrationMode: CarrierIntegrationMode;
  defaultCurrencyCode: string;
  scacCode?: string | null;
  accountNumber?: string | null;
  trackingUrlTemplate?: string | null;
  status: CarrierMasterStatus;
  isActive: boolean;
  supportsLabelGeneration: boolean;
  supportsRateShopping: boolean;
  supportsTrackingWebhooks: boolean;
  configRevision: number;
  notes?: string | null;
  services: CarrierServiceDto[];
}

export interface ShippingZoneRuleDto {
  id: string;
  shippingZoneId: string;
  destinationCountryCode: string;
  destinationStateOrProvince?: string | null;
  postalCodePrefix?: string | null;
  postalCodeRangeStart?: string | null;
  postalCodeRangeEnd?: string | null;
  destinationCity?: string | null;
  priority: number;
  isActive: boolean;
}

export interface ShippingZoneDto {
  id: string;
  zoneCode: string;
  name: string;
  carrierMasterId?: string | null;
  countryCode: string;
  originFacilityId?: string | null;
  zoneType: ShippingZoneType;
  defaultTransitDays?: number | null;
  isActive: boolean;
  rules: ShippingZoneRuleDto[];
}

export interface CarrierRateTierDto {
  id: string;
  tierNumber: number;
  lowerBound: number;
  upperBound?: number | null;
  rate: number;
}

export interface CarrierRateAgreementDto {
  id: string;
  carrierCode: string;
  carrierMasterId?: string | null;
  carrierServiceId?: string | null;
  shippingZoneId?: string | null;
  carrierServiceLevel?: string | number | null;
  agreementCode: string;
  name: string;
  facilityId?: string | null;
  clientId?: string | null;
  zoneOrLane?: string | null;
  destinationCountryCode?: string | null;
  destinationStateOrProvince?: string | null;
  destinationPostalCodePrefix?: string | null;
  destinationFacilityCode?: string | null;
  rateModel: string | number;
  tierModel: string | number;
  baseRate: number;
  unitOfMeasure: string;
  minimumCharge?: number | null;
  dimensionalWeightDivisor?: number | null;
  weightRoundingIncrement?: number | null;
  currency: string;
  effectiveFromUtc: string;
  effectiveToUtc?: string | null;
  isActive: boolean;
  version: number;
  notes?: string | null;
  tiers: CarrierRateTierDto[];
}

export interface ResolvedShippingZoneResult {
  zoneId: string;
  zoneCode: string;
  zoneName: string;
  zoneType: ShippingZoneType;
  defaultTransitDays?: number | null;
  matchedRuleId: string;
  matchScore: number;
}

export interface CarrierRateQuoteItem {
  carrierMasterId: string;
  carrierCode: string;
  carrierName: string;
  integrationMode: CarrierIntegrationMode;
  carrierServiceId?: string | null;
  serviceCode: string;
  serviceName: string;
  serviceLevel: string | number;
  resolvedZoneId?: string | null;
  resolvedZoneCode?: string | null;
  agreementId?: string | null;
  agreementCode?: string | null;
  totalAmount: number;
  currency: string;
  estimatedDeliveryDays: number;
  isGuaranteed: boolean;
  isSimulatedFallback: boolean;
}

export interface CarrierRateResolutionResult {
  resolvedZone?: ResolvedShippingZoneResult | null;
  quotes: CarrierRateQuoteItem[];
}
