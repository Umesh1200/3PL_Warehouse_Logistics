import { apiClient } from './apiClient';
import {
  ControlTowerSummaryDto,
  ControlTowerExecutiveOverviewDto,
  DockYardOperationalStatusDto,
  FacilityBottleneckAnalysisDto,
  HourlyThroughputPacingDto,
  MultiFacilityComparisonDto,
  OrderFulfillmentSlaDashboardDto,
} from '../types/controlTower';

export const controlTowerApi = {
  getSummary: (facilityId?: string | null, asOfUtc?: string, signal?: AbortSignal) => {
    const params = new URLSearchParams();
    if (facilityId) params.append('facilityId', facilityId);
    if (asOfUtc) params.append('asOfUtc', asOfUtc);
    const qs = params.toString();
    return apiClient<ControlTowerSummaryDto>(`/api/v1/control-tower/summary${qs ? `?${qs}` : ''}`, { signal });
  },

  getExecutiveOverview: (facilityId?: string | null, asOfUtc?: string, signal?: AbortSignal) => {
    const params = new URLSearchParams();
    if (facilityId) params.append('facilityId', facilityId);
    if (asOfUtc) params.append('asOfUtc', asOfUtc);
    const qs = params.toString();
    return apiClient<ControlTowerExecutiveOverviewDto>(`/api/v1/control-tower/overview${qs ? `?${qs}` : ''}`, { signal });
  },

  getHourlyPacing: (facilityId: string, startUtc?: string, endUtc?: string, signal?: AbortSignal) => {
    const params = new URLSearchParams({ facilityId });
    if (startUtc) params.append('startUtc', startUtc);
    if (endUtc) params.append('endUtc', endUtc);
    return apiClient<HourlyThroughputPacingDto[]>(`/api/v1/control-tower/hourly-pacing?${params.toString()}`, { signal });
  },

  getDockYardStatus: (facilityId: string, asOfUtc?: string, signal?: AbortSignal) => {
    const params = new URLSearchParams({ facilityId });
    if (asOfUtc) params.append('asOfUtc', asOfUtc);
    return apiClient<DockYardOperationalStatusDto>(`/api/v1/control-tower/dock-yard?${params.toString()}`, { signal });
  },

  getBottlenecks: (facilityId: string, asOfUtc?: string, signal?: AbortSignal) => {
    const params = new URLSearchParams({ facilityId });
    if (asOfUtc) params.append('asOfUtc', asOfUtc);
    return apiClient<FacilityBottleneckAnalysisDto>(`/api/v1/control-tower/bottlenecks?${params.toString()}`, { signal });
  },

  getSlaDashboard: (facilityId?: string | null, clientId?: string | null, asOfUtc?: string, signal?: AbortSignal) => {
    const params = new URLSearchParams();
    if (facilityId) params.append('facilityId', facilityId);
    if (clientId) params.append('clientId', clientId);
    if (asOfUtc) params.append('asOfUtc', asOfUtc);
    const qs = params.toString();
    return apiClient<OrderFulfillmentSlaDashboardDto>(`/api/v1/control-tower/sla${qs ? `?${qs}` : ''}`, { signal });
  },

  getMultiFacilityComparison: (asOfUtc?: string, signal?: AbortSignal) => {
    const params = new URLSearchParams();
    if (asOfUtc) params.append('asOfUtc', asOfUtc);
    const qs = params.toString();
    return apiClient<MultiFacilityComparisonDto>(`/api/v1/control-tower/multi-facility${qs ? `?${qs}` : ''}`, { signal });
  },
};
