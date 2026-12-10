# MDM-5.2 — Consolidated Independent Acceptance Remediation Report (F01–F06)

**Repository:** `Umesh1200/3PL_Warehouse_Logistics`  
**Branch:** `feature/phase-7-enterprise-frontend`  
**Remediation Starting Baseline:** Implementation `c01e5ba37e9353678e4355d72adf5cb915ef6fd0` / Documentation `4493158a209d3813ebfd2dff9dadb1f564928fa6`  
**CI-Verified Remediation Implementation SHA:** `de1415e23fb76f5dfe49164bcf4f17570c0cdc5f` (core F01–F06 commit `4e7b54cbff6704f8416de54516b490a2294d0427` + PG-132 defense-in-depth assertion `de1415e23fb76f5dfe49164bcf4f17570c0cdc5f`)  
**Accepted MDM-5.1 Implementation Baseline:** `8b72eeb27d4cc18b24f4fed64028cfdb646e41a9`  
**Preserved `main` & `origin/main`:** `a198f02090194ce4d59dec2941c89d519757f4b4`  
**Database Migrations Added:** **0 (Zero)**  
**GitHub Actions Verification:** Run `#424` (`48290991030`), Attempt `1` — **3/3 Required Jobs Passed** (`success`).

---

## 1. Finding-by-Finding Closure Evidence (F01–F06)

| Finding | Summary | Closure Implementation | Verification Evidence |
|---|---|---|---|
| **F01** | Authoritative statutory dispatch validation (CBMS & VCTS at enqueue, generic outbox/replay, and immediately pre-transmission) | Added `StatutoryDispatchValidator` reloading authoritative `CbmsStatutoryQueueEntry` + source `Invoice`/`CreditNote` (rejecting Draft/Voided/hash-mismatch/forged payloads) and `Shipment` + active `NP` `Facility` + `LegalEntity` PAN + active `VehicleFleet` + active `DriverProfile`. Enforced in `ExternalConnectorService`, `IntegrationOutboxController.Enqueue` (prohibits direct generic statutory enqueue), `IntegrationHubService.EnqueueOutboxEventAsync` & `ReplayOutboxEventAsync`, and `ExternalConnectorEventDispatcher.DispatchAsync` (immediately before vault resolution and transmission). | `F01_StatutoryValidation_RejectsDraftVoidedForgedAndMutatedSourceBeforeTransmission`, `PG-132` (issued `Invoice` + `CbmsStatutoryQueueEntry`) |
| **F02** | Shared external endpoint security (HTTPS, loopback restriction, SSRF/private/link-local blocking, DNS rebinding, redirect blocking, bounded response reading) | Added `ExternalEndpointSecurityPolicy` enforced across CBMS, VCTS, NRB FX, and generic HTTP connectors **before** vault credential resolution. Enforces HTTPS in Production (loopback always prohibited in Production), loopback only in non-Production with `AllowLoopbackTestEndpoints=true`, blocks RFC1918/link-local/CGNAT/ULA/metadata IPs & `.local`/`.internal` hosts, validates DNS resolution + socket-level `SocketsHttpHandler.ConnectCallback` + `AllowAutoRedirect=false` + HTTP `3xx` `UPSTREAM_REDIRECT_BLOCKED` + bounded `ReadBoundedResponseBodyAsync` (256 KB outbound / 1 MB NRB). | `F02_EndpointSecurityPolicy_BlocksHttpPrivateDnsRebindRedirectsAndOAuth2BeforeVaultRead`, `PG-132` (metadata rejected at create + private IP `10.10.10.5` blocked pre-vault with `0` `SecretAccessAuditLog` reads) |
| **F03** | Durable statutory acknowledgement & ambiguous-outcome reconciliation | Extended `IntegrationDispatchResult` with `ProviderAcknowledgementId` and `IsAmbiguousOutcome`. Live Production CBMS acknowledgements persist structured JSON in `IntegrationOutboxAuditLog` AND append `ExternalAcknowledgementRecorded` to `CbmsStatutoryQueueAuditLog`; Sandbox/contract-test acknowledgements (`IsSimulated=true`) NEVER write statutory submission records. Statutory timeouts/transport errors return `IsAmbiguousOutcome=true`, `IsTransientFailure=false`, `STATUTORY_OUTCOME_AMBIGUOUS_RECONCILIATION_REQUIRED` (halting blind automatic retry). Manual replay requires explicit operator reconciliation (`reconciled:` / `verified-not-accepted:`). Cross-connection duplicate guard blocks re-submission of active/acknowledged obligations (`STATUTORY_ALREADY_ACKNOWLEDGED` / `STATUTORY_DUPLICATE_SUBMISSION_BLOCKED`). | `F03_StatutoryAmbiguousTimeout_HaltsBlindRetryRequiresReconciliation_AndLiveAckBlocksCrossConnDuplicate`, `Mdm52_CbmsConnector_EnforcesMdm35ReadinessHashVaultAuthAckAndD2Gate` |
| **F04** | NRB financial master integrity | `PollNrbFxRatesAsync` validates exact `NRB-NP` provider and exact bulletin date (`NRB_FX_BULLETIN_DATE_MISMATCH`). Sandbox/Staging polls execute `ContractTestDryRun` (`IsSimulated=true`, `DraftRatesCreatedCount=0`) and insert **zero** rows into `fx_rates`. Production polls (when D2 `EnableLiveNrbFxPolling=true`) serialize under `ExecuteWithIntegrationConnectionLockAsync`, preserve multi-unit `INR=100` `Draft` records (`IsActive=false`), idempotently skip identical bulletins, and throw `NRB_FX_BULLETIN_HASH_CONFLICT` if a matching bulletin version has a conflicting SHA-256 hash. | `Mdm52_NrbFxPollingConnector_F04_SeparatesSandboxDryRunValidatesDateAndDetectsHashConflict`, `PG-132` (Sandbox `ContractTestDryRun`, `0` rows in `fx_rates`) |
| **F05** | Dual-resource authorization | `ExternalConnectorsController` authorizes BOTH the target `IntegrationConnection` AND the underlying `CbmsStatutoryQueueEntry` or `Shipment` (`AuthorizeUnderlyingStatutoryResource`), enforcing DB-authoritative active Staff identity, assigned facility, active `ClientFacilityAccess`, legal entity NP/PAN compatibility, nullable scope compatibility, and `X-Tenant-Id`/`X-Client-Id`/`X-Facility-Id` header consistency. Prevents cross-client/cross-facility transmission even through broader/global statutory connections. | `Mdm52_HmacWebhookAndF05DualResourceAuth_EnforcesIsolationRedactionAndRbac` |
| **F06** | Specification & documentation reconciliation | Reconciled source behavior with documentation: (1) HTTPS/loopback/SSRF/redirect enforced across all connectors; (2) VCTS validates live `Facility`, `LegalEntity` PAN, active `VehicleFleet`, active `DriverProfile`, BOL, and weight; (3) Carrier connector honestly verifies HTTP 2xx without fabricating bookings; (4) HTTP error diagnostics redact raw upstream response bodies (`response body redacted`); (5) `X-Correlation-Id` propagates payload `correlationId` (falling back to `EventKey`); (6) `OAuth2ClientCredentials` explicitly rejects with `OAUTH2_TOKEN_EXCHANGE_NOT_IMPLEMENTED` rather than silently sending a raw Bearer token; (7) Actual vs simulated/contract-tested/deferred capabilities documented accurately. | Verified across `ExternalConnectors.cs`, `ExternalConnectorAuthHelper.cs`, `F02`, and `Mdm52_HmacWebhookAndF05DualResourceAuth_EnforcesIsolationRedactionAndRbac` |

---

## 2. Before / After Behavior & Changed Source Inventory

### 2.1 Before vs. After Summary

| Area | Before Remediation (`c01e5ba`) | After Remediation (`de1415e`) |
|---|---|---|
| Statutory Validation (F01) | Validated only at `ExternalConnectorService` enqueue; did not reload source `Invoice`/`CreditNote` status or re-validate before dispatch; generic outbox enqueue/replay could bypass | Shared `StatutoryDispatchValidator` reloads authoritative `Invoice`/`CreditNote` (rejecting Draft/Voided) and `Shipment`/`Facility`/`LegalEntity`/`VehicleFleet`/`DriverProfile` at enqueue, replay, and pre-dispatch; `IntegrationOutboxController.Enqueue` blocks statutory categories |
| Endpoint Security (F02) | Only basic loopback flag check in dispatcher; NRB bypassed loopback check; `.local`/RFC1918/metadata IPs & HTTP redirects not uniformly blocked pre-vault | `ExternalEndpointSecurityPolicy` validates HTTPS, loopback, private/link-local/metadata IPs, DNS resolution, and `AllowAutoRedirect=false` + socket `ConnectCallback` + bounded body reading **before** vault credential reads |
| Statutory Acknowledgements & Timeouts (F03) | Timeout treated as transient retryable failure; no cross-connection duplicate guard; ack string only in free-text message | Timeout/transport error halts blind retry (`STATUTORY_OUTCOME_AMBIGUOUS_RECONCILIATION_REQUIRED`) requiring explicit operator reconciliation; structured JSON ack in `IntegrationOutboxAuditLog`; live-only `ExternalAcknowledgementRecorded` in `CbmsStatutoryQueueAuditLog`; cross-connection duplicate block |
| NRB FX Ingestion (F04) | Sandbox polls inserted `NRB` Draft rows directly into `fx_rates`; no bulletin date check or hash conflict detection; unlocked check-then-insert | Sandbox polls run `ContractTestDryRun` with **0** `fx_rates` writes; exact `NRB-NP` + date match enforced; Production writes serialized under connection lock with `NRB_FX_BULLETIN_HASH_CONFLICT` detection |
| Dual-Resource Auth (F05) | Controller checked `IntegrationConnection` access only; broader/global statutory connections lacked underlying document/shipment caller-scope check | `ExternalConnectorsController.AuthorizeUnderlyingStatutoryResource` authorizes both connection AND underlying CBMS entry / VCTS shipment, facility/client/legal-entity scope, and request headers |
| OAuth2 / Diagnostics / Correlation (F06) | `OAuth2ClientCredentials` sent raw secret as Bearer; raw 300-char upstream error body echoed; `EventKey` always used for `X-Correlation-Id` | `OAuth2ClientCredentials` fails closed (`OAUTH2_TOKEN_EXCHANGE_NOT_IMPLEMENTED`); upstream error body redacted; payload `correlationId` propagated in `X-Correlation-Id` |

### 2.2 Exact Source Files & Methods Changed (13 Files)

**New Files (2):**
- `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Integrations/ExternalEndpointSecurityPolicy.cs` (`ValidateAsync`, `CreateHardenedHandler`, `ReadBoundedResponseBodyAsync`, `IsRedirectStatus`, `IsBlockedIpAddress`)
- `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Integrations/StatutoryDispatchValidator.cs` (`ValidateCbmsForEnqueueAsync`, `ValidateVctsForEnqueueAsync`, `ValidateStatutoryOutboxEventAsync`, `CheckDuplicateStatutorySubmissionAsync`)

**Modified Files (11):**
- `src/Core/Warehouse3PL.Application/Common/Models/IntegrationHubModels.cs` (`IntegrationDispatchResult` extended with `ProviderAcknowledgementId`, `IsAmbiguousOutcome`)
- `src/Infrastructure/Warehouse3PL.Infrastructure/DependencyInjection.cs` (`HttpClient` hardened handler + `StatutoryDispatchValidator` registration)
- `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Integrations/ExternalConnectorAuthHelper.cs` (`ApplyOutboundHeaders` rejects `OAuth2ClientCredentials`)
- `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Integrations/ExternalConnectors.cs` (`IrdCbmsConnector`, `DriVctsConnector`, `NrbFxPollingConnector`, `GenericHttpExternalConnector` — F02/F03/F04/F06)
- `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Integrations/ExternalConnectorRegistryAndDispatcher.cs` (`ExternalConnectorEventDispatcher.DispatchAsync` — F01 + F02 pre-vault enforcement)
- `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Integrations/ExternalConnectorService.cs` (`EnqueueCbmsQueueEntryAsync`, `EnqueueVctsShipmentAsync`, `PollNrbFxRatesAsync`)
- `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Integrations/IntegrationHubService.cs` (`EnqueueOutboxEventAsync`, `ReplayOutboxEventAsync`, `ProcessPendingBatchAsync` Phase 3)
- `src/Presentation/Warehouse3PL.WebApi/Controllers/ExternalConnectorsController.cs` (`EnqueueCbms`, `EnqueueVcts`, `PollNrbFx`, `AuthorizeUnderlyingStatutoryResource`)
- `src/Presentation/Warehouse3PL.WebApi/Controllers/IntegrationOutboxController.cs` (`Enqueue` blocks direct generic statutory category enqueue)
- `tests/Warehouse3PL.UnitTests/Integrations/Mdm52ExternalConnectorsTests.cs` (expanded to 6 comprehensive F01–F06 test methods)
- `tests/verification/Phase73PostgresCheck/Mdm52PostgresCheck.cs` (`PG-132` updated with issued `Invoice`, Sandbox NRB dry-run verification, creation-time metadata rejection, and execution-time private IP pre-vault blocking)

---

## 3. Security & Dual-Resource Authorization Matrix

| Operation | Connection Check | Underlying Resource Check | Nullable Scope Rule | Header Check |
|---|---|---|---|---|
| `POST /api/v1/integrations/connectors/cbms/enqueue/{id}` | `EnsureConnectionAccess(isWrite: true)` | Active Staff + `AssignedFacilityId == entry.FacilityId` + `AllowedClientIdsForStaffFacility.Contains(entry.ClientId)` + active NP `LegalEntity` PAN match | `conn.ClientId` (if set) `== entry.ClientId`; `conn.FacilityId` (if set) `== entry.FacilityId` (null `entry.FacilityId` rejected if `conn.FacilityId` set) | `X-Tenant-Id`/`X-Client-Id` (if set) `== entry.ClientId`; `X-Facility-Id` (if set) `== entry.FacilityId` |
| `POST /api/v1/integrations/connectors/vcts/enqueue/{id}` | `EnsureConnectionAccess(isWrite: true)` | Active Staff + `AssignedFacilityId == shipment.FacilityId` + `AllowedClientIdsForStaffFacility.Contains(shipment.ClientId)` + active NP `IssuingLegalEntity` | `conn.ClientId` (if set) `== shipment.ClientId`; `conn.FacilityId` (if set) `== shipment.FacilityId` | `X-Tenant-Id`/`X-Client-Id` (if set) `== shipment.ClientId`; `X-Facility-Id` (if set) `== shipment.FacilityId` |
| `POST /api/v1/integrations/connectors/nrb-fx/poll` | `EnsureConnectionAccess(isWrite: true)` | Staff-only + exact `NRB-NP` provider + D2 Production gate | `conn.FacilityId` / `conn.ClientId` checked against caller scope | `X-Facility-Id` / `X-Client-Id` consistent with connection scope |
| `POST /api/v1/integrations/outbox/enqueue` | `EnsureConnectionAccess(isWrite: true)` | Explicitly **rejects** `StatutoryCbms` & `StatutoryVcts` (`STATUTORY_GENERIC_ENQUEUE_PROHIBITED`) | N/A | Standard MDM-5.1 header validation |

---

## 4. Statutory Dispatch, Acknowledgement & Ambiguous-Outcome Diagrams

### 4.1 Authoritative Statutory Dispatch & Acknowledgement Sequence

```mermaid
sequenceDiagram
    autonumber
    participant Staff as Staff Caller
    participant Ctrl as ExternalConnectorsController
    participant Val as StatutoryDispatchValidator
    participant Hub as IntegrationHubService (Outbox)
    participant Disp as ExternalConnectorEventDispatcher
    participant Ep as ExternalEndpointSecurityPolicy
    participant Vault as CredentialVaultService (D4)
    participant Ext as External Endpoint

    Staff->>Ctrl: POST /cbms/enqueue/{id} (with headers)
    Ctrl->>Ctrl: Dual-Resource Auth (Connection + CbmsEntry + LegalEntity)
    Ctrl->>Val: ValidateCbmsForEnqueueAsync (Reload Entry + Invoice/CreditNote + SHA-256 + Dup Guard)
    Val-->>Ctrl: ValidatedCbmsContext
    Ctrl->>Hub: EnqueueOutboxEventAsync (Under Connection Lock)

    Note over Hub,Disp: Worker claims event under C03 LeaseFencingToken
    Hub->>Disp: DispatchAsync(connection, outboxEvent)
    Disp->>Disp: Check D2 Production Gate (fail closed if disabled)
    Disp->>Val: ValidateStatutoryOutboxEventAsync (Fresh DB reload pre-transmission!)
    Disp->>Ep: ValidateAsync (HTTPS / SSRF / DNS check BEFORE vault read!)
    Disp->>Vault: ResolveActiveSecretsForExecutionAsync (Explicit Scope)
    Disp->>Ext: HTTP POST (No Auto-Redirect, Bounded Read, Idempotency-Key, X-Correlation-Id)
    Ext-->>Disp: 200 OK { acknowledgementCode } OR Timeout/Transport Error
    Disp-->>Hub: IntegrationDispatchResult (ProviderAcknowledgementId / IsAmbiguousOutcome)
    Hub->>Hub: C03 Post-Lock Persist: Structured Audit + Live-Only CbmsStatutoryQueueAuditLog
```

### 4.2 Ambiguous-Outcome Recovery State Diagram

```mermaid
stateDiagram-v2
    [*] --> Pending : Enqueued (Authoritative Source Verified)
    Pending --> Processing : Worker Claim + Unique FencingToken
    Processing --> Succeeded : Authentic 2xx + Required Ack Field\n(Structured Audit + Live-Only CBMS Audit)
    Processing --> DeadLettered_Ambiguous : Statutory Timeout or Post-Send Transport Error\n(STATUTORY_OUTCOME_AMBIGUOUS_RECONCILIATION_REQUIRED)\nNo Automatic Blind Retry
    Processing --> DeadLettered_Rejected : Source Voided/Mutated / Endpoint Blocked / D2 Gated / Missing Ack
    DeadLettered_Ambiguous --> DeadLettered_Ambiguous : Blind Replay Attempt Rejected\n(STATUTORY_RECONCILIATION_REQUIRED)
    DeadLettered_Ambiguous --> Pending : Operator Replay WITH Explicit Reconciliation Reason\n("reconciled:" or "verified-not-accepted:") + Source Still Eligible
    Succeeded --> [*] : Live Production Ack Permanently Blocks\nCross-Connection Duplicate Submission
```

---

## 5. Regression Test Inventory & Exact Results

### 5.1 GitHub Actions CI Evidence (Verified on `de1415e23fb76f5dfe49164bcf4f17570c0cdc5f`)

- **Workflow Run:** `#424` — Run ID `48290991030`, Attempt `1`  
- **URL:** `https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/48290991030`  
- **Overall Conclusion:** `completed` / `success` (**3/3 Required Jobs Passed**)

| CI Job | Job ID | Status / Conclusion | Verified Log Summary |
|---|---|---|---|
| `.NET Unit & Security Regression Tests` | `148258103810` | `completed` / `success` | **1,611 / 1,611 passed**, 0 failed, 0 skipped (+3 new F01–F06 unit tests) |
| `rollback-retry` (PostgreSQL 16) | `148258103813` | `completed` / `success` | **PG-1 through PG-132 passed cleanly** (`[PASS] PG-132`) |
| `MDM-2.6 Live Backend Playwright E2E (PostgreSQL 16 + Redis 7)` | `148258103427` | `completed` / `success` | **11 / 11 passed** |

### 5.2 Local Verification Evidence

| Suite | Exact Result |
|---|---|
| `.NET` Full Unit & Security Regression Suite | **1,611 / 1,611 passed** (0 failed, 0 skipped) |
| `Phase73PostgresCheck` Build | **Succeeded** (0 Warnings, 0 Errors) |
| Frontend Production Build (`tsc --noEmit && vite build`) | **Succeeded** (0 Errors) |
| Frontend Full Vitest Suite (`npx vitest run --maxWorkers=1`) | **18 / 18 files, 139 / 139 tests passed** (0 failed, 0 skipped) |

---

## 6. Migration Impact, Preserved State & Deferred External Dependencies

- **Migration Impact:** **Zero new EF Core migrations.** All F01–F06 controls reuse existing MDM-5.1, MDM-3.5, MDM-4.2, and MDM-1.2 tables.
- **Preserved Repository State:**
  - `main` and `origin/main` preserved at `a198f02090194ce4d59dec2941c89d519757f4b4`.
  - User-owned untracked artifacts `docs/Phase6_7_8_Discovery.md` and `mapnav/` preserved untouched.
  - Accepted MDM-5.1 authorization, lease fencing (C03), vault cleanup/auditing (T01/T02/T03), and replay ledger invariants preserved.
- **Explicit Remaining D2/D5 External Dependencies (Deferred):**
  1. **D2 Statutory Approvals & Production Portals:** Live IRD CBMS, DRI VCTS, and NRB FX production endpoints remain fail-closed (`MDM_5_2_CONNECTOR_GATED`) until formal D2 approvals and government credentials/sandboxes are provisioned.
  2. **D5 Commercial Courier Partner Specs:** Live courier API booking/label/tracking contracts remain gated (`EnableLiveExternalCarriers=false`) until partner specifications are approved.
  3. **OAuth2 Client-Credentials Token Exchange:** Explicitly rejected (`OAUTH2_TOKEN_EXCHANGE_NOT_IMPLEMENTED`) and deferred until an approved external partner requires an OAuth2 token endpoint.
  4. **Phase 8 Production Infrastructure:** Cloud/HashiCorp Vault cluster provisioning, IAM workload identities, and production outbound egress policies remain Phase 8 responsibilities.

Stopped at the **MDM-5.2 independent acceptance gate**. MDM-6, TD-01, and Phase 8 have **not** been initiated.

---

## 7. Targeted Residual Acceptance Remediation Closure (F01-R01 through F05-R01)

**Residual Remediation Starting Baseline:** Implementation `de1415e23fb76f5dfe49164bcf4f17570c0cdc5f` / Documentation `1ca2fecacd6d567e34f65b4596d9c4f8bc0abc06`  
**Final CI-Verified Implementation SHA:** `3d946d476401c5d7e98fbb188fa4cef7c399d394`  
**GitHub Actions Verification:** Workflow Run `#426` (`48475823724`), Attempt `1` — **3/3 Required Jobs Passed** (`success`)  
**Database Migrations Added:** **0 (Zero)** — durable cross-connection reservation and global NRB bulletin serialization use PostgreSQL `pg_advisory_xact_lock(hashtextextended(...))` and immutable append-only `IntegrationOutboxAuditLog` + `CbmsStatutoryQueueAuditLog` records.

### 7.1 Finding-by-Finding Residual Closure Evidence

| Residual | Requirement | Closure Implementation | Regression Verification |
|---|---|---|---|
| **F01-R01** | Complete authoritative payload binding, exact canonical idempotency key, strict JSON hygiene, mandatory validator | `StatutoryDispatchValidator` requires exact canonical idempotency keys (`cbms:{id:N}:{hash[..16]}` / `vcts:{id:N}:{BOL}`), validates EVERY CBMS & VCTS business field including `canonicalPayloadJson`, tax amounts, buyer details, currency, and fiscal year, rejects duplicate JSON keys (`STATUTORY_PAYLOAD_DUPLICATE_PROPERTY`) and unauthorized properties (`STATUTORY_PAYLOAD_UNAUTHORIZED_PROPERTY`) via single-pass `Utf8JsonReader`, and reconstructs authoritative JSON. `ExternalConnectorEventDispatcher` fails closed (`STATUTORY_VALIDATOR_REQUIRED`) if `StatutoryDispatchValidator` is absent. | `Residuals_F01R01_...` (non-canonical key, tampered `buyerName`, duplicate prop, injected prop, missing validator) |
| **F02-R01** | Environment-bound socket security | Added `IExternalConnectorHttpClientFactory` / `ExternalConnectorHttpClientFactory` maintaining two isolated `HttpClient` / `SocketsHttpHandler` pools: Production (`allowLoopbackForNonProd: false` unconditionally, `AllowAutoRedirect = false`) and Non-Production (`allowLoopbackForNonProd: options.AllowLoopbackTestEndpoints`, `AllowAutoRedirect = false`). All connectors select `_httpFactory.GetClient(connection.Environment)`. | `Residuals_F01R01_...` verifies distinct pools and real socket-level `ConnectCallback` rejection of `127.0.0.1` on the Production client even when `AllowLoopbackTestEndpoints=true` |
| **F03-R01** | Durable structured ambiguous-outcome reconciliation & conservative lease recovery | Removed free-text `"reconciled:"` substring checks completely. Added `StatutoryReconciliationDecision` (`Unresolved`, `ConfirmedNotAccepted`, `ConfirmedAcceptedExternally`) and `StatutoryReconciliationEvidence` on `ReplayOutboxEventRequest`. Persists durable `TransmissionAttemptStarted` audit boundary before external HTTP I/O (outside DB transactions). Phase 1 abandoned-lease recovery halts automatic retransmission on expired statutory leases (`STATUTORY_OUTCOME_AMBIGUOUS_RECONCILIATION_REQUIRED`). `ConfirmedAcceptedExternally` resolves to `Succeeded` + live CBMS audit with zero retransmission; only `ConfirmedNotAccepted` with evidence summary permits replay. | `F03_StatutoryAmbiguousTimeout_...` (free-text rejected, `Unresolved` rejected, `ConfirmedNotAccepted` allowed) + `Residuals_F01R01_...` (expired statutory lease halts auto-retransmit, `ConfirmedAcceptedExternally` resolves without HTTP call) |
| **F03-R02** | Atomic cross-connection statutory reservation & immutable environment evidence | Added `IApplicationDbContext.ExecuteWithNamedAdvisoryLockAsync` (`pg_advisory_xact_lock` on PostgreSQL, async-flow-reentrant `SemaphoreSlim` in InMemory). Statutory enqueue/replay serializes on `STATUTORY_OBLIGATION:cbms:{id:N}` / `STATUTORY_OBLIGATION:vcts:{id:N}` BEFORE connection/outbox locks. `Succeeded` audit JSON records immutable `environment`, `providerCode`, `providerAckId`, and `isSimulated`, inspected via `IsImmutableLiveProductionAcknowledgement` rather than relying solely on mutable `IntegrationConnection.Environment`. | `PG-132` concurrent cross-connection CBMS reservation across two independent PostgreSQL `DbContext` scopes (`exactly 1 winner`, `STATUTORY_DUPLICATE_SUBMISSION_BLOCKED`) |
| **F04-R01** | Global NRB bulletin concurrency & duplicate currency rejection | Replaced connection-only lock in `PollNrbFxRatesAsync` with global `NRB_FX_BULLETIN:{bulletinVersion}` advisory lock across all NRB connections. `NrbFxPollingConnector.FetchBulletinAsync` rejects duplicate currencies in one bulletin (`NRB_FX_DUPLICATE_CURRENCY_IN_BULLETIN`). All quotes are hash-checked before any `Draft` row is added (zero partial ingestion). Non-Production remains `ContractTestDryRun` with 0 `fx_rates` writes. | `Residuals_F01R01_...` (duplicate `USD` in one bulletin rejected with 0 rows written) + `Mdm52_NrbFxPollingConnector_F04_...` + `PG-132` |
| **F05-R01** | Fail-closed legal entity eligibility & facility compatibility | `StatutoryDispatchValidator` and `ExternalConnectorsController` fail closed on missing, deleted, inactive, or non-Nepal `LegalEntity` (`CBMS_LEGAL_ENTITY_INELIGIBLE` / `VCTS_LEGAL_ENTITY_INVALID`) and enforce `Facility.DefaultLegalEntityId` compatibility (`CBMS_FACILITY_LEGAL_ENTITY_MISMATCH` / `VCTS_FACILITY_LEGAL_ENTITY_MISMATCH`) at enqueue, replay, and pre-transmission. | `Residuals_F01R01_...` (inactive legal entity rejected) + all CBMS tests + `PG-132` |

### 7.2 Exact Changed Files & Methods (13 Files in `3d946d4`)

- `src/Core/Warehouse3PL.Application/Common/Interfaces/IApplicationDbContext.cs` — `ExecuteWithNamedAdvisoryLockAsync<TResult>`
- `src/Core/Warehouse3PL.Application/Common/Models/IntegrationHubModels.cs` — `StatutoryReconciliationDecision`, `StatutoryReconciliationEvidence`, `ReplayOutboxEventRequest.Reconciliation`
- `src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/ApplicationDbContext.cs` — `ExecuteWithNamedAdvisoryLockAsync<TResult>` (PostgreSQL `pg_advisory_xact_lock` + `AsyncLocal`-reentrant InMemory semaphore)
- `src/Infrastructure/Warehouse3PL.Infrastructure/DependencyInjection.cs` — `IExternalConnectorHttpClientFactory` singleton registration
- `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Integrations/ExternalEndpointSecurityPolicy.cs` — `CreateProductionHardenedHandler`, `CreateNonProductionHardenedHandler`, `IExternalConnectorHttpClientFactory`, `ExternalConnectorHttpClientFactory`
- `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Integrations/StatutoryDispatchValidator.cs` — exact canonical key check, complete business payload binding, `ParseStrictJsonObject`, `IsImmutableLiveProductionAcknowledgement`, fail-closed `LegalEntity` + `Facility.DefaultLegalEntityId` checks
- `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Integrations/ExternalConnectors.cs` — environment-isolated `_httpFactory.GetClient(connection.Environment)`, duplicate currency detection (`NRB_FX_DUPLICATE_CURRENCY_IN_BULLETIN`)
- `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Integrations/ExternalConnectorRegistryAndDispatcher.cs` — mandatory fail-closed `STATUTORY_VALIDATOR_REQUIRED`
- `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Integrations/ExternalConnectorService.cs` — global `STATUTORY_OBLIGATION:*` and `NRB_FX_BULLETIN:*` advisory locks, atomic pre-insert validation loop
- `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Integrations/IntegrationHubService.cs` — canonical lock ordering on statutory enqueue, structured reconciliation in `ReplayOutboxEventAsync`, conservative abandoned statutory lease halt in Phase 1, durable pre-send `TransmissionAttemptStarted` boundary in Phase 2, immutable `environment`/`providerCode` in Phase 3 audit JSON
- `src/Presentation/Warehouse3PL.WebApi/Controllers/ExternalConnectorsController.cs` — fail-closed `LegalEntity` + `Facility.DefaultLegalEntityId` checks in `EnqueueCbms` and `EnqueueVcts`
- `tests/Warehouse3PL.UnitTests/Integrations/Mdm52ExternalConnectorsTests.cs` — `Residuals_F01R01_F02R01_F03R01_F03R02_F04R01_F05R01_ComprehensiveVerification` + updated structured reconciliation and legal entity fixtures
- `tests/verification/Phase73PostgresCheck/Mdm52PostgresCheck.cs` — `PG-132` active Nepal `LegalEntity` fixture + concurrent cross-connection CBMS reservation test

### 7.3 Statutory Reservation & Structured Reconciliation State Diagram

```mermaid
stateDiagram-v2
    [*] --> Reserved_Pending : Enqueue under STATUTORY_OBLIGATION advisory lock\n(Exact Canonical Key + Full Field Validation + Active NP LegalEntity)
    Reserved_Pending --> Processing_AttemptPersisted : Claim + C03 FencingToken +\nDurable TransmissionAttemptStarted Audit
    Processing_AttemptPersisted --> Succeeded_LiveAck : Authentic 2xx Ack\n(Immutable env/providerCode JSON +\nLive-Only CbmsStatutoryQueueAuditLog)
    Processing_AttemptPersisted --> DeadLettered_Ambiguous : Timeout / Transport Error /\nAbandoned Expired Lease (No Auto-Retransmit!)
    DeadLettered_Ambiguous --> DeadLettered_Ambiguous : Free-Text or Unresolved Replay Rejected
    DeadLettered_Ambiguous --> Succeeded_LiveAck : Structured ConfirmedAcceptedExternally\n(ExternalReference Recorded; Zero Retransmission)
    DeadLettered_Ambiguous --> Reserved_Pending : Structured ConfirmedNotAccepted\n(EvidenceSummary Recorded; Source Still Eligible)
    Succeeded_LiveAck --> [*] : Immutable Audit Permanently Blocks\nCross-Connection Duplicates
```

### 7.4 Worker Interruption & Abandoned Lease Recovery Sequence

```mermaid
sequenceDiagram
    autonumber
    participant W1 as Worker 1 (Crashes Mid-Flight)
    participant DB as PostgreSQL 16 (Outbox + Audit)
    participant Ext as External Statutory Endpoint
    participant W2 as Worker 2 (Recovery Sweep)
    participant Op as Authorized Operator

    W1->>DB: Phase 1 Claim (Processing, LeaseExpiresAtUtc, Fence1)
    W1->>DB: Phase 2 Pre-Send Audit (TransmissionAttemptStarted, Fence1)
    W1->>Ext: HTTP POST (Idempotency-Key, X-Correlation-Id)
    Note over W1,Ext: Worker 1 crashes or DB completion fails after send!
    Note over DB: Lease expires while status remains Processing
    W2->>DB: Phase 1 Recovery detects expired statutory Processing lease
    W2->>DB: Halt Auto-Retransmit -> DeadLettered (STATUTORY_OUTCOME_AMBIGUOUS_RECONCILIATION_REQUIRED)
    Note over W2,Ext: Zero automatic external retransmission!
    Op->>DB: ReplayOutboxEventAsync with Structured StatutoryReconciliationEvidence
    alt Decision == ConfirmedAcceptedExternally
        DB-->>Op: Marked Succeeded + Immutable Ack Audit (0 HTTP calls)
    else Decision == ConfirmedNotAccepted
        DB-->>Op: Re-queued Pending under STATUTORY_OBLIGATION lock
    else Decision == Unresolved or Missing
        DB-->>Op: Rejected (STATUTORY_STRUCTURED_RECONCILIATION_REQUIRED / UNRESOLVED)
    end
```

### 7.5 Lock Ordering, Transaction Boundaries & Environment HTTP Isolation

- **Canonical Lock Ordering (Deadlock-Free):**
  1. Global obligation or bulletin advisory lock (`STATUTORY_OBLIGATION:{kind}:{id}` or `NRB_FX_BULLETIN:{version}`) — acquired FIRST.
  2. Connection or outbox event lock (`INTEGRATION_CONNECTION:{connId}` or `INTEGRATION_OUTBOX_EVENT:{eventId}`) — acquired SECOND.
- **Transaction Boundaries:** External HTTP I/O NEVER executes inside any database transaction or advisory lock. Pre-send validation, `TransmissionAttemptStarted` audit persistence, external HTTP execution, and C03 post-lock completion execute in separate short transactions.
- **Production vs. Contract-Test HTTP Isolation (`F02-R01`):**
  - `Production` pool: `AllowAutoRedirect = false`, `ConnectCallback` unconditionally rejects loopback (`127.0.0.0/8`, `::1`), RFC1918, link-local, CGNAT, ULA, and metadata IPs regardless of `AllowLoopbackTestEndpoints`.
  - `Non-Production` pool: `AllowAutoRedirect = false`, permits loopback ONLY when `AllowLoopbackTestEndpoints = true`; still blocks private/link-local/metadata IPs.

### 7.6 Final Verified CI & Local Test Counts (`3d946d476401c5d7e98fbb188fa4cef7c399d394`)

- **GitHub Actions Workflow Run `#426` (`48475823724`, Attempt 1):** https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/48475823724 — **`completed` / `success` (3/3 Jobs Passed)**

| Suite / CI Job | Job ID | Exact Result |
|---|---|---|
| `.NET Unit & Security Regression Tests` (CI & Local) | `148911008299` | **1,612 / 1,612 passed**, 0 failed, 0 skipped |
| `rollback-retry` (PostgreSQL 16 CI) | `148911007997` | **PG-1 through PG-132 passed cleanly** (including `PG-132` concurrent cross-connection CBMS reservation) |
| `MDM-2.6 Live Backend Playwright E2E` (CI) | `148911008488` | **11 / 11 passed** |
| Local Frontend Production Build (`tsc --noEmit && vite build`) | Local | **Succeeded** (0 errors) |
| Local Frontend Full Vitest Suite (`npx vitest run --maxWorkers=1`) | Local | **18 / 18 files, 139 / 139 tests passed** |

- **Preserved State:** `main` and `origin/main` preserved at `a198f02090194ce4d59dec2941c89d519757f4b4`; untracked `docs/Phase6_7_8_Discovery.md` and `mapnav/` untouched; zero new migrations; all D2/D5 production gates remain `false` by default.
- **Deferred External Dependencies:** Official D2 IRD CBMS / DRI VCTS / NRB FX production approvals & provider reconciliation APIs, D5 courier contracts, OAuth2 token-exchange grant flow, and Phase 8 production Vault/KMS deployment remain deferred.

---

## 8. Terminal Statutory Recovery Corrections (T01–T02)

**Starting Baseline:** Implementation `3d946d476401c5d7e98fbb188fa4cef7c399d394` / Documentation `27d90cef74fcf4eb083ad9044b10a0ac323fa6e9`  
**Final CI-Verified Implementation SHA:** `4e2040a72a47ba2fbfdf31b21b4a7246d7252305`  
**GitHub Actions Verification:** Workflow Run `#428` (`48484285890`), Attempt `1` — **3/3 Required Jobs Passed** (`success`)  
**Database Migrations Added:** **0 (Zero)**

### 8.1 T01 — Statutory vs. Generic Connector Outcome Classification Matrix

| Outcome / Failure Mode | Statutory Connectors (`StatutoryCbms`, `StatutoryVcts`) | Generic Connectors (`Carrier`, `Erp`, `Ecommerce`, `Webhook`, `Custom`) |
|---|---|---|
| HTTP `2xx` with valid required acknowledgement | `Succeeded` + immutable `ProviderAcknowledgementId` / `environment` / `providerCode` / `originalEventId` audit (+ live-only `CbmsStatutoryQueueAuditLog`) | `Succeeded` |
| HTTP `2xx` with missing or malformed/non-JSON acknowledgement | `DeadLettered` (`STATUTORY_OUTCOME_AMBIGUOUS_RECONCILIATION_REQUIRED`, `IsAmbiguousOutcome=true`, **no auto-retry**) | `Succeeded` (or non-retryable missing-ack if configured) |
| HTTP `408`, `429`, `5xx` | `DeadLettered` (`STATUTORY_OUTCOME_AMBIGUOUS_RECONCILIATION_REQUIRED`, `IsAmbiguousOutcome=true`, **no auto-retry**) | `FailedRetryable` (`UPSTREAM_HTTP_{code}`, bounded exponential backoff) |
| Response-body read exception (`IOException`, `HttpRequestException`, timeout) | `DeadLettered` (`STATUTORY_OUTCOME_AMBIGUOUS_RECONCILIATION_REQUIRED`, `IsAmbiguousOutcome=true`) | `FailedRetryable` (`UPSTREAM_RESPONSE_TIMEOUT`) |
| Unexpected dispatcher exception after durable `TransmissionAttemptStarted` | `DeadLettered` (`STATUTORY_OUTCOME_AMBIGUOUS_RECONCILIATION_REQUIRED`, `IsAmbiguousOutcome=true`, NOT `DISPATCH_EXCEPTION`) | `FailedRetryable` (`DISPATCH_EXCEPTION`) |
| Connection suspended/retired while transmission was in flight | **Preserves** confirmed `Succeeded` acknowledgement OR `DeadLettered` ambiguous reservation using original pre-send transmission identity | `CONNECTION_INACTIVE_DURING_DISPATCH` / `CONNECTION_RETIRED_DURING_DISPATCH` |
| Abandoned expired `Processing` lease | `DeadLettered` (`STATUTORY_OUTCOME_AMBIGUOUS_RECONCILIATION_REQUIRED`, **no auto-retransmit**) | Bounded abandoned-lease recovery (`LeaseRecovered`) |
| Cross-connection duplicate reservation guard | Blocks `Pending`, `Processing`, `FailedRetryable`, `Succeeded`, and unresolved ambiguous `DeadLettered` reservations; serialized via `STATUTORY_OBLIGATION:{kind}:{id}` lock on both enqueue and replay | Per-connection idempotency key |

### 8.2 T02 — Exhaustive Structured Reconciliation State Diagram

```mermaid
stateDiagram-v2
    [*] --> Ambiguous_DeadLettered : Statutory HTTP 408/429/5xx, Missing/Malformed Ack,\nBody IO Error, Post-Send Exception, or Expired Lease
    Ambiguous_DeadLettered --> Rejected_Validation : Missing Reconciliation OR Undefined Enum Value (e.g. 999)\nOR Missing Required EvidenceSummary / ExternalReference
    Ambiguous_DeadLettered --> Rejected_Unresolved : Decision == Unresolved\n(STATUTORY_RECONCILIATION_UNRESOLVED)
    Ambiguous_DeadLettered --> Succeeded_Reconciled : Decision == ConfirmedAcceptedExternally\n(Records operatorUserId, verifiedAtUtc, originalEventId,\nproviderAckId, ReplayLedger; 0 HTTP Retransmissions)
    Ambiguous_DeadLettered --> Pending_Replayed : Decision == ConfirmedNotAccepted\n(Records operatorUserId, verifiedAtUtc, originalEventId,\nevidenceSummary under STATUTORY_OBLIGATION lock)
```

### 8.3 Changed Files & Methods (5 Files in `4e2040a`)

- `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Integrations/ExternalConnectors.cs` — `IrdCbmsConnector.SendJsonAndRequireAckFieldAsync` (conservative statutory classification for HTTP `408`/`429`/`5xx`, missing/malformed `2xx` acks, and body `IOException`/`HttpRequestException`; generic connectors unchanged).
- `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Integrations/IntegrationHubService.cs` — `ReplayOutboxEventAsync` (canonical `STATUTORY_OBLIGATION` lock before outbox lock + exhaustive `Enum.IsDefined` + `switch` on `StatutoryReconciliationDecision` + full operator/timestamp/originalEventId audit), `ProcessPendingBatchAsync` (post-`TransmissionAttemptStarted` exception ambiguity + preservation of confirmed statutory acknowledgements and ambiguous reservations when connection is suspended/retired in flight).
- `src/Infrastructure/Warehouse3PL.Infrastructure/Services/Integrations/StatutoryDispatchValidator.cs` — `CheckDuplicateStatutorySubmissionAsync` (adds `FailedRetryable` to cross-connection statutory reservation blocking).
- `tests/Warehouse3PL.UnitTests/Integrations/Mdm52ExternalConnectorsTests.cs` — `Terminal_T01_T02_StatutoryOutcomeClassificationAndExhaustiveReconciliation_AllPathsVerified` (covers HTTP 500, missing ack, malformed ack, body `IOException`, post-send dispatcher exception, connection suspension after remote 200 ack, undefined enum `999`, missing `EvidenceSummary`, and unchanged generic 503 retry).
- `tests/verification/Phase73PostgresCheck/Mdm52PostgresCheck.cs` — `PG-132` Step 7 (PostgreSQL 16 verification of undefined enum rejection + concurrent `ReplayOutboxEventAsync` vs cross-connection `EnqueueCbmsQueueEntryAsync` across independent `DbContext` scopes).

### 8.4 Final Verified CI & Local Evidence (`4e2040a72a47ba2fbfdf31b21b4a7246d7252305`)

- **GitHub Actions Workflow Run `#428` (`48484285890`, Attempt 1):** https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/48484285890 — **`completed` / `success` (3/3 Required Jobs Passed)**

| Suite / CI Job | Job ID | Exact Result |
|---|---|---|
| `.NET Unit & Security Regression Tests` (CI & Local) | `148939208345` | **1,613 / 1,613 passed**, 0 failed, 0 skipped |
| `rollback-retry` (PostgreSQL 16 CI) | `148939207985` | **PG-1 through PG-132 passed cleanly** |
| `MDM-2.6 Live Backend Playwright E2E` (CI) | `148939208336` | **11 / 11 passed** |
| Local Frontend Production Build (`tsc --noEmit && vite build`) | Local | **Succeeded** (0 errors) |
| Local Frontend Full Vitest Suite (`npx vitest run --maxWorkers=1`) | Local | **18 / 18 files, 139 / 139 tests passed** |

- **Preserved State:** `main` and `origin/main` preserved at `a198f02090194ce4d59dec2941c89d519757f4b4`; untracked `docs/Phase6_7_8_Discovery.md` and `mapnav/` untouched; zero new migrations; all D2/D5 production gates remain `false` by default. Stopped at the **MDM-5.2 independent acceptance gate**.

---

## 9. Terminal Residual Lifecycle Closure (T01-R01 & T02-R01)

**Starting Baseline:** Implementation `4e2040a72a47ba2fbfdf31b21b4a7246d7252305` / Documentation `b822a8718314a4a82447452bcd32ac7e5977bc54`  
**Final CI-Verified Implementation SHA:** `1febdf95331d925c1bdb8ce73ea961abce53aee3` (core T01-R01/T02-R01 commit `1b7a359f70d53d36f60f4ea884e4ddf2fce4cd80` + PG-132 ChangeTracker clear `1febdf95331d925c1bdb8ce73ea961abce53aee3`)  
**GitHub Actions Verification:** Workflow Run `#431` (`48490621482`), Attempt `1` — **3/3 Required Jobs Passed** (`success`)  
**Database Migrations Added:** **0 (Zero)**

### 9.1 T01-R01 & T02-R01 Closure Evidence

| Residual | Requirement | Implemented Closure | Verification |
|---|---|---|---|
| **T01-R01** | Statutory cancellation reservation protection | `IntegrationHubService.CancelOutboxEventAsync` acquires global `STATUTORY_OBLIGATION:{kind}:{id}` lock BEFORE `ExecuteWithOutboxEventLockAsync` (canonical lock order), rejects cancellation of `Processing` in-flight statutory events (`InvalidDomainStateException`), rejects cancellation of ambiguous statutory events (`STATUTORY_AMBIGUOUS_CANCELLATION_PROHIBITED`), and rejects cancellation after any transmission attempt (`AttemptCount > 0` or `TransmissionAttemptStarted` audit -> `STATUTORY_ATTEMPTED_CANCELLATION_PROHIBITED`). Permits safe cancellation of genuinely undispatched (`Pending`, `AttemptCount == 0`) statutory events. `StatutoryDispatchValidator.CheckDuplicateStatutorySubmissionAsync` adds defense-in-depth blocking for any non-reconciled `Cancelled` event with a `TransmissionAttemptStarted` audit. Ordinary non-statutory cancellation is unchanged. | `TerminalResiduals_T01R01_T02R01_StatutoryCancellationAndInactiveConnectionReconciliation`, `PG-132` Step 8 |
| **T02-R01** | Non-transmitting reconciliation of ambiguous statutory obligations on inactive (`Suspended`/`Retired`) connections | `IntegrationHubService.ReplayOutboxEventCoreAsync` separates non-transmitting structured reconciliation on `Suspended`/`Retired` connections from active-connection retransmission. `ConfirmedAcceptedExternally` records immutable acceptance audit (`operatorUserId`, `verifiedAtUtc`, `originalEventId`, `environment`, `providerCode`, `providerAckId`, `ReplayLedger`, live-only `CbmsStatutoryQueueAuditLog`) with **0 HTTP calls** and without reactivating the connection. `ConfirmedNotAccepted` on an inactive connection calls `IntegrationOutboxEvent.ResolveAmbiguityAsReconciledNotAccepted` -> transitions to `Cancelled` (`STATUTORY_RECONCILED_NOT_ACCEPTED`) with structured audit & replay ledger, **0 HTTP calls**, no connection reactivation, and atomically releases the `STATUTORY_OBLIGATION` reservation so a replacement Active connection can submit. Ordinary replay on inactive connections remains strictly prohibited (`InvalidDomainStateException`). | `TerminalResiduals_T01R01_T02R01_StatutoryCancellationAndInactiveConnectionReconciliation` (Suspended ack, Retired ack, Retired non-acceptance -> replacement Active conn3, ordinary Webhook inactive replay rejected), `PG-132` Step 8 |

### 9.2 Statutory Cancellation & Inactive-Connection Reconciliation State Transitions

```mermaid
stateDiagram-v2
    [*] --> Pending_Undispatched : Enqueued (AttemptCount == 0)
    Pending_Undispatched --> Cancelled_Safe : CancelOutboxEventAsync\n(Under STATUTORY_OBLIGATION Lock; Safe Release)
    Pending_Undispatched --> Processing_InFlight : Claimed + TransmissionAttemptStarted
    Processing_InFlight --> Processing_InFlight : Cancel Rejected\n(STATUTORY_IN_FLIGHT_CANCELLATION_PROHIBITED)
    Processing_InFlight --> Ambiguous_DeadLettered : Timeout / 5xx / Missing Ack / Expired Lease
    Ambiguous_DeadLettered --> Ambiguous_DeadLettered : Ordinary Cancel Rejected\n(STATUTORY_AMBIGUOUS_CANCELLATION_PROHIBITED)
    Ambiguous_DeadLettered --> Succeeded_Reconciled : ConfirmedAcceptedExternally\n(Active, Suspended, or Retired Conn; 0 HTTP Calls)
    Ambiguous_DeadLettered --> Pending_ReplayActive : ConfirmedNotAccepted on Active Conn\n(Under STATUTORY_OBLIGATION Lock)
    Ambiguous_DeadLettered --> Cancelled_ReconciledNotAccepted : ConfirmedNotAccepted on Suspended/Retired Conn\n(STATUTORY_RECONCILED_NOT_ACCEPTED; 0 HTTP Calls;\nAtomically Unlocks Replacement Active Conn)
```

### 9.3 Canonical Lock Ordering

All statutory lifecycle mutations (`EnqueueCbmsQueueEntryAsync`, `EnqueueVctsShipmentAsync`, `EnqueueOutboxEventAsync`, `ReplayOutboxEventAsync`, `CancelOutboxEventAsync`) acquire locks in strict canonical order:
1. `STATUTORY_OBLIGATION:{kind}:{id}` (`pg_advisory_xact_lock`) — **first**
2. `INTEGRATION_CONNECTION:{connectionId}` or `INTEGRATION_OUTBOX_EVENT:{outboxEventId}` — **second**

### 9.4 Final Verified CI & Local Evidence (`1febdf95331d925c1bdb8ce73ea961abce53aee3`)

- **GitHub Actions Workflow Run `#431` (`48490621482`, Attempt 1):** https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/48490621482 — **`completed` / `success` (3/3 Required Jobs Passed)**

| Suite / CI Job | Job ID | Exact Result |
|---|---|---|
| `.NET Unit & Security Regression Tests` (CI & Local) | `148960332528` | **1,614 / 1,614 passed**, 0 failed, 0 skipped |
| `rollback-retry` (PostgreSQL 16 CI) | `148960332135` | **PG-1 through PG-132 passed cleanly** |
| `MDM-2.6 Live Backend Playwright E2E` (CI) | `148960332588` | **11 / 11 passed** |
| Local Frontend Production Build (`tsc --noEmit && vite build`) | Local | **Succeeded** (0 errors) |
| Local Frontend Full Vitest Suite (`npx vitest run --maxWorkers=1`) | Local | **18 / 18 files, 139 / 139 tests passed** |

- **Preserved State:** `main` and `origin/main` preserved at `a198f02090194ce4d59dec2941c89d519757f4b4`; untracked `docs/Phase6_7_8_Discovery.md` and `mapnav/` untouched; zero new migrations; all D2/D5 production gates remain `false` by default. Stopped at the **MDM-5.2 independent acceptance gate**.
