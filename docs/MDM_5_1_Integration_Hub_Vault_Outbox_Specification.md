# MDM-5.1 — Integration Hub Core, KMS Credential Vault (`D4`) & Outbox/DLQ Specification

- **Stage:** `MDM-5.1` (Integration Hub Core, KMS Credential Vault & DLQ)
- **Baseline:** `6cb4d07db6d6375a1cbb29f1b4f82aa3b4468d35` (`MDM-4.2` accepted)
- **Out of Scope / Gated:** `MDM-5.2` (live IRD CBMS, DRI VCTS, NRB FX polling, commercial courier APIs), `MDM-6`, `TD-01`, and `Phase 8` cloud KMS provisioning.

---

## 1. Repository Discovery & Gap Analysis

| Existing Component | Location | Reusable Pattern / Finding | MDM-5.1 Reconciliation |
|---|---|---|---|
| `ConfigurationInvalidationEvent` & `ConfigurationInvalidationProcessor` | `Infrastructure/BackgroundJobs/ConfigurationInvalidationDispatcher.cs` | PostgreSQL `FOR UPDATE SKIP LOCKED`, `PeriodicTimer` `BackgroundService`, exponential backoff, diagnostics | Reuse the `FOR UPDATE SKIP LOCKED` + `PeriodicTimer` worker pattern in a dedicated `IntegrationOutboxProcessor` / `IntegrationOutboxWorker` without coupling to configuration-cache invalidation lifecycles. |
| `CbmsQueueService` & `CbmsStatutoryQueueEntry` | `Infrastructure/Services/Billing/CbmsQueueService.cs` | Canonical JSON + SHA-256 `PayloadHashSha256`, append-only audit log, pre-connector state honesty | Reuse SHA-256 payload integrity verification and immutable audit logging for `IntegrationOutboxEvent`. Keep CBMS queue strictly pre-connector (`MDM-5.2`). |
| `ObjectStorageOptions` & `PrivateObjectStorageService` | `Infrastructure/Services/Storage/ObjectStorageOptions.cs` | `AddOptions().Validate<IServiceProvider>(...).ValidateOnStart()` fail-closed in non-Development | Reuse startup fail-closed validation for `CredentialVaultOptions`. Document vault migration path (`ObjectStorage:SigningSecretKey` -> `VaultedCredential` reference in Phase 8). |
| `CarrierWebhookOptions` & `CarrierWebhookHmacAuthAttribute` | `Infrastructure/Configuration/CarrierWebhookOptions.cs` | `PrimarySecret` / `SecondarySecret` + `SecondarySecretExpiresAtUtc` dual-secret overlap | Generalize into `VaultedCredential` (`Primary` / `Secondary` slots + `OverlapExpiresAtUtc`) backed by `ICredentialVaultService`, and support optional vault-backed resolution while preserving existing config fallback. |
| `CarrierAdapterFactory` | `Infrastructure/Services/Shipping/CarrierAdapterFactory.cs` | Explicit `EXTERNAL_CARRIER_CONNECTOR_DEFERRED` gate for `ExternalConnector` | Preserve `MDM-5.2` gate untouched; never fabricate live courier calls. |
| `FleetDispatchAuthorization` | `Application/Common/Security/FleetDispatchAuthorization.cs` | DB-authoritative `User`, `ClientFacilityAccess`, `AssignedFacilityId`, header consistency | Implement `IntegrationHubAuthorization` reusing identical DB-authoritative checks plus strict Client-channel isolation (`Client` users never access `Carrier` or `Statutory*` connections/keys). |
| `Modal` & `ConfirmActionModal` | `Frontend/src/components/common/Modal.tsx`, `components/billing/BillingShared.tsx` | Accessible focus-trapped dialog & context-bound confirmation modal | Reuse both directly in `IntegrationHubAdminPage.tsx` for credential rotation, revocation, lifecycle changes, and DLQ replay. |

---

## 2. MDM-5.1A — Integration Connection Master (`IntegrationConnection`)

- **Table:** `integration_connections` (`id`)
- **Fields:**
  - `ConnectionCode` (immutable uppercase identifier, max 60), `Name` (max 150)
  - `Category` (`IntegrationCategory`: `Carrier`, `StatutoryCbms`, `StatutoryVcts`, `StatutoryFx`, `Erp`, `Ecommerce`, `Webhook`, `Storage`, `Custom`)
  - `ProviderCode` (provider classification string, max 60 — no hardcoded vendor classes in core)
  - `Environment` (`IntegrationEnvironment`: `Sandbox`, `Staging`, `Production`)
  - `AuthType` (`IntegrationAuthType`: `ApiKey`, `HmacSharedSecret`, `OAuth2ClientCredentials`, `MutualTls`, `BearerToken`, `BasicAuth`, `None`)
  - Scope: `CountryCode` (nullable ISO-2), `FacilityId` (nullable FK), `ClientId` (nullable FK)
  - `BaseEndpointUrl` (nullable, validated URI), `CapabilitiesJson` (JSONB metadata), `ConfigurationJson` (non-secret JSONB config)
  - `TimeoutSeconds` (default 30), `MaxRetryAttempts` (default 5), `BaseBackoffSeconds` (default 30)
  - `Status` (`IntegrationConnectionStatus`: `Draft`, `Active`, `Suspended`, `Retired`), `IsActive`, `ConfigRevision` (concurrency token), `Notes`
- **Uniqueness (`NULLS NOT DISTINCT`):** `(ConnectionCode, Environment, FacilityId, ClientId)` where `!IsDeleted`.
- **Lifecycle:** `Draft -> Active <-> Suspended -> Retired` (retired is terminal).
- **Effective Resolution:** Deterministic specificity scoring (`Client` +8, `Facility` +4, `Country` +2, `Global` +0) for `(Category, ProviderCode?, Environment, CountryCode?, FacilityId?, ClientId?)`. Rejects ambiguity (`INTEGRATION_CONNECTION_AMBIGUOUS`) when multiple active connections tie at the highest specificity tier.
- **Isolation:** `UserType.Client` callers may only access connections matching their own `ClientId` in non-platform categories (`Erp`, `Ecommerce`, `Webhook`, `Custom`) — never `Carrier`, `StatutoryCbms`, `StatutoryVcts`, `StatutoryFx`, or `Storage`.

---

## 3. MDM-5.1B — Credential Vault & Secret Lifecycle (`D4`)

- **Abstraction:** `ICredentialVaultService` + `ISecretVaultBackend`
- **Providers (`CredentialVaultProvider`):**
  - `AwsSecretsManager` (Production KMS/Secrets Manager adapter)
  - `AzureKeyVault` (Production KMS/Secrets Manager adapter)
  - `HashiCorpVault` (Production KMS/Secrets Manager adapter)
  - `LocalEncryptedDev` (Development-only AES-256-GCM envelope encryption adapter — **strictly prohibited in Production/Staging**; startup validation fails closed when non-Development environment lacks an approved KMS provider + configured vault endpoint/key URI)
- **Entities:**
  - `VaultedCredential` (`vaulted_credentials`): `IntegrationConnectionId`, `CredentialName`, `SecretSlot` (`Primary`, `Secondary`), `SecretVersion` (int), `VaultProvider`, `OpaqueSecretReference` (vault ARN/URI/handle — never plaintext), `MaskedPreview` (e.g., `****1234`), `Status` (`Active`, `RotatingOverlap`, `Expired`, `Revoked`), `ActivatedAtUtc`, `OverlapExpiresAtUtc`, `ExpiresAtUtc`, `RevokedAtUtc`, `RevocationReason`, `ConfigRevision` (concurrency token).
  - `SecretAccessAuditLog` (`secret_access_audit_logs`, immutable/append-only): `VaultedCredentialId`, `IntegrationConnectionId`, `ClientId`, `FacilityId`, `Action` (`Created`, `Read`, `Rotated`, `Promoted`, `Revoked`, `VerificationSucceeded`, `VerificationFailed`, `AccessDenied`), `SecretVersion`, `ActorUserId`, `ActorUserType`, `CorrelationId`, `Outcome`, `Details` (redacted — zero secret material), `OccurredAtUtc`.
- **Zero-Downtime Rotation:**
  - `RotateCredentialAsync` acquires transactional lock on `IntegrationConnection`, demotes existing `Primary` to `Secondary` with `Status = RotatingOverlap` and `OverlapExpiresAtUtc = now + overlapHours`, stores new secret version in vault backend as `Primary` (`SecretVersion = max + 1`), and writes `SecretAccessAuditLog`.
  - During overlap window, `VerifySecretAsync` / `ResolveActiveSecretsAsync` accepts both `Primary` and non-expired `Secondary`.
  - `RevokeCredentialAsync` immediately revokes a specific version/slot (`Status = Revoked`, `RevokedAtUtc = now`) and logs to `SecretAccessAuditLog`.
- **Zero Secret Leakage:** No GET endpoint, DTO, exception, audit row, or Serilog log ever emits plaintext secret values.
- **Disaster Recovery & Key Recovery Procedure:**
  1. Production KMS/Secrets Manager keys (`AwsSecretsManager` / `AzureKeyVault` / `HashiCorpVault`) use multi-region KMS replica keys and soft-delete recovery windows (minimum 30 days) managed via Phase 8 IaC.
  2. PostgreSQL backups contain only `OpaqueSecretReference` + `MaskedPreview`, never raw secret ciphertext.
  3. On DR failover, restore PostgreSQL, verify KMS replica key availability in target region, run `POST /api/v1/integrations/connections/{id}/credentials/health` (metadata-only verification), and rotate any compromised slots using dual-secret overlap.

---

## 4. MDM-5.1C — External Code Mapping (`ExternalCodeMapping`)

- **Table:** `external_code_mappings` (`id`)
- **Fields:** `IntegrationConnectionId` (FK), `Namespace` (`ExternalMappingNamespace`: `CarrierService`, `WarehouseCode`, `SkuCode`, `StatusCode`, `TaxCode`, `FacilityCode`, `OrderType`, `Custom`), `InternalEntityType`, `InternalCode`, `ExternalCode`, `Direction` (`MappingDirection`: `Inbound`, `Outbound`, `Bidirectional`), `EffectiveFromUtc`, `EffectiveToUtc`, `Status` (`Active`, `Inactive`, `Deprecated`), `IsActive`, `ConfigRevision`, `Notes`.
- **Integrity & Anti-Ambiguity:**
  - Rejects cross-tenant and cross-connection references.
  - Enforces uniqueness of active overlapping mappings per `(IntegrationConnectionId, Namespace, InternalCode, Direction)` for outbound and `(IntegrationConnectionId, Namespace, ExternalCode, Direction)` for inbound, rejecting ambiguous active mappings (`EXTERNAL_MAPPING_AMBIGUOUS`).

---

## 5. MDM-5.1D — Integration Outbox, Retry & DLQ

- **Entities:**
  - `IntegrationOutboxEvent` (`integration_outbox_events`): `IntegrationConnectionId`, `ClientId`, `FacilityId`, `EventKey`, `IdempotencyKey`, `EventType`, `PayloadVersion`, `PayloadJson`, `PayloadHashSha256`, `Status` (`Pending`, `Processing`, `Succeeded`, `FailedRetryable`, `DeadLettered`, `Cancelled`), `AttemptCount`, `MaxAttempts`, `NextAttemptAtUtc`, `LeaseOwner`, `LeaseExpiresAtUtc`, `LastErrorCode`, `LastErrorMessage` (redacted), `ProcessedAtUtc`, `DeadLetteredAtUtc`, `ReplayCount`, `LastReplayIdempotencyKey`, `ConfigRevision`.
  - `IntegrationOutboxAuditLog` (`integration_outbox_audit_logs`, immutable): `OutboxEventId`, `IntegrationConnectionId`, `Action` (`Enqueued`, `Claimed`, `Succeeded`, `FailedRetryable`, `DeadLettered`, `LeaseRecovered`, `Replayed`, `Cancelled`, `IntegrityMismatch`), `AttemptNumber`, `ActorUserId`, `WorkerId`, `ErrorCode`, `Details` (redacted), `OccurredAtUtc`.
- **Concurrency & Reliability Guarantees:**
  - Atomic persistence with caller's relational transaction when active.
  - Worker claiming uses PostgreSQL `FOR UPDATE SKIP LOCKED` selecting eligible `Pending`/`FailedRetryable` rows (`next_attempt_at_utc <= now`) or abandoned `Processing` rows (`lease_expires_at_utc <= now`), setting `Status = Processing`, `LeaseOwner`, and `LeaseExpiresAtUtc`.
  - Verifies SHA-256 hash of `PayloadJson` against `PayloadHashSha256` before dispatch; corrupted payloads transition immediately to `DeadLettered` (`PAYLOAD_INTEGRITY_MISMATCH`).
  - Transient failures increment `AttemptCount`, compute bounded exponential backoff (`BaseBackoffSeconds * 2^(AttemptCount - 1)` capped at 1 hour), and transition to `DeadLettered` once `AttemptCount >= MaxAttempts`. Permanent failures transition directly to `DeadLettered`.
  - Delivery semantics: **at-least-once** with stable `IdempotencyKey` propagated to downstream adapters (never claiming false exactly-once external delivery).
  - Manual DLQ replay requires `Permissions.Integrations.OutboxReplay`, enforces scope authorization, locks the outbox row (`FOR UPDATE`), checks `ReplayIdempotencyKey` to prevent duplicate concurrent replays, resets status to `Pending` with bounded retry budget, and records immutable audit trail.

---

## 6. MDM-5.1E — APIs, RBAC & Administration Frontend

- **Permissions (`Permissions.Integrations`):** `integrations:view`, `integrations:manage`, `integrations:credentials:view`, `integrations:credentials:manage`, `integrations:credentials:rotate`, `integrations:outbox:view`, `integrations:outbox:replay`.
- **Controllers:**
  - `IntegrationConnectionsController` (`/api/v1/integrations/connections`)
  - `IntegrationCredentialsController` (`/api/v1/integrations/connections/{connectionId}/credentials`, `/api/v1/integrations/vault/status`)
  - `ExternalCodeMappingsController` (`/api/v1/integrations/connections/{connectionId}/mappings`)
  - `IntegrationOutboxController` (`/api/v1/integrations/outbox`)
- **Frontend:** `/app/admin/integrations` (`IntegrationHubAdminPage.tsx`), added to `Sidebar.tsx` (`GLOBAL & PLATFORM`) and `App.tsx`, with 4 tabs (`Connections`, `Credential Vault`, `Code Mappings`, `Outbox & DLQ`), accessible `ConfirmActionModal` for security-sensitive mutations (rotate, revoke, retire, DLQ replay), scope selectors, duplicate-submit guards, and responsive layouts.
