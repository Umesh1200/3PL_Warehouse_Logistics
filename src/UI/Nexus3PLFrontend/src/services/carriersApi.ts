import { apiClient } from './apiClient';
import {
  CarrierMasterDto,
  CarrierRateAgreementDto,
  CarrierRateResolutionResult,
  CarrierServiceDto,
  ResolvedShippingZoneResult,
  ShippingZoneDto,
  ShippingZoneRuleDto,
} from '../types/carriers';

function buildQuery(params: Record<string, string | number | boolean | null | undefined>): string {
  const qs = new URLSearchParams();
  Object.entries(params).forEach(([k, v]) => {
    if (v !== undefined && v !== null && v !== '') {
      qs.set(k, String(v));
    }
  });
  const s = qs.toString();
  return s ? `?${s}` : '';
}

export const carriersApi = {
  list: (
    params?: {
      countryCode?: string;
      facilityId?: string | null;
      clientId?: string | null;
      status?: string | number;
      isActive?: boolean;
      searchTerm?: string;
    },
    signal?: AbortSignal,
  ) => apiClient<CarrierMasterDto[]>(`/api/v1/carriers${buildQuery(params ?? {})}`, { signal }),

  getById: (id: string, signal?: AbortSignal) =>
    apiClient<CarrierMasterDto>(`/api/v1/carriers/${id}`, { signal }),

  create: (
    body: {
      carrierCode: string;
      name: string;
      mode?: number;
      integrationMode?: number;
      defaultCurrencyCode?: string;
      countryCode?: string | null;
      facilityId?: string | null;
      clientId?: string | null;
      scacCode?: string | null;
      accountNumber?: string | null;
      trackingUrlTemplate?: string | null;
      supportsLabelGeneration?: boolean;
      supportsRateShopping?: boolean;
      supportsTrackingWebhooks?: boolean;
      notes?: string | null;
    },
    signal?: AbortSignal,
  ) =>
    apiClient<CarrierMasterDto>('/api/v1/carriers', {
      method: 'POST',
      body: JSON.stringify(body),
      signal,
    }),

  activate: (id: string, signal?: AbortSignal) =>
    apiClient<CarrierMasterDto>(`/api/v1/carriers/${id}/activate`, { method: 'POST', signal }),

  suspend: (id: string, reason?: string, signal?: AbortSignal) =>
    apiClient<CarrierMasterDto>(`/api/v1/carriers/${id}/suspend`, {
      method: 'POST',
      body: JSON.stringify({ reason: reason || null }),
      signal,
    }),

  retire: (id: string, reason?: string, signal?: AbortSignal) =>
    apiClient<CarrierMasterDto>(`/api/v1/carriers/${id}/retire`, {
      method: 'POST',
      body: JSON.stringify({ reason: reason || null }),
      signal,
    }),

  addService: (
    carrierId: string,
    body: {
      serviceCode: string;
      serviceName: string;
      serviceLevel: number;
      transitDaysMin?: number;
      transitDaysMax?: number;
      isGuaranteed?: boolean;
      maxPackageWeightKg?: number | null;
      maxPackageLengthCm?: number | null;
      cutoffTimeLocal?: string | null;
    },
    signal?: AbortSignal,
  ) =>
    apiClient<CarrierServiceDto>(`/api/v1/carriers/${carrierId}/services`, {
      method: 'POST',
      body: JSON.stringify(body),
      signal,
    }),

  setServiceStatus: (carrierId: string, serviceId: string, isActive: boolean, signal?: AbortSignal) =>
    apiClient<CarrierServiceDto>(`/api/v1/carriers/${carrierId}/services/${serviceId}/status`, {
      method: 'PATCH',
      body: JSON.stringify({ isActive }),
      signal,
    }),

  resolveQuote: (
    body: {
      carrierCode?: string | null;
      facilityId?: string | null;
      clientId?: string | null;
      destinationCountryCode: string;
      destinationStateOrProvince?: string | null;
      destinationPostalCode?: string | null;
      destinationCity?: string | null;
      weightKg: number;
      lengthCm?: number | null;
      widthCm?: number | null;
      heightCm?: number | null;
      serviceLevel?: number | null;
      effectiveAtUtc?: string | null;
    },
    signal?: AbortSignal,
  ) =>
    apiClient<CarrierRateResolutionResult>('/api/v1/carriers/resolve-quote', {
      method: 'POST',
      body: JSON.stringify(body),
      signal,
    }),
};

export const shippingZonesApi = {
  list: (
    params?: {
      countryCode?: string;
      carrierMasterId?: string | null;
      originFacilityId?: string | null;
      isActive?: boolean;
    },
    signal?: AbortSignal,
  ) => apiClient<ShippingZoneDto[]>(`/api/v1/shipping-zones${buildQuery(params ?? {})}`, { signal }),

  create: (
    body: {
      zoneCode: string;
      name: string;
      countryCode: string;
      zoneType?: number;
      carrierMasterId?: string | null;
      originFacilityId?: string | null;
      defaultTransitDays?: number | null;
    },
    signal?: AbortSignal,
  ) =>
    apiClient<ShippingZoneDto>('/api/v1/shipping-zones', {
      method: 'POST',
      body: JSON.stringify(body),
      signal,
    }),

  setStatus: (id: string, isActive: boolean, signal?: AbortSignal) =>
    apiClient<ShippingZoneDto>(`/api/v1/shipping-zones/${id}/status`, {
      method: 'PATCH',
      body: JSON.stringify({ isActive }),
      signal,
    }),

  addRule: (
    zoneId: string,
    body: {
      destinationCountryCode: string;
      destinationStateOrProvince?: string | null;
      postalCodePrefix?: string | null;
      postalCodeRangeStart?: string | null;
      postalCodeRangeEnd?: string | null;
      destinationCity?: string | null;
      priority?: number;
    },
    signal?: AbortSignal,
  ) =>
    apiClient<ShippingZoneRuleDto>(`/api/v1/shipping-zones/${zoneId}/rules`, {
      method: 'POST',
      body: JSON.stringify(body),
      signal,
    }),

  removeRule: (zoneId: string, ruleId: string, signal?: AbortSignal) =>
    apiClient<void>(`/api/v1/shipping-zones/${zoneId}/rules/${ruleId}`, {
      method: 'DELETE',
      signal,
    }),

  resolve: (
    params: {
      destinationCountryCode: string;
      stateOrProvince?: string | null;
      postalCode?: string | null;
      city?: string | null;
      carrierMasterId?: string | null;
      originFacilityId?: string | null;
    },
    signal?: AbortSignal,
  ) => apiClient<ResolvedShippingZoneResult>(`/api/v1/shipping-zones/resolve${buildQuery(params)}`, { signal }),
};

export const carrierRateAgreementsApi = {
  list: (
    params?: {
      carrierCode?: string;
      carrierMasterId?: string | null;
      clientId?: string | null;
      facilityId?: string | null;
      isActive?: boolean;
      effectiveAtUtc?: string;
    },
    signal?: AbortSignal,
  ) => apiClient<CarrierRateAgreementDto[]>(`/api/v1/carrier-rate-agreements${buildQuery(params ?? {})}`, { signal }),

  create: (
    body: {
      carrierCode: string;
      agreementCode: string;
      name: string;
      baseRate: number;
      currency?: string;
      unitOfMeasure?: string;
      rateModel?: number;
      tierModel?: number;
      effectiveFromUtc?: string | null;
      effectiveToUtc?: string | null;
      carrierServiceLevel?: number | null;
      carrierMasterId?: string | null;
      carrierServiceId?: string | null;
      shippingZoneId?: string | null;
      facilityId?: string | null;
      clientId?: string | null;
      zoneOrLane?: string | null;
      destinationCountryCode?: string | null;
      minimumCharge?: number | null;
      dimensionalWeightDivisor?: number | null;
      weightRoundingIncrement?: number | null;
      notes?: string | null;
    },
    signal?: AbortSignal,
  ) =>
    apiClient<CarrierRateAgreementDto>('/api/v1/carrier-rate-agreements', {
      method: 'POST',
      body: JSON.stringify(body),
      signal,
    }),

  activate: (id: string, signal?: AbortSignal) =>
    apiClient<CarrierRateAgreementDto>(`/api/v1/carrier-rate-agreements/${id}/activate`, { method: 'POST', signal }),

  deactivate: (id: string, signal?: AbortSignal) =>
    apiClient<CarrierRateAgreementDto>(`/api/v1/carrier-rate-agreements/${id}/deactivate`, { method: 'POST', signal }),
};
