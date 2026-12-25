import { apiClient } from './apiClient';
import type {
  CreateIntegrationConnectionRequest,
  CredentialHealthCheckResultDto,
  ExternalCodeMappingDto,
  ExternalConnectorDescriptorDto,
  IntegrationConnectionDto,
  IntegrationOutboxAuditLogDto,
  IntegrationOutboxEventDto,
  IntegrationOutboxMetricsDto,
  IntegrationOutboxSweepResult,
  SecretAccessAuditLogDto,
  UpdateIntegrationConnectionRequest,
  VaultedCredentialDto,
  VaultHealthStatusDto,
} from '../types/integrations';

export const integrationsApi = {
  // Connections
  listConnections: (params?: { facilityId?: string; clientId?: string }) => {
    const qs = new URLSearchParams();
    if (params?.facilityId) qs.set('facilityId', params.facilityId);
    if (params?.clientId) qs.set('clientId', params.clientId);
    const suffix = qs.toString() ? `?${qs.toString()}` : '';
    return apiClient<IntegrationConnectionDto[]>(`/api/v1/integrations/connections${suffix}`);
  },
  createConnection: (payload: CreateIntegrationConnectionRequest) =>
    apiClient<IntegrationConnectionDto>('/api/v1/integrations/connections', {
      method: 'POST',
      body: JSON.stringify(payload),
    }),
  updateConnection: (id: string, payload: UpdateIntegrationConnectionRequest) =>
    apiClient<IntegrationConnectionDto>(`/api/v1/integrations/connections/${id}`, {
      method: 'PUT',
      body: JSON.stringify(payload),
    }),
  activateConnection: (id: string) =>
    apiClient<IntegrationConnectionDto>(`/api/v1/integrations/connections/${id}/activate`, {
      method: 'POST',
    }),
  suspendConnection: (id: string, reason?: string) =>
    apiClient<IntegrationConnectionDto>(`/api/v1/integrations/connections/${id}/suspend`, {
      method: 'POST',
      body: JSON.stringify({ reason: reason || null }),
    }),
  retireConnection: (id: string, reason?: string) =>
    apiClient<IntegrationConnectionDto>(`/api/v1/integrations/connections/${id}/retire`, {
      method: 'POST',
      body: JSON.stringify({ reason: reason || null }),
    }),

  // Credential Vault
  getVaultStatus: () => apiClient<VaultHealthStatusDto>('/api/v1/integrations/vault/status'),
  checkCredentialsHealth: (connectionId: string) =>
    apiClient<CredentialHealthCheckResultDto[]>(`/api/v1/integrations/connections/${connectionId}/credentials/health`, {
      method: 'POST',
    }),
  listCredentials: (connectionId: string) =>
    apiClient<VaultedCredentialDto[]>(`/api/v1/integrations/connections/${connectionId}/credentials`),
  storeCredential: (connectionId: string, payload: { credentialName: string; plaintextSecret: string; expiresAtUtc?: string | null }) =>
    apiClient<VaultedCredentialDto>(`/api/v1/integrations/connections/${connectionId}/credentials`, {
      method: 'POST',
      body: JSON.stringify(payload),
    }),
  rotateCredential: (
    connectionId: string,
    payload: { credentialName: string; newPlaintextSecret: string; overlapWindowHours: number; reason?: string | null },
  ) =>
    apiClient<VaultedCredentialDto>(`/api/v1/integrations/connections/${connectionId}/credentials/rotate`, {
      method: 'POST',
      body: JSON.stringify(payload),
    }),
  promoteCredential: (connectionId: string, credentialId: string) =>
    apiClient<VaultedCredentialDto>(`/api/v1/integrations/connections/${connectionId}/credentials/${credentialId}/promote`, {
      method: 'POST',
    }),
  revokeCredential: (connectionId: string, credentialId: string, reason?: string) =>
    apiClient<VaultedCredentialDto>(`/api/v1/integrations/connections/${connectionId}/credentials/${credentialId}/revoke`, {
      method: 'POST',
      body: JSON.stringify({ reason: reason || null }),
    }),
  listSecretAuditLogs: (connectionId: string, limit = 50) =>
    apiClient<SecretAccessAuditLogDto[]>(`/api/v1/integrations/connections/${connectionId}/credentials/audit-logs?limit=${limit}`),

  // External Code Mappings
  listMappings: (connectionId: string) =>
    apiClient<ExternalCodeMappingDto[]>(`/api/v1/integrations/connections/${connectionId}/mappings`),
  createMapping: (
    connectionId: string,
    payload: {
      namespace: number;
      internalEntityType: string;
      internalCode: string;
      externalCode: string;
      direction: number;
      notes?: string | null;
    },
  ) =>
    apiClient<ExternalCodeMappingDto>(`/api/v1/integrations/connections/${connectionId}/mappings`, {
      method: 'POST',
      body: JSON.stringify(payload),
    }),
  setMappingStatus: (connectionId: string, mappingId: string, status: number, notes?: string) =>
    apiClient<ExternalCodeMappingDto>(`/api/v1/integrations/connections/${connectionId}/mappings/${mappingId}/status`, {
      method: 'PATCH',
      body: JSON.stringify({ status, notes: notes || null }),
    }),

  // Outbox & DLQ
  listOutboxEvents: (params?: { connectionId?: string; status?: string; limit?: number }) => {
    const qs = new URLSearchParams();
    if (params?.connectionId) qs.set('connectionId', params.connectionId);
    if (params?.status) qs.set('status', params.status);
    if (params?.limit) qs.set('limit', String(params.limit));
    const suffix = qs.toString() ? `?${qs.toString()}` : '';
    return apiClient<IntegrationOutboxEventDto[]>(`/api/v1/integrations/outbox${suffix}`);
  },
  getOutboxMetrics: (connectionId?: string) => {
    const suffix = connectionId ? `?connectionId=${encodeURIComponent(connectionId)}` : '';
    return apiClient<IntegrationOutboxMetricsDto>(`/api/v1/integrations/outbox/metrics${suffix}`);
  },
  getOutboxAuditLogs: (eventId: string) =>
    apiClient<IntegrationOutboxAuditLogDto[]>(`/api/v1/integrations/outbox/${eventId}/audit-logs`),
  processOutboxBatch: (batchSize = 20, connectionId?: string) => {
    const qs = new URLSearchParams({ batchSize: String(batchSize) });
    if (connectionId) qs.set('connectionId', connectionId);
    return apiClient<IntegrationOutboxSweepResult>(`/api/v1/integrations/outbox/process-batch?${qs.toString()}`, {
      method: 'POST',
    });
  },
  cancelOutboxEvent: (eventId: string, reason?: string) =>
    apiClient<IntegrationOutboxEventDto>(`/api/v1/integrations/outbox/${eventId}/cancel`, {
      method: 'POST',
      body: JSON.stringify({ reason: reason || 'Cancelled by operator' }),
    }),
  replayOutboxEvent: (
    eventId: string,
    payload: { replayIdempotencyKey: string; additionalAttempts?: number; reason?: string | null },
  ) =>
    apiClient<IntegrationOutboxEventDto>(`/api/v1/integrations/outbox/${eventId}/replay`, {
      method: 'POST',
      body: JSON.stringify(payload),
    }),

  // MDM-5.2 External Connectors
  getConnectorCatalog: () =>
    apiClient<ExternalConnectorDescriptorDto[]>('/api/v1/integrations/connectors/catalog'),
};
