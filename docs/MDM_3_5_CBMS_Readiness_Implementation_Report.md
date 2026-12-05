# MDM-3.5 — CBMS Readiness & Statutory Queue Tracking Implementation Report

**Branch:** `feature/phase-7-enterprise-frontend`  
**Implementation Commit:** `2016fb07e352ad2dd07f3700a85a2e9825c0f4ea` (`2016fb0`)  
**Accepted MDM-3.4 Baseline:** `a0e85d73bff7da8d3e9c12b5a8b0d9d34c4b83b9` (docs: `327708d4bb30f8fbc75f0ae1174ad13a428bbc6b`)  
**Verified CI Run:** [Run #339 (`47472692432`)](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47472692432) — `WORKFLOW_RUN_CONCLUSION_SUCCESS` (`8m 53s`)

---

## 1. Scope & Statutory Honesty Guardrails

MDM-3.5 implements **conditional CBMS statutory readiness evaluation and internal statutory queue tracking** forNepal-mandated (`IsCbmsMandatedSnapshot`) invoices and credit notes without making any live external CBMS calls or fabricating government acknowledgements.

- **No external CBMS connector:** External IRD/CBMS HTTP dispatch, production tax credentials, and government acknowledgement handling remain explicitly deferred to **MDM-5.2**.
- **Fail-closed honesty:** Queue entries start in `CbmsQueueStatus.QueuedPendingConnector` and can transition internally to `ReadyForDispatch`, `OnHold`, or `Cancelled`. There are no `Submitted` or `Acknowledged` states in `CbmsQueueStatus`.
- **Reused MDM-3.2/MDM-3.4 financial snapshots:** Readiness evaluation and queue payload generation consume the immutable snapshots captured on `Invoice` (`IsCbmsMandatedSnapshot`, `IsFinancialSnapshotLocked`, `IsLegacyPreMdm32`, seller/buyer snapshots) and `CreditNote`.

---

## 2. Domain, Persistence & Migration

### Domain Enums & Entities
- [`CbmsQueueEnums.cs`](file:///C:/Code/3PL_Warehouse_Logistics/src/Core/Warehouse3PL.Domain/Enums/CbmsQueueEnums.cs):
  - `CbmsDocumentType`: `Invoice = 1`, `CreditNote = 2`
  - `CbmsQueueStatus`: `QueuedPendingConnector = 1`, `ReadyForDispatch = 2`, `OnHold = 3`, `Cancelled = 4`
  - `CbmsReadinessStatus`: `NotApplicable = 0`, `Ready = 1`, `Incomplete = 2`
- [`CbmsStatutoryQueueEntry.cs`](file:///C:/Code/3PL_Warehouse_Logistics/src/Core/Warehouse3PL.Domain/Entities/Billing/CbmsStatutoryQueueEntry.cs):
  - Captures immutable document/taxpayer snapshot (`LegalEntityId`, `DocumentType`, `DocumentId`, `DocumentNumber`, `FiscalYearLabel`, `SellerPanSnapshot`, `IroSoftwarePermitRefSnapshot`, `BuyerNameSnapshot`, `BuyerTaxNumberSnapshot`, `Currency`, `SubtotalAmount`, `TaxAmount`, `TotalAmount`, `CanonicalPayloadJson`, `PayloadHashSha256`) and queue lifecycle metadata (`Status`, `StatusReason`, `QueuedAtUtc`, `QueuedByUserId`, `LastTransitionAtUtc`, `LastTransitionByUserId`).
  - Enforces valid state transitions via `Create`, `MarkReadyForDispatch`, `PlaceOnHold`, and `Cancel`.
- [`CbmsStatutoryQueueAuditLog.cs`](file:///C:/Code/3PL_Warehouse_Logistics/src/Core/Warehouse3PL.Domain/Entities/Billing/CbmsStatutoryQueueAuditLog.cs):
  - Immutable transition audit trail (`FromStatus`, `ToStatus`, `Action`, `Reason`, `ActorUserId`, `OccurredAtUtc`).

### EF Core Configuration & Additive Migration
- [`CbmsStatutoryQueueEntryConfiguration.cs`](file:///C:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/Configurations/CbmsStatutoryQueueEntryConfiguration.cs):
  - Unique composite index `ix_cbms_queue_entries_doc_unique` on `(document_type, document_id)` for idempotent registration.
  - Composite query index `ix_cbms_queue_entries_client_fac_status` on `(client_id, facility_id, status)`.
- [`CbmsStatutoryQueueAuditLogConfiguration.cs`](file:///C:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/Configurations/CbmsStatutoryQueueAuditLogConfiguration.cs)
- Additive migration: [`20261205031009_Mdm35CbmsStatutoryQueue.cs`](file:///C:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/Migrations/20261205031009_Mdm35CbmsStatutoryQueue.cs)
- Locking extension in [`ApplicationDbContext.cs`](file:///C:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Persistence/ApplicationDbContext.cs):
  - Added `cbmsQueueEntryIds` locking (`SELECT 1 FROM cbms_statutory_queue_entries WHERE queue_entry_id = {id} FOR UPDATE` / `CBMSQ:{id:N}`) in `ExecuteWithFinancialLocksAsync`.

---

## 3. Service Integration & Queue Lifecycle

### Contracts & Service
- [`ICbmsQueueService.cs`](file:///C:/Code/3PL_Warehouse_Logistics/src/Core/Warehouse3PL.Application/Common/Interfaces/ICbmsQueueService.cs)
- [`CbmsQueueService.cs`](file:///C:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/CbmsQueueService.cs) (registered in [`DependencyInjection.cs`](file:///C:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/DependencyInjection.cs))

### Transactional Issuance Wiring
`ICbmsQueueService` is invoked inside the financial transaction boundary of:
- [`InvoiceService.cs`](file:///C:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/InvoiceService.cs) (`IssueInvoiceAsync`, `IssueCreditNoteAsync`)
- [`DisputeManagementService.cs`](file:///C:/Code/3PL_Warehouse_Logistics/src/Infrastructure/Warehouse3PL.Infrastructure/Services/Billing/DisputeManagementService.cs) (`ResolveDisputeAsync`)

Non-mandated documents return `NotApplicable` / are never queued; mandated documents with incomplete statutory requirements fail closed rather than silently queuing invalid payloads.

### Queue Lifecycle Flowchart

```mermaid
flowchart LR
    Issued["Mandated Invoice / CreditNote Issued"] --> Eval{"Readiness Check"}
    Eval -- "Not Mandated" --> NA["Not Queued (NotApplicable)"]
    Eval -- "Missing Seller PAN / Permit / Snapshot" --> Fail["Fail Closed (Validation / Domain Error)"]
    Eval -- "Ready" --> Queued["QueuedPendingConnector"]
    Queued -- "MarkReadyForDispatchAsync" --> Ready["ReadyForDispatch (Awaits MDM-5.2 Connector)"]
    Queued -- "PlaceOnHoldAsync" --> Hold["OnHold"]
    Ready -- "PlaceOnHoldAsync" --> Hold
    Hold -- "MarkReadyForDispatchAsync" --> Ready
    Queued -- "CancelQueueEntryAsync" --> Cancelled["Cancelled"]
    Ready -- "CancelQueueEntryAsync" --> Cancelled
    Hold -- "CancelQueueEntryAsync" --> Cancelled
```

---

## 4. API Endpoints & Authorization Matrix

Implemented in [`CbmsQueueController.cs`](file:///C:/Code/3PL_Warehouse_Logistics/src/Presentation/Warehouse3PL.WebApi/Controllers/CbmsQueueController.cs) under `/api/v1/cbms`, reusing `BillingAuthorization` and `EnsureResourceFacilityMatchesScope`:

| Method & Route | Permission | Access Mode | Scope Enforcement |
| :--- | :--- | :--- | :--- |
| `GET /api/v1/cbms/readiness/invoices/{invoiceId}` | `Permissions.Billing.View` | `BillingAccessMode.Read` | `ScopedClientId` + `EnsureResourceFacilityMatchesScope` |
| `GET /api/v1/cbms/readiness/credit-notes/{creditNoteId}` | `Permissions.Billing.View` | `BillingAccessMode.Read` | `ScopedClientId` + `EnsureResourceFacilityMatchesScope` (via `OriginalInvoice.FacilityId`) |
| `GET /api/v1/cbms/queue` | `Permissions.Billing.View` | `BillingAccessMode.Read` | `ScopedClientId` + `ScopedFacilityId` filter |
| `GET /api/v1/cbms/queue/{queueEntryId}` | `Permissions.Billing.View` | `BillingAccessMode.Read` | `ScopedClientId` + `EnsureResourceFacilityMatchesScope` |
| `POST /api/v1/cbms/queue/{queueEntryId}/ready` | `Permissions.Billing.GenerateInvoices` | `BillingAccessMode.ExecuteBilling` | `allowClientWideForScopedStaffMutation: false` |
| `POST /api/v1/cbms/queue/{queueEntryId}/hold` | `Permissions.Billing.GenerateInvoices` | `BillingAccessMode.ExecuteBilling` | `allowClientWideForScopedStaffMutation: false` |
| `POST /api/v1/cbms/queue/{queueEntryId}/cancel` | `Permissions.Billing.GenerateInvoices` | `BillingAccessMode.ExecuteBilling` | `allowClientWideForScopedStaffMutation: false` |

---

## 5. Verification Evidence

### Local Verification
- **`.NET` Unit & Regression Tests (`dotnet test tests\Warehouse3PL.UnitTests\Warehouse3PL.UnitTests.csproj`):**
  - Includes [`Mdm35CbmsReadinessAndQueueTests.cs`](file:///C:/Code/3PL_Warehouse_Logistics/tests/Warehouse3PL.UnitTests/Billing/Mdm35CbmsReadinessAndQueueTests.cs).
  - **Result:** `Passed! - Failed: 0, Passed: 1563, Skipped: 0, Total: 1563` (`3 m 12 s`).
- **PostgreSQL Harness Build (`dotnet build tests\verification\Phase73PostgresCheck\Phase73PostgresCheck.csproj --no-restore`):**
  - Includes [`Mdm35PostgresCheck.cs`](file:///C:/Code/3PL_Warehouse_Logistics/tests/verification/Phase73PostgresCheck/Mdm35PostgresCheck.cs) (`PG-127`), wired in [`Program.cs`](file:///C:/Code/3PL_Warehouse_Logistics/tests/verification/Phase73PostgresCheck/Program.cs#L4929).
  - **Result:** `Build succeeded. 0 Warning(s), 0 Error(s)`.
- **Frontend Vitest (`npx vitest run --maxWorkers=2` in `src\UI\Nexus3PLFrontend`):**
  - **Result:** `14 passed (14)` test files, `122 passed (122)` tests (`55.00s`).

### GitHub Actions CI Verification
- **Workflow:** `.github/workflows/phase73-postgres-verification.yml`
- **Run:** [Run #339 (`47472692432`)](https://github.com/Umesh1200/3PL_Warehouse_Logistics/actions/runs/47472692432) for commit `2016fb07e352ad2dd07f3700a85a2e9825c0f4ea`
- **Outcome:** `WORKFLOW_RUN_STATUS_COMPLETED` / `WORKFLOW_RUN_CONCLUSION_SUCCESS` (`8m 53s`)
- **Live PostgreSQL `PG-127` Coverage (`Mdm35PostgresCheck.cs`):**
  - `PG-127A`: Mandated Nepal invoice queues on issuance (`1` entry); non-mandated US invoice does not queue (`0` entries).
  - `PG-127B`: Simulated transaction rollback after `MarkReadyForDispatchAsync` reverts status cleanly back to `QueuedPendingConnector`.
  - `PG-127C`: Concurrent `MarkReadyForDispatchAsync` race under `Barrier(2)` yields `1` winner and `1` `InvalidDomainStateException` via `ExecuteWithFinancialLocksAsync`.

---

## 6. Deferred Scope (Out of MDM-3.5)

- **MDM-5.2:** External CBMS API connector, live IRD submission, retry/dead-letter external transport, and government acknowledgement ingestion.
- **MDM-3.6:** Next roadmap phase (not started).
