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
