import { apiClient } from './apiClient';
import {
  AssignShipmentFleetRequest,
  AssignShipmentFleetResult,
  CreateDispatchPolicyRequest,
  CreateDriverProfileRequest,
  CreateVehicleFleetRequest,
  DispatchPolicyDto,
  DriverProfileDto,
  PublicTrackingShareDto,
  PublicTrackingViewDto,
  UpdateDispatchPolicyRequest,
  UpdateDriverProfileRequest,
  UpdateVehicleFleetRequest,
  VehicleFleetDto,
  VctsReadinessEvaluationResult,
} from '../types/fleet';

function buildQuery(params: Record<string, string | number | boolean | undefined | null>): string {
  const qs = new URLSearchParams();
  for (const [k, v] of Object.entries(params)) {
    if (v !== undefined && v !== null && String(v).length > 0) qs.set(k, String(v));
  }
  const s = qs.toString();
  return s ? `?${s}` : '';
}

function get<T>(url: string): Promise<T> {
  return apiClient<T>(url, { method: 'GET' });
}

function post<T>(url: string, body?: unknown): Promise<T> {
  return apiClient<T>(url, {
    method: 'POST',
    body: body !== undefined ? JSON.stringify(body) : undefined,
  });
}

function put<T>(url: string, body?: unknown): Promise<T> {
  return apiClient<T>(url, {
    method: 'PUT',
    body: body !== undefined ? JSON.stringify(body) : undefined,
  });
}

export const fleetApi = {
  listDrivers: (params?: { facilityId?: string | null; clientId?: string | null; carrierMasterId?: string | null; status?: string | number; isActive?: boolean }) =>
    get<DriverProfileDto[]>(`/api/v1/fleet/drivers${buildQuery(params || {})}`),
  createDriver: (req: CreateDriverProfileRequest) =>
    post<DriverProfileDto>('/api/v1/fleet/drivers', req),
  updateDriver: (id: string, req: UpdateDriverProfileRequest) =>
    put<DriverProfileDto>(`/api/v1/fleet/drivers/${id}`, req),
  activateDriver: (id: string) =>
    post<DriverProfileDto>(`/api/v1/fleet/drivers/${id}/activate`, {}),
  suspendDriver: (id: string, reason?: string) =>
    post<DriverProfileDto>(`/api/v1/fleet/drivers/${id}/suspend`, { reason }),
  retireDriver: (id: string, reason?: string) =>
    post<DriverProfileDto>(`/api/v1/fleet/drivers/${id}/retire`, { reason }),

  listVehicles: (params?: { facilityId?: string | null; carrierMasterId?: string | null; status?: string | number; isActive?: boolean }) =>
    get<VehicleFleetDto[]>(`/api/v1/fleet/vehicles${buildQuery(params || {})}`),
  createVehicle: (req: CreateVehicleFleetRequest) =>
    post<VehicleFleetDto>('/api/v1/fleet/vehicles', req),
  updateVehicle: (id: string, req: UpdateVehicleFleetRequest) =>
    put<VehicleFleetDto>(`/api/v1/fleet/vehicles/${id}`, req),
  activateVehicle: (id: string) =>
    post<VehicleFleetDto>(`/api/v1/fleet/vehicles/${id}/activate`, {}),
  setVehicleMaintenance: (id: string, reason?: string) =>
    post<VehicleFleetDto>(`/api/v1/fleet/vehicles/${id}/maintenance`, { reason }),
  suspendVehicle: (id: string, reason?: string) =>
    post<VehicleFleetDto>(`/api/v1/fleet/vehicles/${id}/suspend`, { reason }),
  retireVehicle: (id: string, reason?: string) =>
    post<VehicleFleetDto>(`/api/v1/fleet/vehicles/${id}/retire`, { reason }),
};

export const dispatchPoliciesApi = {
  list: (params?: { countryCode?: string; facilityId?: string | null; clientId?: string | null; isActive?: boolean }) =>
    get<DispatchPolicyDto[]>(`/api/v1/dispatch-policies${buildQuery(params || {})}`),
  create: (req: CreateDispatchPolicyRequest) =>
    post<DispatchPolicyDto>('/api/v1/dispatch-policies', req),
  update: (id: string, req: UpdateDispatchPolicyRequest) =>
    put<DispatchPolicyDto>(`/api/v1/dispatch-policies/${id}`, req),
  activate: (id: string) =>
    post<DispatchPolicyDto>(`/api/v1/dispatch-policies/${id}/activate`, {}),
  archive: (id: string) =>
    post<DispatchPolicyDto>(`/api/v1/dispatch-policies/${id}/archive`, {}),
};

export const dispatchFleetOpsApi = {
  assignFleet: (shipmentId: string, req: AssignShipmentFleetRequest) =>
    post<AssignShipmentFleetResult>(`/api/v1/outbound/dispatch/shipments/${shipmentId}/assign-fleet`, req),
  getVctsReadiness: (shipmentId: string) =>
    get<VctsReadinessEvaluationResult>(`/api/v1/outbound/dispatch/shipments/${shipmentId}/vcts-readiness`),
  evaluateVcts: (shipmentId: string) =>
    post<VctsReadinessEvaluationResult>(`/api/v1/outbound/dispatch/shipments/${shipmentId}/evaluate-vcts`, {}),
  listPackageShares: (packageId: string) =>
    get<PublicTrackingShareDto[]>(`/api/v1/outbound/dispatch/packages/${packageId}/tracking-shares`),
  createPackageShare: (packageId: string, req: { expiryHours?: number; maxAccessCount?: number }) =>
    post<PublicTrackingShareDto>(`/api/v1/outbound/dispatch/packages/${packageId}/tracking-shares`, req),
  revokeShare: (shareId: string) =>
    post<PublicTrackingShareDto>(`/api/v1/outbound/dispatch/tracking-shares/${shareId}/revoke`, {}),
  resolvePublicTracking: async (token: string): Promise<PublicTrackingViewDto> => {
    const resp = await fetch(`/api/v1/public-tracking/${encodeURIComponent(token)}`);
    if (!resp.ok) {
      const text = await resp.text();
      let parsed: { status?: number; title?: string; detail?: string } | null = null;
      if (text) {
        try {
          parsed = JSON.parse(text) as { status?: number; title?: string; detail?: string };
        } catch {
          parsed = null;
        }
      }
      if (resp.status === 404 || resp.status === 410 || parsed?.status === 404) {
        throw new Error('This tracking link is invalid, expired, or has been revoked. Please verify the link with your logistics provider.');
      }
      const message = parsed?.detail || parsed?.title || `Tracking link unavailable (HTTP ${resp.status}).`;
      throw new Error(message);
    }
    return (await resp.json()) as PublicTrackingViewDto;
  },
};
