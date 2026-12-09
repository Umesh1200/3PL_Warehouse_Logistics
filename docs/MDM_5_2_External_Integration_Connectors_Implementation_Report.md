# MDM-5.2 — External Integration Connectors Implementation Report

**Repository:** `Umesh1200/3PL_Warehouse_Logistics`  
**Branch:** `feature/phase-7-enterprise-frontend`  
**Starting Baseline (MDM-5.1 Closed):** Implementation `8b72eeb27d4cc18b24f4fed64028cfdb646e41a9` / Documentation `7084a73033ae1ffd1ba0fe4bbd285c046b5810d4`  
**MDM-5.2 CI-Verified Implementation SHA:** `c01e5ba37e9353678e4355d72adf5cb915ef6fd0` (preceded by core feature commit `bdeb26dce5121037a482b9bcaabd755d7043ccac`)  
**Preserved `main` & `origin/main`:** `a198f02090194ce4d59dec2941c89d519757f4b4`  
**Database Migrations Added:** **0 (Zero)** — fully reuses accepted MDM-5.1, MDM-3.5, MDM-4.2, and MDM-1.2 persistence tables.  
**GitHub Actions Verification:** Run `#421` (`48280612793`), Attempt `1` — **3/3 Jobs Passed** (`success`).

---

## 1. Specification Reconciliation

MDM-5.2 implements the external integration connector layer on top of the accepted MDM-5.1 Integration Hub, D4 Credential Vault, transactional outbox, replay ledger, authorization, and lease-fencing infrastructure.

| Requirement | Authoritative Reference | Implemented Artifact(s) | Status |
|---|---|---|---|
| Reuse MDM-5.1 Hub, Vault, Outbox, Replay Ledger, Auth, and Lease Fencing | MDM-5.1 Accepted Architecture (`8b72eeb2...`) | `ExternalConnectorEventDispatcher` delegates directly to `ICredentialVaultService` + `IExternalConnectorRegistry` under MDM-5.1 outbox leasing/fencing | Verified |
| Country-agnostic core with pluggable provider connectors | Global Master Data & Localization Pre-Implementation Spec | `IExternalIntegrationConnector` + `IExternalConnectorRegistry` resolving exact `(Category, ProviderCode)` before category wildcard (`*`) | Verified |
| Nepal IRD CBMS statutory connector (D2-gated) | MDM-3.5 CBMS Readiness (`CbmsStatutoryQueueEntry`) | `IrdCbmsConnector` (`StatutoryCbms` / `IRD-NP`) + `ExternalConnectorService.EnqueueCbmsQueueEntryAsync` | Verified |
| Nepal DRI VCTS statutory connector (D2-gated) | MDM-4.2 Conditional VCTS (`Shipment` + `DispatchPolicy`) | `DriVctsConnector` (`StatutoryVcts` / `DRI-NP`) + `ExternalConnectorService.EnqueueVctsShipmentAsync` | Verified |
| Nepal NRB daily FX polling (D2-gated) | MDM-1.2 FX Rate Governance (`FxRateRecord.CreateDraft`) | `NrbFxPollingConnector` (`StatutoryFx` / `NRB-NP`) + `ExternalConnectorService.PollNrbFxRatesAsync` | Verified |
| Commercial Courier, ERP, E-commerce, Webhook & Custom connectors (D5-gated) | MDM-4.1 / MDM-5.2 Connector Contracts | `GenericHttpExternalConnector` for `Carrier`, `Erp`, `Ecommerce`, `Webhook`, `Custom` | Verified |
| Vault-only credential resolution (ApiKey, Bearer, Basic, HMAC-SHA256) | MDM-5.1 D4 Credential Vault | `ExternalConnectorAuthHelper` + `ICredentialVaultService.ResolveActiveSecretsForExecutionAsync` | Verified |
| Zero fabricated acknowledgements / fail-closed D2 & D5 gates | MDM-5.2 Mandatory Safeguards | `ExternalConnectorOptions` (all live gates default `false`), `MDM_5_2_CONNECTOR_GATED`, `IsSimulated` + `OutcomeMode` | Verified |
| Admin UI visibility into registered connectors & D2/D5 gate states | ADR-007 v2 Admin Shell | `IntegrationHubAdminPage.tsx` (`Connectors` tab) + `ExternalConnectorsController.GetCatalog` | Verified |

---

## 2. Architecture & Component Responsibilities

### 2.1 High-Level Architecture Diagram

```mermaid
flowchart TB
    subgraph UI["Frontend — Integration Hub Admin (ADR-007 v2)"]
        TabConn["Connections / Vault / Mappings / Outbox Tabs"]
        TabCat["MDM-5.2 Connectors Catalog Tab"]
    end

    subgraph API["WebApi Layer (DB-Authoritative RBAC)"]
        HubCtrl["IntegrationHubController"]
        ConnCtrl["ExternalConnectorsController\n/api/v1/integrations/connectors/*"]
        AuthGuard["IntegrationHubAuthorization\n(Active Staff + ClientFacilityAccess)"]
    end

    subgraph Core["Application & MDM-5.1 Hub Foundation"]
        ConnSvc["ExternalConnectorService\n(CBMS / VCTS / NRB FX Bridges)"]
        HubSvc["IntegrationHubService\n(Transactional Outbox, Leasing, Fencing, Replay Ledger)"]
        VaultSvc["CredentialVaultService\n(D4 KMS / LocalEncryptedDev + SecretAccessAuditLog)"]
    end

    subgraph Dispatch["MDM-5.2 Connector Dispatch Pipeline"]
        Dispatcher["ExternalConnectorEventDispatcher\n(D2/D5 Production Gate + Sandbox Router)"]
        Registry["ExternalConnectorRegistry\n(Exact ProviderCode -> Wildcard Fallback)"]
        AuthHelper["ExternalConnectorAuthHelper\n(ApiKey / Bearer / Basic / HMAC-SHA256)"]
        Sandbox["SandboxIntegrationEventDispatcher\n(Deterministic Simulation Compatibility)"]
    end

    subgraph Adapters["Provider-Specific & Generic Adapters"]
        CBMS["IrdCbmsConnector\n(StatutoryCbms / IRD-NP)"]
        VCTS["DriVctsConnector\n(StatutoryVcts / DRI-NP)"]
        NRB["NrbFxPollingConnector\n(StatutoryFx / NRB-NP)"]
        Generic["GenericHttpExternalConnector\n(Carrier / Erp / Ecommerce / Webhook / Custom)"]
    end

    subgraph Persistence["PostgreSQL 16 (Zero New Migrations)"]
        DBHub[("integration_connections\nintegration_outbox_events\nvaulted_credentials\nsecret_access_audit_logs")]
        DBStat[("cbms_statutory_queue_entries\nshipments\nfx_rate_records")]
    end

    UI --> API
    ConnCtrl --> AuthGuard --> ConnSvc
    HubCtrl --> AuthGuard --> HubSvc
    ConnSvc --> DBStat
    ConnSvc --> HubSvc
    ConnSvc --> NRB
    HubSvc --> Dispatcher
    Dispatcher --> VaultSvc
    Dispatcher --> Registry
    Dispatcher -.-> Sandbox
    Registry --> CBMS & VCTS & Generic
    CBMS & VCTS & NRB & Generic --> AuthHelper
    HubSvc & VaultSvc --> DBHub
```

### 2.2 Component Responsibilities

- **`ExternalConnectorOptions`** (`src/Infrastructure/Warehouse3PL.Infrastructure/Configuration/ExternalConnectorOptions.cs`):
  - Holds fail-closed boolean gates for live Production external traffic: `EnableLiveStatutoryCbms`, `EnableLiveStatutoryVcts`, `EnableLiveNrbFxPolling`, `EnableLiveExternalCarriers`, `EnableLiveOutboundWebhooks`, and `AllowLoopbackTestEndpoints` (all default `false`), plus bounded HTTP timeout configuration (`DefaultHttpTimeoutSeconds = 30`).
- **`IExternalIntegrationConnector` & `IExternalConnectorRegistry`** (`src/Core/Warehouse3PL.Application/Common/Interfaces/IExternalConnectorService.cs`, `ExternalConnectorRegistryAndDispatcher.cs`):
  - Provider-agnostic contract exposing `Category`, `ProviderCode`, `DisplayName`, `GateCode`, `SupportsOutboundDispatch`, `SupportsInboundPolling`, `SafeguardSummary`, `CanHandle(IntegrationConnection)`, `IsLiveProductionEnabled()`, and `DispatchAsync(...)`.
  - Registry resolves exact `(Category, ProviderCode)` matches first (e.g., `StatutoryCbms` + `IRD-NP`) before falling back to wildcard category connectors (`ProviderCode == "*"`).
- **`ExternalConnectorEventDispatcher`** (`ExternalConnectorRegistryAndDispatcher.cs`):
  - Implements `IIntegrationEventDispatcher` (replacing direct sandbox wiring in DI).
  - Enforces strict fail-closed Production gating (`MDM_5_2_CONNECTOR_GATED`), resolves secrets exclusively via `ICredentialVaultService.ResolveActiveSecretsForExecutionAsync` using an explicit connection-bound `IntegrationExecutionScope`, and routes deterministic `simulateOutcome` / placeholder-host Sandbox events to `SandboxIntegrationEventDispatcher` without weakening Production safeguards.
- **`ExternalConnectorAuthHelper`** (`ExternalConnectorAuthHelper.cs`):
  - Applies vaulted credentials to outbound `HttpRequestMessage` instances (`ApiKey` -> `X-Api-Key`, `BearerToken` -> `Authorization: Bearer`, `BasicAuth` -> `Authorization: Basic`, `HmacSharedSecret` -> `X-Webhook-Timestamp`, `X-Webhook-Nonce`, `X-Webhook-Signature: sha256=<hex>`).
  - Always attaches `Idempotency-Key` and `X-Correlation-Id` headers for provider-side deduplication and end-to-end traceability.
  - Enforces HTTPS/loopback scheme validation and never embeds plaintext secrets in exceptions or diagnostic messages.
- **`ExternalConnectorService`** (`ExternalConnectorService.cs`):
  - Bridges authoritative domain records into the MDM-5.1 Integration Hub:
    1. `EnqueueCbmsQueueEntryAsync`: Validates `CbmsStatutoryQueueEntry` (`Status == ReadyForDispatch`, `IsTaxBreakdownResolved == true`, non-empty `SellerPanSnapshot`, and recomputed SHA-256 verification of `CanonicalPayloadJson` against `PayloadHashSha256`) before enqueuing a versioned outbox event.
    2. `EnqueueVctsShipmentAsync`: Validates `Shipment` (`VctsReadinessStatus == ReadyPendingConnector`, `VctsRequired == true`, non-empty `VctsSnapshotJson`) before enqueuing a versioned outbox event.
    3. `PollNrbFxRatesAsync`: Enforces D2 Production gate (`EnableLiveNrbFxPolling`), fetches daily NRB FX bulletin JSON via `NrbFxPollingConnector`, parses multi-unit rates (e.g., `INR` per `100` units, `USD` per `1` unit), and persists idempotent `Draft` `FxRateRecord` entries (preserving MDM-1.2 maker-checker governance — never auto-approving).
- **`ExternalConnectorsController`** (`src/Presentation/Warehouse3PL.WebApi/Controllers/ExternalConnectorsController.cs`):
  - Exposes `/api/v1/integrations/connectors/catalog`, `/cbms/enqueue/{cbmsQueueEntryId}`, `/vcts/enqueue/{shipmentId}`, and `/nrb-fx/poll` protected by `[Authorize]`, `[HasPermission]` / `[HasAnyPermission]`, and DB-authoritative `IntegrationHubAuthorization`.

---

## 3. Operational Sequence & State-Transition Diagrams

### 3.1 Outbound Statutory / Partner Connector Dispatch Sequence

```mermaid
sequenceDiagram
    autonumber
    participant Staff as Authorized Staff / API
    participant ConnSvc as ExternalConnectorService
    participant Hub as IntegrationHubService (Outbox)
    participant Worker as Outbox Worker (C03 Fenced)
    participant Disp as ExternalConnectorEventDispatcher
    participant Vault as CredentialVaultService (D4)
    participant Adapter as IExternalIntegrationConnector
    participant Ext as External Endpoint / Contract Server

    Staff->>ConnSvc: EnqueueCbmsQueueEntryAsync(queueEntryId, connId)
    ConnSvc->>ConnSvc: Verify ReadyForDispatch + TaxResolved + SHA-256 hash match
    ConnSvc->>Hub: EnqueueOutboxEventAsync(connId, "CbmsInvoiceSubmit", idempotencyKey, payload)
    Hub-->>Staff: 201 Created (IntegrationOutboxEvent Pending)

    Worker->>Hub: Claim batch (PG row lock + LeaseFencingToken)
    Worker->>Disp: DispatchAsync(connection, outboxEvent)
    alt Environment == Production AND Gate == false
        Disp-->>Worker: Failure (MDM_5_2_CONNECTOR_GATED, IsSimulated=true, GatedProduction)
    else Eligible Live Production OR Sandbox Contract HTTP
        Disp->>Vault: ResolveActiveSecretsForExecutionAsync(connId, credName, explicitScope)
        Vault->>Vault: Persist immutable SecretAccessAuditLog (Read/Success)
        Vault-->>Disp: Active primary/secondary secret(s)
        Disp->>Adapter: DispatchAsync(connection, outboxEvent, activeSecrets)
        Adapter->>Ext: HTTP POST (X-Api-Key / HMAC-SHA256 + Idempotency-Key + X-Correlation-Id)
        Ext-->>Adapter: HTTP Response (JSON)
        Adapter->>Adapter: Verify authentic authority ack field (e.g. acknowledgementCode / vctsConsignmentRef)
        Adapter-->>Worker: IntegrationDispatchResult (IsSuccess, IsSimulated, OutcomeMode)
    end
    Worker->>Hub: Complete under C03 post-lock fencing check (Succeeded / Retry / DeadLettered)
```

### 3.2 Connector Outbox & Statutory Readiness State Transitions

```mermaid
stateDiagram-v2
    [*] --> Pending : Enqueue (CBMS ReadyForDispatch / VCTS ReadyPendingConnector / Webhook)
    Pending --> Processing : Worker Claim + Unique FencingToken
    Processing --> Succeeded : Authentic External 2xx + Required Ack Field Verified
    Processing --> FailedRetryable : Transient 429/5xx/Network Error (Attempts < Max)
    FailedRetryable --> Pending : Exponential Backoff Elapsed
    Processing --> DeadLettered : Permanent 4xx / Missing Ack / MDM_5_2_CONNECTOR_GATED / Retries Exhausted
    DeadLettered --> Pending : Authorized Manual Replay (Replay Ledger + Reason)
```

---

## 4. Connector Contracts & Configuration

### 4.1 Registered Connector Catalog

| Category | ProviderCode | Gate Code | Configuration Flag (Default) | Outbound | Inbound Poll | Mandatory Contract / Ack Verification |
|---|---|---|---|---|---|---|
| `StatutoryCbms` | `IRD-NP` | `D2-IRD-CBMS` | `ExternalConnectors:EnableLiveStatutoryCbms` (`false`) | Yes | No | `queueEntryId`, `sellerPan`, `payloadHashSha256`, `isTaxBreakdownResolved=true`; requires non-empty `acknowledgementCode` |
| `StatutoryVcts` | `DRI-NP` | `D2-DRI-VCTS` | `ExternalConnectors:EnableLiveStatutoryVcts` (`false`) | Yes | No | `shipmentId`, `vctsSnapshotJson`; requires non-empty `vctsConsignmentRef` |
| `StatutoryFx` | `NRB-NP` | `D2-NRB-FX` | `ExternalConnectors:EnableLiveNrbFxPolling` (`false`) | No | Yes | Parses NRB bulletin `rates[]` with `unit` multiplier; persists `Draft` `FxRateRecord` only |
| `Carrier` | `*` | `D5-CARRIER` | `ExternalConnectors:EnableLiveExternalCarriers` (`false`) | Yes | No | Requires non-empty `providerReference` / `trackingNumber` / `bookingId` when JSON returned |
| `Webhook` | `*` | `D5-WEBHOOK` | `ExternalConnectors:EnableLiveOutboundWebhooks` (`false`) | Yes | No | Canonical HMAC-SHA256 (`{ts}.{nonce}.{body}`) when `HmacSharedSecret` configured |
| `Erp` | `*` | `D5-ERP` | `ExternalConnectors:EnableLiveOutboundWebhooks` (`false`) | Yes | No | Vault-authenticated JSON POST with `Idempotency-Key` & `X-Correlation-Id` |
| `Ecommerce` | `*` | `D5-ECOMMERCE` | `ExternalConnectors:EnableLiveOutboundWebhooks` (`false`) | Yes | No | Vault-authenticated JSON POST with `Idempotency-Key` & `X-Correlation-Id` |
| `Custom` | `*` | `D5-CUSTOM` | `ExternalConnectors:EnableLiveOutboundWebhooks` (`false`) | Yes | No | Vault-authenticated JSON POST with `Idempotency-Key` & `X-Correlation-Id` |

### 4.2 Vault Authentication & Wire Headers

- **`ApiKey`** (`API_KEY` or `ConfigurationJson.credentialName`): `X-Api-Key: <vaulted-secret>`
- **`BearerToken`** (`BEARER_TOKEN`): `Authorization: Bearer <vaulted-secret>`
- **`BasicAuth`** (`BASIC_CREDENTIALS`): `Authorization: Basic <base64(user:pass)>`
- **`HmacSharedSecret`** (`WEBHOOK_HMAC_SECRET`):
  - `X-Webhook-Timestamp: <unix-seconds>`
  - `X-Webhook-Nonce: <32-char-hex>`
  - `X-Webhook-Signature: sha256=<lowercase-hex(HMACSHA256(secret, "{timestamp}.{nonce}.{payloadJson}"))>`
- **Always Attached:** `Idempotency-Key: <outboxEvent.IdempotencyKey>`, `X-Correlation-Id: <outboxEvent.CorrelationId>`

---

## 5. Security & Authorization Matrix

All MDM-5.2 endpoints reuse DB-authoritative `IntegrationHubAuthorization` (zero reliance on frontend guards alone).

| Endpoint | Required Permission(s) | SuperAdmin | Facility Staff (Active CFA) | Facility Staff (Foreign Facility / Revoked CFA) | Client User | Driver |
|---|---|---|---|---|---|---|
| `GET /api/v1/integrations/connectors/catalog` | `integrations:view` or `integrations:manage` | Full catalog (incl. platform statutory/carrier connectors) | Full catalog | Full catalog (read-only metadata; no tenant data) | Tenant-scoped non-platform connectors only (if permitted), else `403` | `403 Forbidden` |
| `POST /api/v1/integrations/connectors/cbms/enqueue/{id}` | `integrations:manage` | Allowed | Allowed for authorized connection scope | `403 Forbidden` | `403 Forbidden` (Staff-only) | `403 Forbidden` |
| `POST /api/v1/integrations/connectors/vcts/enqueue/{id}` | `integrations:manage` | Allowed | Allowed for authorized connection scope | `403 Forbidden` | `403 Forbidden` (Staff-only) | `403 Forbidden` |
| `POST /api/v1/integrations/connectors/nrb-fx/poll` | `integrations:manage` | Allowed | Allowed for authorized connection scope | `403 Forbidden` | `403 Forbidden` (Staff-only) | `403 Forbidden` |
| Vault Secret Resolution during Dispatch | Internal Execution Scope | Explicit `IntegrationExecutionScope.ForAuthorizedConnections([conn.Id], conn.ClientId, conn.FacilityId, true, true)` | Same exact scope enforcement | Rejected & audited (`SecretAccessAuditLog`) | Cannot invoke | Cannot invoke |

---

## 6. Failure, Retry & Recovery Behavior

- **Transient Failures (`IsTransientFailure = true`):** HTTP `408`, `429`, `5xx`, `HttpRequestException`, or timeout (`TaskCanceledException` when not caller-cancelled) transition the outbox event to `FailedRetryable` with exponential backoff up to `MaxRetryAttempts`, then `DeadLettered`.
- **Permanent Failures (`IsTransientFailure = false`):**
  - `MDM_5_2_CONNECTOR_GATED` (Production gate disabled)
  - `CBMS_PAYLOAD_CONTRACT_INVALID` / `CBMS_MISSING_AUTHORITY_ACK`
  - `VCTS_PAYLOAD_CONTRACT_INVALID` / `VCTS_MISSING_AUTHORITY_ACK`
  - `LOOPBACK_ENDPOINT_DISABLED` (when `AllowLoopbackTestEndpoints=false`)
  - Non-retryable HTTP `4xx` responses (`400`, `401`, `403`, `404`, `422`)
  - Transition immediately to `DeadLettered` without wasting retry budget.
- **Recovery & Replay:** Preserves MDM-5.1 C03 post-lock lease fencing (`LeaseFencingToken`) and durable `IntegrationOutboxReplayLedger` with required operator reason and idempotency protection.
- **Secret Redaction:** HTTP error messages include only status code and error code; raw response bodies and vaulted secret values are never persisted to `LastErrorMessage`, `IntegrationOutboxAuditLog`, or application logs.

---

## 7. Statutory Integration Safeguards

1. **MDM-3.5 Nepal IRD CBMS (`IrdCbmsConnector` & `EnqueueCbmsQueueEntryAsync`):**
   - Rejects queueing if `Status != CbmsQueueStatus.ReadyForDispatch`.
   - Rejects queueing if `IsTaxBreakdownResolved != true` or `SellerPanSnapshot` is missing.
   - Recomputes `SHA-256(CanonicalPayloadJson)` and rejects tampered entries (`CBMS_PAYLOAD_HASH_MISMATCH`).
   - Requires an authentic non-empty `acknowledgementCode` in the remote JSON response; rejects HTTP 200 responses lacking an acknowledgement (`CBMS_MISSING_AUTHORITY_ACK`).
2. **MDM-4.2 Nepal DRI VCTS (`DriVctsConnector` & `EnqueueVctsShipmentAsync`):**
   - Rejects queueing if `VctsRequired != true`, `VctsReadinessStatus != VctsReadinessStatus.ReadyPendingConnector`, or `VctsSnapshotJson` is missing.
   - Requires an authentic non-empty `vctsConsignmentRef` in the remote JSON response (`VCTS_MISSING_AUTHORITY_ACK`).
3. **MDM-1.2 Nepal Rastra Bank Daily FX (`NrbFxPollingConnector` & `PollNrbFxRatesAsync`):**
   - Enforces `EnableLiveNrbFxPolling` in Production (`MDM_5_2_CONNECTOR_GATED`).
   - Preserves multi-unit quoting (e.g., `INR` `UnitMultiplier = 100`, `USD` `UnitMultiplier = 1`).
   - Always creates `FxRateApprovalStatus.Draft` (`IsActive = false`) records so Finance maker-checker approval remains mandatory.
   - Idempotent on repeated polling of the same `(BaseCurrencyCode, QuoteCurrencyCode, EffectiveDate, BulletinVersion)`.

---

## 8. Actual vs. Simulated Provider Verification

| Integration Surface | Real Live External Partner Call? | Verification Performed in MDM-5.2 | Explicit Outcome Tag |
|---|---|---|---|
| Nepal IRD CBMS (`IRD-NP`) | **No** (D2 approval & IRD production/sandbox credentials pending) | Real HTTP POST against local loopback contract server (`HttpListener` / `ContractHttpHandler`) over PostgreSQL 16 with vaulted `X-Api-Key`, SHA-256 verification, valid & missing `acknowledgementCode`, and Production D2 fail-closed gate | `ContractTestHttp` (`IsSimulated=true`) / `GatedProduction` |
| Nepal DRI VCTS (`DRI-NP`) | **No** (D2 approval & DRI portal credentials pending) | Contract HTTP test verifying `ReadyPendingConnector` gating, vaulted auth, valid & missing `vctsConsignmentRef`, and Production D2 fail-closed gate | `ContractTestHttp` (`IsSimulated=true`) / `GatedProduction` |
| Nepal NRB Daily FX (`NRB-NP`) | **No** (No external internet call during CI; D2 Production gate off by default) | Real HTTP GET against local loopback contract server over PostgreSQL 16 verifying multi-unit (`INR=100`, `USD=1`) `Draft` `FxRateRecord` creation and idempotent re-poll | `ContractTestHttp` (`IsSimulated=true`) / `GatedProduction` |
| Outbound HMAC-SHA256 Webhook | **No** (Local loopback receiver in PG-132) | Real HTTP POST over PostgreSQL 16 verifying canonical `sha256=` HMAC signature computed from vaulted secret + immutable `SecretAccessAuditLog` entry | `ContractTestHttp` (`IsSimulated=true`) |
| Commercial Couriers (`Carrier/*`) | **No** (D5 partner specs/credentials deferred) | Production D5 fail-closed gate (`MDM_5_2_CONNECTOR_GATED`) + contract HTTP dispatcher routing | `GatedProduction` |
| Legacy Sandbox Simulation (`simulateOutcome`) | **No** (Deterministic sandbox simulator) | Preserved 100% compatibility for MDM-5.1 Sandbox tests & live E2E DLQ replay workflow | `Simulated` (`IsSimulated=true`) |

---

## 9. Migration & Changed-File Inventory

### 9.1 Database Migrations
- **Zero new EF Core migrations.** `ApplicationDbContextModelSnapshot` is unchanged and verified consistent in PostgreSQL CI (`PG-1`–`PG-132`).

### 9.2 Changed & Added Files (17 Files Across 2 Implementation Commits)

**New Files (10):**
- `src/Core/Warehouse3PL.Application/Common/Interfaces/IExternalConnectorService.cs`
- `src/Core/Warehouse3PL.Application/Common/Models/ExternalConnectorModels.cs`
- `src/Infrastructure/Warehouse3PL.Infrastructure/Configuration/ExternalConnectorOptions.cs`
- `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Integrations/ExternalConnectorAuthHelper.cs`
- `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Integrations/ExternalConnectors.cs`
- `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Integrations/ExternalConnectorRegistryAndDispatcher.cs`
- `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Integrations/ExternalConnectorService.cs`
- `src/Presentation/Warehouse3PL.WebApi/Controllers/ExternalConnectorsController.cs`
- `tests/Warehouse3PL.UnitTests/Integrations/Mdm52ExternalConnectorsTests.cs`
- `tests/verification/Phase73PostgresCheck/Mdm52PostgresCheck.cs`

**Modified Files (7):**
- `src/Infrastructure/Warehouse3PL.Infrastructure/DependencyInjection.cs`
- `src/UI/Nexus3PLFrontend/src/types/integrations.ts`
- `src/UI/Nexus3PLFrontend/src/services/integrationsApi.ts`
- `src/UI/Nexus3PLFrontend/src/pages/admin/IntegrationHubAdminPage.tsx`
- `src/UI/Nexus3PLFrontend/src/test/integration-hub.test.tsx`
- `src/UI/Nexus3PLFrontend/e2e-live/mdm51-live-integrations.spec.ts`
- `tests/verification/Phase73PostgresCheck/Program.cs`

---

## 10. Verification Evidence & Exact Test Counts

### 10.1 GitHub Actions CI Evidence (Verified on `c01e5ba37e9353678e4355d72adf5cb915ef6fd0`)

- **Workflow Run:** `#421` — Run ID `48280612793`, Attempt `1`  
- **URL:** `https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/48280612793`
- **Overall Conclusion:** `success` (3/3 jobs passed)

| CI Job | Job ID | Status / Conclusion | Verified Output |
|---|---|---|---|
| `.NET Unit & Security Regression Tests` | `148221864526` | `completed` / `success` | **1,608 / 1,608 passed**, 0 failed, 0 skipped (+3 new MDM-5.2 contract & safeguard tests) |
| `rollback-retry` (PostgreSQL 16) | `148221864929` | `completed` / `success` | **PG-1 through PG-132 passed cleanly** (`[PASS] PG-132: MDM-5.2 External Connectors (CBMS Contract HTTP + D2 Gate, NRB Multi-Unit FX Draft Polling, HMAC-SHA256 Webhook + Vault Audit) verified on PostgreSQL.`) |
| `MDM-2.6 Live Backend Playwright E2E (PostgreSQL 16 + Redis 7)` | `148221865093` | `completed` / `success` | **11 / 11 passed** (including MDM-5.2 Connectors Catalog tab verifying `D2-IRD-CBMS`, `D2-DRI-VCTS`, and `D2-NRB-FX` against live WebApi) |

### 10.2 Local Verification Evidence

| Suite | Result | Details |
|---|---|---|
| `.NET` Full Unit & Security Regression Suite | **1,608 / 1,608 passed** | 0 failed, 0 skipped |
| `Phase73PostgresCheck` Build | **Succeeded** | 0 Warnings, 0 Errors |
| Frontend Production Build (`tsc --noEmit && vite build`) | **Succeeded** | Built cleanly in 15.41s (`dist/assets/index-Dko54KKB.js`) |
| Frontend Full Vitest Suite (`npx vitest run --maxWorkers=1`) | **18 / 18 files, 139 / 139 tests passed** | 0 failed, 0 skipped (including `integration-hub.test.tsx` `tab-connectors` assertions) |

---

## 11. Known Limitations & Deferred External Dependencies

1. **D2 Statutory Approvals & Production Credentials:** Live Production calls to Nepal IRD CBMS, DRI VCTS, and NRB FX remain fail-closed (`MDM_5_2_CONNECTOR_GATED`) until formal D2 legal/statutory approvals, real government sandbox/production endpoints, and production credentials are provisioned in Phase 8.
2. **D5 Commercial Courier Specifications:** Live commercial courier API integrations (e.g., DHL, FedEx, local Nepal couriers) remain gated behind `EnableLiveExternalCarriers=false` until individual partner API contracts and credentials are approved.
3. **Production Vault / KMS Provisioning:** Real cloud/HashiCorp Vault cluster provisioning, IAM workload identities, and TLS certificate management remain Phase 8 deployment responsibilities.
4. **Inbound Partner Webhooks & Asynchronous Polling Scheduler:** Inbound webhook receiver endpoints (beyond existing carrier webhook foundations) and scheduled background NRB FX polling jobs are deferred until live external provider contracts are activated.

---

## 12. Preserved Repository State

- `main` and `origin/main` preserved at `a198f02090194ce4d59dec2941c89d519757f4b4`.
- User-owned untracked artifacts `docs/Phase6_7_8_Discovery.md` and `mapnav/` preserved untouched.
- Accepted MDM-1 through MDM-5.1 migrations, security invariants, and operational workflows preserved without regression.
- Subsequent stages (MDM-6, TD-01, Phase 8) have **not** been initiated. Stopped at the **MDM-5.2 independent acceptance gate**.
