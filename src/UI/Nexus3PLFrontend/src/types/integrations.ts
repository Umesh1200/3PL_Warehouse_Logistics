export type IntegrationCategory =
  | 'Carrier'
  | 'StatutoryCbms'
  | 'StatutoryVcts'
  | 'StatutoryFx'
  | 'Erp'
  | 'Ecommerce'
  | 'Webhook'
  | 'Storage'
  | 'Custom';

export type IntegrationEnvironment = 'Sandbox' | 'Staging' | 'Production';
export type IntegrationConnectionStatus = 'Draft' | 'Active' | 'Suspended' | 'Retired';
export type IntegrationAuthType =
  | 'ApiKey'
  | 'HmacSharedSecret'
  | 'OAuth2ClientCredentials'
  | 'MutualTls'
  | 'BearerToken'
  | 'BasicAuth'
  | 'None';

export type CredentialVaultProvider =
  | 'LocalEncryptedDev'
  | 'AwsSecretsManager'
  | 'AzureKeyVault'
  | 'HashiCorpVault';

export type CredentialSecretSlot = 'Primary' | 'Secondary';
export type VaultedCredentialStatus = 'Active' | 'RotatingOverlap' | 'Expired' | 'Revoked';

export type ExternalMappingNamespace =
  | 'CarrierService'
  | 'WarehouseCode'
  | 'SkuCode'
  | 'StatusCode'
  | 'TaxCode'
  | 'FacilityCode'
  | 'OrderType'
  | 'Custom';

export type MappingDirection = 'Inbound' | 'Outbound' | 'Bidirectional';
export type ExternalMappingStatus = 'Active' | 'Inactive' | 'Deprecated';

export type IntegrationOutboxStatus =
  | 'Pending'
  | 'Processing'
  | 'Succeeded'
  | 'FailedRetryable'
  | 'DeadLettered'
  | 'Cancelled';

export interface IntegrationConnectionDto {
  id: string;
  connectionCode: string;
  name: string;
  category: IntegrationCategory | number;
  providerCode: string;
  environment: IntegrationEnvironment | number;
  authType: IntegrationAuthType | number;
  countryCode?: string | null;
  facilityId?: string | null;
  clientId?: string | null;
  baseEndpointUrl?: string | null;
  capabilitiesJson?: string | null;
  configurationJson?: string | null;
  timeoutSeconds: number;
  maxRetryAttempts: number;
  baseBackoffSeconds: number;
  status: IntegrationConnectionStatus | number;
  isActive: boolean;
  configRevision: number;
  notes?: string | null;
  createdAt: string;
  updatedAt?: string | null;
}

export interface CreateIntegrationConnectionRequest {
  connectionCode: string;
  name: string;
  category: number;
  providerCode: string;
  environment: number;
  authType: number;
  countryCode?: string | null;
  facilityId?: string | null;
  clientId?: string | null;
  baseEndpointUrl?: string | null;
  timeoutSeconds?: number;
  maxRetryAttempts?: number;
  baseBackoffSeconds?: number;
  notes?: string | null;
}

export interface UpdateIntegrationConnectionRequest {
  name: string;
  providerCode: string;
  authType: number;
  countryCode?: string | null;
  facilityId?: string | null;
  clientId?: string | null;
  baseEndpointUrl?: string | null;
  timeoutSeconds: number;
  maxRetryAttempts: number;
  baseBackoffSeconds: number;
  notes?: string | null;
  expectedConfigRevision?: number | null;
}

export interface VaultHealthStatusDto {
  activeProvider: CredentialVaultProvider | number;
  environmentName: string;
  isProductionCompliant: boolean;
  isExternalKmsConfigured: boolean;
  statusMessage: string;
  isOperationallyAvailable?: boolean;
  supportedProductionProviders?: string[];
}

export interface CredentialHealthCheckResultDto {
  credentialId: string;
  credentialName: string;
  slot: CredentialSecretSlot | number;
  secretVersion: number;
  status: VaultedCredentialStatus | number;
  isBackendSecretAvailable: boolean;
  isExpired: boolean;
  diagnosticCode: string;
}

export interface VaultedCredentialDto {
  id: string;
  integrationConnectionId: string;
  credentialName: string;
  slot: CredentialSecretSlot | number;
  secretVersion: number;
  vaultProvider: CredentialVaultProvider | number;
  opaqueSecretReference: string;
  maskedPreview: string;
  status: VaultedCredentialStatus | number;
  activatedAtUtc: string;
  overlapExpiresAtUtc?: string | null;
  expiresAtUtc?: string | null;
  revokedAtUtc?: string | null;
  revocationReason?: string | null;
  configRevision: number;
}

export interface SecretAccessAuditLogDto {
  id: string;
  vaultedCredentialId?: string | null;
  integrationConnectionId: string;
  clientId?: string | null;
  facilityId?: string | null;
  action: string | number;
  secretVersion?: number | null;
  actorUserId?: string | null;
  actorUserType?: string | null;
  correlationId?: string | null;
  outcome: string;
  details?: string | null;
  occurredAtUtc: string;
}

export interface ExternalCodeMappingDto {
  id: string;
  integrationConnectionId: string;
  namespace: ExternalMappingNamespace | number;
  internalEntityType: string;
  internalCode: string;
  externalCode: string;
  direction: MappingDirection | number;
  effectiveFromUtc: string;
  effectiveToUtc?: string | null;
  status: ExternalMappingStatus | number;
  isActive: boolean;
  configRevision: number;
  notes?: string | null;
}

export interface IntegrationOutboxEventDto {
  id: string;
  integrationConnectionId: string;
  connectionCode?: string | null;
  clientId?: string | null;
  facilityId?: string | null;
  eventKey: string;
  idempotencyKey: string;
  eventType: string;
  payloadVersion: number;
  payloadHashSha256: string;
  status: IntegrationOutboxStatus | number;
  attemptCount: number;
  maxAttempts: number;
  nextAttemptAtUtc: string;
  leaseOwner?: string | null;
  leaseExpiresAtUtc?: string | null;
  lastErrorCode?: string | null;
  lastErrorMessage?: string | null;
  processedAtUtc?: string | null;
  deadLetteredAtUtc?: string | null;
  replayCount: number;
  lastReplayIdempotencyKey?: string | null;
  configRevision: number;
  createdAt: string;
}

export interface IntegrationOutboxAuditLogDto {
  id: string;
  outboxEventId: string;
  integrationConnectionId: string;
  action: string | number;
  attemptNumber: number;
  actorUserId?: string | null;
  workerId?: string | null;
  errorCode?: string | null;
  details?: string | null;
  occurredAtUtc: string;
}

export interface IntegrationOutboxMetricsDto {
  pendingCount: number;
  processingCount: number;
  failedRetryableCount: number;
  deadLetteredCount: number;
  succeededCount: number;
  cancelledCount: number;
  oldestPendingLagSeconds: number;
  totalRetriesObserved: number;
}

export interface IntegrationOutboxSweepResult {
  claimedCount: number;
  succeededCount: number;
  retryScheduledCount: number;
  deadLetteredCount: number;
  leasesRecoveredCount: number;
  staleLeaseRejectedCount?: number;
}

export interface ExternalConnectorDescriptorDto {
  category: IntegrationCategory | number;
  providerCode: string;
  displayName: string;
  gateCode: string;
  isLiveProductionGateEnabled: boolean;
  supportsOutboundDispatch: boolean;
  supportsInboundPolling: boolean;
  safeguardSummary: string;
}
