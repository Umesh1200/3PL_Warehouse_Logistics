# MDM-5.1 — Integration Hub Core, KMS Credential Vault (`D4`) & Outbox/DLQ Implementation Report

- **Branch:** `feature/phase-7-enterprise-frontend`
- **Accepted Starting Baseline (`MDM-4.2`):** `6cb4d07db6d6375a1cbb29f1b4f82aa3b4468d35`
- **Verified Implementation Commit SHA:** `f2e29291f30805ae967e8d06687d51d434854117`
- **CI Verification Run:** [Run `48076777411`](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/48076777411) — **Success** (`.NET Unit & Security Regression Tests`, `rollback-retry` `PG-1`–`PG-131`, and `MDM-2.6 Live Backend Playwright E2E`)
- **Preserved `main` & `origin/main`:** `a198f02090194ce4d59dec2941c89d519757f4b4`
- **Additive Migration:** `20261208130814_MDM5_1_IntegrationHubVaultAndOutbox`

---

## 1. Architecture Overview

```mermaid
flowchart LR
  UI["IntegrationHubAdminPage (/app/admin/integrations)"] --> API["WebApi Controllers (IntegrationHubAuthorization)"]
  API --> HUB["IntegrationHubService (Connections, Mappings, Outbox)"]
  API --> VAULT["CredentialVaultService (D4)"]
  VAULT --> KMS["ISecretVaultBackend (Prod: AWS/Azure/HashiCorp | Dev: AES-256-GCM)"]
  VAULT --> PG[(PostgreSQL 16)]
  HUB --> PG
  WORKER["IntegrationOutboxWorker (PeriodicTimer + FOR UPDATE SKIP LOCKED)"] --> HUB
  HUB --> DISP["IIntegrationEventDispatcher (SandboxIntegrationEventDispatcher)"]
```

---

## 2. Entity Relationship Diagram

```mermaid
erDiagram
  INTEGRATION_CONNECTION ||--o{ VAULTED_CREDENTIAL : "secures via D4 vault"
  INTEGRATION_CONNECTION ||--o{ SECRET_ACCESS_AUDIT_LOG : "audits"
  VAULTED_CREDENTIAL ||--o{ SECRET_ACCESS_AUDIT_LOG : "tracks access/rotation"
  INTEGRATION_CONNECTION ||--o{ EXTERNAL_CODE_MAPPING : "maps codes"
  INTEGRATION_CONNECTION ||--o{ INTEGRATION_OUTBOX_EVENT : "enqueues events"
  INTEGRATION_OUTBOX_EVENT ||--o{ INTEGRATION_OUTBOX_AUDIT_LOG : "records processing/replay"
```

---

## 3. Credential Lifecycle & Zero-Downtime Rotation (`D4`)

```mermaid
stateDiagram-v2
  [*] --> Active_Primary: StoreCredentialAsync (v1)
  Active_Primary --> RotatingOverlap_Secondary: RotateCredentialAsync (v2 -> Primary, v1 -> Secondary)
  RotatingOverlap_Secondary --> Active_Primary: PromoteSecondaryToPrimaryAsync
  RotatingOverlap_Secondary --> Expired: OverlapExpiresAtUtc reached
  Active_Primary --> Revoked: RevokeCredentialAsync (immediate backend revoke)
  RotatingOverlap_Secondary --> Revoked: RevokeCredentialAsync
```

- **Fail-Closed Production Guard:** `CredentialVaultOptions.ValidateForEnvironment(isDevelopment: false)` rejects `LocalEncryptedDev` and requires an approved external KMS provider (`AwsSecretsManager`, `AzureKeyVault`, or `HashiCorpVault`) with a valid HTTPS `ExternalVaultEndpoint` and `KmsKeyIdentifier`. `LocalEncryptedCredentialVaultBackend` throws `InvalidOperationException` outside Development.
- **Zero Plaintext Leakage:** `VaultedCredentialDto` and `SecretAccessAuditLogDto` expose only `OpaqueSecretReference` and `MaskedPreview` (`****last4`). `VerifySecretAsync` uses `CryptographicOperations.FixedTimeEquals`.
- **Reconciliation Path:** `ObjectStorageOptions` and `CarrierWebhookOptions` remain intact and documented for Phase 8 production KMS cutover without disrupting existing operational functionality.

---

## 4. Outbox Processing & DLQ Replay Sequence

```mermaid
sequenceDiagram
  participant Caller as Business Tx / Operator
  participant DB as PostgreSQL 16
  participant Worker as IntegrationOutboxWorker
  participant Disp as SandboxIntegrationEventDispatcher

  Caller->>DB: EnqueueOutboxEventAsync (atomic with caller tx, SHA-256 hash)
  Worker->>DB: SELECT ... FOR UPDATE SKIP LOCKED (claim Pending/FailedRetryable/Expired Lease)
  Worker->>DB: Verify SHA-256 PayloadHashSha256 & Tenant Scope
  Worker->>Disp: DispatchAsync(connection, event)
  alt Succeeded
    Worker->>DB: MarkSucceeded + Audit(Succeeded)
  else Transient Failure
    Worker->>DB: Exponential Backoff (FailedRetryable) or DeadLettered on MaxAttempts
  else Permanent / Integrity / MDM-5.2 Gate
    Worker->>DB: MarkDeadLettered + Redacted Error + Audit
  end
  Caller->>DB: ReplayOutboxEventAsync (FOR UPDATE + ReplayIdempotencyKey -> Pending)
```

---

## 5. Authorization Matrix (`IntegrationHubAuthorization`)

| User Type | Platform Categories (`Carrier`, `StatutoryCbms`, `StatutoryVcts`, `StatutoryFx`, `Storage`) | Client Channels (`Erp`, `Ecommerce`, `Webhook`, `Custom`) | Credentials & Rotation | Outbox & DLQ Replay |
|---|---|---|---|---|
| **SuperAdmin (Staff)** | Full Read/Write across all scopes | Full Read/Write across all scopes | Full Read/Store/Rotate/Revoke | Full View/Sweep/Replay/Cancel |
| **Facility Staff** (with `integrations:*` permissions) | Read own facility/global; Write strictly confined to `AssignedFacilityId` + active `ClientFacilityAccess` | Read/Write confined to `AssignedFacilityId` + active `ClientFacilityAccess`; forged headers rejected (`403`) | Scoped to authorized connections; requires `credentials:manage` / `credentials:rotate` | Scoped to authorized connections; replay requires `integrations:outbox:replay` |
| **Client** (with `integrations:*` permissions) | **Strictly Denied (`403 Forbidden`)** — never accesses platform/carrier/statutory keys | Confined strictly to own `ClientId` + authorized facilities; cross-tenant `403` | Own `ClientId` non-platform channels only | Own `ClientId` non-platform channels only; manual batch sweep Staff-only |
| **Driver** | **Strictly Denied (`403 Forbidden`)** | **Strictly Denied (`403 Forbidden`)** | **Strictly Denied (`403 Forbidden`)** | **Strictly Denied (`403 Forbidden`)** |

---

## 6. API Inventory

- **`IntegrationConnectionsController` (`/api/v1/integrations/connections`):** `GET /`, `GET /{id}`, `POST /`, `PUT /{id}`, `POST /{id}/activate`, `POST /{id}/suspend`, `POST /{id}/retire`, `GET /resolve`.
- **`IntegrationCredentialsController` (`/api/v1/integrations`):** `GET /vault/status`, `GET /connections/{id}/credentials`, `POST /connections/{id}/credentials`, `POST /connections/{id}/credentials/rotate`, `POST /connections/{id}/credentials/{credId}/promote`, `POST /connections/{id}/credentials/{credId}/revoke`, `GET /connections/{id}/credentials/audit-logs`.
- **`ExternalCodeMappingsController` (`/api/v1/integrations/connections/{id}/mappings`):** `GET /`, `POST /`, `PUT /{mappingId}`, `PATCH /{mappingId}/status`, `GET /resolve-external`, `GET /resolve-internal`.
- **`IntegrationOutboxController` (`/api/v1/integrations/outbox`):** `GET /`, `GET /metrics`, `GET /{id}`, `GET /{id}/audit-logs`, `POST /enqueue`, `POST /process-batch`, `POST /{id}/replay`, `POST /{id}/cancel`.

---

## 7. Concurrency Guarantees, Limitations & Deferred Items

- **Concurrency Guarantees:**
  - `ExecuteWithIntegrationConnectionLockAsync` (`pg_advisory_xact_lock` + `FOR UPDATE`) serializes concurrent credential rotations and connection/mapping mutations.
  - `ProcessPendingBatchAsync` uses PostgreSQL `FOR UPDATE SKIP LOCKED` for multi-worker event claiming with lease expiration recovery and `ExecuteWithOutboxEventLockAsync` for concurrent idempotent DLQ replay.
  - Delivery guarantee is explicitly **at-least-once** with stable `IdempotencyKey` propagation (never claiming false exactly-once external delivery).
- **Explicitly Deferred (Out of Scope for MDM-5.1):**
  - `MDM-5.2`: Live IRD CBMS submission, DRI VCTS submission, NRB FX polling, commercial courier API connectors (gated on D2/D5 approvals; `SandboxIntegrationEventDispatcher` enforces `MDM_5_2_CONNECTOR_GATED` on Production statutory connections).
  - `Phase 8`: Live cloud AWS Secrets Manager / Azure Key Vault / HashiCorp Vault IAM provisioning and cutover for `ObjectStorageOptions` and `CarrierWebhookOptions`.

---

## 8. Verification Evidence

| Check | Scope | Result |
|---|---|---|
| `.NET Unit & Security Regression Tests` | `1,580` tests including `Mdm51IntegrationHubVaultAndOutboxTests` (Production fail-closed vault, overlap rotation, audit trail, tenant/staff/client/driver isolation, precedence/ambiguity, DLQ replay, secret redaction, MDM-5.2 gate) | **1,580 / 1,580 passed** (local & CI Run `48076777411`) |
| `Phase73PostgresCheck` (`PG-1`–`PG-131`) | PostgreSQL 16 migrations + `PG-131` (concurrent credential rotation across independent DbContexts, rollback atomicity, `FOR UPDATE SKIP LOCKED` multi-worker claiming, abandoned lease recovery, retry exhaustion + concurrent idempotent DLQ replay, SHA-256 payload tampering) | **Passed** (CI Run `48076777411`) |
| Frontend Production Build & Vitest | `tsc --noEmit && vite build` + `npx vitest run --maxWorkers=1` (18 files including `integration-hub.test.tsx`) | **139 / 139 passed** |
| Live Backend Playwright E2E | All 11 live E2E scenarios including `mdm51-live-integrations.spec.ts` Tests 1–3 (connection lifecycle, vaulted secret masked preview + overlap rotation, code mapping, failed event -> DLQ -> confirmed replay -> Succeeded, 375px responsive, Client & Driver 403 boundaries) | **Passed** (CI Run `48076777411`) |
