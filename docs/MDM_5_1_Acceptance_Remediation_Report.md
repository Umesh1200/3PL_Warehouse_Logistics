# MDM-5.1 — Consolidated Independent Acceptance Remediation Report (R01–R05)

- **Repository:** `Umesh1200/3PL_Warehouse_Logistics`
- **Branch:** `feature/phase-7-enterprise-frontend`
- **Remediation Starting Baseline:** `f724af31a30ae9603385584c75c836c3ebc5bf21`
- **CI-Verified Implementation SHA:** `ccba9d0e9c4a4b6b00be49436c40d872db6740a8`
- **Verified CI Run:** [Run `48095600885`](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/48095600885) — **Success (3/3 required jobs passed)**
- **Additive Remediation Migration:** `20261208144742_MDM5_1_R01_R05_VaultLeaseAndReplayLedger`
- **Preserved `main` & `origin/main`:** `a198f02090194ce4d59dec2941c89d519757f4b4`
- **Preserved User-Owned Untracked Artifacts:** `docs/Phase6_7_8_Discovery.md`, `mapnav/`

---

## 1. Consolidated Findings (R01–R05) & Exact Corrections

| Finding | Priority | Root Cause Identified | Exact Remediation Implemented |
|---|---|---|---|
| **MDM51-R01** | P0 | `ExternalKmsCredentialVaultBackend` threw `EXTERNAL_KMS_PROVISIONING_REQUIRED` on all operations while reporting `IsProductionCompliant = true`; `ValidateOnStart()` was skipped when `CredentialVault` section was omitted; unimplemented providers were accepted. | Replaced stub with functional `HashiCorpVaultCredentialVaultBackend` (KV v2 HTTPS REST transport with Kubernetes SA / AppRole / `TokenEnvVar` auth chain, versioned write/read/destroy, `/v1/sys/health` probe). Rejected undefined enum values and unimplemented `AwsSecretsManager` / `AzureKeyVault` truthfully. Registered **unconditional** `ValidateOnStart()` in `DependencyInjection.cs`. Updated `VaultHealthStatusDto` with truthful `IsOperationallyAvailable` and `SupportedProductionProviders`. |
| **MDM51-R02** | P0 | Unscoped `POST /outbox/process-batch` allowed facility Staff to sweep foreign tenants; `GET /outbox/metrics` omitted authorized connection filtering; `X-Client-Id` was unchecked; foreign query params were silently overwritten; pre-lock auth wasn't revalidated inside transactional locks; connection scope could be mutated with dependent history. | Restricted unscoped `process-batch` strictly to SuperAdmin Staff and enforced connection-scoped `IntegrationExecutionScope` for facility Staff. Applied SQL-level `allowedConnectionIds` predicates to `GetOutboxEventsAsync` (before `Take`) and `GetOutboxMetricsAsync`. Added `RequestedClientId` (`X-Client-Id`) validation + `X-Tenant-Id`/`X-Client-Id`/`X-Facility-Id` consistency checks and `403` on foreign query params. Added `RevalidateConnectionAccessInLockAsync` inside mutation locks, exact nullable `ClientId`/`FacilityId` validation, active `ClientFacilityAccess` scope checks, and `CONNECTION_SCOPE_LOCKED_BY_HISTORY` protection. |
| **MDM51-R03** | P0 | Zero-overlap rotation revoked the live secret before storing the replacement or committing DB; DB rollback left orphaned external secrets; local dev vault was process-static in-memory; missing backend secrets were silently skipped; audit logs lacked EF Core immutability guard; secret redaction relied on narrow regex. | Implemented two-phase staged secret creation (`StoreSecretAsync` before mutating existing credentials), in-transaction slot flush before inserting new Primary (backed by PostgreSQL partial unique indexes for single active Primary and single RotatingOverlap Secondary), DB-rollback compensation (`RevokeSecretAsync(stagedRef)`), and post-commit cleanup of superseded secrets. Added durable AES-256-GCM file-backed dev vault (plus explicit `UseEphemeralTestStore` for isolated tests), `POST /connections/{id}/credentials/health`, `VAULT_SECRET_UNAVAILABLE` failure auditing, EF Core `EnforceJournalImmutability()` on `SecretAccessAuditLog` / `IntegrationOutboxAuditLog` / `IntegrationOutboxReplayLedger`, and structured `IntegrationSecretRedactor` (JSON key/value inspection, SSRF/endpoint checks, Bearer/Basic/JWT/known-secret redaction). |
| **MDM51-R04** | P0 | `SandboxIntegrationEventDispatcher` only gated `Statutory*` categories in Production (allowing Production `Carrier`/`Erp`/`Webhook` events to succeed); external dispatch executed inside the DB transaction/lock; abandoned lease recovery incremented `AttemptCount` past `MaxAttempts`; no fencing token prevented stale workers from overwriting newer claims. | Gated **every** `IntegrationEnvironment.Production` category with `MDM_5_2_CONNECTOR_GATED` and tagged sandbox outcomes `IsSimulated = true`, `OutcomeMode = "Simulated"`. Refactored `ProcessPendingBatchAsync` into 3 phases: (1) short `FOR UPDATE SKIP LOCKED` claim with unique `LeaseFencingToken` (`Guid`) and bounded retry-budget check (`LEASE_ABANDONED_MAX_ATTEMPTS_EXCEEDED`), (2) external dispatch **outside** DB locks, (3) fenced post-lock completion rejecting expired/superseded `LeaseFencingToken` (`StaleLeaseRejected`) and guarding mid-flight connection retirement/suspension. Fixed `IntegrationOutboxWorker` `_workerId` GUID truncation and redacted exception logging. |
| **MDM51-R05** | P1 | `EnqueueOutboxEventAsync` performed unlocked duplicate checks without comparing event type/version/payload hash; historical replay keys could be reused on later DLQ cycles; `IntegrationHubAdminPage` silently injected `activeFacility.id` when editing Global connections, exposed platform categories to Client users, and omitted confirmation for `Promote`. | Serialized `EnqueueOutboxEventAsync` under connection lock, validated JSON syntax, required `Active` connection, and bound idempotency key to `(EventType, PayloadVersion, PayloadHashSha256)` (`IDEMPOTENCY_KEY_CONFLICT`). Added append-only `IntegrationOutboxReplayLedger` (`uq_integration_outbox_replay_ledger_event_key`) rejecting historical replay key reuse (`HISTORICAL_REPLAY_KEY_REUSED`). Hardened `IntegrationHubAdminPage` (`PermissionGuard`, Client category pruning, Global edit scope preservation, `ConfirmActionModal` on `Promote`, Retired connection action disablement, scoped `process-batch`, enum label maps, `Processing`/`Cancelled` filters). |

---

## 2. Implemented Production Vault Provider & Transport (`MDM51-R01`)

- **Supported Production Provider:** **`HashiCorpVault`** (`HashiCorpVaultCredentialVaultBackend` in `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Integrations/CredentialVaultBackends.cs`).
- **Transport Protocol:** Native .NET 10 `HttpClient` (`SocketsHttpHandler` with `PooledConnectionLifetime = 2m`) speaking the **HashiCorp Vault KV v2 HTTPS REST API**:
  - **Authentication Chain (zero inline secrets in `appsettings.json`):**
    1. `KubernetesServiceAccount` (default): reads projected SA JWT from `KubernetesTokenPath` -> `POST /v1/auth/{mount}/login` -> caches `client_token` with lease TTL refresh.
    2. `AppRole`: reads `AppRoleRoleId` + secret ID from `AppRoleSecretIdEnvVar` -> `POST /v1/auth/{mount}/login`.
    3. `TokenEnvVar`: reads token from `VaultTokenEnvVar` (`VAULT_TOKEN`).
  - **Operations:**
    - **Store:** `POST /v1/{mount}/data/{path}` -> returns version-specific opaque reference `hcv://{mount}/{path}#v{version}`.
    - **Version-Specific Retrieve:** `GET /v1/{mount}/data/{path}?version={version}` -> returns `null` if `404`, `destroyed == true`, or `deletion_time` is non-empty.
    - **Revoke / Destroy:** `POST /v1/{mount}/destroy/{path}` with `{"versions":[version]}`.
    - **Health Probe:** `GET /v1/sys/health` (HTTP `200`/`429` = reachable & unsealed; other codes / transport errors = unavailable).
- **Honest Provider Boundaries:** `AwsSecretsManager` and `AzureKeyVault` are explicitly deferred to Phase 8 and rejected by `CredentialVaultOptions.ValidateForEnvironment` rather than falsely claiming compliance. Undefined enum values are rejected in all environments.
- **Reconciliation of `ObjectStorageOptions` & `CarrierWebhookOptions`:** Both options remain intact and operational in MDM-5.1. In Phase 8 deployment, their signing/webhook keys (`ObjectStorage:SigningSecretKey`, `CarrierWebhook:*`) can be migrated directly onto `HashiCorpVaultCredentialVaultBackend` via named Vault KV v2 paths (`platform/object-storage/signing-key`, `platform/carrier-webhooks/{carrier}`) using the exact same `ISecretVaultBackend` contract and zero-downtime overlap rotation lifecycle.

---

## 3. Credential Lifecycle & Failure Recovery Sequence (`MDM51-R03`)

```mermaid
sequenceDiagram
  participant Caller as Authorized Operator
  participant Svc as CredentialVaultService
  participant PG as PostgreSQL 16 (Connection Lock)
  participant Vault as HashiCorp Vault KV v2

  Caller->>Svc: RotateCredentialAsync(connId, newSecret, overlapHours)
  Svc->>PG: Acquire ExecuteWithIntegrationConnectionLockAsync(connId)
  Svc->>PG: RevalidateCallerInLockAsync + Load Connection (Reject Retired)
  Svc->>Vault: Stage replacement secret (POST /v1/{mount}/data/{path})
  alt Vault Write Fails
    Vault-->>Svc: VAULT_WRITE_FAILED
    Svc-->>Caller: Error (Previous Primary untouched and still live)
  else Vault Write Succeeds (stagedRef = hcv://...#vN)
    Svc->>PG: Flush prior Secondary expiration + Demote Primary (SaveChanges #1)
    Svc->>PG: Insert new Primary (stagedRef) + SecretAccessAuditLog (SaveChanges #2)
    alt DB Commit Fails / Rollback
      PG-->>Svc: Exception / Rollback
      Svc->>Vault: Compensate: RevokeSecretAsync(stagedRef)
      Svc-->>Caller: Error (No orphan secret; previous Primary intact)
    else DB Commit Succeeds
      PG-->>Svc: Committed
      Svc->>Vault: Post-commit destroy superseded old secret refs
      Svc-->>Caller: VaultedCredentialDto (MaskedPreview only)
    end
  end
```

---

## 4. Authorization & Execution-Scope Matrix (`MDM51-R02`)

| Identity | Connections & Resolution | Credentials & Vault Status | Outbox List & Metrics | Manual `process-batch` | Post-Lock Revalidation |
|---|---|---|---|---|---|
| **SuperAdmin (Staff)** | Full Read/Write across all scopes | Full Read/Write/Rotate/Revoke + Vault Status | Full visibility (SQL-filtered by optional query) | Unscoped `TrustedSystemWorker` OR scoped `connectionId` | Re-verified in DB lock |
| **Facility Staff** (with `integrations:*` + `AssignedFacilityId`) | Operational Read (own facility + global fallback); Write strictly own facility + active `ClientFacilityAccess` | Own facility connections only (Global secrets denied); Vault Status allowed | Strictly filtered in SQL by `allowedConnectionIds` before `Take` & metrics | **Unscoped denied (`403`)**; allowed ONLY with authorized `connectionId` | Re-verified in DB lock (user active, perms, `ClientFacilityAccess`, headers) |
| **Client** (with `integrations:*`) | Own `ClientId` non-platform channels (`Erp`, `Ecommerce`, `Webhook`, `Custom`) only | Own `ClientId` non-platform channels only; Vault Status denied (`403`) | Own `ClientId` non-platform channels only (platform/foreign excluded from metrics) | **Strictly Denied (`403`)** | Re-verified in DB lock |
| **Driver** | **Strictly Denied (`403`)** | **Strictly Denied (`403`)** | **Strictly Denied (`403`)** | **Strictly Denied (`403`)** | **Strictly Denied (`403`)** |

---

## 5. Outbox Lease Ownership & Replay Guarantees (`MDM51-R04` & `MDM51-R05`)

```mermaid
sequenceDiagram
  participant W1 as Worker 1 (Stale)
  participant W2 as Worker 2 (Recovery)
  participant PG as PostgreSQL 16
  participant Disp as IIntegrationEventDispatcher

  W1->>PG: Phase 1 Claim (FOR UPDATE SKIP LOCKED) -> fence=T1, AttemptCount=1
  W1->>Disp: Phase 2 Dispatch OUTSIDE DB Lock (slow)
  Note over PG: Lease expires while W1 is stalled
  W2->>PG: Phase 1 Lease Recovery -> checks AttemptCount < MaxAttempts -> fence=T2, AttemptCount=2
  W2->>Disp: Phase 2 Dispatch OUTSIDE DB Lock
  W2->>PG: Phase 3 Fenced Completion (fence==T2) -> MarkSucceeded
  W1->>PG: Phase 3 Late Completion (fence==T1 != T2) -> StaleLeaseRejected (no overwrite)
```

- **Delivery Guarantee:** Strictly **at-least-once** with stable `IdempotencyKey` propagation; external connectors in MDM-5.2 must honor provider-side idempotency keys (no unsupported exactly-once claim).
- **Enqueue Idempotency:** Serialized under connection lock; identical `(IntegrationConnectionId, IdempotencyKey, EventType, PayloadVersion, PayloadHashSha256)` returns existing event; any mismatch throws `IDEMPOTENCY_KEY_CONFLICT`.
- **Replay Ledger:** Append-only `integration_outbox_replay_ledgers` enforces unique `(outbox_event_id, replay_idempotency_key)` — concurrent duplicate clicks of the current pending replay return idempotently, while historical key reuse on a subsequent DLQ cycle throws `HISTORICAL_REPLAY_KEY_REUSED`.

---

## 6. Regression Test Inventory & Execution Evidence

| Suite | Coverage Highlights | Actual Result |
|---|---|---|
| **`.NET Unit & Security Regression Tests`** | `1,595` total tests (`+15` new in `Mdm51RemediationR01R05Tests`): HashiCorp Vault KV v2 HTTP contract (auth, store, versioned read, destroy, health), unconditional Production startup rejection, cross-facility batch rejection, cross-tenant metrics isolation, header conflicts, scope lock, failed-rotation primary preservation, durable local-dev restart, backend secret loss detection, append-only audit immutability, structured secret/endpoint validation, Production gating across all 9 categories, abandoned-lease retry-budget exhaustion, enqueue idempotency conflicts, historical replay ledger | **1,595 / 1,595 passed** (Local & CI Run [`48095600885`](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/48095600885) Job `147580721049`) |
| **`rollback-retry` (`PG-1`–`PG-131`)** | Migration `20261208144742_MDM5_1_R01_R05_VaultLeaseAndReplayLedger` + `Mdm51PostgresCheck` (`PG-131` Steps 1–12): Production fail-closed check, concurrent credential rotation across independent DbContexts under partial unique indexes, rollback atomicity, `FOR UPDATE SKIP LOCKED` multi-worker claiming, abandoned lease recovery, concurrent idempotent DLQ replay, SHA-256 tamper detection, concurrent identical enqueue + conflict rejection, historical replay key reuse rejection, abandoned-lease retry-budget exhaustion, `CONNECTION_SCOPE_LOCKED_BY_HISTORY`, append-only `SecretAccessAuditLog` immutability | **Passed** (CI Run [`48095600885`](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/48095600885) Job `147580721582`) |
| **Live Backend Playwright E2E** | All 11 live E2E scenarios including `mdm51-live-integrations.spec.ts` Tests 1–3 (connection lifecycle, vaulted secret masked preview + overlap rotation, code mapping, failed event -> DLQ -> confirmed replay -> `Succeeded`, 375px responsive layout, Client & Driver `403` boundaries) | **11 / 11 passed** (CI Run [`48095600885`](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/48095600885) Job `147580721373`) |
| **Frontend Build & Vitest** | `tsc --noEmit && vite build` + `npx vitest run --maxWorkers=1` (`18/18` test files including `integration-hub.test.tsx`) | **139 / 139 passed** (Local) |

---

## 7. Remaining Deployment Responsibilities & Connector Gates

- **Phase 8 (Deployment & Cloud Provisioning):** Provision production HashiCorp Vault cluster, Kubernetes ServiceAccount/AppRole IAM bindings, TLS CA trust, and migrate `ObjectStorage:SigningSecretKey` / `CarrierWebhook:*` keys onto `ISecretVaultBackend`. Optional AWS Secrets Manager / Azure Key Vault adapters remain deferred to Phase 8.
- **MDM-5.2 (External Connector Approval Gate):** No live external provider submissions (IRD CBMS, DRI VCTS, NRB FX, commercial courier APIs, ERP/e-commerce webhooks) are authorized in MDM-5.1; all Production outbound categories remain fail-closed (`MDM_5_2_CONNECTOR_GATED`) until MDM-5.2 approval.
