import { apiClient } from './apiClient';
import {
  MonitoringAlertDetailDto,
  MonitoringAlertDto,
  MonitoringAlertPageDto,
  MonitoringEvaluationResultDto,
  MonitoringEvaluationRunPageDto,
  MonitoringOverviewDto,
  MonitoringRuleDto,
  MonitoringRuleRequestDto,
  MonitoringScopeEvaluationResultDto,
} from '../types/monitoringAnalytics';

const BASE = '/api/v1/analytics/monitoring';

function qs(params: Record<string, string | number | undefined | null>): string {
  const sp = new URLSearchParams();
  Object.entries(params).forEach(([k, v]) => {
    if (v !== undefined && v !== null && v !== '') {
      sp.set(k, String(v));
    }
  });
  const s = sp.toString();
  return s ? `?${s}` : '';
}

export const monitoringAnalyticsApi = {
  getOverview(
    params: { facilityId?: string | null; clientId?: string | null; windowDays?: number },
    signal?: AbortSignal
  ): Promise<MonitoringOverviewDto> {
    return apiClient<MonitoringOverviewDto>(
      `${BASE}/overview${qs({ facilityId: params.facilityId, clientId: params.clientId, windowDays: params.windowDays ?? 30 })}`,
      { signal }
    );
  },

  getRules(
    params: { facilityId?: string | null; clientId?: string | null },
    signal?: AbortSignal
  ): Promise<MonitoringRuleDto[]> {
    return apiClient<MonitoringRuleDto[]>(
      `${BASE}/rules${qs({ facilityId: params.facilityId, clientId: params.clientId })}`,
      { signal }
    );
  },

  createRule(body: MonitoringRuleRequestDto): Promise<MonitoringRuleDto> {
    return apiClient<MonitoringRuleDto>(`${BASE}/rules`, {
      method: 'POST',
      body: JSON.stringify(body),
    });
  },

  updateRule(id: string, body: MonitoringRuleRequestDto): Promise<MonitoringRuleDto> {
    return apiClient<MonitoringRuleDto>(`${BASE}/rules/${id}`, {
      method: 'PUT',
      body: JSON.stringify(body),
    });
  },

  setRuleEnabled(id: string, enabled: boolean): Promise<MonitoringRuleDto> {
    return apiClient<MonitoringRuleDto>(`${BASE}/rules/${id}/enabled`, {
      method: 'PUT',
      body: JSON.stringify(enabled),
    });
  },

  evaluateRule(id: string): Promise<MonitoringEvaluationResultDto> {
    return apiClient<MonitoringEvaluationResultDto>(`${BASE}/rules/${id}/evaluate`, {
      method: 'POST',
    });
  },

  evaluateScope(params: { facilityId?: string | null; clientId?: string | null }): Promise<MonitoringScopeEvaluationResultDto> {
    return apiClient<MonitoringScopeEvaluationResultDto>(`${BASE}/evaluate-scope`, {
      method: 'POST',
      body: JSON.stringify({
        facilityId: params.facilityId || null,
        clientId: params.clientId || null,
      }),
    });
  },

  getAlerts(
    params: {
      facilityId?: string | null;
      clientId?: string | null;
      status?: string;
      severity?: string;
      category?: string;
      ruleId?: string;
      metric?: string;
      page?: number;
      size?: number;
    },
    signal?: AbortSignal
  ): Promise<MonitoringAlertPageDto> {
    return apiClient<MonitoringAlertPageDto>(
      `${BASE}/alerts${qs({
        facilityId: params.facilityId,
        clientId: params.clientId,
        status: params.status,
        severity: params.severity,
        category: params.category,
        ruleId: params.ruleId,
        metric: params.metric,
        page: params.page ?? 1,
        size: params.size ?? 25,
      })}`,
      { signal }
    );
  },

  getAlertDetail(id: string, signal?: AbortSignal): Promise<MonitoringAlertDetailDto> {
    return apiClient<MonitoringAlertDetailDto>(`${BASE}/alerts/${id}`, { signal });
  },

  acknowledgeAlert(id: string, notes?: string): Promise<MonitoringAlertDto> {
    return apiClient<MonitoringAlertDto>(`${BASE}/alerts/${id}/acknowledge`, {
      method: 'POST',
      body: JSON.stringify({ notes: notes ?? '' }),
    });
  },

  resolveAlert(id: string, notes: string): Promise<MonitoringAlertDto> {
    return apiClient<MonitoringAlertDto>(`${BASE}/alerts/${id}/resolve`, {
      method: 'POST',
      body: JSON.stringify({ notes }),
    });
  },

  reopenAlert(id: string, reason: string): Promise<MonitoringAlertDto> {
    return apiClient<MonitoringAlertDto>(`${BASE}/alerts/${id}/reopen`, {
      method: 'POST',
      body: JSON.stringify({ reason }),
    });
  },

  dismissAlert(id: string, reason: string): Promise<MonitoringAlertDto> {
    return apiClient<MonitoringAlertDto>(`${BASE}/alerts/${id}/dismiss`, {
      method: 'POST',
      body: JSON.stringify({ reason }),
    });
  },

  getEvaluations(
    params: {
      facilityId?: string | null;
      clientId?: string | null;
      ruleId?: string;
      outcome?: string;
      page?: number;
      size?: number;
    },
    signal?: AbortSignal
  ): Promise<MonitoringEvaluationRunPageDto> {
    return apiClient<MonitoringEvaluationRunPageDto>(
      `${BASE}/evaluations${qs({
        facilityId: params.facilityId,
        clientId: params.clientId,
        ruleId: params.ruleId,
        outcome: params.outcome,
        page: params.page ?? 1,
        size: params.size ?? 25,
      })}`,
      { signal }
    );
  },
};
