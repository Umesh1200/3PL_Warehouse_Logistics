import { apiClient } from './apiClient';
import {
  CarrierDecisionDto,
  ConsolidatedDecisionOverviewDto,
  LaborDecisionDto,
} from '../types/decisionIntelligence';

export interface DecisionQueryParams {
  facilityId?: string | null;
  clientId?: string | null;
  startDateUtc: string;
  endDateUtc: string;
  serviceLevel?: string | null;
  carrierCodes?: string[];
}

export const decisionIntelligenceApi = {
  getOverview: (params: DecisionQueryParams, signal?: AbortSignal) => {
    const qs = new URLSearchParams();
    if (params.facilityId) qs.append('facilityId', params.facilityId);
    if (params.clientId) qs.append('clientId', params.clientId);
    qs.append('startDateUtc', params.startDateUtc);
    qs.append('endDateUtc', params.endDateUtc);
    if (params.serviceLevel) qs.append('serviceLevel', params.serviceLevel);
    if (params.carrierCodes && params.carrierCodes.length > 0) {
      params.carrierCodes.forEach((c) => qs.append('carrierCodes', c));
    }
    return apiClient<ConsolidatedDecisionOverviewDto>(`/api/v1/analytics/decisions/overview?${qs.toString()}`, { signal });
  },

  getLaborAdvice: (
    facilityId: string,
    startDateUtc: string,
    endDateUtc: string,
    signal?: AbortSignal,
  ) => {
    const qs = new URLSearchParams({ startDateUtc, endDateUtc });
    return apiClient<LaborDecisionDto>(
      `/api/v1/analytics/decisions/facilities/${facilityId}/labor?${qs.toString()}`,
      { signal },
    );
  },

  getCarrierAdvice: (
    params: DecisionQueryParams & { carrierCodes: string[] },
    signal?: AbortSignal,
  ) => {
    const qs = new URLSearchParams();
    if (params.facilityId) qs.append('facilityId', params.facilityId);
    if (params.clientId) qs.append('clientId', params.clientId);
    qs.append('startDateUtc', params.startDateUtc);
    qs.append('endDateUtc', params.endDateUtc);
    if (params.serviceLevel) qs.append('serviceLevel', params.serviceLevel);
    params.carrierCodes.forEach((c) => qs.append('carrierCodes', c));
    return apiClient<CarrierDecisionDto>(`/api/v1/analytics/decisions/carriers?${qs.toString()}`, { signal });
  },
};
